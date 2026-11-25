// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote.Transfers;

namespace FilenQ.Remote.Tests;

/// <summary>The speed of a transfer over its last seconds: what the samples say, what is forgotten, and a link that reports far more often than the ring has room for.</summary>
[TestClass]
public sealed class TransferSpeedTests
{
	private readonly ManualTimeProvider _time = new();
	private readonly TransferSpeed _speed = new();

	private void Step(TimeSpan after, long bytes)
	{
		_time.Advance(after);
		_speed.Add(_time, _time.GetTimestamp(), bytes);
	}

	private double? Now()
		=> _speed.BytesPerSecond(_time, _time.GetTimestamp());

	[TestMethod]
	public void Nothing_and_one_sample_say_nothing()
	{
		Assert.IsNull(Now());

		Step(TimeSpan.Zero, 0);

		Assert.IsNull(Now());

		_time.Advance(TimeSpan.FromSeconds(2));

		Assert.IsNull(Now(), "one sample is still not a speed");
	}

	[TestMethod]
	public void The_speed_is_the_bytes_between_the_oldest_and_the_newest_sample_over_the_time_between_them()
	{
		Step(TimeSpan.Zero, 0);
		Step(TimeSpan.FromSeconds(1), 1_000_000);

		Assert.AreEqual(1_000_000, Now()!.Value, 0.001);

		Step(TimeSpan.FromSeconds(1), 3_000_000);

		Assert.AreEqual(1_500_000, Now()!.Value, 0.001, "three megabytes in two seconds");
	}

	[TestMethod]
	public void Less_than_half_a_second_between_the_samples_says_nothing_and_half_a_second_does()
	{
		Step(TimeSpan.Zero, 0);
		Step(TimeSpan.FromMilliseconds(499), 1_000);

		Assert.IsNull(Now(), "a number from half a second less jumps wildly");

		Step(TimeSpan.FromMilliseconds(1), 1_001);

		Assert.AreEqual(2_002, Now()!.Value, 0.001);
	}

	[TestMethod]
	public void A_sample_older_than_the_window_is_forgotten_and_a_speed_with_no_sample_left_is_unknown()
	{
		Step(TimeSpan.Zero, 0);
		Step(TimeSpan.FromSeconds(1), 1_000_000);
		Step(TimeSpan.FromSeconds(1), 1_500_000);

		_time.Advance(TimeSpan.FromSeconds(4));

		Assert.AreEqual(500_000, Now()!.Value, 0.001, "the first sample is six seconds old now; the others are five and four");

		_time.Advance(TimeSpan.FromMilliseconds(1));

		Assert.IsNull(Now(), "the one that is five seconds and a millisecond old goes too, and one sample is no speed");

		_time.Advance(TimeSpan.FromSeconds(10));

		Assert.IsNull(Now(), "nothing is left");
	}

	[TestMethod]
	public void A_sample_that_is_exactly_as_old_as_the_window_still_counts()
	{
		Step(TimeSpan.Zero, 0);
		Step(TimeSpan.FromSeconds(5), 5_000_000);

		Assert.AreEqual(1_000_000, Now()!.Value, 0.001);
	}

	[TestMethod]
	public void A_count_that_went_back_starts_the_speed_over()
	{
		Step(TimeSpan.Zero, 0);
		Step(TimeSpan.FromSeconds(1), 1_000_000);
		Step(TimeSpan.FromSeconds(1), 100);

		Assert.IsNull(Now(), "a retry of a folder counts from nothing again: the old samples say nothing about it");

		Step(TimeSpan.FromSeconds(1), 500_100);

		Assert.AreEqual(500_000, Now()!.Value, 0.001, "half a megabyte in the second since the count went back");
	}

	[TestMethod]
	public void Reset_forgets_everything()
	{
		Step(TimeSpan.Zero, 0);
		Step(TimeSpan.FromSeconds(1), 1_000_000);
		_speed.Reset();

		Assert.IsNull(Now());

		Step(TimeSpan.FromSeconds(1), 1_000_000);

		Assert.IsNull(Now(), "one sample after the reset");
	}

	[TestMethod]
	public void A_link_that_reports_every_millisecond_still_has_a_speed_over_the_whole_window()
	{
		for (int step = 1; step <= 600; step++)
			Step(TimeSpan.FromMilliseconds(1), step * 1_000L);

		Assert.AreEqual(1_000_000, Now()!.Value, 1, "after 600 ms: more than the least span, so a speed");

		for (int step = 601; step <= 10_000; step++)
			Step(TimeSpan.FromMilliseconds(1), step * 1_000L);

		Assert.AreEqual(1_000_000, Now()!.Value, 1, "after ten seconds of a report every millisecond");
	}

	[TestMethod]
	public void More_samples_than_the_ring_holds_still_give_the_speed_of_the_recent_past()
	{
		// A sample every 50 ms is a hundred in the window: more than the ring holds, so the oldest ones are pushed out by newer ones.
		for (int step = 1; step <= 600; step++)
			Step(TimeSpan.FromMilliseconds(50), step * 50_000L);

		Assert.AreEqual(1_000_000, Now()!.Value, 1);

		// And it follows a change of the speed: the next second is moved at ten times the speed.
		long bytes = 600 * 50_000L;

		for (int step = 1; step <= 100; step++)
		{
			bytes += 500_000;
			Step(TimeSpan.FromMilliseconds(50), bytes);
		}

		Assert.AreEqual(10_000_000, Now()!.Value, 10, "five seconds at the new speed: the old one is out of the window");
	}

	[TestMethod]
	public void A_full_ring_drops_its_oldest_sample_and_keeps_the_newest()
	{
		// 70 samples 50 ms apart are more than the 64 that the ring holds. The first 19 steps move nothing, the rest 2,000 bytes per second.
		Step(TimeSpan.Zero, 0);

		for (int step = 1; step <= 69; step++)
			Step(TimeSpan.FromMilliseconds(50), step <= 19 ? 0 : (step - 19) * 100L);

		// The ring holds the samples 6 to 69: from 0.30 s with no bytes to 3.45 s with 5,000.
		Assert.AreEqual(5_000 / 3.15, Now()!.Value, 0.01);
	}

	[TestMethod]
	public void A_report_that_moved_nothing_is_a_stand_still_and_not_a_new_start()
	{
		Step(TimeSpan.Zero, 0);
		Step(TimeSpan.FromSeconds(1), 1_000);
		Step(TimeSpan.FromMilliseconds(200), 1_000);

		Assert.AreEqual(1_000 / 1.2, Now()!.Value, 0.001, "the stand still is part of the span");
	}

	[TestMethod]
	public void A_report_exactly_one_interval_after_the_sample_before_the_newest_is_a_sample_of_its_own()
	{
		Step(TimeSpan.Zero, 0);
		Step(TimeSpan.FromMilliseconds(50), 1_000);
		Step(TimeSpan.FromMilliseconds(50), 2_000);

		// The oldest sample is older than the window now, the second one is not: it is the start of the span, because the third one did not take its place.
		Step(TimeSpan.FromMilliseconds(4_930), 6_000);

		Assert.AreEqual(5_000 / 4.98, Now()!.Value, 0.001);
	}

	[TestMethod]
	public void The_constants_are_what_the_documentation_says()
	{
		Assert.AreEqual(TimeSpan.FromSeconds(5), TransferSpeed.Window);
		Assert.AreEqual(TimeSpan.FromMilliseconds(500), TransferSpeed.MinSpan);
		Assert.AreEqual(TimeSpan.FromMilliseconds(100), TransferSpeed.SampleInterval);
	}
}
