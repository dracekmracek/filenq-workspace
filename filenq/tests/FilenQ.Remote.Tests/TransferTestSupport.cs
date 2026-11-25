// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote.Transfers;
using FilenQ.RemoteFiles;
using FilenQ.TestSupport;
using Microsoft.Extensions.Logging;

namespace FilenQ.Remote.Tests;

/// <summary>A clock for the transfer queue: it moves only when a test says so, and tells a time of day that follows it.</summary>
internal sealed class TransferClock : TimeProvider
{
	public static readonly DateTimeOffset Start = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

	private readonly ManualTimeProvider _inner = new();

	public override long TimestampFrequency
		=> _inner.TimestampFrequency;

	public int PendingTimers
		=> _inner.PendingTimers;

	public override long GetTimestamp()
		=> _inner.GetTimestamp();

	public override DateTimeOffset GetUtcNow()
		=> Start + TimeSpan.FromTicks(_inner.GetTimestamp());

	public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
		=> _inner.CreateTimer(callback, state, dueTime, period);

	public void Advance(TimeSpan by)
		=> _inner.Advance(by);
}

/// <summary>One transfer that a scripted session was asked to make, and that the test ends when it wants to.</summary>
internal sealed class ScriptedTransfer
{
	private readonly TaskCompletionSource<long> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);

	public ScriptedTransfer(ScriptedSession session, TransferDirection direction, string remotePath, string localPath, IProgress<RemoteTransferProgress>? progress, object? options, CancellationToken cancellationToken)
	{
		Session = session;
		Direction = direction;
		RemotePath = remotePath;
		LocalPath = localPath;
		Progress = progress;
		CancellationToken = cancellationToken;
		Options = options;
	}

	public ScriptedSession Session { get; }

	public TransferDirection Direction { get; }

	public string RemotePath { get; }

	public string LocalPath { get; }

	public IProgress<RemoteTransferProgress>? Progress { get; }

	public CancellationToken CancellationToken { get; }

	/// <summary>The <see cref="RemoteDownloadOptions"/> or <see cref="RemoteUploadOptions"/> the call was made with.</summary>
	public object? Options { get; }

	public Task<long> Result
		=> _done.Task;

	public void Report(long bytes, long? total = null)
		=> Progress?.Report(new RemoteTransferProgress(bytes, total));

	public void Complete(long bytes = 100)
		=> _done.TrySetResult(bytes);

	public void Fail(Exception exception)
		=> _done.TrySetException(exception);

	internal void Cancel()
		=> _done.TrySetCanceled(CancellationToken);
}

/// <summary>A session whose transfers are made by the test: it does nothing else.</summary>
internal sealed class ScriptedSession(ScriptedWorld world, string login) : IRemoteFileSession
{
	public string Login { get; } = login;

	public bool Disposed { get; set; }

	/// <summary>Whether the entry that an upload returns says how big the file is (a listing of some servers does not).</summary>
	public bool ReportsSize { get; set; } = true;

	/// <summary>What <see cref="IRemoteFileSession.StatAsync"/> answers; none by default.</summary>
	public Func<string, Task<RemoteEntry>>? OnStat { get; set; }

	/// <summary>What <see cref="IRemoteFileSession.ListAsync"/> lists; none by default.</summary>
	public Func<string, IAsyncEnumerable<RemoteEntry>>? OnList { get; set; }

	public RemoteProtocol Protocol
		=> RemoteProtocol.Sftp;

	public string Endpoint
		=> "scripted.test:22";

	public RemoteSessionState State { get; set; } = RemoteSessionState.Connected;

	public RemoteFeatures Features
		=> RemoteFeatures.None;

	public string InitialDirectory
		=> "/";

	public event EventHandler<RemoteSessionFaultedEventArgs>? Faulted
	{
		add { }
		remove { }
	}

	public bool IsValidName(string? name)
		=> RemotePaths.IsValidName(name);

	public async Task<RemoteDownloadResult> DownloadFileAsync(string remotePath, string localPath, RemoteDownloadOptions? options = null, IProgress<RemoteTransferProgress>? progress = null, CancellationToken cancellationToken = default)
		=> new(await world.RunAsync(this, TransferDirection.Download, remotePath, localPath, progress, options, cancellationToken).ConfigureAwait(false), 0);

	public async Task<RemoteEntry> UploadFileAsync(string localPath, string remotePath, RemoteUploadOptions? options = null, IProgress<RemoteTransferProgress>? progress = null, CancellationToken cancellationToken = default)
	{
		long bytes = await world.RunAsync(this, TransferDirection.Upload, remotePath, localPath, progress, options, cancellationToken).ConfigureAwait(false);

		return new RemoteEntry { Name = RemotePaths.GetName(remotePath), FullPath = remotePath, Kind = RemoteEntryKind.File, Size = ReportsSize ? bytes : null };
	}

	public Task<RemoteEntry> StatAsync(string path, CancellationToken cancellationToken = default)
		=> OnStat is { } stat ? stat(path) : throw new NotSupportedException();

	public IAsyncEnumerable<RemoteEntry> ListAsync(string path, CancellationToken cancellationToken = default)
		=> OnList is { } list ? list(path) : throw new NotSupportedException();

	public Task<RemoteEntry> StatWithPermissionsAsync(string path, CancellationToken cancellationToken = default)
		=> throw new NotSupportedException();

	public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default)
		=> throw new NotSupportedException();

	public Task CreateDirectoryAsync(string path, bool createParents = false, CancellationToken cancellationToken = default)
		=> throw new NotSupportedException();

	public Task CreateFileAsync(string path, bool overwrite = false, CancellationToken cancellationToken = default)
		=> throw new NotSupportedException();

	public Task DeleteAsync(string path, bool recursive = false, CancellationToken cancellationToken = default)
		=> throw new NotSupportedException();

	public Task RenameAsync(string oldPath, string newPath, bool overwrite = false, CancellationToken cancellationToken = default)
		=> throw new NotSupportedException();

	public Task SetPermissionsAsync(string path, int mode, CancellationToken cancellationToken = default)
		=> throw new NotSupportedException();

	public Task<PermissionChangeResult> ChangePermissionsAsync(string path, PermissionChange change, PermissionChangeOptions? options = null, IProgress<PermissionChangeProgress>? progress = null, CancellationToken cancellationToken = default)
		=> throw new NotSupportedException();

	public Task SetModifiedTimeAsync(string path, DateTimeOffset modified, CancellationToken cancellationToken = default)
		=> throw new NotSupportedException();

	public ValueTask DisposeAsync()
	{
		Disposed = true;

		return ValueTask.CompletedTask;
	}
}

/// <summary>
/// The server side of the transfer queue's tests that need no server: leases of scripted sessions, and the transfers that the sessions are asked for, which the test ends one by one. It counts what the queue
/// does (leases taken and given back, transfers that run at the same time) so that the limits can be checked.
/// </summary>
internal sealed class ScriptedWorld : IAsyncDisposable
{
	private readonly Lock _gate = new();
	private readonly List<ScriptedTransfer> _started = [];
	private readonly List<ScriptedSession> _sessions = [];
	private readonly Dictionary<string, int> _runningOf = new(StringComparer.Ordinal);
	private readonly Dictionary<string, int> _peakOf = new(StringComparer.Ordinal);
	private int _running;
	private int _peak;
	private int _leased;
	private int _released;
	private int _activeLeases;
	private readonly List<TransferManager> _managers = [];

	public TempDirectory Directory { get; } = new("filenq-transfers");

	/// <summary>Runs before a lease is made; it may wait (for the token) or throw, as a connection that is slow or refused does.</summary>
	public Func<RemoteTarget, CancellationToken, Task>? BeforeLease { get; set; }

	/// <summary>When set, a transfer ends by itself as soon as it starts, with this many bytes.</summary>
	public long? CompleteWith { get; set; }

	/// <summary>When set, giving a session back throws, as a connection that is gone already may.</summary>
	public bool ThrowOnRelease { get; set; }

	/// <summary>When set, giving a session back waits for this, as a connection that is slow to close does.</summary>
	public Func<Task>? OnRelease { get; set; }

	/// <summary>Runs for every session that is leased, before the queue gets it: a test sets there what the session answers about a folder.</summary>
	public Action<ScriptedSession>? OnSession { get; set; }

	public int Leased
	{
		get
		{
			lock (_gate)
				return _leased;
		}
	}

	public int Released
	{
		get
		{
			lock (_gate)
				return _released;
		}
	}

	public int ActiveLeases
	{
		get
		{
			lock (_gate)
				return _activeLeases;
		}
	}

	public int Started
	{
		get
		{
			lock (_gate)
				return _started.Count;
		}
	}

	/// <summary>How many transfers run now, over all logins.</summary>
	public int Running
	{
		get
		{
			lock (_gate)
				return _running;
		}
	}

	/// <summary>The most transfers that ran at the same time, over all logins.</summary>
	public int Peak
	{
		get
		{
			lock (_gate)
				return _peak;
		}
	}

	public IReadOnlyList<ScriptedTransfer> Transfers
	{
		get
		{
			lock (_gate)
				return [.. _started];
		}
	}

	public IReadOnlyList<ScriptedSession> Sessions
	{
		get
		{
			lock (_gate)
				return [.. _sessions];
		}
	}

	public static RemoteTarget Login(string name)
		=> RemoteTarget.ForUrl(RemoteUrl.Parse($"sftp://user@{name}.example/"));

	public int RunningOf(RemoteTarget target)
	{
		lock (_gate)
			return _runningOf.GetValueOrDefault(target.Key);
	}

	public int PeakOf(RemoteTarget target)
	{
		lock (_gate)
			return _peakOf.GetValueOrDefault(target.Key);
	}

	/// <summary>A queue that leases from this world.</summary>
	public TransferManager CreateManager(TransferManagerOptions? options = null, TimeProvider? time = null, ILogger? logger = null)
	{
		TransferManager manager = new((target, token) => LeaseAsync(target, token), options, time, logger);

		lock (_gate)
			_managers.Add(manager);

		return manager;
	}

	/// <summary>A download of a file of <paramref name="login"/> into the temporary folder.</summary>
	public TransferRequest Download(RemoteTarget login, string name = "file.bin", RemoteExistingFilePolicy existing = RemoteExistingFilePolicy.Fail)
		=> new()
		{
			Target = login,
			Direction = TransferDirection.Download,
			Kind = TransferItemKind.File,
			RemotePath = "/data/" + name,
			LocalPath = Directory.Combine(Path.Combine(login.Key.GetHashCode().ToString("x", System.Globalization.CultureInfo.InvariantCulture), name)),
			ExistingFiles = existing,
		};

	/// <summary>A download of a folder of <paramref name="login"/> into the temporary folder.</summary>
	public TransferRequest DownloadFolder(RemoteTarget login, string name = "dir")
		=> new()
		{
			Target = login,
			Direction = TransferDirection.Download,
			Kind = TransferItemKind.Folder,
			RemotePath = "/data/" + name,
			LocalPath = Directory.Combine(Path.Combine(login.Key.GetHashCode().ToString("x", System.Globalization.CultureInfo.InvariantCulture), name)),
			ExistingFiles = RemoteExistingFilePolicy.Fail,
		};

	/// <summary>Makes <paramref name="session"/> answer as a server that has <paramref name="folder"/> with these files in it, ten bytes each.</summary>
	public static void Serve(ScriptedSession session, string folder, params string[] files)
	{
		session.OnStat = path => Task.FromResult(new RemoteEntry
		{
			Name = RemotePaths.GetName(path),
			FullPath = path,
			Kind = path == folder ? RemoteEntryKind.Directory : RemoteEntryKind.File,
			Size = 10,
		});
		session.OnList = path => path == folder ? ListOf(folder, files) : throw new RemoteFileException(RemoteFailureReason.NotFound, "There is no such folder.", path);
	}

	private static async IAsyncEnumerable<RemoteEntry> ListOf(string folder, string[] files)
	{
		foreach (string file in files)
		{
			await Task.Yield();

			yield return new RemoteEntry { Name = file, FullPath = folder + "/" + file, Kind = RemoteEntryKind.File, Size = 10 };
		}
	}

	/// <summary>An upload of a small file that is made in the temporary folder.</summary>
	public TransferRequest Upload(RemoteTarget login, string name = "file.bin", RemoteExistingFilePolicy existing = RemoteExistingFilePolicy.Fail)
	{
		string path = Directory.Combine("up-" + name);

		File.WriteAllBytes(path, [1, 2, 3]);

		return new TransferRequest
		{
			Target = login,
			Direction = TransferDirection.Upload,
			Kind = TransferItemKind.File,
			RemotePath = "/data/" + name,
			LocalPath = path,
			ExistingFiles = existing,
		};
	}

	/// <summary>Waits until at least <paramref name="count"/> transfers were started, and returns the one that was started <paramref name="count"/>th.</summary>
	public async Task<ScriptedTransfer> WaitForTransferAsync(int count, CancellationToken cancellationToken)
	{
		await WaitUntilAsync(() => Started >= count, $"{count} transfers were started, {Started} were", cancellationToken).ConfigureAwait(false);

		lock (_gate)
			return _started[count - 1];
	}

	public static async Task WaitUntilAsync(Func<bool> condition, string what, CancellationToken cancellationToken)
	{
		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(30));

		while (!condition())
		{
			if (timeout.IsCancellationRequested)
				throw new TimeoutException("Gave up waiting: " + what);

			await Task.Delay(2, CancellationToken.None).ConfigureAwait(false);
		}
	}

	/// <summary>Called by a scripted session when it is asked for a transfer: it counts it, shows it to the test, and waits for the test to end it.</summary>
	internal async Task<long> RunAsync(ScriptedSession session, TransferDirection direction, string remotePath, string localPath, IProgress<RemoteTransferProgress>? progress, object? options, CancellationToken cancellationToken)
	{
		ScriptedTransfer transfer = new(session, direction, remotePath, localPath, progress, options, cancellationToken);

		lock (_gate)
		{
			_started.Add(transfer);
			_running++;
			_peak = Math.Max(_peak, _running);
			_runningOf[session.Login] = _runningOf.GetValueOrDefault(session.Login) + 1;
			_peakOf[session.Login] = Math.Max(_peakOf.GetValueOrDefault(session.Login), _runningOf[session.Login]);
		}

		try
		{
			using CancellationTokenRegistration registration = cancellationToken.Register(transfer.Cancel);

			if (CompleteWith is { } bytes)
				transfer.Complete(bytes);

			return await transfer.Result.ConfigureAwait(false);
		}
		finally
		{
			lock (_gate)
			{
				_running--;
				_runningOf[session.Login]--;
			}
		}
	}

	private async ValueTask<RemoteSessionLease> LeaseAsync(RemoteTarget target, CancellationToken cancellationToken)
	{
		if (BeforeLease is { } before)
			await before(target, cancellationToken).ConfigureAwait(false);

		cancellationToken.ThrowIfCancellationRequested();

		ScriptedSession session = new(this, target.Key);

		OnSession?.Invoke(session);

		lock (_gate)
		{
			_sessions.Add(session);
			_leased++;
			_activeLeases++;
		}

		return new RemoteSessionLease(
			target,
			session,
			isTransfer: true,
			() =>
			{
				lock (_gate)
				{
					_released++;
					_activeLeases--;
					session.Disposed = true;
				}

				if (ThrowOnRelease)
					throw new InvalidOperationException("The session would not close.");

				return OnRelease is { } slow ? new ValueTask(slow()) : ValueTask.CompletedTask;
			});
	}

	public async ValueTask DisposeAsync()
	{
		TransferManager[] managers;

		lock (_gate)
			managers = [.. _managers];

		foreach (TransferManager manager in managers)
			await manager.DisposeAsync().ConfigureAwait(false);

		Directory.Dispose();
	}
}

/// <summary>What <see cref="TransferManager.Changed"/> said, in the order it said it, with a check that its handler is never called twice at the same time.</summary>
internal sealed class ChangeRecorder
{
	private readonly Lock _gate = new();
	private readonly List<TransferChangedEventArgs> _changes = [];
	private int _inside;
	private int _overlaps;

	public ChangeRecorder(TransferManager manager)
		=> manager.Changed += OnChanged;

	/// <summary>Set to hold a handler call (the test releases it); runs inside the call, so that the queue can be seen working meanwhile.</summary>
	public Action<TransferChangedEventArgs>? OnEvent { get; set; }

	public int Overlaps
		=> Volatile.Read(ref _overlaps);

	public IReadOnlyList<TransferChangedEventArgs> Changes
	{
		get
		{
			lock (_gate)
				return [.. _changes];
		}
	}

	/// <summary>The states that a transfer was announced with, in order, from its adding on.</summary>
	public IReadOnlyList<TransferState> StatesOf(Guid id)
	{
		lock (_gate)
			return [.. _changes.Where(change => change.Transfer.Id == id && change.Change is TransferChange.Added or TransferChange.State).Select(change => change.Transfer.State)];
	}

	public IReadOnlyList<TransferChangedEventArgs> ChangesOf(Guid id)
	{
		lock (_gate)
			return [.. _changes.Where(change => change.Transfer.Id == id)];
	}

	private void OnChanged(object? sender, TransferChangedEventArgs args)
	{
		if (Interlocked.Increment(ref _inside) > 1)
			_ = Interlocked.Increment(ref _overlaps);

		try
		{
			lock (_gate)
				_changes.Add(args);

			OnEvent?.Invoke(args);
		}
		finally
		{
			_ = Interlocked.Decrement(ref _inside);
		}
	}
}
