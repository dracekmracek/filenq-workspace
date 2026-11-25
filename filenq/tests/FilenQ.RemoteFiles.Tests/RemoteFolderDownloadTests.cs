// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.TestSupport;

namespace FilenQ.RemoteFiles.Tests;

/// <summary>
/// The download of a folder: what the engine does with a tree, with entries that cannot be transferred and with a server that fails, against a server in memory that makes every one of those
/// failures happen exactly where the test wants it. The tests of a real server of each protocol are in <see cref="RemoteFolderTransferContractTests"/>.
/// </summary>
[TestClass]
public sealed class RemoteFolderDownloadTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	private static RemoteFolderTransferOptions Quick(RemoteExistingFilePolicy policy = RemoteExistingFilePolicy.Fail, bool stopOnError = false)
		=> new() { ExistingFiles = policy, StopOnError = stopOnError, ProgressInterval = TimeSpan.Zero };

	private static string[] NamesOf<T>(IEnumerable<T> items, Func<T, string> path)
		=> [.. items.Select(path).Order(StringComparer.Ordinal)];

	[TestMethod]
	public async Task A_folder_arrives_with_its_whole_tree_and_the_result_counts_what_happened()
	{
		FakeRemoteSession remote = FolderTree.CreateRemote();
		using TempDirectory local = new("filenq-folder-down");
		string destination = local.Combine("dest");

		RemoteFolderTransferResult result = await remote.DownloadFolderAsync("/src", destination, null, null, Token);

		Assert.AreEqual(FolderTree.FileCount, result.FilesTransferred);
		Assert.AreEqual(FolderTree.FolderCount + 1, result.FoldersCreated, "the destination itself counts, because it was made");
		Assert.AreEqual(FolderTree.Bytes, result.BytesTransferred);
		Assert.AreEqual(0, result.SkippedTotal);
		Assert.AreEqual(0, result.FailuresTotal);
		Assert.IsTrue(result.Succeeded);
		FolderTree.AssertLocalTreeIs(destination);
	}

	[TestMethod]
	public async Task A_destination_that_exists_is_merged_with_and_what_else_is_in_it_stays()
	{
		FakeRemoteSession remote = FolderTree.CreateRemote();
		using TempDirectory local = new("filenq-folder-down");
		string destination = local.Combine("dest");
		_ = Directory.CreateDirectory(Path.Combine(destination, "deep"));
		await File.WriteAllTextAsync(Path.Combine(destination, "keep.txt"), "mine", Token);
		await File.WriteAllTextAsync(Path.Combine(destination, "deep", "also.txt"), "mine too", Token);

		RemoteFolderTransferResult result = await remote.DownloadFolderAsync("/src", destination, null, null, Token);

		Assert.AreEqual(FolderTree.FileCount, result.FilesTransferred);
		Assert.AreEqual(FolderTree.FolderCount - 1, result.FoldersCreated, "the destination and deep were there; the others were made");
		Assert.AreEqual("mine", await File.ReadAllTextAsync(Path.Combine(destination, "keep.txt"), Token));
		Assert.AreEqual("mine too", await File.ReadAllTextAsync(Path.Combine(destination, "deep", "also.txt"), Token));
		FolderTree.AssertLocalTreeIs(destination);
	}

	[TestMethod]
	public async Task By_default_a_file_that_exists_is_a_failure_and_is_not_replaced_and_the_rest_goes_on()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/src/a.txt", 10).AddFile("/src/b.txt", 20);
		using TempDirectory local = new("filenq-folder-down");
		string existing = Path.Combine(local.Path, "a.txt");
		await File.WriteAllTextAsync(existing, "mine", Token);

		RemoteFolderTransferResult result = await remote.DownloadFolderAsync("/src", local.Path, null, null, Token);

		Assert.AreEqual(1, result.FilesTransferred);
		Assert.AreEqual(1, result.FailuresTotal);
		RemoteTransferFailure failure = Assert.ContainsSingle(result.Failures);
		Assert.AreEqual("/src/a.txt", failure.Path);
		Assert.IsInstanceOfType<IOException>(failure.Error);
		Assert.AreEqual("mine", await File.ReadAllTextAsync(existing, Token));
		Assert.IsTrue(File.Exists(Path.Combine(local.Path, "b.txt")));
		Assert.IsFalse(result.Succeeded);
	}

	[TestMethod]
	public async Task Skip_leaves_a_file_that_exists_alone_and_says_so_and_that_is_no_failure()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/src/a.txt", 10).AddFile("/src/b.txt", 20);
		using TempDirectory local = new("filenq-folder-down");
		string existing = Path.Combine(local.Path, "a.txt");
		await File.WriteAllTextAsync(existing, "mine", Token);

		RemoteFolderTransferResult result = await remote.DownloadFolderAsync("/src", local.Path, Quick(RemoteExistingFilePolicy.Skip), null, Token);

		Assert.AreEqual(1, result.FilesTransferred);
		Assert.AreEqual(0, result.FailuresTotal);
		Assert.AreEqual(1, result.SkippedTotal);
		Assert.AreEqual(new RemoteSkippedEntry("/src/a.txt", RemoteSkipReason.ExistingFile), Assert.ContainsSingle(result.Skipped));
		Assert.AreEqual("mine", await File.ReadAllTextAsync(existing, Token));
		Assert.IsTrue(result.Succeeded);
		Assert.DoesNotContain("download /src/a.txt", remote.Calls, "a file that is left alone is not asked for");
	}

	[TestMethod]
	public async Task A_name_that_the_session_does_not_take_fails_its_entry_though_the_local_file_system_could_have_it()
	{
		// The rule of this session is stricter than the one of the computer: its names are at most ten bytes long. What a server lists is not trusted, whoever the server is.
		FakeRemoteSession remote = new FakeRemoteSession { MaxNameBytes = 10 }.AddFile("/src/ten-bytes!", 3).AddFile("/src/eleven-byte", 4);
		using TempDirectory local = new("filenq-folder-down");

		RemoteFolderTransferResult result = await remote.DownloadFolderAsync("/src", local.Path, Quick(), null, Token);

		Assert.AreEqual(1, result.FilesTransferred);
		RemoteTransferFailure failure = Assert.ContainsSingle(result.Failures);
		Assert.AreEqual("/src/eleven-byte", failure.Path);
		Assert.IsInstanceOfType<RemoteFileException>(failure.Error);
		Assert.IsTrue(File.Exists(Path.Combine(local.Path, "ten-bytes!")));
		Assert.IsFalse(File.Exists(Path.Combine(local.Path, "eleven-byte")));
		Assert.DoesNotContain("download /src/eleven-byte", remote.Calls, "a name that is refused is not asked for");
	}

	[TestMethod]
	public async Task Overwrite_replaces_a_file_that_exists()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/src/a.txt", 10);
		using TempDirectory local = new("filenq-folder-down");
		string existing = Path.Combine(local.Path, "a.txt");
		await File.WriteAllTextAsync(existing, "mine, and longer than the new file", Token);

		RemoteFolderTransferResult result = await remote.DownloadFolderAsync("/src", local.Path, Quick(RemoteExistingFilePolicy.Overwrite), null, Token);

		Assert.AreEqual(1, result.FilesTransferred);
		CollectionAssert.AreEqual(FakeRemoteSession.Pattern("/src/a.txt", 10), await File.ReadAllBytesAsync(existing, Token));
	}

	[TestMethod]
	public async Task A_folder_where_a_file_should_go_and_a_file_where_a_folder_should_go_fail_those_entries_only()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/src/ok.txt", 5).AddFile("/src/f", 5).AddFile("/src/d/inner.txt", 5);
		using TempDirectory local = new("filenq-folder-down");
		_ = Directory.CreateDirectory(Path.Combine(local.Path, "f"));
		await File.WriteAllTextAsync(Path.Combine(local.Path, "d"), "a file", Token);

		RemoteFolderTransferResult result = await remote.DownloadFolderAsync("/src", local.Path, null, null, Token);

		Assert.AreEqual(1, result.FilesTransferred);
		CollectionAssert.AreEqual(new[] { "/src/d", "/src/f" }, NamesOf(result.Failures, static f => f.Path));
		Assert.IsTrue(result.Failures.All(static f => f.Error is IOException));
		Assert.AreEqual("a file", await File.ReadAllTextAsync(Path.Combine(local.Path, "d"), Token));
		Assert.IsTrue(Directory.Exists(Path.Combine(local.Path, "f")));
		Assert.DoesNotContain("list /src/d", remote.Calls, "a folder that could not be made is not entered");
	}

	[TestMethod]
	public async Task StopOnError_also_stops_at_a_failure_that_the_plan_finds()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/src/a-folder/inner.txt", 5).AddFile("/src/b.txt", 5);
		using TempDirectory local = new("filenq-folder-down");
		await File.WriteAllTextAsync(Path.Combine(local.Path, "a-folder"), "a file", Token);

		_ = await Assert.ThrowsAsync<IOException>(() => remote.DownloadFolderAsync("/src", local.Path, Quick(stopOnError: true), null, Token));

		Assert.DoesNotContain("download /src/b.txt", remote.Calls, "the entry after the failure was not transferred");
		Assert.IsFalse(File.Exists(Path.Combine(local.Path, "b.txt")));
	}

	[TestMethod]
	public async Task StopOnError_stops_at_the_first_file_that_fails_and_throws_its_exception()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/src/a.txt", 5).AddFile("/src/b.txt", 5).AddFile("/src/c.txt", 5);
		remote.Script = (operation, path) =>
		{
			if (operation is "download" && path is "/src/b.txt")
				throw new RemoteFileException(RemoteFailureReason.PermissionDenied, "Refused.", path);
		};
		using TempDirectory local = new("filenq-folder-down");

		RemoteFileException failure = await Assert.ThrowsAsync<RemoteFileException>(() => remote.DownloadFolderAsync("/src", local.Path, Quick(stopOnError: true), null, Token));

		Assert.AreEqual(RemoteFailureReason.PermissionDenied, failure.Reason);
		Assert.IsTrue(File.Exists(Path.Combine(local.Path, "a.txt")), "what came before stays");
		Assert.IsFalse(File.Exists(Path.Combine(local.Path, "c.txt")), "nothing is transferred after the failure");
	}

	[TestMethod]
	public async Task A_file_or_a_folder_that_cannot_be_read_is_recorded_and_the_rest_goes_on()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/src/a.txt", 5).AddFile("/src/b.txt", 5).AddFile("/src/locked/x.txt", 5).AddFile("/src/z.txt", 5);
		remote.Script = (operation, path) =>
		{
			if (operation is "download" && path is "/src/b.txt")
				throw new RemoteFileException(RemoteFailureReason.PermissionDenied, "Refused.", path);

			if (operation is "list" && path is "/src/locked")
				throw new RemoteFileException(RemoteFailureReason.PermissionDenied, "Refused.", path);
		};
		using TempDirectory local = new("filenq-folder-down");

		RemoteFolderTransferResult result = await remote.DownloadFolderAsync("/src", local.Path, null, null, Token);

		Assert.AreEqual(2, result.FilesTransferred, "a.txt and z.txt");
		Assert.AreEqual(2, result.FailuresTotal);
		CollectionAssert.AreEqual(new[] { "/src/b.txt", "/src/locked" }, NamesOf(result.Failures, static f => f.Path));
		Assert.IsTrue(result.Failures.All(static f => f.Error is RemoteFileException { Reason: RemoteFailureReason.PermissionDenied }));
	}

	[TestMethod]
	public async Task A_folder_that_vanishes_between_the_listing_of_its_parent_and_its_own_is_one_failed_entry_and_the_rest_goes_on()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/src/gone/x.txt", 5).AddFile("/src/ok.txt", 5);
		remote.Script = (operation, path) =>
		{
			if (operation is "list" && path is "/src/gone")
				throw new RemoteFileException(RemoteFailureReason.NotFound, "The folder is gone.", path);
		};
		using TempDirectory local = new("filenq-folder-down");

		RemoteFolderTransferResult result = await remote.DownloadFolderAsync("/src", local.Path, null, null, Token);

		RemoteTransferFailure failure = Assert.ContainsSingle(result.Failures);
		Assert.AreEqual("/src/gone", failure.Path);
		Assert.IsTrue(failure.Error is RemoteFileException { Reason: RemoteFailureReason.NotFound });
		Assert.AreEqual(1, result.FilesTransferred);
	}

	[TestMethod]
	public async Task A_folder_that_the_server_lists_as_too_large_is_one_failed_entry_and_the_rest_goes_on()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/src/big/x.txt", 5).AddFile("/src/ok.txt", 5);
		remote.Script = (operation, path) =>
		{
			if (operation is "list" && path is "/src/big")
				throw new RemoteFileException(RemoteFailureReason.FolderTooLarge, "Too many entries.", path);
		};
		using TempDirectory local = new("filenq-folder-down");

		RemoteFolderTransferResult result = await remote.DownloadFolderAsync("/src", local.Path, null, null, Token);

		Assert.IsTrue(Assert.ContainsSingle(result.Failures).Error is RemoteFileException { Reason: RemoteFailureReason.FolderTooLarge });
		Assert.AreEqual(1, result.FilesTransferred);
	}

	[TestMethod]
	public async Task The_lists_of_a_result_keep_the_first_thousand_entries_and_the_totals_count_all()
	{
		FakeRemoteSession remote = new();
		using TempDirectory local = new("filenq-folder-down");

		for (int i = 0; i < 1100; i++)
		{
			string name = $"f{i:D4}.txt";
			_ = remote.AddFile("/src/" + name, 1);
			await File.WriteAllTextAsync(Path.Combine(local.Path, name), "mine", Token);
		}

		RemoteFolderTransferResult skipped = await remote.DownloadFolderAsync("/src", local.Path, Quick(RemoteExistingFilePolicy.Skip), null, Token);
		RemoteFolderTransferResult failed = await remote.DownloadFolderAsync("/src", local.Path, Quick(), null, Token);

		Assert.AreEqual(1100, skipped.SkippedTotal);
		Assert.HasCount(1000, skipped.Skipped);
		Assert.AreEqual("/src/f0000.txt", skipped.Skipped[0].Path);
		Assert.AreEqual("/src/f0999.txt", skipped.Skipped[999].Path);
		Assert.AreEqual(1100, failed.FailuresTotal);
		Assert.HasCount(1000, failed.Failures);
		Assert.AreEqual("/src/f0999.txt", failed.Failures[999].Path);
	}

	[TestMethod]
	public async Task Links_and_special_files_are_left_out_and_never_followed()
	{
		FakeRemoteSession remote = new FakeRemoteSession()
			.AddFile("/src/real.txt", 5)
			.AddFile("/src/inner/x.txt", 5)
			.AddLink("/src/filelink", "/src/real.txt")
			.AddLink("/src/folderlink", "/src/inner")
			.AddSpecial("/src/pipe");
		using TempDirectory local = new("filenq-folder-down");

		RemoteFolderTransferResult result = await remote.DownloadFolderAsync("/src", local.Path, null, null, Token);

		Assert.AreEqual(2, result.FilesTransferred, "real.txt and inner/x.txt");
		Assert.AreEqual(3, result.SkippedTotal);
		CollectionAssert.AreEqual(
			new[] { "/src/filelink:SymbolicLink", "/src/folderlink:SymbolicLink", "/src/pipe:SpecialFile" },
			NamesOf(result.Skipped, static s => $"{s.Path}:{s.Reason}"));
		Assert.DoesNotContain("list /src/folderlink", remote.Calls, "a link to a folder is not entered");
		Assert.DoesNotContain("download /src/filelink", remote.Calls, "a link to a file is not downloaded");
		Assert.IsFalse(File.Exists(Path.Combine(local.Path, "filelink")));
		Assert.IsFalse(Directory.Exists(Path.Combine(local.Path, "folderlink")));
		Assert.IsFalse(File.Exists(Path.Combine(local.Path, "pipe")));
	}

	[TestMethod]
	public async Task A_link_as_the_folder_to_download_is_followed_because_the_caller_named_it()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/real/a.txt", 5).AddFile("/real/sub/b.txt", 5).AddLink("/alias", "/real");
		using TempDirectory local = new("filenq-folder-down");

		RemoteFolderTransferResult result = await remote.DownloadFolderAsync("/alias", local.Path, null, null, Token);

		Assert.AreEqual(2, result.FilesTransferred);
		Assert.AreEqual(0, result.SkippedTotal);
		Assert.IsTrue(File.Exists(Path.Combine(local.Path, "sub", "b.txt")));
	}

	[TestMethod]
	public async Task Nothing_is_written_through_a_local_link_to_a_folder()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/src/linked/x.txt", 5).AddFile("/src/ok.txt", 5);
		using TempDirectory local = new("filenq-folder-down");
		using TempDirectory outside = new("filenq-outside");
		FolderTree.CreateFolderLink(Path.Combine(local.Path, "linked"), outside.Path);

		RemoteFolderTransferResult result = await remote.DownloadFolderAsync("/src", local.Path, null, null, Token);

		Assert.AreEqual(1, result.FilesTransferred);
		RemoteTransferFailure failure = Assert.ContainsSingle(result.Failures);
		Assert.AreEqual("/src/linked", failure.Path);
		Assert.IsInstanceOfType<IOException>(failure.Error);
		Assert.IsEmpty(Directory.GetFileSystemEntries(outside.Path), "what the link points to was written to");
	}

	[TestMethod]
	public async Task Nothing_is_written_through_a_local_link_to_a_file_and_the_link_is_replaced_by_the_file()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/src/replaced.txt", 10).AddFile("/src/ok.txt", 5);
		using TempDirectory local = new("filenq-folder-down");
		using TempDirectory outside = new("filenq-outside");
		string target = Path.Combine(outside.Path, "target.txt");
		string link = Path.Combine(local.Path, "replaced.txt");
		await File.WriteAllTextAsync(target, "outside", Token);
		FolderTree.CreateFileLink(link, target);

		RemoteFolderTransferResult result = await remote.DownloadFolderAsync("/src", local.Path, Quick(RemoteExistingFilePolicy.Overwrite), null, Token);

		Assert.AreEqual(2, result.FilesTransferred, "ok.txt, and replaced.txt in place of the link");
		Assert.AreEqual(0, result.FailuresTotal);
		Assert.AreEqual("outside", await File.ReadAllTextAsync(target, Token), "the file behind the link was not written");
		Assert.IsNull(new FileInfo(link).LinkTarget, "the link itself was replaced by the file");
		Assert.AreEqual(10, new FileInfo(link).Length);
		CollectionAssert.AreEqual(new[] { "target.txt" }, Directory.GetFileSystemEntries(outside.Path).Select(Path.GetFileName).ToArray(), "nothing was added to the folder of the file behind the link");
	}

	[TestMethod]
	public async Task A_local_folder_that_cannot_be_written_fails_its_files_and_the_transfer_goes_on()
	{
		if (OperatingSystem.IsWindows())
			Assert.Inconclusive("The test takes the right to write away with the permission bits of a Unix file system.");

		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/src/a.txt", 10).AddFile("/src/b.txt", 20).AddFile("/src/sub/c.txt", 30);
		using TempDirectory local = new("filenq-folder-down");
		string destination = Path.Combine(local.Path, "dest");
		_ = Directory.CreateDirectory(destination);
		File.SetUnixFileMode(destination, UnixFileMode.UserRead | UnixFileMode.UserExecute);

		try
		{
			if (CanWriteTo(destination))
				Assert.Inconclusive("The folder can be written to in spite of its permissions (the tests run as a user who may do everything).");

			RemoteFolderTransferResult result = await remote.DownloadFolderAsync("/src", destination, null, null, Token);

			Assert.AreEqual(0, result.FilesTransferred);
			Assert.AreEqual(3, result.FailuresTotal, "a.txt, b.txt and the folder sub fail each by itself, and the transfer is not ended by the first");
			Assert.IsTrue(result.Failures.All(static failure => failure.Error is UnauthorizedAccessException), string.Join(" | ", result.Failures.Select(static failure => failure.Error.GetType().Name)));
			CollectionAssert.AreEqual(new[] { "/src/a.txt", "/src/b.txt", "/src/sub" }, result.Failures.Select(static failure => failure.Path).ToArray());
		}
		finally
		{
			File.SetUnixFileMode(destination, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}

		static bool CanWriteTo(string folder)
		{
			string probe = Path.Combine(folder, "probe.tmp");

			try
			{
				File.WriteAllText(probe, "x");
				File.Delete(probe);

				return true;
			}
			catch (UnauthorizedAccessException)
			{
				return false;
			}
		}
	}

	[TestMethod]
	public async Task A_cancelled_download_leaves_whole_files_and_the_next_call_goes_on_with_the_rest()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/src/a.txt", 100).AddFile("/src/b.bin", 5000).AddFile("/src/c.txt", 100);
		using TempDirectory local = new("filenq-folder-down");
		using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
		remote.OnBlock = (path, bytes) =>
		{
			if (path is "/src/b.bin" && bytes >= 2048)
				stop.Cancel();
		};

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => remote.DownloadFolderAsync("/src", local.Path, null, null, stop.Token));

		Assert.IsTrue(File.Exists(Path.Combine(local.Path, "a.txt")), "the file before the cancel is whole");
		Assert.IsFalse(File.Exists(Path.Combine(local.Path, "b.bin")), "a file that was cut short has not got its name");
		Assert.IsFalse(File.Exists(Path.Combine(local.Path, "c.txt")), "nothing was started after the cancel");

		remote.OnBlock = null;
		RemoteFolderTransferResult rest = await remote.DownloadFolderAsync("/src", local.Path, Quick(RemoteExistingFilePolicy.Skip), null, Token);

		Assert.AreEqual(2, rest.FilesTransferred, "b.bin and c.txt");
		Assert.AreEqual(1, rest.SkippedTotal, "a.txt was there");
		CollectionAssert.AreEqual(FakeRemoteSession.Pattern("/src/b.bin", 5000), await File.ReadAllBytesAsync(Path.Combine(local.Path, "b.bin"), Token));
	}

	[TestMethod]
	public async Task A_cancel_before_the_start_throws_before_anything_is_asked()
	{
		FakeRemoteSession remote = FolderTree.CreateRemote();
		using TempDirectory local = new("filenq-folder-down");
		using CancellationTokenSource stop = new();
		await stop.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => remote.DownloadFolderAsync("/src", local.Combine("dest"), null, null, stop.Token));

		Assert.IsFalse(Directory.Exists(local.Combine("dest")), "the destination was made although the call was cancelled");
	}

	[TestMethod]
	[DataRow(RemoteFailureReason.ConnectionLost)]
	[DataRow(RemoteFailureReason.OperationTimedOut)]
	[DataRow(RemoteFailureReason.ServiceUnavailable)]
	[DataRow(RemoteFailureReason.InsufficientStorage)]
	public async Task A_failure_that_everything_after_it_would_share_ends_the_transfer_with_an_exception_even_when_failures_are_collected(RemoteFailureReason reason)
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/src/a.txt", 5).AddFile("/src/b.txt", 5).AddFile("/src/c.txt", 5).AddFile("/src/d.txt", 5);
		remote.Script = (operation, path) =>
		{
			if (operation is "download" && path is "/src/b.txt")
				throw new RemoteFileException(RemoteFailureReason.PermissionDenied, "Refused.", path);

			if (operation is "download" && path is "/src/c.txt")
				throw new RemoteFileException(reason, "Ended.", path);
		};
		using TempDirectory local = new("filenq-folder-down");

		RemoteFileException failure = await Assert.ThrowsAsync<RemoteFileException>(() => remote.DownloadFolderAsync("/src", local.Path, Quick(), null, Token));

		Assert.AreEqual(reason, failure.Reason);
		Assert.DoesNotContain("download /src/d.txt", remote.Calls, "nothing is asked after the failure");
	}

	[TestMethod]
	public async Task A_session_that_is_closed_during_the_transfer_ends_it_with_an_exception()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/src/a.txt", 5).AddFile("/src/b.txt", 5).AddFile("/src/c.txt", 5);
		remote.Script = (operation, path) =>
		{
			if (operation is "download" && path is "/src/b.txt")
				remote.State = RemoteSessionState.Closed;
		};
		using TempDirectory local = new("filenq-folder-down");

		_ = await Assert.ThrowsAsync<ObjectDisposedException>(() => remote.DownloadFolderAsync("/src", local.Path, Quick(), null, Token));
	}

	[TestMethod]
	public async Task Progress_is_one_story_for_the_whole_folder_and_only_goes_forward()
	{
		FakeRemoteSession remote = FolderTree.CreateRemote();
		using TempDirectory local = new("filenq-folder-down");
		RecordedProgress progress = new();

		RemoteFolderTransferResult result = await remote.DownloadFolderAsync("/src", local.Combine("dest"), Quick(), progress, Token);

		IReadOnlyList<RemoteFolderTransferProgress> reports = progress.Reports;
		Assert.IsGreaterThan(FolderTree.FileCount, reports.Count, "the blocks of the large file are reported");

		for (int i = 1; i < reports.Count; i++)
		{
			Assert.IsGreaterThanOrEqualTo(reports[i - 1].BytesTransferred, reports[i].BytesTransferred, $"bytes went back at report {i}");
			Assert.IsGreaterThanOrEqualTo(reports[i - 1].FilesCompleted, reports[i].FilesCompleted, $"completed files went back at report {i}");
			Assert.IsGreaterThanOrEqualTo(reports[i - 1].FoldersCreated, reports[i].FoldersCreated, $"folders went back at report {i}");
		}

		RemoteFolderTransferProgress last = reports[^1];
		Assert.AreEqual(result.FilesTransferred, last.FilesCompleted);
		Assert.AreEqual(result.FoldersCreated, last.FoldersCreated);
		Assert.AreEqual(result.BytesTransferred, last.BytesTransferred);
		Assert.IsNull(last.CurrentFile, "nothing is in progress at the end");
		Assert.IsTrue(reports.Any(static r => r.CurrentFile == "/src/deep/big.bin" && r.BytesTransferred is > 0 and < FolderTree.Bytes), "the large file was reported while it moved, with the name at the source");
	}

	[TestMethod]
	public async Task Progress_of_a_folder_of_many_small_files_is_throttled_and_still_ends_with_the_whole_story()
	{
		FakeRemoteSession remote = new();

		for (int i = 0; i < 300; i++)
			_ = remote.AddFile($"/src/f{i:D3}.txt", 10);

		using TempDirectory local = new("filenq-folder-down");
		RecordedProgress progress = new();

		RemoteFolderTransferResult result = await remote.DownloadFolderAsync("/src", local.Combine("dest"), new RemoteFolderTransferOptions { ProgressInterval = TimeSpan.FromMinutes(10) }, progress, Token);

		IReadOnlyList<RemoteFolderTransferProgress> reports = progress.Reports;
		Assert.HasCount(2, reports, "the first change, and the end");
		Assert.AreEqual(300, reports[^1].FilesCompleted);
		Assert.AreEqual(result.BytesTransferred, reports[^1].BytesTransferred);
	}

	[TestMethod]
	public async Task Skipped_entries_and_created_folders_are_reported_when_they_happen_and_not_only_with_the_next_file()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddLink("/src/link1", "/x").AddLink("/src/link2", "/x").AddDirectory("/src/sub");
		using TempDirectory local = new("filenq-folder-down");
		RecordedProgress progress = new();

		_ = await remote.DownloadFolderAsync("/src", local.Combine("dest"), Quick(), progress, Token);

		(int Folders, int Skipped)[] seen = [.. progress.Reports.Select(static r => (r.FoldersCreated, r.FilesSkipped))];
		Assert.IsTrue(seen.SequenceEqual([(1, 0), (1, 1), (1, 2), (2, 2), (2, 2)]), string.Join(' ', seen));
	}

	[TestMethod]
	public async Task A_cancel_in_a_long_run_of_entries_that_are_left_out_ends_the_transfer_at_once()
	{
		FakeRemoteSession remote = new();

		for (int i = 0; i < 3000; i++)
			_ = remote.AddLink($"/src/link{i:D4}", "/x");

		using TempDirectory local = new("filenq-folder-down");
		using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
		RecordedProgress progress = new(static r => r.FilesSkipped >= 5, stop);

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => remote.DownloadFolderAsync("/src", local.Path, Quick(), progress, stop.Token));

		Assert.IsLessThan(100, progress.Reports[^1].FilesSkipped, "the transfer went on through the entries after the cancel");
	}

	[TestMethod]
	public async Task Folders_nested_deeper_than_the_limit_are_not_entered_and_fail_as_entries()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/src/l1/a.txt", 5).AddFile("/src/l1/l2/b.txt", 5).AddFile("/src/l1/l2/l3/c.txt", 5);
		using TempDirectory local = new("filenq-folder-down");

		RemoteFolderTransferResult result = await remote.DownloadFolderAsync("/src", local.Path, new RemoteFolderTransferOptions { MaxDepth = 2 }, null, Token);

		Assert.AreEqual(2, result.FilesTransferred);
		RemoteTransferFailure failure = Assert.ContainsSingle(result.Failures);
		Assert.AreEqual("/src/l1/l2/l3", failure.Path);
		Assert.IsTrue(failure.Error is RemoteFileException { Reason: RemoteFailureReason.FolderTooLarge });
		Assert.DoesNotContain("list /src/l1/l2/l3", remote.Calls);
		Assert.IsFalse(Directory.Exists(Path.Combine(local.Path, "l1", "l2", "l3")));
	}

	[TestMethod]
	public async Task A_tree_with_more_folders_than_the_limit_ends_the_transfer_with_an_exception()
	{
		// What a server that does not mark links shows for a link that leads back up: a folder inside itself.
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/src/a/x.txt", 1).AddFile("/src/b/x.txt", 1).AddFile("/src/c/x.txt", 1).AddFile("/src/d/x.txt", 1);
		using TempDirectory local = new("filenq-folder-down");

		RemoteFileException failure = await Assert.ThrowsAsync<RemoteFileException>(() => remote.DownloadFolderAsync("/src", local.Path, new RemoteFolderTransferOptions { MaxFolders = 3 }, null, Token));

		Assert.AreEqual(RemoteFailureReason.FolderTooLarge, failure.Reason);
		Assert.Contains("3", failure.Message);

		// The same tree is fine when the limit holds it: the root and the four folders.
		RemoteFolderTransferResult result = await remote.DownloadFolderAsync("/src", local.Combine("second"), new RemoteFolderTransferOptions { MaxFolders = 5 }, null, Token);

		Assert.AreEqual(4, result.FilesTransferred);
	}

	[TestMethod]
	public async Task A_remote_folder_that_does_not_exist_or_is_a_file_is_an_error_before_anything_is_created()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/a-file", 5);
		using TempDirectory local = new("filenq-folder-down");

		RemoteFileException missing = await Assert.ThrowsAsync<RemoteFileException>(() => remote.DownloadFolderAsync("/nothing", local.Combine("one"), null, null, Token));
		RemoteFileException file = await Assert.ThrowsAsync<RemoteFileException>(() => remote.DownloadFolderAsync("/a-file", local.Combine("two"), null, null, Token));

		Assert.AreEqual(RemoteFailureReason.NotFound, missing.Reason);
		Assert.AreEqual(RemoteFailureReason.NotADirectory, file.Reason);
		Assert.IsFalse(Directory.Exists(local.Combine("one")));
		Assert.IsFalse(Directory.Exists(local.Combine("two")));
	}

	[TestMethod]
	public async Task A_local_file_where_the_destination_folder_should_be_is_an_error()
	{
		FakeRemoteSession remote = FolderTree.CreateRemote();
		using TempDirectory local = new("filenq-folder-down");
		string destination = local.Combine("dest");
		await File.WriteAllTextAsync(destination, "a file", Token);

		_ = await Assert.ThrowsAsync<IOException>(() => remote.DownloadFolderAsync("/src", destination, null, null, Token));

		Assert.AreEqual("a file", await File.ReadAllTextAsync(destination, Token));
	}

	[TestMethod]
	public async Task The_modification_time_is_kept_unless_asked_not_to()
	{
		DateTimeOffset modified = new(2001, 2, 3, 4, 5, 6, TimeSpan.Zero);
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/src/a.txt", 5, modified);
		using TempDirectory local = new("filenq-folder-down");

		_ = await remote.DownloadFolderAsync("/src", local.Combine("kept"), null, null, Token);
		_ = await remote.DownloadFolderAsync("/src", local.Combine("not-kept"), new RemoteFolderTransferOptions { PreserveModifiedTime = false }, null, Token);

		Assert.AreEqual(modified.UtcDateTime, File.GetLastWriteTimeUtc(Path.Combine(local.Path, "kept", "a.txt")));
		Assert.IsGreaterThan(modified.UtcDateTime.AddYears(1), File.GetLastWriteTimeUtc(Path.Combine(local.Path, "not-kept", "a.txt")));
	}

	[TestMethod]
	public async Task Bad_arguments_are_refused_before_anything_happens()
	{
		FakeRemoteSession remote = FolderTree.CreateRemote();
		using TempDirectory local = new("filenq-folder-down");
		string destination = local.Combine("dest");

		_ = await Assert.ThrowsAsync<ArgumentNullException>(() => RemoteFolderTransfer.DownloadFolderAsync(null!, "/src", destination, null, null, Token));
		_ = await Assert.ThrowsAsync<ArgumentException>(() => remote.DownloadFolderAsync(string.Empty, destination, null, null, Token));
		_ = await Assert.ThrowsAsync<ArgumentNullException>(() => remote.DownloadFolderAsync(null!, destination, null, null, Token));
		_ = await Assert.ThrowsAsync<ArgumentException>(() => remote.DownloadFolderAsync("/src", " ", null, null, Token));
		_ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => remote.DownloadFolderAsync("/src", destination, new RemoteFolderTransferOptions { MaxDepth = 0 }, null, Token));
		_ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => remote.DownloadFolderAsync("/src", destination, new RemoteFolderTransferOptions { MaxFolders = 0 }, null, Token));
		_ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => remote.DownloadFolderAsync("/src", destination, new RemoteFolderTransferOptions { ExistingFiles = (RemoteExistingFilePolicy)99 }, null, Token));
		_ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => remote.DownloadFolderAsync("/src", destination, new RemoteFolderTransferOptions { ProgressInterval = TimeSpan.FromSeconds(-1) }, null, Token));

		Assert.IsEmpty(remote.Calls, "the server was asked although the arguments were wrong");
		Assert.IsFalse(Directory.Exists(destination));
	}

	[TestMethod]
	public async Task A_trailing_slash_on_the_remote_folder_changes_nothing()
	{
		FakeRemoteSession remote = FolderTree.CreateRemote();
		using TempDirectory local = new("filenq-folder-down");

		RemoteFolderTransferResult result = await remote.DownloadFolderAsync("/src/", local.Path, null, null, Token);

		Assert.AreEqual(FolderTree.FileCount, result.FilesTransferred);
		Assert.AreEqual("stat /src", remote.Calls[0], "the path was given to the session without its trailing slash");
	}
}
