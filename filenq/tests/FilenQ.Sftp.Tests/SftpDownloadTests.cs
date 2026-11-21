// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Text;
using FilenQ.TestSupport;
using static FilenQ.Sftp.Tests.SftpTestHelpers;

namespace FilenQ.Sftp.Tests;

/// <summary>Downloads from a real SFTP server. The served file system is the witness: what arrives must be what the server's disk holds.</summary>
[TestClass]
public sealed class SftpDownloadTests
{
	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_arrives_byte_for_byte_with_its_modification_time_and_without_leftovers()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");

		// Not a multiple of any block size, and bigger than the pipeline's window.
		long length = (6 * MiB) + 17;
		byte[] expected = SftpServer.WriteRandomFile(server.Path("big.bin"), length, seed: 1);
		DateTime modified = new(2021, 5, 6, 7, 8, 9, DateTimeKind.Utc);
		File.SetLastWriteTimeUtc(server.Path("big.bin"), modified);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		List<SftpTransferProgress> reports = [];
		string target = Path.Combine(local.Path, "copy.bin");

		SftpDownloadResult result = await session.DownloadFileAsync(
			server.Remote("big.bin"),
			target,
			progress: new SyncProgress<SftpTransferProgress>(reports.Add),
			cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(new SftpDownloadResult(length, 0), result);
		CollectionAssert.AreEqual(expected, SftpServer.Sha256(target));
		Assert.AreEqual(modified, File.GetLastWriteTimeUtc(target));
		CollectionAssert.AreEqual(new[] { "copy.bin" }, LocalNames(local.Path), "no part file is left");

		Assert.IsNotEmpty(reports);
		Assert.AreEqual(0L, reports[0].BytesTransferred);
		Assert.AreEqual(length, reports[^1].BytesTransferred);
		Assert.IsTrue(reports.All(r => r.TotalBytes == length));

		for (int i = 1; i < reports.Count; i++)
			Assert.IsGreaterThanOrEqualTo(reports[i - 1].BytesTransferred, reports[i].BytesTransferred, "progress never goes backwards");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_throttled_download_still_reports_its_start_and_its_end_and_a_resumed_one_starts_where_it_continues()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		long length = (4 * MiB) + 9;
		byte[] expected = SftpServer.WriteRandomFile(server.Path("big.bin"), length, seed: 71);
		string target = Path.Combine(local.Path, "big.bin");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken, progressInterval: TimeSpan.FromHours(1));

		// A complete download: the start and the end only.
		List<SftpTransferProgress> whole = [];
		await session.DownloadFileAsync(server.Remote("big.bin"), target, progress: new SyncProgress<SftpTransferProgress>(whole.Add), cancellationToken: TestContext.CancellationToken);

		CollectionAssert.AreEqual(new[] { 0L, length }, whole.Select(static p => p.BytesTransferred).ToArray());
		CollectionAssert.AreEqual(expected, SftpServer.Sha256(target));

		// An interrupted one, then the rest: the report of the second begins at the offset it continues from.
		File.Delete(target);
		using CancellationTokenSource stop = new();
		IProgress<SftpTransferProgress> stopAtTwoMegabytes = new SyncProgress<SftpTransferProgress>(progress =>
		{
			if (progress.BytesTransferred >= 2 * MiB)
				stop.Cancel();
		});

		await using SftpSession eager = await server.ConnectAsync(TestContext.CancellationToken);
		await Assert.ThrowsAsync<OperationCanceledException>(() => eager.DownloadFileAsync(server.Remote("big.bin"), target, progress: stopAtTwoMegabytes, cancellationToken: stop.Token));
		long kept = new FileInfo(Directory.GetFiles(local.Path, "*.part").Single()).Length;
		Assert.IsGreaterThan(0L, kept);

		List<SftpTransferProgress> rest = [];
		SftpDownloadResult result = await session.DownloadFileAsync(server.Remote("big.bin"), target, progress: new SyncProgress<SftpTransferProgress>(rest.Add), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(kept, result.ResumedFromBytes);
		CollectionAssert.AreEqual(new[] { kept, length }, rest.Select(static p => p.BytesTransferred).ToArray());
		CollectionAssert.AreEqual(expected, SftpServer.Sha256(target));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_empty_file_arrives_as_an_empty_file()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		await File.WriteAllBytesAsync(server.Path("empty"), [], TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		string target = Path.Combine(local.Path, "empty");

		SftpDownloadResult result = await session.DownloadFileAsync(server.Remote("empty"), target, cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(new SftpDownloadResult(0, 0), result);
		Assert.AreEqual(0L, new FileInfo(target).Length);
		CollectionAssert.AreEqual(new[] { "empty" }, LocalNames(local.Path));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_name_with_spaces_and_non_ascii_letters_survives_the_trip()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string[] names = ["příliš žluťoučký kůň.txt", "a b  c.txt", "-leading dash", "star*and?question", "[brackets].txt", "emoji ★ 日本語.txt", "#hash%percent&amp.txt"];

		foreach (string name in names)
			await File.WriteAllTextAsync(server.Path(name), "content of " + name, TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		List<SftpEntry> listed = await ToListAsync(session.ListAsync(server.Remote(""), TestContext.CancellationToken));
		CollectionAssert.AreEquivalent(names, listed.Select(static e => e.Name).ToArray());

		foreach (string name in names)
		{
			string target = Path.Combine(local.Path, name);
			await session.DownloadFileAsync(server.Remote(name), target, cancellationToken: TestContext.CancellationToken);
			Assert.AreEqual("content of " + name, await File.ReadAllTextAsync(target, TestContext.CancellationToken), name);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_download_through_a_symbolic_link_gets_the_file_it_points_to()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		byte[] expected = SftpServer.WriteRandomFile(server.Path("real.bin"), MiB + 5, seed: 2);
		File.CreateSymbolicLink(server.Path("link.bin"), "real.bin");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		string target = Path.Combine(local.Path, "link-copy.bin");

		await session.DownloadFileAsync(server.Remote("link.bin"), target, cancellationToken: TestContext.CancellationToken);

		CollectionAssert.AreEqual(expected, SftpServer.Sha256(target));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_existing_local_file_is_refused_untouched_unless_overwrite_is_set()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		byte[] expected = SftpServer.WriteRandomFile(server.Path("data.bin"), 300_000, seed: 3);
		string target = Path.Combine(local.Path, "data.bin");
		await File.WriteAllTextAsync(target, "mine", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		await Assert.ThrowsAsync<IOException>(() => session.DownloadFileAsync(server.Remote("data.bin"), target, cancellationToken: TestContext.CancellationToken));
		Assert.AreEqual("mine", await File.ReadAllTextAsync(target, TestContext.CancellationToken), "the existing file is untouched");
		CollectionAssert.AreEqual(new[] { "data.bin" }, LocalNames(local.Path), "nothing was transferred, so there is no part file");

		await session.DownloadFileAsync(server.Remote("data.bin"), target, new SftpDownloadOptions { Overwrite = true }, cancellationToken: TestContext.CancellationToken);
		CollectionAssert.AreEqual(expected, SftpServer.Sha256(target));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_local_folder_as_the_target_is_refused()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		await File.WriteAllTextAsync(server.Path("data.txt"), "x", TestContext.CancellationToken);
		Directory.CreateDirectory(Path.Combine(local.Path, "folder"));

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		List<SftpTransferProgress> reports = [];

		await Assert.ThrowsAsync<IOException>(() => session.DownloadFileAsync(
			server.Remote("data.txt"),
			Path.Combine(local.Path, "folder"),
			new SftpDownloadOptions { Overwrite = true },
			new SyncProgress<SftpTransferProgress>(reports.Add),
			TestContext.CancellationToken));

		CollectionAssert.AreEqual(new[] { "folder" }, LocalNames(local.Path), "the folder is untouched and no part file was started");
		Assert.IsEmpty(reports, "nothing was transferred");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_local_file_that_appears_while_the_download_runs_is_not_replaced_and_the_data_is_kept_for_the_next_try()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		long length = 8 * MiB;
		byte[] expected = SftpServer.WriteRandomFile(server.Path("data.bin"), length, seed: 12);
		string target = Path.Combine(local.Path, "data.bin");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		// The file does not exist when the download starts: somebody creates it while the data is on its way.
		SyncProgress<SftpTransferProgress> somebody = new(progress =>
		{
			if (progress.BytesTransferred >= MiB && !File.Exists(target))
				File.WriteAllText(target, "mine");
		});

		await Assert.ThrowsAsync<IOException>(() => session.DownloadFileAsync(
			server.Remote("data.bin"),
			target,
			progress: somebody,
			cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual("mine", await File.ReadAllTextAsync(target, TestContext.CancellationToken), "what somebody else created is not replaced");

		string[] parts = Directory.GetFiles(local.Path, "*.part");
		Assert.HasCount(1, parts);
		Assert.AreEqual(length, new FileInfo(parts[0]).Length, "everything that was received is kept");

		File.Delete(target);

		List<SftpTransferProgress> reports = [];
		SftpDownloadResult result = await session.DownloadFileAsync(
			server.Remote("data.bin"),
			target,
			progress: new SyncProgress<SftpTransferProgress>(reports.Add),
			cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(length, result.ResumedFromBytes, "nothing had to be fetched again");
		Assert.AreEqual(length, result.Bytes);
		CollectionAssert.AreEqual(expected, SftpServer.Sha256(target));
		CollectionAssert.AreEqual(new[] { "data.bin" }, LocalNames(local.Path));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_missing_remote_file_is_not_found_and_leaves_nothing_behind()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpOperationException failure = await Assert.ThrowsAsync<SftpOperationException>(
			() => session.DownloadFileAsync(server.Remote("missing"), Path.Combine(local.Path, "missing"), cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.NotFound, failure.Reason);
		Assert.IsEmpty(LocalNames(local.Path));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_and_a_named_pipe_are_not_files_and_a_pipe_is_never_opened()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		Directory.CreateDirectory(server.Path("folder"));
		await ManagedProcess.RunAsync("/usr/bin/mkfifo", [server.Path("pipe")], TimeSpan.FromSeconds(10));

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		foreach (string name in new[] { "folder", "pipe" })
		{
			Stopwatch watch = Stopwatch.StartNew();

			SftpOperationException failure = await Assert.ThrowsAsync<SftpOperationException>(
				() => session.DownloadFileAsync(server.Remote(name), Path.Combine(local.Path, name), cancellationToken: TestContext.CancellationToken));

			Assert.AreEqual(SftpFailureReason.NotAFile, failure.Reason, name);
			Assert.IsLessThan(10_000, watch.ElapsedMilliseconds, "opening a pipe for reading would wait for a writer forever");
		}

		Assert.IsEmpty(LocalNames(local.Path));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_canceled_download_keeps_its_part_file_and_the_next_call_continues_from_it()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		long length = 32 * MiB;
		byte[] expected = SftpServer.WriteRandomFile(server.Path("big.bin"), length, seed: 4);
		string target = Path.Combine(local.Path, "big.bin");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);

		await Assert.ThrowsAsync<OperationCanceledException>(() => session.DownloadFileAsync(
			server.Remote("big.bin"),
			target,
			progress: CancelAt(8 * MiB, cancel),
			cancellationToken: cancel.Token));

		Assert.IsFalse(File.Exists(target), "the target never holds half a file");
		string[] parts = Directory.GetFiles(local.Path, "*.part");
		Assert.HasCount(1, parts);
		long partial = new FileInfo(parts[0]).Length;
		Assert.IsGreaterThan(MiB, partial, "what was received is kept");
		Assert.IsLessThan(length, partial, "the cancel stopped the transfer");

		List<SftpTransferProgress> reports = [];
		SftpDownloadResult result = await session.DownloadFileAsync(
			server.Remote("big.bin"),
			target,
			progress: new SyncProgress<SftpTransferProgress>(reports.Add),
			cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(partial, result.ResumedFromBytes, "it continued where the part file ended");
		Assert.AreEqual(length, result.Bytes);
		CollectionAssert.AreEqual(expected, SftpServer.Sha256(target), "the resumed file is identical to the original");
		CollectionAssert.AreEqual(new[] { "big.bin" }, LocalNames(local.Path));
		Assert.AreEqual(partial, reports[0].BytesTransferred, "a resumed download starts its progress where it continues");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_part_file_of_a_remote_file_that_has_changed_is_not_used_and_is_removed()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string target = Path.Combine(local.Path, "data.bin");

		// A part file as an interrupted download of an earlier version would have left it (other size and time in its name).
		string stale = SftpSession.PartFilePath(target, new SftpFileVersion(1000, new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero)));
		await File.WriteAllBytesAsync(stale, new byte[400], TestContext.CancellationToken);

		byte[] expected = SftpServer.WriteRandomFile(server.Path("data.bin"), 2000, seed: 5);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpDownloadResult result = await session.DownloadFileAsync(server.Remote("data.bin"), target, cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(0L, result.ResumedFromBytes);
		CollectionAssert.AreEqual(expected, SftpServer.Sha256(target));
		CollectionAssert.AreEqual(new[] { "data.bin" }, LocalNames(local.Path), "the stale part file is gone");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_whose_name_is_as_long_as_a_file_system_allows_can_be_downloaded_and_resumed()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");

		// 255 bytes: the suffix of the part file would push the name past what the file system takes.
		string name = new string('n', 251) + ".bin";
		long length = 24 * MiB;
		byte[] expected = SftpServer.WriteRandomFile(server.Path(name), length, seed: 90);
		string target = Path.Combine(local.Path, name);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);

		await Assert.ThrowsAsync<OperationCanceledException>(() => session.DownloadFileAsync(
			server.Remote(name),
			target,
			progress: CancelAt(4 * MiB, cancel),
			cancellationToken: cancel.Token));

		string[] parts = Directory.GetFiles(local.Path, "*.part");
		Assert.HasCount(1, parts);
		Assert.IsLessThanOrEqualTo(255, Encoding.UTF8.GetByteCount(Path.GetFileName(parts[0])), "the part file has a name the file system accepts");

		SftpDownloadResult result = await session.DownloadFileAsync(server.Remote(name), target, cancellationToken: TestContext.CancellationToken);

		Assert.IsGreaterThan(0L, result.ResumedFromBytes, "the part file was found again by its shortened name");
		CollectionAssert.AreEqual(expected, SftpServer.Sha256(target));
		CollectionAssert.AreEqual(new[] { name }, LocalNames(local.Path), "no part file is left");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_stale_part_file_of_a_long_name_is_removed_and_the_part_file_of_a_long_name_that_starts_the_same_is_not()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string name = new string('a', 200) + ".bin";
		string sibling = new string('a', 200) + ".dat";
		byte[] expected = SftpServer.WriteRandomFile(server.Path(name), 2000, seed: 91);

		SftpFileVersion older = new(1000, new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));
		string stale = SftpSession.PartFilePath(Path.Combine(local.Path, name), older);
		string foreign = SftpSession.PartFilePath(Path.Combine(local.Path, sibling), older);
		await File.WriteAllBytesAsync(stale, new byte[400], TestContext.CancellationToken);
		await File.WriteAllBytesAsync(foreign, new byte[300], TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpDownloadResult result = await session.DownloadFileAsync(server.Remote(name), Path.Combine(local.Path, name), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(0L, result.ResumedFromBytes);
		CollectionAssert.AreEqual(expected, SftpServer.Sha256(Path.Combine(local.Path, name)));
		Assert.IsFalse(File.Exists(stale), "the stale part file of this target is gone");
		Assert.IsTrue(File.Exists(foreign), "the part file of the other target is left alone");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_part_file_of_another_target_with_a_similar_name_is_never_touched()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		SftpServer.WriteRandomFile(server.Path("a"), 1000, seed: 6);

		// Belongs to a target that is literally called "a.filenq-1-2", and a file that only looks like one of ours.
		string foreign = Path.Combine(local.Path, "a.filenq-1-2.filenq-3-4.part");
		string lookalike = Path.Combine(local.Path, "a.filenq-notanumber.part");
		await File.WriteAllTextAsync(foreign, "keep", TestContext.CancellationToken);
		await File.WriteAllTextAsync(lookalike, "keep", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		await session.DownloadFileAsync(server.Remote("a"), Path.Combine(local.Path, "a"), cancellationToken: TestContext.CancellationToken);

		Assert.IsTrue(File.Exists(foreign));
		Assert.IsTrue(File.Exists(lookalike));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task With_resume_off_an_existing_part_file_is_discarded_and_the_file_is_fetched_whole()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		byte[] expected = SftpServer.WriteRandomFile(server.Path("data.bin"), 500_000, seed: 7);
		string target = Path.Combine(local.Path, "data.bin");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		SftpEntry remote = await session.StatAsync(server.Remote("data.bin"), TestContext.CancellationToken);

		// Garbage that has the right name and a plausible length: resuming from it would corrupt the result.
		await File.WriteAllBytesAsync(SftpSession.PartFilePath(target, SftpFileVersion.Of(remote)), new byte[100_000], TestContext.CancellationToken);

		SftpDownloadResult result = await session.DownloadFileAsync(
			server.Remote("data.bin"),
			target,
			new SftpDownloadOptions { Resume = false },
			cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(0L, result.ResumedFromBytes);
		CollectionAssert.AreEqual(expected, SftpServer.Sha256(target));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_part_file_that_is_longer_than_the_remote_file_is_discarded()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		byte[] expected = SftpServer.WriteRandomFile(server.Path("data.bin"), 10_000, seed: 8);
		string target = Path.Combine(local.Path, "data.bin");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		SftpEntry remote = await session.StatAsync(server.Remote("data.bin"), TestContext.CancellationToken);
		await File.WriteAllBytesAsync(SftpSession.PartFilePath(target, SftpFileVersion.Of(remote)), new byte[50_000], TestContext.CancellationToken);

		SftpDownloadResult result = await session.DownloadFileAsync(server.Remote("data.bin"), target, cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(0L, result.ResumedFromBytes);
		CollectionAssert.AreEqual(expected, SftpServer.Sha256(target));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_part_file_that_is_already_complete_is_finished_without_transferring_again()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		byte[] expected = SftpServer.WriteRandomFile(server.Path("data.bin"), 70_000, seed: 9);
		string target = Path.Combine(local.Path, "data.bin");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		SftpEntry remote = await session.StatAsync(server.Remote("data.bin"), TestContext.CancellationToken);

		// The transfer finished and the process died before the rename.
		File.Copy(server.Path("data.bin"), SftpSession.PartFilePath(target, SftpFileVersion.Of(remote)));

		SftpDownloadResult result = await session.DownloadFileAsync(server.Remote("data.bin"), target, cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(new SftpDownloadResult(70_000, 70_000), result);
		CollectionAssert.AreEqual(expected, SftpServer.Sha256(target));
		CollectionAssert.AreEqual(new[] { "data.bin" }, LocalNames(local.Path));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_shrinks_during_the_download_fails_and_leaves_no_file()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		SftpServer.WriteRandomFile(server.Path("data.bin"), 4 * MiB, seed: 10);
		string target = Path.Combine(local.Path, "data.bin");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		// The first report comes after the remote file was looked at and before any data moves: cut the file there.
		bool cut = false;
		IProgress<SftpTransferProgress> cutOnce = new SyncProgress<SftpTransferProgress>(_ =>
		{
			if (cut)
				return;

			cut = true;
			using FileStream stream = new(server.Path("data.bin"), FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
			stream.SetLength(MiB);
		});

		SftpOperationException failure = await Assert.ThrowsAsync<SftpOperationException>(
			() => session.DownloadFileAsync(server.Remote("data.bin"), target, progress: cutOnce, cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.Conflict, failure.Reason);
		Assert.IsEmpty(LocalNames(local.Path), "neither the target nor a part file of a file that is not the one that was listed");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_grows_before_the_transfer_starts_is_taken_as_far_as_it_has_grown()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		SftpServer.WriteRandomFile(server.Path("log.txt"), 1 * MiB, seed: 11);
		string target = Path.Combine(local.Path, "log.txt");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		bool grown = false;
		IProgress<SftpTransferProgress> growOnce = new SyncProgress<SftpTransferProgress>(_ =>
		{
			if (grown)
				return;

			grown = true;
			using FileStream stream = new(server.Path("log.txt"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
			stream.Write(new byte[1000]);
		});

		SftpDownloadResult result = await session.DownloadFileAsync(server.Remote("log.txt"), target, progress: growOnce, cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(MiB + 1000, result.Bytes);
		CollectionAssert.AreEqual(SftpServer.Sha256(server.Path("log.txt")), SftpServer.Sha256(target));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Several_downloads_at_once_on_one_session_all_arrive_intact()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		byte[][] expected = new byte[8][];

		for (int i = 0; i < expected.Length; i++)
			expected[i] = SftpServer.WriteRandomFile(server.Path($"f{i}.bin"), (2 * MiB) + (i * 12_345), seed: 100 + i);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		Task[] downloads = [.. Enumerable.Range(0, expected.Length).Select(i =>
			session.DownloadFileAsync(server.Remote($"f{i}.bin"), Path.Combine(local.Path, $"f{i}.bin"), cancellationToken: TestContext.CancellationToken))];

		// A listing in the middle of the transfers must not disturb them either.
		Task<List<SftpEntry>> listing = ToListAsync(session.ListAsync(server.Remote(""), TestContext.CancellationToken));

		await Task.WhenAll(downloads);
		Assert.HasCount(expected.Length, await listing);

		for (int i = 0; i < expected.Length; i++)
			CollectionAssert.AreEqual(expected[i], SftpServer.Sha256(Path.Combine(local.Path, $"f{i}.bin")), $"f{i}.bin");
	}
}
