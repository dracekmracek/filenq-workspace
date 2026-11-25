// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.RemoteFiles.Sync;

/// <summary>What a comparison of two files with the same name comes to.</summary>
internal enum SyncVerdict
{
	/// <summary>Nothing to do.</summary>
	Same,

	/// <summary>The file of this computer goes to the server.</summary>
	SendLocal,

	/// <summary>The file of the server comes to this computer.</summary>
	SendRemote,

	/// <summary>One direction: the file at the destination is newer and is left alone.</summary>
	DestinationNewer,

	/// <summary>Both directions: nothing says which of the two is the one to keep.</summary>
	Conflict,
}

/// <summary>What is known of one of two files that are compared. A value that the listing did not give is <see langword="null"/>.</summary>
/// <param name="Size">The size in bytes.</param>
/// <param name="Modified">The modification time.</param>
/// <param name="TimeUsable">The time is exact: two equal times mean that nothing was written in between.</param>
internal readonly record struct SyncFileSide(long? Size, DateTimeOffset? Modified, bool TimeUsable);

/// <param name="Verdict">What to do.</param>
/// <param name="Reason">Why, for a transfer.</param>
/// <param name="TimesNotCompared">The times were asked for and could not be used, so that the size decided alone.</param>
internal readonly record struct SyncDecisionResult(SyncVerdict Verdict, SyncReason Reason, bool TimesNotCompared);

/// <summary>The rules that turn two files into an action or into nothing. Pure: it reads no file and asks no server.</summary>
internal static class SyncDecision
{
	/// <param name="options">The direction, the criteria, the tolerance and whether a newer file at the destination is replaced.</param>
	/// <param name="local">The file on this computer.</param>
	/// <param name="remote">The file on the server.</param>
	/// <param name="ignoreTimes">The times are not looked at: a server that cannot keep a modification time gives every file that it receives the time of its arrival, which would show it as newer than its source.</param>
	public static SyncDecisionResult Decide(SyncOptions options, SyncFileSide local, SyncFileSide remote, bool ignoreTimes)
	{
		bool wantsTime = (options.Compare & SyncCompare.Time) is not 0;
		bool timesUsable = wantsTime && !ignoreTimes && local is { Modified: not null, TimeUsable: true } && remote is { Modified: not null, TimeUsable: true };
		bool timesNotCompared = wantsTime && !timesUsable;

		// When the times cannot be used the size is looked at in their place, so that a comparison always compares something.
		bool sizeKnown = ((options.Compare & SyncCompare.Size) is not 0 || timesNotCompared) && local.Size is not null && remote.Size is not null;
		bool sizeDiffers = sizeKnown && local.Size != remote.Size;
		int order = 0;

		if (timesUsable)
		{
			TimeSpan delta = local.Modified!.Value - remote.Modified!.Value;
			order = delta > options.TimeTolerance ? 1 : delta < -options.TimeTolerance ? -1 : 0;
		}

		if (!sizeDiffers && order is 0)
			return new SyncDecisionResult(SyncVerdict.Same, SyncReason.Missing, timesNotCompared);

		switch (options.Direction)
		{
			case SyncDirection.Both:
				if (order > 0)
					return new SyncDecisionResult(SyncVerdict.SendLocal, SyncReason.Newer, timesNotCompared);

				if (order < 0)
					return new SyncDecisionResult(SyncVerdict.SendRemote, SyncReason.Newer, timesNotCompared);

				return new SyncDecisionResult(SyncVerdict.Conflict, SyncReason.Missing, timesNotCompared);

			case SyncDirection.LocalToRemote:
				if (order < 0)
				{
					return options.OverwriteNewer
						? new SyncDecisionResult(SyncVerdict.SendLocal, SyncReason.ReplacesNewer, timesNotCompared)
						: new SyncDecisionResult(SyncVerdict.DestinationNewer, SyncReason.Missing, timesNotCompared);
				}

				return new SyncDecisionResult(SyncVerdict.SendLocal, order > 0 ? SyncReason.Newer : SyncReason.SizeDiffers, timesNotCompared);

			default:
				if (order > 0)
				{
					return options.OverwriteNewer
						? new SyncDecisionResult(SyncVerdict.SendRemote, SyncReason.ReplacesNewer, timesNotCompared)
						: new SyncDecisionResult(SyncVerdict.DestinationNewer, SyncReason.Missing, timesNotCompared);
				}

				return new SyncDecisionResult(SyncVerdict.SendRemote, order < 0 ? SyncReason.Newer : SyncReason.SizeDiffers, timesNotCompared);
		}
	}
}
