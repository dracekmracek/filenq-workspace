// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.TestSupport;
using static FilenQ.Ftp.Tests.FtpTestHelpers;

namespace FilenQ.Ftp.Tests;

/// <summary>Listing and describing what is on a real FTP server. The served file system is the witness.</summary>
[TestClass]
public sealed class FtpBrowsingTests
{
	private static readonly FtpServerOptions s_withoutMachineListing = new() { Mode = FtpServerMode.Plain, DisabledCommands = ["MLSD", "MLST"] };

	public TestContext TestContext { get; set; } = null!;

	private static readonly FtpServerOptions s_plain = new() { Mode = FtpServerMode.Plain };

	// ------------------------------------------------------------------ listing

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_is_listed_with_names_kinds_sizes_and_exact_times()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync());
		await File.WriteAllTextAsync(server.Path("a.txt"), "hello", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path(".hidden"), "x", TestContext.CancellationToken);
		Directory.CreateDirectory(server.Path("sub"));
		DateTime written = new(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
		File.SetLastWriteTimeUtc(server.Path("a.txt"), written);

		await using FtpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		List<FtpEntry> entries = await session.ListAsync("/", TestContext.CancellationToken).ReadAsync(TestContext.CancellationToken);

		CollectionAssert.AreEqual(new[] { ".hidden", "a.txt", "sub" }, Names(entries));

		FtpEntry file = entries.Single(static e => e.Name == "a.txt");
		FtpEntry folder = entries.Single(static e => e.Name == "sub");

		Assert.AreEqual(FtpEntryKind.File, file.Kind);
		Assert.AreEqual("/a.txt", file.FullPath);
		Assert.AreEqual(5L, file.Size);
		Assert.AreEqual(new DateTimeOffset(written), file.Modified);
		Assert.IsTrue(file.IsModifiedExact);
		Assert.AreEqual(FtpEntryKind.Directory, folder.Kind);
		Assert.IsTrue(file.IsFile && !file.IsDirectory && !file.IsSymbolicLink);
		Assert.IsTrue(session.Features.HasFlag(FtpServerFeatures.MachineListing));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_empty_folder_is_not_a_failure()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		Directory.CreateDirectory(server.Path("empty"));

		await using FtpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		Assert.IsEmpty(await session.ListAsync("/empty", TestContext.CancellationToken).ReadAsync(TestContext.CancellationToken));
		Assert.AreEqual(FtpSessionState.Connected, session.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Names_with_spaces_and_accents_survive()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await File.WriteAllTextAsync(server.Path("žluťoučký kůň.txt"), "x", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("with  two  spaces.txt"), "yy", TestContext.CancellationToken);
		Directory.CreateDirectory(server.Path("složka s mezerou"));
		await File.WriteAllTextAsync(server.Path("složka s mezerou/uvnitř.txt"), "zzz", TestContext.CancellationToken);

		await using FtpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		CollectionAssert.AreEqual(new[] { "složka s mezerou", "with  two  spaces.txt", "žluťoučký kůň.txt" }, Names(await session.ListAsync("/", TestContext.CancellationToken).ReadAsync(TestContext.CancellationToken)));
		CollectionAssert.AreEqual(new[] { "uvnitř.txt" }, Names(await session.ListAsync("/složka s mezerou", TestContext.CancellationToken).ReadAsync(TestContext.CancellationToken)));

		FtpEntry stat = await session.StatAsync("/složka s mezerou/uvnitř.txt", TestContext.CancellationToken);

		Assert.AreEqual(3L, stat.Size);
		Assert.AreEqual("uvnitř.txt", stat.Name);
		Assert.IsTrue(await session.ExistsAsync("/žluťoučký kůň.txt", TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Listing_a_folder_that_does_not_exist_is_not_found_and_not_an_empty_folder()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await using FtpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(
			async () => _ = await session.ListAsync("/missing", TestContext.CancellationToken).ReadAsync(TestContext.CancellationToken));

		Assert.AreEqual(FtpFailureReason.NotFound, failure.Reason);
		Assert.AreEqual("/missing", failure.Path);
		Assert.AreEqual(FtpSessionState.Connected, session.State, "A refused listing says nothing about the connection.");
		Assert.HasCount(1, Received(server.Fixture, "MLSD"), "A machine-readable listing that was refused was asked for again: " + string.Join("; ", server.Fixture.ReadCommands()));

		// The connection goes on.
		Assert.IsEmpty(await session.ListAsync("/", TestContext.CancellationToken).ReadAsync(TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Listing_a_file_is_not_a_directory()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await File.WriteAllTextAsync(server.Path("a.txt"), "x", TestContext.CancellationToken);
		await using FtpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(
			async () => _ = await session.ListAsync("/a.txt", TestContext.CancellationToken).ReadAsync(TestContext.CancellationToken));

		Assert.AreEqual(FtpFailureReason.NotADirectory, failure.Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_without_machine_listing_is_listed_in_the_style_of_ls_with_permissions_and_links()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_withoutMachineListing));
		await File.WriteAllTextAsync(server.Path("a.txt"), "hello", TestContext.CancellationToken);
		File.SetUnixFileMode(server.Path("a.txt"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
		Directory.CreateDirectory(server.Path("sub"));
		File.CreateSymbolicLink(server.Path("link"), "a.txt");

		await using FtpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		Assert.IsFalse(session.Features.HasFlag(FtpServerFeatures.MachineListing));

		List<FtpEntry> entries = await session.ListAsync("/", TestContext.CancellationToken).ReadAsync(TestContext.CancellationToken);

		CollectionAssert.AreEqual(new[] { "a.txt", "link", "sub" }, Names(entries));

		FtpEntry file = entries.Single(static e => e.Name == "a.txt");
		FtpEntry link = entries.Single(static e => e.Name == "link");

		Assert.AreEqual(Convert.ToInt32("644", 8), file.Mode);
		Assert.AreEqual(5L, file.Size);
		Assert.IsFalse(file.IsModifiedExact, "A time in the style of ls is the server's local time to the minute.");
		Assert.IsNotNull(file.Owner);
		Assert.AreEqual(FtpEntryKind.SymbolicLink, link.Kind);
		Assert.AreEqual("/a.txt", link.LinkTarget, "This server shows the target as a path of its own root.");
		Assert.AreEqual(FtpEntryKind.Directory, entries.Single(static e => e.Name == "sub").Kind);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_refuses_the_hidden_files_option_is_listed_without_it_and_asked_again()
	{
		// pyftpdlib reads "LIST -a /folder" as the path "-a /folder" and refuses it: a stand-in for the servers that do not know the option.
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_withoutMachineListing));
		Directory.CreateDirectory(server.Path("sub"));
		await File.WriteAllTextAsync(server.Path("sub/a.txt"), "x", TestContext.CancellationToken);

		await using FtpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		CollectionAssert.AreEqual(new[] { "a.txt" }, Names(await session.ListAsync("/sub", TestContext.CancellationToken).ReadAsync(TestContext.CancellationToken)));

		string[] listings = Received(server.Fixture, "LIST");

		CollectionAssert.AreEqual(new[] { "LIST -a /sub", "LIST /sub" }, listings, "The option was asked for first, and the listing without it was the second try: " + string.Join("; ", server.Fixture.ReadCommands()));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_option_for_hidden_entries_is_not_sent_when_it_is_not_asked_for()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_withoutMachineListing));
		await File.WriteAllTextAsync(server.Path("a.txt"), "x", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path(".hidden"), "x", TestContext.CancellationToken);

		await using FtpSession session = await FtpSession.ConnectAsync(server.Connection(), new FtpOptions { KeepAliveInterval = TimeSpan.Zero, ListHiddenEntries = false }, TestContext.CancellationToken);

		// This server lists every entry whatever the option; what the test pins is what was sent.
		CollectionAssert.AreEqual(new[] { ".hidden", "a.txt" }, Names(await session.ListAsync("/", TestContext.CancellationToken).ReadAsync(TestContext.CancellationToken)));

		string[] listings = Received(server.Fixture, "LIST");

		Assert.IsNotEmpty(listings);
		Assert.IsEmpty(listings.Where(static c => c.Contains("-a", StringComparison.Ordinal)), "The option was not asked for.");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Listing_a_file_without_machine_listing_is_not_a_listing_of_a_folder_holding_that_file()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_withoutMachineListing));
		await File.WriteAllTextAsync(server.Path("a.txt"), "x", TestContext.CancellationToken);
		await using FtpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		// A server answers "LIST file" with the line of that file: it is not the content of a folder.
		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(
			async () => _ = await session.ListAsync("/a.txt", TestContext.CancellationToken).ReadAsync(TestContext.CancellationToken));

		Assert.AreEqual(FtpFailureReason.NotADirectory, failure.Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_link_to_a_folder_is_a_folder_even_when_the_folder_holds_one_file_named_like_the_link()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_withoutMachineListing));
		Directory.CreateDirectory(server.Path("real"));
		await File.WriteAllTextAsync(server.Path("real/link"), "x", TestContext.CancellationToken);
		File.CreateSymbolicLink(server.Path("link"), server.Path("real"));
		await using FtpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		// "LIST /link" is answered with the one line "link", as "LIST file" is: only a look at what /link is tells the two apart.
		CollectionAssert.AreEqual(new[] { "link" }, Names(await session.ListAsync("/link", TestContext.CancellationToken).ReadAsync(TestContext.CancellationToken)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_link_to_a_folder_that_may_not_be_read_is_denied_and_not_taken_for_a_file()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_withoutMachineListing));
		Directory.CreateDirectory(server.Path("closed"));
		File.CreateSymbolicLink(server.Path("link"), server.Path("closed"));
		File.SetUnixFileMode(server.Path("closed"), UnixFileMode.None);

		try
		{
			await using FtpSession session = await server.ConnectAsync(TestContext.CancellationToken);

			FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(
				async () => _ = await session.ListAsync("/link", TestContext.CancellationToken).ReadAsync(TestContext.CancellationToken));

			Assert.AreEqual(FtpFailureReason.PermissionDenied, failure.Reason, failure.ToString());
		}
		finally
		{
			File.SetUnixFileMode(server.Path("closed"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_with_more_entries_than_the_bound_is_listed_up_to_the_bound_and_the_connection_goes_on()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		Directory.CreateDirectory(server.Path("big"));

		for (int i = 0; i < 150; i++)
			await File.WriteAllTextAsync(server.Path($"big/file{i:D3}.txt"), "x", TestContext.CancellationToken);

		Directory.CreateDirectory(server.Path("small"));
		await File.WriteAllTextAsync(server.Path("small/one.txt"), "x", TestContext.CancellationToken);

		await using FtpSession session = await FtpSession.ConnectAsync(server.Connection(), new FtpOptions { KeepAliveInterval = TimeSpan.Zero, MaxEntriesPerFolder = 100 }, TestContext.CancellationToken);

		List<FtpEntry> read = [];

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(
			async () =>
			{
				await foreach (FtpEntry entry in session.ListAsync("/big", TestContext.CancellationToken))
					read.Add(entry);
			});

		Assert.AreEqual(FtpFailureReason.FolderTooLarge, failure.Reason);
		Assert.HasCount(100, read, "The entries up to the bound are handed out before the failure.");
		Assert.AreEqual(FtpSessionState.Connected, session.State);

		// The data connection of the cut listing was dropped, and the next request is answered as usual.
		CollectionAssert.AreEqual(new[] { "one.txt" }, Names(await session.ListAsync("/small", TestContext.CancellationToken).ReadAsync(TestContext.CancellationToken)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_of_exactly_the_bound_is_not_too_large()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));

		for (int i = 0; i < 100; i++)
			await File.WriteAllTextAsync(server.Path($"file{i:D3}.txt"), "x", TestContext.CancellationToken);

		await using FtpSession session = await FtpSession.ConnectAsync(server.Connection(), new FtpOptions { KeepAliveInterval = TimeSpan.Zero, MaxEntriesPerFolder = 100 }, TestContext.CancellationToken);

		Assert.HasCount(100, await session.ListAsync("/", TestContext.CancellationToken).ReadAsync(TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_name_that_holds_a_line_break_does_not_inject_anything_and_does_not_hide_the_rest()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await File.WriteAllTextAsync(server.Path("ok.txt"), "x", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("evil\r\n226 Transfer complete.\r\n-rw-r--r-- 1 u g 0 Jan 1 00:00 injected.txt"), "x", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("a\nb.txt"), "x", TestContext.CancellationToken);

		await using FtpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		List<FtpEntry> entries = await session.ListAsync("/", TestContext.CancellationToken).ReadAsync(TestContext.CancellationToken);

		Assert.IsTrue(entries.Any(static e => e.Name == "ok.txt"));
		Assert.IsTrue(entries.All(static e => FtpPath.IsValidName(e.Name)), string.Join("|", entries.Select(static e => e.Name)));
		Assert.IsFalse(entries.Any(static e => e.Name.Contains('\n', StringComparison.Ordinal) || e.Name.Contains('\r', StringComparison.Ordinal)));

		// And the connection still works: nothing in the names confused the conversation.
		Assert.IsTrue(await session.ExistsAsync("/ok.txt", TestContext.CancellationToken));
	}

	// ------------------------------------------------------------------ stat and exists

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Stat_describes_a_file_a_folder_and_the_root_and_says_not_found_for_the_rest()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await File.WriteAllTextAsync(server.Path("a.txt"), "hello", TestContext.CancellationToken);
		Directory.CreateDirectory(server.Path("sub"));
		await using FtpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		FtpEntry file = await session.StatAsync("/a.txt", TestContext.CancellationToken);
		FtpEntry folder = await session.StatAsync("/sub/", TestContext.CancellationToken);
		FtpEntry root = await session.StatAsync("/", TestContext.CancellationToken);

		Assert.AreEqual(FtpEntryKind.File, file.Kind);
		Assert.AreEqual(5L, file.Size);
		Assert.AreEqual("a.txt", file.Name);
		Assert.AreEqual("/a.txt", file.FullPath);
		Assert.AreEqual(FtpEntryKind.Directory, folder.Kind);
		Assert.AreEqual("/sub", folder.FullPath);
		Assert.AreEqual(FtpEntryKind.Directory, root.Kind);

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.StatAsync("/nothing", TestContext.CancellationToken));

		Assert.AreEqual(FtpFailureReason.NotFound, failure.Reason);
		Assert.IsFalse(await session.ExistsAsync("/nothing", TestContext.CancellationToken));
		Assert.IsFalse(await session.ExistsAsync("/sub/nothing", TestContext.CancellationToken));
		Assert.IsTrue(await session.ExistsAsync("/a.txt", TestContext.CancellationToken));
		Assert.IsTrue(await session.ExistsAsync("/sub", TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Stat_works_without_machine_listing_too()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_withoutMachineListing));
		await File.WriteAllTextAsync(server.Path("a.txt"), "hello", TestContext.CancellationToken);
		Directory.CreateDirectory(server.Path("sub"));
		await using FtpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		Assert.AreEqual(5L, (await session.StatAsync("/a.txt", TestContext.CancellationToken)).Size);
		Assert.AreEqual(FtpEntryKind.Directory, (await session.StatAsync("/sub", TestContext.CancellationToken)).Kind);
		Assert.IsFalse(await session.ExistsAsync("/nothing", TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Stat_takes_the_time_from_the_machine_listing_and_asks_for_no_other()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await File.WriteAllTextAsync(server.Path("a.txt"), "hello", TestContext.CancellationToken);
		DateTime written = new(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
		File.SetLastWriteTimeUtc(server.Path("a.txt"), written);
		await using FtpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		FtpEntry file = await session.StatAsync("/a.txt", TestContext.CancellationToken);

		Assert.AreEqual(new DateTimeOffset(written), file.Modified);
		Assert.IsTrue(file.IsModifiedExact);
		Assert.IsEmpty(Received(server.Fixture, "MDTM"), "The time was asked for again when the machine listing had it exactly: " + string.Join("; ", server.Fixture.ReadCommands()));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Stat_without_machine_listing_takes_the_exact_time_of_a_file_from_MDTM_and_asks_for_none_of_a_folder()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_withoutMachineListing));
		await File.WriteAllTextAsync(server.Path("a.txt"), "hello", TestContext.CancellationToken);
		Directory.CreateDirectory(server.Path("sub"));
		DateTime written = new(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
		File.SetLastWriteTimeUtc(server.Path("a.txt"), written);
		await using FtpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		FtpEntry file = await session.StatAsync("/a.txt", TestContext.CancellationToken);
		FtpEntry folder = await session.StatAsync("/sub", TestContext.CancellationToken);

		Assert.AreEqual(new DateTimeOffset(written), file.Modified, "The time of a listing in the style of ls is to the minute and in the local time of the server.");
		Assert.IsTrue(file.IsModifiedExact);
		Assert.AreEqual(FtpEntryKind.Directory, folder.Kind);
		CollectionAssert.AreEqual(new[] { "MDTM /a.txt" }, Received(server.Fixture, "MDTM"), "Only the time of the file is asked for.");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_session_says_where_it_starts_and_what_the_server_can_do()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await using FtpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		Assert.AreEqual("/", session.InitialDirectory);
		Assert.AreEqual($"127.0.0.1:{server.Fixture.Port}", session.Endpoint);
		Assert.IsTrue(session.Features.HasFlag(FtpServerFeatures.Size | FtpServerFeatures.ModifiedTime | FtpServerFeatures.SetModifiedTime | FtpServerFeatures.Resume | FtpServerFeatures.MachineListing), session.Features.ToString());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Calls_made_at_the_same_time_are_answered_one_after_the_other_each_with_its_own_answer()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));

		for (int i = 0; i < 6; i++)
		{
			Directory.CreateDirectory(server.Path($"d{i}"));
			await File.WriteAllTextAsync(server.Path($"d{i}/f{i}.txt"), new string('x', i + 1), TestContext.CancellationToken);
		}

		await using FtpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		Task<List<FtpEntry>>[] lists = [.. Enumerable.Range(0, 6).Select(i => session.ListAsync($"/d{i}", TestContext.CancellationToken).ReadAsync(TestContext.CancellationToken))];
		Task<FtpEntry>[] stats = [.. Enumerable.Range(0, 6).Select(i => session.StatAsync($"/d{i}/f{i}.txt", TestContext.CancellationToken))];

		await Task.WhenAll([.. lists, .. stats]);

		for (int i = 0; i < 6; i++)
		{
			CollectionAssert.AreEqual(new[] { $"f{i}.txt" }, Names(await lists[i]));
			Assert.AreEqual(i + 1L, (await stats[i]).Size);
		}
	}
}
