// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.TestSupport;

namespace FilenQ.RemoteFiles.Tests;

/// <summary>
/// The upload of a folder, against a server in memory (see <see cref="RemoteFolderDownloadTests"/>): what the engine does with a tree, with entries that cannot be transferred and with a server that
/// refuses or fails. The tests of a real server of each protocol are in <see cref="RemoteFolderTransferContractTests"/>.
/// </summary>
[TestClass]
public sealed class RemoteFolderUploadTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	private static RemoteFolderTransferOptions Quick(RemoteExistingFilePolicy policy = RemoteExistingFilePolicy.Fail, bool stopOnError = false)
		=> new() { ExistingFiles = policy, StopOnError = stopOnError, ProgressInterval = TimeSpan.Zero };

	private static string[] NamesOf<T>(IEnumerable<T> items, Func<T, string> path)
		=> [.. items.Select(path).Order(StringComparer.Ordinal)];

	private static string Write(string folder, string name, string text)
	{
		string path = Path.Combine(folder, name);
		_ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, text);

		return path;
	}

	[TestMethod]
	public async Task A_folder_arrives_on_the_server_with_its_whole_tree_and_the_result_counts_what_happened()
	{
		FakeRemoteSession remote = new();
		using TempDirectory local = new("filenq-folder-up");
		FolderTree.CreateLocal(local.Combine("src"));

		RemoteFolderTransferResult result = await remote.UploadFolderAsync(local.Combine("src"), "/dest", null, null, Token);

		Assert.AreEqual(FolderTree.FileCount, result.FilesTransferred);
		Assert.AreEqual(FolderTree.FolderCount + 1, result.FoldersCreated, "the destination itself counts, because it was made");
		Assert.AreEqual(FolderTree.Bytes, result.BytesTransferred);
		Assert.AreEqual(0, result.SkippedTotal);
		Assert.AreEqual(0, result.FailuresTotal);
		Assert.IsTrue(result.Succeeded);
		FolderTree.AssertRemoteTreeIs(remote, "/dest");
	}

	[TestMethod]
	public async Task A_folder_on_the_server_that_exists_is_merged_with_and_what_else_is_in_it_stays()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/dest/keep.txt", 7).AddFile("/dest/deep/also.txt", 9);
		using TempDirectory local = new("filenq-folder-up");
		FolderTree.CreateLocal(local.Combine("src"));

		RemoteFolderTransferResult result = await remote.UploadFolderAsync(local.Combine("src"), "/dest", null, null, Token);

		Assert.AreEqual(FolderTree.FileCount, result.FilesTransferred);
		Assert.AreEqual(FolderTree.FolderCount - 1, result.FoldersCreated, "the destination and deep were there; the others were made");
		CollectionAssert.AreEqual(FakeRemoteSession.Pattern("/dest/keep.txt", 7), remote.ContentOf("/dest/keep.txt"));
		CollectionAssert.AreEqual(FakeRemoteSession.Pattern("/dest/deep/also.txt", 9), remote.ContentOf("/dest/deep/also.txt"));
		FolderTree.AssertRemoteTreeIs(remote, "/dest");
	}

	[TestMethod]
	public async Task By_default_a_file_that_exists_is_a_failure_and_is_not_replaced_and_the_rest_goes_on()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/dest/a.txt", 3);
		using TempDirectory local = new("filenq-folder-up");
		_ = Write(local.Path, "a.txt", "from here");
		_ = Write(local.Path, "b.txt", "and this");

		RemoteFolderTransferResult result = await remote.UploadFolderAsync(local.Path, "/dest", null, null, Token);

		Assert.AreEqual(1, result.FilesTransferred);
		RemoteTransferFailure failure = Assert.ContainsSingle(result.Failures);
		Assert.AreEqual(Path.Combine(local.Path, "a.txt"), failure.Path, "a failure is named by its source");
		Assert.IsTrue(failure.Error is RemoteFileException { Reason: RemoteFailureReason.AlreadyExists });
		CollectionAssert.AreEqual(FakeRemoteSession.Pattern("/dest/a.txt", 3), remote.ContentOf("/dest/a.txt"));
		Assert.IsNotNull(remote.ContentOf("/dest/b.txt"));
	}

	[TestMethod]
	public async Task Skip_leaves_a_file_that_exists_alone_without_sending_its_content_and_that_is_no_failure()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/dest/a.txt", 3);
		using TempDirectory local = new("filenq-folder-up");
		_ = Write(local.Path, "a.txt", new string('x', 4000));
		_ = Write(local.Path, "b.txt", "and this");

		RemoteFolderTransferResult result = await remote.UploadFolderAsync(local.Path, "/dest", Quick(RemoteExistingFilePolicy.Skip), null, Token);

		Assert.AreEqual(1, result.FilesTransferred);
		Assert.AreEqual(0, result.FailuresTotal);
		Assert.AreEqual(new RemoteSkippedEntry(Path.Combine(local.Path, "a.txt"), RemoteSkipReason.ExistingFile), Assert.ContainsSingle(result.Skipped));
		Assert.AreEqual("and this".Length, remote.BytesReceived, "the content of a file that is left alone was not sent");
		CollectionAssert.AreEqual(FakeRemoteSession.Pattern("/dest/a.txt", 3), remote.ContentOf("/dest/a.txt"));
	}

	[TestMethod]
	public async Task Overwrite_replaces_a_file_that_exists()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/dest/a.txt", 3);
		using TempDirectory local = new("filenq-folder-up");
		_ = Write(local.Path, "a.txt", "from here");

		RemoteFolderTransferResult result = await remote.UploadFolderAsync(local.Path, "/dest", Quick(RemoteExistingFilePolicy.Overwrite), null, Token);

		Assert.AreEqual(1, result.FilesTransferred);
		CollectionAssert.AreEqual("from here"u8.ToArray(), remote.ContentOf("/dest/a.txt"));
	}

	[TestMethod]
	[DataRow(RemoteExistingFilePolicy.Fail)]
	[DataRow(RemoteExistingFilePolicy.Skip)]
	[DataRow(RemoteExistingFilePolicy.Overwrite)]
	public async Task A_file_where_a_folder_should_go_and_a_folder_where_a_file_should_go_fail_those_entries_whatever_the_policy(RemoteExistingFilePolicy policy)
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddDirectory("/dest/f").AddFile("/dest/d", 3);
		using TempDirectory local = new("filenq-folder-up");
		_ = Write(local.Path, "ok.txt", "fine");
		_ = Write(local.Path, "f", "a file here, a folder there");
		_ = Write(local.Path, Path.Combine("d", "inner.txt"), "a folder here, a file there");

		RemoteFolderTransferResult result = await remote.UploadFolderAsync(local.Path, "/dest", Quick(policy), null, Token);

		Assert.AreEqual(1, result.FilesTransferred);
		CollectionAssert.AreEqual(new[] { Path.Combine(local.Path, "d"), Path.Combine(local.Path, "f") }, NamesOf(result.Failures, static f => f.Path));
		Assert.IsTrue(result.Failures.All(static f => f.Error is RemoteFileException { Reason: RemoteFailureReason.AlreadyExists }));
		Assert.IsTrue(remote.IsFolder("/dest/f"), "the folder was not replaced by a file");
		Assert.IsNull(remote.ContentOf("/dest/d/inner.txt"));
	}

	[TestMethod]
	public async Task Links_are_left_out_and_never_followed()
	{
		FakeRemoteSession remote = new();
		using TempDirectory local = new("filenq-folder-up");
		using TempDirectory outside = new("filenq-outside");
		_ = Write(local.Path, "real.txt", "x");
		_ = Write(outside.Path, "secret.txt", "not for the server");
		FolderTree.CreateFolderLink(Path.Combine(local.Path, "folderlink"), outside.Path);
		FolderTree.CreateFileLink(Path.Combine(local.Path, "filelink"), Path.Combine(outside.Path, "secret.txt"));

		RemoteFolderTransferResult result = await remote.UploadFolderAsync(local.Path, "/dest", null, null, Token);

		Assert.AreEqual(1, result.FilesTransferred);
		Assert.AreEqual(2, result.SkippedTotal);
		Assert.IsTrue(result.Skipped.All(static s => s.Reason is RemoteSkipReason.SymbolicLink));
		Assert.IsFalse(remote.Exists("/dest/folderlink"));
		Assert.IsFalse(remote.Exists("/dest/filelink"));
		Assert.IsFalse(remote.Exists("/dest/secret.txt"));
	}

	[TestMethod]
	public async Task A_cancelled_upload_leaves_whole_files_and_the_next_call_goes_on_with_the_rest()
	{
		FakeRemoteSession remote = new();
		using TempDirectory local = new("filenq-folder-up");
		await File.WriteAllBytesAsync(Path.Combine(local.Path, "a.txt"), FakeRemoteSession.Pattern("a.txt", 100), Token);
		await File.WriteAllBytesAsync(Path.Combine(local.Path, "b.bin"), FakeRemoteSession.Pattern("b.bin", 5000), Token);
		await File.WriteAllBytesAsync(Path.Combine(local.Path, "c.txt"), FakeRemoteSession.Pattern("c.txt", 100), Token);
		using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
		remote.OnBlock = (path, bytes) =>
		{
			if (path is "/dest/b.bin" && bytes >= 2048)
				stop.Cancel();
		};

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => remote.UploadFolderAsync(local.Path, "/dest", null, null, stop.Token));

		Assert.IsNotNull(remote.ContentOf("/dest/a.txt"), "the file before the cancel is whole");
		Assert.IsFalse(remote.Exists("/dest/b.bin"), "a file that was cut short has not got its name");
		Assert.IsFalse(remote.Exists("/dest/c.txt"), "nothing was started after the cancel");

		remote.OnBlock = null;
		RemoteFolderTransferResult rest = await remote.UploadFolderAsync(local.Path, "/dest", Quick(RemoteExistingFilePolicy.Skip), null, Token);

		Assert.AreEqual(2, rest.FilesTransferred, "b.bin and c.txt");
		Assert.AreEqual(1, rest.SkippedTotal, "a.txt was there");
		CollectionAssert.AreEqual(FakeRemoteSession.Pattern("b.bin", 5000), remote.ContentOf("/dest/b.bin"));
	}

	[TestMethod]
	public async Task A_folder_or_a_file_that_the_server_refuses_is_recorded_and_the_rest_goes_on()
	{
		FakeRemoteSession remote = new();
		remote.Script = (operation, path) =>
		{
			if (operation is "mkdir" && path is "/dest/locked")
				throw new RemoteFileException(RemoteFailureReason.PermissionDenied, "Refused.", path);

			if (operation is "upload" && path is "/dest/b.txt")
				throw new RemoteFileException(RemoteFailureReason.PermissionDenied, "Refused.", path);
		};
		using TempDirectory local = new("filenq-folder-up");
		_ = Write(local.Path, "a.txt", "a");
		_ = Write(local.Path, "b.txt", "b");
		_ = Write(local.Path, Path.Combine("locked", "x.txt"), "x");
		_ = Write(local.Path, "z.txt", "z");

		RemoteFolderTransferResult result = await remote.UploadFolderAsync(local.Path, "/dest", null, null, Token);

		Assert.AreEqual(2, result.FilesTransferred, "a.txt and z.txt");
		CollectionAssert.AreEqual(new[] { Path.Combine(local.Path, "b.txt"), Path.Combine(local.Path, "locked") }, NamesOf(result.Failures, static f => f.Path));
		Assert.IsTrue(result.Failures.All(static f => f.Error is RemoteFileException { Reason: RemoteFailureReason.PermissionDenied }));
		Assert.IsFalse(remote.Exists("/dest/locked/x.txt"), "a folder that could not be made is not entered");
	}

	[TestMethod]
	public async Task An_error_of_the_local_file_is_recorded_and_the_rest_goes_on()
	{
		FakeRemoteSession remote = new();
		remote.Script = (operation, path) =>
		{
			if (operation is "upload" && path is "/dest/b.txt")
				throw new IOException("The file changed while it was read.");
		};
		using TempDirectory local = new("filenq-folder-up");
		_ = Write(local.Path, "a.txt", "a");
		_ = Write(local.Path, "b.txt", "b");
		_ = Write(local.Path, "c.txt", "c");

		RemoteFolderTransferResult result = await remote.UploadFolderAsync(local.Path, "/dest", null, null, Token);

		Assert.AreEqual(2, result.FilesTransferred);
		Assert.IsInstanceOfType<IOException>(Assert.ContainsSingle(result.Failures).Error);
	}

	[TestMethod]
	[DataRow(RemoteFailureReason.ConnectionLost)]
	[DataRow(RemoteFailureReason.OperationTimedOut)]
	[DataRow(RemoteFailureReason.ServiceUnavailable)]
	[DataRow(RemoteFailureReason.InsufficientStorage)]
	public async Task A_failure_that_everything_after_it_would_share_ends_the_transfer_with_an_exception_even_when_failures_are_collected(RemoteFailureReason reason)
	{
		FakeRemoteSession remote = new();
		remote.Script = (operation, path) =>
		{
			if (operation is "upload" && path is "/dest/b.txt")
				throw new RemoteFileException(RemoteFailureReason.PermissionDenied, "Refused.", path);

			if (operation is "upload" && path is "/dest/c.txt")
				throw new RemoteFileException(reason, "Ended.", path);
		};
		using TempDirectory local = new("filenq-folder-up");

		foreach (string name in new[] { "a.txt", "b.txt", "c.txt", "d.txt" })
			_ = Write(local.Path, name, name);

		RemoteFileException failure = await Assert.ThrowsAsync<RemoteFileException>(() => remote.UploadFolderAsync(local.Path, "/dest", Quick(), null, Token));

		Assert.AreEqual(reason, failure.Reason);
		Assert.DoesNotContain("upload /dest/d.txt", remote.Calls, "nothing is sent after the failure");
	}

	[TestMethod]
	public async Task A_lost_connection_while_a_folder_is_made_ends_the_transfer_and_is_not_one_failed_entry()
	{
		FakeRemoteSession remote = new();
		remote.Script = (operation, path) =>
		{
			if (operation is "mkdir" && path is "/dest/sub")
				throw new RemoteFileException(RemoteFailureReason.ConnectionLost, "Gone.", path);
		};
		using TempDirectory local = new("filenq-folder-up");
		_ = Write(local.Path, Path.Combine("sub", "x.txt"), "x");
		_ = Write(local.Path, "z.txt", "z");

		RemoteFileException failure = await Assert.ThrowsAsync<RemoteFileException>(() => remote.UploadFolderAsync(local.Path, "/dest", Quick(), null, Token));

		Assert.AreEqual(RemoteFailureReason.ConnectionLost, failure.Reason);
		Assert.DoesNotContain("upload /dest/z.txt", remote.Calls);
	}

	[TestMethod]
	public async Task StopOnError_stops_at_the_first_file_that_fails_and_leaves_the_rest()
	{
		FakeRemoteSession remote = new();
		remote.Script = (operation, path) =>
		{
			if (operation is "upload" && path is "/dest/b.txt")
				throw new RemoteFileException(RemoteFailureReason.PermissionDenied, "Refused.", path);
		};
		using TempDirectory local = new("filenq-folder-up");

		foreach (string name in new[] { "a.txt", "b.txt", "c.txt" })
			_ = Write(local.Path, name, name);

		RemoteFileException failure = await Assert.ThrowsAsync<RemoteFileException>(() => remote.UploadFolderAsync(local.Path, "/dest", Quick(stopOnError: true), null, Token));

		Assert.AreEqual(RemoteFailureReason.PermissionDenied, failure.Reason);
		Assert.IsTrue(remote.Exists("/dest/a.txt"));
		Assert.IsFalse(remote.Exists("/dest/c.txt"));
	}

	[TestMethod]
	public async Task The_lists_of_a_result_keep_the_first_thousand_entries_and_the_totals_count_all()
	{
		FakeRemoteSession remote = new();
		using TempDirectory local = new("filenq-folder-up");

		for (int i = 0; i < 1100; i++)
		{
			string name = $"f{i:D4}.txt";
			_ = remote.AddFile("/dest/" + name, 1);
			await File.WriteAllTextAsync(Path.Combine(local.Path, name), "x", Token);
		}

		RemoteFolderTransferResult skipped = await remote.UploadFolderAsync(local.Path, "/dest", Quick(RemoteExistingFilePolicy.Skip), null, Token);
		RemoteFolderTransferResult failed = await remote.UploadFolderAsync(local.Path, "/dest", Quick(), null, Token);

		Assert.AreEqual(1100, skipped.SkippedTotal);
		Assert.HasCount(1000, skipped.Skipped);
		Assert.AreEqual(Path.Combine(local.Path, "f0999.txt"), skipped.Skipped[999].Path);
		Assert.AreEqual(1100, failed.FailuresTotal);
		Assert.HasCount(1000, failed.Failures);
	}

	[TestMethod]
	public async Task Skip_does_not_pass_over_a_file_that_the_server_said_was_there_when_nothing_is_there_after_all()
	{
		FakeRemoteSession remote = new();
		remote.Script = (operation, path) =>
		{
			if (operation is "upload" && path is "/dest/b.txt")
				throw new RemoteFileException(RemoteFailureReason.AlreadyExists, "Said to exist.", path);
		};
		using TempDirectory local = new("filenq-folder-up");
		_ = Write(local.Path, "a.txt", "a");
		_ = Write(local.Path, "b.txt", "b");

		RemoteFolderTransferResult result = await remote.UploadFolderAsync(local.Path, "/dest", Quick(RemoteExistingFilePolicy.Skip), null, Token);

		Assert.AreEqual(1, result.FilesTransferred);
		Assert.AreEqual(0, result.SkippedTotal, "a refusal that does not hold is no file that exists, so there is nothing to leave alone");
		RemoteTransferFailure failure = Assert.ContainsSingle(result.Failures);
		Assert.AreEqual(Path.Combine(local.Path, "b.txt"), failure.Path);
		Assert.IsTrue(failure.Error is RemoteFileException { Reason: RemoteFailureReason.AlreadyExists });
		Assert.IsFalse(result.Succeeded);
	}

	[TestMethod]
	public async Task A_local_name_that_the_server_cannot_have_fails_its_entry_and_a_name_of_the_longest_length_goes()
	{
		FakeRemoteSession remote = new() { MaxNameBytes = 10 };
		using TempDirectory local = new("filenq-folder-up");
		_ = Write(local.Path, "ten-bytes!", "fits");
		_ = Write(local.Path, "eleven-byte", "does not fit");
		_ = Write(local.Path, "日本語", "nine bytes of UTF-8");
		_ = Write(local.Path, "日本語日", "twelve bytes of UTF-8");

		RemoteFolderTransferResult result = await remote.UploadFolderAsync(local.Path, "/dest", null, null, Token);

		Assert.AreEqual(2, result.FilesTransferred);
		CollectionAssert.AreEqual(new[] { Path.Combine(local.Path, "eleven-byte"), Path.Combine(local.Path, "日本語日") }, NamesOf(result.Failures, static f => f.Path));
		Assert.IsTrue(result.Failures.All(static f => f.Error is RemoteFileException { Reason: RemoteFailureReason.Unsupported }));
		Assert.IsTrue(remote.Exists("/dest/ten-bytes!"));
		Assert.IsTrue(remote.Exists("/dest/日本語"));
	}

	[TestMethod]
	public async Task A_session_that_is_closed_during_the_transfer_ends_it_with_an_exception()
	{
		FakeRemoteSession remote = new();
		remote.Script = (operation, path) =>
		{
			if (operation is "upload" && path is "/dest/b.txt")
				remote.State = RemoteSessionState.Closed;
		};
		using TempDirectory local = new("filenq-folder-up");

		foreach (string name in new[] { "a.txt", "b.txt", "c.txt" })
			_ = Write(local.Path, name, name);

		_ = await Assert.ThrowsAsync<ObjectDisposedException>(() => remote.UploadFolderAsync(local.Path, "/dest", Quick(), null, Token));
	}

	[TestMethod]
	public async Task A_cancel_in_a_long_run_of_entries_that_are_left_out_ends_the_transfer_at_once()
	{
		FakeRemoteSession remote = new();
		using TempDirectory local = new("filenq-folder-up");
		using TempDirectory outside = new("filenq-outside");

		for (int i = 0; i < 300; i++)
			FolderTree.CreateFolderLink(Path.Combine(local.Path, $"link{i:D3}"), outside.Path);

		using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
		RecordedProgress progress = new(static r => r.FilesSkipped >= 5, stop);

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => remote.UploadFolderAsync(local.Path, "/dest", Quick(), progress, stop.Token));

		Assert.IsLessThan(100, progress.Reports[^1].FilesSkipped, "the transfer went on through the entries after the cancel");
	}

	[TestMethod]
	public async Task A_local_folder_that_cannot_be_listed_fails_its_entry_and_the_rest_goes_on()
	{
		if (OperatingSystem.IsWindows())
			Assert.Inconclusive("The test takes the right to list away with the permission bits of a Unix file system.");

		FakeRemoteSession remote = new();
		using TempDirectory local = new("filenq-folder-up");
		_ = Write(local.Path, Path.Combine("sealed", "x.txt"), "x");
		_ = Write(local.Path, "ok.txt", "ok");
		string sealedFolder = Path.Combine(local.Path, "sealed");
		File.SetUnixFileMode(sealedFolder, UnixFileMode.None);

		try
		{
			if (CanList(sealedFolder))
				Assert.Inconclusive("The folder can be listed in spite of its permissions (the tests run as a user who may do everything).");

			RemoteFolderTransferResult result = await remote.UploadFolderAsync(local.Path, "/dest", null, null, Token);

			Assert.AreEqual(1, result.FilesTransferred);
			RemoteTransferFailure failure = Assert.ContainsSingle(result.Failures);
			Assert.AreEqual(sealedFolder, failure.Path);
			Assert.IsInstanceOfType<UnauthorizedAccessException>(failure.Error);
		}
		finally
		{
			File.SetUnixFileMode(sealedFolder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}

		static bool CanList(string folder)
		{
			try
			{
				_ = Directory.EnumerateFileSystemEntries(folder).Any();

				return true;
			}
			catch (UnauthorizedAccessException)
			{
				return false;
			}
		}
	}

	[TestMethod]
	public async Task Progress_is_one_story_for_the_whole_folder_and_only_goes_forward()
	{
		FakeRemoteSession remote = new();
		using TempDirectory local = new("filenq-folder-up");
		FolderTree.CreateLocal(local.Combine("src"));
		RecordedProgress progress = new();

		RemoteFolderTransferResult result = await remote.UploadFolderAsync(local.Combine("src"), "/dest", Quick(), progress, Token);

		IReadOnlyList<RemoteFolderTransferProgress> reports = progress.Reports;
		Assert.IsGreaterThan(FolderTree.FileCount, reports.Count, "the blocks of the large file are reported");

		for (int i = 1; i < reports.Count; i++)
		{
			Assert.IsGreaterThanOrEqualTo(reports[i - 1].BytesTransferred, reports[i].BytesTransferred, $"bytes went back at report {i}");
			Assert.IsGreaterThanOrEqualTo(reports[i - 1].FilesCompleted, reports[i].FilesCompleted, $"completed files went back at report {i}");
		}

		RemoteFolderTransferProgress last = reports[^1];
		Assert.AreEqual(result.FilesTransferred, last.FilesCompleted);
		Assert.AreEqual(result.FoldersCreated, last.FoldersCreated);
		Assert.AreEqual(result.BytesTransferred, last.BytesTransferred);
		Assert.IsNull(last.CurrentFile);
		Assert.IsTrue(reports.Any(static r => r.CurrentFile is { } file && file.EndsWith("big.bin", StringComparison.Ordinal) && r.BytesTransferred > 0), "the large file was reported while it moved, with the name at the source");
	}

	[TestMethod]
	public async Task Folders_nested_deeper_than_the_limit_are_not_entered_and_fail_as_entries()
	{
		FakeRemoteSession remote = new();
		using TempDirectory local = new("filenq-folder-up");
		_ = Write(local.Path, Path.Combine("l1", "a.txt"), "a");
		_ = Write(local.Path, Path.Combine("l1", "l2", "b.txt"), "b");
		_ = Write(local.Path, Path.Combine("l1", "l2", "l3", "c.txt"), "c");

		RemoteFolderTransferResult result = await remote.UploadFolderAsync(local.Path, "/dest", new RemoteFolderTransferOptions { MaxDepth = 2 }, null, Token);

		Assert.AreEqual(2, result.FilesTransferred);
		RemoteTransferFailure failure = Assert.ContainsSingle(result.Failures);
		Assert.AreEqual(Path.Combine(local.Path, "l1", "l2", "l3"), failure.Path);
		Assert.IsTrue(failure.Error is RemoteFileException { Reason: RemoteFailureReason.FolderTooLarge });
		Assert.IsFalse(remote.Exists("/dest/l1/l2/l3"));
	}

	[TestMethod]
	public async Task A_tree_with_more_folders_than_the_limit_ends_the_transfer_with_an_exception()
	{
		FakeRemoteSession remote = new();
		using TempDirectory local = new("filenq-folder-up");

		foreach (string name in new[] { "a", "b", "c", "d" })
			_ = Write(local.Path, Path.Combine(name, "x.txt"), name);

		RemoteFileException failure = await Assert.ThrowsAsync<RemoteFileException>(() => remote.UploadFolderAsync(local.Path, "/dest", new RemoteFolderTransferOptions { MaxFolders = 3 }, null, Token));

		Assert.AreEqual(RemoteFailureReason.FolderTooLarge, failure.Reason);
	}

	[TestMethod]
	public async Task A_local_folder_that_does_not_exist_or_a_file_where_the_remote_folder_should_be_is_an_error_before_anything_is_created()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/a-file", 3);
		using TempDirectory local = new("filenq-folder-up");
		_ = Write(local.Path, "x.txt", "x");

		_ = await Assert.ThrowsAsync<DirectoryNotFoundException>(() => remote.UploadFolderAsync(local.Combine("nothing"), "/dest", null, null, Token));
		RemoteFileException failure = await Assert.ThrowsAsync<RemoteFileException>(() => remote.UploadFolderAsync(local.Path, "/a-file", null, null, Token));

		Assert.AreEqual(RemoteFailureReason.AlreadyExists, failure.Reason);
		Assert.IsFalse(remote.Exists("/dest"));
		Assert.DoesNotContain("upload /a-file/x.txt", remote.Calls);
	}

	[TestMethod]
	public async Task Bad_arguments_are_refused_before_anything_happens()
	{
		FakeRemoteSession remote = new();
		using TempDirectory local = new("filenq-folder-up");
		_ = Write(local.Path, "x.txt", "x");

		_ = await Assert.ThrowsAsync<ArgumentNullException>(() => RemoteFolderTransfer.UploadFolderAsync(null!, local.Path, "/dest", null, null, Token));
		_ = await Assert.ThrowsAsync<ArgumentException>(() => remote.UploadFolderAsync(" ", "/dest", null, null, Token));
		_ = await Assert.ThrowsAsync<ArgumentException>(() => remote.UploadFolderAsync(local.Path, string.Empty, null, null, Token));
		_ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => remote.UploadFolderAsync(local.Path, "/dest", new RemoteFolderTransferOptions { MaxDepth = 0 }, null, Token));
		_ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => remote.UploadFolderAsync(local.Path, "/dest", new RemoteFolderTransferOptions { ExistingFiles = (RemoteExistingFilePolicy)99 }, null, Token));

		using CancellationTokenSource stop = new();
		await stop.CancelAsync();
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => remote.UploadFolderAsync(local.Path, "/dest", null, null, stop.Token));

		Assert.IsEmpty(remote.Calls, "the server was asked although the arguments were wrong or the call was cancelled");
	}

	[TestMethod]
	public async Task Names_with_spaces_and_odd_characters_arrive_as_they_are()
	{
		FakeRemoteSession remote = new();
		using TempDirectory local = new("filenq-folder-up");
		string[] names = ["with space.txt", " leading.txt", "quote'single.txt", "ünïcode-日本語.txt", "semi;colon.txt", "percent%20.txt", "hash#.txt"];

		foreach (string name in names)
			_ = Write(local.Path, name, name);

		RemoteFolderTransferResult result = await remote.UploadFolderAsync(local.Path, "/dest", null, null, Token);

		Assert.AreEqual(names.Length, result.FilesTransferred);

		foreach (string name in names)
			CollectionAssert.AreEqual(System.Text.Encoding.UTF8.GetBytes(name), remote.ContentOf("/dest/" + name), name);
	}

	[TestMethod]
	public async Task The_modification_time_is_kept_unless_asked_not_to()
	{
		DateTime modified = new(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);
		using TempDirectory local = new("filenq-folder-up");
		string file = Write(local.Path, "a.txt", "x");
		File.SetLastWriteTimeUtc(file, modified);
		FakeRemoteSession remote = new();

		_ = await remote.UploadFolderAsync(local.Path, "/kept", null, null, Token);
		_ = await remote.UploadFolderAsync(local.Path, "/not-kept", new RemoteFolderTransferOptions { PreserveModifiedTime = false }, null, Token);

		Assert.AreEqual(modified, remote.ModifiedOf("/kept/a.txt")?.UtcDateTime);
		Assert.IsGreaterThan(modified.AddYears(1), remote.ModifiedOf("/not-kept/a.txt")!.Value.UtcDateTime);
	}

	[TestMethod]
	public async Task A_trailing_slash_on_the_remote_folder_changes_nothing()
	{
		FakeRemoteSession remote = new();
		using TempDirectory local = new("filenq-folder-up");
		_ = Write(local.Path, "a.txt", "x");

		RemoteFolderTransferResult result = await remote.UploadFolderAsync(local.Path, "/dest/", null, null, Token);

		Assert.AreEqual(1, result.FilesTransferred);
		Assert.Contains("upload /dest/a.txt", remote.Calls, "the file was put in the folder with one separator");
	}
}
