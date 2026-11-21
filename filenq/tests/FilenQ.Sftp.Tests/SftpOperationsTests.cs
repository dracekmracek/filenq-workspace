// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using static FilenQ.Sftp.Tests.SftpTestHelpers;

namespace FilenQ.Sftp.Tests;

/// <summary>Creating, deleting, renaming and changing attributes on a real SFTP server. The served file system is the witness.</summary>
[TestClass]
public sealed class SftpOperationsTests
{
	public TestContext TestContext { get; set; } = null!;

	// ------------------------------------------------------------------ folders

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_is_created()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		await session.CreateDirectoryAsync(server.Remote("new folder"), cancellationToken: TestContext.CancellationToken);

		Assert.IsTrue(Directory.Exists(server.Path("new folder")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Creating_a_folder_that_exists_fails_unless_parents_are_created()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		Directory.CreateDirectory(server.Path("existing"));
		await File.WriteAllTextAsync(server.Path("a file"), "x", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		foreach (string name in new[] { "existing", "a file" })
		{
			SftpOperationException failure = await Assert.ThrowsAsync<SftpOperationException>(
				() => session.CreateDirectoryAsync(server.Remote(name), cancellationToken: TestContext.CancellationToken));

			Assert.AreEqual(SftpFailureReason.AlreadyExists, failure.Reason, name);
		}

		// mkdir -p: a folder that is there is fine.
		await session.CreateDirectoryAsync(server.Remote("existing"), createParents: true, TestContext.CancellationToken);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Missing_parent_folders_are_created_only_on_request()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpOperationException failure = await Assert.ThrowsAsync<SftpOperationException>(
			() => session.CreateDirectoryAsync(server.Remote("a/b/c"), cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.NotFound, failure.Reason);
		Assert.IsEmpty(LocalNames(server.Root));

		await session.CreateDirectoryAsync(server.Remote("a/b/c"), createParents: true, TestContext.CancellationToken);

		Assert.IsTrue(Directory.Exists(server.Path("a/b/c")));

		// Some of the folders exist already.
		await session.CreateDirectoryAsync(server.Remote("a/b/d/e"), createParents: true, TestContext.CancellationToken);

		Assert.IsTrue(Directory.Exists(server.Path("a/b/d/e")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_in_the_way_stops_the_creation_of_parent_folders()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await File.WriteAllTextAsync(server.Path("blocker"), "x", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpOperationException failure = await Assert.ThrowsAsync<SftpOperationException>(
			() => session.CreateDirectoryAsync(server.Remote("blocker/sub"), createParents: true, TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.AlreadyExists, failure.Reason);
		CollectionAssert.AreEqual(new[] { "blocker" }, LocalNames(server.Root));
	}

	// ------------------------------------------------------------------ empty files

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_empty_file_is_created()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		await session.CreateFileAsync(server.Remote("new.txt"), cancellationToken: TestContext.CancellationToken);

		Assert.IsTrue(File.Exists(server.Path("new.txt")));
		Assert.AreEqual(0L, new FileInfo(server.Path("new.txt")).Length);
		CollectionAssert.AreEqual(new[] { "new.txt" }, LocalNames(server.Root));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Creating_a_file_where_something_is_never_touches_what_is_there()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await File.WriteAllTextAsync(server.Path("taken.txt"), "precious", TestContext.CancellationToken);
		Directory.CreateDirectory(server.Path("a folder"));
		await File.WriteAllTextAsync(server.Path("a folder/inside.txt"), "also precious", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpOperationException overFile = await Assert.ThrowsAsync<SftpOperationException>(
			() => session.CreateFileAsync(server.Remote("taken.txt"), cancellationToken: TestContext.CancellationToken));
		SftpOperationException overFolder = await Assert.ThrowsAsync<SftpOperationException>(
			() => session.CreateFileAsync(server.Remote("a folder"), cancellationToken: TestContext.CancellationToken));

		// Asking to overwrite empties a file; it does not turn a folder into one.
		SftpOperationException overwritingFolder = await Assert.ThrowsAsync<SftpOperationException>(
			() => session.CreateFileAsync(server.Remote("a folder"), overwrite: true, TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.AlreadyExists, overFile.Reason);
		Assert.AreEqual(SftpFailureReason.AlreadyExists, overFolder.Reason);
		Assert.AreEqual(SftpFailureReason.AlreadyExists, overwritingFolder.Reason);
		Assert.AreEqual("precious", await File.ReadAllTextAsync(server.Path("taken.txt"), TestContext.CancellationToken));
		Assert.AreEqual("also precious", await File.ReadAllTextAsync(server.Path("a folder/inside.txt"), TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_existing_file_is_emptied_in_place_on_request()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await File.WriteAllTextAsync(server.Path("old.txt"), "old content", TestContext.CancellationToken);
		UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;
		File.SetUnixFileMode(server.Path("old.txt"), mode);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		await session.CreateFileAsync(server.Remote("old.txt"), overwrite: true, TestContext.CancellationToken);

		Assert.AreEqual(0L, new FileInfo(server.Path("old.txt")).Length);
		Assert.AreEqual(mode, File.GetUnixFileMode(server.Path("old.txt")), "the file was emptied, not replaced by a new one");
		CollectionAssert.AreEqual(new[] { "old.txt" }, LocalNames(server.Root));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_is_not_created_in_a_folder_that_does_not_exist()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		foreach (bool overwrite in new[] { false, true })
		{
			SftpOperationException failure = await Assert.ThrowsAsync<SftpOperationException>(
				() => session.CreateFileAsync(server.Remote("missing/new.txt"), overwrite, TestContext.CancellationToken));

			Assert.AreEqual(SftpFailureReason.NotFound, failure.Reason, $"overwrite: {overwrite}");
		}

		Assert.IsEmpty(LocalNames(server.Root));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_name_that_names_no_entry_is_refused_before_the_server_is_asked()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		foreach (string path in new[] { "/", server.Remote("."), server.Remote("..") })
		{
			_ = await Assert.ThrowsAsync<ArgumentException>(
				() => session.CreateFileAsync(path, cancellationToken: TestContext.CancellationToken), path);
		}

		Assert.IsEmpty(LocalNames(server.Root));
	}

	// ------------------------------------------------------------------ delete

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_and_an_empty_folder_are_deleted()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await File.WriteAllTextAsync(server.Path("file.txt"), "x", TestContext.CancellationToken);
		Directory.CreateDirectory(server.Path("empty"));
		await File.WriteAllTextAsync(server.Path("keep.txt"), "x", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		await session.DeleteAsync(server.Remote("file.txt"), cancellationToken: TestContext.CancellationToken);
		await session.DeleteAsync(server.Remote("empty"), cancellationToken: TestContext.CancellationToken);

		CollectionAssert.AreEqual(new[] { "keep.txt" }, LocalNames(server.Root));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_with_content_is_deleted_only_on_request()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		Directory.CreateDirectory(server.Path("tree/sub/deeper"));

		for (int i = 0; i < 50; i++)
			await File.WriteAllTextAsync(server.Path($"tree/sub/file{i}.txt"), "x", TestContext.CancellationToken);

		await File.WriteAllTextAsync(server.Path("tree/sub/deeper/last.txt"), "x", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("keep.txt"), "x", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpOperationException refused = await Assert.ThrowsAsync<SftpOperationException>(
			() => session.DeleteAsync(server.Remote("tree"), cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.Failure, refused.Reason, "the protocol has one generic code for 'not empty'");
		Assert.IsTrue(File.Exists(server.Path("tree/sub/deeper/last.txt")), "nothing was deleted");

		await session.DeleteAsync(server.Remote("tree"), recursive: true, TestContext.CancellationToken);

		CollectionAssert.AreEqual(new[] { "keep.txt" }, LocalNames(server.Root));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_deeply_nested_tree_is_deleted_without_recursion_in_the_code()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());

		// 150 levels, deeper than a recursive delete that keeps a frame per level would like to be on a small stack, and within PATH_MAX.
		string deep = string.Join('/', Enumerable.Repeat("d", 150));
		Directory.CreateDirectory(server.Path("tree/" + deep));
		await File.WriteAllTextAsync(server.Path("tree/" + deep + "/leaf.txt"), "x", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		await session.DeleteAsync(server.Remote("tree"), recursive: true, TestContext.CancellationToken);

		Assert.IsEmpty(LocalNames(server.Root));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Deleting_a_path_that_does_not_exist_is_not_found()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpOperationException failure = await Assert.ThrowsAsync<SftpOperationException>(
			() => session.DeleteAsync(server.Remote("missing"), cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.NotFound, failure.Reason);

		SftpOperationException inMissingFolder = await Assert.ThrowsAsync<SftpOperationException>(
			() => session.DeleteAsync(server.Remote("missing/inner"), cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.NotFound, inMissingFolder.Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_root_and_the_dot_names_can_never_be_deleted_or_renamed()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await File.WriteAllTextAsync(server.Path("file.txt"), "x", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		foreach (string bad in new[] { "/", ".", "..", server.Remote("sub/..") })
		{
			await Assert.ThrowsAsync<ArgumentException>(() => session.DeleteAsync(bad, recursive: true, TestContext.CancellationToken));
			await Assert.ThrowsAsync<ArgumentException>(() => session.RenameAsync(bad, server.Remote("elsewhere"), cancellationToken: TestContext.CancellationToken));
			await Assert.ThrowsAsync<ArgumentException>(() => session.RenameAsync(server.Remote("file.txt"), bad, cancellationToken: TestContext.CancellationToken));
		}

		CollectionAssert.AreEqual(new[] { "file.txt" }, LocalNames(server.Root));
	}

	// ------------------------------------------------------------------ rename

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_is_renamed_and_a_folder_is_moved_with_its_content()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await File.WriteAllTextAsync(server.Path("old.txt"), "content", TestContext.CancellationToken);
		Directory.CreateDirectory(server.Path("folder/inner"));
		await File.WriteAllTextAsync(server.Path("folder/inner/deep.txt"), "deep", TestContext.CancellationToken);
		Directory.CreateDirectory(server.Path("target"));

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		await session.RenameAsync(server.Remote("old.txt"), server.Remote("new name.txt"), cancellationToken: TestContext.CancellationToken);
		await session.RenameAsync(server.Remote("folder"), server.Remote("target/moved"), cancellationToken: TestContext.CancellationToken);

		CollectionAssert.AreEquivalent(new[] { "new name.txt", "target" }, LocalNames(server.Root));
		Assert.AreEqual("content", await File.ReadAllTextAsync(server.Path("new name.txt"), TestContext.CancellationToken));
		Assert.AreEqual("deep", await File.ReadAllTextAsync(server.Path("target/moved/inner/deep.txt"), TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Renaming_onto_an_existing_path_is_refused_and_changes_nothing()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await File.WriteAllTextAsync(server.Path("a.txt"), "A", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("b.txt"), "B", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpOperationException refused = await Assert.ThrowsAsync<SftpOperationException>(
			() => session.RenameAsync(server.Remote("a.txt"), server.Remote("b.txt"), cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.AlreadyExists, refused.Reason);
		Assert.AreEqual("A", await File.ReadAllTextAsync(server.Path("a.txt"), TestContext.CancellationToken));
		Assert.AreEqual("B", await File.ReadAllTextAsync(server.Path("b.txt"), TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Renaming_with_overwrite_replaces_the_existing_file()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await File.WriteAllTextAsync(server.Path("a.txt"), "A", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("b.txt"), "B", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		await session.RenameAsync(server.Remote("a.txt"), server.Remote("b.txt"), overwrite: true, TestContext.CancellationToken);

		CollectionAssert.AreEqual(new[] { "b.txt" }, LocalNames(server.Root));
		Assert.AreEqual("A", await File.ReadAllTextAsync(server.Path("b.txt"), TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Renaming_a_path_that_does_not_exist_is_not_found()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		foreach (bool overwrite in new[] { false, true })
		{
			SftpOperationException failure = await Assert.ThrowsAsync<SftpOperationException>(
				() => session.RenameAsync(server.Remote("missing"), server.Remote("new"), overwrite, TestContext.CancellationToken));

			Assert.AreEqual(SftpFailureReason.NotFound, failure.Reason, $"overwrite: {overwrite}");
		}
	}

	// ------------------------------------------------------------------ permissions and time

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	[DataRow("000", false)]
	[DataRow("400", false)]
	[DataRow("644", false)]
	[DataRow("755", false)]
	[DataRow("4755", false)]
	[DataRow("2755", false)]
	[DataRow("6755", false)]
	[DataRow("1777", true)]
	[DataRow("1755", true)]
	[DataRow("2775", true)]
	public async Task Permissions_including_the_special_bits_are_set_exactly(string octal, bool folder)
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		int mode = Convert.ToInt32(octal, 8);
		SftpTestHelpers.RequireSetGroupToStick(Path.GetDirectoryName(server.Path("item"))!, mode, folder);

		// A sticky bit on a regular file is refused by macOS for ordinary users, so the sticky cases are folders.
		if (folder)
			Directory.CreateDirectory(server.Path("item"));
		else
			await File.WriteAllTextAsync(server.Path("item"), "x", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		// Start from the opposite so that the test cannot pass by the mode having been right already.
		await session.SetPermissionsAsync(server.Remote("item"), mode ^ 0x1FF, TestContext.CancellationToken);
		await session.SetPermissionsAsync(server.Remote("item"), mode, TestContext.CancellationToken);

		Assert.AreEqual((UnixFileMode)mode, File.GetUnixFileMode(server.Path("item")), octal);
		Assert.AreEqual(mode, (await session.StatAsync(server.Remote("item"), TestContext.CancellationToken)).Mode);

		SftpEntry listed = (await ToListAsync(session.ListAsync(server.Remote(""), TestContext.CancellationToken))).Single();
		Assert.AreEqual(mode, listed.Mode, "the listing reports what was set");

		// Let the folder be removed again.
		await session.SetPermissionsAsync(server.Remote("item"), Convert.ToInt32("755", 8), TestContext.CancellationToken);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Changing_the_permissions_of_a_link_changes_what_it_points_to()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await File.WriteAllTextAsync(server.Path("data.txt"), "x", TestContext.CancellationToken);
		File.SetUnixFileMode(server.Path("data.txt"), (UnixFileMode)Convert.ToInt32("644", 8));
		File.CreateSymbolicLink(server.Path("link"), "data.txt");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		await session.SetPermissionsAsync(server.Remote("link"), Convert.ToInt32("600", 8), TestContext.CancellationToken);

		Assert.AreEqual((UnixFileMode)Convert.ToInt32("600", 8), File.GetUnixFileMode(server.Path("data.txt")));
		Assert.IsNotNull(new FileInfo(server.Path("link")).LinkTarget, "the link is still a link");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Permissions_of_a_missing_path_are_not_found_and_an_impossible_mode_is_rejected()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await File.WriteAllTextAsync(server.Path("data.txt"), "x", TestContext.CancellationToken);
		UnixFileMode before = File.GetUnixFileMode(server.Path("data.txt"));

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpOperationException failure = await Assert.ThrowsAsync<SftpOperationException>(
			() => session.SetPermissionsAsync(server.Remote("missing"), 0x1A4, TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.NotFound, failure.Reason);

		await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.SetPermissionsAsync(server.Remote("data.txt"), -1, TestContext.CancellationToken));
		await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.SetPermissionsAsync(server.Remote("data.txt"), 0x1000, TestContext.CancellationToken));

		Assert.AreEqual(before, File.GetUnixFileMode(server.Path("data.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_modification_time_is_set_to_the_second_and_times_the_protocol_cannot_carry_are_rejected()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await File.WriteAllTextAsync(server.Path("data.txt"), "x", TestContext.CancellationToken);
		DateTime accessedBefore = File.GetLastAccessTimeUtc(server.Path("data.txt"));

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		DateTimeOffset wanted = new(2001, 2, 3, 4, 5, 6, TimeSpan.FromHours(2));
		await session.SetModifiedTimeAsync(server.Remote("data.txt"), wanted, TestContext.CancellationToken);

		Assert.AreEqual(wanted.UtcDateTime, File.GetLastWriteTimeUtc(server.Path("data.txt")));
		Assert.AreEqual(wanted, (await session.StatAsync(server.Remote("data.txt"), TestContext.CancellationToken)).Modified);

		// The protocol sets both times in one request, so the access time keeps its value, to the second.
		Assert.AreEqual(
			DateTimeOffset.FromUnixTimeSeconds(new DateTimeOffset(accessedBefore).ToUnixTimeSeconds()),
			DateTimeOffset.FromUnixTimeSeconds(new DateTimeOffset(File.GetLastAccessTimeUtc(server.Path("data.txt"))).ToUnixTimeSeconds()),
			"the access time is left as it was");

		await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
			() => session.SetModifiedTimeAsync(server.Remote("data.txt"), new DateTimeOffset(1960, 1, 1, 0, 0, 0, TimeSpan.Zero), TestContext.CancellationToken));
		await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
			() => session.SetModifiedTimeAsync(server.Remote("data.txt"), new DateTimeOffset(2200, 1, 1, 0, 0, 0, TimeSpan.Zero), TestContext.CancellationToken));

		Assert.AreEqual(wanted.UtcDateTime, File.GetLastWriteTimeUtc(server.Path("data.txt")));
	}
}
