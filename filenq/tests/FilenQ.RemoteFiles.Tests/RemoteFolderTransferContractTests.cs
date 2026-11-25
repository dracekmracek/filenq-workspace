// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.TestSupport;

namespace FilenQ.RemoteFiles.Tests;

/// <summary>
/// The folder transfers of <see cref="RemoteFolderTransfer"/> against a real server of each protocol: a real OpenSSH server and a real FTP server over explicit TLS, as the current user. The logic
/// of the engine is tested against a server in memory (<see cref="RemoteFolderDownloadTests"/>, <see cref="RemoteFolderUploadTests"/>); these tests show that what the sessions of the two protocols do
/// (failures, cancellation, names, links) is what the engine relies on. What a test prepares and checks on the server's side it does with ordinary file APIs.
/// </summary>
[TestClass]
public abstract class RemoteFolderTransferContractTests
{
	public TestContext TestContext { get; set; } = null!;

	/// <summary>
	/// Whether the server tells a link from what it points to in a listing. SFTP does. The machine-readable listing of the FTP server used here follows links, so a link to a folder is a folder, and a link
	/// that leads back up is a folder inside itself, which only the limits of the transfer end.
	/// </summary>
	protected abstract bool ListingsShowLinks { get; }

	/// <summary>
	/// Whether a name with a backslash in it is one that the library can address. The FTP client library takes a backslash for a separator and would address another file than the one meant, so the FTP library
	/// does not list such a file (and refuses to name one); SFTP has no such trouble.
	/// </summary>
	protected abstract bool CanHoldNamesWithBackslash { get; }

	private CancellationToken Token => TestContext.CancellationToken;

	protected abstract Task<ContractServer> StartServerAsync();

	private static RemoteFolderTransferOptions Quick(RemoteExistingFilePolicy policy = RemoteExistingFilePolicy.Fail)
		=> new() { ExistingFiles = policy, ProgressInterval = TimeSpan.Zero };

	private static void CreateServerTree(string root)
	{
		_ = Directory.CreateDirectory(root);

		foreach ((string path, int length) in FolderTree.Files)
		{
			string full = Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
			_ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
			File.WriteAllBytes(full, FakeRemoteSession.Pattern(path, length));
			File.SetLastWriteTimeUtc(full, new DateTime(2022, 1, 2, 3, 4, 5, DateTimeKind.Utc));
		}

		_ = Directory.CreateDirectory(Path.Combine(root, "empty"));
	}

	private static void AssertTreeIs(string root)
	{
		foreach ((string path, int length) in FolderTree.Files)
		{
			string full = Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
			Assert.IsTrue(File.Exists(full), $"{path} did not arrive");
			CollectionAssert.AreEqual(FakeRemoteSession.Pattern(path, length), File.ReadAllBytes(full), $"{path} arrived changed");
		}

		Assert.IsTrue(Directory.Exists(Path.Combine(root, "empty")), "the empty folder did not arrive");
	}

	private static void WriteBigFile(string path, int mebibytes)
	{
		byte[] block = new byte[1024 * 1024];
		new Random(7).NextBytes(block);

		using FileStream stream = new(path, FileMode.Create, FileAccess.Write, FileShare.None);

		for (int i = 0; i < mebibytes; i++)
			stream.Write(block, 0, block.Length);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_goes_down_and_up_again_with_its_whole_tree_and_its_times()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory local = new("filenq-folder-contract");
		CreateServerTree(server.Local("src"));
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		RemoteFolderTransferResult down = await session.DownloadFolderAsync(server.Remote("src"), local.Combine("down"), null, null, Token);

		Assert.IsTrue(down.Succeeded, string.Join("; ", down.Failures.Select(static f => f.Path + ": " + f.Error.Message)));
		Assert.AreEqual(FolderTree.FileCount, down.FilesTransferred);
		Assert.AreEqual(FolderTree.FolderCount + 1, down.FoldersCreated);
		Assert.AreEqual(FolderTree.Bytes, down.BytesTransferred);
		AssertTreeIs(local.Combine("down"));
		Assert.AreEqual(new DateTime(2022, 1, 2, 3, 4, 5, DateTimeKind.Utc), File.GetLastWriteTimeUtc(Path.Combine(local.Path, "down", "readme.txt")), "the time of the file is the time of the file on the server");

		RemoteFolderTransferResult up = await session.UploadFolderAsync(local.Combine("down"), server.Remote("copy"), null, null, Token);

		Assert.IsTrue(up.Succeeded, string.Join("; ", up.Failures.Select(static f => f.Path + ": " + f.Error.Message)));
		Assert.AreEqual(FolderTree.FileCount, up.FilesTransferred);
		Assert.AreEqual(FolderTree.FolderCount + 1, up.FoldersCreated);
		Assert.AreEqual(FolderTree.Bytes, up.BytesTransferred);
		AssertTreeIs(server.Local("copy"));
		Assert.AreEqual(new DateTime(2022, 1, 2, 3, 4, 5, DateTimeKind.Utc), File.GetLastWriteTimeUtc(server.Local("copy/readme.txt")), "the time of the file on the server is the time of the local file");
		Assert.IsEmpty(Directory.GetFiles(server.LocalRoot, "*.tmp", SearchOption.AllDirectories), "temporary files were left on the server");
		Assert.IsEmpty(Directory.GetFiles(local.Path, "*.part", SearchOption.AllDirectories), "part files were left on this side");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	[DataRow(RemoteExistingFilePolicy.Fail)]
	[DataRow(RemoteExistingFilePolicy.Skip)]
	[DataRow(RemoteExistingFilePolicy.Overwrite)]
	public async Task The_policy_for_files_that_exist_is_obeyed_in_both_directions(RemoteExistingFilePolicy policy)
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory local = new("filenq-folder-contract");
		await File.WriteAllTextAsync(server.Local("both.txt"), "server", Token);
		await File.WriteAllTextAsync(server.Local("only-server.txt"), "server", Token);
		await File.WriteAllTextAsync(Path.Combine(local.Path, "both.txt"), "local", Token);
		await File.WriteAllTextAsync(Path.Combine(local.Path, "only-local.txt"), "local", Token);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		(int transferred, int skipped, int failed, string expectedContent) = policy switch
		{
			RemoteExistingFilePolicy.Fail => (1, 0, 1, "local"),
			RemoteExistingFilePolicy.Skip => (1, 1, 0, "local"),
			_ => (2, 0, 0, "server"),
		};

		RemoteFolderTransferResult down = await session.DownloadFolderAsync(server.RemoteRoot, local.Path, Quick(policy), null, Token);

		Assert.AreEqual(transferred, down.FilesTransferred, "downloaded");
		Assert.AreEqual(skipped, down.SkippedTotal, "skipped on download");
		Assert.AreEqual(failed, down.FailuresTotal, "failed on download");
		Assert.AreEqual(expectedContent, await File.ReadAllTextAsync(Path.Combine(local.Path, "both.txt"), Token));
		Assert.AreEqual("server", await File.ReadAllTextAsync(Path.Combine(local.Path, "only-server.txt"), Token));

		// Back up: the local folder now holds both.txt (either version), only-server.txt and only-local.txt; the server has both.txt and only-server.txt.
		await File.WriteAllTextAsync(Path.Combine(local.Path, "both.txt"), "local", Token);
		await File.WriteAllTextAsync(server.Local("both.txt"), "server", Token);

		RemoteFolderTransferResult up = await session.UploadFolderAsync(local.Path, server.RemoteRoot, Quick(policy), null, Token);

		int expectedUploads = policy switch
		{
			RemoteExistingFilePolicy.Overwrite => 3,
			_ => 1,
		};

		Assert.AreEqual(expectedUploads, up.FilesTransferred, "uploaded");
		Assert.AreEqual(policy is RemoteExistingFilePolicy.Skip ? 2 : 0, up.SkippedTotal, "skipped on upload");
		Assert.AreEqual(policy is RemoteExistingFilePolicy.Fail ? 2 : 0, up.FailuresTotal, "failed on upload");
		Assert.AreEqual(policy is RemoteExistingFilePolicy.Overwrite ? "local" : "server", await File.ReadAllTextAsync(server.Local("both.txt"), Token));
		Assert.IsTrue(File.Exists(server.Local("only-local.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_link_is_left_out_where_the_server_marks_it_and_a_link_that_leads_back_up_is_ended_by_the_limits_where_it_does_not()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory local = new("filenq-folder-contract");
		_ = Directory.CreateDirectory(server.Local("src"));
		await File.WriteAllTextAsync(server.Local("src/real.txt"), "real", Token);
		FolderTree.CreateFolderLink(server.Local("src/loop"), server.Local("src"));
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		RemoteFolderTransferResult result = await session.DownloadFolderAsync(server.Remote("src"), local.Combine("dest"), new RemoteFolderTransferOptions { MaxDepth = 4, ProgressInterval = TimeSpan.Zero }, null, Token);

		if (ListingsShowLinks)
		{
			Assert.AreEqual(1, result.FilesTransferred);
			Assert.AreEqual(0, result.FailuresTotal);
			RemoteSkippedEntry skipped = Assert.ContainsSingle(result.Skipped);
			Assert.AreEqual(RemoteSkipReason.SymbolicLink, skipped.Reason);
			Assert.IsFalse(Directory.Exists(Path.Combine(local.Path, "dest", "loop")));
		}
		else
		{
			// The folder inside itself, as deep as the limit lets it go: real.txt at every level from 0 to 4, and the entry that would be level 5 fails.
			Assert.AreEqual(5, result.FilesTransferred);
			RemoteTransferFailure failure = Assert.ContainsSingle(result.Failures);
			Assert.IsTrue(failure.Error is RemoteFileException { Reason: RemoteFailureReason.FolderTooLarge });
			Assert.IsTrue(File.Exists(Path.Combine(local.Path, "dest", "loop", "loop", "loop", "loop", "real.txt")));
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_cancelled_download_leaves_whole_files_and_a_new_session_goes_on_with_the_rest()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory local = new("filenq-folder-contract");
		_ = Directory.CreateDirectory(server.Local("src"));
		await File.WriteAllTextAsync(server.Local("src/a-small.txt"), "small", Token);
		WriteBigFile(server.Local("src/b-big.bin"), 160);
		await File.WriteAllTextAsync(server.Local("src/c-small.txt"), "small too", Token);
		using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
		RecordedProgress progress = new(static r => r.CurrentFile is { } file && file.EndsWith("b-big.bin", StringComparison.Ordinal) && r.BytesTransferred > 1024 * 1024, stop);

		await using (IRemoteFileSession session = await server.ConnectAsync(Token))
		{
			_ = await Assert.ThrowsAsync<OperationCanceledException>(() => session.DownloadFolderAsync(server.Remote("src"), local.Combine("dest"), Quick(), progress, stop.Token));
		}

		Assert.AreEqual("small", await File.ReadAllTextAsync(Path.Combine(local.Path, "dest", "a-small.txt"), Token));
		Assert.IsFalse(File.Exists(Path.Combine(local.Path, "dest", "b-big.bin")), "a file that was cut short has not got its name");
		Assert.IsFalse(File.Exists(Path.Combine(local.Path, "dest", "c-small.txt")), "nothing was started after the cancel");

		await using IRemoteFileSession next = await server.ConnectAsync(Token);
		RemoteFolderTransferResult rest = await next.DownloadFolderAsync(server.Remote("src"), local.Combine("dest"), Quick(RemoteExistingFilePolicy.Skip), null, Token);

		Assert.IsTrue(rest.Succeeded, string.Join("; ", rest.Failures.Select(static f => f.Path + ": " + f.Error.Message)));
		Assert.AreEqual(2, rest.FilesTransferred, "the big file and c-small.txt");
		Assert.AreEqual(1, rest.SkippedTotal);
		Assert.AreEqual(new FileInfo(server.Local("src/b-big.bin")).Length, new FileInfo(Path.Combine(local.Path, "dest", "b-big.bin")).Length);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_cancelled_upload_leaves_whole_files_and_no_temporary_file_and_a_new_session_goes_on_with_the_rest()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory local = new("filenq-folder-contract");
		await File.WriteAllTextAsync(Path.Combine(local.Path, "a-small.txt"), "small", Token);
		WriteBigFile(Path.Combine(local.Path, "b-big.bin"), 160);
		await File.WriteAllTextAsync(Path.Combine(local.Path, "c-small.txt"), "small too", Token);
		using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
		RecordedProgress progress = new(static r => r.CurrentFile is { } file && file.EndsWith("b-big.bin", StringComparison.Ordinal) && r.BytesTransferred > 1024 * 1024, stop);

		await using (IRemoteFileSession session = await server.ConnectAsync(Token))
		{
			_ = await Assert.ThrowsAsync<OperationCanceledException>(() => session.UploadFolderAsync(local.Path, server.Remote("dest"), Quick(), progress, stop.Token));
		}

		Assert.AreEqual("small", await File.ReadAllTextAsync(server.Local("dest/a-small.txt"), Token));
		Assert.IsFalse(File.Exists(server.Local("dest/b-big.bin")), "a file that was cut short has not got its name");
		Assert.IsFalse(File.Exists(server.Local("dest/c-small.txt")), "nothing was started after the cancel");

		// Whatever the server's library does to stop, it is gone a moment later; the temporary file is not left behind.
		Assert.IsTrue(
			await TestWait.UntilAsync(() => Directory.GetFiles(server.Local("dest")).Length == 1, TimeSpan.FromSeconds(10), Token),
			"temporary files were left on the server: " + string.Join(", ", Directory.GetFiles(server.Local("dest")).Select(Path.GetFileName)));

		await using IRemoteFileSession next = await server.ConnectAsync(Token);
		RemoteFolderTransferResult rest = await next.UploadFolderAsync(local.Path, server.Remote("dest"), Quick(RemoteExistingFilePolicy.Skip), null, Token);

		Assert.IsTrue(rest.Succeeded, string.Join("; ", rest.Failures.Select(static f => f.Path + ": " + f.Error.Message)));
		Assert.AreEqual(2, rest.FilesTransferred, "the big file and c-small.txt");
		Assert.AreEqual(1, rest.SkippedTotal);
		Assert.AreEqual(160L * 1024 * 1024, new FileInfo(server.Local("dest/b-big.bin")).Length);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_goes_away_ends_the_transfer_with_an_exception_and_not_with_a_list_of_failures()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory local = new("filenq-folder-contract");
		_ = Directory.CreateDirectory(server.Local("src"));
		await File.WriteAllTextAsync(server.Local("src/a-small.txt"), "small", Token);
		WriteBigFile(server.Local("src/b-big.bin"), 160);
		await File.WriteAllTextAsync(server.Local("src/c-small.txt"), "small too", Token);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		KillingProgress progress = new(server);

		RemoteFileException failure = await Assert.ThrowsAsync<RemoteFileException>(() => session.DownloadFolderAsync(server.Remote("src"), local.Combine("dest"), Quick(), progress, Token));

		Assert.IsTrue(progress.Killed, "the server was not taken away during the transfer");
		Assert.IsTrue(failure.Reason is RemoteFailureReason.ConnectionLost or RemoteFailureReason.OperationTimedOut, failure.ToString());
		Assert.AreEqual(RemoteSessionState.Faulted, session.State);
		Assert.IsFalse(File.Exists(Path.Combine(local.Path, "dest", "b-big.bin")));
		Assert.IsFalse(File.Exists(Path.Combine(local.Path, "dest", "c-small.txt")), "nothing was started after the server was gone");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task What_the_server_refuses_is_recorded_per_entry_and_the_rest_goes_on_in_both_directions()
	{
		if (OperatingSystem.IsWindows())
			Assert.Inconclusive("The test takes rights away with the permission bits of a Unix file system.");

		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory local = new("filenq-folder-contract");
		_ = Directory.CreateDirectory(server.Local("src/closed"));
		await File.WriteAllTextAsync(server.Local("src/closed/inside.txt"), "x", Token);
		await File.WriteAllTextAsync(server.Local("src/secret.txt"), "x", Token);
		await File.WriteAllTextAsync(server.Local("src/open.txt"), "x", Token);
		File.SetUnixFileMode(server.Local("src/closed"), UnixFileMode.None);
		File.SetUnixFileMode(server.Local("src/secret.txt"), UnixFileMode.None);

		try
		{
			if (CanRead(server.Local("src/secret.txt")))
				Assert.Inconclusive("The files can be read in spite of their permissions (the tests run as a user who may do everything).");

			await using IRemoteFileSession session = await server.ConnectAsync(Token);

			RemoteFolderTransferResult down = await session.DownloadFolderAsync(server.Remote("src"), local.Combine("dest"), Quick(), null, Token);

			Assert.AreEqual(1, down.FilesTransferred, "only open.txt");
			Assert.AreEqual(2, down.FailuresTotal, string.Join("; ", down.Failures.Select(static f => f.Path + ": " + f.Error.Message)));
			Assert.IsTrue(down.Failures.All(static f => f.Error is RemoteFileException { Reason: RemoteFailureReason.PermissionDenied }), string.Join("; ", down.Failures.Select(static f => f.Error.ToString())));
			Assert.IsFalse(File.Exists(Path.Combine(local.Path, "dest", "secret.txt")), "a file that could not be read has a name");

			// Upload into a folder of the server that may not be written to.
			_ = Directory.CreateDirectory(server.Local("target/locked"));
			File.SetUnixFileMode(server.Local("target/locked"), UnixFileMode.UserRead | UnixFileMode.UserExecute);
			_ = Directory.CreateDirectory(Path.Combine(local.Path, "up", "locked"));
			await File.WriteAllTextAsync(Path.Combine(local.Path, "up", "locked", "x.txt"), "x", Token);
			await File.WriteAllTextAsync(Path.Combine(local.Path, "up", "fine.txt"), "x", Token);

			RemoteFolderTransferResult up = await session.UploadFolderAsync(Path.Combine(local.Path, "up"), server.Remote("target"), Quick(), null, Token);

			Assert.AreEqual(1, up.FilesTransferred, "only fine.txt");
			RemoteTransferFailure failure = Assert.ContainsSingle(up.Failures);
			Assert.AreEqual(Path.Combine(local.Path, "up", "locked", "x.txt"), failure.Path);
			Assert.IsTrue(failure.Error is RemoteFileException { Reason: RemoteFailureReason.PermissionDenied }, failure.Error.ToString());
			Assert.IsTrue(File.Exists(server.Local("target/fine.txt")));
		}
		finally
		{
			File.SetUnixFileMode(server.Local("src/closed"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			File.SetUnixFileMode(server.Local("src/secret.txt"), UnixFileMode.UserRead | UnixFileMode.UserWrite);

			if (Directory.Exists(server.Local("target/locked")))
				File.SetUnixFileMode(server.Local("target/locked"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}

		static bool CanRead(string path)
		{
			try
			{
				using FileStream stream = File.OpenRead(path);

				return true;
			}
			catch (UnauthorizedAccessException)
			{
				return false;
			}
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Names_with_spaces_and_letters_of_other_scripts_arrive_as_they_are_in_both_directions()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory local = new("filenq-folder-contract");
		string[] names = ["with space.txt", " leading.txt", "quote'single.txt", "ünïcode-日本語.txt", "semi;colon.txt", "percent%20.txt", "hash#.txt", "dir with space/inner file.txt"];
		_ = Directory.CreateDirectory(Path.Combine(local.Path, "up", "dir with space"));

		foreach (string name in names)
			await File.WriteAllTextAsync(Path.Combine(local.Path, "up", name), name, Token);

		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		RemoteFolderTransferResult up = await session.UploadFolderAsync(Path.Combine(local.Path, "up"), server.Remote("target"), null, null, Token);

		Assert.IsTrue(up.Succeeded, string.Join("; ", up.Failures.Select(static f => f.Path + ": " + f.Error.Message)));
		Assert.AreEqual(names.Length, up.FilesTransferred);

		foreach (string name in names)
			Assert.AreEqual(name, await File.ReadAllTextAsync(server.Local("target/" + name), Token), $"{name} on the server");

		RemoteFolderTransferResult down = await session.DownloadFolderAsync(server.Remote("target"), local.Combine("down"), null, null, Token);

		Assert.IsTrue(down.Succeeded, string.Join("; ", down.Failures.Select(static f => f.Path + ": " + f.Error.Message)));

		foreach (string name in names)
			Assert.AreEqual(name, await File.ReadAllTextAsync(Path.Combine(local.Path, "down", name.Replace('/', Path.DirectorySeparatorChar)), Token), $"{name} when it came back");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Names_that_the_local_side_cannot_have_are_mapped_to_names_that_it_can_and_nothing_collides()
	{
		if (OperatingSystem.IsWindows())
			Assert.Inconclusive("The server's own folder is on a file system that cannot hold these names.");

		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory local = new("filenq-folder-contract");
		string[] names = ["a:b", "a_b", "x\\y", "bad|name", "trailing.", "CON", "ok.txt"];
		_ = Directory.CreateDirectory(server.Local("src"));

		foreach (string name in names)
			await File.WriteAllTextAsync(server.Local("src/" + name), name, Token);

		// What the server's listing does not show is not there for the transfer, and is not a failure.
		string[] expected = [.. names.Where(name => CanHoldNamesWithBackslash || !name.Contains('\\', StringComparison.Ordinal))];

		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		RemoteFolderTransferResult result = await session.DownloadFolderAsync(server.Remote("src"), local.Combine("dest"), null, null, Token);

		Assert.IsTrue(result.Succeeded, string.Join("; ", result.Failures.Select(static f => f.Path + ": " + f.Error.Message)));
		Assert.AreEqual(expected.Length, result.FilesTransferred);
		Assert.IsEmpty(result.Skipped);
		string[] arrived = [.. Directory.GetFiles(Path.Combine(local.Path, "dest")).Select(static p => Path.GetFileName(p))];
		Assert.HasCount(expected.Length, arrived);
		Assert.IsTrue(arrived.All(LocalFileName.IsSafe), string.Join(", ", arrived));

		// Every remote file arrived once, whatever it is called here: what a file holds is the name that it had.
		List<string> contents = [];

		foreach (string path in Directory.GetFiles(Path.Combine(local.Path, "dest")))
			contents.Add(await File.ReadAllTextAsync(path, Token));

		CollectionAssert.AreEquivalent(expected, contents);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_local_file_with_a_backslash_in_its_name_is_uploaded_where_the_library_can_address_it_and_is_that_files_failure_where_it_cannot()
	{
		if (OperatingSystem.IsWindows())
			Assert.Inconclusive("A backslash is no part of a name on Windows.");

		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory local = new("filenq-folder-contract");
		_ = Directory.CreateDirectory(Path.Combine(local.Path, "up"));
		await File.WriteAllTextAsync(Path.Combine(local.Path, "up", "back\\slash.txt"), "x", Token);
		await File.WriteAllTextAsync(Path.Combine(local.Path, "up", "fine.txt"), "x", Token);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		RemoteFolderTransferResult result = await session.UploadFolderAsync(Path.Combine(local.Path, "up"), server.Remote("target"), null, null, Token);

		Assert.IsTrue(File.Exists(server.Local("target/fine.txt")));

		if (CanHoldNamesWithBackslash)
		{
			Assert.IsTrue(result.Succeeded, string.Join("; ", result.Failures.Select(static f => f.Path + ": " + f.Error.Message)));
			Assert.AreEqual(2, result.FilesTransferred);
			Assert.IsTrue(File.Exists(server.Local("target/back\\slash.txt")));
		}
		else
		{
			Assert.AreEqual(1, result.FilesTransferred);
			RemoteTransferFailure failure = Assert.ContainsSingle(result.Failures);
			Assert.IsTrue(failure.Error is RemoteFileException { Reason: RemoteFailureReason.Unsupported }, failure.Error.ToString());
			Assert.IsFalse(File.Exists(server.Local("target/back\\slash.txt")));
			Assert.IsFalse(File.Exists(server.Local("target/back/slash.txt")), "the name was taken for a path");
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_progress_of_a_folder_is_one_story_on_a_real_server()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory local = new("filenq-folder-contract");
		CreateServerTree(server.Local("src"));
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		RecordedProgress progress = new();

		RemoteFolderTransferResult result = await session.DownloadFolderAsync(server.Remote("src"), local.Combine("dest"), Quick(), progress, Token);

		IReadOnlyList<RemoteFolderTransferProgress> reports = progress.Reports;

		for (int i = 1; i < reports.Count; i++)
			Assert.IsGreaterThanOrEqualTo(reports[i - 1].BytesTransferred, reports[i].BytesTransferred, $"bytes went back at report {i}");

		Assert.AreEqual(result.FilesTransferred, reports[^1].FilesCompleted);
		Assert.AreEqual(result.BytesTransferred, reports[^1].BytesTransferred);
		Assert.IsNull(reports[^1].CurrentFile);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_local_file_that_changes_during_its_upload_fails_that_entry_and_the_rest_goes_on()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory local = new("filenq-folder-contract");
		string changing = Path.Combine(local.Path, "a-changing.bin");
		WriteBigFile(changing, 160);
		await File.WriteAllTextAsync(Path.Combine(local.Path, "b-small.txt"), "b", Token);
		ChangingProgress progress = new(changing, afterBytes: 1024 * 1024);

		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		RemoteFolderTransferResult result = await session.UploadFolderAsync(local.Path, server.Remote("dest"), Quick(), progress, Token);

		if (!progress.Changed)
			Assert.Inconclusive("This system does not let a file be changed while it is read.");

		Assert.AreEqual(1, result.FilesTransferred, "b-small.txt");
		Assert.AreEqual(1, result.FailuresTotal, string.Join("; ", result.Failures.Select(static f => f.Path + ": " + f.Error.Message)));
		Assert.AreEqual(changing, result.Failures[0].Path);
		Assert.IsFalse(File.Exists(server.Local("dest/a-changing.bin")), "the file that changed did not arrive");
		Assert.AreEqual("b", await File.ReadAllTextAsync(server.Local("dest/b-small.txt"), Token));
		Assert.IsTrue(
			await TestWait.UntilAsync(() => Directory.GetFiles(server.Local("dest")).Length == 1, TimeSpan.FromSeconds(10), Token),
			"temporary files were left on the server: " + string.Join(", ", Directory.GetFiles(server.Local("dest")).Select(Path.GetFileName)));
	}

	/// <summary>Appends a byte to a local file at the first report that says that at least <paramref name="afterBytes"/> have moved, from the thread that makes the report.</summary>
	private sealed class ChangingProgress(string file, long afterBytes) : IProgress<RemoteFolderTransferProgress>
	{
		private int _changing;
		private int _refused;

		public bool Changed => Volatile.Read(ref _changing) == 1 && Volatile.Read(ref _refused) == 0;

		public void Report(RemoteFolderTransferProgress value)
		{
			if (value.BytesTransferred < afterBytes || Interlocked.Exchange(ref _changing, 1) == 1)
				return;

			try
			{
				using FileStream stream = new(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
				stream.WriteByte(1);
			}
			catch (IOException)
			{
				_ = Interlocked.Exchange(ref _refused, 1);
			}
		}
	}

	/// <summary>Takes the server away at the first report that says that a file is moving, from the thread that makes the report.</summary>
	private sealed class KillingProgress(ContractServer server) : IProgress<RemoteFolderTransferProgress>
	{
		private int _killed;

		public bool Killed => Volatile.Read(ref _killed) == 1;

		public void Report(RemoteFolderTransferProgress value)
		{
			if (value.CurrentFile is { } file && file.EndsWith("b-big.bin", StringComparison.Ordinal) && value.BytesTransferred > 1024 * 1024 && Interlocked.Exchange(ref _killed, 1) == 0)
				_ = Task.Run(server.StopAsync);
		}
	}
}

[TestClass]
public sealed class SftpRemoteFolderTransferContractTests : RemoteFolderTransferContractTests
{
	protected override bool ListingsShowLinks => true;

	protected override bool CanHoldNamesWithBackslash => true;

	protected override async Task<ContractServer> StartServerAsync()
		=> await SftpContractServer.StartAsync();
}

[TestClass]
public sealed class FtpRemoteFolderTransferContractTests : RemoteFolderTransferContractTests
{
	protected override bool ListingsShowLinks => false;

	protected override bool CanHoldNamesWithBackslash => false;

	protected override async Task<ContractServer> StartServerAsync()
		=> await FtpContractServer.StartAsync();
}
