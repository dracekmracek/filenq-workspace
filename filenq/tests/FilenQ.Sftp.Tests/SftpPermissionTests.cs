// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles;
using FilenQ.TestSupport;
using Microsoft.Extensions.Logging;
using static FilenQ.Sftp.Tests.SftpTestHelpers;

namespace FilenQ.Sftp.Tests;

/// <summary>
/// Changing the permissions of one item and of a whole tree on a real SFTP server. The served file system is the witness: every expectation is read back from it with
/// ordinary file APIs, and the starting point of each test is written with them.
/// </summary>
[TestClass]
public sealed class SftpPermissionTests
{
	/// <summary>One item of a tree to build: where, whether it is a folder, and its mode.</summary>
	private sealed record Item(string Relative, bool Folder, string Octal);

	public TestContext TestContext { get; set; } = null!;

	/// <summary>A test that needs a folder that its owner cannot read means nothing for an account that file modes do not bind (root): it says so, and the gate that wants every test to run then fails, as it should.</summary>
	private static void RequireAccountBoundByFileModes()
	{
		if (Environment.IsPrivilegedProcess)
			Assert.Inconclusive("The account that runs the tests is not bound by file modes (it is root), and this test needs a folder that it cannot read or search.");
	}

	private static UnixFileMode Mode(string octal)
		=> (UnixFileMode)Convert.ToInt32(octal, 8);

	private static int Oct(string octal)
		=> Convert.ToInt32(octal, 8);

	private static string Octal(UnixFileMode mode)
		=> Convert.ToString((int)mode, 8);

	private static Item File_(string relative, string octal)
		=> new(relative, false, octal);

	private static Item Folder(string relative, string octal)
		=> new(relative, true, octal);

	/// <summary>Builds the items: all of them first with the usual modes, then the wanted modes from the deepest up, so that a folder can be made unreadable after its content is in it.</summary>
	private async Task BuildAsync(SftpServer server, params Item[] items)
	{
		foreach (Item item in items.OrderBy(static i => Depth(i.Relative)))
		{
			string path = server.Path(item.Relative);

			if (item.Folder)
				_ = Directory.CreateDirectory(path);
			else
				await File.WriteAllTextAsync(path, "x", TestContext.CancellationToken);
		}

		foreach (Item item in items.OrderByDescending(static i => Depth(i.Relative)))
			File.SetUnixFileMode(server.Path(item.Relative), Mode(item.Octal));
	}

	private static int Depth(string relative)
		=> relative.Count(static c => c is '/');

	/// <summary>The modes of everything under <paramref name="folder"/> (and of the folder), keyed by the path relative to the served folder. Links are left out: reading them would follow them.</summary>
	private static Dictionary<string, UnixFileMode> Snapshot(SftpServer server, string folder)
	{
		Dictionary<string, UnixFileMode> modes = [];

		void Visit(string path)
		{
			modes[Path.GetRelativePath(server.Root, path)] = File.GetUnixFileMode(path);

			if (!Directory.Exists(path))
				return;

			foreach (string child in Directory.EnumerateFileSystemEntries(path))
			{
				if (new FileInfo(child).LinkTarget is null)
					Visit(child);
			}
		}

		Visit(server.Path(folder));

		return modes;
	}

	/// <summary>Gives everything back its owner, so that the test folder can be deleted, whatever the test did to it.</summary>
	private static void MakeDeletable(string path)
	{
		if (!Directory.Exists(path))
			return;

		File.SetUnixFileMode(path, Mode("700"));

		foreach (string child in Directory.EnumerateFileSystemEntries(path))
		{
			if (new FileInfo(child).LinkTarget is null)
				MakeDeletable(child);
		}
	}

	private static Item[] MixedTree()
		=>
		[
			Folder("tree", "775"),
			File_("tree/a.txt", "664"),
			File_("tree/run.sh", "775"),
			File_("tree/readonly.txt", "444"),
			File_("tree/.hidden", "660"),
			File_("tree/-dash and 'quote' ž ů.txt", "664"),
			Folder("tree/sub", "775"),
			File_("tree/sub/b.txt", "664"),
			Folder("tree/sub/deep", "775"),
			File_("tree/sub/deep/c.txt", "660"),
			Folder("tree/empty", "770"),
		];

	// ------------------------------------------------------------------ one item

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_is_given_the_exact_mode()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(server, File_("one.txt", "666"));
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		PermissionChangeResult result = await session.ChangePermissionsAsync(server.Remote("one.txt"), PermissionChange.Exact(Oct("640")), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(Mode("640"), File.GetUnixFileMode(server.Path("one.txt")));
		Assert.AreEqual(1, result.Changed);
		Assert.AreEqual(0, result.Unchanged);
		Assert.AreEqual(1, result.Visited);
		Assert.IsTrue(result.Succeeded);
		Assert.IsEmpty(result.Failures);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_has_the_mode_already_is_counted_so_and_stays()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(server, File_("one.txt", "644"));
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		PermissionChangeResult result = await session.ChangePermissionsAsync(server.Remote("one.txt"), PermissionChange.Exact(Oct("644")), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(Mode("644"), File.GetUnixFileMode(server.Path("one.txt")));
		Assert.AreEqual(0, result.Changed);
		Assert.AreEqual(1, result.Unchanged);
		Assert.AreEqual(1, result.Visited);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_change_that_does_nothing_changes_nothing_in_a_tree()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(server, MixedTree());
		Dictionary<string, UnixFileMode> before = Snapshot(server, "tree");
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		PermissionChangeResult result = await session.ChangePermissionsAsync(
			server.Remote("tree"),
			PermissionChange.None,
			new PermissionChangeOptions { Recursive = true },
			cancellationToken: TestContext.CancellationToken);

		CollectionAssert.AreEquivalent(before.ToList(), Snapshot(server, "tree").ToList());
		Assert.AreEqual(0, result.Changed);
		Assert.AreEqual(before.Count, result.Unchanged);
		Assert.IsTrue(result.Succeeded);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Without_recursion_only_the_folder_itself_is_changed()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(server, MixedTree());
		Dictionary<string, UnixFileMode> before = Snapshot(server, "tree");
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		PermissionChangeResult result = await session.ChangePermissionsAsync(server.Remote("tree"), PermissionChange.Of(0, Oct("020")), cancellationToken: TestContext.CancellationToken);

		Dictionary<string, UnixFileMode> after = Snapshot(server, "tree");

		Assert.AreEqual(Mode("755"), after["tree"]);
		Assert.AreEqual(1, result.Changed);
		Assert.AreEqual(1, result.Visited);

		foreach ((string path, UnixFileMode mode) in before.Where(static pair => pair.Key != "tree"))
			Assert.AreEqual(mode, after[path], path);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_with_the_recursive_flag_off_is_not_entered_even_when_its_content_would_be_a_target()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(server, MixedTree());
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		PermissionChangeResult result = await session.ChangePermissionsAsync(
			server.Remote("tree"),
			PermissionChange.Exact(Oct("700")),
			new PermissionChangeOptions { Recursive = false, Targets = PermissionTargets.All },
			cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(Mode("664"), File.GetUnixFileMode(server.Path("tree/a.txt")));
		Assert.AreEqual(1, result.Visited);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_with_the_recursive_flag_is_only_the_file()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(server, File_("one.txt", "666"), File_("two.txt", "666"));
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		PermissionChangeResult result = await session.ChangePermissionsAsync(
			server.Remote("one.txt"),
			PermissionChange.Exact(Oct("600")),
			new PermissionChangeOptions { Recursive = true, Targets = PermissionTargets.Folders },
			cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(Mode("600"), File.GetUnixFileMode(server.Path("one.txt")), "the item that was named is changed, whatever the targets say");
		Assert.AreEqual(Mode("666"), File.GetUnixFileMode(server.Path("two.txt")));
		Assert.AreEqual(1, result.Changed);
	}

	// ------------------------------------------------------------------ trees

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_change_of_a_whole_tree_leaves_the_bits_it_does_not_mention_and_is_the_same_the_second_time()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(server, MixedTree());
		Dictionary<string, UnixFileMode> before = Snapshot(server, "tree");
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		// Take the write bit from the group, everywhere.
		PermissionChange change = PermissionChange.Of(0, Oct("020"));
		PermissionChangeOptions options = new() { Recursive = true };

		PermissionChangeResult first = await session.ChangePermissionsAsync(server.Remote("tree"), change, options, cancellationToken: TestContext.CancellationToken);

		Dictionary<string, UnixFileMode> after = Snapshot(server, "tree");

		Assert.HasCount(before.Count, after);

		foreach ((string path, UnixFileMode mode) in before)
			Assert.AreEqual(Octal(mode & ~Mode("020")), Octal(after[path]), path);

		int hadTheBit = before.Values.Count(static mode => (mode & Mode("020")) != 0);

		Assert.AreEqual(hadTheBit, first.Changed);
		Assert.AreEqual(before.Count - hadTheBit, first.Unchanged);
		Assert.AreEqual(before.Count, first.Visited);
		Assert.IsTrue(first.Succeeded);
		Assert.AreEqual(0, first.LinksSkipped + first.OthersSkipped);

		PermissionChangeResult second = await session.ChangePermissionsAsync(server.Remote("tree"), change, options, cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(0, second.Changed, "nothing is left to change, and nothing is sent");
		Assert.AreEqual(before.Count, second.Unchanged);
		CollectionAssert.AreEquivalent(after.ToList(), Snapshot(server, "tree").ToList());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	[DataRow(PermissionTargets.Files)]
	[DataRow(PermissionTargets.Folders)]
	[DataRow(PermissionTargets.All)]
	[DataRow(PermissionTargets.None)]
	public async Task The_targets_say_which_items_inside_the_folder_are_changed_and_the_named_folder_always_is(PermissionTargets targets)
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(
			server,
			Folder("tree", "777"),
			File_("tree/a.txt", "777"),
			Folder("tree/sub", "777"),
			File_("tree/sub/b.txt", "777"),
			Folder("tree/sub/deep", "777"),
			File_("tree/sub/deep/c.txt", "777"));
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		PermissionChangeResult result = await session.ChangePermissionsAsync(
			server.Remote("tree"),
			PermissionChange.Of(0, Oct("022")),
			new PermissionChangeOptions { Recursive = true, Targets = targets },
			cancellationToken: TestContext.CancellationToken);

		Dictionary<string, UnixFileMode> after = Snapshot(server, "tree");
		bool files = targets.HasFlag(PermissionTargets.Files);
		bool folders = targets.HasFlag(PermissionTargets.Folders);

		Assert.AreEqual(Mode("755"), after["tree"], "the named folder");

		foreach (string folder in new[] { "tree/sub", "tree/sub/deep" })
			Assert.AreEqual(folders ? Mode("755") : Mode("777"), after[folder.Replace('/', Path.DirectorySeparatorChar)], folder);

		foreach (string file in new[] { "tree/a.txt", "tree/sub/b.txt", "tree/sub/deep/c.txt" })
			Assert.AreEqual(files ? Mode("755") : Mode("777"), after[file.Replace('/', Path.DirectorySeparatorChar)], file);

		int expected = 1 + (files ? 3 : 0) + (folders ? 2 : 0);

		Assert.AreEqual(expected, result.Changed);
		Assert.AreEqual(expected, result.Visited, "what is not a target is not looked at");
		Assert.IsTrue(result.Succeeded);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Execute_bits_where_useful_make_folders_and_programs_traversable_and_leave_plain_files_alone()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(
			server,
			Folder("tree", "700"),
			File_("tree/a.txt", "666"),
			File_("tree/run.sh", "700"),
			Folder("tree/sub", "700"),
			File_("tree/sub/b.txt", "600"),
			File_("tree/sub/tool", "711"));
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		// chmod -R u=rwX,go=rX
		PermissionChangeResult result = await session.ChangePermissionsAsync(
			server.Remote("tree"),
			PermissionChange.Exact(Oct("755")).WithExecuteWhereUseful(),
			new PermissionChangeOptions { Recursive = true },
			cancellationToken: TestContext.CancellationToken);

		Dictionary<string, UnixFileMode> after = Snapshot(server, "tree");

		Assert.AreEqual(Mode("755"), after["tree"]);
		Assert.AreEqual(Mode("644"), after[Path.Combine("tree", "a.txt")]);
		Assert.AreEqual(Mode("755"), after[Path.Combine("tree", "run.sh")]);
		Assert.AreEqual(Mode("755"), after[Path.Combine("tree", "sub")]);
		Assert.AreEqual(Mode("644"), after[Path.Combine("tree", "sub", "b.txt")]);
		Assert.AreEqual(Mode("755"), after[Path.Combine("tree", "sub", "tool")]);
		Assert.AreEqual(6, result.Visited);
		Assert.IsTrue(result.Succeeded);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Hostile_looking_names_and_hidden_files_are_changed_like_any_other()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(
			server,
			Folder("tree", "755"),
			File_("tree/-rf", "666"),
			File_("tree/a b", "666"),
			File_("tree/.hidden", "666"),
			File_("tree/it's \"quoted\"", "666"),
			File_("tree/$HOME;echo", "666"),
			File_("tree/příliš žluťoučký", "666"),
			File_("tree/--", "666"));
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		PermissionChangeResult result = await session.ChangePermissionsAsync(
			server.Remote("tree"),
			PermissionChange.Of(0, Oct("026")),
			new PermissionChangeOptions { Recursive = true, Targets = PermissionTargets.Files },
			cancellationToken: TestContext.CancellationToken);

		foreach (string name in Directory.EnumerateFiles(server.Path("tree")).Select(static p => Path.GetFileName(p)))
			Assert.AreEqual(Mode("640"), File.GetUnixFileMode(server.Path("tree/" + name)), name);

		Assert.AreEqual(8, result.Changed, "the folder and the seven files");
		Assert.IsTrue(result.Succeeded);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_big_tree_is_changed_completely()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		List<Item> items = [Folder("tree", "755")];

		for (int folder = 0; folder < 6; folder++)
		{
			items.Add(Folder($"tree/d{folder}", "755"));

			for (int file = 0; file < 100; file++)
				items.Add(File_($"tree/d{folder}/f{file:000}.txt", "666"));
		}

		await BuildAsync(server, [.. items]);
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken, progressInterval: TimeSpan.FromSeconds(1));

		PermissionChangeResult result = await session.ChangePermissionsAsync(
			server.Remote("tree"),
			PermissionChange.Of(0, Oct("066")),
			new PermissionChangeOptions { Recursive = true, Targets = PermissionTargets.Files },
			cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(601, result.Changed, "600 files and the named folder");
		Assert.IsTrue(result.Succeeded);

		foreach (string path in Directory.EnumerateFiles(server.Path("tree"), "*.txt", SearchOption.AllDirectories))
			Assert.AreEqual(Mode("600"), File.GetUnixFileMode(path), path);

		Assert.AreEqual(Mode("711"), File.GetUnixFileMode(server.Path("tree")), "the named folder is changed whatever the targets say: it loses the read bits of the group and the others");
	}

	// ------------------------------------------------------------------ links and special files

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Links_inside_a_tree_are_never_followed_or_changed()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory outside = new("filenq-outside");
		string outsideFile = outside.Combine("file.txt");
		string outsideFolder = outside.Combine("folder");
		string outsideInner = Path.Combine(outsideFolder, "inner.txt");

		await File.WriteAllTextAsync(outsideFile, "x", TestContext.CancellationToken);
		_ = Directory.CreateDirectory(outsideFolder);
		await File.WriteAllTextAsync(outsideInner, "x", TestContext.CancellationToken);
		File.SetUnixFileMode(outsideFile, Mode("644"));
		File.SetUnixFileMode(outsideInner, Mode("644"));
		File.SetUnixFileMode(outsideFolder, Mode("755"));

		await BuildAsync(server, Folder("tree", "755"), File_("tree/own.txt", "644"));
		File.CreateSymbolicLink(server.Path("tree/to-file"), outsideFile);
		File.CreateSymbolicLink(server.Path("tree/to-folder"), outsideFolder);
		File.CreateSymbolicLink(server.Path("tree/dangling"), server.Path("tree/nowhere"));
		File.CreateSymbolicLink(server.Path("tree/up"), "..");
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		PermissionChangeResult result = await session.ChangePermissionsAsync(
			server.Remote("tree"),
			PermissionChange.Of(0, Oct("077")),
			new PermissionChangeOptions { Recursive = true },
			cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(Mode("644"), File.GetUnixFileMode(outsideFile));
		Assert.AreEqual(Mode("755"), File.GetUnixFileMode(outsideFolder));
		Assert.AreEqual(Mode("644"), File.GetUnixFileMode(outsideInner));
		Assert.AreEqual(Mode("600"), File.GetUnixFileMode(server.Path("tree/own.txt")));
		Assert.AreEqual(Mode("700"), File.GetUnixFileMode(server.Path("tree")));
		Assert.AreEqual(4, result.LinksSkipped);
		Assert.AreEqual(2, result.Changed);
		Assert.AreEqual(6, result.Visited);
		Assert.IsTrue(result.Succeeded);

		foreach (string link in new[] { "to-file", "to-folder", "dangling", "up" })
			Assert.IsNotNull(new FileInfo(server.Path("tree/" + link)).LinkTarget, link + " is still a link");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_link_that_is_the_item_changes_what_it_points_to()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(server, Folder("real", "755"), File_("real/inner.txt", "644"));
		File.CreateSymbolicLink(server.Path("link"), "real");
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		PermissionChangeResult result = await session.ChangePermissionsAsync(
			server.Remote("link"),
			PermissionChange.Exact(Oct("700")),
			cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(Mode("700"), File.GetUnixFileMode(server.Path("real")), "chmod follows a link that is named");
		Assert.AreEqual(Mode("644"), File.GetUnixFileMode(server.Path("real/inner.txt")), "and the change is not recursive, so nothing inside is changed");
		Assert.AreEqual(1, result.Changed);
		Assert.AreEqual(0, result.LinksSkipped);
		Assert.AreEqual(1, result.Visited);
		Assert.IsNotNull(new FileInfo(server.Path("link")).LinkTarget);

		// The same again: what it points to has the mode, so there is nothing to do.
		PermissionChangeResult again = await session.ChangePermissionsAsync(server.Remote("link"), PermissionChange.Exact(Oct("700")), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(0, again.Changed);
		Assert.AreEqual(1, again.Unchanged);

		MakeDeletable(server.Path("real"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_link_to_a_folder_that_is_the_item_is_entered_when_the_change_is_recursive()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(
			server,
			Folder("real", "755"),
			File_("real/inner.txt", "644"),
			Folder("real/sub", "755"),
			File_("real/sub/deep.txt", "644"));
		File.CreateSymbolicLink(server.Path("link"), "real");
		File.CreateSymbolicLink(server.Path("real/inside"), server.Path("real/inner.txt"));
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		PermissionChangeResult result = await session.ChangePermissionsAsync(
			server.Remote("link"),
			PermissionChange.Of(0, Oct("077")),
			new PermissionChangeOptions { Recursive = true },
			cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(Mode("700"), File.GetUnixFileMode(server.Path("real")), "the folder that the link leads to is the item");
		Assert.AreEqual(Mode("600"), File.GetUnixFileMode(server.Path("real/inner.txt")));
		Assert.AreEqual(Mode("700"), File.GetUnixFileMode(server.Path("real/sub")));
		Assert.AreEqual(Mode("600"), File.GetUnixFileMode(server.Path("real/sub/deep.txt")));
		Assert.AreEqual(4, result.Changed);
		Assert.AreEqual(1, result.LinksSkipped, "a link inside it is still not followed");
		Assert.AreEqual(5, result.Visited);
		Assert.IsTrue(result.Succeeded);
		Assert.IsNotNull(new FileInfo(server.Path("link")).LinkTarget, "the link is still a link");
		Assert.IsNotNull(new FileInfo(server.Path("real/inside")).LinkTarget);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_link_to_a_file_that_is_the_item_changes_the_file_also_when_the_change_is_recursive()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(server, File_("real.txt", "644"));
		File.CreateSymbolicLink(server.Path("link.txt"), "real.txt");
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		PermissionChangeResult result = await session.ChangePermissionsAsync(
			server.Remote("link.txt"),
			PermissionChange.Exact(Oct("600")),
			new PermissionChangeOptions { Recursive = true },
			cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(Mode("600"), File.GetUnixFileMode(server.Path("real.txt")));
		Assert.AreEqual(1, result.Changed);
		Assert.AreEqual(1, result.Visited);
		Assert.IsNotNull(new FileInfo(server.Path("link.txt")).LinkTarget);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_link_that_leads_to_the_root_of_the_server_is_not_entered()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		File.CreateSymbolicLink(server.Path("to-root"), "/");
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		// Nothing could be written whatever happens: the change is empty and no item is a target. If the refusal were missing, the walk would list the whole file system, which the token ends.
		using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		limit.CancelAfter(TimeSpan.FromSeconds(3));

		_ = await Assert.ThrowsExactlyAsync<ArgumentException>(() => session.ChangePermissionsAsync(
			server.Remote("to-root"),
			PermissionChange.None,
			new PermissionChangeOptions { Recursive = true, Targets = PermissionTargets.None },
			cancellationToken: limit.Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_link_to_a_folder_that_is_the_item_is_a_folder_for_the_execute_bits_where_they_are_useful()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(server, Folder("real", "600"));
		File.CreateSymbolicLink(server.Path("link"), "real");

		try
		{
			await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

			// chmod u+X on the link, without the recursive flag: what the link leads to is a folder, and a folder gets the bit.
			PermissionChangeResult result = await session.ChangePermissionsAsync(
				server.Remote("link"),
				PermissionChange.Of(Oct("100"), 0).WithExecuteWhereUseful(),
				cancellationToken: TestContext.CancellationToken);

			Assert.AreEqual(Mode("700"), File.GetUnixFileMode(server.Path("real")));
			Assert.AreEqual(1, result.Changed);
		}
		finally
		{
			MakeDeletable(server.Path("real"));
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_paths_of_failures_name_the_real_folder_in_the_usual_form_however_the_item_was_given()
	{
		RequireAccountBoundByFileModes();
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(server, Folder("real", "755"), Folder("real/closed", "000"), File_("real/x.txt", "644"));
		File.CreateSymbolicLink(server.Path("link"), "real");

		try
		{
			await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
			PermissionChangeOptions recursive = new() { Recursive = true };

			// Nothing in this change can make the folder readable, so it is one failure every time.
			PermissionChange change = PermissionChange.Of(0, Oct("001"));

			PermissionChangeResult throughLink = await session.ChangePermissionsAsync(server.Remote("link"), change, recursive, cancellationToken: TestContext.CancellationToken);

			// The server's own name for the folder (on a Mac the temporary folder is behind a link, so it differs from the name the test gave).
			string real = session.RawClient.Get(server.Remote("real")).FullName;

			Assert.AreEqual(real + "/closed", throughLink.Failures.Single().Path, "the walk starts from the real folder and never meets the link again");

			string untidy = "/" + server.Remote("real")[1..].Replace("/", "//", StringComparison.Ordinal) + "/";
			PermissionChangeResult untidyPath = await session.ChangePermissionsAsync(untidy, change, recursive, cancellationToken: TestContext.CancellationToken);

			Assert.AreEqual(server.Remote("real/closed"), untidyPath.Failures.Single().Path, "doubled separators are collapsed before the walk starts");
		}
		finally
		{
			MakeDeletable(server.Path("real"));
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_link_that_points_nowhere_is_one_failure()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		File.CreateSymbolicLink(server.Path("dangling"), "nowhere");
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		PermissionChangeResult result = await session.ChangePermissionsAsync(server.Remote("dangling"), PermissionChange.Exact(Oct("600")), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual(server.Remote("dangling"), result.Failures.Single().Path);
		Assert.AreEqual(SftpFailureReason.NotFound, ((SftpOperationException)result.Failures.Single().Error).Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_pipe_is_never_touched()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());

		if (!File.Exists("/usr/bin/mkfifo"))
			Assert.Inconclusive("mkfifo is not at /usr/bin/mkfifo.");

		await BuildAsync(server, Folder("tree", "755"), File_("tree/file", "666"));
		await ManagedProcess.RunAsync("/usr/bin/mkfifo", [server.Path("tree/pipe")], TimeSpan.FromSeconds(10));
		File.SetUnixFileMode(server.Path("tree/pipe"), Mode("666"));
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		PermissionChangeResult result = await session.ChangePermissionsAsync(
			server.Remote("tree"),
			PermissionChange.Of(0, Oct("077")),
			new PermissionChangeOptions { Recursive = true },
			cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(Mode("666"), File.GetUnixFileMode(server.Path("tree/pipe")));
		Assert.AreEqual(Mode("600"), File.GetUnixFileMode(server.Path("tree/file")));
		Assert.AreEqual(1, result.OthersSkipped);
		Assert.AreEqual(2, result.Changed);
	}

	// ------------------------------------------------------------------ folders that cannot be read

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_that_cannot_be_read_is_changed_first_so_that_it_can_be()
	{
		RequireAccountBoundByFileModes();
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(
			server,
			Folder("locked", "000"),
			File_("locked/inner.txt", "444"),
			Folder("locked/sub", "500"),
			File_("locked/sub/f.txt", "400"));

		try
		{
			await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

			// chmod -R u+rwX on a folder that has no permissions at all.
			PermissionChangeResult result = await session.ChangePermissionsAsync(
				server.Remote("locked"),
				PermissionChange.Of(Oct("600"), 0, Oct("100")),
				new PermissionChangeOptions { Recursive = true },
				cancellationToken: TestContext.CancellationToken);

			Assert.IsTrue(result.Succeeded, string.Join("; ", result.Failures.Select(static f => f.Path + " " + f.Error.Message)));
			Assert.AreEqual(Mode("700"), File.GetUnixFileMode(server.Path("locked")));
			Assert.AreEqual(Mode("644"), File.GetUnixFileMode(server.Path("locked/inner.txt")));
			Assert.AreEqual(Mode("700"), File.GetUnixFileMode(server.Path("locked/sub")));
			Assert.AreEqual(Mode("600"), File.GetUnixFileMode(server.Path("locked/sub/f.txt")));
			Assert.AreEqual(4, result.Visited, "every item counts once, also the folder that was changed first");
			Assert.AreEqual(4, result.Changed);
			Assert.AreEqual(0, result.Unchanged);
		}
		finally
		{
			MakeDeletable(server.Path("locked"));
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_inside_the_tree_that_cannot_be_read_is_changed_first_too()
	{
		RequireAccountBoundByFileModes();
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(
			server,
			Folder("tree", "755"),
			File_("tree/a.txt", "600"),
			Folder("tree/locked", "000"),
			File_("tree/locked/inner.txt", "600"));

		try
		{
			await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

			PermissionChangeResult result = await session.ChangePermissionsAsync(
				server.Remote("tree"),
				PermissionChange.Of(Oct("700"), 0),
				new PermissionChangeOptions { Recursive = true },
				cancellationToken: TestContext.CancellationToken);

			Assert.IsTrue(result.Succeeded, string.Join("; ", result.Failures.Select(static f => f.Path + " " + f.Error.Message)));
			Assert.AreEqual(Mode("700"), File.GetUnixFileMode(server.Path("tree/locked")));
			Assert.AreEqual(Mode("700"), File.GetUnixFileMode(server.Path("tree/locked/inner.txt")));
			Assert.AreEqual(Mode("700"), File.GetUnixFileMode(server.Path("tree/a.txt")));
			Assert.AreEqual(4, result.Visited);
		}
		finally
		{
			MakeDeletable(server.Path("tree"));
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_that_stays_unreadable_is_one_failure_and_the_rest_goes_on()
	{
		RequireAccountBoundByFileModes();
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(
			server,
			Folder("tree", "777"),
			File_("tree/x.txt", "777"),
			Folder("tree/closed", "000"),
			File_("tree/closed/hidden.txt", "777"),
			Folder("tree/open", "777"),
			File_("tree/open/y.txt", "777"));

		try
		{
			await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
			List<PermissionChangeProgress> reports = [];

			// Nothing in this change can make the folder readable.
			PermissionChangeResult result = await session.ChangePermissionsAsync(
				server.Remote("tree"),
				PermissionChange.Of(0, Oct("001")),
				new PermissionChangeOptions { Recursive = true },
				new SyncProgress<PermissionChangeProgress>(reports.Add),
				TestContext.CancellationToken);

			Assert.AreEqual(new PermissionChangeProgress(5, 4, 1), reports[^1], "a failure is an item that was looked at, and the report says how many failed");
			Assert.IsFalse(result.Succeeded);
			Assert.AreEqual(1, result.FailuresTotal);
			Assert.AreEqual(server.Remote("tree/closed"), result.Failures.Single().Path);

			SftpOperationException error = Assert.IsInstanceOfType<SftpOperationException>(result.Failures.Single().Error);
			Assert.AreEqual(SftpFailureReason.PermissionDenied, error.Reason);

			Assert.AreEqual(Mode("776"), File.GetUnixFileMode(server.Path("tree/x.txt")));
			Assert.AreEqual(Mode("776"), File.GetUnixFileMode(server.Path("tree/open")));
			Assert.AreEqual(Mode("776"), File.GetUnixFileMode(server.Path("tree/open/y.txt")));
			Assert.AreEqual(Mode("776"), File.GetUnixFileMode(server.Path("tree")));
			Assert.AreEqual(Mode("000"), File.GetUnixFileMode(server.Path("tree/closed")));
			Assert.AreEqual(5, result.Visited, "the unreadable folder counts once and what is inside it is not reached");
			Assert.AreEqual(4, result.Changed);
		}
		finally
		{
			MakeDeletable(server.Path("tree"));
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_that_is_no_target_is_not_changed_to_be_read_and_stays_one_failure()
	{
		RequireAccountBoundByFileModes();
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(
			server,
			Folder("tree", "755"),
			File_("tree/a.txt", "600"),
			Folder("tree/locked", "000"),
			File_("tree/locked/inner.txt", "600"));

		try
		{
			await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

			// The change of the test before the last one, which makes the folder readable there; here folders are not among the targets.
			PermissionChangeResult result = await session.ChangePermissionsAsync(
				server.Remote("tree"),
				PermissionChange.Of(Oct("700"), 0),
				new PermissionChangeOptions { Recursive = true, Targets = PermissionTargets.Files },
				cancellationToken: TestContext.CancellationToken);

			Assert.AreEqual(Mode("000"), File.GetUnixFileMode(server.Path("tree/locked")), "a folder that is no target is not changed, not even to be read");
			Assert.AreEqual(Mode("700"), File.GetUnixFileMode(server.Path("tree/a.txt")));
			Assert.AreEqual(1, result.FailuresTotal);
			Assert.AreEqual(server.Remote("tree/locked"), result.Failures.Single().Path);
			Assert.AreEqual(SftpFailureReason.PermissionDenied, Assert.IsInstanceOfType<SftpOperationException>(result.Failures.Single().Error).Reason);
			Assert.AreEqual(1, result.Changed);
			Assert.AreEqual(1, result.Unchanged, "the named folder has the bits of its owner already");
			Assert.AreEqual(3, result.Visited);
		}
		finally
		{
			MakeDeletable(server.Path("tree"));
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Every_failure_is_counted_but_only_the_first_thousand_are_kept()
	{
		RequireAccountBoundByFileModes();
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		const int Closed = 1001;
		_ = Directory.CreateDirectory(server.Path("tree"));

		for (int i = 0; i < Closed; i++)
			_ = Directory.CreateDirectory(server.Path($"tree/closed{i:0000}"));

		for (int i = 0; i < Closed; i++)
			File.SetUnixFileMode(server.Path($"tree/closed{i:0000}"), Mode("000"));

		try
		{
			await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

			PermissionChangeResult result = await session.ChangePermissionsAsync(
				server.Remote("tree"),
				PermissionChange.Of(0, Oct("001")),
				new PermissionChangeOptions { Recursive = true, Targets = PermissionTargets.Files },
				cancellationToken: TestContext.CancellationToken);

			Assert.AreEqual(Closed, result.FailuresTotal, "all of them are counted");
			Assert.HasCount(1000, result.Failures, "and the first thousand are kept, which is what the type promises");
			Assert.AreEqual(1, result.Changed, "the named folder");
			Assert.AreEqual(Closed + 1, result.Visited);
		}
		finally
		{
			MakeDeletable(server.Path("tree"));
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_item_that_the_server_refuses_to_change_is_one_failure_and_the_rest_goes_on()
	{
		RequireAccountBoundByFileModes();
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(server, Folder("tree", "755"), File_("tree/a.txt", "644"), File_("tree/b.txt", "644"));

		try
		{
			await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
			int started = 0;

			// After the first file the folder loses its search bit, so the server cannot reach what is inside it: a change made behind the back of the walk.
			SyncProgress<PermissionChangeProgress> hook = new(_ =>
			{
				if (Interlocked.Exchange(ref started, 1) is 0)
					File.SetUnixFileMode(server.Path("tree"), Mode("600"));
			});

			PermissionChangeResult result = await session.ChangePermissionsAsync(
				server.Remote("tree"),
				PermissionChange.Exact(Oct("600")),
				new PermissionChangeOptions { Recursive = true },
				hook,
				TestContext.CancellationToken);

			Assert.AreEqual(1, result.FailuresTotal);
			Assert.AreEqual(SftpFailureReason.PermissionDenied, Assert.IsInstanceOfType<SftpOperationException>(result.Failures.Single().Error).Reason);
			Assert.AreEqual(2, result.Changed, "the file that came first, and the folder, which comes last");
			Assert.AreEqual(3, result.Visited);
			Assert.IsFalse(result.Succeeded);

			// The folder cannot be searched at this point: give it its owner back before its content is read.
			File.SetUnixFileMode(server.Path("tree"), Mode("700"));
			string failed = Path.GetFileName(result.Failures.Single().Path);
			string done = failed == "a.txt" ? "b.txt" : "a.txt";

			Assert.AreEqual(Mode("644"), File.GetUnixFileMode(server.Path("tree/" + failed)), "the one that failed is as it was");
			Assert.AreEqual(Mode("600"), File.GetUnixFileMode(server.Path("tree/" + done)));
		}
		finally
		{
			MakeDeletable(server.Path("tree"));
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_that_can_neither_be_read_nor_changed_is_one_failure()
	{
		RequireAccountBoundByFileModes();
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(server, Folder("tree", "755"), File_("tree/a.txt", "644"), Folder("tree/closed", "755"), File_("tree/closed/inner.txt", "644"));

		try
		{
			await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
			int started = 0;

			// After the file the outer folder loses its search bit: the server can neither list the inner folder nor change its mode.
			SyncProgress<PermissionChangeProgress> hook = new(_ =>
			{
				if (Interlocked.Exchange(ref started, 1) is 0)
					File.SetUnixFileMode(server.Path("tree"), Mode("600"));
			});

			PermissionChangeResult result = await session.ChangePermissionsAsync(
				server.Remote("tree"),
				PermissionChange.Exact(Oct("600")),
				new PermissionChangeOptions { Recursive = true },
				hook,
				TestContext.CancellationToken);

			Assert.AreEqual(1, result.FailuresTotal, "the folder is counted once, though listing it and changing it both failed");
			Assert.AreEqual(server.Remote("tree/closed"), result.Failures.Single().Path);
			Assert.AreEqual(2, result.Changed, "the file and the outer folder");
			Assert.AreEqual(3, result.Visited);
		}
		finally
		{
			MakeDeletable(server.Path("tree"));
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_that_disappears_during_the_walk_is_one_failure_and_is_not_changed_afterwards()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(server, Folder("tree", "755"), File_("tree/a.txt", "644"), Folder("tree/gone", "755"));
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		int started = 0;

		// Somebody else removes a folder after the walk has begun.
		SyncProgress<PermissionChangeProgress> hook = new(_ =>
		{
			if (Interlocked.Exchange(ref started, 1) is 0)
				Directory.Delete(server.Path("tree/gone"));
		});

		PermissionChangeResult result = await session.ChangePermissionsAsync(
			server.Remote("tree"),
			PermissionChange.Exact(Oct("700")),
			new PermissionChangeOptions { Recursive = true },
			hook,
			TestContext.CancellationToken);

		Assert.AreEqual(1, result.FailuresTotal, "it is counted once, though neither listing it nor changing it could work");
		Assert.AreEqual(server.Remote("tree/gone"), result.Failures.Single().Path);
		Assert.AreEqual(SftpFailureReason.NotFound, Assert.IsInstanceOfType<SftpOperationException>(result.Failures.Single().Error).Reason);
		Assert.AreEqual(2, result.Changed);
		Assert.AreEqual(3, result.Visited);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Taking_the_access_away_from_folders_does_not_stop_the_walk_through_them()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(
			server,
			Folder("tree", "755"),
			File_("tree/a.txt", "644"),
			Folder("tree/sub", "755"),
			File_("tree/sub/f.txt", "644"),
			Folder("tree/sub/deep", "755"),
			File_("tree/sub/deep/g.txt", "644"));

		try
		{
			await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

			// The owner loses everything, folders included: chmod -R u-rwx.
			PermissionChangeResult result = await session.ChangePermissionsAsync(
				server.Remote("tree"),
				PermissionChange.Of(0, Oct("700")),
				new PermissionChangeOptions { Recursive = true },
				cancellationToken: TestContext.CancellationToken);

			Assert.IsTrue(result.Succeeded, string.Join("; ", result.Failures.Select(static f => f.Path + " " + f.Error.Message)));
			Assert.AreEqual(6, result.Changed);

			// The folders cannot be reached any more, not even to read their modes: give each its owner back, from the top, before the next one is read.
			foreach (string folder in new[] { "tree", "tree/sub", "tree/sub/deep" })
			{
				Assert.AreEqual(Mode("055"), File.GetUnixFileMode(server.Path(folder)), folder);
				File.SetUnixFileMode(server.Path(folder), Mode("700"));
			}

			foreach (string file in new[] { "tree/a.txt", "tree/sub/f.txt", "tree/sub/deep/g.txt" })
				Assert.AreEqual(Mode("044"), File.GetUnixFileMode(server.Path(file)), file);
		}
		finally
		{
			MakeDeletable(server.Path("tree"));
		}
	}

	// ------------------------------------------------------------------ special bits

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_sticky_bit_is_set_and_cleared_on_folders_and_the_set_user_id_bit_on_files()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(
			server,
			Folder("tree", "755"),
			File_("tree/prog", "755"),
			File_("tree/data", "644"),
			Folder("tree/sub", "755"),
			File_("tree/sub/more", "644"));
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		PermissionChangeResult stickyFolders = await session.ChangePermissionsAsync(
			server.Remote("tree"),
			PermissionChange.Of(UnixPermissions.Sticky, 0),
			new PermissionChangeOptions { Recursive = true, Targets = PermissionTargets.Folders },
			cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(Mode("1755"), File.GetUnixFileMode(server.Path("tree")));
		Assert.AreEqual(Mode("1755"), File.GetUnixFileMode(server.Path("tree/sub")));
		Assert.AreEqual(Mode("755"), File.GetUnixFileMode(server.Path("tree/prog")));
		Assert.AreEqual(2, stickyFolders.Changed);

		PermissionChangeResult setUserFiles = await session.ChangePermissionsAsync(
			server.Remote("tree"),
			PermissionChange.Of(UnixPermissions.SetUserId, 0),
			new PermissionChangeOptions { Recursive = true, Targets = PermissionTargets.Files },
			cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(Mode("4755"), File.GetUnixFileMode(server.Path("tree/prog")));
		Assert.AreEqual(Mode("4644"), File.GetUnixFileMode(server.Path("tree/data")));
		Assert.AreEqual(Mode("4644"), File.GetUnixFileMode(server.Path("tree/sub/more")));
		Assert.AreEqual(Mode("5755"), File.GetUnixFileMode(server.Path("tree")), "the named folder is changed whatever the targets say");
		Assert.AreEqual(Mode("1755"), File.GetUnixFileMode(server.Path("tree/sub")), "a folder that is not a target is not changed");
		Assert.AreEqual(4, setUserFiles.Changed);

		PermissionChangeResult clear = await session.ChangePermissionsAsync(
			server.Remote("tree"),
			PermissionChange.Of(0, UnixPermissions.SetUserId | UnixPermissions.Sticky),
			new PermissionChangeOptions { Recursive = true },
			cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(Mode("755"), File.GetUnixFileMode(server.Path("tree")));
		Assert.AreEqual(Mode("755"), File.GetUnixFileMode(server.Path("tree/sub")));
		Assert.AreEqual(Mode("755"), File.GetUnixFileMode(server.Path("tree/prog")));
		Assert.AreEqual(Mode("644"), File.GetUnixFileMode(server.Path("tree/data")));
		Assert.AreEqual(Mode("644"), File.GetUnixFileMode(server.Path("tree/sub/more")));
		Assert.AreEqual(5, clear.Changed, "every item had one of the two bits");
	}

	// ------------------------------------------------------------------ progress and cancellation

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Progress_is_reported_for_every_item_and_ends_with_the_totals()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(server, MixedTree());
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken, progressInterval: TimeSpan.Zero);
		List<PermissionChangeProgress> reports = [];

		PermissionChangeResult result = await session.ChangePermissionsAsync(
			server.Remote("tree"),
			PermissionChange.Of(0, Oct("020")),
			new PermissionChangeOptions { Recursive = true },
			new SyncProgress<PermissionChangeProgress>(reports.Add),
			TestContext.CancellationToken);

		Assert.HasCount(result.Visited + 1, reports, "one report per item and a last one that is always sent");
		Assert.AreEqual(new PermissionChangeProgress(result.Visited, result.Changed, result.FailuresTotal), reports[^1]);
		Assert.AreEqual(new PermissionChangeProgress(result.Visited, result.Changed, result.FailuresTotal), reports[^2]);

		for (int i = 0; i < result.Visited; i++)
			Assert.AreEqual(i + 1, reports[i].Visited, "the items are counted one by one");

		for (int i = 1; i < reports.Count; i++)
		{
			Assert.IsGreaterThanOrEqualTo(reports[i - 1].Changed, reports[i].Changed);
			Assert.IsGreaterThanOrEqualTo(reports[i - 1].Failed, reports[i].Failed);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Progress_is_not_reported_more_often_than_the_interval_but_the_first_and_the_last_report_are_sent()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(server, MixedTree());
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken, progressInterval: TimeSpan.FromHours(1));
		List<PermissionChangeProgress> reports = [];

		PermissionChangeResult result = await session.ChangePermissionsAsync(
			server.Remote("tree"),
			PermissionChange.Of(0, Oct("020")),
			new PermissionChangeOptions { Recursive = true },
			new SyncProgress<PermissionChangeProgress>(reports.Add),
			TestContext.CancellationToken);

		Assert.HasCount(2, reports);
		Assert.AreEqual(1, reports[0].Visited);
		Assert.AreEqual(new PermissionChangeProgress(result.Visited, result.Changed, result.FailuresTotal), reports[1]);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Cancelling_stops_the_walk_and_keeps_what_was_done()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		List<Item> items = [Folder("tree", "775")];

		for (int file = 0; file < 40; file++)
			items.Add(File_($"tree/f{file:00}.txt", "666"));

		await BuildAsync(server, [.. items]);
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken, progressInterval: TimeSpan.Zero);
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => session.ChangePermissionsAsync(
			server.Remote("tree"),
			PermissionChange.Of(0, Oct("022")),
			new PermissionChangeOptions { Recursive = true },
			new SyncProgress<PermissionChangeProgress>(progress =>
			{
				if (progress.Changed >= 5)
					cancel.Cancel();
			}),
			cancel.Token));

		int changed = Directory.EnumerateFiles(server.Path("tree")).Count(path => File.GetUnixFileMode(path) == Mode("644"));

		Assert.IsGreaterThanOrEqualTo(5, changed);
		Assert.IsLessThan(40, changed, "the walk stopped");
		Assert.AreEqual(Mode("775"), File.GetUnixFileMode(server.Path("tree")), "the folder itself comes last, and the walk never got there");
		Assert.IsGreaterThanOrEqualTo(1, Directory.EnumerateFiles(server.Path("tree")).Count(path => File.GetUnixFileMode(path) == Mode("666")), "and what is left stays as it was");

		// The session is fine afterwards.
		Assert.IsTrue(await session.ExistsAsync(server.Remote("tree"), TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_walk_that_is_canceled_before_it_starts_changes_nothing()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(server, MixedTree());
		Dictionary<string, UnixFileMode> before = Snapshot(server, "tree");
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		using CancellationTokenSource cancel = new();
		await cancel.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => session.ChangePermissionsAsync(
			server.Remote("tree"),
			PermissionChange.Exact(Oct("600")),
			new PermissionChangeOptions { Recursive = true },
			cancellationToken: cancel.Token));

		CollectionAssert.AreEquivalent(before.ToList(), Snapshot(server, "tree").ToList());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_cancel_is_noticed_at_the_next_item_also_when_nothing_has_to_be_sent()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		List<Item> items = [Folder("tree", "755")];

		for (int file = 0; file < 30; file++)
			items.Add(File_($"tree/f{file:00}.txt", "600"));

		await BuildAsync(server, [.. items]);
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken, progressInterval: TimeSpan.Zero);
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		List<PermissionChangeProgress> reports = [];

		// Every file has the wanted mode already, so no request is made for any of them and nothing but the walk itself can notice the cancel.
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => session.ChangePermissionsAsync(
			server.Remote("tree"),
			PermissionChange.Of(Oct("600"), 0),
			new PermissionChangeOptions { Recursive = true },
			new SyncProgress<PermissionChangeProgress>(progress =>
			{
				reports.Add(progress);

				if (reports.Count == 3)
					cancel.Cancel();
			}),
			cancel.Token));

		Assert.HasCount(3, reports, "no item is looked at after the cancel");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_cancel_at_the_report_of_a_folder_is_noticed_before_the_folder_that_holds_it_is_looked_at()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(server, Folder("tree", "755"), Folder("tree/sub", "755"));
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken, progressInterval: TimeSpan.Zero);
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		List<PermissionChangeProgress> reports = [];

		// Both folders have the wanted mode already and the inner one is empty: after its report no request is made for anything, so only the walk itself can notice the cancel
		// before it looks at the outer folder.
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => session.ChangePermissionsAsync(
			server.Remote("tree"),
			PermissionChange.Of(Oct("600"), 0),
			new PermissionChangeOptions { Recursive = true },
			new SyncProgress<PermissionChangeProgress>(progress =>
			{
				reports.Add(progress);
				cancel.Cancel();
			}),
			cancel.Token));

		Assert.HasCount(1, reports, "the outer folder is not looked at after the cancel");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_cancel_while_the_server_does_not_answer_ends_the_call_and_is_no_failure_of_the_item()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(server, Folder("tree", "755"), File_("tree/a.txt", "644"));
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		int frozen = 0;

		// After the file the server stops answering, and 300 ms later the person gives up: it is the request for the folder, the last item, that is waited for. Nothing is left
		// to look at after it, so only the handling of this one request can tell that the call was canceled.
		SyncProgress<PermissionChangeProgress> freeze = new(_ =>
		{
			if (Interlocked.Exchange(ref frozen, 1) is not 0)
				return;

			server.Sshd.FreezeServerAsync().GetAwaiter().GetResult();
			cancel.CancelAfter(TimeSpan.FromMilliseconds(300));
		});

		try
		{
			_ = await Assert.ThrowsAsync<OperationCanceledException>(() => session.ChangePermissionsAsync(
				server.Remote("tree"),
				PermissionChange.Exact(Oct("600")),
				new PermissionChangeOptions { Recursive = true },
				freeze,
				cancel.Token));
		}
		finally
		{
			await server.Sshd.ResumeServerAsync();
		}

		// The request that was waited for was sent, and the server carries it out now that it goes on: wait for it, so that the folder can be given back to its owner for good.
		for (int attempt = 0; attempt < 100 && File.GetUnixFileMode(server.Path("tree")) != Mode("600"); attempt++)
			await Task.Delay(100, TestContext.CancellationToken);

		MakeDeletable(server.Path("tree"));
	}

	// ------------------------------------------------------------------ arguments

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Arguments_that_cannot_work_are_refused_and_a_missing_item_is_not_found()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(server, File_("one.txt", "644"));
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		PermissionChange change = PermissionChange.Exact(Oct("600"));

		_ = await Assert.ThrowsAsync<ArgumentException>(() => session.ChangePermissionsAsync("/", change, cancellationToken: TestContext.CancellationToken));
		_ = await Assert.ThrowsAsync<ArgumentException>(() => session.ChangePermissionsAsync(string.Empty, change, cancellationToken: TestContext.CancellationToken));
		_ = await Assert.ThrowsAsync<ArgumentException>(() => session.ChangePermissionsAsync(server.Remote("one.txt") + "/..", change, cancellationToken: TestContext.CancellationToken));

		// Once the dots are collapsed this reads as the file itself, which is not what was named; the file has to stay as it is (checked at the end).
		_ = await Assert.ThrowsAsync<ArgumentException>(() => session.ChangePermissionsAsync(server.Remote("one.txt") + "/.", change, cancellationToken: TestContext.CancellationToken));

		// A NUL in a folder name, which the check of the last name does not see, and a path of many short names that no server accepts.
		_ = await Assert.ThrowsAsync<ArgumentException>(() => session.ChangePermissionsAsync(server.Remote("") + "\0/one.txt", change, cancellationToken: TestContext.CancellationToken));
		_ = await Assert.ThrowsAsync<ArgumentException>(() => session.ChangePermissionsAsync("/" + string.Join('/', Enumerable.Repeat("a", SftpPath.MaxPathBytes)), change, cancellationToken: TestContext.CancellationToken));
		_ = await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => session.ChangePermissionsAsync(server.Remote("one.txt"), null!, cancellationToken: TestContext.CancellationToken));
		_ = await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(
			() => session.ChangePermissionsAsync(server.Remote("one.txt"), change, new PermissionChangeOptions { Targets = (PermissionTargets)4 }, cancellationToken: TestContext.CancellationToken));

		SftpOperationException missing = await Assert.ThrowsAsync<SftpOperationException>(
			() => session.ChangePermissionsAsync(server.Remote("missing"), change, cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.NotFound, missing.Reason);
		Assert.AreEqual(Mode("644"), File.GetUnixFileMode(server.Path("one.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_that_is_closed_does_not_change_anything()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(server, File_("one.txt", "644"));
		SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		await session.DisposeAsync();

		_ = await Assert.ThrowsAsync<ObjectDisposedException>(() => session.ChangePermissionsAsync(server.Remote("one.txt"), PermissionChange.Exact(Oct("600")), cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(Mode("644"), File.GetUnixFileMode(server.Path("one.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_end_of_a_change_is_logged_with_numbers_and_no_path()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await BuildAsync(
			server,
			Folder("tree-with-a-name-that-must-not-be-logged", "777"),
			File_("tree-with-a-name-that-must-not-be-logged/a.txt", "666"),
			File_("tree-with-a-name-that-must-not-be-logged/b.txt", "644"));
		File.CreateSymbolicLink(server.Path("tree-with-a-name-that-must-not-be-logged/link"), "a.txt");
		CapturingLogger logger = new();
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken, logger: logger);

		_ = await session.ChangePermissionsAsync(
			server.Remote("tree-with-a-name-that-must-not-be-logged"),
			PermissionChange.Of(0, Oct("022")),
			new PermissionChangeOptions { Recursive = true },
			cancellationToken: TestContext.CancellationToken);

		(LogLevel level, string text) = logger.Entries.Single(static e => e.Text.StartsWith("Change of permissions", StringComparison.Ordinal));

		Assert.AreEqual(LogLevel.Information, level);
		Assert.Contains("finished: 2 changed, 1 as wanted already, 1 left out, 0 failed.", text, StringComparison.Ordinal);

		foreach ((LogLevel _, string entry) in logger.Entries)
			Assert.DoesNotContain("must-not-be-logged", entry, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_log_counts_a_link_and_a_pipe_together_as_left_out()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());

		if (!File.Exists("/usr/bin/mkfifo"))
			Assert.Inconclusive("mkfifo is not at /usr/bin/mkfifo.");

		await BuildAsync(server, Folder("tree", "775"), File_("tree/file", "666"));
		File.CreateSymbolicLink(server.Path("tree/link"), "file");
		await ManagedProcess.RunAsync("/usr/bin/mkfifo", [server.Path("tree/pipe")], TimeSpan.FromSeconds(10));
		CapturingLogger logger = new();
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken, logger: logger);

		_ = await session.ChangePermissionsAsync(
			server.Remote("tree"),
			PermissionChange.Of(0, Oct("022")),
			new PermissionChangeOptions { Recursive = true },
			cancellationToken: TestContext.CancellationToken);

		string text = logger.Entries.Single(static e => e.Text.StartsWith("Change of permissions", StringComparison.Ordinal)).Text;

		Assert.Contains("finished: 2 changed, 0 as wanted already, 2 left out, 0 failed.", text, StringComparison.Ordinal);
	}
}
