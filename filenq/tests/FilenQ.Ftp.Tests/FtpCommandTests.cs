// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles;
using FilenQ.TestSupport;
using static FilenQ.Ftp.Tests.FtpTestHelpers;

namespace FilenQ.Ftp.Tests;

/// <summary>
/// What the session sends to the letter, and how it reads the answers of servers that answer differently from the one that serves as the oracle: the limits of the values that are sent, refusals that are
/// told apart by looking at the path, what a listing asks for. The server is <see cref="FakeFtpServer"/>, which makes no folders and keeps no links, so that what is looked at is what the client asked for.
/// </summary>
[TestClass]
public sealed class FtpCommandTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	private static string[] Sent(FakeFtpServer server, string command)
		=> [.. server.Commands.Where(line => line == command || line.StartsWith(command + " ", StringComparison.Ordinal))];

	// ------------------------------------------------------------------ the times that are read

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_gives_fractions_of_a_second_gives_a_time_to_the_second_that_is_still_exact()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		server.GiveFractionsOfSeconds = true;
		server.Add("/a.txt", [1, 2, 3], new DateTimeOffset(2021, 6, 7, 8, 9, 10, 987, TimeSpan.Zero));
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpEntry entry = await session.StatAsync("/a.txt", Token);

		Assert.AreEqual(new DateTimeOffset(2021, 6, 7, 8, 9, 10, TimeSpan.Zero), entry.Modified, "the same time, to the second, as a time that a journal keeps");
		Assert.IsTrue(entry.IsModifiedExact);
	}

	// ------------------------------------------------------------------ the values that are sent

	[TestMethod]
	[DataRow(0, "000")]
	[DataRow(7, "007")]
	[DataRow(0x1A4, "644")]
	[DataRow(0x800, "4000")]
	[DataRow(0xFFF, "7777")]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_mode_is_sent_in_octal_with_three_digits_at_least_and_all_twelve_bits_are_allowed(int mode, string octal)
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		server.Add("/a.txt", [1]);
		await using FtpSession session = await server.ConnectAsync(Token);

		await session.SetPermissionsAsync("/a.txt", mode, Token);

		CollectionAssert.AreEqual(new[] { $"SITE CHMOD {octal} /a.txt" }, Sent(server, "SITE"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_change_of_some_bits_asks_the_listing_of_the_folder_above_for_the_bits_that_the_machine_readable_answer_does_not_give()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		server.Add("/a.txt", [1]);
		await using FtpSession session = await server.ConnectAsync(Token);

		PermissionChangeResult result = await ((IRemoteFileSession)session).ChangePermissionsAsync("/a.txt", PermissionChange.Difference(Convert.ToInt32("644", 8), Convert.ToInt32("664", 8)), cancellationToken: Token);

		Assert.AreEqual((1, 0, 0), (result.Changed, result.Unchanged, result.FailuresTotal));
		CollectionAssert.AreEqual(new[] { "SITE CHMOD 664 /a.txt" }, Sent(server, "SITE"), string.Join(" | ", server.Commands));
		Assert.HasCount(1, Sent(server, "LIST"), "the bits come from the listing of the folder above, once: " + string.Join(" | ", server.Commands));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_bits_of_an_item_are_read_from_the_listing_of_the_folder_above_only_when_a_screen_asks_for_them()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		server.Add("/a.txt", [1]);
		await using FtpSession session = await server.ConnectAsync(Token);

		RemoteEntry plain = await ((IRemoteFileSession)session).StatAsync("/a.txt", Token);

		Assert.IsNull(plain.Mode, "the machine-readable answer of this server has no bits");
		Assert.IsEmpty(Sent(server, "LIST"), "a stat is one request and asks for nothing more");

		RemoteEntry withBits = await ((IRemoteFileSession)session).StatWithPermissionsAsync("/a.txt", Token);

		Assert.AreEqual(Convert.ToInt32("644", 8), withBits.Mode);
		Assert.AreEqual("user", withBits.Owner);
		Assert.AreEqual("group", withBits.Group);
		Assert.HasCount(1, Sent(server, "LIST"), string.Join(" | ", server.Commands));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_change_that_gives_every_item_the_same_bits_needs_no_listing_to_know_them()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		server.Add("/a.txt", [1]);
		await using FtpSession session = await server.ConnectAsync(Token);

		_ = await ((IRemoteFileSession)session).ChangePermissionsAsync("/a.txt", PermissionChange.Exact(Convert.ToInt32("600", 8)), cancellationToken: Token);

		CollectionAssert.AreEqual(new[] { "SITE CHMOD 600 /a.txt" }, Sent(server, "SITE"));
		Assert.IsEmpty(Sent(server, "LIST"), string.Join(" | ", server.Commands));
	}

	[TestMethod]
	[DataRow(1970, 1, 1, 0, 0, 0, "19700101000000")]
	[DataRow(1970, 6, 1, 12, 30, 0, "19700601123000")]
	[DataRow(9999, 1, 1, 0, 0, 0, "99990101000000")]
	[DataRow(9999, 12, 31, 23, 59, 59, "99991231235959")]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_time_from_the_first_second_of_1970_to_the_last_of_9999_is_sent_as_it_is(int year, int month, int day, int hour, int minute, int second, string stamp)
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		server.AdvertiseMfmt = true;
		server.Add("/a.txt", [1]);
		await using FtpSession session = await server.ConnectAsync(Token);

		await session.SetModifiedTimeAsync("/a.txt", new DateTimeOffset(year, month, day, hour, minute, second, TimeSpan.Zero), Token);

		CollectionAssert.AreEqual(new[] { $"MFMT {stamp} /a.txt" }, Sent(server, "MFMT"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_time_is_sent_in_utc_whatever_the_offset_it_was_given_in()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		server.AdvertiseMfmt = true;
		server.Add("/a.txt", [1]);
		await using FtpSession session = await server.ConnectAsync(Token);

		await session.SetModifiedTimeAsync("/a.txt", new DateTimeOffset(2021, 3, 4, 1, 6, 7, TimeSpan.FromHours(2)), Token);

		CollectionAssert.AreEqual(new[] { "MFMT 20210303230607 /a.txt" }, Sent(server, "MFMT"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Missing_parent_folders_are_asked_for_by_their_absolute_paths()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		await using FtpSession session = await server.ConnectAsync(Token);

		_ = await Assert.ThrowsAsync<FtpOperationException>(() => session.CreateDirectoryAsync("/x/y", createParents: true, Token));

		// A path without the slash would be read from the working directory of the connection, wherever that is.
		CollectionAssert.AreEqual(new[] { "MKD /x" }, Sent(server, "MKD"));
	}

	[TestMethod]
	[DataRow("/home/user", "/home/user")]
	[DataRow("/", "/")]
	[DataRow("home/user", "/")]
	[DataRow("", "/")]
	[DataRow("/home/\u0001user", "/")]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_initial_folder_is_the_one_the_server_names_when_it_is_an_absolute_path_without_control_characters(string said, string expected)
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		server.WorkingDirectory = said;
		await using FtpSession session = await server.ConnectAsync(Token);

		Assert.AreEqual(expected, session.InitialDirectory);
	}

	// ------------------------------------------------------------------ refusals that mean more than their code

	[TestMethod]
	[DataRow("521 Directory already exists.", "/taken", FtpFailureReason.AlreadyExists)]
	[DataRow("550 Cannot create the directory.", "/taken", FtpFailureReason.AlreadyExists)]
	[DataRow("550 Not a directory.", "/taken/below", FtpFailureReason.NotADirectory)]
	[DataRow("521 Not a directory.", "/taken/below", FtpFailureReason.NotADirectory)]
	[DataRow("550 Cannot create the directory.", "/missing/below", FtpFailureReason.NotFound)]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_refused_folder_is_explained_by_what_is_at_the_path_and_above_it(string refusal, string path, FtpFailureReason expected)
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		server.Add("/taken", [1]);
		server.MakeDirectoryReply = refusal;
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.CreateDirectoryAsync(path, cancellationToken: Token));

		Assert.AreEqual(expected, failure.Reason, failure.ToString());
		Assert.AreEqual(path, failure.Path);
		Assert.AreEqual(FtpSessionState.Connected, session.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_refuses_to_rename_onto_a_file_is_not_taken_for_a_target_that_was_in_the_way()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		server.Add("/a.txt", [1]);
		server.Add("/b.txt", [2]);
		server.RenameToReply = "550 Cannot rename over a file.";
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.RenameAsync("/a.txt", "/b.txt", overwrite: true, Token));

		Assert.AreEqual(FtpFailureReason.Unsupported, failure.Reason, "The caller allowed the replacement: it is the server that cannot do it.");
		CollectionAssert.AreEqual(new[] { "/a.txt", "/b.txt" }, server.Files.Keys.Order(StringComparer.Ordinal).ToArray());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_target_that_appears_between_the_look_and_the_rename_is_reported_as_one_that_exists()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		server.Add("/a.txt", [1]);
		server.RenameToReply = "550 The target exists.";
		server.OnRenameFrom = _ => server.Add("/b.txt", [2]);
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.RenameAsync("/a.txt", "/b.txt", cancellationToken: Token));

		Assert.AreEqual(FtpFailureReason.AlreadyExists, failure.Reason, failure.ToString());
		Assert.AreEqual("/b.txt", failure.Path);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_name_that_the_server_cannot_make_sense_of_is_not_there_and_no_failure()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		server.NotFoundReply = "501 Syntax error in parameters or arguments.";
		await using FtpSession session = await server.ConnectAsync(Token);

		Assert.IsFalse(await session.ExistsAsync("/anything", Token));

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.StatAsync("/anything", Token));

		Assert.AreEqual(FtpFailureReason.NotFound, failure.Reason);
		Assert.AreEqual(FtpSessionState.Connected, session.State);
	}

	// ------------------------------------------------------------------ listings

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_listing_asks_for_the_hidden_entries_and_a_server_that_knows_the_option_is_asked_once()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		server.AdvertiseMachineListing = false;
		server.Add("/a.txt", [1]);
		await using FtpSession session = await server.ConnectAsync(Token);

		CollectionAssert.AreEqual(new[] { "a.txt" }, Names(await session.ListAsync("/", Token).ReadAsync(Token)));

		string[] listings = Sent(server, "LIST");

		Assert.HasCount(1, listings, string.Join(" | ", server.Commands));
		Assert.StartsWith("LIST -a", listings[0], "The entries that start with a dot were not asked for.");
	}
}
