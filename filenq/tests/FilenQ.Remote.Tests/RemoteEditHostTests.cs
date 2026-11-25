// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.RemoteFiles;
using FilenQ.Sftp;
using FilenQ.TestSupport;

namespace FilenQ.Remote.Tests;

/// <summary>
/// Files of a real server edited through the host: a file is opened once, its changes are sent when the working copy rests, a conflict waits for the person, a failure is
/// told once and tried again later. The clock is the test's own and the working copies are looked at when a test says so, so nothing here waits for a timer.
/// </summary>
[TestClass]
public sealed partial class RemoteEditHostTests
{
	private static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(2);

	private static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(5);

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	/// <summary>A server, a login to it, a host with a clock of its own, and a list of what the host told.</summary>
	private sealed class Edits : IAsyncDisposable
	{
		private readonly SshdFixture _sshd;
		private readonly RemoteSessions _sessions;
		private readonly List<RemoteEditChangedEventArgs> _events = [];
		private readonly LeaseControl _leases;
		private readonly Func<RemoteEditHost> _newHost;
		private readonly List<RemoteEditHost> _runs = [];

		private Edits(SshdFixture sshd, RemoteSessions sessions, LeaseControl leases, RemoteTarget target, Func<RemoteEditHost> newHost, ManualTimeProvider time, TempDirectory work, TempDirectory remote, CapturingLogger logger)
		{
			_sshd = sshd;
			_sessions = sessions;
			_leases = leases;
			_newHost = newHost;
			Target = target;
			Time = time;
			Work = work;
			Remote = remote;
			Logger = logger;
			Host = NextRun();
		}

		public RemoteTarget Target { get; }

		/// <summary>The host of the first run: the one that the other tests use.</summary>
		public RemoteEditHost Host { get; }

		/// <summary>
		/// Another host on the same work folder, with the same logins and the same clock, as the next start of the application is after the run of the others ended or
		/// crashed. What it tells is listed with the rest, and it ends with the harness.
		/// </summary>
		public RemoteEditHost NextRun()
		{
			RemoteEditHost host = _newHost();

			host.Changed += (_, args) =>
			{
				lock (_events)
					_events.Add(args);
			};

			lock (_runs)
				_runs.Add(host);

			return host;
		}

		/// <summary>When set, every lease that the host asks for fails with it (the server is away; a question was declined).</summary>
		public Exception? LeaseFailure
		{
			get => _leases.Failure;
			set => _leases.Failure = value;
		}

		/// <summary>How many connections the host has asked for since the start, whether it got them or not.</summary>
		public int LeaseAttempts
			=> Volatile.Read(ref _leases.Attempts);

		/// <summary>Makes every lease that is asked for from now on wait until <paramref name="release"/> ends, so that a download stays under way as long as a test wants.</summary>
		public void HoldLeases(Task release)
			=> Volatile.Write(ref _leases.Hold, release);

		public ManualTimeProvider Time { get; }

		/// <summary>What the host and the connections of the harness logged.</summary>
		public CapturingLogger Logger { get; }

		/// <summary>The folder for the working copies.</summary>
		public TempDirectory Work { get; }

		/// <summary>The folder on the server that the test files are in (the server sees the same file system).</summary>
		public TempDirectory Remote { get; }

		public RemoteEditChange[] Changes
		{
			get
			{
				lock (_events)
					return [.. _events.Select(args => args.Change)];
			}
		}

		public RemoteEditChangedEventArgs[] Events
		{
			get
			{
				lock (_events)
					return [.. _events];
			}
		}

		public static async Task<Edits> StartAsync(CancellationToken cancellationToken, long maxFileSize = 64L * 1024 * 1024, TimeSpan? pollInterval = null, bool writeInPlace = false)
		{
			SshdFixture sshd = await Integration.StartSftpServerAsync();
			Harness harness = new();
			(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd);
			await harness.TrustAsync(sshd, cancellationToken);

			RemoteSessions sessions = new(harness.Connector, logger: harness.Logger);
			ManualTimeProvider time = new();
			TempDirectory work = new("edit-work");
			TempDirectory remote = new("edit-remote");

			// The timer of the host is a day long and the clock only moves by seconds: the host looks at the working copies when a test calls TickAsync.
			LeaseControl leases = new();

			RemoteEditHost NewHost()
				=> new(
					async (target, token) =>
					{
						_ = Interlocked.Increment(ref leases.Attempts);

						if (Volatile.Read(ref leases.Hold) is { } hold)
							await hold.WaitAsync(token);

						return leases.Failure is { } failure ? throw failure : await sessions.LeaseTransferAsync(target, token);
					},
					new RemoteEditHostOptions
					{
						WorkFolder = work.Path,
						MaxFileSize = maxFileSize,
						WriteInPlace = writeInPlace,
						PollInterval = pollInterval ?? TimeSpan.FromDays(1),
						SaveDelay = SaveDelay,
						FirstRetryDelay = FirstRetry,
						MaxRetryDelay = TimeSpan.FromMinutes(1),
					},
					time,
					harness.Logger);

			return new Edits(sshd, sessions, leases, RemoteTarget.ForProfile(profile, endpoint), NewHost, time, work, remote, harness.Logger);
		}

		public string RemotePath(string name)
			=> RemotePaths.Combine(Remote.Path, name);

		public string Seed(string name, string content)
		{
			File.WriteAllText(Remote.Combine(name), content);

			return RemotePath(name);
		}

		public async Task TickAsync(CancellationToken cancellationToken)
			=> await Host.TickAsync(cancellationToken);

		/// <summary>The looks that a working copy needs to be saved: one that sees it, and one after it has rested for the delay.</summary>
		public async Task RestAndTickAsync(CancellationToken cancellationToken)
			=> await RestAndTickAsync(Host, cancellationToken);

		public async Task RestAndTickAsync(RemoteEditHost host, CancellationToken cancellationToken)
		{
			await host.TickAsync(cancellationToken);
			Time.Advance(SaveDelay + TimeSpan.FromSeconds(1));
			await host.TickAsync(cancellationToken);
		}

		public async ValueTask DisposeAsync()
		{
			RemoteEditHost[] runs;

			lock (_runs)
				runs = [.. _runs];

			foreach (RemoteEditHost run in runs)
				await run.DisposeAsync();

			await _sessions.DisposeAsync();
			await _sshd.DisposeAsync();
			Remote.Dispose();
			Work.Dispose();
		}
	}

	private sealed class LeaseControl
	{
		public Exception? Failure;

		public int Attempts;

		/// <summary>When set, a lease is not given until this task ends: a download that is under way stays under way.</summary>
		public Task? Hold;
	}

	/// <summary>What a program does when it saves: new content and a later modification time (so that two saves in a row cannot get the same).</summary>
	private static void Edit(RemoteEdit edit, string content)
	{
		DateTime before = File.GetLastWriteTimeUtc(edit.LocalPath);

		File.WriteAllText(edit.LocalPath, content);
		File.SetLastWriteTimeUtc(edit.LocalPath, before.AddSeconds(5));
	}

	/// <summary>What somebody else does to the file on the server: new content and another modification time.</summary>
	private static void ChangeOnServer(Edits edits, string name, string content)
	{
		File.WriteAllText(edits.Remote.Combine(name), content);
		File.SetLastWriteTimeUtc(edits.Remote.Combine(name), DateTime.UtcNow.AddMinutes(10));
	}

	private static string ServerContent(Edits edits, string name)
		=> File.ReadAllText(edits.Remote.Combine(name));

	// ---- Opening ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Opening_downloads_the_file_into_a_working_copy_and_tells_it()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		string remote = edits.Seed("notes.txt", "hello\n");

		RemoteEdit edit = await edits.Host.OpenAsync(edits.Target, remote, cancellationToken: Token);

		Assert.AreEqual(remote, edit.RemotePath);
		Assert.AreEqual("notes.txt", Path.GetFileName(edit.LocalPath));
		Assert.AreEqual("hello\n", await File.ReadAllTextAsync(edit.LocalPath, Token));
		Assert.AreEqual(RemoteEditState.Clean, edit.State);
		Assert.IsFalse(edit.HasUnsavedChanges);
		Assert.IsNull(edit.LastSaved);
		Assert.AreSame(edit, edits.Host.Edits.Single());
		CollectionAssert.AreEqual(new[] { RemoteEditChange.Opened }, edits.Changes);
		Assert.AreSame(edit, edits.Events[0].Edit);
		Assert.IsTrue(edit.LocalPath.StartsWith(edits.Work.Path, StringComparison.Ordinal), "the working copy is in the folder that was given");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Opening_a_file_that_is_open_gives_the_same_edit_and_opening_it_at_the_same_time_downloads_it_once()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		string remote = edits.Seed("a.txt", "A");

		RemoteEdit[] together = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => edits.Host.OpenAsync(edits.Target, remote, cancellationToken: Token).AsTask()));
		RemoteEdit later = await edits.Host.OpenAsync(edits.Target, remote, cancellationToken: Token);

		Assert.IsTrue(together.All(edit => ReferenceEquals(edit, together[0])), "one edit for all of them");
		Assert.AreSame(together[0], later);
		CollectionAssert.AreEqual(new[] { RemoteEditChange.Opened }, edits.Changes, "told once");
		Assert.HasCount(1, edits.Host.Edits);
		Assert.HasCount(1, Directory.GetDirectories(edits.Work.Path), "one working folder");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Two_files_are_two_edits_and_a_path_spelled_differently_is_the_same_file()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		string first = edits.Seed("a.txt", "A");
		_ = edits.Seed("b.txt", "B");

		RemoteEdit a = await edits.Host.OpenAsync(edits.Target, first, cancellationToken: Token);
		RemoteEdit b = await edits.Host.OpenAsync(edits.Target, edits.RemotePath("b.txt"), cancellationToken: Token);
		RemoteEdit again = await edits.Host.OpenAsync(edits.Target, edits.Remote.Path + "//./a.txt", cancellationToken: Token);

		Assert.AreNotSame(a, b);
		Assert.AreSame(a, again);
		Assert.HasCount(2, edits.Host.Edits);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_cannot_be_opened_leaves_nothing_behind_and_can_be_tried_again()
	{
		await using Edits edits = await Edits.StartAsync(Token, maxFileSize: 10);
		string big = edits.Seed("big.txt", new string('x', 100));
		string missing = edits.RemotePath("later.txt");

		await Assert.ThrowsAsync<RemoteEditException>(async () => await edits.Host.OpenAsync(edits.Target, big, cancellationToken: Token));
		RemoteFileException notFound = await Assert.ThrowsAsync<RemoteFileException>(async () => await edits.Host.OpenAsync(edits.Target, missing, cancellationToken: Token));
		Assert.AreEqual(RemoteFailureReason.NotFound, notFound.Reason);

		Assert.IsEmpty(edits.Host.Edits);
		Assert.IsEmpty(edits.Changes);
		Assert.IsEmpty(Directory.GetFileSystemEntries(edits.Work.Path), "no working folder was left");

		_ = edits.Seed("later.txt", "now");
		RemoteEdit edit = await edits.Host.OpenAsync(edits.Target, missing, cancellationToken: Token);

		Assert.AreEqual("now", await File.ReadAllTextAsync(edit.LocalPath, Token), "the failure of the first try was not remembered");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Opening_tells_how_far_the_download_is()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		byte[] content = new byte[3 * 1024 * 1024];
		Random.Shared.NextBytes(content);
		await File.WriteAllBytesAsync(edits.Remote.Combine("big.bin"), content, Token);
		Reports reports = new();

		RemoteEdit edit = await edits.Host.OpenAsync(edits.Target, edits.RemotePath("big.bin"), reports, Token);

		RemoteTransferProgress[] seen = reports.Seen;
		Assert.IsNotEmpty(seen, "the download was told");
		Assert.AreEqual(content.Length, seen[^1].BytesTransferred);
		Assert.AreEqual(content.Length, seen[^1].TotalBytes);
		CollectionAssert.AreEqual(content, await File.ReadAllBytesAsync(edit.LocalPath, Token));
	}

	private sealed class Reports : IProgress<RemoteTransferProgress>
	{
		private readonly List<RemoteTransferProgress> _seen = [];

		public RemoteTransferProgress[] Seen
		{
			get
			{
				lock (_seen)
					return [.. _seen];
			}
		}

		public void Report(RemoteTransferProgress value)
		{
			lock (_seen)
				_seen.Add(value);
		}
	}

	// ---- Saving ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_changed_working_copy_is_saved_when_it_has_rested_and_not_before()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		RemoteEdit edit = await edits.Host.OpenAsync(edits.Target, edits.Seed("doc.txt", "one"), cancellationToken: Token);

		Edit(edit, "two");
		await edits.TickAsync(Token);
		Assert.AreEqual("one", ServerContent(edits, "doc.txt"), "it was only seen");
		Assert.AreEqual(RemoteEditState.Modified, edit.State);
		Assert.IsTrue(edit.HasUnsavedChanges);

		edits.Time.Advance(SaveDelay - TimeSpan.FromSeconds(1));
		await edits.TickAsync(Token);
		Assert.AreEqual("one", ServerContent(edits, "doc.txt"), "the delay has not passed");

		edits.Time.Advance(TimeSpan.FromSeconds(2));
		await edits.TickAsync(Token);

		Assert.AreEqual("two", ServerContent(edits, "doc.txt"));
		Assert.AreEqual(RemoteEditState.Clean, edit.State);
		Assert.IsNotNull(edit.LastSaved);
		CollectionAssert.AreEqual(new[] { RemoteEditChange.Opened, RemoteEditChange.Saved }, edits.Changes);

		await edits.RestAndTickAsync(Token);
		CollectionAssert.AreEqual(new[] { RemoteEditChange.Opened, RemoteEditChange.Saved }, edits.Changes, "nothing is saved twice");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_timer_looks_at_the_working_copies_by_itself_until_the_host_ends()
	{
		TimeSpan poll = TimeSpan.FromSeconds(1);
		await using Edits edits = await Edits.StartAsync(Token, pollInterval: poll);
		RemoteEdit edit = await edits.Host.OpenAsync(edits.Target, edits.Seed("doc.txt", "one"), cancellationToken: Token);

		Edit(edit, "two");

		// The clock moves one interval at a time; the loop of the host runs on its own thread, so the file is waited for.
		for (int step = 0; step < 100 && ServerContent(edits, "doc.txt") != "two"; step++)
		{
			edits.Time.Advance(poll);
			await Task.Delay(100, Token);
		}

		Assert.AreEqual("two", ServerContent(edits, "doc.txt"), "saved by the timer, without anybody calling for a look");
		CollectionAssert.AreEqual(new[] { RemoteEditChange.Opened, RemoteEditChange.Saved }, edits.Changes);

		// A host that has ended looks no more: what was changed after that stays in the working copy.
		Edit(edit, "three");
		Assert.AreEqual(1, edits.Time.PendingTimers, "the host has one timer while it runs");
		await edits.Host.DisposeAsync();
		Assert.AreEqual(0, edits.Time.PendingTimers, "and none when it has ended");

		for (int step = 0; step < 10; step++)
		{
			edits.Time.Advance(TimeSpan.FromSeconds(10));
			await Task.Delay(50, Token);
		}

		Assert.AreEqual("two", ServerContent(edits, "doc.txt"));
		Assert.AreEqual("three", await File.ReadAllTextAsync(edit.LocalPath, Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_working_copy_that_keeps_changing_is_not_saved_until_it_stops()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		RemoteEdit edit = await edits.Host.OpenAsync(edits.Target, edits.Seed("doc.txt", "0"), cancellationToken: Token);

		for (int i = 1; i <= 5; i++)
		{
			Edit(edit, i.ToString(System.Globalization.CultureInfo.InvariantCulture));
			edits.Time.Advance(SaveDelay + TimeSpan.FromSeconds(1));
			await edits.TickAsync(Token);
		}

		Assert.AreEqual("0", ServerContent(edits, "doc.txt"), "every look found it changed again, so it never rested");

		await edits.RestAndTickAsync(Token);

		Assert.AreEqual("5", ServerContent(edits, "doc.txt"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_was_only_touched_is_not_a_change_and_nothing_is_sent()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		RemoteEdit edit = await edits.Host.OpenAsync(edits.Target, edits.Seed("doc.txt", "same"), cancellationToken: Token);
		DateTime before = File.GetLastWriteTimeUtc(edits.Remote.Combine("doc.txt"));

		File.SetLastWriteTimeUtc(edit.LocalPath, DateTime.UtcNow.AddHours(1));
		await edits.RestAndTickAsync(Token);

		Assert.AreEqual(RemoteEditState.Clean, edit.State);
		CollectionAssert.AreEqual(new[] { RemoteEditChange.Opened }, edits.Changes);
		Assert.AreEqual(before, File.GetLastWriteTimeUtc(edits.Remote.Combine("doc.txt")), "the server's file was not written");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Saving_now_does_not_wait_for_the_working_copy_to_rest()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		RemoteEdit edit = await edits.Host.OpenAsync(edits.Target, edits.Seed("doc.txt", "one"), cancellationToken: Token);

		Assert.AreEqual(RemoteEditSaveOutcome.NothingToSave, await edit.SaveAsync(Token));

		Edit(edit, "two");

		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(Token));
		Assert.AreEqual("two", ServerContent(edits, "doc.txt"));
		CollectionAssert.AreEqual(new[] { RemoteEditChange.Opened, RemoteEditChange.Saved }, edits.Changes);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Edits_to_two_files_are_each_saved_to_their_own_file()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		RemoteEdit a = await edits.Host.OpenAsync(edits.Target, edits.Seed("a.txt", "a"), cancellationToken: Token);
		RemoteEdit b = await edits.Host.OpenAsync(edits.Target, edits.Seed("b.txt", "b"), cancellationToken: Token);

		Edit(a, "a2");
		Edit(b, "b2");
		await edits.RestAndTickAsync(Token);

		Assert.AreEqual("a2", ServerContent(edits, "a.txt"));
		Assert.AreEqual("b2", ServerContent(edits, "b.txt"));
		Assert.AreEqual(2, edits.Changes.Count(change => change is RemoteEditChange.Saved));
	}

	// ---- Conflicts ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_change_made_on_the_server_meanwhile_is_a_conflict_that_is_told_once_and_waits_for_the_person()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		RemoteEdit edit = await edits.Host.OpenAsync(edits.Target, edits.Seed("doc.txt", "original"), cancellationToken: Token);

		Edit(edit, "mine");
		ChangeOnServer(edits, "doc.txt", "theirs");
		await edits.RestAndTickAsync(Token);

		Assert.AreEqual(RemoteEditState.Conflict, edit.State);
		Assert.AreEqual("theirs", ServerContent(edits, "doc.txt"), "nothing was overwritten");
		CollectionAssert.AreEqual(new[] { RemoteEditChange.Opened, RemoteEditChange.Conflict }, edits.Changes);

		await edits.RestAndTickAsync(Token);
		await edits.RestAndTickAsync(Token);

		CollectionAssert.AreEqual(new[] { RemoteEditChange.Opened, RemoteEditChange.Conflict }, edits.Changes, "told once, however often the files are looked at");
		Assert.AreEqual("mine", await File.ReadAllTextAsync(edit.LocalPath, Token), "and the changes are kept");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_conflict_is_decided_by_overwriting_and_the_edit_goes_on()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		RemoteEdit edit = await edits.Host.OpenAsync(edits.Target, edits.Seed("doc.txt", "original"), cancellationToken: Token);

		Edit(edit, "mine");
		ChangeOnServer(edits, "doc.txt", "theirs");
		await edits.RestAndTickAsync(Token);

		Assert.IsNotNull(await edit.InspectRemoteAsync(Token), "the person is shown what the server has");
		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.ResolveConflictAsync(RemoteEditResolution.OverwriteRemote, Token));

		Assert.AreEqual("mine", ServerContent(edits, "doc.txt"));
		Assert.AreEqual(RemoteEditState.Clean, edit.State);
		CollectionAssert.AreEqual(new[] { RemoteEditChange.Opened, RemoteEditChange.Conflict, RemoteEditChange.Resolved }, edits.Changes);

		Edit(edit, "mine again");
		await edits.RestAndTickAsync(Token);

		Assert.AreEqual("mine again", ServerContent(edits, "doc.txt"), "later changes are saved again");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_conflict_is_decided_by_taking_the_servers_version_and_the_local_changes_can_be_kept_as_a_copy_first()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		RemoteEdit edit = await edits.Host.OpenAsync(edits.Target, edits.Seed("doc.txt", "original"), cancellationToken: Token);

		Edit(edit, "mine");
		ChangeOnServer(edits, "doc.txt", "theirs");
		await edits.RestAndTickAsync(Token);

		RemoteEntry copy = await edit.SaveCopyAsync(edits.RemotePath("doc (mine).txt"), Token);

		Assert.AreEqual("mine", ServerContent(edits, "doc (mine).txt"));
		Assert.AreEqual("doc (mine).txt", copy.Name);
		Assert.AreEqual(RemoteEditState.Conflict, edit.State, "a copy leaves the conflict as it was");

		Assert.AreEqual(RemoteEditSaveOutcome.NothingToSave, await edit.ResolveConflictAsync(RemoteEditResolution.TakeRemote, Token));

		Assert.AreEqual("theirs", await File.ReadAllTextAsync(edit.LocalPath, Token));
		Assert.AreEqual("theirs", ServerContent(edits, "doc.txt"));
		Assert.AreEqual(RemoteEditState.Clean, edit.State);
		Assert.AreEqual(RemoteEditChange.Resolved, edits.Changes[^1]);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_copy_beside_the_original_gets_a_labelled_free_name_and_leaves_everything_else_as_it_is()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		RemoteEdit edit = await edits.Host.OpenAsync(edits.Target, edits.Seed("report.txt", "original"), cancellationToken: Token);
		_ = edits.Seed("report (my changes).txt", "somebody else's earlier copy");

		Edit(edit, "mine");
		string first = await edit.SaveCopyBesideAsync("my changes", Token);
		string second = await edit.SaveCopyBesideAsync("my changes", Token);

		Assert.AreEqual(edits.RemotePath("report (my changes 2).txt"), first, "the name that was taken is skipped");
		Assert.AreEqual(edits.RemotePath("report (my changes 3).txt"), second);
		Assert.AreEqual("mine", ServerContent(edits, "report (my changes 2).txt"));
		Assert.AreEqual("mine", ServerContent(edits, "report (my changes 3).txt"));
		Assert.AreEqual("somebody else's earlier copy", ServerContent(edits, "report (my changes).txt"), "what was there is not touched");
		Assert.AreEqual("original", ServerContent(edits, "report.txt"), "and neither is the original");

		await edits.TickAsync(Token);

		Assert.AreEqual(RemoteEditState.Modified, edit.State, "the edit goes on as it was: the copies did not count as the save");
		Assert.IsTrue(edit.HasUnsavedChanges);

		int attempts = edits.LeaseAttempts;

		await Assert.ThrowsAsync<ArgumentException>(async () => await edit.SaveCopyBesideAsync("a/b", Token));
		Assert.AreEqual(attempts, edits.LeaseAttempts, "a label that is refused does not even connect");
		Assert.AreEqual(3, Directory.GetFiles(edits.Remote.Path).Count(file => Path.GetFileName(file).StartsWith("report (", StringComparison.Ordinal)), "and sends nothing");
	}

	// ---- Failures ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_failed_save_is_told_once_and_tried_again_later_and_later_until_it_works()
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The modes of a folder that the test server sees are those of a Unix file system.");

			return;
		}

		await using Edits edits = await Edits.StartAsync(Token);
		RemoteEdit edit = await edits.Host.OpenAsync(edits.Target, edits.Seed("doc.txt", "one"), cancellationToken: Token);

		Edit(edit, "two");
		File.SetUnixFileMode(edits.Remote.Path, UnixFileMode.UserRead | UnixFileMode.UserExecute);

		try
		{
			try
			{
				File.WriteAllText(edits.Remote.Combine("probe.tmp"), "x");
				File.Delete(edits.Remote.Combine("probe.tmp"));
				Assert.Inconclusive("This account writes to a folder whatever its mode.");
			}
			catch (UnauthorizedAccessException)
			{
				// As it should be: the account is bound by the mode, like the server's.
			}

			await edits.RestAndTickAsync(Token);

			Assert.AreEqual(1, edit.Failures);
			CollectionAssert.AreEqual(new[] { RemoteEditChange.Opened, RemoteEditChange.SaveFailed }, edits.Changes);
			Assert.IsInstanceOfType<RemoteFileException>(edits.Events[^1].Error);
			Assert.AreEqual(RemoteEditState.Modified, edit.State, "the changes are kept");
			Assert.IsNotNull(edit.LastError);
			Assert.AreEqual("one", ServerContent(edits, "doc.txt"));

			// Too early for the second try.
			edits.Time.Advance(TimeSpan.FromSeconds(1));
			await edits.TickAsync(Token);
			Assert.AreEqual(1, edit.Failures, "it is not tried again at once");

			// The second try fails, too, and is not told again.
			edits.Time.Advance(FirstRetry);
			await edits.TickAsync(Token);
			Assert.AreEqual(2, edit.Failures);
			CollectionAssert.AreEqual(new[] { RemoteEditChange.Opened, RemoteEditChange.SaveFailed }, edits.Changes, "told once for the run");

			// The next one waits twice as long.
			edits.Time.Advance(FirstRetry);
			await edits.TickAsync(Token);
			Assert.AreEqual(2, edit.Failures, "five seconds are not enough after the second failure");
		}
		finally
		{
			File.SetUnixFileMode(edits.Remote.Path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}

		edits.Time.Advance(FirstRetry);
		await edits.TickAsync(Token);

		Assert.AreEqual("two", ServerContent(edits, "doc.txt"));
		Assert.AreEqual(0, edit.Failures);
		Assert.IsNull(edit.LastError);
		Assert.AreEqual(RemoteEditState.Clean, edit.State);
		CollectionAssert.AreEqual(new[] { RemoteEditChange.Opened, RemoteEditChange.SaveFailed, RemoteEditChange.Saved }, edits.Changes);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_wait_between_tries_doubles_with_every_failure_and_stops_at_the_longest()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		RemoteEdit edit = await edits.Host.OpenAsync(edits.Target, edits.Seed("doc.txt", "one"), cancellationToken: Token);

		Edit(edit, "two");
		edits.LeaseFailure = new IOException("The server is away.");
		await edits.RestAndTickAsync(Token);
		Assert.AreEqual(1, edit.Failures);

		TimeSpan[] waits = [.. new[] { 5, 10, 20, 40, 60, 60 }.Select(seconds => TimeSpan.FromSeconds(seconds))];

		for (int failures = 1; failures <= waits.Length; failures++)
		{
			TimeSpan wait = waits[failures - 1];

			edits.Time.Advance(wait - TimeSpan.FromSeconds(1));
			await edits.TickAsync(Token);
			Assert.AreEqual(failures, edit.Failures, $"it was tried again before {wait.TotalSeconds} s had passed after failure {failures}");

			edits.Time.Advance(TimeSpan.FromSeconds(1));
			await edits.TickAsync(Token);
			Assert.AreEqual(failures + 1, edit.Failures, $"it was not tried again {wait.TotalSeconds} s after failure {failures}");
		}

		Assert.AreEqual(1, edits.Changes.Count(change => change is RemoteEditChange.SaveFailed), "told once for the whole run");

		edits.LeaseFailure = null;
		edits.Time.Advance(TimeSpan.FromMinutes(1));
		await edits.TickAsync(Token);

		Assert.AreEqual("two", ServerContent(edits, "doc.txt"));
		Assert.AreEqual(0, edit.Failures);
		Assert.AreEqual(RemoteEditChange.Saved, edits.Changes[^1]);

		// The next failure after a success is told again: it is a new run.
		Edit(edit, "three");
		edits.LeaseFailure = new IOException("Away again.");
		await edits.RestAndTickAsync(Token);

		Assert.AreEqual(2, edits.Changes.Count(change => change is RemoteEditChange.SaveFailed));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_question_that_was_declined_is_a_failure_and_is_not_asked_again_at_once()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		RemoteEdit edit = await edits.Host.OpenAsync(edits.Target, edits.Seed("doc.txt", "one"), cancellationToken: Token);
		int opened = edits.LeaseAttempts;

		Edit(edit, "two");
		edits.LeaseFailure = new OperationCanceledException("The person declined to log in again.");
		await edits.RestAndTickAsync(Token);

		Assert.AreEqual(opened + 1, edits.LeaseAttempts);
		Assert.AreEqual(1, edit.Failures);
		Assert.IsInstanceOfType<OperationCanceledException>(edits.Events[^1].Error);
		Assert.AreEqual(RemoteEditChange.SaveFailed, edits.Changes[^1]);

		// The looks that follow do not ask again until the wait is over.
		edits.Time.Advance(TimeSpan.FromSeconds(1));
		await edits.TickAsync(Token);
		await edits.TickAsync(Token);
		Assert.AreEqual(opened + 1, edits.LeaseAttempts);

		edits.Time.Advance(FirstRetry);
		await edits.TickAsync(Token);
		Assert.AreEqual(opened + 2, edits.LeaseAttempts);
		Assert.AreEqual(2, edit.Failures);
		Assert.AreEqual(RemoteEditState.Modified, edit.State, "the changes are still there");

		// Ending the host is not a failure of a save.
		edits.LeaseFailure = null;
		await edits.Host.DisposeAsync();
		Assert.AreEqual("two", await File.ReadAllTextAsync(edit.LocalPath, Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_working_copy_that_is_gone_is_not_a_failure_and_stops_nothing()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		RemoteEdit gone = await edits.Host.OpenAsync(edits.Target, edits.Seed("gone.txt", "g"), cancellationToken: Token);
		RemoteEdit kept = await edits.Host.OpenAsync(edits.Target, edits.Seed("kept.txt", "k"), cancellationToken: Token);

		File.Delete(gone.LocalPath);
		Edit(kept, "k2");
		await edits.RestAndTickAsync(Token);

		Assert.AreEqual("k2", ServerContent(edits, "kept.txt"), "the other file is saved");
		Assert.AreEqual("g", ServerContent(edits, "gone.txt"), "and a file that is not there is not taken for an empty one");
		Assert.IsFalse(edits.Changes.Contains(RemoteEditChange.SaveFailed));
	}

	// ---- Reopening ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Opening_a_clean_file_again_brings_it_up_to_what_the_server_has()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		string remote = edits.Seed("doc.txt", "original");
		RemoteEdit edit = await edits.Host.OpenAsync(edits.Target, remote, cancellationToken: Token);

		ChangeOnServer(edits, "doc.txt", "newer");
		RemoteEdit again = await edits.Host.OpenAsync(edits.Target, remote, cancellationToken: Token);

		Assert.AreSame(edit, again);
		Assert.AreEqual("newer", await File.ReadAllTextAsync(edit.LocalPath, Token));
		Assert.AreEqual(RemoteEditState.Clean, edit.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Opening_a_file_with_unsaved_changes_again_never_replaces_them()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		string remote = edits.Seed("doc.txt", "original");
		RemoteEdit edit = await edits.Host.OpenAsync(edits.Target, remote, cancellationToken: Token);

		Edit(edit, "mine");
		ChangeOnServer(edits, "doc.txt", "newer");
		RemoteEdit again = await edits.Host.OpenAsync(edits.Target, remote, cancellationToken: Token);

		Assert.AreSame(edit, again);
		Assert.AreEqual("mine", await File.ReadAllTextAsync(edit.LocalPath, Token));
		Assert.AreEqual(RemoteEditSaveOutcome.Conflict, await edit.SaveAsync(Token), "the difference is a conflict for the person to decide, as it would have been");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Opening_a_file_whose_working_copy_was_removed_downloads_it_again()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		string remote = edits.Seed("doc.txt", "original");
		RemoteEdit first = await edits.Host.OpenAsync(edits.Target, remote, cancellationToken: Token);
		string firstPath = first.LocalPath;

		Directory.Delete(Path.GetDirectoryName(firstPath)!, recursive: true);
		RemoteEdit second = await edits.Host.OpenAsync(edits.Target, remote, cancellationToken: Token);

		Assert.AreNotSame(first, second);
		Assert.AreNotEqual(firstPath, second.LocalPath);
		Assert.AreEqual("original", await File.ReadAllTextAsync(second.LocalPath, Token));
		Assert.AreSame(second, edits.Host.Edits.Single());
		Assert.AreEqual(RemoteEditState.Closed, first.State);
		CollectionAssert.AreEqual(new[] { RemoteEditChange.Opened, RemoteEditChange.Closed, RemoteEditChange.Opened }, edits.Changes);
	}

	// ---- Ending ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Flushing_sends_the_changes_that_have_not_rested_yet_and_returns_what_could_not_be_sent()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		RemoteEdit changed = await edits.Host.OpenAsync(edits.Target, edits.Seed("changed.txt", "one"), cancellationToken: Token);
		RemoteEdit conflicting = await edits.Host.OpenAsync(edits.Target, edits.Seed("conflicting.txt", "original"), cancellationToken: Token);
		RemoteEdit untouched = await edits.Host.OpenAsync(edits.Target, edits.Seed("untouched.txt", "same"), cancellationToken: Token);

		Edit(changed, "two");
		Edit(conflicting, "mine");
		ChangeOnServer(edits, "conflicting.txt", "theirs");

		IReadOnlyList<RemoteEdit> left = await edits.Host.FlushAsync(Token);

		Assert.AreEqual("two", ServerContent(edits, "changed.txt"), "sent without waiting for the working copy to rest");
		Assert.AreEqual("theirs", ServerContent(edits, "conflicting.txt"), "never over what somebody else did");
		Assert.AreSame(conflicting, left.Single());
		Assert.AreEqual(RemoteEditState.Conflict, conflicting.State);
		Assert.AreEqual(RemoteEditState.Clean, changed.State);
		Assert.AreEqual(RemoteEditState.Clean, untouched.State);
		Assert.AreEqual(1, edits.Changes.Count(change => change is RemoteEditChange.Saved));
		Assert.AreEqual(1, edits.Changes.Count(change => change is RemoteEditChange.Conflict));

		Assert.AreSame(conflicting, (await edits.Host.FlushAsync(Token)).Single(), "it is still there the next time");
		Assert.AreEqual(1, edits.Changes.Count(change => change is RemoteEditChange.Conflict), "and not told again");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Flushing_with_nothing_open_or_nothing_changed_sends_nothing()
	{
		await using Edits edits = await Edits.StartAsync(Token);

		Assert.IsEmpty(await edits.Host.FlushAsync(Token));

		_ = await edits.Host.OpenAsync(edits.Target, edits.Seed("a.txt", "a"), cancellationToken: Token);

		Assert.IsEmpty(await edits.Host.FlushAsync(Token));
		CollectionAssert.AreEqual(new[] { RemoteEditChange.Opened }, edits.Changes);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Closing_removes_the_working_copy_unless_it_has_changes_that_are_not_on_the_server()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		RemoteEdit clean = await edits.Host.OpenAsync(edits.Target, edits.Seed("clean.txt", "c"), cancellationToken: Token);
		RemoteEdit changed = await edits.Host.OpenAsync(edits.Target, edits.Seed("changed.txt", "x"), cancellationToken: Token);
		string cleanFolder = Path.GetDirectoryName(clean.LocalPath)!;

		Edit(changed, "x2");

		Assert.IsTrue(await clean.CloseAsync(cancellationToken: Token));
		Assert.IsFalse(Directory.Exists(cleanFolder));
		Assert.AreEqual(RemoteEditState.Closed, clean.State);
		Assert.AreSame(changed, edits.Host.Edits.Single());
		Assert.AreEqual(RemoteEditChange.Closed, edits.Changes[^1]);

		Assert.IsFalse(await changed.CloseAsync(cancellationToken: Token), "the changes are not on the server");
		Assert.IsTrue(File.Exists(changed.LocalPath));
		Assert.AreSame(changed, edits.Host.Edits.Single());

		Assert.IsTrue(await changed.CloseAsync(discardChanges: true, Token));
		Assert.IsEmpty(edits.Host.Edits);
		Assert.IsEmpty(Directory.GetFileSystemEntries(edits.Work.Path));
		Assert.AreEqual("x", ServerContent(edits, "changed.txt"), "the server never saw them");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Ending_the_host_removes_the_clean_copies_and_keeps_the_changes_that_are_not_saved()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		RemoteEdit clean = await edits.Host.OpenAsync(edits.Target, edits.Seed("clean.txt", "c"), cancellationToken: Token);
		RemoteEdit changed = await edits.Host.OpenAsync(edits.Target, edits.Seed("changed.txt", "x"), cancellationToken: Token);
		string cleanFolder = Path.GetDirectoryName(clean.LocalPath)!;
		string changedFolder = Path.GetDirectoryName(changed.LocalPath)!;

		Edit(changed, "x2");
		await edits.Host.DisposeAsync();

		Assert.IsFalse(Directory.Exists(cleanFolder));
		Assert.IsTrue(Directory.Exists(changedFolder), "the changes are still there");
		Assert.AreEqual("x2", await File.ReadAllTextAsync(changed.LocalPath, Token));

		await Assert.ThrowsAsync<ObjectDisposedException>(async () => await edits.Host.OpenAsync(edits.Target, edits.RemotePath("clean.txt"), cancellationToken: Token));

		await edits.Host.DisposeAsync();
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_handler_that_throws_stops_neither_the_save_nor_the_other_handlers()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		RemoteEdit edit = await edits.Host.OpenAsync(edits.Target, edits.Seed("doc.txt", "one"), cancellationToken: Token);
		int told = 0;

		edits.Host.Changed += (_, _) => throw new InvalidOperationException("a handler that fails");
		edits.Host.Changed += (_, _) => told++;

		Edit(edit, "two");
		await edits.RestAndTickAsync(Token);

		Assert.AreEqual("two", ServerContent(edits, "doc.txt"));
		Assert.AreEqual(1, told);
		Assert.AreEqual(RemoteEditChange.Saved, edits.Changes[^1]);
	}

	[TestMethod]
	public void Options_that_make_no_sense_are_refused()
	{
		static RemoteEditHost Make(RemoteEditHostOptions options)
			=> new(static (_, _) => throw new InvalidOperationException("never leased"), options);

		RemoteEditHostOptions good = new() { WorkFolder = "x" };

		Make(good).DisposeAsync().AsTask().GetAwaiter().GetResult();

		Assert.Throws<ArgumentException>(() => Make(new RemoteEditHostOptions { WorkFolder = " " }));
		Assert.Throws<ArgumentOutOfRangeException>(() => Make(new RemoteEditHostOptions { WorkFolder = "x", MaxFileSize = 0 }));
		Assert.Throws<ArgumentOutOfRangeException>(() => Make(new RemoteEditHostOptions { WorkFolder = "x", PollInterval = TimeSpan.Zero }));
		Assert.Throws<ArgumentOutOfRangeException>(() => Make(new RemoteEditHostOptions { WorkFolder = "x", SaveDelay = TimeSpan.FromSeconds(-1) }));
		Assert.Throws<ArgumentOutOfRangeException>(() => Make(new RemoteEditHostOptions { WorkFolder = "x", FirstRetryDelay = TimeSpan.Zero }));
		Assert.Throws<ArgumentOutOfRangeException>(() => Make(new RemoteEditHostOptions { WorkFolder = "x", FirstRetryDelay = TimeSpan.FromMinutes(2), MaxRetryDelay = TimeSpan.FromMinutes(1) }));
		Assert.Throws<ArgumentNullException>(() => new RemoteEditHost((Func<RemoteTarget, CancellationToken, ValueTask<RemoteSessionLease>>)null!, good));
		Assert.Throws<ArgumentNullException>(() => new RemoteEditHost((RemoteSessions)null!, good));
	}
}
