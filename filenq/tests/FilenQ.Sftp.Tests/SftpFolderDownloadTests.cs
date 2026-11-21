// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using FilenQ.TestSupport;
using static FilenQ.Sftp.Tests.SftpTestHelpers;

namespace FilenQ.Sftp.Tests;

/// <summary>Downloads whole folders from a real SFTP server. The server's disk is the witness: the tree that arrives must be the tree that the server holds.</summary>
[TestClass]
public sealed class SftpFolderDownloadTests
{
	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_arrives_with_its_whole_tree_and_the_result_counts_what_happened()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = server.Path("src");
		Directory.CreateDirectory(source);
		long bytes = FolderTree.CreateStandardTree(source);
		DateTime modified = new(2019, 1, 2, 3, 4, 5, DateTimeKind.Utc);
		File.SetLastWriteTimeUtc(Path.Combine(source, "readme.txt"), modified);
		string destination = Path.Combine(local.Path, "dest");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpFolderTransferResult result = await session.DownloadFolderAsync(server.Remote("src"), destination, cancellationToken: TestContext.CancellationToken);

		Assert.IsTrue(result.Succeeded);
		Assert.AreEqual(FolderTree.StandardFileCount, result.FilesTransferred);
		Assert.AreEqual(FolderTree.StandardFolderCount + 1, result.FoldersCreated, "the destination and the folders in it");
		Assert.AreEqual(bytes, result.BytesTransferred);
		Assert.AreEqual(0, result.SkippedTotal);
		Assert.IsEmpty(result.Skipped);
		Assert.AreEqual(0, result.FailuresTotal);
		Assert.IsEmpty(result.Failures);
		FolderTree.AssertSame(source, destination);
		Assert.AreEqual(modified, File.GetLastWriteTimeUtc(Path.Combine(destination, "readme.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_destination_that_exists_is_merged_with_and_what_else_is_in_it_stays()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = server.Path("src");
		Directory.CreateDirectory(source);
		_ = FolderTree.CreateStandardTree(source);
		string destination = Path.Combine(local.Path, "dest");
		Directory.CreateDirectory(Path.Combine(destination, "deep"));
		await File.WriteAllTextAsync(Path.Combine(destination, "keep.txt"), "mine", TestContext.CancellationToken);
		await File.WriteAllTextAsync(Path.Combine(destination, "deep", "own.txt"), "also mine", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpFolderTransferResult result = await session.DownloadFolderAsync(server.Remote("src"), destination, cancellationToken: TestContext.CancellationToken);

		Assert.IsTrue(result.Succeeded);
		Assert.AreEqual(FolderTree.StandardFolderCount - 1, result.FoldersCreated, "only the folders that were not there");
		Assert.AreEqual("mine", await File.ReadAllTextAsync(Path.Combine(destination, "keep.txt"), TestContext.CancellationToken));
		Assert.AreEqual("also mine", await File.ReadAllTextAsync(Path.Combine(destination, "deep", "own.txt"), TestContext.CancellationToken));

		File.Delete(Path.Combine(destination, "keep.txt"));
		File.Delete(Path.Combine(destination, "deep", "own.txt"));
		FolderTree.AssertSame(source, destination);
	}

	[TestMethod]
	[DataRow(SftpExistingFilePolicy.Fail, 1, 0, 1, "local")]
	[DataRow(SftpExistingFilePolicy.Skip, 1, 1, 0, "local")]
	[DataRow(SftpExistingFilePolicy.Overwrite, 2, 0, 0, "remote")]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_policy_decides_what_happens_to_a_file_that_exists_and_the_rest_goes_on(SftpExistingFilePolicy policy, int transferred, int skipped, int failed, string sameContent)
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		Directory.CreateDirectory(server.Path("src"));
		await File.WriteAllTextAsync(server.Path("src/same.txt"), "remote", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("src/new.txt"), "new", TestContext.CancellationToken);
		await File.WriteAllTextAsync(local.Combine("same.txt"), "local", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpFolderTransferResult result = await session.DownloadFolderAsync(
			server.Remote("src"),
			local.Path,
			new SftpFolderTransferOptions { ExistingFiles = policy },
			cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(transferred, result.FilesTransferred);
		Assert.AreEqual(skipped, result.SkippedTotal);
		Assert.AreEqual(failed, result.FailuresTotal);
		Assert.AreEqual(failed is 0, result.Succeeded);
		Assert.AreEqual(sameContent, await File.ReadAllTextAsync(local.Combine("same.txt"), TestContext.CancellationToken));
		Assert.AreEqual("new", await File.ReadAllTextAsync(local.Combine("new.txt"), TestContext.CancellationToken), "the other file arrives whatever happens to the one that exists");
		CollectionAssert.AreEqual(new[] { "new.txt", "same.txt" }, LocalNames(local.Path), "no part file is left");

		if (policy is SftpExistingFilePolicy.Skip)
			CollectionAssert.AreEqual(new[] { new SftpSkippedEntry(server.Remote("src/same.txt"), SftpSkipReason.ExistingFile) }, result.Skipped.ToArray());

		if (policy is SftpExistingFilePolicy.Fail)
		{
			Assert.AreEqual(server.Remote("src/same.txt"), result.Failures[0].Path);
			Assert.IsInstanceOfType<IOException>(result.Failures[0].Error);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_where_a_file_should_go_and_a_file_where_a_folder_should_go_fail_those_entries_only()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		Directory.CreateDirectory(server.Path("src/b"));
		await File.WriteAllTextAsync(server.Path("src/a"), "file a", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("src/b/x.txt"), "inside b", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("src/c.txt"), "file c", TestContext.CancellationToken);
		Directory.CreateDirectory(local.Combine("a"));
		await File.WriteAllTextAsync(local.Combine("b"), "a file named b", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		// Even with Overwrite: a folder is never replaced by a file, nor a file by a folder.
		SftpFolderTransferResult result = await session.DownloadFolderAsync(
			server.Remote("src"),
			local.Path,
			new SftpFolderTransferOptions { ExistingFiles = SftpExistingFilePolicy.Overwrite },
			cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(1, result.FilesTransferred);
		Assert.AreEqual(2, result.FailuresTotal);
		CollectionAssert.AreEqual(
			new[] { server.Remote("src/a"), server.Remote("src/b") },
			result.Failures.Select(static f => f.Path).Order(StringComparer.Ordinal).ToArray());
		Assert.IsTrue(result.Failures.All(static f => f.Error is IOException));
		Assert.Contains("folder is where the file should go", result.Failures.Single(f => f.Path == server.Remote("src/a")).Error.Message, StringComparison.Ordinal);
		Assert.Contains("file is where the folder should be", result.Failures.Single(f => f.Path == server.Remote("src/b")).Error.Message, StringComparison.Ordinal);
		Assert.IsTrue(Directory.Exists(local.Combine("a")));
		Assert.AreEqual("a file named b", await File.ReadAllTextAsync(local.Combine("b"), TestContext.CancellationToken));
		Assert.AreEqual("file c", await File.ReadAllTextAsync(local.Combine("c.txt"), TestContext.CancellationToken));
		CollectionAssert.AreEqual(new[] { "a", "b", "c.txt" }, LocalNames(local.Path), "nothing was downloaded for the entries that could not be written, not even a part file");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task StopOnError_also_stops_at_a_failure_that_the_plan_finds()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		Directory.CreateDirectory(server.Path("src"));
		await File.WriteAllTextAsync(server.Path("src/a"), "file a", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("src/c.txt"), "file c", TestContext.CancellationToken);
		Directory.CreateDirectory(local.Combine("a"));

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		_ = await Assert.ThrowsAsync<IOException>(
			() => session.DownloadFolderAsync(server.Remote("src"), local.Path, new SftpFolderTransferOptions { StopOnError = true }, cancellationToken: TestContext.CancellationToken));

		Assert.IsFalse(File.Exists(local.Combine("c.txt")), "nothing is transferred after the failure");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task By_default_a_file_that_exists_is_a_failure_and_is_not_replaced()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		Directory.CreateDirectory(server.Path("src"));
		await File.WriteAllTextAsync(server.Path("src/same.txt"), "remote", TestContext.CancellationToken);
		await File.WriteAllTextAsync(local.Combine("same.txt"), "local", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpFolderTransferResult result = await session.DownloadFolderAsync(server.Remote("src"), local.Path, cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual(0, result.FilesTransferred);
		Assert.AreEqual("local", await File.ReadAllTextAsync(local.Combine("same.txt"), TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_local_folder_that_cannot_be_written_fails_its_files_and_the_transfer_goes_on()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		Directory.CreateDirectory(server.Path("src"));
		Directory.CreateDirectory(server.Path("src/sub"));
		await File.WriteAllTextAsync(server.Path("src/a.txt"), "a", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("src/b.txt"), "b", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("src/sub/c.txt"), "c", TestContext.CancellationToken);
		string destination = local.Combine("dest");
		Directory.CreateDirectory(destination);

		try
		{
			FolderTree.Deny(destination, UnixFileMode.UserRead | UnixFileMode.UserExecute);

			await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

			SftpFolderTransferResult result = await session.DownloadFolderAsync(server.Remote("src"), destination, cancellationToken: TestContext.CancellationToken);

			Assert.AreEqual(0, result.FilesTransferred);
			Assert.AreEqual(3, result.FailuresTotal, "a.txt, b.txt and the folder sub fail each by itself, and the transfer is not ended by the first");
			Assert.IsTrue(result.Failures.All(static f => f.Error is UnauthorizedAccessException), string.Join(" | ", result.Failures.Select(static f => f.Error.GetType().Name)));
			CollectionAssert.AreEqual(
				new[] { server.Remote("src/a.txt"), server.Remote("src/b.txt"), server.Remote("src/sub") },
				result.Failures.Select(static f => f.Path).ToArray());
		}
		finally
		{
			FolderTree.Allow(destination);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_lists_of_a_result_keep_the_first_thousand_entries_and_the_totals_count_all()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		Directory.CreateDirectory(server.Path("src"));
		await File.WriteAllTextAsync(server.Path("src/target"), "t", TestContext.CancellationToken);

		for (int i = 0; i < 1100; i++)
		{
			FolderTree.CreateLink(server.Path($"src/l{i:0000}"), "target");
			await File.WriteAllTextAsync(server.Path($"src/f{i:0000}"), "x", TestContext.CancellationToken);
			await File.WriteAllTextAsync(local.Combine($"f{i:0000}"), "y", TestContext.CancellationToken);
		}

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpFolderTransferResult result = await session.DownloadFolderAsync(server.Remote("src"), local.Path, cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(1100, result.SkippedTotal);
		Assert.AreEqual(1000, result.Skipped.Count);
		Assert.AreEqual(server.Remote("src/l0000"), result.Skipped[0].Path);
		Assert.AreEqual(server.Remote("src/l0999"), result.Skipped[999].Path);
		Assert.AreEqual(1100, result.FailuresTotal);
		Assert.AreEqual(1000, result.Failures.Count);
		Assert.AreEqual(server.Remote("src/f0000"), result.Failures[0].Path);
		Assert.AreEqual(server.Remote("src/f0999"), result.Failures[999].Path);
		Assert.AreEqual(1, result.FilesTransferred, "'target' arrives; it is the file that the links point to");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Links_and_special_files_are_left_out_and_never_followed()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		using TempDirectory outside = new("filenq-outside");
		await File.WriteAllTextAsync(outside.Combine("secret.txt"), "secret", TestContext.CancellationToken);
		Directory.CreateDirectory(server.Path("src/dir"));
		await File.WriteAllTextAsync(server.Path("src/real.txt"), "real", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("src/dir/inner.txt"), "inner", TestContext.CancellationToken);
		FolderTree.CreateLink(server.Path("src/link-file"), "real.txt");
		FolderTree.CreateLink(server.Path("src/link-dir"), "dir", toFolder: true);
		FolderTree.CreateLink(server.Path("src/loop"), ".", toFolder: true);
		FolderTree.CreateLink(server.Path("src/dangling"), "nowhere");
		FolderTree.CreateLink(server.Path("src/escape"), outside.Path, toFolder: true);
		await FolderTree.CreateFifoAsync(server.Path("src/pipe"));
		string destination = local.Combine("dest");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpFolderTransferResult result = await session.DownloadFolderAsync(server.Remote("src"), destination, cancellationToken: TestContext.CancellationToken);

		Assert.IsTrue(result.Succeeded);
		Assert.AreEqual(2, result.FilesTransferred);
		Assert.AreEqual(6, result.SkippedTotal);
		Assert.AreEqual(5, result.Skipped.Count(static s => s.Reason is SftpSkipReason.SymbolicLink));
		CollectionAssert.AreEqual(new[] { server.Remote("src/pipe") }, result.Skipped.Where(static s => s.Reason is SftpSkipReason.SpecialFile).Select(static s => s.Path).ToArray());
		CollectionAssert.AreEqual(new[] { "dir/", "dir/inner.txt", "real.txt" }, FolderTree.Snapshot(destination).Select(static l => l.Split(' ')[0]).ToArray());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_link_as_the_folder_to_download_is_followed_because_the_caller_named_it()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		Directory.CreateDirectory(server.Path("real"));
		await File.WriteAllTextAsync(server.Path("real/inside.txt"), "inside", TestContext.CancellationToken);
		FolderTree.CreateLink(server.Path("named"), "real", toFolder: true);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpFolderTransferResult result = await session.DownloadFolderAsync(server.Remote("named"), local.Path, cancellationToken: TestContext.CancellationToken);

		Assert.IsTrue(result.Succeeded);
		Assert.AreEqual(1, result.FilesTransferred);
		Assert.AreEqual("inside", await File.ReadAllTextAsync(local.Combine("inside.txt"), TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Nothing_is_written_through_a_local_link_neither_a_folder_nor_a_file()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		using TempDirectory outside = new("filenq-outside");
		Directory.CreateDirectory(server.Path("src/sub"));
		await File.WriteAllTextAsync(server.Path("src/sub/x.txt"), "x", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("src/ok.txt"), "ok", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("src/replaced.txt"), "remote", TestContext.CancellationToken);
		await File.WriteAllTextAsync(outside.Combine("target.txt"), "outside", TestContext.CancellationToken);
		FolderTree.CreateLink(local.Combine("sub"), outside.Path, toFolder: true);
		FolderTree.CreateLink(local.Combine("replaced.txt"), outside.Combine("target.txt"));

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpFolderTransferResult result = await session.DownloadFolderAsync(
			server.Remote("src"),
			local.Path,
			new SftpFolderTransferOptions { ExistingFiles = SftpExistingFilePolicy.Overwrite },
			cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(2, result.FilesTransferred, "ok.txt, and replaced.txt in place of the link");
		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual(server.Remote("src/sub"), result.Failures[0].Path);
		CollectionAssert.AreEqual(new[] { "target.txt" }, LocalNames(outside.Path), "nothing was added to the folder behind the link");
		Assert.AreEqual("outside", await File.ReadAllTextAsync(outside.Combine("target.txt"), TestContext.CancellationToken), "the file behind the link was not written");
		Assert.IsNull(new FileInfo(local.Combine("replaced.txt")).LinkTarget, "the link itself was replaced by the file");
		Assert.AreEqual("remote", await File.ReadAllTextAsync(local.Combine("replaced.txt"), TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_cancelled_download_leaves_whole_files_and_a_part_file_and_the_next_call_continues_where_it_stopped()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		Directory.CreateDirectory(server.Path("src"));
		long total = 0;
		total += FolderTree.WriteRandom(server.Path("src/a.bin"), MiB, seed: 11);
		total += FolderTree.WriteRandom(server.Path("src/b.bin"), 4 * MiB, seed: 12);
		total += FolderTree.WriteRandom(server.Path("src/c.bin"), MiB, seed: 13);
		string destination = local.Combine("dest");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		SyncProgress<SftpFolderTransferProgress> stopTwoMegabytesIntoB = new(progress =>
		{
			if (progress.BytesTransferred >= 3 * MiB)
				stop.Cancel();
		});

		await Assert.ThrowsAsync<OperationCanceledException>(() => session.DownloadFolderAsync(server.Remote("src"), destination, progress: stopTwoMegabytesIntoB, cancellationToken: stop.Token));

		string[] names = LocalNames(destination);
		Assert.Contains("a.bin", names);
		Assert.DoesNotContain("b.bin", names);
		Assert.DoesNotContain("c.bin", names);
		Assert.IsTrue(names.Any(static n => n.EndsWith(".part", StringComparison.Ordinal)), string.Join(", ", names));

		// The files that are whole are skipped, the part file is continued, and the rest arrives.
		SftpFolderTransferResult result = await session.DownloadFolderAsync(
			server.Remote("src"),
			destination,
			new SftpFolderTransferOptions { ExistingFiles = SftpExistingFilePolicy.Skip },
			cancellationToken: TestContext.CancellationToken);

		Assert.IsTrue(result.Succeeded);
		Assert.AreEqual(2, result.FilesTransferred);
		Assert.AreEqual(1, result.SkippedTotal);
		Assert.AreEqual(total - MiB, result.BytesTransferred);
		FolderTree.AssertSame(server.Path("src"), destination);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_or_a_folder_that_cannot_be_read_is_recorded_and_the_rest_goes_on()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		Directory.CreateDirectory(server.Path("src/sealed"));
		await File.WriteAllTextAsync(server.Path("src/a.txt"), "a", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("src/locked.txt"), "locked", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("src/z.txt"), "z", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("src/sealed/hidden.txt"), "hidden", TestContext.CancellationToken);

		try
		{
			FolderTree.Deny(server.Path("src/locked.txt"), UnixFileMode.None);
			FolderTree.Deny(server.Path("src/sealed"), UnixFileMode.None);

			await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

			SftpFolderTransferResult result = await session.DownloadFolderAsync(server.Remote("src"), local.Path, cancellationToken: TestContext.CancellationToken);

			Assert.IsFalse(result.Succeeded);
			Assert.AreEqual(2, result.FilesTransferred);
			Assert.AreEqual(2, result.FailuresTotal);
			Assert.IsTrue(result.Failures.All(static f => f.Error is SftpOperationException { Reason: SftpFailureReason.PermissionDenied }), string.Join(" | ", result.Failures.Select(static f => f.Error.GetType().Name)));
			CollectionAssert.AreEqual(
				new[] { server.Remote("src/locked.txt"), server.Remote("src/sealed") },
				result.Failures.Select(static f => f.Path).Order(StringComparer.Ordinal).ToArray());
			Assert.IsFalse(File.Exists(local.Combine("locked.txt")));
			Assert.IsTrue(File.Exists(local.Combine("a.txt")));
			Assert.IsTrue(File.Exists(local.Combine("z.txt")));

			// StopOnError throws the first failure and does not go on to z.txt.
			File.Delete(local.Combine("a.txt"));
			File.Delete(local.Combine("z.txt"));

			SftpOperationException stopped = await Assert.ThrowsAsync<SftpOperationException>(
				() => session.DownloadFolderAsync(server.Remote("src"), local.Path, new SftpFolderTransferOptions { StopOnError = true }, cancellationToken: TestContext.CancellationToken));

			Assert.AreEqual(SftpFailureReason.PermissionDenied, stopped.Reason);
			Assert.IsTrue(File.Exists(local.Combine("a.txt")), "what came before the failure arrived");
			Assert.IsFalse(File.Exists(local.Combine("z.txt")), "nothing is transferred after the failure");
		}
		finally
		{
			FolderTree.Allow(server.Path("src/locked.txt"));
			FolderTree.Allow(server.Path("src/sealed"));
		}
	}

	[TestMethod]
	[DataRow(SftpExistingFilePolicy.Fail)]
	[DataRow(SftpExistingFilePolicy.Skip)]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_lost_connection_ends_the_transfer_with_an_exception_even_when_failures_are_collected(SftpExistingFilePolicy policy)
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		Directory.CreateDirectory(server.Path("src"));

		for (int i = 0; i < 12; i++)
			_ = FolderTree.WriteRandom(server.Path($"src/f{i:00}.bin"), 512 * 1024, seed: 20 + i);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken, keepAlive: TimeSpan.FromSeconds(1));
		bool killed = false;
		SyncProgress<SftpFolderTransferProgress> killAfterTheFirstFile = new(progress =>
		{
			if (progress.FilesCompleted < 1 || killed)
				return;

			// Done here and not in the background: the transfer must not be able to finish before the server is gone.
			killed = true;
			server.Sshd.KillServerAsync().GetAwaiter().GetResult();
		});

		SftpOperationException lost = await Assert.ThrowsAsync<SftpOperationException>(
			() => session.DownloadFolderAsync(server.Remote("src"), local.Path, new SftpFolderTransferOptions { ExistingFiles = policy }, killAfterTheFirstFile, TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.ConnectionLost, lost.Reason);
		Assert.AreEqual(SftpSessionState.Faulted, session.State);
		Assert.IsTrue(killed);
		Assert.IsLessThan(12, LocalNames(local.Path).Length, "it stopped instead of failing every file in turn");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_stops_answering_ends_the_transfer_with_a_timeout_and_not_with_a_list_of_failures()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		Directory.CreateDirectory(server.Path("src"));
		_ = FolderTree.WriteRandom(server.Path("src/a.bin"), 8 * MiB, seed: 28);
		_ = FolderTree.WriteRandom(server.Path("src/b.bin"), MiB, seed: 29);
		_ = FolderTree.WriteRandom(server.Path("src/c.bin"), MiB, seed: 30);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken, new SftpOptions { OperationTimeout = TimeSpan.FromSeconds(3) });
		bool frozen = false;
		SyncProgress<SftpFolderTransferProgress> freezeInTheMiddle = new(progress =>
		{
			if (progress.BytesTransferred < MiB || frozen)
				return;

			frozen = true;
			server.Sshd.FreezeServerAsync().GetAwaiter().GetResult();
		});
		Stopwatch watch = Stopwatch.StartNew();

		try
		{
			SftpOperationException timedOut = await Assert.ThrowsAsync<SftpOperationException>(
				() => session.DownloadFolderAsync(server.Remote("src"), local.Path, progress: freezeInTheMiddle, cancellationToken: TestContext.CancellationToken));

			Assert.AreEqual(SftpFailureReason.OperationTimedOut, timedOut.Reason);
			Assert.AreEqual(SftpSessionState.Faulted, session.State);
			Assert.IsLessThan(60_000, watch.ElapsedMilliseconds);
			Assert.IsFalse(File.Exists(local.Combine("b.bin")), "nothing goes on after the timeout");
		}
		finally
		{
			await server.Sshd.ResumeServerAsync();
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Disposing_the_session_during_a_folder_download_ends_it_with_an_exception()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		Directory.CreateDirectory(server.Path("src"));
		_ = FolderTree.WriteRandom(server.Path("src/a.bin"), 4 * MiB, seed: 31);
		_ = FolderTree.WriteRandom(server.Path("src/b.bin"), MiB, seed: 32);

		SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		Task? disposal = null;
		SyncProgress<SftpFolderTransferProgress> disposeAtOneMegabyte = new(progress =>
		{
			if (progress.BytesTransferred >= MiB && disposal is null)
				disposal = Task.Run(() => session.DisposeAsync().AsTask());
		});

		await Assert.ThrowsAsync<ObjectDisposedException>(() => session.DownloadFolderAsync(server.Remote("src"), local.Path, progress: disposeAtOneMegabyte, cancellationToken: TestContext.CancellationToken));

		Assert.IsNotNull(disposal);
		await disposal;
		Assert.IsFalse(File.Exists(local.Combine("b.bin")), "nothing goes on after the session is gone");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Progress_is_one_story_for_the_whole_folder_and_only_goes_forward()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		Directory.CreateDirectory(server.Path("src"));
		_ = FolderTree.WriteRandom(server.Path("src/a.bin"), MiB, seed: 41);
		_ = FolderTree.WriteRandom(server.Path("src/b.bin"), 2 * MiB, seed: 42);
		_ = FolderTree.WriteRandom(server.Path("src/c.bin"), 3 * MiB, seed: 43);
		List<SftpFolderTransferProgress> reports = [];

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		_ = await session.DownloadFolderAsync(server.Remote("src"), local.Path, progress: new SyncProgress<SftpFolderTransferProgress>(reports.Add), cancellationToken: TestContext.CancellationToken);

		Assert.IsNotEmpty(reports);

		for (int i = 1; i < reports.Count; i++)
		{
			Assert.IsGreaterThanOrEqualTo(reports[i - 1].BytesTransferred, reports[i].BytesTransferred, $"report {i}: bytes never go backwards");
			Assert.IsGreaterThanOrEqualTo(reports[i - 1].FilesCompleted, reports[i].FilesCompleted, $"report {i}: files never go backwards");
		}

		SftpFolderTransferProgress last = reports[^1];
		Assert.AreEqual(3, last.FilesCompleted);
		Assert.AreEqual(6 * MiB, last.BytesTransferred);
		Assert.IsNull(last.CurrentFile, "nothing is in progress any more");

		// While b.bin is moving, a.bin is whole and c.bin has not begun.
		List<SftpFolderTransferProgress> whileB = [.. reports.Where(r => r.CurrentFile == server.Remote("src/b.bin"))];
		Assert.IsNotEmpty(whileB);
		Assert.IsTrue(whileB.All(static r => r.FilesCompleted == 1 && r.BytesTransferred >= MiB && r.BytesTransferred <= 3 * MiB));
		Assert.IsTrue(reports.Any(r => r.CurrentFile == server.Remote("src/c.bin")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Progress_of_a_folder_of_many_small_files_is_throttled_and_still_ends_with_the_whole_story()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		Directory.CreateDirectory(server.Path("src/sub"));

		for (int i = 0; i < 200; i++)
			await File.WriteAllTextAsync(server.Path($"src/f{i:000}.txt"), "x", TestContext.CancellationToken);

		for (int i = 0; i < 20; i++)
			FolderTree.CreateLink(server.Path($"src/l{i:00}"), "f000.txt");

		List<SftpFolderTransferProgress> reports = [];

		// An hour apart: only the first report and the last one can get through.
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken, progressInterval: TimeSpan.FromHours(1));

		SftpFolderTransferResult result = await session.DownloadFolderAsync(
			server.Remote("src"),
			local.Path,
			progress: new SyncProgress<SftpFolderTransferProgress>(reports.Add),
			cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(200, result.FilesTransferred);
		Assert.IsLessThanOrEqualTo(2, reports.Count, "the interval keeps the messages to the first and the last");

		SftpFolderTransferProgress last = reports[^1];
		Assert.AreEqual(200, last.FilesCompleted, "the last report is always delivered, whatever the interval");
		Assert.AreEqual(20, last.FilesSkipped);
		Assert.AreEqual(1, last.FoldersCreated);
		Assert.AreEqual(0, last.FilesFailed);
		Assert.IsNull(last.CurrentFile);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Skipped_entries_and_created_folders_are_reported_when_they_happen_and_not_only_with_the_next_file()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		Directory.CreateDirectory(server.Path("src/a/b"));

		for (int i = 0; i < 3; i++)
			FolderTree.CreateLink(server.Path($"src/l{i}"), "nowhere");

		List<SftpFolderTransferProgress> reports = [];

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpFolderTransferResult result = await session.DownloadFolderAsync(
			server.Remote("src"),
			local.Path,
			progress: new SyncProgress<SftpFolderTransferProgress>(reports.Add),
			cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(0, result.FilesTransferred, "not a single file moves, and still:");

		// One report for each thing that happened, in the order it happened (folders and skipped entries as pairs), and the one at the end.
		CollectionAssert.AreEqual(
			new[] { (1, 0), (1, 1), (1, 2), (1, 3), (2, 3), (2, 3) },
			reports.Select(static r => (r.FoldersCreated, r.FilesSkipped)).ToArray(),
			"the folder a, the three links that are left out, the folder b, the end");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_cancel_in_a_long_run_of_entries_that_are_left_out_ends_the_transfer_at_once()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		Directory.CreateDirectory(server.Path("src"));

		for (int i = 0; i < 2000; i++)
			FolderTree.CreateLink(server.Path($"src/l{i:0000}"), "nowhere");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		int reports = 0;
		SyncProgress<SftpFolderTransferProgress> cancelAtTheFirstSkip = new(progress =>
		{
			Interlocked.Increment(ref reports);

			if (progress.FilesSkipped >= 1)
				cancel.Cancel();
		});

		await Assert.ThrowsAsync<OperationCanceledException>(
			() => session.DownloadFolderAsync(server.Remote("src"), local.Path, progress: cancelAtTheFirstSkip, cancellationToken: cancel.Token));

		Assert.IsLessThan(10, Volatile.Read(ref reports), "it stopped at the entry after the first one, not after all 2000");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Folders_nested_deeper_than_the_limit_are_not_entered_and_fail_as_entries()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		Directory.CreateDirectory(server.Path("src/a/b/c/d"));
		await File.WriteAllTextAsync(server.Path("src/top.txt"), "t", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("src/a/one.txt"), "1", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("src/a/b/two.txt"), "2", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("src/a/b/c/three.txt"), "3", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("src/a/b/c/d/four.txt"), "4", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpFolderTransferResult result = await session.DownloadFolderAsync(
			server.Remote("src"),
			local.Path,
			new SftpFolderTransferOptions { MaxDepth = 2 },
			cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(3, result.FilesTransferred, "top.txt, a/one.txt and a/b/two.txt");
		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual(server.Remote("src/a/b/c"), result.Failures[0].Path);
		Assert.IsInstanceOfType<SftpOperationException>(result.Failures[0].Error);
		Assert.IsFalse(Directory.Exists(local.Combine("a/b/c")), "the folder that is too deep is not even created");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_remote_folder_that_does_not_exist_or_is_a_file_is_an_error_before_anything_is_created()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		await File.WriteAllTextAsync(server.Path("plain.txt"), "x", TestContext.CancellationToken);
		string destination = local.Combine("dest");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpOperationException missing = await Assert.ThrowsAsync<SftpOperationException>(() => session.DownloadFolderAsync(server.Remote("nothing"), destination, cancellationToken: TestContext.CancellationToken));
		SftpOperationException file = await Assert.ThrowsAsync<SftpOperationException>(() => session.DownloadFolderAsync(server.Remote("plain.txt"), destination, cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.NotFound, missing.Reason);
		Assert.AreEqual(SftpFailureReason.NotADirectory, file.Reason);
		Assert.IsFalse(Directory.Exists(destination));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_local_file_where_the_destination_folder_should_be_is_an_error()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		Directory.CreateDirectory(server.Path("src"));
		await File.WriteAllTextAsync(server.Path("src/a.txt"), "a", TestContext.CancellationToken);
		await File.WriteAllTextAsync(local.Combine("dest"), "a file", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		_ = await Assert.ThrowsAsync<IOException>(() => session.DownloadFolderAsync(server.Remote("src"), local.Combine("dest"), cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual("a file", await File.ReadAllTextAsync(local.Combine("dest"), TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Bad_arguments_are_refused_before_anything_happens()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		Directory.CreateDirectory(server.Path("src"));
		string destination = local.Combine("dest");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		_ = await Assert.ThrowsAsync<ArgumentException>(() => session.DownloadFolderAsync("", destination, cancellationToken: TestContext.CancellationToken));
		_ = await Assert.ThrowsAsync<ArgumentException>(() => session.DownloadFolderAsync(server.Remote("src"), " ", cancellationToken: TestContext.CancellationToken));
		_ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.DownloadFolderAsync(server.Remote("src"), destination, new SftpFolderTransferOptions { MaxDepth = 0 }, cancellationToken: TestContext.CancellationToken));
		_ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.DownloadFolderAsync(server.Remote("src"), destination, new SftpFolderTransferOptions { ExistingFiles = (SftpExistingFilePolicy)99 }, cancellationToken: TestContext.CancellationToken));

		Assert.IsFalse(Directory.Exists(destination));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_modification_time_is_kept_unless_asked_not_to()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		Directory.CreateDirectory(server.Path("src"));
		await File.WriteAllTextAsync(server.Path("src/old.txt"), "old", TestContext.CancellationToken);
		DateTime old = new(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);
		File.SetLastWriteTimeUtc(server.Path("src/old.txt"), old);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		_ = await session.DownloadFolderAsync(server.Remote("src"), local.Combine("kept"), cancellationToken: TestContext.CancellationToken);
		_ = await session.DownloadFolderAsync(server.Remote("src"), local.Combine("fresh"), new SftpFolderTransferOptions { PreserveModifiedTime = false }, cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(old, File.GetLastWriteTimeUtc(local.Combine("kept/old.txt")));
		Assert.IsGreaterThan(DateTime.UtcNow.AddMinutes(-5), File.GetLastWriteTimeUtc(local.Combine("fresh/old.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task What_is_logged_about_a_folder_transfer_is_counts_and_never_names()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		Directory.CreateDirectory(server.Path("src/private-folder"));
		await File.WriteAllTextAsync(server.Path("src/private-folder/secret-report-2026.txt"), "x", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("src/private-folder/secret-notes.txt"), "yy", TestContext.CancellationToken);
		CapturingLogger logger = new();

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken, logger: logger);

		_ = await session.DownloadFolderAsync(server.Remote("src"), local.Path, cancellationToken: TestContext.CancellationToken);

		Assert.IsTrue(logger.Entries.Any(static e => e.Text.Contains("2 files, 1 folders, 3 bytes, 0 skipped, 0 failed", StringComparison.Ordinal)), string.Join(" | ", logger.Messages));

		foreach (string message in logger.Messages)
		{
			Assert.DoesNotContain("secret", message, StringComparison.Ordinal);
			Assert.DoesNotContain("private", message, StringComparison.Ordinal);
		}
	}
}
