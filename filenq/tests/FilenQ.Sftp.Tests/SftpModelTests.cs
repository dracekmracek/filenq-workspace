// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net.Sockets;
using FilenQ.Connections.HostKeys;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace FilenQ.Sftp.Tests;

[TestClass]
public sealed class SftpModelTests
{
	private static readonly HostEndpoint Endpoint = new("files.example.test", 22);

	// ------------------------------------------------------------------ file versions

	private static SftpEntry Entry(long size, DateTimeOffset modified)
		=> new() { Name = "f", FullPath = "/f", Kind = SftpEntryKind.File, Size = size, Modified = modified };

	[TestMethod]
	public void A_version_is_the_size_and_the_modification_time_to_the_second()
	{
		DateTimeOffset time = new(2024, 5, 6, 7, 8, 9, TimeSpan.Zero);

		SftpFileVersion version = SftpFileVersion.Of(Entry(100, time.AddMilliseconds(750)));

		Assert.AreEqual(100L, version.Size);
		Assert.AreEqual(time, version.Modified, "the fraction of a second is dropped: the protocol does not carry it");
		Assert.IsTrue(version.Matches(new SftpFileVersion(100, time)));
		Assert.IsTrue(version.Matches(new SftpFileVersion(100, time.AddMilliseconds(999))));
		Assert.IsTrue(version.Matches(new SftpFileVersion(100, time.ToOffset(TimeSpan.FromHours(5)))), "the same instant in another offset");
	}

	[TestMethod]
	public void A_different_size_or_second_is_another_version()
	{
		DateTimeOffset time = new(2024, 5, 6, 7, 8, 9, TimeSpan.Zero);
		SftpFileVersion version = new(100, time);

		Assert.IsFalse(version.Matches(new SftpFileVersion(101, time)));
		Assert.IsFalse(version.Matches(new SftpFileVersion(100, time.AddSeconds(1))));
		Assert.IsFalse(version.Matches(new SftpFileVersion(100, time.AddSeconds(-1))));
	}

	// ------------------------------------------------------------------ progress

	[TestMethod]
	public void The_fraction_of_a_transfer_is_clamped_and_unknown_without_a_size()
	{
		Assert.AreEqual(0.5, new SftpTransferProgress(50, 100).Fraction);
		Assert.AreEqual(0.0, new SftpTransferProgress(0, 100).Fraction);
		Assert.AreEqual(1.0, new SftpTransferProgress(100, 100).Fraction);
		Assert.AreEqual(1.0, new SftpTransferProgress(150, 100).Fraction, "a file that grew while it was transferred");
		Assert.AreEqual(1.0, new SftpTransferProgress(0, 0).Fraction, "an empty file is done");
		Assert.IsNull(new SftpTransferProgress(5, null).Fraction);
	}

	[TestMethod]
	public void Progress_inside_the_interval_is_dropped_but_the_start_and_the_end_always_arrive()
	{
		List<SftpTransferProgress> seen = [];
		SftpSession.TransferProgress progress = new(new SyncProgress<SftpTransferProgress>(seen.Add), baseOffset: 1000, total: 5000, interval: TimeSpan.FromHours(1));

		progress.ReportNow(0);
		progress.Report(10);
		progress.Report(20);
		progress.Report(30);
		progress.ReportFinal(5000);

		CollectionAssert.AreEqual(new[] { 1000L, 5000L }, seen.Select(static p => p.BytesTransferred).ToArray(), "a resumed transfer starts where it continues");
		Assert.IsTrue(seen.All(static p => p.TotalBytes == 5000));
	}

	[TestMethod]
	public void Progress_without_an_interval_is_reported_each_time_but_never_backwards()
	{
		List<SftpTransferProgress> seen = [];
		SftpSession.TransferProgress progress = new(new SyncProgress<SftpTransferProgress>(seen.Add), baseOffset: 0, total: 100, interval: TimeSpan.Zero);

		progress.ReportNow(0);
		progress.Report(10);
		progress.Report(10);
		progress.Report(5);
		progress.Report(20);

		CollectionAssert.AreEqual(new[] { 0L, 10L, 20L }, seen.Select(static p => p.BytesTransferred).ToArray());
	}

	[TestMethod]
	public async Task Progress_reported_by_many_threads_reaches_the_caller_in_increasing_order()
	{
		List<long> seen = [];
		SftpSession.TransferProgress progress = new(new SyncProgress<SftpTransferProgress>(p => seen.Add(p.BytesTransferred)), 0, 1_000_000, TimeSpan.Zero);
		long next = 0;

		await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
		{
			for (int i = 0; i < 5000; i++)
				progress.Report(Interlocked.Increment(ref next));
		}, TestContext.CancellationToken)));

		Assert.IsNotEmpty(seen);

		for (int i = 1; i < seen.Count; i++)
			Assert.IsGreaterThan(seen[i - 1], seen[i], "strictly increasing");
	}

	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	public void Progress_is_delivered_again_each_time_the_interval_has_passed()
	{
		ManualTimeProvider time = new();
		List<long> seen = [];
		SftpSession.TransferProgress progress = new(new SyncProgress<SftpTransferProgress>(p => seen.Add(p.BytesTransferred)), 0, 1000, TimeSpan.FromMilliseconds(100), time);

		progress.ReportNow(0);
		time.Advance(TimeSpan.FromMilliseconds(50));
		progress.Report(10);
		time.Advance(TimeSpan.FromMilliseconds(50));
		progress.Report(20);
		time.Advance(TimeSpan.FromMilliseconds(99));
		progress.Report(30);
		time.Advance(TimeSpan.FromMilliseconds(1));
		progress.Report(40);

		CollectionAssert.AreEqual(new[] { 0L, 20L, 40L }, seen, "a report is due when the interval since the last delivered one has passed, to the tick");
	}

	[TestMethod]
	public void Every_report_counts_as_a_sign_of_life_even_when_it_is_not_delivered_or_nobody_listens()
	{
		ManualTimeProvider time = new();
		SftpSession.TransferProgress throttled = new(new SyncProgress<SftpTransferProgress>(static _ => { }), 0, 1000, TimeSpan.FromHours(1), time);
		SftpSession.TransferProgress unheard = new(null, 0, 1000, TimeSpan.Zero, time);

		long started = time.GetTimestamp();
		Assert.AreEqual(started, throttled.LastActivity, "a transfer starts alive");

		time.Advance(TimeSpan.FromSeconds(5));
		throttled.ReportNow(0);
		Assert.AreEqual(time.GetTimestamp(), throttled.LastActivity);

		time.Advance(TimeSpan.FromSeconds(5));
		throttled.Report(10);
		Assert.AreEqual(time.GetTimestamp(), throttled.LastActivity, "dropped by the interval, but data did move");

		time.Advance(TimeSpan.FromSeconds(5));
		unheard.Report(10);
		Assert.AreEqual(time.GetTimestamp(), unheard.LastActivity, "without a listener as well");

		time.Advance(TimeSpan.FromSeconds(5));
		unheard.ReportFinal(1000);
		Assert.AreEqual(time.GetTimestamp(), unheard.LastActivity);

		time.Advance(TimeSpan.FromSeconds(5));
		unheard.Touch();
		Assert.AreEqual(time.GetTimestamp(), unheard.LastActivity);
	}

	[TestMethod]
	public void Progress_without_a_listener_costs_nothing_and_fails_nothing()
	{
		SftpSession.TransferProgress progress = new(null, 0, 100, TimeSpan.Zero);

		progress.ReportNow(0);
		progress.Report(50);
		progress.ReportFinal(100);
	}

	// ------------------------------------------------------------------ options

	[TestMethod]
	public void The_default_options_are_valid_and_sensible()
	{
		SftpOptions defaults = new();

		defaults.Validate();
		Assert.AreEqual(TimeSpan.FromSeconds(60), defaults.OperationTimeout);
		Assert.AreEqual(32 * 1024, defaults.BufferSize);
	}

	[TestMethod]
	public void Impossible_options_are_rejected()
	{
		Assert.Throws<ArgumentOutOfRangeException>(() => new SftpOptions { OperationTimeout = TimeSpan.Zero }.Validate());
		Assert.Throws<ArgumentOutOfRangeException>(() => new SftpOptions { OperationTimeout = TimeSpan.FromSeconds(-1) }.Validate());
		Assert.Throws<ArgumentOutOfRangeException>(() => new SftpOptions { OperationTimeout = TimeSpan.FromHours(2) }.Validate());
		Assert.Throws<ArgumentOutOfRangeException>(() => new SftpOptions { BufferSize = SftpOptions.MinBufferSize - 1 }.Validate());
		Assert.Throws<ArgumentOutOfRangeException>(() => new SftpOptions { BufferSize = SftpOptions.MaxBufferSize + 1 }.Validate());

		new SftpOptions { BufferSize = SftpOptions.MinBufferSize }.Validate();
		new SftpOptions { BufferSize = SftpOptions.MaxBufferSize }.Validate();
		new SftpOptions { OperationTimeout = TimeSpan.FromHours(1) }.Validate();
	}

	// ------------------------------------------------------------------ what a status code means

	[TestMethod]
	[DataRow(StatusCode.NoSuchFile, SftpFailureReason.NotFound)]
	[DataRow(StatusCode.PermissionDenied, SftpFailureReason.PermissionDenied)]
	[DataRow(StatusCode.OperationUnsupported, SftpFailureReason.Unsupported)]
	[DataRow(StatusCode.NoConnection, SftpFailureReason.ConnectionLost)]
	[DataRow(StatusCode.ConnectionLost, SftpFailureReason.ConnectionLost)]
	[DataRow(StatusCode.Failure, SftpFailureReason.Failure)]
	[DataRow(StatusCode.BadMessage, SftpFailureReason.Failure)]
	[DataRow(StatusCode.Eof, SftpFailureReason.Failure)]
	public void A_status_code_becomes_a_reason(StatusCode status, SftpFailureReason expected)
	{
		SftpException cause = new(status);

		SftpOperationException mapped = SftpSession.MapStatus(cause, Endpoint, "/secret/path");

		Assert.AreEqual(expected, mapped.Reason);
		Assert.AreSame(cause, mapped.InnerException);
		Assert.DoesNotContain("secret", mapped.Message, StringComparison.Ordinal, "a message is safe to log: it names the server, not the path");
	}

	[TestMethod]
	public void Every_kind_of_failure_of_the_library_has_its_own_reason_and_a_message_that_is_safe_to_log()
	{
		(Exception Cause, SftpFailureReason Expected)[] table =
		[
			(new SftpPathNotFoundException("/secret/path"), SftpFailureReason.NotFound),
			(new SftpPermissionDeniedException("/secret/path"), SftpFailureReason.PermissionDenied),
			(new SftpException(StatusCode.OperationUnsupported), SftpFailureReason.Unsupported),
			(new SshOperationTimeoutException("/secret/path"), SftpFailureReason.OperationTimedOut),
			(new SshConnectionException("/secret/path"), SftpFailureReason.ConnectionLost),
			(new SocketException((int)SocketError.ConnectionReset), SftpFailureReason.ConnectionLost),
			(new NotSupportedException("/secret/path"), SftpFailureReason.Unsupported),
			(new SshException("/secret/path"), SftpFailureReason.Failure),
			(new InvalidOperationException("/secret/path"), SftpFailureReason.Failure),
		];

		foreach ((Exception cause, SftpFailureReason expected) in table)
		{
			SftpOperationException mapped = SftpSession.MapException(cause, Endpoint, "/secret/path");

			Assert.AreEqual(expected, mapped.Reason, cause.GetType().Name);
			Assert.AreSame(cause, mapped.InnerException, cause.GetType().Name);
			Assert.DoesNotContain("secret", mapped.Message, StringComparison.Ordinal, $"{cause.GetType().Name}: the message names the server, neither the path nor the text of the cause");
			Assert.AreEqual(expected is SftpFailureReason.ConnectionLost ? null : "/secret/path", mapped.Path, cause.GetType().Name);
		}
	}

	[TestMethod]
	public void A_failure_that_is_not_about_one_path_has_no_path()
	{
		Assert.AreEqual("/some/path", SftpSession.MapStatus(new SftpException(StatusCode.NoSuchFile), Endpoint, "/some/path").Path);
		Assert.IsNull(SftpSession.MapStatus(new SftpException(StatusCode.NoSuchFile), Endpoint, null).Path);
		Assert.IsNull(SftpSession.MapStatus(new SftpException(StatusCode.ConnectionLost), Endpoint, "/some/path").Path);
	}
}
