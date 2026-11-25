// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles.Sync;

namespace FilenQ.RemoteFiles.Tests;

/// <summary>What two files with one name come to: the rules of the comparison, without any file or server.</summary>
[TestClass]
public sealed class SyncDecisionTests
{
	private static readonly DateTimeOffset Base = new(2024, 5, 6, 7, 8, 9, TimeSpan.Zero);

	private static SyncFileSide Side(long? size, double seconds = 0, bool usable = true)
		=> new(size, Base.AddSeconds(seconds), usable);

	private static SyncOptions Options(
		SyncDirection direction = SyncDirection.LocalToRemote,
		bool overwriteNewer = false,
		SyncCompare compare = SyncCompare.Size | SyncCompare.Time,
		TimeSpan? tolerance = null)
		=> new() { Direction = direction, OverwriteNewer = overwriteNewer, Compare = compare, TimeTolerance = tolerance ?? TimeSpan.FromSeconds(2) };

	private static void AssertDecision(SyncDecisionResult actual, SyncVerdict verdict, SyncReason? reason = null, bool timesNotCompared = false)
	{
		Assert.AreEqual(verdict, actual.Verdict);

		if (reason is { } expected)
			Assert.AreEqual(expected, actual.Reason);

		Assert.AreEqual(timesNotCompared, actual.TimesNotCompared);
	}

	[TestMethod]
	[DataRow(SyncDirection.LocalToRemote)]
	[DataRow(SyncDirection.RemoteToLocal)]
	[DataRow(SyncDirection.Both)]
	public void Files_of_one_size_and_one_time_are_the_same_in_every_direction(SyncDirection direction)
		=> AssertDecision(SyncDecision.Decide(Options(direction), Side(10), Side(10), ignoreTimes: false), SyncVerdict.Same);

	[TestMethod]
	public void Times_that_differ_by_no_more_than_the_tolerance_are_the_same_time_and_one_tick_more_is_not()
	{
		AssertDecision(SyncDecision.Decide(Options(), Side(10, 2), Side(10), ignoreTimes: false), SyncVerdict.Same);
		AssertDecision(SyncDecision.Decide(Options(), Side(10), Side(10, 2), ignoreTimes: false), SyncVerdict.Same);

		SyncFileSide later = new(10, Base.AddSeconds(2).AddTicks(1), true);

		AssertDecision(SyncDecision.Decide(Options(), later, Side(10), ignoreTimes: false), SyncVerdict.SendLocal, SyncReason.Newer);
		AssertDecision(SyncDecision.Decide(Options(tolerance: TimeSpan.Zero), new SyncFileSide(10, Base.AddTicks(1), true), Side(10), ignoreTimes: false), SyncVerdict.SendLocal, SyncReason.Newer);
		AssertDecision(SyncDecision.Decide(Options(tolerance: TimeSpan.Zero), Side(10), Side(10), ignoreTimes: false), SyncVerdict.Same);
	}

	[TestMethod]
	public void Towards_the_server_a_newer_file_is_sent_and_a_file_of_another_size_with_the_same_time_is_too()
	{
		AssertDecision(SyncDecision.Decide(Options(), Side(10, 60), Side(10), ignoreTimes: false), SyncVerdict.SendLocal, SyncReason.Newer);
		AssertDecision(SyncDecision.Decide(Options(), Side(11), Side(10), ignoreTimes: false), SyncVerdict.SendLocal, SyncReason.SizeDiffers);
		AssertDecision(SyncDecision.Decide(Options(), Side(11, 1), Side(10), ignoreTimes: false), SyncVerdict.SendLocal, SyncReason.SizeDiffers, timesNotCompared: false);
	}

	[TestMethod]
	public void Towards_the_server_a_newer_file_there_is_left_alone_unless_it_may_be_replaced()
	{
		AssertDecision(SyncDecision.Decide(Options(), Side(10), Side(10, 60), ignoreTimes: false), SyncVerdict.DestinationNewer);
		AssertDecision(SyncDecision.Decide(Options(), Side(11), Side(10, 60), ignoreTimes: false), SyncVerdict.DestinationNewer, reason: null);
		AssertDecision(SyncDecision.Decide(Options(overwriteNewer: true), Side(10), Side(10, 60), ignoreTimes: false), SyncVerdict.SendLocal, SyncReason.ReplacesNewer);
	}

	[TestMethod]
	public void Towards_this_computer_the_rules_are_the_same_the_other_way_round()
	{
		SyncOptions down = Options(SyncDirection.RemoteToLocal);

		AssertDecision(SyncDecision.Decide(down, Side(10), Side(10, 60), ignoreTimes: false), SyncVerdict.SendRemote, SyncReason.Newer);
		AssertDecision(SyncDecision.Decide(down, Side(10), Side(11), ignoreTimes: false), SyncVerdict.SendRemote, SyncReason.SizeDiffers);
		AssertDecision(SyncDecision.Decide(down, Side(10, 60), Side(10), ignoreTimes: false), SyncVerdict.DestinationNewer);
		AssertDecision(SyncDecision.Decide(Options(SyncDirection.RemoteToLocal, overwriteNewer: true), Side(10, 60), Side(10), ignoreTimes: false), SyncVerdict.SendRemote, SyncReason.ReplacesNewer);
	}

	[TestMethod]
	public void In_both_directions_the_newer_file_wins_and_two_files_that_cannot_be_ordered_are_a_conflict()
	{
		SyncOptions both = Options(SyncDirection.Both);

		AssertDecision(SyncDecision.Decide(both, Side(10, 60), Side(10), ignoreTimes: false), SyncVerdict.SendLocal, SyncReason.Newer);
		AssertDecision(SyncDecision.Decide(both, Side(10), Side(10, 60), ignoreTimes: false), SyncVerdict.SendRemote, SyncReason.Newer);
		AssertDecision(SyncDecision.Decide(both, Side(11, 60), Side(10), ignoreTimes: false), SyncVerdict.SendLocal, SyncReason.Newer);
		AssertDecision(SyncDecision.Decide(both, Side(11), Side(10), ignoreTimes: false), SyncVerdict.Conflict, reason: null);
		AssertDecision(SyncDecision.Decide(both, Side(11, 1), Side(10), ignoreTimes: false), SyncVerdict.Conflict, reason: null);
	}

	[TestMethod]
	public void In_both_directions_overwriting_newer_files_is_not_a_question()
		=> AssertDecision(SyncDecision.Decide(Options(SyncDirection.Both, overwriteNewer: true), Side(10), Side(10, 60), ignoreTimes: false), SyncVerdict.SendRemote, SyncReason.Newer);

	[TestMethod]
	public void A_comparison_by_size_alone_does_not_look_at_the_times()
	{
		SyncOptions size = Options(compare: SyncCompare.Size);

		AssertDecision(SyncDecision.Decide(size, Side(10, 600), Side(10), ignoreTimes: false), SyncVerdict.Same);
		AssertDecision(SyncDecision.Decide(size, Side(10), Side(10, 600), ignoreTimes: false), SyncVerdict.Same);
		AssertDecision(SyncDecision.Decide(size, Side(11, -600), Side(10), ignoreTimes: false), SyncVerdict.SendLocal, SyncReason.SizeDiffers);
	}

	[TestMethod]
	public void A_comparison_by_time_alone_does_not_look_at_the_sizes()
	{
		SyncOptions time = Options(compare: SyncCompare.Time);

		AssertDecision(SyncDecision.Decide(time, Side(11), Side(10), ignoreTimes: false), SyncVerdict.Same);
		AssertDecision(SyncDecision.Decide(time, Side(11, 60), Side(10), ignoreTimes: false), SyncVerdict.SendLocal, SyncReason.Newer);
	}

	[TestMethod]
	public void A_size_that_the_server_did_not_give_is_not_compared()
	{
		AssertDecision(SyncDecision.Decide(Options(), Side(10), Side(null), ignoreTimes: false), SyncVerdict.Same);
		AssertDecision(SyncDecision.Decide(Options(), Side(10, 60), Side(null), ignoreTimes: false), SyncVerdict.SendLocal, SyncReason.Newer);
		AssertDecision(SyncDecision.Decide(Options(compare: SyncCompare.Size), Side(10, 60), Side(null), ignoreTimes: false), SyncVerdict.Same);
	}

	[TestMethod]
	public void A_time_that_is_not_exact_is_not_compared_and_the_size_decides_alone()
	{
		AssertDecision(SyncDecision.Decide(Options(), Side(10, 600), Side(10, 0, usable: false), ignoreTimes: false), SyncVerdict.Same, timesNotCompared: true);
		AssertDecision(SyncDecision.Decide(Options(), Side(11, -600), Side(10, 0, usable: false), ignoreTimes: false), SyncVerdict.SendLocal, SyncReason.SizeDiffers, timesNotCompared: true);
		AssertDecision(SyncDecision.Decide(Options(SyncDirection.RemoteToLocal), Side(10), Side(11, 0, usable: false), ignoreTimes: false), SyncVerdict.SendRemote, SyncReason.SizeDiffers, timesNotCompared: true);
		AssertDecision(SyncDecision.Decide(Options(), Side(10, 600, usable: false), Side(10), ignoreTimes: false), SyncVerdict.Same, timesNotCompared: true);
		AssertDecision(SyncDecision.Decide(Options(), Side(11, 0, usable: false), Side(10, 600), ignoreTimes: false), SyncVerdict.SendLocal, SyncReason.SizeDiffers, timesNotCompared: true);
	}

	[TestMethod]
	public void When_the_times_cannot_be_used_the_size_is_looked_at_even_if_only_the_time_was_asked_for()
	{
		SyncOptions time = Options(compare: SyncCompare.Time);

		AssertDecision(SyncDecision.Decide(time, Side(11), Side(10, 0, usable: false), ignoreTimes: false), SyncVerdict.SendLocal, SyncReason.SizeDiffers, timesNotCompared: true);
		AssertDecision(SyncDecision.Decide(time, Side(10), Side(10, 0, usable: false), ignoreTimes: false), SyncVerdict.Same, timesNotCompared: true);
	}

	[TestMethod]
	public void A_server_that_cannot_keep_a_time_is_compared_by_size_whatever_its_times_say()
	{
		AssertDecision(SyncDecision.Decide(Options(), Side(10), Side(10, 600), ignoreTimes: true), SyncVerdict.Same, timesNotCompared: true);
		AssertDecision(SyncDecision.Decide(Options(), Side(11, 600), Side(10), ignoreTimes: true), SyncVerdict.SendLocal, SyncReason.SizeDiffers, timesNotCompared: true);
	}

	[TestMethod]
	public void No_time_to_compare_is_not_a_complaint_when_the_times_were_not_asked_for()
		=> AssertDecision(SyncDecision.Decide(Options(compare: SyncCompare.Size), Side(10), Side(10, 0, usable: false), ignoreTimes: true), SyncVerdict.Same, timesNotCompared: false);

	[TestMethod]
	public void In_both_directions_files_that_cannot_be_ordered_by_time_are_a_conflict_when_they_differ()
	{
		SyncOptions both = Options(SyncDirection.Both);

		AssertDecision(SyncDecision.Decide(both, Side(11), Side(10, 0, usable: false), ignoreTimes: false), SyncVerdict.Conflict, timesNotCompared: true);
		AssertDecision(SyncDecision.Decide(both, Side(10), Side(10, 0, usable: false), ignoreTimes: false), SyncVerdict.Same, timesNotCompared: true);
	}
}
