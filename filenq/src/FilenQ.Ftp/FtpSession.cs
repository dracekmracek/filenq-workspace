// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using FluentFTP;
using FluentFTP.Exceptions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilenQ.Ftp;

public enum FtpSessionState
{
	/// <summary>The session is usable.</summary>
	Connected,

	/// <summary>The connection was lost, or a call left it in a state that cannot be continued. Every operation fails with <see cref="FtpFailureReason.ConnectionLost"/>; open a new session to continue.</summary>
	Faulted,

	Closed,
}

public sealed class FtpSessionFaultedEventArgs(FtpOperationException exception) : EventArgs
{
	public FtpOperationException Exception { get; } = exception;
}

/// <summary>What the server said it can do, as far as the library uses it.</summary>
[Flags]
public enum FtpServerFeatures
{
	None = 0,

	/// <summary>A machine-readable listing (<c>MLSD</c>, <c>MLST</c>): exact times in UTC, a precise kind of each entry.</summary>
	MachineListing = 1,

	/// <summary>The size of a file by name (<c>SIZE</c>).</summary>
	Size = 2,

	/// <summary>The modification time of a file by name, in UTC (<c>MDTM</c>).</summary>
	ModifiedTime = 4,

	/// <summary>Setting the modification time of a file (<c>MFMT</c>).</summary>
	SetModifiedTime = 8,

	/// <summary>Continuing a transfer from an offset (<c>REST STREAM</c>).</summary>
	Resume = 16,

	/// <summary>Names in UTF-8.</summary>
	Utf8 = 32,
}

/// <summary>
/// A connection to an FTP or FTPS server. The certificate of an encrypted connection is checked before any credential is sent and the data connections of a
/// transfer are encrypted as well (<see cref="FtpEncryption"/>); the session never adds a certificate to the trusted ones, which is the caller's decision after a person
/// looked at it (<see cref="FtpCertificateException"/>).
/// </summary>
/// <remarks>
/// <para>
/// The protocol has one conversation per connection, so a session does one thing at a time: a call made while another is running waits for it. A transfer of a big file
/// therefore blocks the browsing of the same session; use a session of its own for it. Paths are absolute remote paths with <c>/</c> separators (<see cref="FtpPath"/>; start from <see cref="InitialDirectory"/>).
/// A path that the client library would not send as written is refused with an <see cref="ArgumentException"/>, and a name like that in a listing is not returned (<see cref="FtpPath.IsValidName"/>): such a name
/// is a backslash, which the library takes for a separator, or white space at the end, which it cuts off, and either would name another file than the one meant.
/// </para>
/// <para>
/// A call that is canceled returns at once. A request that had begun is left to finish in the background, so its outcome is not known to the caller (a delete that was
/// canceled may still happen); a request that had not begun is not made. A server that vanishes, or answers too late, turns the session
/// <see cref="FtpSessionState.Faulted"/>: it raises <see cref="Faulted"/> once and fails every later call. It does not reconnect by itself.
/// </para>
/// <para>
/// A data connection always goes to the address of the control connection. The address that a server names in its reply to <c>PASV</c> is ignored, so a server cannot make the
/// client connect to another machine; a server that offers neither <c>EPSV</c> nor a usable <c>PASV</c> cannot be used.
/// </para>
/// </remarks>
public sealed partial class FtpSession : IAsyncDisposable
{
	// Not a public state: the session object is only handed out once it is connected.
	private const int Opening = -1;

	private readonly string _endpoint;
	private readonly ILogger _logger;
	private readonly FtpOptions _options;
	private readonly FtpEncryption _encryption;
	private readonly FtpCertificateValidator _validator;
	private readonly AsyncFtpClient _client;
	private readonly SemaphoreSlim _gate = new(1, 1);
	private readonly Lazy<Task> _teardown;

	// Canceled when the session faults or closes: whatever waits for the server stops waiting. Not disposed on purpose: it has no timer and no
	// wait handle, and a call that races the closing must still be able to read its token.
	private readonly CancellationTokenSource _lifetime = new();

	// The call of a canceled transfer that is still ending in the background: an upload removes its temporary file when it has. Closing the session gives it a moment to do so.
	private Task? _windingDown;

	private int _state = Opening;

	private FtpSession(FtpConnectionOptions connection, FtpOptions options)
	{
		_endpoint = FormatEndpoint(connection.Host, connection.EffectivePort);
		_logger = connection.Logger ?? NullLogger.Instance;
		_options = options;
		_encryption = connection.Encryption;
		_validator = new FtpCertificateValidator(connection.CertificateName, connection.RootCertificates, connection.TrustedCertificateFingerprints, requirePinned: connection.RequirePinnedCertificate);
		_client = CreateClient(connection, options, _validator);

		// Closing the connection says goodbye to the server and waits for the socket, so it never runs on the caller's thread.
		_teardown = new Lazy<Task>(() => Task.Run(DisposeClient));
	}

	/// <summary>The server as <c>host:port</c>.</summary>
	public string Endpoint
		=> _endpoint;

	public FtpSessionState State
		=> (FtpSessionState)Volatile.Read(ref _state);

	/// <summary>True when the control connection is inside TLS. Always true for a session opened with <see cref="FtpEncryption.Explicit"/> or <see cref="FtpEncryption.Implicit"/>.</summary>
	public bool IsEncrypted { get; private set; }

	/// <summary>The folder the server starts in, usually the user's home folder (an absolute path).</summary>
	public string InitialDirectory { get; private set; } = FtpPath.Root;

	/// <summary>What the server said it can do.</summary>
	public FtpServerFeatures Features { get; private set; }

	/// <summary>Raised at most once when an open session loses its connection or is given up.</summary>
	public event EventHandler<FtpSessionFaultedEventArgs>? Faulted;

	/// <summary>How long <see cref="DisposeAsync"/> waits for the connection to shut down; a connection that is stuck is left to finish in the background. Test seam: short.</summary>
	internal TimeSpan DisposeTimeout { get; set; } = TimeSpan.FromSeconds(5);

	/// <summary>How long <see cref="DisposeAsync"/> waits for a canceled upload to finish removing its temporary file, when the session is still in order. Test seam: short.</summary>
	internal TimeSpan WindDownGrace { get; set; } = TimeSpan.FromSeconds(5);

	/// <summary>Test seam: the client library's own client, to pin down what the library does by itself.</summary>
	internal AsyncFtpClient RawClient
		=> _client;

	/// <summary>Connects, encrypts, checks the certificate, logs in and learns what the server can do.</summary>
	/// <exception cref="FtpCertificateException">The certificate of the server was not accepted. No credential was sent.</exception>
	/// <exception cref="FtpOperationException">
	/// The server does not offer the encryption (<see cref="FtpFailureReason.EncryptionNotAvailable"/>; no credential was sent), could not be reached
	/// (<see cref="FtpFailureReason.ConnectionFailed"/>), did not answer in time (<see cref="FtpFailureReason.OperationTimedOut"/>), or refused the login (<see cref="FtpFailureReason.LoginFailed"/>).
	/// </exception>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled. All resources are released.</exception>
	public static async Task<FtpSession> ConnectAsync(FtpConnectionOptions connection, FtpOptions? options = null, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(connection);
		connection.Validate();

		options ??= new FtpOptions();
		options.Validate();

		FtpSession session = new(connection, options);

		try
		{
			await session.OpenAsync(connection, cancellationToken).ConfigureAwait(false);

			return session;
		}
		catch
		{
			await session.DisposeAsync().ConfigureAwait(false);
			throw;
		}
	}

	internal static string FormatEndpoint(string host, int port)
		=> host.Contains(':', StringComparison.Ordinal) && host[0] is not '[' ? $"[{host}]:{port}" : $"{host}:{port}";

	/// <summary>
	/// Builds the client with every setting that matters for safety said out loud, so that none of it depends on what the library defaults to: the encryption, the check
	/// of every certificate by the validator (the library's own accept-anything switch stays off), TLS 1.2 or later, no clear text after the login, and no certificate
	/// of ours offered to the server. Internal so that a test can read the settings: some of them (the protocols that a server could be made to speak, what the library would write into a log) cannot be told by
	/// what a session does on a machine that has only servers of today.
	/// </summary>
	internal static AsyncFtpClient CreateClient(FtpConnectionOptions connection, FtpOptions options, FtpCertificateValidator validator)
	{
		AsyncFtpClient client = new(connection.Host, new NetworkCredential(connection.UserName, connection.Password), connection.EffectivePort);
		FtpConfig config = client.Config;

		bool encrypted = connection.Encryption is not FtpEncryption.None;

		config.EncryptionMode = connection.Encryption switch
		{
			FtpEncryption.Explicit => FtpEncryptionMode.Explicit,
			FtpEncryption.Implicit => FtpEncryptionMode.Implicit,
			_ => FtpEncryptionMode.None,
		};
		config.DataConnectionEncryption = encrypted;
		config.EncryptAuthenticationOnly = false;
		config.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;
		config.ValidateAnyCertificate = false;
		config.ValidateCertificateRevocation = false;

		int connectMilliseconds = (int)connection.ConnectTimeout.TotalMilliseconds;
		int operationMilliseconds = (int)options.OperationTimeout.TotalMilliseconds;

		config.ConnectTimeout = connectMilliseconds;
		config.DataConnectionConnectTimeout = connectMilliseconds;
		config.ReadTimeout = operationMilliseconds;
		config.DataConnectionReadTimeout = operationMilliseconds;
		config.SocketKeepAlive = true;
		config.TransferChunkSize = options.BufferSize;
		config.LocalFileBufferSize = options.BufferSize;

		// A lost connection is the end of the session (Faulted), never a reason for the library to connect again by itself in the middle of a conversation.
		config.SelfConnectMode = FtpSelfConnectMode.Never;
		config.SslSessionLength = 0;

		// The library's sanitizer is for callers that pass on text they do not control, and it changes names: it decodes %XX (so that "100%25.txt" becomes "100%.txt" and another file is addressed), turns
		// backslashes into slashes, refuses a name with ";" or "&" in it as a shell command and one with characters that look like spoofing. A file manager has to address the names that exist.
		// What a command injection needs, a control character or a line break, is refused by FtpPath before any path reaches the library (tests: FtpPathInjectionTests).
		config.SanitizeMode = FtpSanitize.Disabled;

		config.Noop = options.KeepAliveInterval > TimeSpan.Zero;
		config.NoopInterval = (int)options.KeepAliveInterval.TotalMilliseconds;

		config.LogHost = false;
		config.LogUserName = false;
		config.LogPassword = false;

		client.ValidateCertificate += (_, e) => AcceptCertificate(validator, e);

		return client;
	}

	/// <summary>
	/// The answer to the question of the library whether the certificate of a connection is to be trusted: what the validator says, which for a data connection includes that it shows the certificate of the
	/// control connection. Nothing is accepted for another reason.
	/// </summary>
	internal static void AcceptCertificate(FtpCertificateValidator validator, FtpSslValidationEventArgs e)
		=> e.Accept = validator.Evaluate(e.Certificate, e.Chain, e.IsDataConnection).Accepted;

	private async Task OpenAsync(FtpConnectionOptions connection, CancellationToken cancellationToken)
	{
		using CancellationTokenSource connecting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
		connecting.CancelAfter(connection.ConnectTimeout);

		try
		{
			await _client.Connect(connecting.Token).WaitUnlessCanceledAsync(connecting.Token).ConfigureAwait(false);

			if (_encryption is not FtpEncryption.None && !_client.IsEncrypted)
			{
				// The library has not been seen to get here (it fails when TLS is refused); this stops a login that went on in the clear should it ever do.
				FtpLog.EncryptionNotOffered(_logger, _endpoint);
				throw new FtpOperationException(FtpFailureReason.EncryptionNotAvailable, $"FTP server {_endpoint} does not offer the encryption that was asked for.");
			}

			IsEncrypted = _client.IsEncrypted;
			Features = ReadFeatures();
			string dataConnection = ChooseDataConnection();
			InitialDirectory = await ReadInitialDirectoryAsync(connecting.Token).ConfigureAwait(false);

			TouchActivity();
			Volatile.Write(ref _state, (int)FtpSessionState.Connected);
			FtpLog.Opened(_logger, _endpoint, IsEncrypted, dataConnection);
			StartKeepAlive();
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
		{
			throw new FtpOperationException(FtpFailureReason.OperationTimedOut, $"FTP server {_endpoint} did not answer in time while the connection was being made.");
		}
		catch (Exception ex) when (ex is not (OperationCanceledException or FtpOperationException))
		{
			throw TranslateConnectFailure(ex);
		}
	}

	private FtpOperationException TranslateConnectFailure(Exception exception)
	{
		if (_validator.LastRejected is { } rejected)
		{
			if (rejected.Certificate is { } certificate)
				FtpLog.CertificateRefused(_logger, _endpoint, certificate.FingerprintSha256, rejected.Problems);

			return new FtpCertificateException(rejected.Certificate, rejected.Problems, $"The certificate of FTP server {_endpoint} was not accepted ({rejected.Problems}).", exception);
		}

		FtpOperationException translated = exception switch
		{
			// What failed before there was a conversation: no connection could be made, or the encryption could not be set up.
			SocketException or TimeoutException => new FtpOperationException(FtpFailureReason.ConnectionFailed, $"No connection to FTP server {_endpoint} could be made.", null, exception),
			AuthenticationException => new FtpOperationException(FtpFailureReason.EncryptionNotAvailable, $"The encryption with FTP server {_endpoint} could not be set up.", null, exception),

			// A server that refuses the commands that set up the encryption (AUTH, PBSZ, PROT) is a server that does not offer it, whatever code it refuses with.
			FtpCommandException when IsEncryptionCommand(_client.LastReply.Command) => FtpErrors.FromReply(_client.LastReply, _endpoint, null, FtpFailureReason.EncryptionNotAvailable),
			_ => FtpErrors.FromException(exception, _endpoint, null),
		};

		if (translated.Reason is FtpFailureReason.ConnectionLost)
			translated = new FtpOperationException(FtpFailureReason.ConnectionFailed, $"No connection to FTP server {_endpoint} could be made.", null, exception);

		if (translated.Reason is FtpFailureReason.EncryptionNotAvailable)
			FtpLog.EncryptionNotOffered(_logger, _endpoint);

		return translated;
	}

	private static bool IsEncryptionCommand(string? command)
		=> command is not null && (command.StartsWith("AUTH", StringComparison.OrdinalIgnoreCase) || command.StartsWith("PBSZ", StringComparison.OrdinalIgnoreCase) || command.StartsWith("PROT", StringComparison.OrdinalIgnoreCase));

	private FtpServerFeatures ReadFeatures()
	{
		FtpServerFeatures features = FtpServerFeatures.None;

		if (_client.HasFeature(FtpCapability.MLST))
			features |= FtpServerFeatures.MachineListing;

		if (_client.HasFeature(FtpCapability.SIZE))
			features |= FtpServerFeatures.Size;

		if (_client.HasFeature(FtpCapability.MDTM))
			features |= FtpServerFeatures.ModifiedTime;

		if (_client.HasFeature(FtpCapability.MFMT))
			features |= FtpServerFeatures.SetModifiedTime;

		if (_client.HasFeature(FtpCapability.REST))
			features |= FtpServerFeatures.Resume;

		if (_client.HasFeature(FtpCapability.UTF8))
			features |= FtpServerFeatures.Utf8;

		return features;
	}

	/// <summary>
	/// Data connections go to the address of the control connection: <c>EPSV</c> when the server offers it (its reply carries a port and no address), otherwise <c>PASV</c> with the
	/// address of its reply ignored. The library's default asks for <c>PASV</c> when <c>EPSV</c> fails, and then connects to whatever address the reply names.
	/// </summary>
	private string ChooseDataConnection()
	{
		bool extended = _client.HasFeature(FtpCapability.EPSV) || _client.SocketRemoteEndPoint?.AddressFamily is AddressFamily.InterNetworkV6;

		_client.Config.DataConnectionType = extended ? FtpDataConnectionType.EPSV : FtpDataConnectionType.PASVEX;

		return extended ? "EPSV" : "PASV (address of the reply ignored)";
	}

	private async Task<string> ReadInitialDirectoryAsync(CancellationToken cancellationToken)
	{
		string directory = await _client.GetWorkingDirectory(cancellationToken).ConfigureAwait(false);

		return directory.Length > 0 && FtpPath.IsAbsolute(directory) && !FtpPath.HasControlCharacter(directory) ? directory : FtpPath.Root;
	}

	/// <summary>
	/// Closes the session: whatever is waiting for the server stops waiting (it fails with <see cref="ObjectDisposedException"/>), and the connection is shut
	/// down. A connection that does not shut down in <see cref="DisposeTimeout"/> is left to finish in the background. A canceled upload that is still removing its
	/// temporary file gets <see cref="WindDownGrace"/> to finish first, so that cancelling and closing at once does not leave the file on the server.
	/// </summary>
	public async ValueTask DisposeAsync()
	{
		await WaitForWindDownAsync().ConfigureAwait(false);

		if (Interlocked.Exchange(ref _state, (int)FtpSessionState.Closed) is (int)FtpSessionState.Closed)
			return;

		CancelLifetime();

		try
		{
			await _teardown.Value.WaitAsync(DisposeTimeout).ConfigureAwait(false);
		}
		catch (TimeoutException)
		{
			FtpLog.CloseTimedOut(_logger, _endpoint);
		}

		FtpLog.Closed(_logger, _endpoint);
	}

	/// <summary>
	/// Waits, for at most <see cref="WindDownGrace"/>, for the canceled transfer whose caller has gone. Only a session that is in order can still remove anything: one that ended with the
	/// cancel (a download does) has nothing to wait for.
	/// </summary>
	private async Task WaitForWindDownAsync()
	{
		if (Volatile.Read(ref _windingDown) is not { IsCompleted: false } winding || State is not FtpSessionState.Connected)
			return;

		using CancellationTokenSource waiting = new();

		_ = await Task.WhenAny(winding, Task.Delay(WindDownGrace, waiting.Token)).ConfigureAwait(false);

		// The timer goes with the wait, whichever way it ended.
		await waiting.CancelAsync().ConfigureAwait(false);
	}

	/// <summary>Shuts the connection down. Never throws: it runs on its own, nobody awaits it for long, and a failing shutdown is not news.</summary>
	private void DisposeClient()
	{
		try
		{
			_client.Dispose();
		}
		catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or InvalidOperationException or NullReferenceException or FtpException)
		{
			Type errorType = ex.GetType();

			FtpLog.CleanupFailed(_logger, _endpoint, "connection", errorType);
		}
	}

	/// <summary>Tells everything that waits for the server to stop waiting, from the thread pool: the continuations that this runs are not ours to run on the caller's thread.</summary>
	private void CancelLifetime()
		=> ThreadPool.UnsafeQueueUserWorkItem(static lifetime => lifetime.Cancel(), _lifetime, preferLocal: false);

	/// <summary>
	/// Leaves "connected" once, for whichever thread notices the loss first. A session that is being closed, is closed or has faulted already is not reported (closing
	/// it is the caller's own decision, not a fault). The connection is shut down in the background: it cannot be continued, whatever state the conversation was in.
	/// </summary>
	/// <param name="failure">What ended the session.</param>
	/// <param name="scope">The call whose failure it was, when it was one.</param>
	/// <returns><see langword="true"/> when this call faulted the session.</returns>
	private bool Fault(FtpOperationException failure, CallScope? scope = null)
	{
		if (Interlocked.CompareExchange(ref _state, (int)FtpSessionState.Faulted, (int)FtpSessionState.Connected) is not (int)FtpSessionState.Connected)
			return false;

		// Before the lifetime is canceled: the call that wakes up because of the cancellation looks at it.
		scope?.CausedFault = true;
		CancelLifetime();
		_ = _teardown.Value;
		RaiseFaulted(failure);

		return true;
	}

	/// <summary>Raises <see cref="Faulted"/>. It runs on a thread of the pool, where an exception of a subscriber would end the process, so one is logged and dropped.</summary>
	private void RaiseFaulted(FtpOperationException failure)
	{
		EventHandler<FtpSessionFaultedEventArgs>? handlers = Faulted;

		if (handlers is null)
			return;

		FtpSessionFaultedEventArgs arguments = new(failure);

		foreach (EventHandler<FtpSessionFaultedEventArgs> handler in handlers.GetInvocationList())
		{
#pragma warning disable CA1031 // Whatever a subscriber throws must not escape on a thread that is not the subscriber's.
			try
			{
				handler(this, arguments);
			}
			catch (Exception ex)
			{
				Type errorType = ex.GetType();

				FtpLog.FaultHandlerFailed(_logger, _endpoint, errorType);
			}
#pragma warning restore CA1031
		}
	}

	/// <summary>What one call knows about itself while it runs.</summary>
	internal sealed class CallScope
	{
		private readonly Lock _gate = new();
		private bool _finished;
		private FtpOperationException? _stall;

		/// <summary>The caller's token. A request of many steps looks at it between the steps; the library is not given it, because a command that is left unfinished leaves its reply to be read by the next.</summary>
		public CancellationToken Caller { get; init; }

		/// <summary>True when the failure of this call ended the session. Set before the session cancels what waits for the server, so a call that wakes up because of that can tell whether it is the one whose failure is the answer.</summary>
		public volatile bool CausedFault;

		/// <summary>True when the failure that the operation is about to throw is one of the local file, which is not a failure of the server and reaches the caller as it is.</summary>
		public volatile bool IsLocalFailure;

		public bool IsFinished
		{
			get
			{
				lock (_gate)
					return _finished;
			}
		}

		/// <summary>Set when the call was given up because nothing moved.</summary>
		public FtpOperationException? Stall
		{
			get
			{
				lock (_gate)
					return _stall;
			}
		}

		/// <summary>The operation has ended, however it ended: it can not be given up any more.</summary>
		public void Finish()
		{
			lock (_gate)
				_finished = true;
		}

		/// <returns><see langword="false"/> when the operation ended first.</returns>
		public bool TryStall(FtpOperationException failure)
		{
			lock (_gate)
			{
				if (_finished)
					return false;

				_stall = failure;

				return true;
			}
		}
	}

	/// <summary>How long a transfer may stay silent, and a request that its caller has given up may go on, beyond <see cref="FtpOptions.OperationTimeout"/> before it is ended: the library's own limit for what it reads is the timeout, and it should be the one to speak first.</summary>
	private static readonly TimeSpan StallGrace = TimeSpan.FromSeconds(2);

	/// <summary>Throws unless the session can be used.</summary>
	private void BeginOperation(CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();

		switch (State)
		{
			case FtpSessionState.Closed:
				throw new ObjectDisposedException(nameof(FtpSession));
			case FtpSessionState.Faulted:
				throw ConnectionLost(null);
		}
	}

	private FtpOperationException ConnectionLost(Exception? inner)
		=> new(FtpFailureReason.ConnectionLost, $"The connection to FTP server {_endpoint} was lost.", null, inner);

	/// <summary>What a call that was waiting when the session ended gets: it was closed by the caller, or it lost its connection.</summary>
	private Exception SessionEnded()
		=> State is FtpSessionState.Closed ? new ObjectDisposedException(nameof(FtpSession)) : ConnectionLost(null);

	/// <summary>
	/// Runs one request, or a few that belong together, on the connection, after the call that is using it has ended, and reports its failures as <see cref="FtpOperationException"/>.
	/// The call returns at once when the caller cancels or the session ends; a request that had begun is left to finish in the background (it holds the connection until it has), and
	/// its outcome is dropped. Canceling while the call still waits for the connection stops it from ever beginning.
	/// </summary>
	private Task<T> RunAsync<T>(string? path, Func<AsyncFtpClient, CancellationToken, Task<T>> operation, CancellationToken cancellationToken)
		=> RunAsync(path, (client, _, token) => operation(client, token), watch: null, stopWithCaller: false, cancellationToken);

	/// <param name="watch">The progress of a transfer: the call is ended, and the session with it, when nothing moves for <see cref="FtpOptions.OperationTimeout"/> (plus a short grace) while the call holds the connection.</param>
	/// <param name="stopWithCaller">The operation gets a token that is canceled when the caller cancels as well, so that a transfer that is running stops. Otherwise the operation does not hear of the caller's cancellation: the call returns at once and the request finishes in the background.</param>
	private async Task<T> RunAsync<T>(
		string? path,
		Func<AsyncFtpClient, CallScope, CancellationToken, Task<T>> operation,
		TransferProgress? watch,
		bool stopWithCaller,
		CancellationToken cancellationToken)
	{
		BeginOperation(cancellationToken);

		using CancellationTokenSource ending = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
		CallScope scope = new() { Caller = cancellationToken };

		// On the pool: what the library's asynchronous calls do before their first await may be a blocking send, which the caller must not wait for.
		Task<T> work = Task.Run(() => RunGatedAsync(path, operation, scope, watch, stopWithCaller, cancellationToken), CancellationToken.None);

		try
		{
			return await work.WaitUnlessCanceledAsync(ending.Token).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && !stopWithCaller)
		{
			// The caller is let go at once, the request is not.
			_ = EndGivenUpRequestAsync(work, scope);

			throw;
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && stopWithCaller)
		{
			// The caller is let go at once and the transfer is told to stop; it ends in order in the background, and closing the session waits for it for a moment.
			if (!work.IsCompleted)
				Volatile.Write(ref _windingDown, work);

			throw;
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && _lifetime.IsCancellationRequested)
		{
			// A transfer that stopped moving data is given up without waiting for it: it may be stuck in the library for as long as the operating system keeps the connection.
			if (scope.Stall is { } stall)
				throw stall;

			// The call whose own failure ended the session gets that failure, which is about to arrive and says more than that the connection was lost.
			if (scope.CausedFault)
				return await work.ConfigureAwait(false);

			throw SessionEnded();
		}
	}

	private async Task RunAsync(string? path, Func<AsyncFtpClient, CancellationToken, Task> operation, CancellationToken cancellationToken)
	{
		await RunAsync(
			path,
			async (client, token) =>
			{
				await operation(client, token).ConfigureAwait(false);
				return true;
			},
			cancellationToken).ConfigureAwait(false);
	}

	private async Task<T> RunGatedAsync<T>(
		string? path,
		Func<AsyncFtpClient, CallScope, CancellationToken, Task<T>> operation,
		CallScope scope,
		TransferProgress? watch,
		bool stopWithCaller,
		CancellationToken callerToken)
	{
		await _gate.WaitAsync(callerToken).ConfigureAwait(false);

		try
		{
			// The session may have ended while this call waited for its turn.
			BeginOperation(CancellationToken.None);

			await CheckIdleConnectionAsync().ConfigureAwait(false);

			using CancellationTokenSource? stop = stopWithCaller ? CancellationTokenSource.CreateLinkedTokenSource(callerToken, _lifetime.Token) : null;

			if (watch is not null)
			{
				// The wait for the turn is not part of the transfer: the clock starts when the transfer does.
				watch.Touch();
				_ = WatchTransferAsync(watch, scope);
			}

			try
			{
				return await operation(_client, scope, stop?.Token ?? _lifetime.Token).ConfigureAwait(false);
			}
			finally
			{
				scope.Finish();
			}
		}
		catch (Exception ex) when (!scope.IsLocalFailure && IsFailureOfServerOrConnection(ex))
		{
			throw Translate(ex, path, scope);
		}
		finally
		{
			TouchActivity();
			_gate.Release();
		}
	}

	/// <summary>
	/// Ends a transfer in which nothing has moved for <see cref="FtpOptions.OperationTimeout"/> plus a short grace. The data connection of the library has a limit for what it reads and none for what it
	/// writes: a server that stops taking the data of an upload would hold the call (and the closing of the session) for as long as the operating system keeps the connection, many minutes. The session
	/// faults and the call returns; what is stuck in the library is left to end by itself.
	/// </summary>
	private async Task WatchTransferAsync(TransferProgress watch, CallScope scope)
	{
		TimeSpan limit = _options.OperationTimeout + StallGrace;

		TimeSpan remaining;

		while (!scope.IsFinished && (remaining = limit - watch.Silence) > TimeSpan.Zero)
		{
			// A finished transfer is noticed within a second, which is all the watch needs to be told.
			await Task.Delay(remaining < TimeSpan.FromSeconds(1) ? remaining : TimeSpan.FromSeconds(1)).ConfigureAwait(false);
		}

		if (scope.IsFinished)
			return;

		FtpOperationException failure = new(FtpFailureReason.OperationTimedOut, $"FTP server {_endpoint} stopped moving data.");

		if (!scope.TryStall(failure))
			return;

		if (Fault(failure, scope))
			FtpLog.TransferStalled(_logger, _endpoint);
	}

	/// <summary>
	/// Ends the session when a request that its caller has given up is still going on <see cref="FtpOptions.OperationTimeout"/> plus a short grace later. The limit of the library for what it reads covers a
	/// server that falls silent, not one that never stops sending, and a listing is held in memory by the library until it ends: a listing that does not end would fill the memory of the client, and keep the
	/// connection, long after the caller went away. A request that ends in time is left alone, and the session goes on.
	/// </summary>
	private async Task EndGivenUpRequestAsync(Task work, CallScope scope)
	{
		using CancellationTokenSource waiting = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);

		await Task.WhenAny(work, Task.Delay(_options.OperationTimeout + StallGrace, waiting.Token)).ConfigureAwait(false);

		// The timer goes with the wait, whichever way it ended.
		await waiting.CancelAsync().ConfigureAwait(false);

		if (work.IsCompleted || _lifetime.IsCancellationRequested)
			return;

		FtpOperationException failure = new(FtpFailureReason.OperationTimedOut, $"FTP server {_endpoint} did not end a request that was given up.");

		if (!scope.TryStall(failure))
			return;

		if (Fault(failure, scope))
			FtpLog.GivenUpRequestEnded(_logger, _endpoint);
	}

	/// <summary>
	/// True for what the client library throws when the server or the connection fails, and, once the caller has closed the session, for what a call in flight gets when its client is
	/// disposed under it. Cancellation and our own exceptions are not, and pass through unchanged. Pure: it runs inside an exception filter.
	/// </summary>
	internal static bool IsFailureOfServerOrConnection(Exception exception)
		=> exception switch
		{
			FtpOperationException or OperationCanceledException or ObjectDisposedException { ObjectName: nameof(FtpSession) } => false,
			FtpException or TimeoutException or IOException or SocketException or AuthenticationException => true,
			ObjectDisposedException or NullReferenceException or InvalidOperationException => true,
			_ => false,
		};

	/// <summary>
	/// Whether the library still has its connection. It has not when its own keep-alive found the server gone and disconnected: from then on it fails every request, whatever it is, with one plain
	/// exception ("a reconnect is needed but forbidden") that says nothing about a lost connection, and the session would go on being "connected" while nothing can be done with it.
	/// </summary>
	private bool IsLibraryConnected()
	{
		try
		{
			return _client.IsConnected;
		}
		catch (Exception ex) when (ex is ObjectDisposedException or NullReferenceException or InvalidOperationException)
		{
			// The connection is being shut down by the teardown of a session that has just ended.
			return false;
		}
	}

	internal FtpOperationException Translate(Exception exception, string? path, CallScope? scope = null)
	{
		// The caller closed the session while an operation was running: that is not a failure of the server.
		if (State is FtpSessionState.Closed)
			throw new ObjectDisposedException(nameof(FtpSession), exception);

		FtpOperationException translated = FtpErrors.FromException(exception, _endpoint, path, IsLibraryConnected());

		// A conversation that lost an answer, or timed out waiting for one, cannot be taken up again: the next reply could belong to this request.
		if (translated.Reason is FtpFailureReason.ConnectionLost or FtpFailureReason.OperationTimedOut && Fault(translated, scope))
			FtpLog.Faulted(_logger, _endpoint, exception.GetType());

		FtpLog.OperationFailed(_logger, _endpoint, translated.Reason);

		return translated;
	}
}
