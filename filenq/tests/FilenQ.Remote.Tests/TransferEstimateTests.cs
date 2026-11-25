// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote.Transfers;

namespace FilenQ.Remote.Tests;

/// <summary>How long a running transfer still needs, as far as that can be said. Pure logic: no queue, no clock.</summary>
[TestClass]
public sealed class TransferEstimateTests
{
	private static TransferProgress Moved(long bytes, long? total)
		=> new(bytes, total, 0, 0, 0, 0, null);

	[TestMethod]
	public void What_is_left_over_the_speed_is_the_time_that_is_left()
	{
		Assert.AreEqual(TimeSpan.FromSeconds(20), TransferEstimate.RemainingTime(Moved(10_000_000, 30_000_000), 1_000_000));
		Assert.AreEqual(TimeSpan.FromSeconds(0.5), TransferEstimate.RemainingTime(Moved(0, 1_000), 2_000));
		Assert.AreEqual(TimeSpan.FromSeconds(1), TransferEstimate.RemainingTime(Moved(99, 100), 1), "a single byte that is left is not nothing");
	}

	[TestMethod]
	public void A_size_that_is_not_known_says_nothing_not_even_when_the_speed_is()
	{
		Assert.IsNull(TransferEstimate.RemainingTime(Moved(10_000_000, null), 1_000_000), "a folder is planned while it is moved");
		Assert.IsNull(TransferEstimate.RemainingTime(Moved(0, null), null));
	}

	[TestMethod]
	public void A_speed_that_is_not_known_or_not_there_says_nothing_while_something_is_left()
	{
		Assert.IsNull(TransferEstimate.RemainingTime(Moved(10, 100), null), "nothing was measured yet");
		Assert.IsNull(TransferEstimate.RemainingTime(Moved(10, 100), 0), "the link stands still");
		Assert.IsNull(TransferEstimate.RemainingTime(Moved(10, 100), -5), "a speed below nothing is not a speed");
		Assert.IsNull(TransferEstimate.RemainingTime(Moved(10, 100), double.NaN));
		Assert.IsNull(TransferEstimate.RemainingTime(Moved(10, 100), -0.5), "a speed between nothing and minus one is no speed either");
		Assert.IsNull(TransferEstimate.RemainingTime(Moved(99, 100), null), "a single byte that is left is still something that is left");
		Assert.IsNull(TransferEstimate.RemainingTime(Moved(99, 100), 0), "a single byte that is left at a stand still");
	}

	[TestMethod]
	public void Nothing_left_takes_no_time_whatever_the_speed_is()
	{
		Assert.AreEqual(TimeSpan.Zero, TransferEstimate.RemainingTime(Moved(100, 100), null));
		Assert.AreEqual(TimeSpan.Zero, TransferEstimate.RemainingTime(Moved(100, 100), 0));
		Assert.AreEqual(TimeSpan.Zero, TransferEstimate.RemainingTime(Moved(150, 100), 10), "a server that sent more than it said");
		Assert.AreEqual(TimeSpan.Zero, TransferEstimate.RemainingTime(Moved(0, 0), null), "an empty file");
	}

	[TestMethod]
	public void An_end_more_than_a_day_away_is_not_told_and_a_day_is()
	{
		Assert.AreEqual(TimeSpan.FromDays(1), TransferEstimate.RemainingTime(Moved(0, 86_400), 1), "exactly a day");
		Assert.IsNull(TransferEstimate.RemainingTime(Moved(0, 86_401), 1), "a second more");
		Assert.IsNull(TransferEstimate.RemainingTime(Moved(0, 1_000_000_000_000), 1));
		Assert.AreEqual(TimeSpan.FromDays(1), TransferEstimate.Longest);
	}
}
