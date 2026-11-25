// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.TestSupport;
using static FilenQ.Ftp.Tests.FtpTestHelpers;

namespace FilenQ.Ftp.Tests;

/// <summary>Creating, deleting, renaming and changing attributes on a real FTP server. The served file system is the witness.</summary>
[TestClass]
public sealed class FtpOperationsTests
{
	private static readonly FtpServerOptions s_plain = new() { Mode = FtpServerMode.Plain };
	private static readonly FtpServerOptions s_withoutMachineListing = new() { Mode = FtpServerMode.Plain, DisabledCommands = ["MLSD", "MLST"] };

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	// ------------------------------------------------------------------ folders

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_is_created()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await using FtpSession session = await server.ConnectAsync(Token);

		await session.CreateDirectoryAsync("/new folder", cancellationToken: Token);

		Assert.IsTrue(Directory.Exists(server.Path("new folder")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Creating_a_folder_that_exists_fails_unless_parents_are_created()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		Directory.CreateDirectory(server.Path("existing"));
		await File.WriteAllTextAsync(server.Path("a file"), "x", Token);
		await using FtpSession session = await server.ConnectAsync(Token);

		foreach (string name in new[] { "existing", "a file" })
		{
			FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.CreateDirectoryAsync("/" + name, cancellationToken: Token));

			Assert.AreEqual(FtpFailureReason.AlreadyExists, failure.Reason, name);
			Assert.AreEqual("/" + name, failure.Path);
		}

		// mkdir -p: a folder that is there is fine.
		await session.CreateDirectoryAsync("/existing", createParents: true, Token);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Missing_parent_folders_are_created_only_on_request()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.CreateDirectoryAsync("/a/b/c", cancellationToken: Token));

		Assert.AreEqual(FtpFailureReason.NotFound, failure.Reason);
		Assert.IsEmpty(LocalNames(server.Root));

		await session.CreateDirectoryAsync("/a/b/c", createParents: true, Token);

		Assert.IsTrue(Directory.Exists(server.Path("a/b/c")));

		// Some of the folders exist already.
		await session.CreateDirectoryAsync("/a/b/d/e", createParents: true, Token);

		Assert.IsTrue(Directory.Exists(server.Path("a/b/d/e")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_in_the_way_stops_the_creation_of_parent_folders()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await File.WriteAllTextAsync(server.Path("blocker"), "x", Token);
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.CreateDirectoryAsync("/blocker/inside/deeper", createParents: true, Token));

		Assert.AreEqual(FtpFailureReason.AlreadyExists, failure.Reason);
		CollectionAssert.AreEqual(new[] { "blocker" }, LocalNames(server.Root));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_link_in_the_way_of_parent_folders_is_taken_for_a_folder_and_the_folders_are_made_where_it_leads()
	{
		// Without machine listing the link is seen as a link: where it leads is not known to the client, and creating inside it says so if it is not a folder.
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_withoutMachineListing));
		Directory.CreateDirectory(server.Path("real"));
		File.CreateSymbolicLink(server.Path("link"), server.Path("real"));
		await using FtpSession session = await server.ConnectAsync(Token);

		await session.CreateDirectoryAsync("/link/inside/deeper", createParents: true, Token);

		Assert.IsTrue(Directory.Exists(server.Path("real/inside/deeper")));
	}

	// ------------------------------------------------------------------ delete

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_is_deleted()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await File.WriteAllTextAsync(server.Path("a.txt"), "x", Token);
		await File.WriteAllTextAsync(server.Path("b.txt"), "x", Token);
		await using FtpSession session = await server.ConnectAsync(Token);

		await session.DeleteAsync("/a.txt", cancellationToken: Token);

		CollectionAssert.AreEqual(new[] { "b.txt" }, LocalNames(server.Root));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Deleting_something_that_does_not_exist_is_not_found()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.DeleteAsync("/nothing", cancellationToken: Token));

		Assert.AreEqual(FtpFailureReason.NotFound, failure.Reason);
		Assert.AreEqual(FtpSessionState.Connected, session.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_empty_folder_is_deleted()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		Directory.CreateDirectory(server.Path("empty"));
		await using FtpSession session = await server.ConnectAsync(Token);

		await session.DeleteAsync("/empty", cancellationToken: Token);

		Assert.IsEmpty(LocalNames(server.Root));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_with_content_is_not_deleted_unless_asked_to_recursively()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		Directory.CreateDirectory(server.Path("full"));
		await File.WriteAllTextAsync(server.Path("full/a.txt"), "x", Token);
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.DeleteAsync("/full", cancellationToken: Token));

		Assert.AreNotEqual(FtpFailureReason.NotFound, failure.Reason);
		Assert.IsTrue(File.Exists(server.Path("full/a.txt")));
		Assert.AreEqual(FtpSessionState.Connected, session.State);
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_tree_is_deleted_with_everything_in_it_hidden_files_included(bool machineListing)
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(machineListing ? s_plain : s_withoutMachineListing));
		Directory.CreateDirectory(server.Path("tree/one/two"));
		Directory.CreateDirectory(server.Path("tree/.hiddenfolder"));
		await File.WriteAllTextAsync(server.Path("tree/a.txt"), "x", Token);
		await File.WriteAllTextAsync(server.Path("tree/.hidden"), "x", Token);
		await File.WriteAllTextAsync(server.Path("tree/one/b.txt"), "x", Token);
		await File.WriteAllTextAsync(server.Path("tree/one/two/c d.txt"), "x", Token);
		await File.WriteAllTextAsync(server.Path("tree/.hiddenfolder/e.txt"), "x", Token);
		await File.WriteAllTextAsync(server.Path("keep.txt"), "x", Token);
		await using FtpSession session = await server.ConnectAsync(Token);

		await session.DeleteAsync("/tree", recursive: true, Token);

		CollectionAssert.AreEqual(new[] { "keep.txt" }, LocalNames(server.Root));
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_link_inside_a_deleted_tree_is_removed_and_never_followed(bool machineListing)
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(machineListing ? s_plain : s_withoutMachineListing));
		Directory.CreateDirectory(server.Path("keep/inner"));
		await File.WriteAllTextAsync(server.Path("keep/precious.txt"), "x", Token);
		await File.WriteAllTextAsync(server.Path("keep/inner/also precious.txt"), "x", Token);
		await File.WriteAllTextAsync(server.Path("keep/.hidden precious"), "x", Token);
		Directory.CreateDirectory(server.Path("tree/sub"));
		await File.WriteAllTextAsync(server.Path("tree/a.txt"), "x", Token);
		File.CreateSymbolicLink(server.Path("tree/link to folder"), server.Path("keep"));
		File.CreateSymbolicLink(server.Path("tree/sub/link to file"), server.Path("keep/precious.txt"));
		File.CreateSymbolicLink(server.Path("tree/dangling"), server.Path("nowhere"));
		await using FtpSession session = await server.ConnectAsync(Token);

		await session.DeleteAsync("/tree", recursive: true, Token);

		Assert.IsFalse(Directory.Exists(server.Path("tree")));
		Assert.IsTrue(File.Exists(server.Path("keep/precious.txt")), "A link in the tree was followed.");
		Assert.IsTrue(File.Exists(server.Path("keep/inner/also precious.txt")));
		Assert.IsTrue(File.Exists(server.Path("keep/.hidden precious")));
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_link_to_a_folder_is_removed_itself_with_and_without_recursion(bool machineListing)
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(machineListing ? s_plain : s_withoutMachineListing));
		Directory.CreateDirectory(server.Path("keep"));
		await File.WriteAllTextAsync(server.Path("keep/precious.txt"), "x", Token);
		File.CreateSymbolicLink(server.Path("link"), server.Path("keep"));
		File.CreateSymbolicLink(server.Path("link2"), server.Path("keep"));
		await using FtpSession session = await server.ConnectAsync(Token);

		await session.DeleteAsync("/link", recursive: true, Token);
		await session.DeleteAsync("/link2", recursive: false, Token);

		CollectionAssert.AreEqual(new[] { "keep" }, LocalNames(server.Root));
		Assert.IsTrue(File.Exists(server.Path("keep/precious.txt")), "What the link pointed to was deleted.");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_path_that_names_no_entry_is_never_deleted()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		Directory.CreateDirectory(server.Path("folder"));
		await File.WriteAllTextAsync(server.Path("folder/a.txt"), "x", Token);
		await using FtpSession session = await server.ConnectAsync(Token);

		foreach (string path in new[] { "/", "/folder/.", "/folder/..", "/folder/../", "//" })
			_ = await Assert.ThrowsAsync<ArgumentException>(() => session.DeleteAsync(path, recursive: true, Token));

		Assert.IsEmpty(Received(server.Fixture, "DELE"));
		Assert.IsEmpty(Received(server.Fixture, "RMD"));
		Assert.IsTrue(File.Exists(server.Path("folder/a.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_path_with_a_line_break_is_refused_before_anything_is_sent()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await File.WriteAllTextAsync(server.Path("victim.txt"), "x", Token);
		await using FtpSession session = await server.ConnectAsync(Token);

		string[] commandsBefore = [.. server.Fixture.ReadCommands()];

		_ = await Assert.ThrowsAsync<ArgumentException>(() => session.DeleteAsync("/harmless.txt\r\nDELE /victim.txt", cancellationToken: Token));
		_ = await Assert.ThrowsAsync<ArgumentException>(() => session.CreateDirectoryAsync("/x\r\nDELE /victim.txt", cancellationToken: Token));
		_ = await Assert.ThrowsAsync<ArgumentException>(() => session.RenameAsync("/victim.txt", "/y\nDELE /victim.txt", cancellationToken: Token));
		_ = await Assert.ThrowsAsync<ArgumentException>(() => session.StatAsync("/a\rb", Token));

		Assert.IsTrue(File.Exists(server.Path("victim.txt")));
		CollectionAssert.AreEqual(commandsBefore, server.Fixture.ReadCommands().ToArray(), "Not a single command was sent.");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_tree_nested_deeper_than_the_limit_is_refused_and_the_delete_goes_no_deeper()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		string deep = string.Join('/', Enumerable.Repeat("d", FtpSession.MaxDeleteDepth + 3));
		Directory.CreateDirectory(server.Path("root/" + deep));
		await File.WriteAllTextAsync(server.Path("root/a.txt"), "x", Token);
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.DeleteAsync("/root", recursive: true, Token));

		Assert.AreEqual(FtpFailureReason.FolderTooLarge, failure.Reason);
		Assert.IsTrue(Directory.Exists(server.Path("root/" + deep)), "The delete went on below the limit.");
		Assert.AreEqual(FtpSessionState.Connected, session.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_tree_nested_exactly_as_deep_as_the_limit_is_deleted()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		string deep = string.Join('/', Enumerable.Repeat("d", FtpSession.MaxDeleteDepth));
		Directory.CreateDirectory(server.Path("root/" + deep));
		await using FtpSession session = await server.ConnectAsync(Token);

		await session.DeleteAsync("/root", recursive: true, Token);

		Assert.IsFalse(Directory.Exists(server.Path("root")), "A tree of exactly the depth that is allowed was not deleted.");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_with_more_entries_than_the_bound_is_not_deleted_with_its_content_and_nothing_of_it_is_deleted()
	{
		const int Entries = FtpOptions.MinEntriesPerFolder + 20;

		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		Directory.CreateDirectory(server.Path("big"));

		for (int i = 0; i < Entries; i++)
			await File.WriteAllTextAsync(server.Path($"big/file{i:D3}.txt"), "x", Token);

		await using FtpSession session = await FtpSession.ConnectAsync(server.Connection(), new FtpOptions { KeepAliveInterval = TimeSpan.Zero, MaxEntriesPerFolder = FtpOptions.MinEntriesPerFolder }, Token);

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.DeleteAsync("/big", recursive: true, Token));

		Assert.AreEqual(FtpFailureReason.FolderTooLarge, failure.Reason, failure.ToString());
		Assert.HasCount(Entries, Directory.GetFiles(server.Path("big")), "A folder that is too large to be read was deleted in part.");
		Assert.AreEqual(FtpSessionState.Connected, session.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_that_the_listing_of_its_parent_does_not_show_is_not_deleted_with_its_content()
	{
		// A folder that is not listed cannot be told from a link, and a link is never entered.
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Plain, HiddenFromListings = ["unlisted"] }));
		Directory.CreateDirectory(server.Path("unlisted"));
		await File.WriteAllTextAsync(server.Path("unlisted/a.txt"), "x", Token);
		await using FtpSession session = await server.ConnectAsync(Token);

		Assert.IsTrue(await session.ExistsAsync("/unlisted", Token));

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.DeleteAsync("/unlisted", recursive: true, Token));

		Assert.AreEqual(FtpFailureReason.Unsupported, failure.Reason, failure.ToString());
		Assert.IsTrue(File.Exists(server.Path("unlisted/a.txt")), "The content of a folder that the server does not list was deleted.");
		Assert.AreEqual(FtpSessionState.Connected, session.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Names_that_look_encoded_or_like_shell_commands_are_addressed_as_they_are()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		string[] names = ["100%25.txt", "a;b.txt", "a&b.txt", "50% off.txt"];

		foreach (string name in names)
			await File.WriteAllTextAsync(server.Path(name), name, Token);

		await using FtpSession session = await server.ConnectAsync(Token);

		foreach (string name in names)
		{
			Assert.IsTrue(await session.ExistsAsync("/" + name, Token), name);
			Assert.AreEqual((long)name.Length, (await session.StatAsync("/" + name, Token)).Size, name);
		}

		await session.RenameAsync("/100%25.txt", "/renamed%41.txt", cancellationToken: Token);
		await session.DeleteAsync("/a;b.txt", cancellationToken: Token);

		CollectionAssert.AreEqual(new[] { "50% off.txt", "a&b.txt", "renamed%41.txt" }, LocalNames(server.Root));
	}

	// ------------------------------------------------------------------ rename

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_and_a_folder_are_renamed_and_moved()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await File.WriteAllTextAsync(server.Path("a.txt"), "content", Token);
		Directory.CreateDirectory(server.Path("folder"));
		await File.WriteAllTextAsync(server.Path("folder/inside.txt"), "inside", Token);
		Directory.CreateDirectory(server.Path("elsewhere"));
		await using FtpSession session = await server.ConnectAsync(Token);

		await session.RenameAsync("/a.txt", "/b.txt", cancellationToken: Token);
		await session.RenameAsync("/folder", "/elsewhere/moved folder", cancellationToken: Token);

		Assert.AreEqual("content", await File.ReadAllTextAsync(server.Path("b.txt"), Token));
		Assert.AreEqual("inside", await File.ReadAllTextAsync(server.Path("elsewhere/moved folder/inside.txt"), Token));
		CollectionAssert.AreEqual(new[] { "b.txt", "elsewhere" }, LocalNames(server.Root));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Renaming_onto_an_existing_target_fails_and_changes_nothing()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await File.WriteAllTextAsync(server.Path("a.txt"), "from a", Token);
		await File.WriteAllTextAsync(server.Path("b.txt"), "from b", Token);
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.RenameAsync("/a.txt", "/b.txt", cancellationToken: Token));

		Assert.AreEqual(FtpFailureReason.AlreadyExists, failure.Reason);
		Assert.AreEqual("from a", await File.ReadAllTextAsync(server.Path("a.txt"), Token));
		Assert.AreEqual("from b", await File.ReadAllTextAsync(server.Path("b.txt"), Token));
		Assert.IsEmpty(Received(server.Fixture, "RNFR"), "The existing target was seen before the rename was begun.");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Renaming_with_overwrite_replaces_a_file_but_never_a_folder()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await File.WriteAllTextAsync(server.Path("a.txt"), "from a", Token);
		await File.WriteAllTextAsync(server.Path("b.txt"), "from b", Token);
		Directory.CreateDirectory(server.Path("folder"));
		await File.WriteAllTextAsync(server.Path("folder/inside.txt"), "inside", Token);
		await using FtpSession session = await server.ConnectAsync(Token);

		await session.RenameAsync("/a.txt", "/b.txt", overwrite: true, Token);

		Assert.IsFalse(File.Exists(server.Path("a.txt")));
		Assert.AreEqual("from a", await File.ReadAllTextAsync(server.Path("b.txt"), Token));

		await File.WriteAllTextAsync(server.Path("c.txt"), "from c", Token);

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.RenameAsync("/c.txt", "/folder", overwrite: true, Token));

		Assert.AreEqual(FtpFailureReason.AlreadyExists, failure.Reason);
		Assert.AreEqual("inside", await File.ReadAllTextAsync(server.Path("folder/inside.txt"), Token));
		Assert.AreEqual("from c", await File.ReadAllTextAsync(server.Path("c.txt"), Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Renaming_a_missing_source_or_into_a_missing_folder_is_not_found()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await File.WriteAllTextAsync(server.Path("a.txt"), "x", Token);
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpOperationException noSource = await Assert.ThrowsAsync<FtpOperationException>(() => session.RenameAsync("/nothing", "/b.txt", cancellationToken: Token));
		FtpOperationException noFolder = await Assert.ThrowsAsync<FtpOperationException>(() => session.RenameAsync("/a.txt", "/missing/b.txt", cancellationToken: Token));

		Assert.AreEqual(FtpFailureReason.NotFound, noSource.Reason);
		Assert.AreEqual(FtpFailureReason.NotFound, noFolder.Reason);
		CollectionAssert.AreEqual(new[] { "a.txt" }, LocalNames(server.Root));
		Assert.AreEqual(FtpSessionState.Connected, session.State, "Failed renames leave the conversation in order: the next call works.");
		Assert.IsTrue(await session.ExistsAsync("/a.txt", Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_rename_needs_paths_that_end_in_names()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await File.WriteAllTextAsync(server.Path("a.txt"), "x", Token);
		await using FtpSession session = await server.ConnectAsync(Token);

		_ = await Assert.ThrowsAsync<ArgumentException>(() => session.RenameAsync("/a.txt", "/", cancellationToken: Token));
		_ = await Assert.ThrowsAsync<ArgumentException>(() => session.RenameAsync("/a.txt", "/..", cancellationToken: Token));
		_ = await Assert.ThrowsAsync<ArgumentException>(() => session.RenameAsync("/", "/b.txt", cancellationToken: Token));
		_ = await Assert.ThrowsAsync<ArgumentException>(() => session.RenameAsync("/a.txt/.", "/b.txt", cancellationToken: Token));
		_ = await Assert.ThrowsAsync<ArgumentException>(() => session.RenameAsync("/a.txt", "/" + new string('n', FtpPath.MaxNameBytes + 1), cancellationToken: Token));

		Assert.IsEmpty(Received(server.Fixture, "RNFR"));
	}

	// ------------------------------------------------------------------ attributes

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Permissions_are_set_and_seen_in_a_listing_in_the_style_of_ls()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_withoutMachineListing));
		await File.WriteAllTextAsync(server.Path("a.txt"), "x", Token);
		File.SetUnixFileMode(server.Path("a.txt"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
		await using FtpSession session = await server.ConnectAsync(Token);

		await session.SetPermissionsAsync("/a.txt", Convert.ToInt32("750", 8), Token);

		Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute, File.GetUnixFileMode(server.Path("a.txt")));
		Assert.AreEqual(Convert.ToInt32("750", 8), (await session.StatAsync("/a.txt", Token)).Mode);

		await session.SetPermissionsAsync("/a.txt", Convert.ToInt32("0644", 8), Token);

		Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead, File.GetUnixFileMode(server.Path("a.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_special_bits_are_sent_too()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await File.WriteAllTextAsync(server.Path("a.txt"), "x", Token);
		await using FtpSession session = await server.ConnectAsync(Token);

		await session.SetPermissionsAsync("/a.txt", Convert.ToInt32("2755", 8), Token);

		CollectionAssert.AreEqual(new[] { "SITE CHMOD 2755 /a.txt" }, Received(server.Fixture, "SITE"));
		Assert.IsTrue(File.GetUnixFileMode(server.Path("a.txt")).HasFlag(UnixFileMode.SetGroup), "setgid was not set");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_mode_beyond_twelve_bits_is_refused_before_anything_is_sent()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await File.WriteAllTextAsync(server.Path("a.txt"), "x", Token);
		await using FtpSession session = await server.ConnectAsync(Token);

		_ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.SetPermissionsAsync("/a.txt", 0x1000, Token));
		_ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.SetPermissionsAsync("/a.txt", -1, Token));

		Assert.IsEmpty(Received(server.Fixture, "SITE"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_without_site_chmod_says_so_and_a_missing_file_is_not_found()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Plain, DisabledCommands = ["SITE CHMOD"] }));
		await File.WriteAllTextAsync(server.Path("a.txt"), "x", Token);
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.SetPermissionsAsync("/a.txt", Convert.ToInt32("600", 8), Token));

		Assert.AreEqual(FtpFailureReason.Unsupported, failure.Reason);
		Assert.AreEqual(FtpSessionState.Connected, session.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Changing_the_permissions_of_a_missing_file_is_not_found()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.SetPermissionsAsync("/nothing", Convert.ToInt32("600", 8), Token));

		Assert.AreEqual(FtpFailureReason.NotFound, failure.Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_modification_time_is_set_to_the_second_in_utc()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await File.WriteAllTextAsync(server.Path("a.txt"), "x", Token);
		await using FtpSession session = await server.ConnectAsync(Token);

		await session.SetModifiedTimeAsync("/a.txt", new DateTimeOffset(2021, 3, 4, 5, 6, 7, TimeSpan.FromHours(2)), Token);

		Assert.AreEqual(new DateTime(2021, 3, 4, 3, 6, 7, DateTimeKind.Utc), File.GetLastWriteTimeUtc(server.Path("a.txt")));
		Assert.AreEqual(new DateTimeOffset(2021, 3, 4, 3, 6, 7, TimeSpan.Zero), (await session.StatAsync("/a.txt", Token)).Modified);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_without_mfmt_is_not_asked_and_a_time_before_1970_is_refused()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Plain, DisabledCommands = ["MFMT"] }));
		await File.WriteAllTextAsync(server.Path("a.txt"), "x", Token);
		await using FtpSession session = await server.ConnectAsync(Token);

		Assert.IsFalse(session.Features.HasFlag(FtpServerFeatures.SetModifiedTime));

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.SetModifiedTimeAsync("/a.txt", DateTimeOffset.UtcNow, Token));

		Assert.AreEqual(FtpFailureReason.Unsupported, failure.Reason);
		Assert.IsEmpty(Received(server.Fixture, "MFMT"));
		_ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.SetModifiedTimeAsync("/a.txt", new DateTimeOffset(1969, 12, 31, 0, 0, 0, TimeSpan.Zero), Token));
	}

	// ------------------------------------------------------------------ what the account may do

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_account_that_may_only_read_is_refused_every_change_and_nothing_changes()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Plain, Permissions = "elr" }));
		await File.WriteAllTextAsync(server.Path("a.txt"), "x", Token);
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpOperationException mkdir = await Assert.ThrowsAsync<FtpOperationException>(() => session.CreateDirectoryAsync("/new", cancellationToken: Token));
		FtpOperationException delete = await Assert.ThrowsAsync<FtpOperationException>(() => session.DeleteAsync("/a.txt", cancellationToken: Token));
		FtpOperationException rename = await Assert.ThrowsAsync<FtpOperationException>(() => session.RenameAsync("/a.txt", "/b.txt", cancellationToken: Token));

		Assert.AreEqual(FtpFailureReason.PermissionDenied, mkdir.Reason);
		Assert.AreEqual(FtpFailureReason.PermissionDenied, delete.Reason);
		Assert.AreEqual(FtpFailureReason.PermissionDenied, rename.Reason);
		CollectionAssert.AreEqual(new[] { "a.txt" }, LocalNames(server.Root));
		Assert.AreEqual(FtpSessionState.Connected, session.State);
		Assert.AreEqual(1, (await session.ListAsync("/", Token).ReadAsync(Token)).Count);
	}

	// ------------------------------------------------------------------ cancellation

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_call_with_a_token_that_is_canceled_already_sends_nothing()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await using FtpSession session = await server.ConnectAsync(Token);
		string[] before = [.. server.Fixture.ReadCommands()];

		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => session.CreateDirectoryAsync("/never", cancellationToken: canceled.Token));
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => session.DeleteAsync("/never", cancellationToken: canceled.Token));
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => session.StatAsync("/never", canceled.Token));

		CollectionAssert.AreEqual(before, server.Fixture.ReadCommands().ToArray());
		Assert.AreEqual(FtpSessionState.Connected, session.State);
	}
}
