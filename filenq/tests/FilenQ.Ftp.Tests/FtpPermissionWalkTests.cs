// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles;
using FilenQ.TestSupport;

namespace FilenQ.Ftp.Tests;

/// <summary>
/// What the session asks of a server, and what it makes of the answers, to give the shared layer what it needs for a change of permissions from a protocol that has no change of a whole tree and whose
/// machine-readable answer often has no bits. The server is <see cref="FakeFtpServer"/>, which keeps no links and, unless a test names a folder, no folders: what is looked at is what was asked for and
/// what was done with the answers.
/// </summary>
[TestClass]
public sealed class FtpPermissionWalkTests
{
	private static readonly PermissionChangeOptions s_recursive = new() { Recursive = true };

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	private static int Oct(string octal)
		=> Convert.ToInt32(octal, 8);

	private static string[] Sent(FakeFtpServer server, string command)
		=> [.. server.Commands.Where(line => line == command || line.StartsWith(command + " ", StringComparison.Ordinal))];

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_walk_lists_in_the_style_of_ls_and_asks_for_the_hidden_entries_though_the_server_has_a_machine_readable_listing()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		_ = server.Directories.Add("/d");
		server.Add("/d/a.txt", [1]);
		await using FtpSession session = await server.ConnectAsync(Token);

		PermissionChangeResult result = await ((IRemoteFileSession)session).ChangePermissionsAsync("/d", PermissionChange.Exact(Oct("600")), s_recursive, cancellationToken: Token);

		string[] listings = Sent(server, "LIST");

		Assert.HasCount(1, listings, string.Join(" | ", server.Commands));
		Assert.AreEqual("LIST -a /d", listings[0], "The entries that start with a dot were not asked for.");
		Assert.IsEmpty(Sent(server, "MLSD"), "a machine-readable listing follows links, and a change of permissions must not");
		CollectionAssert.AreEquivalent(new[] { "SITE CHMOD 600 /d/a.txt", "SITE CHMOD 600 /d" }, Sent(server, "SITE"));
		Assert.AreEqual((2, 0, 0), (result.Changed, result.Unchanged, result.FailuresTotal));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_answer_about_an_item_that_the_listing_of_its_folder_gave_has_the_bits_and_no_second_listing_is_asked_for()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		server.AdvertiseMachineListing = false;
		server.Add("/a.txt", [1]);
		await using FtpSession session = await server.ConnectAsync(Token);

		RemoteEntry entry = await ((IRemoteFileSession)session).StatWithPermissionsAsync("/a.txt", Token);

		Assert.AreEqual(Oct("644"), entry.Mode);
		Assert.AreEqual("user", entry.Owner);
		Assert.AreEqual("group", entry.Group);
		Assert.HasCount(1, Sent(server, "LIST"), "the answer was made from one listing: " + string.Join(" | ", server.Commands));
	}

	/// <summary>
	/// The client library takes no <c>UNIX.mode</c>, <c>UNIX.owner</c> or <c>UNIX.group</c> out of a machine-readable answer (library version 55.1.0): the bits of an item come from the listing of its
	/// folder, owner and group with them. The session leaves the owner and the group of an answer that has them where they are; no answer that this library reads has them without the bits, so that case is
	/// reached by no server and by no test. When a version of the library reads these facts, this test fails and that code is to be looked at.
	/// </summary>
	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_unix_facts_of_a_machine_readable_answer_are_not_read_and_the_listing_gives_the_bits_the_owner_and_the_group()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		server.Add("/a.txt", [1]).MachineFacts = "UNIX.mode=0640;UNIX.owner=alice;UNIX.group=staff;";
		await using FtpSession session = await server.ConnectAsync(Token);

		RemoteEntry plain = await ((IRemoteFileSession)session).StatAsync("/a.txt", Token);
		RemoteEntry withBits = await ((IRemoteFileSession)session).StatWithPermissionsAsync("/a.txt", Token);

		Assert.IsNull(plain.Mode);
		Assert.IsNull(plain.Owner);
		Assert.IsNull(plain.Group);
		Assert.AreEqual(Oct("644"), withBits.Mode, "the listing says -rw-r--r--");
		Assert.AreEqual("user", withBits.Owner);
		Assert.AreEqual("group", withBits.Group);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_bits_that_the_listing_gives_a_link_are_not_taken_for_the_bits_of_a_named_item_whose_machine_readable_answer_is_about_what_it_leads_to()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		server.Add("/l", [1]).ListedAsLinkTo = "/a.txt";
		await using FtpSession session = await server.ConnectAsync(Token);

		PermissionChangeResult result = await ((IRemoteFileSession)session).ChangePermissionsAsync("/l", PermissionChange.Of(Oct("100"), 0), cancellationToken: Token);

		Assert.AreEqual((0, 0, 1), (result.Changed, result.Unchanged, result.FailuresTotal), "the bits of what it leads to are not known, so a change of some of them cannot be worked out");
		Assert.IsEmpty(Sent(server, "SITE"), string.Join(" | ", server.Commands));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_root_has_no_bits_to_look_up_and_that_is_no_failure()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		server.Add("/a.txt", [1]);
		await using FtpSession session = await server.ConnectAsync(Token);

		RemoteEntry entry = await ((IRemoteFileSession)session).StatWithPermissionsAsync("/", Token);

		Assert.AreEqual(RemoteEntryKind.Directory, entry.Kind);
		Assert.IsNull(entry.Mode);
	}

	[TestMethod]
	[DataRow("/a.txt", null, "the root exists, and the server does not let it be listed")]
	[DataRow("/d/a.txt", null, "the folder above is not there")]
	[DataRow("/f/x", "/f", "the folder above is a file")]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_above_that_cannot_be_listed_for_a_reason_that_belongs_to_it_leaves_the_item_without_bits_and_is_no_failure(string path, string? file, string reason)
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		server.Add(path, [1]);

		if (file is not null)
			server.Add(file, [1]);

		server.OnList = transfer =>
		{
			transfer.FinalReply = "550 Refused.";

			return Task.CompletedTask;
		};
		await using FtpSession session = await server.ConnectAsync(Token);

		RemoteEntry entry = await ((IRemoteFileSession)session).StatWithPermissionsAsync(path, Token);

		Assert.AreEqual(RemoteEntryKind.File, entry.Kind, reason);
		Assert.IsNull(entry.Mode, reason);
		Assert.IsNotEmpty(Sent(server, "LIST"), "the listing was asked for: " + reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_connection_that_is_reset_at_the_listing_of_the_folder_above_is_a_lost_connection_that_names_the_folder_and_not_the_item()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		server.Add("/a.txt", [1]);
		server.ResetOn = static verb => verb is "LIST";
		await using FtpSession session = await server.ConnectAsync(Token);

		RemoteFileException error = await Assert.ThrowsAsync<RemoteFileException>(async () => await ((IRemoteFileSession)session).StatWithPermissionsAsync("/a.txt", Token));

		Assert.AreEqual(RemoteFailureReason.ConnectionLost, error.Reason);
		Assert.AreEqual("/", error.Path, "the folder that was listed");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_walk_that_loses_the_connection_when_it_looks_for_the_bits_of_the_named_item_ends_with_the_shared_failure()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		server.Add("/a.txt", [1]);
		server.ResetOn = static verb => verb is "LIST";
		await using FtpSession session = await server.ConnectAsync(Token);

		RemoteFileException error = await Assert.ThrowsAsync<RemoteFileException>(async () => await ((IRemoteFileSession)session).ChangePermissionsAsync("/a.txt", PermissionChange.Of(Oct("100"), 0), cancellationToken: Token));

		Assert.AreEqual(RemoteFailureReason.ConnectionLost, error.Reason);
	}
}
