// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using FilenQ.Connections.HostKeys;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.RemoteFiles;
using FilenQ.Sftp;
using FilenQ.TestSupport;

namespace FilenQ.Remote.Tests;

/// <summary>
/// A folder read page after page the way a file manager asks for it, against a real OpenSSH server with the SFTP subsystem: one listing for all the pages,
/// where a page may start (the next one, zero, further on, earlier), that the session is leased only while the listing is open and is given back when it ends,
/// fails, is canceled, is idle or is disposed, and that a lost connection or a canceled read leaves a listing that can be read again.
/// </summary>
[TestClass]
public sealed class RemoteFolderListingTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	private static string[] Names(IReadOnlyList<RemoteEntry> page)
		=> [.. page.Select(entry => entry.Name)];

	private static void CreateFiles(TempDirectory folder, int count)
	{
		for (int i = 0; i < count; i++)
			File.WriteAllText(folder.Combine($"f{i:D5}.txt"), "x");
	}

	/// <summary>A server, a registry of sessions and a count of the leases that listings take and give back.</summary>
	private sealed class Rig : IAsyncDisposable
	{
		private readonly SshdFixture _sshd;
		private readonly RemoteSessions _sessions;
		private int _opened;
		private int _released;

		private Rig(SshdFixture sshd, RemoteSessions sessions, RemoteTarget target, LinkSimulator? link)
		{
			_sshd = sshd;
			_sessions = sessions;
			Target = target;
			Link = link;
		}

		public RemoteTarget Target { get; }

		public LinkSimulator? Link { get; }

		public SshdFixture Sshd
			=> _sshd;

		/// <summary>Makes the leases that listings take fail when they are given back (after the session was let go of): what a bug of the owner of a session would do.</summary>
		public bool ReleaseFails { get; set; }

		public int Opened
			=> Volatile.Read(ref _opened);

		public int Released
			=> Volatile.Read(ref _released);

		public static async Task<Rig> StartAsync(CancellationToken cancellationToken, bool throughLink = false)
		{
			SshdFixture sshd = await Integration.StartSftpServerAsync();
			Harness harness = new();
			LinkSimulator? link = throughLink ? LinkSimulator.Start(sshd.Port) : null;
			int port = link?.Port ?? sshd.Port;

			await harness.HostKeys.AddAsync(new TrustedHostKey(new HostEndpoint("127.0.0.1", port), sshd.HostKey, Harness.Now), cancellationToken);
			(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, context => context.Base with { Port = port });

			return new Rig(sshd, new RemoteSessions(harness.Connector, logger: harness.Logger), RemoteTarget.ForProfile(profile, endpoint), link);
		}

		public async ValueTask<RemoteSessionLease> OpenAsync(CancellationToken cancellationToken)
		{
			RemoteSessionLease inner = await _sessions.LeaseBrowsingAsync(Target, cancellationToken);

			_ = Interlocked.Increment(ref _opened);

			return new RemoteSessionLease(Target, inner.Session, isTransfer: false, async () =>
			{
				_ = Interlocked.Increment(ref _released);

				await inner.DisposeAsync();

				if (ReleaseFails)
					throw new InvalidOperationException("The release failed.");
			});
		}

		public RemoteFolderListing Listing(string path, Func<RemoteEntry, bool>? include = null, TimeSpan? idleTimeout = null, TimeProvider? time = null)
			=> new(OpenAsync, path, include, idleTimeout, time);

		/// <summary>The names in the order the server lists them, read in one go on a lease of its own.</summary>
		public async Task<string[]> ReferenceAsync(string path, CancellationToken cancellationToken)
		{
			await using RemoteSessionLease lease = await _sessions.LeaseBrowsingAsync(Target, cancellationToken);

			List<string> names = [];
			IRemoteFileSession session = lease.Session;

			await foreach (RemoteEntry entry in session.ListAsync(path, cancellationToken))
				names.Add(entry.Name);

			return [.. names];
		}

		public async ValueTask DisposeAsync()
		{
			await _sessions.DisposeAsync();

			if (Link is not null)
				await Link.DisposeAsync();

			await _sshd.DisposeAsync();
		}
	}

	/// <summary>Waits until the server has the folder open (or has not), as <c>lsof</c> shows it for the connections of the server.</summary>
	private static async Task WaitForFolderAsync(SshdFixture sshd, string folderPath, bool open, string what, CancellationToken cancellationToken)
	{
		string name = "/" + System.IO.Path.GetFileName(folderPath);

		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(30));

		IReadOnlyList<string> files = [];

		while (true)
		{
			files = (await sshd.GetOpenFilesOfConnectionsAsync())!;

			if (files.Any(file => file.EndsWith(name, StringComparison.Ordinal)) == open)
				return;

			try
			{
				await Task.Delay(100, timeout.Token);
			}
			catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
			{
				// What the server did have open says whether the folder was never seen or the processes of the connections were not found.
				Assert.Fail($"{what} (looked for \"{name}\"; {files.Count} files open in the processes of the connections)\n{await sshd.DescribeConnectionProcessesAsync()}");
			}
		}
	}

	private static async Task WaitUntilAsync(Func<bool> condition, string what)
	{
		for (int attempt = 0; attempt < 300 && !condition(); attempt++)
			await Task.Delay(50);

		Assert.IsTrue(condition(), what);
	}

	// ---- The pages of one listing ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Pages_that_follow_each_other_come_from_one_listing_and_the_session_is_given_back_at_its_end()
	{
		await using Rig rig = await Rig.StartAsync(Token);
		using TempDirectory folder = new("listing");
		CreateFiles(folder, 1000);
		string[] reference = await rig.ReferenceAsync(folder.Path, Token);
		await using RemoteFolderListing listing = rig.Listing(folder.Path);

		// What the explorer asks for: a small first page, then pages of 300.
		int[] asked = [8, 300, 300, 300, 300];
		int[] expected = [8, 300, 300, 300, 92];
		List<string> all = [];
		long start = 0;

		for (int i = 0; i < asked.Length; i++)
		{
			IReadOnlyList<RemoteEntry> page = await listing.ReadAsync(start, asked[i], Token);

			Assert.HasCount(expected[i], page, $"page {i}");
			all.AddRange(Names(page));
			start += asked[i];

			Assert.AreEqual(1, rig.Opened, "one listing, whatever the number of pages");
			Assert.AreEqual(i < asked.Length - 1 ? 0 : 1, rig.Released, i < asked.Length - 1 ? "the listing is open between pages" : "the listing ended");
		}

		CollectionAssert.AreEqual(reference, all, "every entry once, in the order of the server");

		Assert.IsEmpty(await listing.ReadAsync(start, 300, Token), "a listing that ended has nothing more");
		Assert.AreEqual(1, rig.Opened, "and does not ask the server again");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_page_that_starts_at_zero_lists_the_folder_afresh()
	{
		await using Rig rig = await Rig.StartAsync(Token);
		using TempDirectory folder = new("listing");
		CreateFiles(folder, 300);
		await using RemoteFolderListing listing = rig.Listing(folder.Path);

		Assert.HasCount(8, await listing.ReadAsync(0, 8, Token));

		File.WriteAllText(folder.Combine("zzz-new.txt"), "x");
		IReadOnlyList<RemoteEntry> all = await listing.ReadAsync(0, 1000, Token);

		Assert.HasCount(301, all, "a refresh sees what came meanwhile");
		Assert.Contains("zzz-new.txt", Names(all));
		Assert.AreEqual(2, rig.Opened);
		Assert.AreEqual(2, rig.Released, "the first listing was closed when the second began, the second ended");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_page_that_starts_further_on_skips_ahead_in_the_same_listing()
	{
		await using Rig rig = await Rig.StartAsync(Token);
		using TempDirectory folder = new("listing");
		CreateFiles(folder, 1000);
		string[] reference = await rig.ReferenceAsync(folder.Path, Token);
		await using RemoteFolderListing listing = rig.Listing(folder.Path);

		Assert.HasCount(8, await listing.ReadAsync(0, 8, Token));
		CollectionAssert.AreEqual(reference[100..108], Names(await listing.ReadAsync(100, 8, Token)));
		CollectionAssert.AreEqual(reference[108..116], Names(await listing.ReadAsync(108, 8, Token)), "and the place is kept");

		Assert.AreEqual(1, rig.Opened);
		Assert.AreEqual(0, rig.Released);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_page_that_starts_one_entry_before_the_place_of_the_listing_begins_again()
	{
		await using Rig rig = await Rig.StartAsync(Token);
		using TempDirectory folder = new("listing");
		CreateFiles(folder, 100);
		string[] reference = await rig.ReferenceAsync(folder.Path, Token);
		await using RemoteFolderListing listing = rig.Listing(folder.Path);

		Assert.HasCount(8, await listing.ReadAsync(0, 8, Token));

		CollectionAssert.AreEqual(reference[7..15], Names(await listing.ReadAsync(7, 8, Token)), "the entry before the place is part of the page");
		Assert.AreEqual(2, rig.Opened);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_page_that_starts_before_the_place_of_the_listing_begins_again()
	{
		await using Rig rig = await Rig.StartAsync(Token);
		using TempDirectory folder = new("listing");
		CreateFiles(folder, 500);
		string[] reference = await rig.ReferenceAsync(folder.Path, Token);
		await using RemoteFolderListing listing = rig.Listing(folder.Path);

		Assert.HasCount(50, await listing.ReadAsync(0, 50, Token));
		CollectionAssert.AreEqual(reference[20..30], Names(await listing.ReadAsync(20, 10, Token)));

		Assert.AreEqual(2, rig.Opened);
		Assert.AreEqual(1, rig.Released, "the first listing was given back when the second began");

		CollectionAssert.AreEqual(reference[30..40], Names(await listing.ReadAsync(30, 10, Token)), "the second one goes on");
		Assert.AreEqual(2, rig.Opened);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Pages_past_the_end_are_empty_and_the_server_is_not_asked_again()
	{
		await using Rig rig = await Rig.StartAsync(Token);
		using TempDirectory folder = new("listing");
		CreateFiles(folder, 100);
		await using RemoteFolderListing listing = rig.Listing(folder.Path);

		Assert.HasCount(100, await listing.ReadAsync(0, 5000, Token));
		Assert.IsEmpty(await listing.ReadAsync(100, 10, Token));
		Assert.IsEmpty(await listing.ReadAsync(7000, 10, Token));

		Assert.AreEqual(1, rig.Opened);
		Assert.AreEqual(1, rig.Released);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_without_entries_gives_an_empty_page_and_the_next_look_sees_what_came()
	{
		await using Rig rig = await Rig.StartAsync(Token);
		using TempDirectory folder = new("listing");
		await using RemoteFolderListing listing = rig.Listing(folder.Path);

		Assert.IsEmpty(await listing.ReadAsync(0, 8, Token));
		Assert.AreEqual(1, rig.Released, "an empty folder is at its end at once");

		File.WriteAllText(folder.Combine("a.txt"), "x");

		CollectionAssert.AreEqual(new[] { "a.txt" }, Names(await listing.ReadAsync(0, 8, Token)));
		Assert.AreEqual(2, rig.Opened);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_entry_that_the_filter_rejects_is_not_counted_so_that_every_page_but_the_last_is_full()
	{
		await using Rig rig = await Rig.StartAsync(Token);
		using TempDirectory folder = new("listing");
		CreateFiles(folder, 1000);
		string[] reference = [.. (await rig.ReferenceAsync(folder.Path, Token)).Where(Wanted)];
		await using RemoteFolderListing listing = rig.Listing(folder.Path, entry => Wanted(entry.Name));

		int[] asked = [8, 300, 300, 300];
		int[] expected = [8, 300, 300, 58];
		List<string> all = [];
		long start = 0;

		for (int i = 0; i < asked.Length; i++)
		{
			IReadOnlyList<RemoteEntry> page = await listing.ReadAsync(start, asked[i], Token);

			Assert.HasCount(expected[i], page, $"page {i}");
			all.AddRange(Names(page));
			start += asked[i];
		}

		Assert.HasCount(666, reference);
		CollectionAssert.AreEqual(reference, all, "the entries that the filter lets through, once each, in the order of the server");
		Assert.AreEqual(1, rig.Opened);

		// Skipping ahead counts the entries that are let through and no others.
		await using RemoteFolderListing skipping = rig.Listing(folder.Path, entry => Wanted(entry.Name));

		Assert.HasCount(8, await skipping.ReadAsync(0, 8, Token));
		CollectionAssert.AreEqual(reference[100..108], Names(await skipping.ReadAsync(100, 8, Token)));

		static bool Wanted(string name)
			=> int.Parse(name.AsSpan(1, 5), System.Globalization.CultureInfo.InvariantCulture) % 3 != 0;
	}

	// ---- What ends a listing, and what the next page does then ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_that_cannot_be_listed_fails_the_read_gives_the_session_back_and_the_next_read_lists_again()
	{
		await using Rig rig = await Rig.StartAsync(Token);
		using TempDirectory folder = new("listing");
		string later = folder.Combine("later");
		await using RemoteFolderListing listing = rig.Listing(later);

		RemoteFileException failure = await Assert.ThrowsAsync<RemoteFileException>(() => listing.ReadAsync(0, 8, Token).AsTask());

		Assert.AreEqual(RemoteFailureReason.NotFound, failure.Reason);
		Assert.AreEqual(1, rig.Opened);
		Assert.AreEqual(1, rig.Released, "a listing that failed has given its session back");

		Directory.CreateDirectory(later);
		File.WriteAllText(Path.Combine(later, "a.txt"), "x");

		CollectionAssert.AreEqual(new[] { "a.txt" }, Names(await listing.ReadAsync(0, 8, Token)));
		Assert.AreEqual(2, rig.Opened);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_lost_connection_fails_the_read_and_the_listing_can_be_read_again_from_where_it_was()
	{
		await using Rig rig = await Rig.StartAsync(Token, throughLink: true);
		using TempDirectory folder = new("listing");
		CreateFiles(folder, 5000);
		string[] reference = await rig.ReferenceAsync(folder.Path, Token);
		await using RemoteFolderListing listing = rig.Listing(folder.Path);

		Assert.HasCount(8, await listing.ReadAsync(0, 8, Token));

		rig.Link!.CutConnections();

		// More than the listing can have read ahead, so the server must be asked.
		RemoteFileException lost = await Assert.ThrowsAsync<RemoteFileException>(() => listing.ReadAsync(8, 4000, Token).AsTask());

		Assert.AreEqual(RemoteFailureReason.ConnectionLost, lost.Reason);
		Assert.AreEqual(rig.Opened, rig.Released, "the session of the lost listing was given back");

		CollectionAssert.AreEqual(reference[8..308], Names(await listing.ReadAsync(8, 300, Token)), "the next page connects again and skips what was delivered");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_listing_that_nobody_reads_gives_its_session_back_and_is_taken_up_again_where_it_was()
	{
		await using Rig rig = await Rig.StartAsync(Token);
		using TempDirectory folder = new("listing");
		CreateFiles(folder, 1000);
		string[] reference = await rig.ReferenceAsync(folder.Path, Token);
		ManualTimeProvider time = new();
		await using RemoteFolderListing listing = rig.Listing(folder.Path, idleTimeout: TimeSpan.FromSeconds(30), time: time);

		CollectionAssert.AreEqual(reference[0..8], Names(await listing.ReadAsync(0, 8, Token)));

		time.Advance(TimeSpan.FromSeconds(29));

		Assert.AreEqual(1, time.PendingTimers, "the idle time has not run out after 29 seconds");
		Assert.AreEqual(0, rig.Released, "29 seconds is not idle");

		time.Advance(TimeSpan.FromSeconds(1));
		await WaitUntilAsync(() => rig.Released == 1, "the idle listing gave its session back");

		CollectionAssert.AreEqual(reference[8..16], Names(await listing.ReadAsync(8, 8, Token)), "the next page lists again and skips what was delivered");
		Assert.AreEqual(2, rig.Opened);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_page_that_is_read_starts_the_idle_time_again()
	{
		await using Rig rig = await Rig.StartAsync(Token);
		using TempDirectory folder = new("listing");
		CreateFiles(folder, 1000);
		ManualTimeProvider time = new();
		await using RemoteFolderListing listing = rig.Listing(folder.Path, idleTimeout: TimeSpan.FromSeconds(30), time: time);

		Assert.HasCount(8, await listing.ReadAsync(0, 8, Token));
		time.Advance(TimeSpan.FromSeconds(20));
		Assert.HasCount(8, await listing.ReadAsync(8, 8, Token));

		Assert.AreEqual(1, time.PendingTimers, "one idle time runs: the first was replaced, not left to run out");

		time.Advance(TimeSpan.FromSeconds(20));

		Assert.AreEqual(1, time.PendingTimers, "the idle time of the second page is still running");
		Assert.AreEqual(0, rig.Released, "forty seconds after the first page, twenty after the second");
		Assert.AreEqual(1, rig.Opened);

		time.Advance(TimeSpan.FromSeconds(10));
		await WaitUntilAsync(() => rig.Released == 1, "thirty seconds after the second page the listing was idle");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_listing_without_an_idle_time_of_its_own_waits_thirty_seconds()
	{
		await using Rig rig = await Rig.StartAsync(Token);
		using TempDirectory folder = new("listing");
		CreateFiles(folder, 100);
		ManualTimeProvider time = new();
		await using RemoteFolderListing listing = rig.Listing(folder.Path, time: time);

		Assert.AreEqual(TimeSpan.FromSeconds(30), RemoteFolderListing.DefaultIdleTimeout);
		Assert.HasCount(8, await listing.ReadAsync(0, 8, Token));

		time.Advance(TimeSpan.FromSeconds(29));

		Assert.AreEqual(1, time.PendingTimers, "the idle time has not run out after 29 seconds");
		Assert.AreEqual(0, rig.Released, "29 seconds is not idle");

		time.Advance(TimeSpan.FromSeconds(1));
		await WaitUntilAsync(() => rig.Released == 1, "the default idle time is over");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_listing_that_ended_or_was_disposed_leaves_no_idle_time_running()
	{
		await using Rig rig = await Rig.StartAsync(Token);
		using TempDirectory folder = new("listing");
		CreateFiles(folder, 10);
		ManualTimeProvider time = new();
		RemoteFolderListing ended = rig.Listing(folder.Path, idleTimeout: TimeSpan.FromSeconds(30), time: time);
		RemoteFolderListing disposed = rig.Listing(folder.Path, idleTimeout: TimeSpan.FromSeconds(30), time: time);

		Assert.HasCount(10, await ended.ReadAsync(0, 100, Token));
		Assert.HasCount(2, await disposed.ReadAsync(0, 2, Token));
		Assert.AreEqual(1, time.PendingTimers, "only the open listing waits");

		await disposed.DisposeAsync();

		Assert.AreEqual(0, time.PendingTimers);
		Assert.AreEqual(rig.Opened, rig.Released);

		await ended.DisposeAsync();
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_listing_that_is_disposed_gives_its_session_back_and_cannot_be_read_any_more()
	{
		await using Rig rig = await Rig.StartAsync(Token);
		using TempDirectory folder = new("listing");
		CreateFiles(folder, 100);
		RemoteFolderListing listing = rig.Listing(folder.Path);

		Assert.HasCount(8, await listing.ReadAsync(0, 8, Token));

		await listing.DisposeAsync();

		Assert.AreEqual(1, rig.Released);

		await Assert.ThrowsAsync<ObjectDisposedException>(() => listing.ReadAsync(8, 8, Token).AsTask());
		await listing.DisposeAsync();

		Assert.AreEqual(1, rig.Opened);
		Assert.AreEqual(1, rig.Released, "disposing again gives nothing back twice");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_call_that_was_canceled_before_it_began_changes_nothing()
	{
		await using Rig rig = await Rig.StartAsync(Token);
		using TempDirectory folder = new("listing");
		CreateFiles(folder, 100);
		string[] reference = await rig.ReferenceAsync(folder.Path, Token);
		await using RemoteFolderListing listing = rig.Listing(folder.Path);
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		OperationCanceledException early = await Assert.ThrowsAsync<OperationCanceledException>(() => listing.ReadAsync(0, 8, canceled.Token).AsTask());
		Assert.AreEqual(canceled.Token, early.CancellationToken, "the call reports the token it was given");
		Assert.AreEqual(0, rig.Opened, "nothing was opened");

		Assert.HasCount(8, await listing.ReadAsync(0, 8, Token));
		await Assert.ThrowsAsync<OperationCanceledException>(() => listing.ReadAsync(8, 8, canceled.Token).AsTask());

		CollectionAssert.AreEqual(reference[8..16], Names(await listing.ReadAsync(8, 8, Token)), "the listing that was open goes on");
		Assert.AreEqual(1, rig.Opened);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_read_that_is_canceled_wherever_it_is_gives_the_session_back_and_the_listing_can_be_read_again()
	{
		await using Rig rig = await Rig.StartAsync(Token);
		using TempDirectory folder = new("listing");
		CreateFiles(folder, 8000);
		string[] reference = await rig.ReferenceAsync(folder.Path, Token);
		await using RemoteFolderListing listing = rig.Listing(folder.Path);
		int canceledReads = 0;

		// Early and late: before the lease, while the server is asked, between entries, or not at all.
		foreach (int delay in new[] { 0, 1, 2, 3, 5, 8, 13, 21, 34, 55 })
		{
			using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(Token);
			limit.CancelAfter(delay);

			try
			{
				Assert.HasCount(8000, await listing.ReadAsync(0, 9000, limit.Token));
			}
			catch (OperationCanceledException)
			{
				canceledReads++;
			}

			Assert.AreEqual(rig.Opened, rig.Released, $"after a read that was canceled after {delay} ms, or was not, nothing is leased");
		}

		TestContext.WriteLine($"{canceledReads} of 10 reads were canceled.");
		CollectionAssert.AreEqual(reference, Names(await listing.ReadAsync(0, 9000, Token)), "and the listing reads everything afterwards");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_read_that_is_canceled_while_the_server_does_not_answer_ends_at_once_and_gives_the_session_back()
	{
		await using Rig rig = await Rig.StartAsync(Token);
		using TempDirectory folder = new("listing");
		CreateFiles(folder, 5000);
		string[] reference = await rig.ReferenceAsync(folder.Path, Token);
		await using RemoteFolderListing listing = rig.Listing(folder.Path);

		Assert.HasCount(8, await listing.ReadAsync(0, 8, Token));

		await rig.Sshd.FreezeServerAsync();

		try
		{
			// More than the listing can have read ahead, so that the server is waited for.
			using CancellationTokenSource limit = new(TimeSpan.FromMilliseconds(500));
			Stopwatch watch = Stopwatch.StartNew();

			await Assert.ThrowsAsync<OperationCanceledException>(() => listing.ReadAsync(8, 4000, limit.Token).AsTask());

			Assert.IsLessThan(4_000, watch.ElapsedMilliseconds, "the request that was waited for is abandoned, not waited for to the end");
			Assert.AreEqual(rig.Opened, rig.Released, "and the session is given back");
		}
		finally
		{
			await rig.Sshd.ResumeServerAsync();
		}

		CollectionAssert.AreEqual(reference[8..308], Names(await listing.ReadAsync(8, 300, Token)), "a later page lists again and skips what was delivered");

		if (await rig.Sshd.GetOpenFilesOfConnectionsAsync() is not null)
		{
			await listing.DisposeAsync();
			await WaitForFolderAsync(rig.Sshd, folder.Path, open: false, "the folder that the abandoned request had open is closed when the server answers", Token);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_idle_time_that_ran_out_while_a_page_was_read_does_not_close_the_listing_that_page_went_on_with()
	{
		await using Rig rig = await Rig.StartAsync(Token);
		using TempDirectory folder = new("listing");
		CreateFiles(folder, 100);
		ManualTimeProvider time = new();
		using ManualResetEventSlim reading = new(false);
		using ManualResetEventSlim proceed = new(false);
		int block = 0;

		await using RemoteFolderListing listing = rig.Listing(
			folder.Path,
			include: _ =>
			{
				if (Volatile.Read(ref block) != 0)
				{
					reading.Set();
					proceed.Wait(Token);
				}

				return true;
			},
			idleTimeout: TimeSpan.FromSeconds(30),
			time: time);

		Assert.HasCount(8, await listing.ReadAsync(0, 8, Token));

		// A page is being read when the idle time of the page before it runs out.
		Volatile.Write(ref block, 1);
		Task<IReadOnlyList<RemoteEntry>> second = Task.Run(() => listing.ReadAsync(8, 8, Token).AsTask(), Token);

		Assert.IsTrue(reading.Wait(TimeSpan.FromSeconds(30), Token), "the page is being read");

		time.Advance(TimeSpan.FromSeconds(31));

		Assert.AreEqual(0, time.PendingTimers, "the idle time that ran out is over and does not run out again");

		Volatile.Write(ref block, 0);
		proceed.Set();

		Assert.HasCount(8, await second);

		// What would have closed the listing does it as soon as the read lets go of it; a moment is enough to see that nothing does.
		await Task.Delay(500, Token);

		Assert.AreEqual(0, rig.Released, "the listing is in use, not idle");
		Assert.HasCount(8, await listing.ReadAsync(16, 8, Token));
		Assert.AreEqual(1, rig.Opened, "and goes on");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_listing_that_is_let_go_before_its_end_closes_its_folder_in_the_server()
	{
		await using Rig rig = await Rig.StartAsync(Token);

		if (await rig.Sshd.GetOpenFilesOfConnectionsAsync() is null)
			Assert.Inconclusive("lsof is not installed or cannot see every process of the connections (set FILENQ_TEST_LSOF_SUDO=1 where sudo needs no password), so what the server has open cannot be looked at.");

		using TempDirectory folder = new("listing");
		CreateFiles(folder, 3000);

		// Disposed after a page.
		RemoteFolderListing disposed = rig.Listing(folder.Path);

		Assert.HasCount(8, await disposed.ReadAsync(0, 8, Token));
		await WaitForFolderAsync(rig.Sshd, folder.Path, open: true, "an open listing has its folder open in the server", Token);

		await disposed.DisposeAsync();
		await WaitForFolderAsync(rig.Sshd, folder.Path, open: false, "a listing that is disposed closes its folder", Token);

		// Idle for too long.
		ManualTimeProvider time = new();
		await using RemoteFolderListing idle = rig.Listing(folder.Path, idleTimeout: TimeSpan.FromSeconds(30), time: time);

		Assert.HasCount(8, await idle.ReadAsync(0, 8, Token));
		await WaitForFolderAsync(rig.Sshd, folder.Path, open: true, "the second listing has its folder open", Token);

		time.Advance(TimeSpan.FromSeconds(30));
		await WaitForFolderAsync(rig.Sshd, folder.Path, open: false, "a listing that is idle for too long closes its folder", Token);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_release_of_the_lease_that_fails_neither_fails_the_page_that_ended_the_listing_nor_the_dispose_nor_hides_the_failure_of_a_read()
	{
		await using Rig rig = await Rig.StartAsync(Token);
		rig.ReleaseFails = true;
		using TempDirectory folder = new("listing");
		CreateFiles(folder, 20);

		// The end of the listing gives the lease back: the page that reached it is delivered.
		await using (RemoteFolderListing ending = rig.Listing(folder.Path))
		{
			Assert.HasCount(20, await ending.ReadAsync(0, 100, Token));
			Assert.AreEqual(1, rig.Released, "the lease was given back, and its failure was not of interest");
		}

		// A listing that is let go of before its end.
		RemoteFolderListing open = rig.Listing(folder.Path);

		Assert.HasCount(8, await open.ReadAsync(0, 8, Token));
		await open.DisposeAsync();
		Assert.AreEqual(2, rig.Released);

		// A read that fails: what is thrown is the failure of the read, not that of the release that follows it.
		await using RemoteFolderListing failing = rig.Listing(folder.Combine("nowhere"));
		RemoteFileException failure = await Assert.ThrowsAsync<RemoteFileException>(() => failing.ReadAsync(0, 8, Token).AsTask());

		Assert.AreEqual(RemoteFailureReason.NotFound, failure.Reason);
		Assert.AreEqual(3, rig.Released);
	}

	[TestMethod]
	public async Task A_lease_that_cannot_be_had_fails_the_read_and_leaves_the_listing_as_it_was()
	{
		int calls = 0;
		await using RemoteFolderListing listing = new(_ =>
		{
			calls++;

			throw new RemoteConnectionException(RemoteConnectionFailure.ConnectionFailed, "refused");
		}, "/");

		RemoteConnectionException first = await Assert.ThrowsAsync<RemoteConnectionException>(() => listing.ReadAsync(0, 8, Token).AsTask());
		RemoteConnectionException second = await Assert.ThrowsAsync<RemoteConnectionException>(() => listing.ReadAsync(8, 8, Token).AsTask());

		Assert.AreEqual(RemoteConnectionFailure.ConnectionFailed, first.Reason);
		Assert.AreEqual(RemoteConnectionFailure.ConnectionFailed, second.Reason);
		Assert.AreEqual(2, calls, "each read asks for a lease, because none was held");
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_read_that_waits_for_a_lease_can_be_canceled_and_by_disposing()
	{
		TaskCompletionSource<RemoteSessionLease> never = new(TaskCreationOptions.RunContinuationsAsynchronously);
		await using RemoteFolderListing listing = new(async token => await never.Task.WaitAsync(token), "/");

		using CancellationTokenSource cancel = new();
		Task<IReadOnlyList<RemoteEntry>> canceled = listing.ReadAsync(0, 8, cancel.Token).AsTask();

		await cancel.CancelAsync();
		await Assert.ThrowsAsync<OperationCanceledException>(() => canceled);

		Task<IReadOnlyList<RemoteEntry>> disposed = listing.ReadAsync(0, 8, Token).AsTask();

		await listing.DisposeAsync();
		await Assert.ThrowsAsync<OperationCanceledException>(() => disposed);
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_read_that_waits_for_the_read_before_it_can_be_canceled_and_by_disposing()
	{
		TaskCompletionSource<RemoteSessionLease> never = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
		await using RemoteFolderListing listing = new(async token =>
		{
			_ = asked.TrySetResult();

			return await never.Task.WaitAsync(token);
		}, "/");

		// The first read is inside, waiting for a lease that does not come; the next ones wait for it.
		Task<IReadOnlyList<RemoteEntry>> holding = listing.ReadAsync(0, 8, Token).AsTask();
		await asked.Task.WaitAsync(Token);

		using CancellationTokenSource cancel = new();
		Task<IReadOnlyList<RemoteEntry>> canceled = listing.ReadAsync(0, 8, cancel.Token).AsTask();

		await cancel.CancelAsync();
		await Assert.ThrowsAsync<OperationCanceledException>(() => canceled);
		Assert.IsFalse(holding.IsCompleted, "the read that was inside is still waiting for its lease");

		Task<IReadOnlyList<RemoteEntry>> disposed = listing.ReadAsync(0, 8, Token).AsTask();

		await listing.DisposeAsync();
		await Assert.ThrowsAsync<OperationCanceledException>(() => disposed);
		await Assert.ThrowsAsync<OperationCanceledException>(() => holding);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Reads_that_overlap_are_served_one_after_the_other()
	{
		await using Rig rig = await Rig.StartAsync(Token);
		using TempDirectory folder = new("listing");
		CreateFiles(folder, 1000);
		string[] reference = await rig.ReferenceAsync(folder.Path, Token);
		RemoteFolderListing listing = rig.Listing(folder.Path);

		string[][] pages = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i => Names(await listing.ReadAsync(i * 100, 100, Token))));

		for (int i = 0; i < 6; i++)
			CollectionAssert.AreEqual(reference[(i * 100)..((i * 100) + 100)], pages[i], $"page {i}");

		await listing.DisposeAsync();

		Assert.AreEqual(rig.Opened, rig.Released);
	}

	// ---- Arguments ----

	[TestMethod]
	public async Task Arguments_are_checked()
	{
		Assert.Throws<ArgumentNullException>(() => new RemoteFolderListing(null!, "/"));
		Assert.Throws<ArgumentNullException>(() => new RemoteFolderListing(_ => throw new InvalidOperationException(), null!));
		Assert.Throws<ArgumentException>(() => new RemoteFolderListing(_ => throw new InvalidOperationException(), string.Empty));
		Assert.Throws<ArgumentOutOfRangeException>(() => new RemoteFolderListing(_ => throw new InvalidOperationException(), "/", idleTimeout: TimeSpan.Zero));
		Assert.Throws<ArgumentOutOfRangeException>(() => new RemoteFolderListing(_ => throw new InvalidOperationException(), "/", idleTimeout: TimeSpan.FromHours(1) + TimeSpan.FromTicks(1)));

		await using RemoteFolderListing listing = new(_ => throw new InvalidOperationException("no lease expected"), "/");

		await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => listing.ReadAsync(-1, 8, Token).AsTask());
		await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => listing.ReadAsync(0, 0, Token).AsTask());
		await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => listing.ReadAsync(0, RemoteFolderListing.MaxPageSize + 1, Token).AsTask());

		RemoteFolderListing shortest = new(_ => throw new InvalidOperationException(), "/", idleTimeout: TimeSpan.FromTicks(1));
		RemoteFolderListing longest = new(_ => throw new InvalidOperationException(), "/", idleTimeout: TimeSpan.FromHours(1));

		await shortest.DisposeAsync();
		await longest.DisposeAsync();
	}
}
