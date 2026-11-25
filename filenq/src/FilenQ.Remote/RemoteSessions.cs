// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles;
using FilenQ.Sftp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilenQ.Remote;

/// <summary>
/// The open sessions (SFTP or FTP) of an application, one login at a time: the shared session that browsing and small operations use (opened on first use,
/// replaced by the next lease when it was lost), and sessions of their own for big transfers (bounded, closed when the transfer is done), so that a
/// large upload does not make a folder listing wait behind it.
/// </summary>
/// <remarks>
/// <para>
/// A login is asked about its host key, user name, password and passphrase once, by the first connection. What the person typed and the server
/// accepted is kept (<see cref="RemoteCredentialCache"/>) for the later connections of the same login, which then need no question; a password that the
/// server refuses is forgotten and asked again. <see cref="DisconnectAsync"/> closes a login and forgets its secrets.
/// </para>
/// <para>
/// Concurrent leases of the same login share one connection attempt, and the person is asked once. A caller that cancels does not cancel the others.
/// Nothing reconnects by itself: a lost shared session is replaced when somebody asks for the next lease, and a lost transfer session fails its transfer.
/// </para>
/// </remarks>
public sealed class RemoteSessions : IAsyncDisposable
{
	/// <summary>The default for <see cref="RemoteSessionsOptions.MaxTransferSessions"/>.</summary>
	public const int DefaultMaxTransferSessions = 3;

	/// <summary>The largest <see cref="RemoteSessionsOptions.MaxTransferSessions"/>: servers limit the connections of one user.</summary>
	public const int MaxTransferSessionsLimit = 16;

	private static readonly TimeSpan DisposeWait = TimeSpan.FromSeconds(15);

	/// <summary>How many times in a row a lease takes a session that was lost as soon as it was made before it gives up: a server that drops every connection it accepts is not asked for ever.</summary>
	internal const int MaxLostOnArrival = 3;

	private readonly RemoteConnector _connector;
	private readonly RemoteSessionsOptions _options;
	private readonly int _maxTransferSessions;
	private readonly ILogger _logger;
	private readonly object _gate = new();
	private readonly Dictionary<string, Login> _logins = new(StringComparer.Ordinal);
	private readonly List<Task> _closing = [];
	private bool _disposed;

	public RemoteSessions(RemoteConnector connector, RemoteSessionsOptions? options = null, ILogger? logger = null)
	{
		ArgumentNullException.ThrowIfNull(connector);

		options ??= new RemoteSessionsOptions();
		options.Validate();

		_connector = connector;
		_options = options;
		_maxTransferSessions = options.MaxTransferSessions;
		_logger = logger ?? NullLogger.Instance;
	}

	/// <summary>Raised when an open session loses its connection, on a thread that is not the caller's. A handler that throws is logged and ignored.</summary>
	public event EventHandler<RemoteSessionLostEventArgs>? SessionLost;

	/// <summary>Test seam: runs when a connection (of the shared session or of a transfer) was made and before it is put to use, to close the login at exactly that moment.</summary>
	internal Func<IRemoteFileSession, Task>? AfterConnected { get; set; }

	/// <summary>Test seam: runs when the connection that a lease waited for is complete and before the lease is counted on the session, to close the login at exactly that moment.</summary>
	internal Func<Task>? AfterAttemptCompleted { get; set; }

	/// <summary>Test seam: runs in the background closing of a session that was lost or replaced, before the session is disposed, to make that closing take as long as the test needs.</summary>
	internal Func<IRemoteFileSession, Task>? BeforeClosedInBackground { get; set; }

	/// <summary>Test seam: the cache that holds what was typed for the login right now (<see langword="null"/> when the login is not known), to check that what a closed login held is emptied.</summary>
	internal RemoteCredentialCache? CredentialsOf(RemoteTarget target)
	{
		lock (_gate)
			return _logins.TryGetValue(target.Key, out Login? login) ? login.Credentials : null;
	}

	/// <summary>
	/// Leases the shared session of a login: browsing and small operations. It is opened when there is none, and replaced when the last one was lost.
	/// The first lease of a login asks what has to be asked.
	/// </summary>
	/// <exception cref="RemoteConnectionException">The connection could not be made; see <see cref="RemoteConnectionFailure"/>.</exception>
	/// <exception cref="OperationCanceledException">The token was canceled, the person canceled a question, or the login was closed meanwhile.</exception>
	/// <exception cref="ObjectDisposedException">The object was disposed.</exception>
	public async ValueTask<RemoteSessionLease> LeaseBrowsingAsync(RemoteTarget target, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(target);

		(_, SharedSession shared) = await AcquireSharedAsync(target, cancellationToken).ConfigureAwait(false);

		return new RemoteSessionLease(target, shared.Session, isTransfer: false, () => ReleaseSharedAsync(shared));
	}

	/// <summary>
	/// Leases a session of its own, for one big transfer or a series of them. It needs no question once the login is open. At most
	/// <see cref="RemoteSessionsOptions.MaxTransferSessions"/> are open per login; a further lease waits for one to end.
	/// </summary>
	/// <exception cref="RemoteConnectionException">The connection could not be made; see <see cref="RemoteConnectionFailure"/>.</exception>
	/// <exception cref="OperationCanceledException">The token was canceled, the person canceled a question, or the login was closed meanwhile.</exception>
	/// <exception cref="ObjectDisposedException">The object was disposed.</exception>
	public async ValueTask<RemoteSessionLease> LeaseTransferAsync(RemoteTarget target, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(target);

		// Whatever has to be asked is asked once, by the shared session's connection; the one that follows then needs no question.
		(Login login, SharedSession shared) = await AcquireSharedAsync(target, cancellationToken).ConfigureAwait(false);
		await ReleaseSharedAsync(shared).ConfigureAwait(false);

		RemoteCredentialCache credentials;
		int generation;

		lock (_gate)
		{
			ObjectDisposedException.ThrowIf(_disposed, this);
			credentials = login.Credentials;
			generation = login.Generation;
		}

		await login.TransferGate.WaitAsync(cancellationToken).ConfigureAwait(false);

		IRemoteFileSession? session = null;

		try
		{
			// The login may have been closed while this call waited for a place: it is not opened again, and nobody is asked for what was forgotten.
			lock (_gate)
			{
				if (_disposed || login.Generation != generation)
					throw new OperationCanceledException("The login was closed while the session was waited for.");
			}

			session = await _connector.ConnectFilesAsync(target, _options, credentials, cancellationToken).ConfigureAwait(false);

			if (AfterConnected is { } afterConnected)
				await afterConnected(session).ConfigureAwait(false);

			bool abandoned;

			lock (_gate)
			{
				abandoned = _disposed || login.Generation != generation;

				if (!abandoned)
					login.Transfers.Add(session);
			}

			if (abandoned)
				throw new OperationCanceledException("The login was closed while the session was being opened.");

			Watch(login, session, isTransfer: true);
			string protocol = RemoteLog.Name(session.Protocol);
			string endpoint = Describe(target, session);
			RemoteLog.SessionOpened(_logger, endpoint, protocol, "transfer");

			IRemoteFileSession opened = session;
			session = null;

			return new RemoteSessionLease(target, opened, isTransfer: true, () => ReleaseTransferAsync(login, opened));
		}
		catch
		{
			if (session is not null)
			{
				lock (_gate)
					login.Transfers.Remove(session);

				await session.DisposeAsync().ConfigureAwait(false);
			}

			login.TransferGate.Release();

			throw;
		}
	}

	/// <summary>
	/// Closes every session of a login at once, whether or not it is leased (a lease then fails on its next use), stops a connection that is being made, and
	/// forgets what was typed for the login. The next lease asks again.
	/// </summary>
	/// <returns><see langword="true"/> when the login had a session or a connection in progress.</returns>
	public async ValueTask<bool> DisconnectAsync(RemoteTarget target)
	{
		ArgumentNullException.ThrowIfNull(target);

		List<IRemoteFileSession> toClose = [];
		Attempt? toCancel;
		RemoteCredentialCache forgotten;

		lock (_gate)
		{
			if (_disposed || !_logins.TryGetValue(target.Key, out Login? login))
				return false;

			(toCancel, forgotten) = Detach(login, toClose);
		}

		forgotten.Clear();
		CancelQuietly(toCancel);
		await CloseAllAsync(toClose).ConfigureAwait(false);

		if (toClose.Count > 0)
		{
			string protocol = RemoteLog.Name(toClose[0].Protocol);
			string endpoint = Describe(target, toClose[0]);
			RemoteLog.LoginClosed(_logger, endpoint, protocol, toClose.Count);
		}

		return toClose.Count > 0 || toCancel is not null;
	}

	/// <summary>What is open, for a status display.</summary>
	public IReadOnlyList<RemoteLoginInfo> GetLogins()
	{
		lock (_gate)
		{
			return _logins.Values
				.Where(login => login.Shared is not null || login.Connecting is not null || login.Transfers.Count > 0)
				.Select(login => new RemoteLoginInfo(login.Target, login.Shared is not null, login.Connecting is not null, login.Transfers.Count))
				.ToArray();
		}
	}

	/// <summary>Closes everything and stops every connection that is being made. Whatever is leased fails on its next use.</summary>
	public async ValueTask DisposeAsync()
	{
		List<IRemoteFileSession> toClose = [];
		List<Attempt> attempts = [];
		List<RemoteCredentialCache> caches = [];

		lock (_gate)
		{
			if (_disposed)
				return;

			_disposed = true;

			foreach (Login login in _logins.Values)
			{
				(Attempt? attempt, RemoteCredentialCache cache) = Detach(login, toClose);
				caches.Add(cache);

				if (attempt is not null)
					attempts.Add(attempt);
			}
		}

		foreach (RemoteCredentialCache cache in caches)
			cache.Clear();

		foreach (Attempt attempt in attempts)
			CancelQuietly(attempt);

		await CloseAllAsync(toClose).ConfigureAwait(false);

		// A connection that was being made notices the end and closes what it opened; wait for it, and for the closings that are still going on.
		List<Task> pending = [.. attempts.Select(attempt => attempt.Completion.Task)];

		lock (_gate)
			pending.AddRange(_closing);

		await WaitQuietlyAsync(pending, DisposeWait).ConfigureAwait(false);
	}

	/// <summary>Takes everything of a login out of the books (under the lock) and returns what has to be closed and canceled outside of it.</summary>
	private static (Attempt? Attempt, RemoteCredentialCache Forgotten) Detach(Login login, List<IRemoteFileSession> toClose)
	{
		login.Generation++;

		if (login.Shared is { } shared)
		{
			shared.Retired = true;
			shared.CloseRequested = true;
			toClose.Add(shared.Session);
			login.Shared = null;
		}

		toClose.AddRange(login.Transfers);
		login.Transfers.Clear();

		Attempt? attempt = login.Connecting;
		login.Connecting = null;

		// A connection that was already being made keeps the old cache: what it stores there is dropped with it.
		RemoteCredentialCache forgotten = login.Credentials;
		login.Credentials = new RemoteCredentialCache();

		return (attempt, forgotten);
	}

	private Login GetOrAdd(RemoteTarget target)
	{
		if (!_logins.TryGetValue(target.Key, out Login? login))
		{
			login = new Login(target, _maxTransferSessions);
			_logins.Add(target.Key, login);
		}

		return login;
	}

	/// <summary>Returns the shared session of a login with a lease counted on it, connecting when there is none that works.</summary>
	private async ValueTask<(Login Login, SharedSession Shared)> AcquireSharedAsync(RemoteTarget target, CancellationToken cancellationToken)
	{
		int lostOnArrival = 0;

		while (true)
		{
			cancellationToken.ThrowIfCancellationRequested();

			Login login;
			Attempt attempt;
			Attempt? started = null;
			SharedSession? stale = null;
			RemoteCredentialCache credentials;
			int generation;

			lock (_gate)
			{
				ObjectDisposedException.ThrowIf(_disposed, this);

				login = GetOrAdd(target);

				if (login.Shared is { } current)
				{
					if (current.Session.State is RemoteSessionState.Connected)
					{
						current.Leases++;

						return (login, current);
					}

					stale = current;
				}

				if (login.Connecting is null)
					started = login.Connecting = new Attempt(cancellationToken);

				attempt = login.Connecting;
				credentials = login.Credentials;
				generation = login.Generation;
			}

			if (stale is not null)
				Retire(login, stale);

			if (started is not null)
				_ = RunAttemptAsync(login, target, started, credentials, generation);

			SharedSession shared;

			try
			{
				shared = await attempt.Completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
			}
			catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && attempt.OwnerCanceled)
			{
				// The caller that started this connection gave up; this one still wants a session.
				continue;
			}

			if (AfterAttemptCompleted is { } afterAttemptCompleted)
				await afterAttemptCompleted().ConfigureAwait(false);

			lock (_gate)
			{
				if (!shared.Retired)
				{
					shared.Leases++;

					return (login, shared);
				}

				// Closed by Disconnect or Dispose, not lost: asking again would open a connection that nobody wants any more.
				ObjectDisposedException.ThrowIf(_disposed, this);

				if (login.Generation != generation)
					throw new OperationCanceledException("The login was closed while the session was being leased.");
			}

			// Lost before this caller got to it: look again, but not for ever with a server that drops every connection it accepts.
			if (++lostOnArrival >= MaxLostOnArrival)
				throw new RemoteConnectionException(RemoteConnectionFailure.ConnectionFailed, "The connection was lost again and again as soon as it was made.", target.Server);
		}
	}

	/// <summary>
	/// Makes the connection of an attempt and hands it to everybody who waits for it. It never throws: a failure is the result the waiters get. The attempt
	/// leaves the books before it completes, so that a caller that sees the failure and asks again starts a new one.
	/// </summary>
	private async Task RunAttemptAsync(Login login, RemoteTarget target, Attempt attempt, RemoteCredentialCache credentials, int generation)
	{
		IRemoteFileSession? session = null;
		Exception? failure = null;

		try
		{
			session = await _connector.ConnectFilesAsync(target, _options, credentials, attempt.Token).ConfigureAwait(false);

			if (AfterConnected is { } afterConnected)
				await afterConnected(session).ConfigureAwait(false);
		}
#pragma warning disable CA1031 // Every failure of the connection is the result that the waiters receive.
		catch (Exception ex)
#pragma warning restore CA1031
		{
			failure = ex;
		}

		SharedSession? shared = null;

		lock (_gate)
		{
			if (ReferenceEquals(login.Connecting, attempt))
				login.Connecting = null;

			if (failure is null && session is not null && !_disposed && login.Generation == generation)
			{
				shared = new SharedSession(session);
				login.Shared = shared;
			}
		}

		attempt.Dispose();

		if (session is not null && shared is null)
		{
			await session.DisposeAsync().ConfigureAwait(false);
			failure ??= new OperationCanceledException("The login was closed while the connection was being made.");
		}

		if (shared is not null)
		{
			Watch(login, shared);
			string protocol = RemoteLog.Name(session!.Protocol);
			string endpoint = Describe(target, session);
			RemoteLog.SessionOpened(_logger, endpoint, protocol, "shared");
			attempt.Completion.TrySetResult(shared);

			return;
		}

		attempt.Completion.TrySetException(failure!);
	}

	/// <summary>Takes a session that failed or was replaced out of use; it is closed when nobody holds a lease on it (or right away when nobody does).</summary>
	private void Retire(Login login, SharedSession shared)
	{
		bool close;

		lock (_gate)
		{
			shared.Retired = true;

			if (ReferenceEquals(login.Shared, shared))
				login.Shared = null;

			close = CloseWhenUnused(shared);
		}

		if (close)
			CloseInBackground(shared.Session);
	}

	private async ValueTask ReleaseSharedAsync(SharedSession shared)
	{
		bool close;

		lock (_gate)
		{
			shared.Leases--;
			close = CloseWhenUnused(shared);
		}

		if (close)
			await shared.Session.DisposeAsync().ConfigureAwait(false);
	}

	/// <summary>Decides, under the lock, that a retired session without leases is closed (once).</summary>
	private static bool CloseWhenUnused(SharedSession shared)
	{
		if (!shared.Retired || shared.Leases > 0 || shared.CloseRequested)
			return false;

		shared.CloseRequested = true;

		return true;
	}

	private async ValueTask ReleaseTransferAsync(Login login, IRemoteFileSession session)
	{
		lock (_gate)
			login.Transfers.Remove(session);

		try
		{
			await session.DisposeAsync().ConfigureAwait(false);
		}
		finally
		{
			login.TransferGate.Release();
		}
	}

	private void Watch(Login login, SharedSession shared)
	{
		IRemoteFileSession session = shared.Session;
		session.Faulted += (_, e) => OnFaulted(login, shared, session, isTransfer: false, e.Exception);

		// A session that was lost before the handler was in place raises nothing later.
		if (session.State is not RemoteSessionState.Connected)
			OnFaulted(login, shared, session, isTransfer: false, new RemoteFileException(RemoteFailureReason.ConnectionLost, "The connection was lost."));
	}

	private void Watch(Login login, IRemoteFileSession session, bool isTransfer)
	{
		session.Faulted += (_, e) => OnFaulted(login, shared: null, session, isTransfer, e.Exception);

		if (session.State is not RemoteSessionState.Connected)
			OnFaulted(login, shared: null, session, isTransfer, new RemoteFileException(RemoteFailureReason.ConnectionLost, "The connection was lost."));
	}

	/// <summary>Runs on a thread of SSH.NET or of the pool: nothing here blocks, and nothing runs under the lock that calls out.</summary>
	private void OnFaulted(Login login, SharedSession? shared, IRemoteFileSession session, bool isTransfer, RemoteFileException failure)
	{
		if (shared is not null)
			Retire(login, shared);

		string protocol = RemoteLog.Name(session.Protocol);
		string endpoint = Describe(login.Target, session);
		RemoteLog.SessionLost(_logger, endpoint, protocol, isTransfer ? "transfer" : "shared");

		EventHandler<RemoteSessionLostEventArgs>? handlers = SessionLost;

		if (handlers is null)
			return;

		RemoteSessionLostEventArgs arguments = new(login.Target, isTransfer, failure);

		foreach (EventHandler<RemoteSessionLostEventArgs> handler in handlers.GetInvocationList())
		{
#pragma warning disable CA1031 // Whatever a subscriber throws must not escape on a thread that is not the subscriber's.
			try
			{
				handler(this, arguments);
			}
			catch (Exception ex)
			{
				Type errorType = ex.GetType();

				RemoteLog.SessionLostHandlerFailed(_logger, endpoint, errorType);
			}
#pragma warning restore CA1031
		}
	}

	/// <summary>The server of a session as the other lines of the log write it: the endpoint of the login, and the session's own words when the login has none.</summary>
	private static string Describe(RemoteTarget target, IRemoteFileSession session)
		=> target.Server?.ToString() ?? session.Endpoint;

	private void CloseInBackground(IRemoteFileSession session)
	{
		// DisposeAsync does not throw; it can take a while when a connection is stuck, and it is never done on the thread that noticed the loss.
		Func<IRemoteFileSession, Task>? before = BeforeClosedInBackground;
		Task closing = Task.Run(async () =>
		{
			if (before is not null)
				await before(session).ConfigureAwait(false);

			await session.DisposeAsync().ConfigureAwait(false);
		});

		lock (_gate)
		{
			_closing.RemoveAll(task => task.IsCompleted);
			_closing.Add(closing);
		}
	}

	private static Task CloseAllAsync(List<IRemoteFileSession> sessions)
		=> Task.WhenAll(sessions.Select(session => session.DisposeAsync().AsTask()));

	private static void CancelQuietly(Attempt? attempt)
	{
		try
		{
			attempt?.Cancel();
		}
		catch (ObjectDisposedException)
		{
			// The attempt finished and let go of its token already.
		}
	}

	/// <summary>Waits for work to end, for at most <paramref name="limit"/>: a question that a user interface does not take back must not keep the application from closing.</summary>
	private static async Task WaitQuietlyAsync(List<Task> tasks, TimeSpan limit)
	{
#pragma warning disable CA1031 // Only the end of the work is of interest here; its outcome went to whoever waited for it.
		try
		{
			await Task.WhenAll(tasks).WaitAsync(limit).ConfigureAwait(false);
		}
		catch (Exception)
		{
		}
#pragma warning restore CA1031
	}

	/// <summary>The shared session of a login and who is using it; the fields are guarded by the lock of the owner.</summary>
	private sealed class SharedSession(IRemoteFileSession session)
	{
		public IRemoteFileSession Session { get; } = session;

		public int Leases { get; set; }

		public bool Retired { get; set; }

		public bool CloseRequested { get; set; }
	}

	/// <summary>A connection that is being made. Everybody who needs the login's shared session meanwhile waits for it.</summary>
	private sealed class Attempt(CancellationToken owner) : IDisposable
	{
		private readonly CancellationTokenSource _cancellation = CancellationTokenSource.CreateLinkedTokenSource(owner);

		public TaskCompletionSource<SharedSession> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

		/// <summary>Canceled when the one who started the attempt cancels, or when the login is closed.</summary>
		public CancellationToken Token
			=> _cancellation.Token;

		/// <summary>True when the caller that started the attempt gave up (as opposed to the login being closed).</summary>
		public bool OwnerCanceled
			=> owner.IsCancellationRequested;

		public void Cancel()
			=> _cancellation.Cancel();

		public void Dispose()
			=> _cancellation.Dispose();
	}

	private sealed class Login(RemoteTarget target, int maxTransferSessions)
	{
		public RemoteTarget Target { get; } = target;

		public RemoteCredentialCache Credentials { get; set; } = new();

		public SemaphoreSlim TransferGate { get; } = new(maxTransferSessions, maxTransferSessions);

		public SharedSession? Shared { get; set; }

		public Attempt? Connecting { get; set; }

		public List<IRemoteFileSession> Transfers { get; } = [];

		/// <summary>Counts the times the login was closed, so that a connection that was being made then knows that nobody wants its result any more.</summary>
		public int Generation { get; set; }
	}
}
