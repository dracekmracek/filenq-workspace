// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilenQ.Remote.Transfers;

/// <summary>
/// The transfers between this computer and servers that were asked for and have not finished: what runs, what waits, and what ended. A transfer is a file or a folder (<see cref="TransferRequest"/>);
/// each one that runs has a session of its own (<see cref="RemoteSessions.LeaseTransferAsync"/>), so a big transfer never holds up the browsing of the server.
/// </summary>
/// <remarks>
/// <para>
/// <b>Order and places.</b> The line is first come, first served over all logins. At most <see cref="TransferManagerOptions.MaxActiveTransfers"/> transfers run at once and at most
/// <see cref="TransferManagerOptions.MaxTransfersPerLogin"/> of one login. A transfer that ends hands its session to the next one of the same login, so a hundred files cost three connections, not a hundred;
/// a session that cannot be used any more (a canceled FTP transfer, a lost connection) is replaced by a new one. A login that waits for a place in the line is served before newer transfers of a login that
/// has places.
/// </para>
/// <para>
/// <b>Failures.</b> A transfer that fails ends as <see cref="TransferState.Failed"/> with its exception; the others go on. One that lost its connection, was not answered in time or met a server that did not
/// take it is started again by itself, a few times and later and later (<see cref="TransferManagerOptions.MaxAutomaticRetries"/>), and a download then continues in its part file. A login that cannot be opened
/// (a password that was refused, a host key that was declined, a server that is not there) ends every transfer of that login that waits for it, with the same reason, instead of asking the person the same
/// question for each of them. <see cref="Retry"/> starts a finished transfer again.
/// </para>
/// <para>
/// <b>Telling.</b> <see cref="Changed"/> is raised for every change, one handler call at a time and in the order the changes were made, on the thread of whoever made the last one: a handler must hand the
/// work over and return. A handler that throws is logged and ignored.
/// </para>
/// </remarks>
public sealed partial class TransferManager : IAsyncDisposable
{
	private static readonly TimeSpan DisposeWait = TimeSpan.FromSeconds(15);

	private readonly Func<RemoteTarget, CancellationToken, ValueTask<RemoteSessionLease>> _lease;
	private readonly TransferManagerOptions _options;
	private readonly TimeProvider _time;
	private readonly ILogger _logger;
	private readonly Lock _gate = new();
	private readonly List<TransferJob> _jobs = [];
	private readonly Dictionary<Guid, TransferJob> _byId = [];
	private readonly Dictionary<string, Login> _logins = new(StringComparer.Ordinal);
	private readonly HashSet<Task> _laneTasks = [];
	private readonly Queue<PendingChange> _pending = new();
	private readonly CancellationTokenSource _stop = new();
	private TaskCompletionSource? _idle;
	private long _queueCounter;
	private int _lanes;
	private int _unfinished;
	private int _finished;
	private bool _pumping;
	private bool _disposed;

	/// <param name="lease">Leases a session of its own to a login for transfers; the lease ends the session when it is disposed.</param>
	public TransferManager(Func<RemoteTarget, CancellationToken, ValueTask<RemoteSessionLease>> lease, TransferManagerOptions? options = null, TimeProvider? time = null, ILogger? logger = null)
	{
		ArgumentNullException.ThrowIfNull(lease);

		options ??= new TransferManagerOptions();
		options.Validate();

		_lease = lease;
		_options = options;
		_time = time ?? TimeProvider.System;
		_logger = logger ?? NullLogger.Instance;
	}

	/// <summary>Uses the transfer sessions of <paramref name="sessions"/>.</summary>
	public TransferManager(RemoteSessions sessions, TransferManagerOptions? options = null, TimeProvider? time = null, ILogger? logger = null)
		: this(TransferLeases(sessions), options, time, logger)
	{
	}

	/// <summary>Raised for every change of the queue; see the remarks of the class for when and where.</summary>
	public event EventHandler<TransferChangedEventArgs>? Changed;

	/// <summary>How many transfers are waiting or running (a transfer that waits to try again counts).</summary>
	public int UnfinishedCount
	{
		get
		{
			lock (_gate)
				return _unfinished;
		}
	}

	private static Func<RemoteTarget, CancellationToken, ValueTask<RemoteSessionLease>> TransferLeases(RemoteSessions sessions)
	{
		ArgumentNullException.ThrowIfNull(sessions);

		return (target, cancellationToken) => sessions.LeaseTransferAsync(target, cancellationToken);
	}

	/// <summary>Adds a transfer to the end of the line; it starts as soon as there is a place for it.</summary>
	/// <returns>The transfer as it was when it was added.</returns>
	/// <exception cref="ArgumentException">The request names no path, a path of the server that is not absolute, a local path that is not a full path, or a path with a control character.</exception>
	/// <exception cref="InvalidOperationException">The queue holds as many unfinished transfers as it takes (<see cref="TransferManagerOptions.MaxUnfinished"/>).</exception>
	/// <exception cref="ObjectDisposedException">The queue was disposed.</exception>
	public TransferSnapshot Enqueue(TransferRequest request)
	{
		ArgumentNullException.ThrowIfNull(request);
		request.Validate();

		TransferSnapshot added;

		lock (_gate)
		{
			ObjectDisposedException.ThrowIf(_disposed, this);

			if (_unfinished >= _options.MaxUnfinished)
				throw new InvalidOperationException($"The queue holds {_unfinished} transfers that are not finished, which is as many as it takes.");

			TransferJob job = new(Guid.NewGuid(), request, _time.GetUtcNow());

			_jobs.Add(job);
			_byId[job.Id] = job;
			_unfinished++;
			WaitLocked(job);
			added = SnapshotOf(job);
			Notify(TransferChange.Added, job, added);
			RemoteLog.TransferQueued(_logger, request.Direction, request.Kind, _unfinished);
			ScheduleLocked();
		}

		Pump();

		return added;
	}

	/// <summary>The transfers that the queue holds, in the order they were added; finished ones included.</summary>
	public IReadOnlyList<TransferSnapshot> GetTransfers()
	{
		lock (_gate)
			return [.. _jobs.Select(SnapshotOf)];
	}

	/// <summary>The transfer with this id, or <see langword="null"/> when there is none (it was removed).</summary>
	public TransferSnapshot? Get(Guid id)
	{
		lock (_gate)
			return _byId.TryGetValue(id, out TransferJob? job) ? SnapshotOf(job) : null;
	}

	/// <summary>
	/// Stops a transfer that is not finished: one that waits is ended at once and never starts; one that runs is told to stop and ends as <see cref="TransferState.Canceled"/> when it has (what was moved
	/// stays, and a download leaves its part file for a retry to continue). Returns <see langword="false"/> for an id that is not known or a transfer that ended already.
	/// </summary>
	public bool Cancel(Guid id)
	{
		CancellationTokenSource? cancellation = null;

		lock (_gate)
		{
			if (!_byId.TryGetValue(id, out TransferJob? job) || job.IsFinished)
				return false;

			if (job.State is TransferState.Queued)
				FinishLocked(job, TransferState.Canceled, outcome: null, failure: null);
			else
				cancellation = job.Cancellation;
		}

		Pump();
		Signal(cancellation);

		return true;
	}

	/// <summary>Cancels every transfer that is not finished. Returns how many there were.</summary>
	public int CancelAll()
	{
		List<CancellationTokenSource> cancellations = [];
		int count = 0;

		lock (_gate)
		{
			foreach (TransferJob job in _jobs.ToArray())
			{
				if (job.IsFinished)
					continue;

				count++;

				if (job.State is TransferState.Queued)
					FinishLocked(job, TransferState.Canceled, outcome: null, failure: null);
				else if (job.Cancellation is { } cancellation)
					cancellations.Add(cancellation);
			}
		}

		Pump();

		foreach (CancellationTokenSource cancellation in cancellations)
			Signal(cancellation);

		return count;
	}

	/// <summary>
	/// Starts a transfer that ended as <see cref="TransferState.Failed"/>, <see cref="TransferState.CompletedWithErrors"/> or <see cref="TransferState.Canceled"/> again, at the end of the line. A download continues
	/// in its part file; an upload starts over. A file that is at the destination is left alone by the retry of a folder unless <paramref name="existingFiles"/> says otherwise: the first attempt reported what was
	/// there, and a retry that failed those files again would never end. Returns <see langword="false"/> for an id that is not known or a transfer that did not end.
	/// </summary>
	/// <param name="existingFiles">What the retry does with a file that is there already; <see langword="null"/> keeps the rule of the request, except that <see cref="RemoteExistingFilePolicy.Fail"/> becomes <see cref="RemoteExistingFilePolicy.Skip"/>.</param>
	public bool Retry(Guid id, RemoteExistingFilePolicy? existingFiles = null)
	{
		if (existingFiles is { } policy && !Enum.IsDefined(policy))
			throw new ArgumentOutOfRangeException(nameof(existingFiles));

		lock (_gate)
		{
			if (_disposed || !_byId.TryGetValue(id, out TransferJob? job) || !CanRetry(job))
				return false;

			RetryLocked(job, existingFiles);
			ScheduleLocked();
		}

		Pump();

		return true;
	}

	/// <summary>Starts every transfer that failed or ended with errors again (<see cref="Retry"/>); a canceled one is not started. Returns how many were.</summary>
	public int RetryFailed()
	{
		int count = 0;

		lock (_gate)
		{
			if (_disposed)
				return 0;

			foreach (TransferJob job in _jobs.ToArray())
			{
				if (job.State is not (TransferState.Failed or TransferState.CompletedWithErrors))
					continue;

				RetryLocked(job, existingFiles: null);
				count++;
			}

			if (count > 0)
				ScheduleLocked();
		}

		Pump();

		return count;
	}

	/// <summary>Takes a transfer that ended out of the queue. Returns <see langword="false"/> for an id that is not known or a transfer that did not end.</summary>
	public bool Remove(Guid id)
	{
		lock (_gate)
		{
			if (!_byId.TryGetValue(id, out TransferJob? job) || !job.IsFinished)
				return false;

			RemoveLocked(job);
		}

		Pump();

		return true;
	}

	/// <summary>Takes every transfer that ended out of the queue. Returns how many there were.</summary>
	public int RemoveFinished()
	{
		int count = 0;

		lock (_gate)
		{
			foreach (TransferJob job in _jobs.ToArray())
			{
				if (!job.IsFinished)
					continue;

				RemoveLocked(job);
				count++;
			}
		}

		Pump();

		return count;
	}

	/// <summary>Completes when no transfer is waiting or running (one that waits to try again still counts) and the changes were told. For what has to end them first, such as closing the program.</summary>
	public Task WaitForIdleAsync(CancellationToken cancellationToken = default)
	{
		lock (_gate)
		{
			if (_unfinished == 0 && !_pumping && _pending.Count == 0)
				return Task.CompletedTask;

			_idle ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

			return _idle.Task.WaitAsync(cancellationToken);
		}
	}

	/// <summary>
	/// Cancels everything that is not finished, waits (for a limited time) for the transfers that ran to stop and for their sessions to be given back, and refuses further transfers. A part file of a download
	/// stays for a later transfer to continue. Calling it again does nothing.
	/// </summary>
	public async ValueTask DisposeAsync()
	{
		Task[] lanes;

		lock (_gate)
		{
			if (_disposed)
				return;

			_disposed = true;

			foreach (TransferJob job in _jobs.ToArray())
			{
				if (job.State is TransferState.Queued)
					FinishLocked(job, TransferState.Canceled, outcome: null, failure: null);
			}

			lanes = [.. _laneTasks];
		}

		Pump();

		// The jobs that run have tokens that are linked to this one.
		await _stop.CancelAsync().ConfigureAwait(false);

		if (lanes.Length > 0)
		{
			using CancellationTokenSource giveUp = new();

			_ = await Task.WhenAny(Task.WhenAll(lanes), Task.Delay(DisposeWait, _time, giveUp.Token)).ConfigureAwait(false);
			await giveUp.CancelAsync().ConfigureAwait(false);
		}

		Pump();
		_stop.Dispose();
	}

	/// <summary>Cancels outside the lock: what a token calls back (a session that closes its connection) must not run while the queue is locked.</summary>
	private static void Signal(CancellationTokenSource? cancellation)
	{
		try
		{
			cancellation?.Cancel();
		}
		catch (ObjectDisposedException)
		{
			// The transfer ended and its lane gave the source up while the cancel was on its way: there is nothing left to stop.
		}
	}

	private static bool CanRetry(TransferJob job)
		=> job.State is TransferState.Failed or TransferState.CompletedWithErrors or TransferState.Canceled;

	/// <summary>What a failure is called in a log: the reason or the kind of exception, never the message (it may hold a path).</summary>
	internal static string Describe(Exception exception)
		=> exception switch
		{
			RemoteFileException file => file.Reason.ToString(),
			RemoteConnectionException connection => connection.Reason.ToString(),
			_ => exception.GetType().Name,
		};

	/// <summary>The failures that are worth another try by themselves: the connection is gone, the server did not answer, or the server did not take the request now.</summary>
	internal static bool IsTransient(Exception exception)
		=> exception is RemoteFileException { Reason: RemoteFailureReason.ConnectionLost or RemoteFailureReason.OperationTimedOut or RemoteFailureReason.ServiceUnavailable };

	/// <summary>The logins that have something to run, or something that runs.</summary>
	private sealed class Login(string key)
	{
		public string Key { get; } = key;

		public Queue<WaitingEntry> Waiting { get; } = new();

		/// <summary>How many lanes run transfers of this login now.</summary>
		public int Lanes { get; set; }
	}

	/// <summary>A place in the line. It counts only while the job is still queued and this is its current number.</summary>
	private readonly record struct WaitingEntry(TransferJob Job, long Number);
}
