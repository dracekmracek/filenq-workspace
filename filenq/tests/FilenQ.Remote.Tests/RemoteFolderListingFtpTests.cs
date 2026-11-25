// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.RemoteFiles;
using FilenQ.TestSupport;

namespace FilenQ.Remote.Tests;

/// <summary>
/// A folder read page after page over an FTP login, against a real FTP server (pyftpdlib) with TLS. An FTP session reads a folder completely before it returns the first entry (the connection has
/// one conversation, so a slow reader must not hold it), which is what the file manager sees as: all pages come from one listing on the server, a page at zero lists the folder afresh, the session is
/// leased only while the listing is open, and a folder that is not there ends the read with an exception that leaves a listing that can be read again. (A server that is gone is the business of the session: the
/// listing leaves it to the session's own tests, because the client library notices a connection that the server closed during a request only after the time limit.)
/// </summary>
[TestClass]
public sealed class RemoteFolderListingFtpTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	private static string[] Names(IReadOnlyList<RemoteEntry> page)
		=> [.. page.Select(static entry => entry.Name)];

	private static int ListingsSeenBy(FtpServerFixture server)
		=> server.ReadCommands().Count(static command => command.StartsWith("MLSD", StringComparison.Ordinal) || command.StartsWith("LIST", StringComparison.Ordinal));

	private static async Task WaitUntilAsync(Func<bool> condition, string what)
	{
		for (int attempt = 0; attempt < 300 && !condition(); attempt++)
			await Task.Delay(50);

		Assert.IsTrue(condition(), what);
	}

	private static void CreateFiles(string folder, int count, int first = 0)
	{
		_ = Directory.CreateDirectory(folder);

		for (int i = first; i < first + count; i++)
			File.WriteAllText(Path.Combine(folder, $"f{i:D5}.txt"), "x");
	}

	/// <summary>A server, a registry of sessions and a count of the leases that listings take and give back.</summary>
	private sealed class Rig : IAsyncDisposable
	{
		private readonly RemoteSessions _sessions;
		private int _opened;
		private int _released;

		private Rig(FtpServerFixture server, RemoteSessions sessions, RemoteTarget target)
		{
			Server = server;
			_sessions = sessions;
			Target = target;
		}

		public FtpServerFixture Server { get; }

		public RemoteTarget Target { get; }

		public int Opened
			=> Volatile.Read(ref _opened);

		public int Released
			=> Volatile.Read(ref _released);

		/// <summary>The path of a folder of the server on this computer.</summary>
		public string LocalFolder(string name)
			=> Path.Combine(Server.RootDirectory, name);

		public static async Task<Rig> StartAsync()
		{
			FtpServerFixture server = await FtpTestProfiles.StartAsync();
			Harness harness = new();
			harness.Interaction.OnCertificate = _ => true;
			(HostProfile profile, FtpEndpoint endpoint) = await FtpTestProfiles.MakeWithSavedPasswordAsync(server, harness);

			return new Rig(server, new RemoteSessions(harness.Connector, logger: harness.Logger), RemoteTarget.ForProfile(profile, endpoint));
		}

		public async ValueTask<RemoteSessionLease> OpenAsync(CancellationToken cancellationToken)
		{
			RemoteSessionLease inner = await _sessions.LeaseBrowsingAsync(Target, cancellationToken);

			_ = Interlocked.Increment(ref _opened);

			return new RemoteSessionLease(Target, inner.Session, isTransfer: false, async () =>
			{
				_ = Interlocked.Increment(ref _released);

				await inner.DisposeAsync();
			});
		}

		public RemoteFolderListing Listing(string path, Func<RemoteEntry, bool>? include = null, TimeSpan? idleTimeout = null, TimeProvider? time = null)
			=> new(OpenAsync, path, include, idleTimeout, time);

		/// <summary>The names in the order the server lists them, read in one go on a lease of its own.</summary>
		public async Task<string[]> ReferenceAsync(string path, CancellationToken cancellationToken)
		{
			await using RemoteSessionLease lease = await _sessions.LeaseBrowsingAsync(Target, cancellationToken);

			List<string> names = [];

			await foreach (RemoteEntry entry in lease.Session.ListAsync(path, cancellationToken))
				names.Add(entry.Name);

			return [.. names];
		}

		public async ValueTask DisposeAsync()
		{
			await _sessions.DisposeAsync();
			await Server.DisposeAsync();
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task All_pages_of_a_folder_come_from_one_listing_on_the_server()
	{
		await using Rig rig = await Rig.StartAsync();
		CreateFiles(rig.LocalFolder("many"), 25);
		string[] reference = await rig.ReferenceAsync("/many", Token);
		int before = ListingsSeenBy(rig.Server);
		await using RemoteFolderListing listing = rig.Listing("/many");

		IReadOnlyList<RemoteEntry> first = await listing.ReadAsync(0, 8, Token);
		IReadOnlyList<RemoteEntry> second = await listing.ReadAsync(8, 10, Token);
		IReadOnlyList<RemoteEntry> last = await listing.ReadAsync(18, 10, Token);

		Assert.HasCount(8, first);
		Assert.HasCount(10, second);
		Assert.HasCount(7, last);
		CollectionAssert.AreEqual(reference, new[] { first, second, last }.SelectMany(Names).ToArray());
		Assert.IsEmpty(await listing.ReadAsync(25, 10, Token), "a listing that ended answers with nothing");
		Assert.AreEqual(1, ListingsSeenBy(rig.Server) - before, "one listing on the server for all the pages, and none for the page after the end");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_page_that_starts_at_zero_lists_the_folder_afresh_and_sees_what_changed()
	{
		await using Rig rig = await Rig.StartAsync();
		CreateFiles(rig.LocalFolder("changing"), 3);
		int before = ListingsSeenBy(rig.Server);
		await using RemoteFolderListing listing = rig.Listing("/changing");

		Assert.HasCount(3, await listing.ReadAsync(0, 10, Token));

		CreateFiles(rig.LocalFolder("changing"), 1, first: 3);

		Assert.HasCount(4, await listing.ReadAsync(0, 10, Token));
		Assert.AreEqual(2, ListingsSeenBy(rig.Server) - before, "each of the two reads from zero listed the folder");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_session_is_leased_while_the_listing_is_open_and_given_back_when_it_ends()
	{
		await using Rig rig = await Rig.StartAsync();
		CreateFiles(rig.LocalFolder("many"), 25);
		await using RemoteFolderListing listing = rig.Listing("/many");

		Assert.HasCount(8, await listing.ReadAsync(0, 8, Token));
		Assert.AreEqual(1, rig.Opened);
		Assert.AreEqual(0, rig.Released, "the listing is open");

		Assert.HasCount(17, await listing.ReadAsync(8, 100, Token));
		Assert.AreEqual(1, rig.Released, "the listing ended, and the session was given back with the last page");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_listing_that_nobody_reads_gives_its_session_back_and_the_next_page_lists_again_and_skips_what_was_delivered()
	{
		await using Rig rig = await Rig.StartAsync();
		CreateFiles(rig.LocalFolder("many"), 100);
		string[] reference = await rig.ReferenceAsync("/many", Token);
		int before = ListingsSeenBy(rig.Server);
		ManualTimeProvider time = new();
		await using RemoteFolderListing listing = rig.Listing("/many", idleTimeout: TimeSpan.FromSeconds(30), time: time);

		CollectionAssert.AreEqual(reference[0..8], Names(await listing.ReadAsync(0, 8, Token)));

		time.Advance(TimeSpan.FromSeconds(29));

		Assert.AreEqual(0, rig.Released, "29 seconds is not idle");

		time.Advance(TimeSpan.FromSeconds(1));
		await WaitUntilAsync(() => rig.Released == 1, "the idle listing gave its session back");

		CollectionAssert.AreEqual(reference[8..16], Names(await listing.ReadAsync(8, 8, Token)), "the next page lists again and skips what was delivered");
		Assert.AreEqual(2, rig.Opened);
		Assert.AreEqual(2, ListingsSeenBy(rig.Server) - before);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_filter_decides_which_entries_count_and_every_page_but_the_last_is_full()
	{
		await using Rig rig = await Rig.StartAsync();
		CreateFiles(rig.LocalFolder("mixed"), 30);
		_ = Directory.CreateDirectory(Path.Combine(rig.LocalFolder("mixed"), "sub-a"));
		_ = Directory.CreateDirectory(Path.Combine(rig.LocalFolder("mixed"), "sub-b"));
		await using RemoteFolderListing listing = rig.Listing("/mixed", static entry => entry.Kind is RemoteEntryKind.File);

		IReadOnlyList<RemoteEntry> first = await listing.ReadAsync(0, 12, Token);
		IReadOnlyList<RemoteEntry> second = await listing.ReadAsync(12, 12, Token);
		IReadOnlyList<RemoteEntry> third = await listing.ReadAsync(24, 12, Token);

		Assert.HasCount(12, first);
		Assert.HasCount(12, second);
		Assert.HasCount(6, third, "30 files, and the two folders were left out");
		Assert.IsTrue(first.Concat(second).Concat(third).All(static entry => entry.Kind is RemoteEntryKind.File));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_that_is_not_there_fails_the_read_and_the_listing_can_be_read_again()
	{
		await using Rig rig = await Rig.StartAsync();
		await using RemoteFolderListing listing = rig.Listing("/later");

		RemoteFileException failure = await Assert.ThrowsAsync<RemoteFileException>(async () => await listing.ReadAsync(0, 10, Token));

		Assert.AreEqual(RemoteFailureReason.NotFound, failure.Reason);
		Assert.AreEqual(rig.Opened, rig.Released, "the session was given back");

		CreateFiles(rig.LocalFolder("later"), 4);

		Assert.HasCount(4, await listing.ReadAsync(0, 10, Token), "the next read lists the folder anew");
	}
}
