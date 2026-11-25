// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using FilenQ.Ftp;
using FilenQ.TestSupport;

namespace FilenQ.RemoteFiles.Tests;

/// <summary>
/// The change of permissions behind <see cref="IRemoteFileSession.ChangePermissionsAsync"/> against a real server of each protocol: a real OpenSSH server and a real FTP server over explicit TLS, as the
/// current user. The walk of the neutral layer is tested against a server in memory (<see cref="RemotePermissionChangerTests"/>); these tests show that what the servers answer (listings, links, refusals)
/// is what the walk relies on, and that both protocols give the same result for the same tree. The served file system is the witness: what a test prepares and checks it does with ordinary file APIs.
/// </summary>
[TestClass]
public abstract class RemotePermissionContractTests
{
	protected static readonly PermissionChangeOptions Recursive = new() { Recursive = true };

	public TestContext TestContext { get; set; } = null!;

	protected CancellationToken Token => TestContext.CancellationToken;

	protected abstract Task<ContractServer> StartServerAsync();

	/// <summary>
	/// Whether what the server says of the item that is named has its permission bits. SFTP always says them. The machine-readable answer of an FTP server often has none, and a change that gives every item the
	/// same bits is then sent without asking for them (a listing of the folder above would be the price), so an item that has the bits already is written once more and counted as changed.
	/// </summary>
	protected abstract bool NamedItemsHaveKnownBits { get; }

	protected static int Oct(string digits)
		=> Convert.ToInt32(digits, 8);

	protected static int ModeOf(string path)
		=> (int)File.GetUnixFileMode(path);

	protected static void SetMode(string path, string octal)
		=> File.SetUnixFileMode(path, (UnixFileMode)Oct(octal));

	protected static void WriteFile(string path, string octal)
	{
		_ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, "content");
		SetMode(path, octal);
	}

	/// <summary>Gives the owner back the right to enter, read and write every folder of a tree (files are left as they are), so that the temporary folder can be removed after a test that took it away.</summary>
	protected static void Restore(string path)
	{
		if (new FileInfo(path).LinkTarget is not null || !Directory.Exists(path))
			return;

		File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

		foreach (string child in Directory.EnumerateFileSystemEntries(path))
			Restore(child);
	}

	/// <summary>Every entry of a tree and its bits, by its path below the root (a link counts as a link, never as what it points to).</summary>
	protected static SortedDictionary<string, string> Snapshot(string root)
	{
		SortedDictionary<string, string> modes = new(StringComparer.Ordinal);
		Visit(root);

		return modes;

		void Visit(string path)
		{
			string? target = new FileInfo(path).LinkTarget;
			modes[Path.GetRelativePath(root, path)] = target is not null ? "link -> " + target : Convert.ToString((int)File.GetUnixFileMode(path), 8);

			if (target is null && Directory.Exists(path))
			{
				foreach (string child in Directory.EnumerateFileSystemEntries(path))
					Visit(child);
			}
		}
	}

	/// <summary><c>root</c> (755) holds <c>a</c> (644), <c>sub</c> (755), which holds <c>b</c> (644) and <c>deeper</c> (755), which holds <c>c</c> (600), and an empty folder <c>empty</c> (755).</summary>
	protected static void CreateTree(string root)
	{
		_ = Directory.CreateDirectory(root);
		SetMode(root, "755");
		WriteFile(Path.Combine(root, "a"), "644");
		_ = Directory.CreateDirectory(Path.Combine(root, "sub"));
		WriteFile(Path.Combine(root, "sub", "b"), "644");
		_ = Directory.CreateDirectory(Path.Combine(root, "sub", "deeper"));
		WriteFile(Path.Combine(root, "sub", "deeper", "c"), "600");
		_ = Directory.CreateDirectory(Path.Combine(root, "empty"));

		foreach (string folder in new[] { "sub", "sub/deeper", "empty" })
			SetMode(Path.Combine(root, folder), "755");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_is_given_the_bits_that_the_change_names()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		WriteFile(server.Local("a.txt"), "644");

		PermissionChangeResult result = await session.ChangePermissionsAsync(server.Remote("a.txt"), PermissionChange.Exact(Oct("600")), cancellationToken: Token);

		Assert.AreEqual(1, result.Changed);
		Assert.AreEqual(0, result.FailuresTotal);
		Assert.AreEqual(Oct("600"), ModeOf(server.Local("a.txt")));

		PermissionChangeResult again = await session.ChangePermissionsAsync(server.Remote("a.txt"), PermissionChange.Exact(Oct("600")), cancellationToken: Token);

		Assert.AreEqual(1, again.Changed + again.Unchanged);
		Assert.AreEqual(Oct("600"), ModeOf(server.Local("a.txt")));

		if (NamedItemsHaveKnownBits)
			Assert.AreEqual(1, again.Unchanged, "what has the bits already is not written again");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_bits_of_a_file_and_of_a_folder_are_read_whatever_the_machine_readable_answer_says()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		WriteFile(server.Local("a.txt"), "640");
		_ = Directory.CreateDirectory(server.Local("sub"));
		SetMode(server.Local("sub"), "2750");
		WriteFile(server.Local(".hidden"), "4755");

		RemoteEntry file = await session.StatWithPermissionsAsync(server.Remote("a.txt"), Token);
		RemoteEntry folder = await session.StatWithPermissionsAsync(server.Remote("sub"), Token);
		RemoteEntry hidden = await session.StatWithPermissionsAsync(server.Remote(".hidden"), Token);

		Assert.AreEqual(Oct("640"), file.Mode);
		Assert.AreEqual(Oct("2750"), folder.Mode, "the special bits are read too");
		Assert.AreEqual(Oct("4755"), hidden.Mode, "an item whose name begins with a dot is found in the listing as any other");
		Assert.AreEqual(RemoteEntryKind.File, file.Kind);
		Assert.AreEqual(RemoteEntryKind.Directory, folder.Kind);
		Assert.IsFalse(string.IsNullOrEmpty(file.Owner), "the owner is named, or numbered");
		Assert.IsFalse(string.IsNullOrEmpty(file.Group), "and so is the group");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_bits_of_an_item_that_is_not_there_are_not_found()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		RemoteFileException error = await Assert.ThrowsAsync<RemoteFileException>(async () => await session.StatWithPermissionsAsync(server.Remote("nothing"), Token));

		Assert.AreEqual(RemoteFailureReason.NotFound, error.Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_change_of_some_bits_leaves_the_other_bits_of_the_item_as_they_are()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		WriteFile(server.Local("a.txt"), "640");

		PermissionChangeResult result = await session.ChangePermissionsAsync(server.Remote("a.txt"), PermissionChange.Difference(Oct("644"), Oct("664")), cancellationToken: Token);

		Assert.AreEqual(1, result.Changed);
		Assert.AreEqual(Oct("660"), ModeOf(server.Local("a.txt")), "the group got the write bit; the owner and the others keep what they had");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_special_bits_are_set_and_cleared()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		WriteFile(server.Local("a.txt"), "755");
		_ = Directory.CreateDirectory(server.Local("shared"));
		SetMode(server.Local("shared"), "755");

		_ = await session.ChangePermissionsAsync(server.Remote("a.txt"), PermissionChange.Exact(Oct("4755")), cancellationToken: Token);
		_ = await session.ChangePermissionsAsync(server.Remote("shared"), PermissionChange.Exact(Oct("1777")), cancellationToken: Token);

		Assert.AreEqual(Oct("4755"), ModeOf(server.Local("a.txt")));
		Assert.AreEqual(Oct("1777"), ModeOf(server.Local("shared")));

		_ = await session.ChangePermissionsAsync(server.Remote("a.txt"), PermissionChange.Of(0, Oct("4000")), cancellationToken: Token);

		Assert.AreEqual(Oct("755"), ModeOf(server.Local("a.txt")), "only the bit that was named is cleared");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_is_changed_alone_unless_the_change_is_recursive()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		CreateTree(server.Local("t"));

		PermissionChangeResult alone = await session.ChangePermissionsAsync(server.Remote("t"), PermissionChange.Exact(Oct("700")), cancellationToken: Token);

		Assert.AreEqual(1, alone.Changed);
		Assert.AreEqual(Oct("700"), ModeOf(server.Local("t")));
		Assert.AreEqual(Oct("644"), ModeOf(server.Local("t/a")));
		Assert.AreEqual(Oct("755"), ModeOf(server.Local("t/sub")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_tree_is_changed_with_everything_in_it_and_a_folder_after_what_is_inside_it()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		CreateTree(server.Local("t"));

		try
		{
			// The owner may no longer read or write anything, but may still enter the folders: a folder that was changed before its content was listed could not be listed any more.
			PermissionChangeResult result = await session.ChangePermissionsAsync(server.Remote("t"), PermissionChange.Of(0, Oct("600")), Recursive, cancellationToken: Token);

			Assert.AreEqual(7, result.Changed, "t, a, sub, b, deeper, c and empty");
			Assert.AreEqual(0, result.FailuresTotal);
			Assert.AreEqual(Oct("155"), ModeOf(server.Local("t")));
			Assert.AreEqual(Oct("044"), ModeOf(server.Local("t/a")));
			Assert.AreEqual(Oct("155"), ModeOf(server.Local("t/sub/deeper")));
			Assert.AreEqual(Oct("000"), ModeOf(server.Local("t/sub/deeper/c")));
		}
		finally
		{
			Restore(server.Local("t"));
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Every_item_of_a_tree_gets_the_same_bits_and_execute_goes_only_where_it_is_useful()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		CreateTree(server.Local("t"));
		SetMode(server.Local("t/sub/b"), "700");

		PermissionChangeResult result = await session.ChangePermissionsAsync(
			server.Remote("t"),
			PermissionChange.Exact(Oct("755")).WithExecuteWhereUseful(),
			Recursive,
			cancellationToken: Token);

		Assert.AreEqual(0, result.FailuresTotal);
		Assert.AreEqual(Oct("755"), ModeOf(server.Local("t")));
		Assert.AreEqual(Oct("755"), ModeOf(server.Local("t/empty")));
		Assert.AreEqual(Oct("644"), ModeOf(server.Local("t/a")), "a plain file is made readable and not a program");
		Assert.AreEqual(Oct("755"), ModeOf(server.Local("t/sub/b")), "a file that was a program stays one");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Targets_choose_the_files_or_the_folders_inside_a_folder_and_the_named_folder_is_always_changed()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		CreateTree(server.Local("files"));
		CreateTree(server.Local("folders"));

		_ = await session.ChangePermissionsAsync(server.Remote("files"), PermissionChange.Exact(Oct("700")), new PermissionChangeOptions { Recursive = true, Targets = PermissionTargets.Files }, cancellationToken: Token);
		_ = await session.ChangePermissionsAsync(server.Remote("folders"), PermissionChange.Exact(Oct("700")), new PermissionChangeOptions { Recursive = true, Targets = PermissionTargets.Folders }, cancellationToken: Token);

		Assert.AreEqual(Oct("700"), ModeOf(server.Local("files")), "the named folder");
		Assert.AreEqual(Oct("700"), ModeOf(server.Local("files/sub/deeper/c")));
		Assert.AreEqual(Oct("755"), ModeOf(server.Local("files/sub")), "a folder that is not a target is entered and left as it is");
		Assert.AreEqual(Oct("700"), ModeOf(server.Local("folders/sub/deeper")));
		Assert.AreEqual(Oct("644"), ModeOf(server.Local("folders/sub/b")), "a file that is not a target is left as it is");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Links_inside_a_tree_are_not_followed_and_what_they_point_to_is_left_as_it_is()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		CreateTree(server.Local("t"));
		WriteFile(server.Local("outside/secret.txt"), "644");
		SetMode(server.Local("outside"), "755");
		File.CreateSymbolicLink(server.Local("t/folder-link"), server.Local("outside"));
		File.CreateSymbolicLink(server.Local("t/file-link"), server.Local("outside/secret.txt"));
		File.CreateSymbolicLink(server.Local("t/sub/up"), server.Local("t"));

		PermissionChangeResult result = await session.ChangePermissionsAsync(server.Remote("t"), PermissionChange.Exact(Oct("700")), Recursive, cancellationToken: Token);

		Assert.AreEqual(3, result.LinksSkipped, "a link to a folder, a link to a file and a link back up");
		Assert.AreEqual(7, result.Changed);
		Assert.AreEqual(0, result.FailuresTotal);
		Assert.AreEqual(Oct("755"), ModeOf(server.Local("outside")));
		Assert.AreEqual(Oct("644"), ModeOf(server.Local("outside/secret.txt")));
		Assert.AreEqual(Oct("700"), ModeOf(server.Local("t/sub/deeper/c")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_link_that_is_named_and_leads_to_a_folder_has_that_folder_changed_and_entered()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		CreateTree(server.Local("real"));
		File.CreateSymbolicLink(server.Local("link"), server.Local("real"));
		File.CreateSymbolicLink(server.Local("real/up"), server.Local("real"));

		PermissionChangeResult result = await session.ChangePermissionsAsync(server.Remote("link"), PermissionChange.Exact(Oct("700")), Recursive, cancellationToken: Token);

		Assert.AreEqual(1, result.LinksSkipped, "the link inside the folder is not followed, whatever the link that was named did");
		Assert.AreEqual(0, result.FailuresTotal);
		Assert.AreEqual(7, result.Changed);
		Assert.AreEqual(Oct("700"), ModeOf(server.Local("real")));
		Assert.AreEqual(Oct("700"), ModeOf(server.Local("real/sub/deeper/c")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_link_that_is_named_and_leads_to_a_file_has_that_file_changed()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		WriteFile(server.Local("target.txt"), "644");
		File.CreateSymbolicLink(server.Local("link.txt"), server.Local("target.txt"));

		PermissionChangeResult result = await session.ChangePermissionsAsync(server.Remote("link.txt"), PermissionChange.Exact(Oct("600")), cancellationToken: Token);

		Assert.AreEqual(1, result.Changed);
		Assert.AreEqual(Oct("600"), ModeOf(server.Local("target.txt")), "the permissions of a link are those of what it points to");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_that_cannot_be_read_is_changed_first_when_that_lets_it_be_read()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		CreateTree(server.Local("t"));
		WriteFile(server.Local("t/closed/x"), "600");
		SetMode(server.Local("t/closed"), "000");

		try
		{
			PermissionChangeResult result = await session.ChangePermissionsAsync(server.Remote("t"), PermissionChange.Of(Oct("700"), 0), Recursive, cancellationToken: Token);

			Assert.AreEqual(0, result.FailuresTotal);
			Assert.AreEqual(5, result.Changed, "a, b, c, closed and x");
			Assert.AreEqual(4, result.Unchanged, "t, sub, deeper and empty have the bits already");
			Assert.AreEqual(Oct("700"), ModeOf(server.Local("t/closed")));
			Assert.AreEqual(Oct("700"), ModeOf(server.Local("t/closed/x")), "what was inside is reached once the folder can be read");
		}
		finally
		{
			Restore(server.Local("t"));
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_that_stays_unreadable_is_one_failure_and_the_walk_goes_on_beside_it()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		CreateTree(server.Local("t"));
		WriteFile(server.Local("t/closed/x"), "666");
		SetMode(server.Local("t/closed"), "000");
		SetMode(server.Local("t/a"), "666");

		try
		{
			PermissionChangeResult result = await session.ChangePermissionsAsync(server.Remote("t"), PermissionChange.Of(0, Oct("022")), Recursive, cancellationToken: Token);

			Assert.AreEqual(1, result.FailuresTotal);
			Assert.AreEqual(RemoteFailureReason.PermissionDenied, Assert.IsInstanceOfType<RemoteFileException>(result.Failures[0].Error).Reason);
			Assert.EndsWith("/t/closed", result.Failures[0].Path, StringComparison.Ordinal);
			Assert.AreEqual(Oct("644"), ModeOf(server.Local("t/a")), "the walk goes on beside the folder that cannot be read");
			Assert.AreEqual(Oct("000"), ModeOf(server.Local("t/closed")));
		}
		finally
		{
			Restore(server.Local("t"));
		}

		Assert.AreEqual(Oct("666"), ModeOf(server.Local("t/closed/x")), "what is inside was not reached");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_item_that_is_not_there_is_not_found_and_nothing_is_changed()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		CreateTree(server.Local("t"));

		RemoteFileException error = await Assert.ThrowsAsync<RemoteFileException>(async () => await session.ChangePermissionsAsync(server.Remote("nothing"), PermissionChange.Exact(Oct("700")), Recursive, cancellationToken: Token));

		Assert.AreEqual(RemoteFailureReason.NotFound, error.Reason);
		Assert.AreEqual(Oct("755"), ModeOf(server.Local("t")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_canceled_change_throws_and_the_session_goes_on()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		CreateTree(server.Local("t"));
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await session.ChangePermissionsAsync(server.Remote("t"), PermissionChange.Exact(Oct("700")), Recursive, cancellationToken: canceled.Token));

		Assert.AreEqual(Oct("755"), ModeOf(server.Local("t")), "nothing was changed");
		Assert.AreEqual(RemoteSessionState.Connected, session.State);
		Assert.IsTrue(await session.ExistsAsync(server.Remote("t"), Token));
	}
}

[TestClass]
public sealed class SftpRemotePermissionContractTests : RemotePermissionContractTests
{
	protected override bool NamedItemsHaveKnownBits
		=> true;

	protected override async Task<ContractServer> StartServerAsync()
		=> await SftpContractServer.StartAsync();

	/// <summary>
	/// The walk of the SFTP session and the walk of the neutral layer, on two trees that are the same: they have to give the same counts and leave the same bits. The walk of the session is the older one and is
	/// tested at length (<c>SftpPermissionTests</c>); this holds the walk that FTP uses to what it does.
	/// </summary>
	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_walk_of_the_neutral_layer_and_the_walk_of_the_session_agree()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		// The owner keeps the right to enter the folders in every step, so that the next step can reach what is inside them.
		(string Name, PermissionChange Change, PermissionChangeOptions Options)[] steps =
		[
			("exactly 750 everywhere", PermissionChange.Exact(Oct("750")), Recursive),
			("the group may write", PermissionChange.Difference(Oct("750"), Oct("770")), Recursive),
			("execute where useful", PermissionChange.Exact(Oct("755")).WithExecuteWhereUseful(), Recursive),
			("files lose the rights of the others", PermissionChange.Of(0, Oct("005")), new PermissionChangeOptions { Recursive = true, Targets = PermissionTargets.Files }),
			("folders gain the execute right of the others", PermissionChange.Of(Oct("001"), 0), new PermissionChangeOptions { Recursive = true, Targets = PermissionTargets.Folders }),
			("the named item alone", PermissionChange.Exact(Oct("700")), new PermissionChangeOptions()),
			("nothing to do", PermissionChange.None, Recursive),
		];

		WriteFile(server.Local("outside/secret.txt"), "644");
		SetMode(server.Local("outside"), "755");

		foreach (string tree in new[] { "native", "neutral" })
		{
			CreateTree(server.Local(tree));
			WriteFile(server.Local(tree + "/.hidden"), "644");
			SetMode(server.Local(tree + "/sub/b"), "700");
			File.CreateSymbolicLink(server.Local(tree + "/folder-link"), server.Local("outside"));
			File.CreateSymbolicLink(server.Local(tree + "/file-link"), "a");
			Assert.AreEqual(0, MakeNamedPipe(server.Local(tree + "/sub/pipe")), "mkfifo");
		}

		bool first = true;

		foreach ((string name, PermissionChange change, PermissionChangeOptions options) in steps)
		{
			PermissionChangeResult native = await session.ChangePermissionsAsync(server.Remote("native"), change, options, cancellationToken: Token);
			PermissionChangeResult neutral = await RemotePermissionChanger.ChangeAsync(session, server.Remote("neutral"), change, options, cancellationToken: Token);

			Assert.AreEqual((native.Changed, native.Unchanged, native.LinksSkipped, native.OthersSkipped, native.FailuresTotal), (neutral.Changed, neutral.Unchanged, neutral.LinksSkipped, neutral.OthersSkipped, neutral.FailuresTotal), name);
			CollectionAssert.AreEqual(Snapshot(server.Local("native")).Select(static pair => pair.Value).ToArray(), Snapshot(server.Local("neutral")).Select(static pair => pair.Value).ToArray(), name);

			if (first)
			{
				Assert.AreEqual((8, 0, 2, 1, 0), (neutral.Changed, neutral.Unchanged, neutral.LinksSkipped, neutral.OthersSkipped, neutral.FailuresTotal), "the first step reaches every item: four folders and four files, two links, one pipe");
				first = false;
			}
		}

		Assert.AreEqual(Oct("755"), ModeOf(server.Local("outside")), "what the links point to was never touched");
		Assert.AreEqual(Oct("644"), ModeOf(server.Local("outside/secret.txt")));
	}

	private static int MakeNamedPipe(string path)
	{
		using Process process = Process.Start(new ProcessStartInfo("mkfifo", path) { RedirectStandardError = true }) ?? throw new InvalidOperationException("mkfifo did not start.");
		process.WaitForExit();

		return process.ExitCode;
	}
}

[TestClass]
public sealed class FtpRemotePermissionContractTests : RemotePermissionContractTests
{
	protected override bool NamedItemsHaveKnownBits
		=> false;

	protected override async Task<ContractServer> StartServerAsync()
		=> await FtpContractServer.StartAsync();

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_takes_no_SITE_CHMOD_refuses_the_first_change_and_the_walk_ends_there()
	{
		await using ContractServer server = await Integration.RequireAsync(() => FtpContractServer.StartAsync(new FtpServerOptions { DisabledCommands = ["SITE CHMOD"] }));
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		CreateTree(server.Local("t"));

		RemoteFileException error = await Assert.ThrowsAsync<RemoteFileException>(async () => await session.ChangePermissionsAsync(server.Remote("t"), PermissionChange.Exact(Oct("700")), Recursive, cancellationToken: Token));

		Assert.AreEqual(RemoteFailureReason.Unsupported, error.Reason);
		Assert.AreEqual(Oct("644"), ModeOf(server.Local("t/a")));
		Assert.AreEqual(RemoteSessionState.Connected, session.State, "a refusal does not end the session");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_with_more_entries_than_the_session_lists_is_one_failure_and_the_entries_that_were_listed_are_changed()
	{
		await using ContractServer server = await Integration.RequireAsync(() => FtpContractServer.StartAsync(session: new FtpOptions { KeepAliveInterval = TimeSpan.Zero, OperationTimeout = TimeSpan.FromSeconds(30), MaxEntriesPerFolder = FtpOptions.MinEntriesPerFolder }));
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		for (int i = 0; i <= FtpOptions.MinEntriesPerFolder; i++)
			WriteFile(server.Local($"t/file{i:D3}"), "644");

		PermissionChangeResult result = await session.ChangePermissionsAsync(server.Remote("t"), PermissionChange.Exact(Oct("600")), Recursive, cancellationToken: Token);

		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual(RemoteFailureReason.FolderTooLarge, Assert.IsInstanceOfType<RemoteFileException>(result.Failures[0].Error).Reason);
		Assert.AreEqual(FtpOptions.MinEntriesPerFolder, result.Changed, "the entries that were listed");
		Assert.AreEqual(FtpOptions.MinEntriesPerFolder, Directory.EnumerateFiles(server.Local("t")).Count(path => ModeOf(path) == Oct("600")), "and nothing else");
	}
}
