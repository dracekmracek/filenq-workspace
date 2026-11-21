// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.TestSupport;
using static FilenQ.Sftp.Tests.SftpTestHelpers;

namespace FilenQ.Sftp.Tests;

/// <summary>Uploads whole folders to a real SFTP server. The server's disk is the witness: the tree that it holds afterwards must be the tree that was sent.</summary>
[TestClass]
public sealed class SftpFolderUploadTests
{
	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_arrives_on_the_server_with_its_whole_tree_and_the_result_counts_what_happened()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = local.Combine("src");
		Directory.CreateDirectory(source);
		long bytes = FolderTree.CreateStandardTree(source);
		DateTime modified = new(2019, 1, 2, 3, 4, 5, DateTimeKind.Utc);
		File.SetLastWriteTimeUtc(Path.Combine(source, "readme.txt"), modified);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpFolderTransferResult result = await session.UploadFolderAsync(source, server.Remote("x/dest"), cancellationToken: TestContext.CancellationToken);

		Assert.IsTrue(result.Succeeded);
		Assert.AreEqual(FolderTree.StandardFileCount, result.FilesTransferred);
		Assert.AreEqual(FolderTree.StandardFolderCount + 1, result.FoldersCreated, "dest and the folders in it; x was made as its parent and is not counted");
		Assert.AreEqual(bytes, result.BytesTransferred);
		Assert.AreEqual(0, result.SkippedTotal);
		Assert.IsEmpty(result.Skipped);
		Assert.AreEqual(0, result.FailuresTotal);
		Assert.IsEmpty(result.Failures);
		FolderTree.AssertSame(source, server.Path("x/dest"));
		Assert.AreEqual(modified, File.GetLastWriteTimeUtc(server.Path("x/dest/readme.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_on_the_server_that_exists_is_merged_with_and_what_else_is_in_it_stays()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = local.Combine("src");
		Directory.CreateDirectory(source);
		_ = FolderTree.CreateStandardTree(source);
		Directory.CreateDirectory(server.Path("dest/deep"));
		await File.WriteAllTextAsync(server.Path("dest/keep.txt"), "mine", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("dest/deep/own.txt"), "also mine", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpFolderTransferResult result = await session.UploadFolderAsync(source, server.Remote("dest"), cancellationToken: TestContext.CancellationToken);

		Assert.IsTrue(result.Succeeded);
		Assert.AreEqual(FolderTree.StandardFolderCount - 1, result.FoldersCreated, "only the folders that were not there");
		Assert.AreEqual("mine", await File.ReadAllTextAsync(server.Path("dest/keep.txt"), TestContext.CancellationToken));
		Assert.AreEqual("also mine", await File.ReadAllTextAsync(server.Path("dest/deep/own.txt"), TestContext.CancellationToken));

		File.Delete(server.Path("dest/keep.txt"));
		File.Delete(server.Path("dest/deep/own.txt"));
		FolderTree.AssertSame(source, server.Path("dest"));
	}

	[TestMethod]
	[DataRow(SftpExistingFilePolicy.Fail, 1, 0, 1, "remote")]
	[DataRow(SftpExistingFilePolicy.Skip, 1, 1, 0, "remote")]
	[DataRow(SftpExistingFilePolicy.Overwrite, 2, 0, 0, "local")]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_policy_decides_what_happens_to_a_file_that_exists_and_the_rest_goes_on(SftpExistingFilePolicy policy, int transferred, int skipped, int failed, string sameContent)
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		Directory.CreateDirectory(server.Path("dest"));
		await File.WriteAllTextAsync(local.Combine("same.txt"), "local", TestContext.CancellationToken);
		await File.WriteAllTextAsync(local.Combine("new.txt"), "new", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("dest/same.txt"), "remote", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpFolderTransferResult result = await session.UploadFolderAsync(
			local.Path,
			server.Remote("dest"),
			new SftpFolderTransferOptions { ExistingFiles = policy },
			cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(transferred, result.FilesTransferred);
		Assert.AreEqual(skipped, result.SkippedTotal);
		Assert.AreEqual(failed, result.FailuresTotal);
		Assert.AreEqual(failed is 0, result.Succeeded);
		Assert.AreEqual(sameContent, await File.ReadAllTextAsync(server.Path("dest/same.txt"), TestContext.CancellationToken));
		Assert.AreEqual("new", await File.ReadAllTextAsync(server.Path("dest/new.txt"), TestContext.CancellationToken), "the other file arrives whatever happens to the one that exists");
		CollectionAssert.AreEqual(new[] { "new.txt", "same.txt" }, LocalNames(server.Path("dest")), "no temporary file is left");

		if (policy is SftpExistingFilePolicy.Skip)
			CollectionAssert.AreEqual(new[] { new SftpSkippedEntry(local.Combine("same.txt"), SftpSkipReason.ExistingFile) }, result.Skipped.ToArray());

		if (policy is SftpExistingFilePolicy.Fail)
		{
			Assert.AreEqual(local.Combine("same.txt"), result.Failures[0].Path);
			Assert.IsTrue(result.Failures[0].Error is SftpOperationException { Reason: SftpFailureReason.AlreadyExists });
		}
	}

	[TestMethod]
	[DataRow(SftpExistingFilePolicy.Fail)]
	[DataRow(SftpExistingFilePolicy.Skip)]
	[DataRow(SftpExistingFilePolicy.Overwrite)]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_where_a_folder_should_go_and_a_folder_where_a_file_should_go_fail_those_entries_whatever_the_policy(SftpExistingFilePolicy policy)
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = local.Combine("src");
		Directory.CreateDirectory(Path.Combine(source, "a"));
		await File.WriteAllTextAsync(Path.Combine(source, "a", "x.txt"), "inside a", TestContext.CancellationToken);
		await File.WriteAllTextAsync(Path.Combine(source, "b"), "file b", TestContext.CancellationToken);
		await File.WriteAllTextAsync(Path.Combine(source, "c.txt"), "file c", TestContext.CancellationToken);
		Directory.CreateDirectory(server.Path("dest/b"));
		await File.WriteAllTextAsync(server.Path("dest/a"), "a file named a", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		// A file that "exists" is not what a folder at its path is: Skip must not hide it, and Overwrite must not remove a folder.
		SftpFolderTransferResult result = await session.UploadFolderAsync(
			source,
			server.Remote("dest"),
			new SftpFolderTransferOptions { ExistingFiles = policy },
			cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(1, result.FilesTransferred);
		Assert.AreEqual(0, result.SkippedTotal);
		Assert.AreEqual(2, result.FailuresTotal);
		CollectionAssert.AreEqual(
			new[] { Path.Combine(source, "a"), Path.Combine(source, "b") },
			result.Failures.Select(static f => f.Path).Order(StringComparer.Ordinal).ToArray());
		Assert.IsTrue(result.Failures.All(static f => f.Error is SftpOperationException { Reason: SftpFailureReason.AlreadyExists }));
		Assert.IsTrue(Directory.Exists(server.Path("dest/b")));
		Assert.AreEqual("a file named a", await File.ReadAllTextAsync(server.Path("dest/a"), TestContext.CancellationToken));
		Assert.AreEqual("file c", await File.ReadAllTextAsync(server.Path("dest/c.txt"), TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Links_are_left_out_and_never_followed()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		using TempDirectory outside = new("filenq-outside");
		await File.WriteAllTextAsync(outside.Combine("secret.txt"), "secret", TestContext.CancellationToken);
		string source = local.Combine("src");
		Directory.CreateDirectory(Path.Combine(source, "dir"));
		await File.WriteAllTextAsync(Path.Combine(source, "real.txt"), "real", TestContext.CancellationToken);
		await File.WriteAllTextAsync(Path.Combine(source, "dir", "inner.txt"), "inner", TestContext.CancellationToken);
		FolderTree.CreateLink(Path.Combine(source, "link-file"), "real.txt");
		FolderTree.CreateLink(Path.Combine(source, "link-dir"), "dir", toFolder: true);
		FolderTree.CreateLink(Path.Combine(source, "loop"), ".", toFolder: true);
		FolderTree.CreateLink(Path.Combine(source, "dangling"), "nowhere");
		FolderTree.CreateLink(Path.Combine(source, "escape"), outside.Path, toFolder: true);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpFolderTransferResult result = await session.UploadFolderAsync(source, server.Remote("dest"), cancellationToken: TestContext.CancellationToken);

		Assert.IsTrue(result.Succeeded);
		Assert.AreEqual(2, result.FilesTransferred);
		Assert.AreEqual(5, result.SkippedTotal);
		Assert.IsTrue(result.Skipped.All(static s => s.Reason is SftpSkipReason.SymbolicLink));
		CollectionAssert.AreEqual(new[] { "dir/", "dir/inner.txt", "real.txt" }, FolderTree.Snapshot(server.Path("dest")).Select(static l => l.Split(' ')[0]).ToArray());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_cancelled_upload_leaves_whole_files_and_no_temporary_file_and_the_next_call_goes_on_with_the_rest()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = local.Combine("src");
		Directory.CreateDirectory(source);
		long total = 0;
		total += FolderTree.WriteRandom(Path.Combine(source, "a.bin"), MiB, seed: 51);
		total += FolderTree.WriteRandom(Path.Combine(source, "b.bin"), 4 * MiB, seed: 52);
		total += FolderTree.WriteRandom(Path.Combine(source, "c.bin"), MiB, seed: 53);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		SyncProgress<SftpFolderTransferProgress> stopTwoMegabytesIntoB = new(progress =>
		{
			if (progress.BytesTransferred >= 3 * MiB)
				stop.Cancel();
		});

		await Assert.ThrowsAsync<OperationCanceledException>(() => session.UploadFolderAsync(source, server.Remote("dest"), progress: stopTwoMegabytesIntoB, cancellationToken: stop.Token));

		CollectionAssert.AreEqual(new[] { "a.bin" }, LocalNames(server.Path("dest")), "a whole file, and nothing of the one that was cut");

		SftpFolderTransferResult result = await session.UploadFolderAsync(
			source,
			server.Remote("dest"),
			new SftpFolderTransferOptions { ExistingFiles = SftpExistingFilePolicy.Skip },
			cancellationToken: TestContext.CancellationToken);

		Assert.IsTrue(result.Succeeded);
		Assert.AreEqual(2, result.FilesTransferred);
		Assert.AreEqual(1, result.SkippedTotal);
		Assert.AreEqual(total - MiB, result.BytesTransferred);
		FolderTree.AssertSame(source, server.Path("dest"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_exists_is_skipped_without_sending_its_content()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		Directory.CreateDirectory(server.Path("dest"));
		_ = FolderTree.WriteRandom(local.Combine("big.bin"), 4 * MiB, seed: 61);
		await File.WriteAllTextAsync(server.Path("dest/big.bin"), "already there", TestContext.CancellationToken);
		List<SftpFolderTransferProgress> reports = [];

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpFolderTransferResult result = await session.UploadFolderAsync(
			local.Path,
			server.Remote("dest"),
			new SftpFolderTransferOptions { ExistingFiles = SftpExistingFilePolicy.Skip },
			new SyncProgress<SftpFolderTransferProgress>(reports.Add),
			TestContext.CancellationToken);

		Assert.AreEqual(1, result.SkippedTotal);
		Assert.AreEqual(0L, result.BytesTransferred);
		Assert.IsNotEmpty(reports, "the end is always reported");
		Assert.IsTrue(reports.All(static r => r.BytesTransferred == 0), "not one byte of the content was moved");
		Assert.IsNull(reports[^1].CurrentFile, "a file that was left alone is not in progress");
		Assert.AreEqual("already there", await File.ReadAllTextAsync(server.Path("dest/big.bin"), TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_or_a_file_that_the_server_refuses_is_recorded_and_the_rest_goes_on()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = local.Combine("src");
		Directory.CreateDirectory(Path.Combine(source, "ro", "sub"));
		await File.WriteAllTextAsync(Path.Combine(source, "ok.txt"), "ok", TestContext.CancellationToken);
		await File.WriteAllTextAsync(Path.Combine(source, "ro", "x.txt"), "x", TestContext.CancellationToken);
		await File.WriteAllTextAsync(Path.Combine(source, "ro", "sub", "y.txt"), "y", TestContext.CancellationToken);
		Directory.CreateDirectory(server.Path("dest/ro"));

		try
		{
			FolderTree.Deny(server.Path("dest/ro"), UnixFileMode.UserRead | UnixFileMode.UserExecute);

			await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

			SftpFolderTransferResult result = await session.UploadFolderAsync(source, server.Remote("dest"), cancellationToken: TestContext.CancellationToken);

			Assert.IsFalse(result.Succeeded);
			Assert.AreEqual(1, result.FilesTransferred, "ok.txt");
			Assert.AreEqual(2, result.FailuresTotal);
			Assert.IsTrue(result.Failures.All(static f => f.Error is SftpOperationException { Reason: SftpFailureReason.PermissionDenied }), string.Join(" | ", result.Failures.Select(static f => f.Error.GetType().Name)));
			CollectionAssert.AreEqual(
				new[] { Path.Combine(source, "ro", "sub"), Path.Combine(source, "ro", "x.txt") },
				result.Failures.Select(static f => f.Path).Order(StringComparer.Ordinal).ToArray());

			// StopOnError throws the first failure; what was left alone before it (ok.txt, with Skip) does not count as one.
			SftpOperationException stopped = await Assert.ThrowsAsync<SftpOperationException>(
				() => session.UploadFolderAsync(
					source,
					server.Remote("dest"),
					new SftpFolderTransferOptions { StopOnError = true, ExistingFiles = SftpExistingFilePolicy.Skip },
					cancellationToken: TestContext.CancellationToken));

			Assert.AreEqual(SftpFailureReason.PermissionDenied, stopped.Reason);
		}
		finally
		{
			FolderTree.Allow(server.Path("dest/ro"));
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

		for (int i = 0; i < 12; i++)
			_ = FolderTree.WriteRandom(local.Combine($"f{i:00}.bin"), 512 * 1024, seed: 70 + i);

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
			() => session.UploadFolderAsync(local.Path, server.Remote("dest"), new SftpFolderTransferOptions { ExistingFiles = policy }, killAfterTheFirstFile, TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.ConnectionLost, lost.Reason);
		Assert.AreEqual(SftpSessionState.Faulted, session.State);
		Assert.IsTrue(killed);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_lost_connection_while_a_folder_is_made_ends_the_transfer_and_is_not_one_failed_entry()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		_ = FolderTree.WriteRandom(local.Combine("a.bin"), MiB, seed: 66);
		Directory.CreateDirectory(local.Combine("b"));

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken, keepAlive: TimeSpan.FromSeconds(1));
		bool killed = false;
		SyncProgress<SftpFolderTransferProgress> killAfterTheFile = new(progress =>
		{
			if (progress.FilesCompleted < 1 || killed)
				return;

			killed = true;
			server.Sshd.KillServerAsync().GetAwaiter().GetResult();
		});

		// The folder b is the last thing to do: if the loss of the connection were taken for a failure of that folder, the call would end normally.
		SftpOperationException lost = await Assert.ThrowsAsync<SftpOperationException>(
			() => session.UploadFolderAsync(local.Path, server.Remote("dest"), progress: killAfterTheFile, cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.ConnectionLost, lost.Reason);
		Assert.IsTrue(killed);
	}

	[TestMethod]
	[DataRow(SftpExistingFilePolicy.Fail)]
	[DataRow(SftpExistingFilePolicy.Skip)]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task StopOnError_stops_at_the_first_file_that_fails_and_leaves_the_rest(SftpExistingFilePolicy policy)
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		await File.WriteAllTextAsync(local.Combine("a.txt"), "a", TestContext.CancellationToken);
		await File.WriteAllTextAsync(local.Combine("b.txt"), "b", TestContext.CancellationToken);
		Directory.CreateDirectory(server.Path("dest/a.txt"));

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpOperationException stopped = await Assert.ThrowsAsync<SftpOperationException>(
			() => session.UploadFolderAsync(local.Path, server.Remote("dest"), new SftpFolderTransferOptions { StopOnError = true, ExistingFiles = policy }, cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.AlreadyExists, stopped.Reason);
		Assert.IsFalse(File.Exists(server.Path("dest/b.txt")), "nothing is transferred after the failure");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task By_default_a_file_that_exists_is_a_failure_and_is_not_replaced()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		Directory.CreateDirectory(server.Path("dest"));
		await File.WriteAllTextAsync(local.Combine("same.txt"), "local", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("dest/same.txt"), "remote", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpFolderTransferResult result = await session.UploadFolderAsync(local.Path, server.Remote("dest"), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual(0, result.FilesTransferred);
		Assert.AreEqual("remote", await File.ReadAllTextAsync(server.Path("dest/same.txt"), TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_local_file_that_changes_during_its_upload_fails_that_entry_and_the_rest_goes_on()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		_ = FolderTree.WriteRandom(local.Combine("a.bin"), 4 * MiB, seed: 101);
		await File.WriteAllTextAsync(local.Combine("b.txt"), "b", TestContext.CancellationToken);
		List<SftpFolderTransferProgress> reports = [];
		bool changed = false;
		bool couldChange = true;

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		SyncProgress<SftpFolderTransferProgress> changeTheSourceInTheMiddle = new(progress =>
		{
			reports.Add(progress);

			if (changed || progress.BytesTransferred < MiB)
				return;

			changed = true;

			try
			{
				using FileStream stream = new(local.Combine("a.bin"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
				stream.WriteByte(1);
			}
			catch (IOException)
			{
				couldChange = false;
			}
		});

		SftpFolderTransferResult result = await session.UploadFolderAsync(local.Path, server.Remote("dest"), progress: changeTheSourceInTheMiddle, cancellationToken: TestContext.CancellationToken);

		if (!couldChange)
			Assert.Inconclusive("This system does not let a file be changed while it is read.");

		Assert.AreEqual(1, result.FilesTransferred, "b.txt");
		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual(local.Combine("a.bin"), result.Failures[0].Path);
		Assert.IsInstanceOfType<IOException>(result.Failures[0].Error);
		CollectionAssert.AreEqual(new[] { "b.txt" }, LocalNames(server.Path("dest")), "the file that changed did not arrive, and no temporary file is left");

		// The bytes of a file that failed do not stay in the total.
		SftpFolderTransferProgress atTheFailure = reports.First(static r => r.FilesFailed == 1);
		Assert.AreEqual(0L, atTheFailure.BytesTransferred);
		Assert.IsNull(atTheFailure.CurrentFile, "a file that failed is not in progress");
		Assert.AreEqual(1L, reports[^1].BytesTransferred);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_lists_of_a_result_keep_the_first_thousand_entries_and_the_totals_count_all()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = local.Combine("src");
		Directory.CreateDirectory(source);
		Directory.CreateDirectory(server.Path("dest"));
		await File.WriteAllTextAsync(Path.Combine(source, "target"), "t", TestContext.CancellationToken);

		for (int i = 0; i < 1100; i++)
		{
			FolderTree.CreateLink(Path.Combine(source, $"l{i:0000}"), "target");
			await File.WriteAllTextAsync(Path.Combine(source, $"f{i:0000}"), "x", TestContext.CancellationToken);
			await File.WriteAllTextAsync(server.Path($"dest/f{i:0000}"), "y", TestContext.CancellationToken);
		}

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpFolderTransferResult result = await session.UploadFolderAsync(source, server.Remote("dest"), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(1100, result.SkippedTotal);
		Assert.AreEqual(1000, result.Skipped.Count);
		Assert.AreEqual(Path.Combine(source, "l0000"), result.Skipped[0].Path);
		Assert.AreEqual(Path.Combine(source, "l0999"), result.Skipped[999].Path);
		Assert.AreEqual(1100, result.FailuresTotal);
		Assert.AreEqual(1000, result.Failures.Count);
		Assert.AreEqual(Path.Combine(source, "f0000"), result.Failures[0].Path);
		Assert.AreEqual(Path.Combine(source, "f0999"), result.Failures[999].Path);
		Assert.AreEqual(1, result.FilesTransferred, "'target' arrives; it is the file that the links point to");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_local_name_that_the_server_cannot_have_fails_its_entry()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");

		// The limit is 255 bytes, which most Unix file systems refuse to make a name of. The seam lowers it: ten characters but nineteen bytes, so it is bytes that count.
		string longName = new string('日', 5) + ".txt";
		await File.WriteAllTextAsync(local.Combine(longName), "x", TestContext.CancellationToken);
		await File.WriteAllTextAsync(local.Combine("ok.txt"), "x", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		session.MaxRemoteNameBytes = 12;

		SftpFolderTransferResult result = await session.UploadFolderAsync(local.Path, server.Remote("dest"), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(1, result.FilesTransferred);
		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual(local.Combine(longName), result.Failures[0].Path);
		Assert.IsTrue(result.Failures[0].Error is SftpOperationException { Reason: SftpFailureReason.Unsupported });
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_name_of_the_longest_length_the_server_allows_is_uploaded()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string longest = new('n', SftpPath.MaxNameBytes);
		await File.WriteAllTextAsync(local.Combine(longest), "x", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpFolderTransferResult result = await session.UploadFolderAsync(local.Path, server.Remote("dest"), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(1, result.FilesTransferred);
		Assert.IsTrue(result.Succeeded);
		Assert.IsTrue(File.Exists(server.Path("dest/" + longest)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Disposing_the_session_during_a_folder_upload_ends_it_with_an_exception()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		_ = FolderTree.WriteRandom(local.Combine("a.bin"), 4 * MiB, seed: 81);
		_ = FolderTree.WriteRandom(local.Combine("b.bin"), MiB, seed: 82);

		SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		Task? disposal = null;
		SyncProgress<SftpFolderTransferProgress> disposeAtOneMegabyte = new(progress =>
		{
			if (progress.BytesTransferred >= MiB && disposal is null)
				disposal = Task.Run(() => session.DisposeAsync().AsTask());
		});

		await Assert.ThrowsAsync<ObjectDisposedException>(() => session.UploadFolderAsync(local.Path, server.Remote("dest"), progress: disposeAtOneMegabyte, cancellationToken: TestContext.CancellationToken));

		Assert.IsNotNull(disposal);
		await disposal;
		Assert.IsFalse(File.Exists(server.Path("dest/b.bin")), "nothing goes on after the session is gone");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_cancel_in_a_long_run_of_entries_that_are_left_out_ends_the_transfer_at_once()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");

		for (int i = 0; i < 2000; i++)
			FolderTree.CreateLink(local.Combine($"l{i:0000}"), "nowhere");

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
			() => session.UploadFolderAsync(local.Path, server.Remote("dest"), progress: cancelAtTheFirstSkip, cancellationToken: cancel.Token));

		Assert.IsLessThan(10, Volatile.Read(ref reports), "it stopped at the entry after the first one, not after all 2000");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_local_folder_that_cannot_be_listed_fails_its_entry_and_the_rest_goes_on()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		await File.WriteAllTextAsync(local.Combine("a.txt"), "a", TestContext.CancellationToken);
		Directory.CreateDirectory(local.Combine("sealed"));
		await File.WriteAllTextAsync(local.Combine("sealed/inside.txt"), "i", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		try
		{
			FolderTree.Deny(local.Combine("sealed"), UnixFileMode.None);

			SftpFolderTransferResult result = await session.UploadFolderAsync(local.Path, server.Remote("dest"), cancellationToken: TestContext.CancellationToken);

			Assert.AreEqual(1, result.FilesTransferred, "a.txt");
			Assert.AreEqual(1, result.FailuresTotal);
			Assert.AreEqual(local.Combine("sealed"), result.Failures[0].Path);
			Assert.IsInstanceOfType<UnauthorizedAccessException>(result.Failures[0].Error);
			Assert.IsTrue(Directory.Exists(server.Path("dest/sealed")), "the folder itself was made before its content was looked at");
			Assert.IsFalse(File.Exists(server.Path("dest/sealed/inside.txt")));
		}
		finally
		{
			FolderTree.Allow(local.Combine("sealed"));
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Progress_is_one_story_for_the_whole_folder_and_only_goes_forward()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		_ = FolderTree.WriteRandom(local.Combine("a.bin"), MiB, seed: 91);
		_ = FolderTree.WriteRandom(local.Combine("b.bin"), 2 * MiB, seed: 92);
		_ = FolderTree.WriteRandom(local.Combine("c.bin"), 3 * MiB, seed: 93);
		List<SftpFolderTransferProgress> reports = [];

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		_ = await session.UploadFolderAsync(local.Path, server.Remote("dest"), progress: new SyncProgress<SftpFolderTransferProgress>(reports.Add), cancellationToken: TestContext.CancellationToken);

		Assert.IsNotEmpty(reports);

		for (int i = 1; i < reports.Count; i++)
		{
			Assert.IsGreaterThanOrEqualTo(reports[i - 1].BytesTransferred, reports[i].BytesTransferred, $"report {i}: bytes never go backwards");
			Assert.IsGreaterThanOrEqualTo(reports[i - 1].FilesCompleted, reports[i].FilesCompleted, $"report {i}: files never go backwards");
		}

		SftpFolderTransferProgress last = reports[^1];
		Assert.AreEqual(3, last.FilesCompleted);
		Assert.AreEqual(6 * MiB, last.BytesTransferred);
		Assert.IsNull(last.CurrentFile);

		List<SftpFolderTransferProgress> whileB = [.. reports.Where(r => r.CurrentFile == local.Combine("b.bin"))];
		Assert.IsNotEmpty(whileB);
		Assert.IsTrue(whileB.All(static r => r.FilesCompleted == 1 && r.BytesTransferred >= MiB && r.BytesTransferred <= 3 * MiB));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Folders_nested_deeper_than_the_limit_are_not_entered_and_fail_as_entries()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = local.Combine("src");
		Directory.CreateDirectory(Path.Combine(source, "a", "b", "c", "d"));
		await File.WriteAllTextAsync(Path.Combine(source, "top.txt"), "t", TestContext.CancellationToken);
		await File.WriteAllTextAsync(Path.Combine(source, "a", "one.txt"), "1", TestContext.CancellationToken);
		await File.WriteAllTextAsync(Path.Combine(source, "a", "b", "two.txt"), "2", TestContext.CancellationToken);
		await File.WriteAllTextAsync(Path.Combine(source, "a", "b", "c", "three.txt"), "3", TestContext.CancellationToken);
		await File.WriteAllTextAsync(Path.Combine(source, "a", "b", "c", "d", "four.txt"), "4", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpFolderTransferResult result = await session.UploadFolderAsync(
			source,
			server.Remote("dest"),
			new SftpFolderTransferOptions { MaxDepth = 2 },
			cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(3, result.FilesTransferred, "top.txt, a/one.txt and a/b/two.txt");
		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual(Path.Combine(source, "a", "b", "c"), result.Failures[0].Path);
		Assert.IsInstanceOfType<SftpOperationException>(result.Failures[0].Error);
		Assert.IsFalse(Directory.Exists(server.Path("dest/a/b/c")), "the folder that is too deep is not even created");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_local_folder_that_does_not_exist_or_a_file_where_the_remote_folder_should_be_is_an_error_before_anything_is_created()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		await File.WriteAllTextAsync(server.Path("plain.txt"), "x", TestContext.CancellationToken);
		Directory.CreateDirectory(local.Combine("src"));
		await File.WriteAllTextAsync(local.Combine("src/a.txt"), "a", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		_ = await Assert.ThrowsAsync<DirectoryNotFoundException>(() => session.UploadFolderAsync(local.Combine("nothing"), server.Remote("dest"), cancellationToken: TestContext.CancellationToken));
		SftpOperationException file = await Assert.ThrowsAsync<SftpOperationException>(() => session.UploadFolderAsync(local.Combine("src"), server.Remote("plain.txt"), cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.AlreadyExists, file.Reason);
		CollectionAssert.AreEqual(new[] { "plain.txt" }, LocalNames(server.Root));
		Assert.AreEqual("x", await File.ReadAllTextAsync(server.Path("plain.txt"), TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Bad_arguments_are_refused_before_anything_happens()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		_ = await Assert.ThrowsAsync<ArgumentException>(() => session.UploadFolderAsync(" ", server.Remote("dest"), cancellationToken: TestContext.CancellationToken));
		_ = await Assert.ThrowsAsync<ArgumentException>(() => session.UploadFolderAsync(local.Path, "", cancellationToken: TestContext.CancellationToken));
		_ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.UploadFolderAsync(local.Path, server.Remote("dest"), new SftpFolderTransferOptions { MaxDepth = 0 }, cancellationToken: TestContext.CancellationToken));
		_ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.UploadFolderAsync(local.Path, server.Remote("dest"), new SftpFolderTransferOptions { ExistingFiles = (SftpExistingFilePolicy)99 }, cancellationToken: TestContext.CancellationToken));

		Assert.IsFalse(Directory.Exists(server.Path("dest")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Names_with_spaces_and_odd_characters_arrive_as_they_are()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = local.Combine("src");
		Directory.CreateDirectory(Path.Combine(source, "folder with space"));
		await File.WriteAllTextAsync(Path.Combine(source, "with space.txt"), "1", TestContext.CancellationToken);
		await File.WriteAllTextAsync(Path.Combine(source, "ünïcode-日本語.txt"), "2", TestContext.CancellationToken);
		await File.WriteAllTextAsync(Path.Combine(source, ".hidden"), "3", TestContext.CancellationToken);
		await File.WriteAllTextAsync(Path.Combine(source, "semi;colon & amp.txt"), "4", TestContext.CancellationToken);
		await File.WriteAllTextAsync(Path.Combine(source, "folder with space", "in it.txt"), "5", TestContext.CancellationToken);

		if (!OperatingSystem.IsWindows())
		{
			await File.WriteAllTextAsync(Path.Combine(source, "back\\slash.txt"), "6", TestContext.CancellationToken);
			await File.WriteAllTextAsync(Path.Combine(source, "quote'\"s.txt"), "7", TestContext.CancellationToken);
		}

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpFolderTransferResult result = await session.UploadFolderAsync(source, server.Remote("dest"), cancellationToken: TestContext.CancellationToken);

		Assert.IsTrue(result.Succeeded);
		FolderTree.AssertSame(source, server.Path("dest"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_modification_time_is_kept_unless_asked_not_to()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = local.Combine("src");
		Directory.CreateDirectory(source);
		await File.WriteAllTextAsync(Path.Combine(source, "old.txt"), "old", TestContext.CancellationToken);
		DateTime old = new(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);
		File.SetLastWriteTimeUtc(Path.Combine(source, "old.txt"), old);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		_ = await session.UploadFolderAsync(source, server.Remote("kept"), cancellationToken: TestContext.CancellationToken);
		_ = await session.UploadFolderAsync(source, server.Remote("fresh"), new SftpFolderTransferOptions { PreserveModifiedTime = false }, cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(old, File.GetLastWriteTimeUtc(server.Path("kept/old.txt")));
		Assert.IsGreaterThan(DateTime.UtcNow.AddMinutes(-5), File.GetLastWriteTimeUtc(server.Path("fresh/old.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task What_is_logged_about_a_folder_transfer_is_counts_and_never_names()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		Directory.CreateDirectory(local.Combine("private-folder"));
		await File.WriteAllTextAsync(local.Combine("private-folder/secret-report-2026.txt"), "x", TestContext.CancellationToken);
		await File.WriteAllTextAsync(local.Combine("private-folder/secret-notes.txt"), "yy", TestContext.CancellationToken);
		CapturingLogger logger = new();

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken, logger: logger);

		_ = await session.UploadFolderAsync(local.Path, server.Remote("dest"), cancellationToken: TestContext.CancellationToken);

		Assert.IsTrue(logger.Entries.Any(static e => e.Text.Contains("2 files, 2 folders, 3 bytes, 0 skipped, 0 failed", StringComparison.Ordinal)), string.Join(" | ", logger.Messages));

		foreach (string message in logger.Messages)
		{
			Assert.DoesNotContain("secret", message, StringComparison.Ordinal);
			Assert.DoesNotContain("private", message, StringComparison.Ordinal);
		}
	}
}
