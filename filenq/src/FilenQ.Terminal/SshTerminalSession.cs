// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers;
using System.Net.Sockets;
using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace FilenQ.Terminal;

/// <summary>
/// A shell on an SSH server with a pseudo-terminal, on a connection of its own (the host key is verified before any credential is sent, by the same
/// code as for every other SSH connection of the application). Everything that comes from the server passes through <see cref="TerminalOutputBuffer"/>:
/// the SSH library delivers output on the one thread that also reads the socket, and that thread waits whenever the reader is more than
/// <see cref="SshTerminalOptions.OutputBufferLimit"/> bytes behind, so a program that prints without end is slowed down by the SSH window instead of
/// filling the memory. What is typed is sent on a pool thread (a send can wait for the server) and never reorders.
/// </summary>
/// <remarks>
/// The SSH protocol sends the exit code of a program, but the library does not hand it out: a program that ends is reported as
/// <see cref="TerminalEndReason.Closed"/>. A server that stops answering without closing the connection is noticed by the keep-alive of the
/// connection only (<see cref="SshConnectionOptions.KeepAliveInterval"/>).
/// </remarks>
public sealed class SshTerminalSession : ITerminalSession
{
	/// <summary>How much of the output is taken from the library at a time.</summary>
	private const int ReadChunkSize = 32 * 1024;

	/// <summary>How much of what is typed goes to the server at a time: a cancel stops between two of these.</summary>
	private const int WriteChunkSize = 32 * 1024;

	private const int ShellBufferSize = 32 * 1024;

	private readonly HostEndpoint _endpoint;
	private readonly ILogger _logger;
	private readonly TerminalOutputBuffer _output;
	private readonly ArrayPool<byte> _pool;
	private readonly TaskCompletionSource<TerminalEnd> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly BlockingCallGate _writeGate = new();
	private readonly BlockingCallGate _resizeGate = new();
	private readonly object _drainGate = new();
	private readonly Lazy<Task> _teardown;

	// Canceled when the session ends: what watches the connection stops. Not disposed on purpose, like the one of the SFTP session: it has no timer
	// and no wait handle, and a call that races the end must still be able to read its token.
	private readonly CancellationTokenSource _lifetime = new();

	private SshConnection<SshClient>? _connection;
	private ShellStream? _shell;
	private Task _watch = Task.CompletedTask;
	private long _size;
	private int _opened;
	private int _disposed;

	private SshTerminalSession(SshConnectionOptions connection, TerminalSize size, SshTerminalOptions options)
	{
		_endpoint = new HostEndpoint(connection.Host, connection.Port);
		_logger = connection.Logger ?? NullLogger.Instance;
		_pool = options.Pool;
		_output = new TerminalOutputBuffer(options.OutputBufferLimit, _pool);
		_size = Pack(size);

		Title = TerminalTitle.Format(connection.UserName, connection.Host, connection.Port);

		// Closing the connection blocks on the channel and the socket, so it never runs on the caller's thread.
		_teardown = new Lazy<Task>(() => Task.Run(DisposeConnection));
	}

	/// <inheritdoc/>
	public string Title { get; }

	/// <inheritdoc/>
	public TerminalSize Size
		=> Unpack(Volatile.Read(ref _size));

	/// <inheritdoc/>
	public Task<TerminalEnd> Completion
		=> _completion.Task;

	/// <summary>The algorithms the connection agreed on, for a display such as "legacy algorithms in use".</summary>
	public SshNegotiatedAlgorithms Negotiated
		=> _connection?.Negotiated ?? throw new InvalidOperationException("The session is not connected.");

	/// <summary>How long <see cref="DisposeAsync"/> waits for the connection to shut down; one that is stuck is left to finish in the background. Test seam: short.</summary>
	internal TimeSpan DisposeTimeout { get; set; } = TimeSpan.FromSeconds(10);

	/// <summary>How often the connection is looked at for a loss that the library did not announce. Test seam: settable until the session is open.</summary>
	internal TimeSpan WatchInterval { get; set; } = TimeSpan.FromMilliseconds(250);

	/// <summary>How long the library gets to announce a loss that the watch found, before the watch says so. Test seam: settable until the session is open.</summary>
	internal TimeSpan WatchGrace { get; set; } = TimeSpan.FromMilliseconds(300);

	/// <summary>What a resize does to the stream. Test seam: a test replaces it with a call that blocks, as the library does when the server does not answer.</summary>
	internal Action<ShellStream, TerminalSize> SendResize { get; set; } = static (shell, size) => shell.ChangeWindowSize((uint)size.Columns, (uint)size.Rows, 0, 0);

	/// <summary>
	/// What one chunk of typed text does to the stream: <see cref="Send"/>, which also gives the copy back to the pool. Test seam: a test replaces it with a call that
	/// records the chunk, fails or waits, as the library does when the connection is broken or the server does not answer. A replacement has to give the copy back.
	/// </summary>
	internal Action<ShellStream, byte[], int, ArrayPool<byte>, CancellationToken> SendChunk { get; set; } = Send;

	/// <summary>How what the stream holds is read into a chunk. Test seam: a test makes it fail, as a stream that is disposed in the middle of the read does.</summary>
	internal ShellRead ReadFromShell { get; set; } = static (shell, destination) => shell.Read(destination);

	/// <summary>Test seam: the most bytes that ever waited for the reader.</summary>
	internal long PeakBufferedBytes
		=> _output.PeakBufferedBytes;

	/// <summary>Test seam: the bytes that wait for the reader now.</summary>
	internal long BufferedBytes
		=> _output.BufferedBytes;

	/// <summary>Test seam: completes when the watch of the connection has stopped, which it does when the session ends.</summary>
	internal Task WatchTask
		=> Volatile.Read(ref _watch);

	/// <summary>Test seam: the SSH.NET stream itself, to cause what the library does by itself (a channel that vanishes without a word).</summary>
	internal ShellStream RawShell
		=> Volatile.Read(ref _shell) ?? throw new InvalidOperationException("The session is not open.");

	/// <summary>Test seam: the SSH.NET client itself.</summary>
	internal SshClient RawClient
		=> _connection?.Client ?? throw new InvalidOperationException("The session is not connected.");

	/// <summary>Connects, verifies the host key, authenticates and opens a shell with a pseudo-terminal of the given size.</summary>
	/// <exception cref="SshHostKeyVerificationException">The host key is unknown, changed or not pinned. No credential was sent.</exception>
	/// <exception cref="SshConnectionFailedException">The connection could not be established.</exception>
	/// <exception cref="TerminalException">The connection was fine but no terminal could be opened on it (the server refused it, or did not answer in time).</exception>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled. All resources are released.</exception>
	public static Task<SshTerminalSession> ConnectAsync(SshConnectionOptions connection, TerminalSize size, SshTerminalOptions? options = null, CancellationToken cancellationToken = default)
		=> ConnectAsync(connection, size, options, null, cancellationToken);

	/// <summary>The same, with a test seam: <paramref name="atStage"/> is awaited at each <see cref="OpeningStage"/>, with the session that is being opened.</summary>
	internal static async Task<SshTerminalSession> ConnectAsync(SshConnectionOptions connection, TerminalSize size, SshTerminalOptions? options, Func<SshTerminalSession, OpeningStage, Task>? atStage, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(connection);
		connection.Validate();
		TerminalSize.ThrowIfInvalid(size);

		options ??= new SshTerminalOptions();
		options.Validate();

		SshTerminalSession session = new(connection, size, options);

		try
		{
			session._connection = await SshConnector.ConnectAsync(
				connection,
				static info => new SshClient(info),
				session.OnConnectionLost,
				cancellationToken).ConfigureAwait(false);

			await session.OpenShellAsync(size, options, atStage, cancellationToken).ConfigureAwait(false);

			Volatile.Write(ref session._opened, 1);
			TerminalLog.Opened(session._logger, session._endpoint, size);

			return session;
		}
		catch
		{
			await session.DisposeAsync().ConfigureAwait(false);
			throw;
		}
	}

	/// <inheritdoc/>
	public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
		=> _output.ReadAsync(buffer, cancellationToken);

	/// <inheritdoc/>
	public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		ThrowIfEnded();

		if (data.IsEmpty)
			return;

		ShellStream shell = RawShell;

		// Ends the wait for the gate and for the server, whether the caller cancels or the session ends.
		using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
		CancellationToken token = stop.Token;
		Action<ShellStream, byte[], int, ArrayPool<byte>, CancellationToken> send = SendChunk;

		try
		{
			// The stream of the library has one write buffer and no lock around it: what is typed goes out one call at a time, and a call that was left
			// behind by a cancel is over before the next begins.
			using BlockingCallGate.Turn turn = await _writeGate.EnterAsync(token).ConfigureAwait(false);

			while (!data.IsEmpty)
			{
				token.ThrowIfCancellationRequested();
				ThrowIfEnded();

				ReadOnlyMemory<byte> chunk = data[..Math.Min(data.Length, WriteChunkSize)];

				data = data[chunk.Length..];

				// The send may outlive this call (a cancel does not stop the library), so it works on a copy of its own that it clears when it is done:
				// what was typed can be a password.
				byte[] copy = _pool.Rent(chunk.Length);
				int length = chunk.Length;

				chunk.CopyTo(copy);

				await turn.RunAsync(() => send(shell, copy, length, _pool, token), token).ConfigureAwait(false);
			}
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && _completion.Task.IsCompletedSuccessfully)
		{
			throw EndedError(_completion.Task.Result, _endpoint);
		}
		catch (Exception ex) when (IsFailureOfConnection(ex))
		{
			throw Translate(ex);
		}
	}

	/// <inheritdoc/>
	public async ValueTask ResizeAsync(TerminalSize size, CancellationToken cancellationToken = default)
	{
		TerminalSize.ThrowIfInvalid(size);
		cancellationToken.ThrowIfCancellationRequested();
		ThrowIfEnded();

		ShellStream shell = RawShell;

		using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
		CancellationToken token = stop.Token;

		try
		{
			// Two resizes that overtake each other would leave the server with the older size.
			using BlockingCallGate.Turn turn = await _resizeGate.EnterAsync(token).ConfigureAwait(false);

			ThrowIfEnded();

			// The size is recorded by the call itself: one that was left behind by a cancel still reaches the program, and then it is the size it has.
			await turn.RunAsync(() => ResizeStream(shell, size, token), token).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && _completion.Task.IsCompletedSuccessfully)
		{
			throw EndedError(_completion.Task.Result, _endpoint);
		}
		catch (Exception ex) when (IsFailureOfConnection(ex))
		{
			throw Translate(ex);
		}
	}

	/// <summary>
	/// Sends a size to the server, on a pool thread, and records it as the size of the session once it has been sent. A cancel that came while the call waited for a
	/// thread stops it before anything is sent. Test seam, like <see cref="Send"/>.
	/// </summary>
	internal void ResizeStream(ShellStream shell, TerminalSize size, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		SendResize(shell, size);
		Volatile.Write(ref _size, Pack(size));
	}

	/// <summary>
	/// Ends the session: the reader gets no more output, and the connection is shut down, which makes the server hang up the program in the terminal.
	/// A connection that does not shut down in <see cref="DisposeTimeout"/> is left to finish in the background.
	/// </summary>
	public async ValueTask DisposeAsync()
	{
		if (Interlocked.Exchange(ref _disposed, 1) is 1)
			return;

		_ = TryEnd(TerminalEndReason.Disposed);

		// Also for a session that ended before: whatever is still queued is dropped, and a producer that waits for room is let go.
		_output.Abort();

		if (_connection is not null)
		{
			try
			{
				await _teardown.Value.WaitAsync(DisposeTimeout).ConfigureAwait(false);
			}
			catch (TimeoutException)
			{
				TerminalLog.CloseTimedOut(_logger, _endpoint);
			}
		}
	}

	private async Task OpenShellAsync(TerminalSize size, SshTerminalOptions options, Func<SshTerminalSession, OpeningStage, Task>? atStage, CancellationToken cancellationToken)
	{
		SshClient client = _connection?.Client ?? throw new InvalidOperationException("The session is not connected.");

		if (atStage is not null)
			await atStage(this, OpeningStage.Connected).ConfigureAwait(false);

		// IUTF8 lets the line editing of the terminal driver treat a multi-byte character as one (backspace removes all of it).
		Dictionary<TerminalModes, uint> modes = new() { [TerminalModes.IUTF8] = 1 };

		// Opening a shell is a few round trips of the SSH protocol, and the library blocks for them: off the caller's thread, and bounded by a timeout
		// of its own, which the connection's timeout does not cover.
		Task<ShellStream> open = Task.Run(
			() =>
			{
				ShellStream created = client.CreateShellStream(options.TerminalName, (uint)size.Columns, (uint)size.Rows, 0, 0, ShellBufferSize, modes);

				// As early as the library hands it out, before this thread is done: a program that ends at once makes the server close the channel and then
				// the connection within moments, and what tells the two ends apart (see OnConnectionLost) is this stream.
				Volatile.Write(ref _shell, created);

				return created;
			},
			CancellationToken.None);

		ShellStream shell;

		try
		{
			shell = await open.WaitAsync(options.OpenTimeout, cancellationToken).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			SshConnector.ObserveAbandoned(open);
			throw;
		}
		catch (TimeoutException ex)
		{
			SshConnector.ObserveAbandoned(open);

			throw new TerminalException(TerminalFailureReason.TimedOut, $"The server {_endpoint} did not open a terminal in time.", ex);
		}
		catch (Exception ex) when (IsFailureOfConnection(ex))
		{
			Type errorType = ex.GetType();

			TerminalLog.Refused(_logger, _endpoint, errorType);

			throw TranslateOpenFailure(ex, _endpoint);
		}

		if (atStage is not null)
			await atStage(this, OpeningStage.ShellCreated).ConfigureAwait(false);

		shell.DataReceived += OnDataReceived;
		shell.Closed += OnClosed;

		// Output that arrived before the handler was attached waits in the stream and is not announced again. Nobody reads yet, so this must not wait for room.
		Drain(waitForRoom: false);

		Volatile.Write(ref _watch, WatchAsync());

		if (atStage is not null)
			await atStage(this, OpeningStage.Subscribed).ConfigureAwait(false);
	}

	/// <summary>Takes what the library has received and queues it. The one place that reads the stream, so that the output keeps its order.</summary>
	private void Drain(bool waitForRoom)
	{
		ShellStream shell = RawShell;

		lock (_drainGate)
		{
			// Only the holder of the lock reads, so what DataAvailable promises is there when Read is called, and Read does not wait.
			while (shell.DataAvailable)
			{
				byte[] chunk = _pool.Rent(ReadChunkSize);
				int read;

				try
				{
					read = ReadFromShell(shell, chunk.AsSpan(0, ReadChunkSize));
				}
				catch
				{
					_pool.Return(chunk, clearArray: true);
					throw;
				}

				// The queue owns the chunk from here on, and a read of 0 queues nothing and gives it back.
				_output.Write(chunk, read, waitForRoom);
			}
		}
	}

	private void OnDataReceived(object? sender, ShellDataEventArgs e)
	{
		// The bytes of the event are not used: the stream has them too, and reading them there, in one place, keeps the order.
		DrainSafely();
	}

	private void OnClosed(object? sender, EventArgs e)
	{
		// The server closed the channel: the program ended. The library raises this on a thread of its own, after the last output was delivered.
		DrainSafely();

		_ = TryEnd(TerminalEndReason.Closed);
	}

	/// <summary>
	/// Called by whoever notices that the connection is gone (the library's error event, an operation that failed with it). Only the first call counts.
	/// A connection that breaks after the stream was closed is the aftermath of a program that ended (the server hangs up after the last channel is
	/// closed), not a loss: the library closes the stream when the server closes the channel, and only later notices that the connection is gone.
	/// A connection that breaks under an open stream is a loss.
	/// </summary>
	internal void OnConnectionLost(Exception exception)
	{
		bool channelWasClosed = Volatile.Read(ref _shell) is { CanWrite: false };

		if (!TryEnd(channelWasClosed ? TerminalEndReason.Closed : TerminalEndReason.ConnectionLost))
			return;

		if (!channelWasClosed)
		{
			Type errorType = exception.GetType();

			TerminalLog.ConnectionLost(_logger, _endpoint, errorType);
		}
	}

	/// <summary>Runs on a thread of the SSH library, where an exception that escapes would end the loop that receives from the server: it ends the session instead.</summary>
	private void DrainSafely()
	{
#pragma warning disable CA1031 // See the summary: nothing may escape on this thread.
		try
		{
			// While the session is being opened nobody can read yet, and a producer that waited for room then would wait for the one who is waiting for it.
			Drain(waitForRoom: Volatile.Read(ref _opened) is 1);
		}
		catch (Exception ex)
		{
			Type errorType = ex.GetType();

			TerminalLog.InternalFailure(_logger, _endpoint, errorType);

			_ = TryEnd(TerminalEndReason.Failed);
		}
#pragma warning restore CA1031
	}

	/// <summary>
	/// The library tells about a channel that the server closed and about a connection that broke, but not about one that the server closed with a
	/// disconnect message: it disposes the stream and says nothing. The stream and the connection are looked at, and a loss that nobody announced in
	/// <see cref="WatchGrace"/> is announced here.
	/// </summary>
	private async Task WatchAsync()
	{
		CancellationToken token = _lifetime.Token;

		try
		{
			using PeriodicTimer timer = new(WatchInterval);

			do
			{
				if (Volatile.Read(ref _shell) is { CanWrite: true } && IsConnected())
					continue;

				await Task.Delay(WatchGrace, token).ConfigureAwait(false);

				// Output that the library still holds is output that was received before the end.
				DrainSafely();

				// A connection that is gone is a loss; a stream that was closed on a connection that is still there is a program that ended.
				_ = TryEnd(IsConnected() ? TerminalEndReason.Closed : TerminalEndReason.ConnectionLost);

				return;
			}
			while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false));
		}
		catch (OperationCanceledException)
		{
			// The session ended by itself.
		}
	}

	/// <summary>Whether the connection is up; a connection that was disposed is not. Test seam.</summary>
	internal bool IsConnected()
	{
		try
		{
			return _connection?.Client.IsConnected ?? false;
		}
		catch (ObjectDisposedException)
		{
			return false;
		}
	}

	/// <summary>
	/// Sends one chunk to the server, on a pool thread, and gives the copy back to the pool cleared. A cancel that came while the call waited for a thread
	/// stops it before anything is sent. The library keeps the bytes in its own buffer until flushed, so the flush is part of the send.
	/// </summary>
	internal static void Send(ShellStream shell, byte[] copy, int length, ArrayPool<byte> pool, CancellationToken cancellationToken)
	{
		try
		{
			cancellationToken.ThrowIfCancellationRequested();

			shell.Write(copy.AsSpan(0, length));
			shell.Flush();
		}
		finally
		{
			pool.Return(copy, clearArray: true);
		}
	}

	/// <summary>Leaves "open" once, for whichever thread notices the end first. The reader is told that no more output comes (or, for a disposal, that nothing is left).</summary>
	/// <returns><see langword="true"/> when this call ended the session.</returns>
	private bool TryEnd(TerminalEndReason reason)
	{
		if (!_completion.TrySetResult(new TerminalEnd(reason)))
			return false;

		if (reason is TerminalEndReason.Disposed)
			_output.Abort();
		else
			_output.Complete();

		ThreadPool.UnsafeQueueUserWorkItem(static lifetime => lifetime.Cancel(), _lifetime, preferLocal: false);

		if (Volatile.Read(ref _opened) is 1)
			TerminalLog.Ended(_logger, _endpoint, reason);

		return true;
	}

	/// <summary>Says why a call cannot go on if the session has ended; nothing if it is open.</summary>
	private void ThrowIfEnded()
	{
		if (!_completion.Task.IsCompletedSuccessfully)
			return;

		throw EndedError(_completion.Task.Result, _endpoint);
	}

	/// <summary>What a call that needs a running terminal fails with once the session has ended. Pure.</summary>
	internal static Exception EndedError(TerminalEnd end, HostEndpoint endpoint, Exception? inner = null)
	{
		return end.Reason switch
		{
			TerminalEndReason.Disposed => new ObjectDisposedException(nameof(SshTerminalSession)),
			TerminalEndReason.ConnectionLost => new TerminalException(TerminalFailureReason.ConnectionLost, $"The connection to {endpoint} was lost.", inner),
			TerminalEndReason.Failed => new TerminalException(TerminalFailureReason.Failed, "The terminal failed.", inner),
			_ => new TerminalException(TerminalFailureReason.Closed, "The terminal has ended.", inner),
		};
	}

	/// <summary>
	/// What a call that failed on the stream or the connection means. A stream that is disposed is a terminal that ended: the library says so first, and
	/// the event that ends the session follows within moments. Any other failure means the connection broke, which also ends the session, unless
	/// something else ended it before: then that is the reason.
	/// </summary>
	internal Exception Translate(Exception exception)
	{
		if (exception is ObjectDisposedException)
		{
			return _completion.Task.IsCompletedSuccessfully
				? EndedError(_completion.Task.Result, _endpoint, exception)
				: new TerminalException(TerminalFailureReason.Closed, "The terminal has ended.", exception);
		}

		OnConnectionLost(exception);

		// The session has ended now: by this call, or by whatever was first.
		return EndedError(_completion.Task.Result, _endpoint, exception);
	}

	/// <summary>What a failure while the terminal was being opened means. Pure.</summary>
	internal static TerminalException TranslateOpenFailure(Exception exception, HostEndpoint endpoint)
	{
		return exception switch
		{
			SshConnectionException or SocketException or IOException => new TerminalException(TerminalFailureReason.ConnectionLost, $"The connection to {endpoint} was lost while a terminal was opened.", exception),
			SshOperationTimeoutException => new TerminalException(TerminalFailureReason.TimedOut, $"The server {endpoint} did not open a terminal in time.", exception),
			SshException => new TerminalException(TerminalFailureReason.Refused, $"The server {endpoint} does not give this login a terminal.", exception),
			_ => new TerminalException(TerminalFailureReason.Failed, $"A terminal on {endpoint} could not be opened.", exception),
		};
	}

	/// <summary>
	/// A failure of the library or the connection, as opposed to a defect of ours. Disposed objects, invalid states and null references come from a call
	/// that raced the end of the session, which the library answers with whatever of its state is gone already.
	/// </summary>
	internal bool IsFailureOfConnection(Exception exception)
		=> exception is SshException or SocketException or IOException or ObjectDisposedException
			|| (_completion.Task.IsCompleted && exception is InvalidOperationException or NullReferenceException);

	/// <summary>Shuts the stream and the connection down. Never throws: it runs on its own, nobody awaits it for long, and a failing shutdown is not news.</summary>
	private void DisposeConnection()
	{
		ShellStream? shell = Volatile.Read(ref _shell);

		if (shell is not null)
		{
			shell.DataReceived -= OnDataReceived;
			shell.Closed -= OnClosed;
		}

		CleanUp(shell);
		CleanUp(_connection);
	}

	/// <summary>Disposes one resource of the shutdown; whatever it throws is logged by its type only. Test seam: the library's objects do not fail on demand.</summary>
	internal void CleanUp(IDisposable? resource)
	{
#pragma warning disable CA1031 // Nothing is left to do about a failing shutdown, and nothing may escape from this thread.
		try
		{
			resource?.Dispose();
		}
		catch (Exception ex)
		{
			Type errorType = ex.GetType();

			TerminalLog.CleanupFailed(_logger, _endpoint, errorType);
		}
#pragma warning restore CA1031
	}

	private static long Pack(TerminalSize size)
		=> ((long)size.Columns << 32) | (uint)size.Rows;

	private static TerminalSize Unpack(long packed)
		=> new((int)(packed >> 32), (int)(packed & 0xFFFFFFFF));
}
