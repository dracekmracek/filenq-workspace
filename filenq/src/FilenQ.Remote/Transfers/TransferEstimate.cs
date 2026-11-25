// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Remote.Transfers;

/// <summary>What a list of transfers says about the end of one that runs.</summary>
public static class TransferEstimate
{
	/// <summary>An end that is further away than this is not told: a speed of a few bytes says nothing about when it will be over.</summary>
	public static readonly TimeSpan Longest = TimeSpan.FromDays(1);

	/// <summary>
	/// How long a transfer needs to move what is left at <paramref name="bytesPerSecond"/>, or <see langword="null"/> when that cannot be said: the size is not known (a folder is planned while it is moved), nothing
	/// has been measured yet, or the end is more than <see cref="Longest"/> away. Zero when everything has been moved, whatever the speed.
	/// </summary>
	public static TimeSpan? RemainingTime(TransferProgress progress, double? bytesPerSecond)
	{
		if (progress.TotalBytes is not { } total)
			return null;

		long left = total - progress.BytesTransferred;

		if (left <= 0)
			return TimeSpan.Zero;

		if (bytesPerSecond is not > 0)
			return null;

		double seconds = left / bytesPerSecond.Value;

		return seconds > Longest.TotalSeconds ? null : TimeSpan.FromSeconds(seconds);
	}
}
