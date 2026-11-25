// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Remote.Transfers;

/// <summary>Limits and timings of a <see cref="TransferManager"/>.</summary>
public sealed class TransferManagerOptions
{
	/// <summary>The most transfers that run at the same time, over all logins. Each has a session of its own.</summary>
	public int MaxActiveTransfers { get; init; } = 8;

	/// <summary>
	/// The most transfers of one login that run at the same time. Servers limit the connections of a user, and the browsing of the server and the saves of edited files use some of them too, so this stays
	/// below what a server usually allows. A larger value than <see cref="RemoteSessionsOptions.MaxTransferSessions"/> only makes the transfers wait for a session.
	/// </summary>
	public int MaxTransfersPerLogin { get; init; } = RemoteSessions.DefaultMaxTransferSessions;

	/// <summary>
	/// How often a transfer that lost its connection, did not get an answer in time, or met a server that did not take it now is started again by itself, with what is there from the last attempt (a
	/// download continues in its part file). 0 switches it off. A login that could not be opened is never tried again by itself: it is the person's to look at.
	/// </summary>
	public int MaxAutomaticRetries { get; init; } = 3;

	/// <summary>The wait before the first automatic retry; each one after it waits twice as long, up to <see cref="MaxRetryDelay"/>.</summary>
	public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(5);

	public TimeSpan MaxRetryDelay { get; init; } = TimeSpan.FromMinutes(1);

	/// <summary>How seldom a running transfer reports its progress (a transfer reports far more often than a screen can show).</summary>
	public TimeSpan ProgressInterval { get; init; } = TimeSpan.FromMilliseconds(250);

	/// <summary>The most transfers that may be waiting or running; another one is refused. A folder is one transfer, so this is far more than anybody queues.</summary>
	public int MaxUnfinished { get; init; } = 10_000;

	/// <summary>How many finished transfers the queue keeps for the list; when there are more, the oldest are removed (and announced).</summary>
	public int MaxFinishedKept { get; init; } = 1_000;

	internal void Validate()
	{
		if (MaxActiveTransfers is < 1 or > 64)
			throw new ArgumentOutOfRangeException(nameof(MaxActiveTransfers), MaxActiveTransfers, "The number of transfers that run at once must be between 1 and 64.");

		if (MaxTransfersPerLogin is < 1 or > RemoteSessions.MaxTransferSessionsLimit)
			throw new ArgumentOutOfRangeException(nameof(MaxTransfersPerLogin), MaxTransfersPerLogin, $"The number of transfers of one login must be between 1 and {RemoteSessions.MaxTransferSessionsLimit}.");

		if (MaxAutomaticRetries is < 0 or > 10)
			throw new ArgumentOutOfRangeException(nameof(MaxAutomaticRetries), MaxAutomaticRetries, "The number of automatic retries must be between 0 and 10.");

		ArgumentOutOfRangeException.ThrowIfLessThan(RetryDelay, TimeSpan.Zero);
		ArgumentOutOfRangeException.ThrowIfLessThan(MaxRetryDelay, RetryDelay);
		ArgumentOutOfRangeException.ThrowIfLessThan(ProgressInterval, TimeSpan.Zero);
		ArgumentOutOfRangeException.ThrowIfLessThan(MaxUnfinished, 1);
		ArgumentOutOfRangeException.ThrowIfLessThan(MaxFinishedKept, 0);
	}
}
