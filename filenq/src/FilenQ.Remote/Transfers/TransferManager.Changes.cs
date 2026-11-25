// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Remote.Transfers;

public sealed partial class TransferManager
{
	// ---- Telling what changed ----
	// A change is put in a line while the lock is held and told afterwards, by whoever finds nobody telling: one handler call at a time, in the order the changes were made, and never with the lock held.
	// A handler that calls back into the queue only adds to the line; its changes are told when it returns.

	private TransferSnapshot SnapshotOf(TransferJob job)
		=> new(
			job.Id,
			job.Request,
			job.State,
			job.Attempt,
			job.Progress,
			job.State is TransferState.Running ? job.Speed.BytesPerSecond(_time, _time.GetTimestamp()) : null,
			job.QueuedAt,
			job.StartedAt,
			job.FinishedAt,
			job.RetryAt,
			job.Outcome,
			job.Failure);

	/// <summary>Puts a change in the line to be told. A progress that has not been told yet is replaced by a newer one, so that a slow handler is not buried in them.</summary>
	private void Notify(TransferChange change, TransferJob job, TransferSnapshot transfer)
	{
		if (change is TransferChange.Progress)
		{
			if (job.PendingProgress is { } pending)
			{
				pending.Transfer = transfer;

				return;
			}

			PendingChange progress = new(change, job, transfer);

			job.PendingProgress = progress;
			_pending.Enqueue(progress);

			return;
		}

		// A progress that comes after this change must be told after it, not folded into one that was made before it.
		job.PendingProgress = null;
		_pending.Enqueue(new PendingChange(change, job, transfer));
	}

	/// <summary>Tells the changes that are in the line, unless somebody is telling them already; that one will find the new ones too.</summary>
	private void Pump()
	{
		PendingChange? next;

		lock (_gate)
		{
			if (_pumping)
				return;

			if (!_pending.TryDequeue(out next))
			{
				CompleteIdleLocked();

				return;
			}

			_pumping = true;
			Taken(next);
		}

		while (next is not null)
		{
			Deliver(new TransferChangedEventArgs(next.Change, next.Transfer));

			lock (_gate)
			{
				if (_pending.TryDequeue(out next))
				{
					Taken(next);
				}
				else
				{
					_pumping = false;
					CompleteIdleLocked();
				}
			}
		}
	}

	/// <summary>Whoever waits for the queue to be idle is let go once nothing is left to do and nothing is left to tell.</summary>
	private void CompleteIdleLocked()
	{
		if (_unfinished != 0 || _idle is null)
			return;

		_ = _idle.TrySetResult();
		_idle = null;
	}

	/// <summary>A progress that is being told is no longer one that a newer progress can replace.</summary>
	private static void Taken(PendingChange change)
	{
		if (ReferenceEquals(change.Job.PendingProgress, change))
			change.Job.PendingProgress = null;
	}

	private void Deliver(TransferChangedEventArgs args)
	{
		EventHandler<TransferChangedEventArgs>? handlers = Changed;

		if (handlers is null)
			return;

		foreach (EventHandler<TransferChangedEventArgs> handler in handlers.GetInvocationList())
		{
#pragma warning disable CA1031 // A handler belongs to the application; what it does wrong must not stop a transfer.
			try
			{
				handler(this, args);
			}
			catch (Exception ex)
			{
				RemoteLog.TransferHandlerFailed(_logger, ex.GetType());
			}
#pragma warning restore CA1031
		}
	}
}
