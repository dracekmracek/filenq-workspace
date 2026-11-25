// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles;
using Microsoft.Extensions.Logging;

namespace FilenQ.Remote.Transfers;

public sealed partial class TransferManager
{
	// ---- The line and the lanes ----
	// A lane is one task that holds a session of its own for one login and runs transfers of that login one after the other. Everything about who runs next is decided under the lock; the
	// transfers themselves, the leasing of sessions and the telling of the handlers run outside of it.

	/// <summary>Puts a job at the end of the line of its login. The number says where it is in the line over all logins.</summary>
	private void WaitLocked(TransferJob job)
	{
		job.QueueNumber = ++_queueCounter;
		LoginOf(job.LoginKey).Waiting.Enqueue(new WaitingEntry(job, job.QueueNumber));
	}

	private Login LoginOf(string key)
	{
		if (!_logins.TryGetValue(key, out Login? login))
		{
			login = new Login(key);
			_logins[key] = login;
		}

		return login;
	}

	/// <summary>The first job of the line of a login that is still waiting; the entries of jobs that were canceled or put in line again since are dropped on the way.</summary>
	private static TransferJob? PeekWaiting(Login login)
	{
		while (login.Waiting.TryPeek(out WaitingEntry entry))
		{
			if (entry.Job.State is TransferState.Queued && entry.Job.QueueNumber == entry.Number)
				return entry.Job;

			_ = login.Waiting.Dequeue();
		}

		return null;
	}

	/// <summary>Forgets the logins that have nothing waiting and nothing running.</summary>
	private void PruneLoginsLocked()
	{
		List<string>? gone = null;

		foreach (Login login in _logins.Values)
		{
			if (login.Lanes == 0 && PeekWaiting(login) is null)
				(gone ??= []).Add(login.Key);
		}

		if (gone is null)
			return;

		foreach (string key in gone)
			_ = _logins.Remove(key);
	}

	/// <summary>Starts lanes for the jobs that wait, oldest first, while there is room: below the number of transfers that may run, and below the number that one login may run.</summary>
	private void ScheduleLocked()
	{
		if (_disposed)
			return;

		while (_lanes < _options.MaxActiveTransfers)
		{
			Login? chosen = null;
			TransferJob? oldest = null;

			foreach (Login login in _logins.Values)
			{
				if (login.Lanes >= _options.MaxTransfersPerLogin)
					continue;

				TransferJob? head = PeekWaiting(login);

				if (head is not null && (oldest is null || head.QueueNumber < oldest.QueueNumber))
				{
					oldest = head;
					chosen = login;
				}
			}

			if (chosen is null || oldest is null)
				break;

			_ = chosen.Waiting.Dequeue();
			StartLaneLocked(chosen, oldest);
		}
	}

	private void StartLaneLocked(Login login, TransferJob first)
	{
		login.Lanes++;
		_lanes++;
		ClaimLocked(first, connecting: true);

		TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

		_ = _laneTasks.Add(ended.Task);
		_ = Task.Run(() => LaneAsync(login.Key, first, ended));
	}

	/// <summary>The lane takes a job from the line: it is no longer waiting, and its attempt starts now.</summary>
	private void ClaimLocked(TransferJob job, bool connecting)
	{
		job.Attempt++;
		job.State = connecting ? TransferState.Connecting : TransferState.Running;
		job.StartedAt = _time.GetUtcNow();
		job.RetryAt = null;
		job.Progress = default;
		job.Speed.Reset();
		job.LastProgressTold = _time.GetTimestamp();
		job.Failure = null;
		job.Cancellation = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);

		Notify(TransferChange.State, job, SnapshotOf(job));
		RemoteLog.TransferStarted(_logger, job.Request.Direction, job.Request.Kind, job.Attempt);
	}

	/// <summary>
	/// The next job of the login for a lane that has just ended one, or <see langword="null"/> when there is none or the lane should make room. A lane makes room when every place is taken and a login
	/// that has no lane at all has been waiting longer than the job the lane would take next: the line stays first come, first served, at the price of a session.
	/// </summary>
	private TransferJob? ClaimNext(string key, bool connecting)
	{
		lock (_gate)
		{
			if (_disposed || !_logins.TryGetValue(key, out Login? login))
				return null;

			TransferJob? next = PeekWaiting(login);

			if (next is null)
				return null;

			if (_lanes >= _options.MaxActiveTransfers && OlderLoginWaitsWithoutLane(next.QueueNumber))
				return null;

			_ = login.Waiting.Dequeue();
			ClaimLocked(next, connecting);

			return next;
		}
	}

	private bool OlderLoginWaitsWithoutLane(long number)
	{
		// The login of the lane that asks has a lane, so it is never the one that waits without one.
		foreach (Login login in _logins.Values)
		{
			if (login.Lanes == 0 && PeekWaiting(login) is { } head && head.QueueNumber < number)
				return true;
		}

		return false;
	}

	private async Task LaneAsync(string key, TransferJob first, TaskCompletionSource ended)
	{
		RemoteSessionLease? lease = null;
		TransferJob? job = first;

		try
		{
			while (job is not null)
			{
				if (lease is null)
				{
					try
					{
						lease = await _lease(job.Request.Target, job.Token).ConfigureAwait(false);
					}
#pragma warning disable CA1031 // Whatever a connection fails with is the failure of the transfers that waited for it: it is handed to them.
					catch (Exception ex)
#pragma warning restore CA1031
					{
						LoginFailed(key, job, ex);
						job = null;

						break;
					}

					BeginRunning(job);
				}

				bool reusable = await RunAsync(job, lease.Session).ConfigureAwait(false);

				if (!reusable)
				{
					await GiveBackAsync(lease).ConfigureAwait(false);
					lease = null;
				}

				job = ClaimNext(key, connecting: lease is null);
			}
		}
#pragma warning disable CA1031 // A bug must not leave a transfer running for ever in the list: it is ended as failed, with the exception, and the lane goes.
		catch (Exception ex) when (job is not null && !job.IsFinished)
		{
			RemoteLog.TransferLaneFailed(_logger, ex.GetType());
			FinishAttempt(job, outcome: null, ex, canceled: false, retryable: false);
		}
#pragma warning restore CA1031
		finally
		{
			if (lease is not null)
				await GiveBackAsync(lease).ConfigureAwait(false);

			lock (_gate)
			{
				if (_logins.TryGetValue(key, out Login? login))
					login.Lanes--;

				_lanes--;
				_ = _laneTasks.Remove(ended.Task);
				PruneLoginsLocked();
				ScheduleLocked();
			}

			Pump();
			_ = ended.TrySetResult();
		}
	}

	private static async ValueTask GiveBackAsync(RemoteSessionLease lease)
	{
#pragma warning disable CA1031 // Closing a session that is already gone must not end the lane's work or hide its result.
		try
		{
			await lease.DisposeAsync().ConfigureAwait(false);
		}
		catch (Exception)
		{
			// The lease took its session back as far as it could.
		}
#pragma warning restore CA1031
	}

	/// <summary>The lane has its session: the job that waited for it moves data now.</summary>
	private void BeginRunning(TransferJob job)
	{
		lock (_gate)
		{
			if (job.State is not TransferState.Connecting)
				return;

			job.State = TransferState.Running;
			Notify(TransferChange.State, job, SnapshotOf(job));
		}

		Pump();
	}

	/// <summary>
	/// Moves the data of a job over the session; returns whether the session can be used for the next job. After a cancel it cannot: a transfer that was told to stop returns to its caller at once and ends
	/// in the background, and a session whose transfer ended badly (an FTP session ends itself then) still says "connected" in that moment. The next job would meet a session that is going away.
	/// </summary>
	private async Task<bool> RunAsync(TransferJob job, IRemoteFileSession session)
	{
		TransferOutcome? outcome = null;
		Exception? failure = null;
		bool canceled = false;
		CancellationToken token = job.Token;

#pragma warning disable CA1031 // Every failure of a transfer is kept in the job and shown; none is swallowed.
		try
		{
			outcome = await TransferRunner.RunAsync(session, job.Request, progress => Report(job, progress), token).ConfigureAwait(false);
		}
		catch (Exception) when (token.IsCancellationRequested)
		{
			canceled = true;
		}
		catch (Exception ex)
		{
			failure = ex;
		}
#pragma warning restore CA1031

		FinishAttempt(job, outcome, failure, canceled, retryable: true);

		return !canceled && session.State is RemoteSessionState.Connected;
	}

	/// <summary>Records how a job's attempt ended, gives up its token, and tells.</summary>
	private void FinishAttempt(TransferJob job, TransferOutcome? outcome, Exception? failure, bool canceled, bool retryable)
	{
		lock (_gate)
		{
			if (!job.IsFinished)
			{
				if (canceled)
					FinishLocked(job, TransferState.Canceled, outcome: null, failure: null);
				else if (failure is null)
					FinishLocked(job, outcome!.FailuresTotal == 0 ? TransferState.Completed : TransferState.CompletedWithErrors, outcome, failure: null);
				else if (retryable && !_disposed && job.AutomaticRetries < _options.MaxAutomaticRetries && IsTransient(failure))
					RetryLaterLocked(job, failure);
				else
					FinishLocked(job, TransferState.Failed, outcome: null, failure);
			}
		}

		GiveUpToken(job);
		Pump();
	}

	/// <summary>The login of a job could not be opened. That is no job's own failure: every transfer of the login that waits would meet the same, so they all end with it.</summary>
	private void LoginFailed(string key, TransferJob job, Exception exception)
	{
		lock (_gate)
		{
			if (job.Token.IsCancellationRequested)
			{
				// Only this transfer was canceled (or the queue ended); the others still want the login.
				FinishLocked(job, TransferState.Canceled, outcome: null, failure: null);
			}
			else if (exception is OperationCanceledException)
			{
				// The person declined a question that the connection needed, or the login was closed: asking again for every transfer that waits would be no better.
				FinishLocked(job, TransferState.Canceled, outcome: null, failure: null);
				_ = EndWaitingOfLoginLocked(key, TransferState.Canceled, failure: null);
			}
			else
			{
				FinishLocked(job, TransferState.Failed, outcome: null, exception);

				int others = EndWaitingOfLoginLocked(key, TransferState.Failed, exception);

				if (_logger.IsEnabled(LogLevel.Warning))
					RemoteLog.TransferLoginFailed(_logger, Describe(exception), others + 1);
			}
		}

		GiveUpToken(job);
		Pump();
	}

	/// <summary>Ends the jobs of a login that wait (in the line or for the time of a retry) with the same state and failure. Returns how many.</summary>
	private int EndWaitingOfLoginLocked(string key, TransferState state, Exception? failure)
	{
		int count = 0;

		foreach (TransferJob job in _jobs.ToArray())
		{
			if (job.State is TransferState.Queued && string.Equals(job.LoginKey, key, StringComparison.Ordinal))
			{
				FinishLocked(job, state, outcome: null, failure);
				count++;
			}
		}

		return count;
	}

	private void GiveUpToken(TransferJob job)
	{
		CancellationTokenSource? cancellation;

		lock (_gate)
		{
			cancellation = job.Cancellation;
			job.Cancellation = null;
		}

		cancellation?.Dispose();
	}

	/// <summary>Takes the progress of a running job; it is told to the handlers at most once in <see cref="TransferManagerOptions.ProgressInterval"/>.</summary>
	private void Report(TransferJob job, TransferProgress progress)
	{
		lock (_gate)
		{
			if (job.State is not TransferState.Running)
				return;

			long now = _time.GetTimestamp();

			job.Progress = progress;
			job.Speed.Add(_time, now, progress.BytesTransferred);

			if (_time.GetElapsedTime(job.LastProgressTold, now) < _options.ProgressInterval)
				return;

			job.LastProgressTold = now;
			Notify(TransferChange.Progress, job, SnapshotOf(job));
		}

		Pump();
	}

	// ---- How a job ends ----

	private void FinishLocked(TransferJob job, TransferState state, TransferOutcome? outcome, Exception? failure)
	{
		bool wasFinished = job.IsFinished;

		job.State = state;
		job.FinishedAt = _time.GetUtcNow();
		job.RetryAt = null;
		job.Outcome = outcome;
		job.Failure = failure;
		DropRetryTimer(job);

		if (outcome is not null)
			job.Progress = new TransferProgress(outcome.BytesTransferred, outcome.BytesTransferred, outcome.FilesTransferred, outcome.SkippedTotal, outcome.FailuresTotal, outcome.FoldersCreated, null);

		if (!wasFinished)
		{
			_unfinished--;
			_finished++;
		}

		TransferSnapshot ended = SnapshotOf(job);

		Notify(TransferChange.State, job, ended);

		RemoteLog.TransferEnded(_logger, job.Request.Direction, job.Request.Kind, state, job.Attempt, outcome?.FilesTransferred ?? 0, outcome?.BytesTransferred ?? 0, outcome?.FailuresTotal ?? 0, outcome?.SkippedTotal ?? 0);

		if (failure is not null && _logger.IsEnabled(LogLevel.Warning))
			RemoteLog.TransferFailed(_logger, job.Request.Direction, job.Request.Kind, job.Attempt, Describe(failure));

		TrimFinishedLocked();
		PruneLoginsLocked();
	}

	/// <summary>Puts a job that failed in a way worth another try in line again after a wait that doubles with each try.</summary>
	private void RetryLaterLocked(TransferJob job, Exception failure)
	{
		int retry = ++job.AutomaticRetries;
		TimeSpan delay = DelayOf(retry);

		job.State = TransferState.Queued;
		job.FinishedAt = null;
		job.Outcome = null;
		job.Failure = failure;
		job.RetryAt = _time.GetUtcNow() + delay;

		string reason = Describe(failure);

		RemoteLog.TransferRetryScheduled(_logger, job.Request.Direction, job.Request.Kind, delay.TotalSeconds, retry, _options.MaxAutomaticRetries, reason);

		if (delay == TimeSpan.Zero)
		{
			job.RetryAt = null;
			WaitLocked(job);
		}
		else
		{
			job.RetryTimer = _time.CreateTimer(_ => RetryDue(job), null, delay, Timeout.InfiniteTimeSpan);
		}

		Notify(TransferChange.State, job, SnapshotOf(job));
	}

	private TimeSpan DelayOf(int retry)
		=> TimeSpan.FromTicks((long)Math.Min(_options.MaxRetryDelay.Ticks, _options.RetryDelay.Ticks * Math.Pow(2, retry - 1)));

	/// <summary>The wait of a job that failed is over: it goes to the end of the line.</summary>
	private void RetryDue(TransferJob job)
	{
		lock (_gate)
		{
			if (_disposed || job.State is not TransferState.Queued || job.RetryTimer is null)
				return;

			DropRetryTimer(job);
			job.RetryAt = null;
			WaitLocked(job);
			Notify(TransferChange.State, job, SnapshotOf(job));
			ScheduleLocked();
		}

		Pump();
	}

	private static void DropRetryTimer(TransferJob job)
	{
		job.RetryTimer?.Dispose();
		job.RetryTimer = null;
	}

	/// <summary>A person asks for a transfer that ended to run again: it goes to the end of the line with nothing of the last attempt but what it moved.</summary>
	private void RetryLocked(TransferJob job, RemoteExistingFilePolicy? existingFiles)
	{
		RemoteExistingFilePolicy policy = existingFiles ?? (job.Request.ExistingFiles is RemoteExistingFilePolicy.Fail ? RemoteExistingFilePolicy.Skip : job.Request.ExistingFiles);

		if (policy != job.Request.ExistingFiles)
			job.Request = job.Request with { ExistingFiles = policy };

		_finished--;
		_unfinished++;
		job.State = TransferState.Queued;
		job.StartedAt = null;
		job.FinishedAt = null;
		job.RetryAt = null;
		job.Outcome = null;
		job.Failure = null;
		job.Progress = default;
		job.AutomaticRetries = 0;
		WaitLocked(job);
		Notify(TransferChange.State, job, SnapshotOf(job));
	}

	private void RemoveLocked(TransferJob job)
	{
		_ = _jobs.Remove(job);
		_ = _byId.Remove(job.Id);
		_finished--;
		Notify(TransferChange.Removed, job, SnapshotOf(job));
	}

	/// <summary>Removes the first finished jobs of the list while there are more than the queue keeps.</summary>
	private void TrimFinishedLocked()
	{
		if (_finished <= _options.MaxFinishedKept)
			return;

		foreach (TransferJob job in _jobs.ToArray())
		{
			if (_finished <= _options.MaxFinishedKept)
				return;

			if (job.IsFinished)
				RemoveLocked(job);
		}
	}
}
