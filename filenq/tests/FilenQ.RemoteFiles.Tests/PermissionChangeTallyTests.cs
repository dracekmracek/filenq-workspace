// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.RemoteFiles.Tests;

/// <summary>The numbers of a walk that changes permissions and the reports of them, which the walk of SFTP and the one of the neutral layer share.</summary>
[TestClass]
public sealed class PermissionChangeTallyTests
{
	private static readonly InvalidOperationException s_error = new("refused");

	[TestMethod]
	public void Every_kind_of_item_is_reported_when_it_is_counted_and_adds_to_the_items_looked_at()
	{
		ManualClock clock = new();
		Reports reports = new();
		PermissionChangeTally tally = new(reports, TimeSpan.Zero, clock);

		tally.Changed();
		tally.Unchanged();
		tally.LinkSkipped();
		tally.OtherSkipped();
		tally.Failed("/p", s_error);

		CollectionAssert.AreEqual(
			new[]
			{
				new PermissionChangeProgress(1, 1, 0),
				new PermissionChangeProgress(2, 1, 0),
				new PermissionChangeProgress(3, 1, 0),
				new PermissionChangeProgress(4, 1, 0),
				new PermissionChangeProgress(5, 1, 1),
			},
			reports.Items.ToArray(),
			"one report for every item, with the items of all kinds in the first number");
	}

	[TestMethod]
	public void A_report_waits_for_the_interval_and_is_made_when_the_interval_has_just_passed()
	{
		ManualClock clock = new();
		Reports reports = new();
		PermissionChangeTally tally = new(reports, TimeSpan.FromMilliseconds(100), clock);

		tally.Changed();
		clock.Advance(TimeSpan.FromMilliseconds(99));
		tally.Changed();
		clock.Advance(TimeSpan.FromMilliseconds(1));
		tally.Changed();

		CollectionAssert.AreEqual(
			new[] { new PermissionChangeProgress(1, 1, 0), new PermissionChangeProgress(3, 3, 0) },
			reports.Items.ToArray(),
			"the first item, none a moment before the interval has passed, and one when it has");
	}

	[TestMethod]
	public void The_end_is_reported_whatever_the_time_and_gives_what_was_counted()
	{
		ManualClock clock = new();
		Reports reports = new();
		PermissionChangeTally tally = new(reports, TimeSpan.FromHours(1), clock);

		tally.Changed();
		tally.Unchanged();
		tally.LinkSkipped();
		tally.OtherSkipped();
		tally.Failed("/p", s_error);
		PermissionChangeResult result = tally.Finish();

		CollectionAssert.AreEqual(new[] { new PermissionChangeProgress(1, 1, 0), new PermissionChangeProgress(5, 1, 1) }, reports.Items.ToArray());
		Assert.AreEqual((1, 1, 1, 1, 1), (result.Changed, result.Unchanged, result.LinksSkipped, result.OthersSkipped, result.FailuresTotal));
		Assert.AreEqual(5, result.Visited);
		PermissionChangeFailure failure = Assert.ContainsSingle(result.Failures);
		Assert.AreEqual("/p", failure.Path);
		Assert.AreSame(s_error, failure.Error);
		Assert.AreEqual(1, tally.ChangedCount);
	}

	[TestMethod]
	public void A_tally_that_nobody_listens_to_counts_all_the_same()
	{
		PermissionChangeTally tally = new(null, TimeSpan.Zero);

		tally.Changed();
		tally.Failed("/p", s_error);
		PermissionChangeResult result = tally.Finish();

		Assert.AreEqual((1, 0, 0, 0, 1), (result.Changed, result.Unchanged, result.LinksSkipped, result.OthersSkipped, result.FailuresTotal));
	}

	private sealed class Reports : IProgress<PermissionChangeProgress>
	{
		public List<PermissionChangeProgress> Items { get; } = [];

		public void Report(PermissionChangeProgress value)
			=> Items.Add(value);
	}

	/// <summary>A clock that only moves when the test says so: a tick is a millisecond.</summary>
	private sealed class ManualClock : TimeProvider
	{
		private long _now;

		public override long TimestampFrequency
			=> 1000;

		public override long GetTimestamp()
			=> Interlocked.Read(ref _now);

		public void Advance(TimeSpan by)
			=> Interlocked.Add(ref _now, (long)by.TotalMilliseconds);
	}
}
