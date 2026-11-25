// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Ftp.Tests;

[TestClass]
public sealed class TransferProgressTests
{
	private static readonly TimeSpan s_interval = TimeSpan.FromMilliseconds(100);

	/// <summary>Collects what is delivered, in the order it is delivered, without posting anywhere.</summary>
	private sealed class Collector : IProgress<FtpTransferProgress>
	{
		private readonly Lock _gate = new();
		private readonly List<FtpTransferProgress> _items = [];

		public FtpTransferProgress[] Items
		{
			get
			{
				lock (_gate)
					return [.. _items];
			}
		}

		public void Report(FtpTransferProgress value)
		{
			lock (_gate)
				_items.Add(value);
		}
	}

	[TestMethod]
	public void The_first_report_is_delivered_and_then_at_most_one_per_interval()
	{
		ManualTimeProvider time = new();
		Collector collector = new();
		TransferProgress progress = new(collector, s_interval, time);

		progress.Report(10);
		time.Advance(TimeSpan.FromMilliseconds(50));
		progress.Report(20);
		time.Advance(TimeSpan.FromMilliseconds(49));
		progress.Report(30);
		time.Advance(TimeSpan.FromMilliseconds(1));
		progress.Report(40);
		time.Advance(TimeSpan.FromMilliseconds(100));
		progress.Report(50);

		CollectionAssert.AreEqual(new long[] { 10, 40, 50 }, collector.Items.Select(static item => item.BytesTransferred).ToArray());
	}

	[TestMethod]
	public void Progress_never_goes_backwards_or_repeats()
	{
		ManualTimeProvider time = new();
		Collector collector = new();
		TransferProgress progress = new(collector, s_interval, time);

		progress.Report(100);
		time.Advance(TimeSpan.FromSeconds(1));
		progress.Report(50);
		time.Advance(TimeSpan.FromSeconds(1));
		progress.Report(100);
		time.Advance(TimeSpan.FromSeconds(1));
		progress.Report(101);

		CollectionAssert.AreEqual(new long[] { 100, 101 }, collector.Items.Select(static item => item.BytesTransferred).ToArray());
	}

	[TestMethod]
	public void A_resumed_transfer_counts_from_where_it_continues_and_knows_the_whole()
	{
		ManualTimeProvider time = new();
		Collector collector = new();
		TransferProgress progress = new(collector, s_interval, time);
		progress.Begin(1000, 5000);

		progress.ReportNow(0);
		time.Advance(TimeSpan.FromSeconds(1));
		progress.Report(10);

		Assert.AreEqual(new FtpTransferProgress(1000, 5000), collector.Items[0]);
		Assert.AreEqual(new FtpTransferProgress(1010, 5000), collector.Items[1]);
	}

	[TestMethod]
	public void The_start_and_the_end_are_delivered_whatever_the_interval()
	{
		ManualTimeProvider time = new();
		Collector collector = new();
		TransferProgress progress = new(collector, TimeSpan.FromHours(1), time);
		progress.Begin(0, 100);

		progress.ReportNow(0);
		progress.Report(10);
		progress.ReportFinal(100);

		CollectionAssert.AreEqual(new long[] { 0, 100 }, collector.Items.Select(static item => item.BytesTransferred).ToArray());
	}

	[TestMethod]
	public void Every_report_is_a_sign_of_life_even_when_it_is_not_delivered()
	{
		ManualTimeProvider time = new();
		Collector collector = new();
		TransferProgress progress = new(collector, TimeSpan.FromHours(1), time);

		progress.Report(10);
		time.Advance(TimeSpan.FromSeconds(30));

		Assert.AreEqual(TimeSpan.FromSeconds(30), progress.Silence);

		progress.Report(20);

		Assert.AreEqual(TimeSpan.Zero, progress.Silence);
		Assert.HasCount(1, collector.Items);

		time.Advance(TimeSpan.FromSeconds(5));
		progress.ReportNow(30);

		Assert.AreEqual(TimeSpan.Zero, progress.Silence);

		time.Advance(TimeSpan.FromSeconds(5));
		progress.ReportFinal(40);

		Assert.AreEqual(TimeSpan.Zero, progress.Silence);
	}

	[TestMethod]
	public void The_silence_starts_when_the_transfer_does()
	{
		ManualTimeProvider time = new();
		TransferProgress progress = new(null, s_interval, time);

		time.Advance(TimeSpan.FromSeconds(5));
		progress.Touch();
		time.Advance(TimeSpan.FromSeconds(2));

		Assert.AreEqual(TimeSpan.FromSeconds(2), progress.Silence);
	}

	[TestMethod]
	public void Without_a_listener_nothing_is_delivered_and_the_silence_is_still_kept()
	{
		ManualTimeProvider time = new();
		TransferProgress progress = new(null, s_interval, time);

		time.Advance(TimeSpan.FromSeconds(3));
		progress.Report(1);
		progress.ReportNow(2);
		progress.ReportFinal(3);

		Assert.AreEqual(TimeSpan.Zero, progress.Silence);
	}

	[TestMethod]
	public void Reports_from_many_threads_reach_the_listener_in_the_order_of_their_values()
	{
		Collector collector = new();
		TransferProgress progress = new(collector, TimeSpan.Zero);

		_ = Parallel.For(1, 2000, new ParallelOptions { MaxDegreeOfParallelism = 8 }, value => progress.Report(value));

		long[] delivered = [.. collector.Items.Select(static item => item.BytesTransferred)];

		Assert.IsNotEmpty(delivered);

		for (int index = 1; index < delivered.Length; index++)
			Assert.IsGreaterThan(delivered[index - 1], delivered[index], "Progress went backwards or repeated.");
	}

	[TestMethod]
	[DataRow(0L, 100L, 0.0)]
	[DataRow(50L, 100L, 0.5)]
	[DataRow(150L, 100L, 1.0)]
	[DataRow(0L, 0L, 1.0)]
	public void The_fraction_is_between_nothing_and_everything(long done, long total, double expected)
		=> Assert.AreEqual(expected, new FtpTransferProgress(done, total).Fraction);

	[TestMethod]
	public void The_fraction_of_an_unknown_total_is_unknown()
		=> Assert.IsNull(new FtpTransferProgress(10, null).Fraction);
}
