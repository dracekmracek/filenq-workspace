// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Remote.Transfers;

/// <summary>A transfer of the queue with everything that changes while it lives. Every member is read and written under the queue's lock, except <see cref="Token"/> that a lane reads once it owns the job.</summary>
internal sealed class TransferJob(Guid id, TransferRequest request, DateTimeOffset queuedAt)
{
	public Guid Id { get; } = id;

	/// <summary>What is moved. It is replaced when a retry changes what happens to files that are there.</summary>
	public TransferRequest Request { get; set; } = request;

	public string LoginKey => Request.Target.Key;

	public TransferState State { get; set; } = TransferState.Queued;

	public int Attempt { get; set; }

	public TransferProgress Progress { get; set; }

	public TransferSpeed Speed { get; } = new();

	public DateTimeOffset QueuedAt { get; } = queuedAt;

	public DateTimeOffset? StartedAt { get; set; }

	public DateTimeOffset? FinishedAt { get; set; }

	public DateTimeOffset? RetryAt { get; set; }

	public TransferOutcome? Outcome { get; set; }

	public Exception? Failure { get; set; }

	/// <summary>How many times the queue started it again by itself since it was added or last retried by a person.</summary>
	public int AutomaticRetries { get; set; }

	/// <summary>
	/// The place in the line of the current queueing, from a counter of the queue; the line is first come, first served over all logins. A canceled or retried job leaves entries behind that no longer
	/// have its current number, and those are skipped.
	/// </summary>
	public long QueueNumber { get; set; }

	/// <summary>Set while the job is connecting or running: canceling it stops the work of its lane.</summary>
	public CancellationTokenSource? Cancellation { get; set; }

	public CancellationToken Token
		=> Cancellation?.Token ?? CancellationToken.None;

	/// <summary>Set while a job that failed waits for the time of its next try.</summary>
	public ITimer? RetryTimer { get; set; }

	/// <summary>The timestamp at which the progress was last passed on to the handlers.</summary>
	public long LastProgressTold { get; set; }

	/// <summary>The progress change that has not been told yet, so that a newer one can take its place instead of piling up behind a slow handler.</summary>
	public PendingChange? PendingProgress { get; set; }

	public bool IsFinished
		=> State is TransferState.Completed or TransferState.CompletedWithErrors or TransferState.Failed or TransferState.Canceled;
}

/// <summary>A change that was made and is waiting for its turn to be told.</summary>
internal sealed class PendingChange(TransferChange change, TransferJob job, TransferSnapshot transfer)
{
	public TransferChange Change { get; } = change;

	public TransferJob Job { get; } = job;

	public TransferSnapshot Transfer { get; set; } = transfer;
}
