// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using FilenQ.TestSupport;
using static FilenQ.Sftp.Tests.SftpTestHelpers;

namespace FilenQ.Sftp.Tests;

/// <summary>
/// A transfer on a slow link moves data, which a server that has stopped does not: what the library does about a cancellation, and about the time a transfer
/// takes, differs between the two. A real server behind a proxy that limits its speed (<see cref="LinkSimulator"/>) is the witness.
/// </summary>
[TestClass]
public sealed class SftpSlowLinkTests
{
	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_canceled_upload_on_a_slow_link_stops_sending_at_once_and_leaves_nothing_behind()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await using LinkSimulator link = LinkSimulator.Start(server.Sshd.Port, bytesPerSecond: 2 * MiB);
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "big.bin");
		SftpServer.WriteRandomFile(source, 64 * MiB, seed: 61);
		byte[] oldContent = SftpServer.WriteRandomFile(server.Path("target.bin"), 1000, seed: 62);

		await using SftpSession session = await server.ConnectThroughAsync(link, TestContext.CancellationToken);
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);

		// At 2 MiB/s the file takes half a minute. The cancel must be acted on, not waited out: a library that is not told keeps sending until it is done.
		Stopwatch watch = Stopwatch.StartNew();

		await Assert.ThrowsAsync<OperationCanceledException>(() => session.UploadFileAsync(
			source,
			server.Remote("target.bin"),
			new SftpUploadOptions { Overwrite = true },
			CancelAt(MiB, cancel),
			cancel.Token));

		Assert.IsLessThan(10_000, watch.ElapsedMilliseconds, "the call returned when the transfer had stopped, not when it would have ended");

		long sent = link.BytesToServer;
		await Task.Delay(1_500, TestContext.CancellationToken);

		Assert.IsLessThan(16 * MiB, sent, "far from the 64 MiB of the file");
		Assert.IsLessThanOrEqualTo(sent + (64 * 1024), link.BytesToServer, "and nothing more is sent after the call has returned");

		Assert.AreEqual(SftpSessionState.Connected, session.State, "a cancel on a link that works is not a fault");
		CollectionAssert.AreEqual(oldContent, SftpServer.Sha256(server.Path("target.bin")));
		CollectionAssert.AreEqual(new[] { "target.bin" }, LocalNames(server.Root), "the temporary file was removed, through the same slow link");

		// The session is as good as before.
		Assert.IsTrue(await session.ExistsAsync(server.Remote("target.bin"), TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_canceled_download_on_a_slow_link_stops_at_once_and_is_continued_later_by_another_connection()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await using LinkSimulator link = LinkSimulator.Start(server.Sshd.Port, bytesPerSecond: 2 * MiB);
		using TempDirectory local = new("filenq-local");
		byte[] expected = SftpServer.WriteRandomFile(server.Path("big.bin"), 48 * MiB, seed: 63);
		string target = Path.Combine(local.Path, "big.bin");

		await using (SftpSession slow = await server.ConnectThroughAsync(link, TestContext.CancellationToken))
		{
			using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
			Stopwatch watch = Stopwatch.StartNew();

			await Assert.ThrowsAsync<OperationCanceledException>(() => slow.DownloadFileAsync(
				server.Remote("big.bin"),
				target,
				progress: CancelAt(MiB, cancel),
				cancellationToken: cancel.Token));

			Assert.IsLessThan(10_000, watch.ElapsedMilliseconds, "at 2 MiB/s the file takes 24 seconds");
			Assert.AreEqual(SftpSessionState.Connected, slow.State);

			long received = link.BytesToClient;
			await Task.Delay(1_500, TestContext.CancellationToken);
			Assert.IsLessThanOrEqualTo(received + (64 * 1024), link.BytesToClient, "nothing more is received after the call has returned");
		}

		Assert.IsFalse(File.Exists(target), "the file is not there half done");

		// A connection that is not slow continues from what the slow one had got.
		await using SftpSession fast = await server.ConnectAsync(TestContext.CancellationToken);
		SftpDownloadResult result = await fast.DownloadFileAsync(server.Remote("big.bin"), target, cancellationToken: TestContext.CancellationToken);

		Assert.IsGreaterThan(0, result.ResumedFromBytes, "what the slow connection had received was kept");
		Assert.AreEqual(48 * MiB, result.Bytes);
		CollectionAssert.AreEqual(expected, SftpServer.Sha256(target));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_transfer_that_keeps_moving_is_not_given_up_however_long_it_takes()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await using LinkSimulator link = LinkSimulator.Start(server.Sshd.Port, bytesPerSecond: 512 * 1024);
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "slow.bin");
		SftpServer.WriteRandomFile(source, 6 * MiB, seed: 64);

		// A transfer is given up when no data has moved for the operation timeout and two seconds (8 s here); this one takes 12 s because the link is slow.
		// The timeout also has to be longer than the link needs to pass what SSH has in flight (2 MiB at this speed take 4 s); see KNOWN_LIMITATIONS, G2.
		await using SftpSession session = await server.ConnectThroughAsync(link, TestContext.CancellationToken, new SftpOptions { OperationTimeout = TimeSpan.FromSeconds(6) });

		Stopwatch watch = Stopwatch.StartNew();
		await session.UploadFileAsync(source, server.Remote("slow.bin"), cancellationToken: TestContext.CancellationToken);

		Assert.IsGreaterThan(8_000, watch.ElapsedMilliseconds, "the transfer took longer than the limit for one that does not move");
		Assert.AreEqual(SftpSessionState.Connected, session.State);
		CollectionAssert.AreEqual(SftpServer.Sha256(source), SftpServer.Sha256(server.Path("slow.bin")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_listing_costs_a_few_round_trips_and_not_one_for_every_entry()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await using LinkSimulator link = LinkSimulator.Start(server.Sshd.Port, oneWayDelay: TimeSpan.FromMilliseconds(50));

		string folder = server.Path("many");
		Directory.CreateDirectory(folder);

		for (int i = 0; i < 2_000; i++)
			await File.WriteAllBytesAsync(Path.Combine(folder, $"file-{i:D5}.txt"), [], TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectThroughAsync(link, TestContext.CancellationToken);

		// 100 ms for a request and its answer: a request for each of the 2,000 entries would take over three minutes.
		Stopwatch watch = Stopwatch.StartNew();
		List<SftpEntry> entries = await ToListAsync(session.ListAsync(server.Remote("many"), TestContext.CancellationToken));

		Assert.HasCount(2_000, entries);
		Assert.IsLessThan(20_000, watch.ElapsedMilliseconds, "a listing is read in blocks");
	}
}
