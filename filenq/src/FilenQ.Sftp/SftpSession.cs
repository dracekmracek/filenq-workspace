// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net.Sockets;
using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Renci.SshNet;
using Renci.SshNet.Common;
using ISftpFile = Renci.SshNet.Sftp.ISftpFile;
using SshNetStatusCode = Renci.SshNet.Sftp.StatusCode;

namespace FilenQ.Sftp;

public enum SftpSessionState
{
	/// <summary>The session is usable.</summary>
	Connected,

	/// <summary>The SSH connection was lost. Every operation fails with <see cref="SftpFailureReason.ConnectionLost"/>; open a new session to continue.</summary>
	Faulted,

	Closed,
}

public sealed class SftpSessionFaultedEventArgs(SftpOperationException exception) : EventArgs
{
	public SftpOperationException Exception { get; } = exception;
}

/// <summary>
/// A connection to an SFTP server. The host key is verified before any credential is sent (see <see cref="SshHostKeyVerificationException"/>);
/// the session never adds a key to the trusted keys, which is the caller's explicit decision. Old SSH algorithms are used only when the
/// connection options opt in (<see cref="SshConnectionOptions.LegacyAlgorithms"/>).
/// </summary>
/// <remarks>
/// <para>
/// Paths are remote paths with <c>/</c> separators (<see cref="SftpPath"/>). Operations are asynchronous and cancellable; a canceled transfer
/// leaves no partial remote file behind and keeps its local partial data for a later resume.
/// </para>
/// <para>
/// A server that vanishes is noticed through SSH keep-alives, not instantly: the session turns <see cref="SftpSessionState.Faulted"/>, raises
/// <see cref="Faulted"/> once and fails every later operation. It does not reconnect by itself.
/// </para>
/// <para>
/// No call waits for a server that does not answer longer than <see cref="SftpOptions.OperationTimeout"/> (a transfer: that plus a margin without
/// any data moving), a canceled call returns at once or, for a transfer, as soon as it has stopped, and closing the session never waits for the
/// network for long. A transfer that SSH.NET cannot be pulled out of (it blocks in a socket send) is given up together with its connection: the
/// session turns <see cref="SftpSessionState.Faulted"/> with <see cref="SftpFailureReason.OperationTimedOut"/>. All calls of a session share one
/// connection and SSH.NET sends under a lock, so a call made while another one is blocked in the network waits behind it; use a session of its own
/// for a big transfer when browsing has to stay responsive.
/// </para>
/// </remarks>
public sealed partial class SftpSession : IAsyncDisposable
{
	private readonly HostEndpoint _endpoint;
	private readonly ILogger _logger;
	private readonly SftpOptions _options;

	private readonly Lazy<Task> _teardown;

	// Canceled when the session faults or closes: whatever waits for the server stops waiting. Not disposed on purpose: it has no timer and no
	// wait handle, and a call that races the closing must still be able to read its token.
	private readonly CancellationTokenSource _lifetime = new();

	private SshConnection<SftpClient>? _connection;
	private int _state = Opening;

	// Not a public state: the session object is only handed out once it is connected.
	private const int Opening = -1;

	private SftpSession(SshConnectionOptions connection, SftpOptions options)
	{
		_endpoint = new HostEndpoint(connection.Host, connection.Port);
		_logger = connection.Logger ?? NullLogger.Instance;
		_options = options;

		// Closing the connection blocks on socket and channel shutdown (and behind a send that is blocked), so it never runs on the caller's thread.
		_teardown = new Lazy<Task>(() => Task.Run(DisposeConnection));
	}

	public HostEndpoint Endpoint
		=> _endpoint;

	public SftpSessionState State
		=> (SftpSessionState)Volatile.Read(ref _state);

	/// <summary>The algorithms the connection agreed on, for a display such as "legacy algorithms in use".</summary>
	public SshNegotiatedAlgorithms Negotiated
		=> _connection?.Negotiated ?? throw new InvalidOperationException("The session is not connected.");

	/// <summary>The folder the server starts in, usually the user's home folder (an absolute path).</summary>
	public string InitialDirectory { get; private set; } = SftpPath.Root;

	/// <summary>How often a transfer reports its progress at most. Test seam: zero reports every block, so that a test can act at an exact point of a transfer.</summary>
	internal TimeSpan ProgressInterval { get; set; } = TimeSpan.FromMilliseconds(100);

	/// <summary>Test seam: the longest name, in UTF-8 bytes, that a folder upload takes to the server. A test lowers it and needs no name of 256 bytes, which most Unix file systems cannot have.</summary>
	internal int MaxRemoteNameBytes { get; set; } = SftpPath.MaxNameBytes;

	/// <summary>Test seam: the SSH.NET client itself, to pin down what the library does by itself (the tests that do are marked as characterizations).</summary>
	internal SftpClient RawClient
		=> BeginOperation(CancellationToken.None);

	/// <summary>Test seam: runs in the fallback of a replacing upload right after the old file was removed, to make the rename that follows fail at a known moment.</summary>
	internal Func<Task>? AfterRemovalOfOldFile { get; set; }

	/// <summary>Test seam: pretend the server has no <c>posix-rename</c> extension, to exercise the fallback of a replacing upload.</summary>
	internal bool UsePosixRename { get; set; } = true;

	/// <summary>
	/// How long a transfer that was told to stop may stay silent (nothing sent or answered) before it is given up together with its connection: one that is
	/// finishing in order keeps showing signs of life and is not cut short. Test seam: short.
	/// </summary>
	internal TimeSpan CancelGracePeriod { get; set; } = TimeSpan.FromSeconds(5);

	/// <summary>How long <see cref="DisposeAsync"/> waits for the connection to shut down; a connection that is stuck is left to finish in the background. Test seam: short.</summary>
	internal TimeSpan DisposeTimeout { get; set; } = TimeSpan.FromSeconds(10);

	/// <summary>
	/// How long no data may move during a transfer: a little more than a request may wait, so that when a server stops answering, the timeout of
	/// SSH.NET, which leaves the session usable, wins the race when it can.
	/// </summary>
	internal TimeSpan StallLimit
		=> _options.OperationTimeout + TimeSpan.FromSeconds(2);

	/// <summary>Test seam: replaces what the server lists, to give the code a listing that no real server can send (a name with a slash, a <c>..</c> that is no link).</summary>
	internal Func<string, CancellationToken, IAsyncEnumerable<ISftpFile>>? ListingSource { get; set; }

	/// <summary>Test seam: runs when an upload is in place and before the server is asked what it stored, to change the file at that moment.</summary>
	internal Func<Task>? BeforeReadBack { get; set; }

	/// <summary>Test seam: wraps the local file as an upload reads it, to make a read fail or stall at a known point (a disk that fails cannot be had on demand).</summary>
	internal Func<Stream, Stream>? UploadSource { get; set; }

	/// <summary>Raised at most once when an open session loses its connection.</summary>
	public event EventHandler<SftpSessionFaultedEventArgs>? Faulted;

	/// <summary>Connects, verifies the host key, authenticates and opens the SFTP subsystem.</summary>
	/// <exception cref="SshHostKeyVerificationException">The host key is unknown, changed or not pinned. No credential was sent.</exception>
	/// <exception cref="SshConnectionFailedException">The connection could not be established, or the server has no SFTP subsystem.</exception>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled. All resources are released.</exception>
	public static async Task<SftpSession> ConnectAsync(SshConnectionOptions connection, SftpOptions? options = null, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(connection);
		connection.Validate();

		options ??= new SftpOptions();
		options.Validate();

		SftpSession session = new(connection, options);

		try
		{
			session._connection = await SshConnector.ConnectAsync(
				connection,
				info => new SftpClient(info)
				{
					OperationTimeout = options.OperationTimeout,
					BufferSize = (uint)options.BufferSize,
				},
				session.OnConnectionLost,
				cancellationToken).ConfigureAwait(false);

			session.InitialDirectory = session._connection.Client.WorkingDirectory;
			Volatile.Write(ref session._state, (int)SftpSessionState.Connected);
			SftpLog.Opened(session._logger, session._endpoint);

			return session;
		}
		catch
		{
			await session.DisposeAsync().ConfigureAwait(false);
			throw;
		}
	}

	/// <summary>
	/// Closes the session: whatever is waiting for the server stops waiting (it fails with <see cref="ObjectDisposedException"/>), and the connection is shut
	/// down. A connection that does not shut down in <see cref="DisposeTimeout"/> (a transfer is stuck in a socket send, which closing has to wait for) is
	/// left to finish in the background, as soon as the operating system lets go of it.
	/// </summary>
	public async ValueTask DisposeAsync()
	{
		if (Interlocked.Exchange(ref _state, (int)SftpSessionState.Closed) is (int)SftpSessionState.Closed)
			return;

		CancelLifetime();

		if (_connection is not null)
		{
			try
			{
				await _teardown.Value.WaitAsync(DisposeTimeout).ConfigureAwait(false);
			}
			catch (TimeoutException)
			{
				SftpLog.CloseTimedOut(_logger, _endpoint);
			}
		}

		SftpLog.Closed(_logger, _endpoint);
	}

	/// <summary>Shuts the SSH connection down. Never throws: it runs on its own, nobody awaits it for long, and a failing shutdown is not news.</summary>
	private void DisposeConnection()
	{
		try
		{
			_connection?.Dispose();
		}
		catch (Exception ex) when (IsFailureOfServerOrConnection(ex) || ex is ObjectDisposedException or InvalidOperationException)
		{
			Type errorType = ex.GetType();

			SftpLog.CleanupFailed(_logger, _endpoint, CleanupStep.Connection, errorType);
		}
	}

	/// <summary>Tells everything that waits for the server to stop waiting, from the thread pool: the continuations that this runs are not ours to run on the caller's thread.</summary>
	private void CancelLifetime()
		=> ThreadPool.UnsafeQueueUserWorkItem(static lifetime => lifetime.Cancel(), _lifetime, preferLocal: false);

	/// <summary>Called by whoever notices that the connection is gone (the library's error event, an operation that failed with it). Only the first call counts.</summary>
	internal void OnConnectionLost(Exception exception)
	{
		if (Fault(ConnectionLost(exception)))
			SftpLog.Faulted(_logger, _endpoint, exception.GetType());
	}

	/// <summary>
	/// Leaves "connected" once, for whichever thread notices the loss first. A session that is being closed, is closed or has faulted already is not
	/// reported (closing it is the caller's own decision, not a fault).
	/// </summary>
	/// <returns><see langword="true"/> when this call faulted the session.</returns>
	private bool Fault(SftpOperationException failure)
	{
		if (Interlocked.CompareExchange(ref _state, (int)SftpSessionState.Faulted, (int)SftpSessionState.Connected) is not (int)SftpSessionState.Connected)
			return false;

		CancelLifetime();
		RaiseFaulted(failure);

		return true;
	}

	/// <summary>Raises <see cref="Faulted"/>. It runs on a thread of SSH.NET or of the pool, where an exception of a subscriber would end the process, so one is logged and dropped.</summary>
	private void RaiseFaulted(SftpOperationException failure)
	{
		EventHandler<SftpSessionFaultedEventArgs>? handlers = Faulted;

		if (handlers is null)
			return;

		SftpSessionFaultedEventArgs arguments = new(failure);

		foreach (EventHandler<SftpSessionFaultedEventArgs> handler in handlers.GetInvocationList())
		{
#pragma warning disable CA1031 // Whatever a subscriber throws must not escape on a thread that is not the subscriber's.
			try
			{
				handler(this, arguments);
			}
			catch (Exception ex)
			{
				Type errorType = ex.GetType();

				SftpLog.FaultHandlerFailed(_logger, _endpoint, errorType);
			}
#pragma warning restore CA1031
		}
	}

	/// <summary>The client of a session that can be used, or the exception that says why not.</summary>
	private SftpClient BeginOperation(CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();

		switch (State)
		{
			case SftpSessionState.Closed:
				throw new ObjectDisposedException(nameof(SftpSession));
			case SftpSessionState.Faulted:
				throw ConnectionLost(null);
		}

		return _connection?.Client ?? throw new InvalidOperationException("The session is not connected.");
	}

	private SftpOperationException ConnectionLost(Exception? inner)
		=> ConnectionLostError(_endpoint, inner);

	private static SftpOperationException ConnectionLostError(HostEndpoint endpoint, Exception? inner)
		=> new(SftpFailureReason.ConnectionLost, $"The connection to SFTP server {endpoint} was lost.", null, inner);

	/// <summary>
	/// Runs one SSH.NET request and reports its failures as <see cref="SftpOperationException"/>. Local failures and cancellation pass through. The call
	/// returns at once when the caller cancels or the session ends; the request is left to finish in the background and its outcome is dropped.
	/// </summary>
	/// <param name="detachOnCancel">
	/// <see langword="false"/>: after a cancellation, wait for the operation to end as well. A transfer needs that, because its local files must not be
	/// closed while the library still writes to them; <see cref="TransferGuard"/> bounds the wait.
	/// </param>
	private async Task<T> InvokeAsync<T>(string? path, Func<SftpClient, Task<T>> operation, CancellationToken cancellationToken, bool detachOnCancel = true)
	{
		SftpClient client = BeginOperation(cancellationToken);

		using CancellationTokenSource ending = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);

		try
		{
			// On the pool: what the library's asynchronous calls do before their first await is a send under a lock, which the caller must not wait for.
			Task<T> request = Task.Run(() => operation(client), CancellationToken.None);

			return detachOnCancel
				? await request.WaitUnlessCanceledAsync(ending.Token).ConfigureAwait(false)
				: await request.ConfigureAwait(false);
		}
		catch (Exception ex) when (IsFailureOfServerOrConnection(ex))
		{
			throw Translate(ex, path);
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && _lifetime.IsCancellationRequested)
		{
			throw SessionEnded();
		}
	}

	private async Task InvokeAsync(string? path, Func<SftpClient, Task> operation, CancellationToken cancellationToken, bool detachOnCancel = true)
	{
		await InvokeAsync(
			path,
			async client =>
			{
				await operation(client).ConfigureAwait(false);
				return true;
			},
			cancellationToken,
			detachOnCancel).ConfigureAwait(false);
	}

	/// <summary>Runs one blocking SSH.NET call (the library has no asynchronous form of it). <see cref="InvokeAsync{T}"/> already runs it on a pool thread.</summary>
	private Task InvokeBlockingAsync(string? path, Action<SftpClient> operation, CancellationToken cancellationToken)
		=> InvokeAsync(
			path,
			client =>
			{
				operation(client);
				return Task.CompletedTask;
			},
			cancellationToken);

	/// <summary>Runs a bulk transfer under <see cref="TransferGuard"/>: it ends when it stalls, and a cancellation does not wait for the network.</summary>
	private Task InvokeTransferAsync(string path, TransferProgress progress, Func<SftpClient, CancellationToken, Task> transfer, CancellationToken cancellationToken)
		=> InvokeTransferAsync(path, progress, (client, stop, _) => transfer(client, stop), cancellationToken);

	/// <param name="transfer">Gets the token that fires on a cancellation (and when the transfer is given up) and the one that fires only when it is given up.</param>
	private async Task InvokeTransferAsync(string path, TransferProgress progress, Func<SftpClient, CancellationToken, CancellationToken, Task> transfer, CancellationToken cancellationToken)
	{
		BeginOperation(cancellationToken);

		using CancellationTokenSource ending = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);

		progress.Touch();

		try
		{
			await TransferGuard.RunAsync(
				(stop, forced) => InvokeAsync(path, client => transfer(client, stop, forced), stop, detachOnCancel: false),
				() => progress.LastActivity,
				StallLimit,
				CancelGracePeriod,
				Abandon,
				TimeProvider.System,
				ending.Token).ConfigureAwait(false);
		}
		catch (TransferStalledException)
		{
			throw State is SftpSessionState.Closed
				? new ObjectDisposedException(nameof(SftpSession))
				: new SftpOperationException(SftpFailureReason.OperationTimedOut, $"SFTP server {_endpoint} stopped answering during a transfer.", path);
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && _lifetime.IsCancellationRequested)
		{
			throw SessionEnded();
		}
	}

	/// <summary>
	/// The transfer is still inside SSH.NET, probably in a socket send that holds the locks closing the connection needs: the connection cannot be shut
	/// down in order and is treated as lost.
	/// </summary>
	private void Abandon(TransferAbandonReason reason)
	{
		if (Fault(new SftpOperationException(SftpFailureReason.OperationTimedOut, $"SFTP server {_endpoint} stopped answering.", null)))
			SftpLog.Abandoned(_logger, _endpoint, reason);

		// Starts the teardown. It ends as soon as SSH.NET lets go of the connection, and from then on nothing of the abandoned transfer is sent.
		_ = _teardown.Value;
	}

	/// <summary>What a call that was waiting when the session ended gets: it was closed by the caller, or it lost its connection.</summary>
	private Exception SessionEnded()
		=> State is SftpSessionState.Closed ? new ObjectDisposedException(nameof(SftpSession)) : ConnectionLost(null);

	/// <summary>
	/// True for what SSH.NET throws when the server or the connection fails (<see cref="NotSupportedException"/> is how it says that the server lacks
	/// an extension), and, once the caller has closed the session, for what a call in flight gets when its client is disposed under it (see
	/// <see cref="IsLeftoverOfClosing"/>). Local file problems (<see cref="IOException"/> and the like) and a cancellation
	/// (<see cref="OperationCanceledException"/> is none of these types: the library reports a canceled call as that) are not, and pass through
	/// unchanged. Pure: it runs inside an exception filter.
	/// </summary>
	internal bool IsFailureOfServerOrConnection(Exception exception)
		=> exception is SshException or SocketException or NotSupportedException || IsLeftoverOfClosing(exception);

	/// <summary>
	/// SSH.NET answers a call that races the disposal of its client with whatever of its state is already gone: a null reference inside an upload loop, a
	/// disposed object (an <see cref="InvalidOperationException"/> as well), an invalid state (seen against OpenSSH when a session was closed during a
	/// transfer). After the caller closed the session that is what closing it did, and <see cref="Translate"/> reports it as such. In an open session the
	/// same exceptions are bugs, and stay what they are.
	/// </summary>
	private bool IsLeftoverOfClosing(Exception exception)
		=> State is SftpSessionState.Closed && exception is NullReferenceException or InvalidOperationException;

	internal SftpOperationException Translate(Exception exception, string? path)
	{
		// The caller closed the session while an operation was running: that is not a failure of the server.
		if (State is SftpSessionState.Closed)
			throw new ObjectDisposedException(nameof(SftpSession), exception);

		SftpOperationException translated = MapException(exception, _endpoint, path);

		if (translated.Reason is SftpFailureReason.ConnectionLost)
			OnConnectionLost(exception);

		SftpLog.OperationFailed(_logger, _endpoint, translated.Reason);

		return translated;
	}

	/// <summary>
	/// What a failure of the library means for the caller. The messages name the server and never the path (they are safe to log); the path is
	/// available on the exception for the caller to show.
	/// </summary>
	internal static SftpOperationException MapException(Exception exception, HostEndpoint endpoint, string? path)
		=> exception switch
		{
			SftpPathNotFoundException => new SftpOperationException(SftpFailureReason.NotFound, "The path does not exist on the server.", path, exception),
			SftpPermissionDeniedException => new SftpOperationException(SftpFailureReason.PermissionDenied, "The server denied access to the path.", path, exception),
			SftpException sftp => MapStatus(sftp, endpoint, path),
			SshOperationTimeoutException => new SftpOperationException(SftpFailureReason.OperationTimedOut, $"SFTP server {endpoint} did not answer in time.", path, exception),
			SshConnectionException or SocketException => ConnectionLostError(endpoint, exception),
			NotSupportedException => new SftpOperationException(SftpFailureReason.Unsupported, $"SFTP server {endpoint} does not support the operation.", path, exception),
			_ => new SftpOperationException(SftpFailureReason.Failure, $"SFTP server {endpoint} reported a failure: {exception.GetType().Name}.", path, exception),
		};

	/// <summary>What the status code of a failed request means for the caller. The protocol has few codes; "failure" stands for many causes.</summary>
	internal static SftpOperationException MapStatus(SftpException exception, HostEndpoint endpoint, string? path)
	{
		return exception.StatusCode switch
		{
			SshNetStatusCode.NoSuchFile => new SftpOperationException(SftpFailureReason.NotFound, "The path does not exist on the server.", path, exception),
			SshNetStatusCode.PermissionDenied => new SftpOperationException(SftpFailureReason.PermissionDenied, "The server denied access to the path.", path, exception),
			SshNetStatusCode.OperationUnsupported => new SftpOperationException(SftpFailureReason.Unsupported, $"SFTP server {endpoint} does not support the operation.", path, exception),
			SshNetStatusCode.NoConnection or SshNetStatusCode.ConnectionLost => ConnectionLostError(endpoint, exception),
			_ => new SftpOperationException(SftpFailureReason.Failure, $"SFTP server {endpoint} reported a failure ({exception.StatusCode}).", path, exception),
		};
	}
}
