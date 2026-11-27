// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote.Transfers;
using FilenQ.RemoteFiles;

namespace FilenQ.Remote.Tests;

/// <summary>
/// Who runs when in the transfer queue: the places per login and over all logins, the order of the line, the session that a lane keeps for the next transfer, and what a cancel does at each stage.
/// The sessions are scripted, so the test decides when each transfer ends.
/// </summary>
[TestClass]
public sealed class TransferManagerSchedulingTests
{
	private const int TestTimeoutMilliseconds = 60_000;

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	private static TransferManagerOptions Options(int active = 8, int perLogin = 3)
		=> new() { MaxActiveTransfers = active, MaxTransfersPerLogin = perLogin, MaxAutomaticRetries = 0, ProgressInterval = TimeSpan.Zero };

	private Task WaitUntilAsync(Func<bool> condition, string what)
		=> ScriptedWorld.WaitUntilAsync(condition, what, Token);

	private static async Task SettleAsync()
		=> await Task.Delay(100);

	// ---- One transfer ----

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_download_connects_runs_and_ends_completed_with_its_numbers()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options());
		ChangeRecorder recorder = new(manager);
		RemoteTarget login = ScriptedWorld.Login("a");

		TransferSnapshot added = manager.Enqueue(world.Download(login));

		Assert.AreEqual(TransferState.Queued, added.State);
		Assert.AreEqual(0, added.Attempt);
		Assert.IsNull(added.StartedAt);
		Assert.IsNull(added.FinishedAt);
		Assert.IsFalse(added.IsFinished);
		Assert.IsTrue(added.CanCancel);
		Assert.IsFalse(added.CanRetry);

		ScriptedTransfer transfer = await world.WaitForTransferAsync(1, Token);
		TransferSnapshot running = manager.Get(added.Id)!;

		Assert.AreEqual(TransferState.Running, running.State);
		Assert.AreEqual(1, running.Attempt);
		Assert.IsNotNull(running.StartedAt);
		Assert.AreEqual(TransferDirection.Download, transfer.Direction);
		Assert.AreEqual("/data/file.bin", transfer.RemotePath);
		Assert.AreEqual(1, manager.UnfinishedCount);

		transfer.Report(40, 100);
		TransferSnapshot moving = manager.Get(added.Id)!;

		Assert.AreEqual(40, moving.Progress.BytesTransferred);
		Assert.AreEqual(100, moving.Progress.TotalBytes);
		Assert.AreEqual(0.4, moving.Progress.Fraction);

		transfer.Complete(100);
		await manager.WaitForIdleAsync(Token);

		TransferSnapshot done = manager.Get(added.Id)!;

		Assert.AreEqual(TransferState.Completed, done.State);
		Assert.IsTrue(done.IsFinished);
		Assert.IsFalse(done.CanRetry);
		Assert.IsFalse(done.CanCancel);
		Assert.IsNotNull(done.FinishedAt);
		Assert.IsNull(done.Failure);
		Assert.IsNull(done.BytesPerSecond);
		Assert.AreEqual(1, done.Outcome!.FilesTransferred);
		Assert.AreEqual(100, done.Outcome.BytesTransferred);
		Assert.AreEqual(0, done.Outcome.FailuresTotal);
		Assert.AreEqual(1.0, done.Progress.Fraction);
		Assert.AreEqual(1, done.Progress.FilesCompleted);
		Assert.AreEqual(0, manager.UnfinishedCount);
		CollectionAssert.AreEqual(new[] { TransferState.Queued, TransferState.Connecting, TransferState.Running, TransferState.Completed }, recorder.StatesOf(added.Id).ToArray());

		await WaitUntilAsync(() => world.Released == 1, "the session was given back");
		Assert.AreEqual(1, world.Leased);
		Assert.IsTrue(world.Sessions[0].Disposed);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task An_upload_runs_with_the_paths_and_the_rules_of_its_request()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options());
		RemoteTarget login = ScriptedWorld.Login("a");
		TransferRequest request = world.Upload(login, "report.txt", RemoteExistingFilePolicy.Overwrite) with { PreserveModifiedTime = false };

		TransferSnapshot added = manager.Enqueue(request);
		ScriptedTransfer transfer = await world.WaitForTransferAsync(1, Token);

		Assert.AreEqual(TransferDirection.Upload, transfer.Direction);
		Assert.AreEqual("/data/report.txt", transfer.RemotePath);
		Assert.AreEqual(request.LocalPath, transfer.LocalPath);

		RemoteUploadOptions options = (RemoteUploadOptions)transfer.Options!;

		Assert.IsTrue(options.Overwrite);
		Assert.IsFalse(options.PreserveModifiedTime);

		transfer.Complete(3);
		await manager.WaitForIdleAsync(Token);

		TransferSnapshot done = manager.Get(added.Id)!;

		Assert.AreEqual(TransferState.Completed, done.State);
		Assert.AreEqual(3, done.Outcome!.BytesTransferred);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_download_is_made_with_the_rules_of_its_request_and_resumes_by_default()
	{
		await using ScriptedWorld world = new() { CompleteWith = 5 };
		TransferManager manager = world.CreateManager(Options());
		RemoteTarget login = ScriptedWorld.Login("a");

		_ = manager.Enqueue(world.Download(login, "keep.bin", RemoteExistingFilePolicy.Overwrite));
		_ = manager.Enqueue(world.Download(login, "plain.bin", RemoteExistingFilePolicy.Fail) with { PreserveModifiedTime = false });
		await manager.WaitForIdleAsync(Token);

		RemoteDownloadOptions first = (RemoteDownloadOptions)world.Transfers.Single(static transfer => transfer.RemotePath.EndsWith("keep.bin", StringComparison.Ordinal)).Options!;
		RemoteDownloadOptions second = (RemoteDownloadOptions)world.Transfers.Single(static transfer => transfer.RemotePath.EndsWith("plain.bin", StringComparison.Ordinal)).Options!;

		Assert.IsTrue(first.Overwrite);
		Assert.IsTrue(first.Resume);
		Assert.IsTrue(first.PreserveModifiedTime);
		Assert.IsFalse(second.Overwrite);
		Assert.IsTrue(second.Resume);
		Assert.IsFalse(second.PreserveModifiedTime);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_download_of_a_file_that_is_there_is_left_alone_when_the_request_says_skip_and_nothing_is_asked_of_the_server()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options());
		TransferRequest request = world.Download(ScriptedWorld.Login("a"), "there.bin", RemoteExistingFilePolicy.Skip);

		Directory.CreateDirectory(Path.GetDirectoryName(request.LocalPath)!);
		File.WriteAllBytes(request.LocalPath, [9]);

		TransferSnapshot added = manager.Enqueue(request);
		await manager.WaitForIdleAsync(Token);

		TransferSnapshot done = manager.Get(added.Id)!;

		Assert.AreEqual(TransferState.Completed, done.State);
		Assert.AreEqual(0, done.Outcome!.FilesTransferred);
		Assert.AreEqual(1, done.Outcome.SkippedTotal);
		Assert.AreEqual(RemoteSkipReason.ExistingFile, done.Outcome.Skipped.Single().Reason);
		Assert.AreEqual(request.RemotePath, done.Outcome.Skipped.Single().Path);
		Assert.AreEqual(0, world.Started, "the server was not asked for the file");
		CollectionAssert.AreEqual(new byte[] { 9 }, File.ReadAllBytes(request.LocalPath));
	}

	// ---- The places ----

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task Transfers_of_one_login_run_at_most_as_many_at_a_time_as_a_login_may_and_the_rest_wait_in_order()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options(perLogin: 2));
		RemoteTarget login = ScriptedWorld.Login("a");
		Guid[] ids = [.. Enumerable.Range(1, 5).Select(number => manager.Enqueue(world.Download(login, $"f{number}.bin")).Id)];

		await WaitUntilAsync(() => world.Started == 2, "two transfers started");
		await SettleAsync();

		Assert.AreEqual(2, world.Started, "the third waits for a place");
		Assert.AreEqual(2, world.RunningOf(login));
		Assert.AreEqual(TransferState.Queued, manager.Get(ids[2])!.State);

		world.Transfers[0].Complete();
		ScriptedTransfer third = await world.WaitForTransferAsync(3, Token);

		Assert.AreEqual("/data/f3.bin", third.RemotePath, "the next in line takes the place that was freed");

		foreach (int index in new[] { 1, 2 })
			world.Transfers[index].Complete();

		_ = await world.WaitForTransferAsync(5, Token);

		foreach (int index in new[] { 3, 4 })
			world.Transfers[index].Complete();

		await manager.WaitForIdleAsync(Token);

		Assert.AreEqual(2, world.PeakOf(login), "never more than the login may have");
		Assert.IsTrue(ids.All(id => manager.Get(id)!.State is TransferState.Completed));

		// Two lanes start at the same moment, so the order inside each pair is not fixed; the order of the pairs is.
		string[] started = [.. world.Transfers.Select(static transfer => transfer.RemotePath)];

		CollectionAssert.AreEquivalent(new[] { "/data/f1.bin", "/data/f2.bin" }, started[..2]);
		Assert.AreEqual("/data/f3.bin", started[2]);
		CollectionAssert.AreEquivalent(new[] { "/data/f4.bin", "/data/f5.bin" }, started[3..]);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_lane_goes_on_with_the_next_transfer_of_its_login_on_the_session_it_has()
	{
		await using ScriptedWorld world = new() { CompleteWith = 7 };

		// The transfers end at once. A lane that got its session before the fourth was in the line would find the line empty, give the session back and leave the rest to another lane.
		TaskCompletionSource allInLine = new(TaskCreationOptions.RunContinuationsAsynchronously);
		world.BeforeLease = (_, token) => allInLine.Task.WaitAsync(token);
		TransferManager manager = world.CreateManager(Options(perLogin: 1));
		RemoteTarget login = ScriptedWorld.Login("a");

		foreach (int number in Enumerable.Range(1, 4))
			_ = manager.Enqueue(world.Download(login, $"f{number}.bin"));

		allInLine.SetResult();
		await manager.WaitForIdleAsync(Token);
		await WaitUntilAsync(() => world.Released == 1, "the session was given back");

		Assert.AreEqual(1, world.Leased, "four files cost one connection");
		Assert.AreEqual(4, world.Started);
		Assert.AreEqual(1, world.Transfers.Select(static transfer => transfer.Session).Distinct().Count());
		Assert.IsTrue(world.Sessions[0].Disposed);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_session_that_cannot_be_used_any_more_is_replaced_for_the_next_transfer()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options(perLogin: 1));
		RemoteTarget login = ScriptedWorld.Login("a");

		Guid first = manager.Enqueue(world.Download(login, "f1.bin")).Id;
		Guid second = manager.Enqueue(world.Download(login, "f2.bin")).Id;

		ScriptedTransfer one = await world.WaitForTransferAsync(1, Token);

		// What an FTP session is after a transfer that was canceled: ended.
		one.Session.State = RemoteSessionState.Faulted;
		one.Complete();

		ScriptedTransfer two = await world.WaitForTransferAsync(2, Token);

		Assert.AreNotSame(one.Session, two.Session, "the next transfer got a new session");
		Assert.IsTrue(one.Session.Disposed, "and the old one was given back");
		Assert.AreEqual(2, world.Leased);

		two.Complete();
		await manager.WaitForIdleAsync(Token);

		Assert.AreEqual(TransferState.Completed, manager.Get(first)!.State);
		Assert.AreEqual(TransferState.Completed, manager.Get(second)!.State);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task Transfers_of_other_logins_run_beside_a_login_that_has_all_its_places_taken()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options(perLogin: 1));
		RemoteTarget a = ScriptedWorld.Login("a");
		RemoteTarget b = ScriptedWorld.Login("b");

		_ = manager.Enqueue(world.Download(a, "a1.bin"));
		_ = manager.Enqueue(world.Download(a, "a2.bin"));
		_ = manager.Enqueue(world.Download(b, "b1.bin"));

		await WaitUntilAsync(() => world.Started == 2, "one transfer of each login started");

		Assert.AreEqual(1, world.RunningOf(a));
		Assert.AreEqual(1, world.RunningOf(b));
		Assert.AreEqual(2, world.Running);

		foreach (ScriptedTransfer transfer in world.Transfers)
			transfer.Complete();

		_ = await world.WaitForTransferAsync(3, Token);
		world.Transfers[2].Complete();
		await manager.WaitForIdleAsync(Token);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task No_more_transfers_run_at_once_than_the_queue_may_run_over_all_logins()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options(active: 2, perLogin: 2));

		_ = manager.Enqueue(world.Download(ScriptedWorld.Login("a")));
		_ = manager.Enqueue(world.Download(ScriptedWorld.Login("b")));
		Guid third = manager.Enqueue(world.Download(ScriptedWorld.Login("c"))).Id;

		await WaitUntilAsync(() => world.Started == 2, "two transfers started");
		await SettleAsync();

		Assert.AreEqual(2, world.Started, "the third login waits for a place");
		Assert.AreEqual(TransferState.Queued, manager.Get(third)!.State);

		world.Transfers[0].Complete();
		ScriptedTransfer last = await world.WaitForTransferAsync(3, Token);

		Assert.AreEqual(3, world.Transfers.Count);
		Assert.AreEqual(2, world.Peak);

		last.Complete();
		world.Transfers[1].Complete();
		await manager.WaitForIdleAsync(Token);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_login_that_has_waited_longer_is_served_before_newer_transfers_of_a_login_that_has_a_place()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options(active: 1, perLogin: 1));
		RemoteTarget a = ScriptedWorld.Login("a");
		RemoteTarget b = ScriptedWorld.Login("b");

		_ = manager.Enqueue(world.Download(a, "a1.bin"));
		_ = manager.Enqueue(world.Download(b, "b1.bin"));
		_ = manager.Enqueue(world.Download(a, "a2.bin"));

		ScriptedTransfer first = await world.WaitForTransferAsync(1, Token);

		first.Complete();

		ScriptedTransfer second = await world.WaitForTransferAsync(2, Token);

		Assert.AreEqual("/data/b1.bin", second.RemotePath, "b1 was added before a2: the lane of a makes room");

		second.Complete();

		ScriptedTransfer third = await world.WaitForTransferAsync(3, Token);

		Assert.AreEqual("/data/a2.bin", third.RemotePath);

		third.Complete();
		await manager.WaitForIdleAsync(Token);

		Assert.AreEqual(3, world.Leased, "the price is a session for a2");
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task The_line_is_first_come_first_served_for_a_single_place()
	{
		await using ScriptedWorld world = new() { CompleteWith = 1 };
		TransferManager manager = world.CreateManager(Options(active: 1, perLogin: 1));
		RemoteTarget a = ScriptedWorld.Login("a");
		RemoteTarget b = ScriptedWorld.Login("b");

		foreach ((RemoteTarget login, string name) in new[] { (a, "1"), (b, "2"), (a, "3"), (b, "4"), (a, "5") })
			_ = manager.Enqueue(world.Download(login, name));

		await manager.WaitForIdleAsync(Token);

		CollectionAssert.AreEqual(
			new[] { "/data/1", "/data/2", "/data/3", "/data/4", "/data/5" },
			world.Transfers.Select(static transfer => transfer.RemotePath).ToArray());
		Assert.AreEqual(1, world.Peak);
	}

	// ---- Cancel ----

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_transfer_that_waits_is_ended_by_a_cancel_at_once_and_never_starts()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options(perLogin: 1));
		ChangeRecorder recorder = new(manager);
		RemoteTarget login = ScriptedWorld.Login("a");

		Guid first = manager.Enqueue(world.Download(login, "f1.bin")).Id;
		Guid second = manager.Enqueue(world.Download(login, "f2.bin")).Id;
		Guid third = manager.Enqueue(world.Download(login, "f3.bin")).Id;

		ScriptedTransfer one = await world.WaitForTransferAsync(1, Token);

		Assert.IsTrue(manager.Cancel(second));

		TransferSnapshot canceled = manager.Get(second)!;

		Assert.AreEqual(TransferState.Canceled, canceled.State);
		Assert.AreEqual(0, canceled.Attempt, "it never started");
		Assert.IsNotNull(canceled.FinishedAt);
		Assert.IsNull(canceled.Outcome);
		Assert.IsFalse(manager.Cancel(second), "a second cancel finds it ended");
		CollectionAssert.AreEqual(new[] { TransferState.Queued, TransferState.Canceled }, recorder.StatesOf(second).ToArray());

		one.Complete();
		ScriptedTransfer next = await world.WaitForTransferAsync(2, Token);

		Assert.AreEqual("/data/f3.bin", next.RemotePath, "the line closes up");

		next.Complete();
		await manager.WaitForIdleAsync(Token);

		Assert.AreEqual(2, world.Started);
		Assert.AreEqual(TransferState.Completed, manager.Get(first)!.State);
		Assert.AreEqual(TransferState.Completed, manager.Get(third)!.State);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_transfer_that_runs_is_told_to_stop_by_a_cancel_and_ends_canceled_and_the_next_one_of_the_login_gets_a_new_session()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options(perLogin: 1));
		RemoteTarget login = ScriptedWorld.Login("a");

		Guid first = manager.Enqueue(world.Download(login, "f1.bin")).Id;
		Guid second = manager.Enqueue(world.Download(login, "f2.bin")).Id;

		ScriptedTransfer one = await world.WaitForTransferAsync(1, Token);

		Assert.IsFalse(one.CancellationToken.IsCancellationRequested);
		Assert.IsTrue(manager.Cancel(first));

		ScriptedTransfer two = await world.WaitForTransferAsync(2, Token);

		Assert.IsTrue(one.CancellationToken.IsCancellationRequested);
		Assert.AreEqual(TransferState.Canceled, manager.Get(first)!.State);
		Assert.AreEqual(RemoteSessionState.Connected, one.Session.State, "the session still says that it is connected: a transfer that is told to stop returns at once and ends in the background");
		Assert.AreNotSame(one.Session, two.Session, "and yet it is not trusted: the next transfer gets a new one");
		Assert.IsTrue(one.Session.Disposed, "the old one was given back");
		Assert.AreEqual(1, manager.Get(first)!.Attempt);
		Assert.IsNull(manager.Get(first)!.Failure);

		two.Complete();
		await manager.WaitForIdleAsync(Token);

		Assert.AreEqual(TransferState.Completed, manager.Get(second)!.State);
		Assert.AreEqual(2, world.Leased);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_cancel_while_connecting_ends_only_that_transfer_and_the_others_connect_on_their_own()
	{
		await using ScriptedWorld world = new() { CompleteWith = 5 };
		int calls = 0;
		world.BeforeLease = async (_, token) =>
		{
			if (Interlocked.Increment(ref calls) == 1)
				await Task.Delay(Timeout.Infinite, token);
		};
		TransferManager manager = world.CreateManager(Options(perLogin: 1));
		RemoteTarget login = ScriptedWorld.Login("a");

		Guid first = manager.Enqueue(world.Download(login, "f1.bin")).Id;
		Guid second = manager.Enqueue(world.Download(login, "f2.bin")).Id;

		await WaitUntilAsync(() => manager.Get(first)!.State is TransferState.Connecting, "the first transfer is connecting");
		Assert.IsTrue(manager.Cancel(first));
		await manager.WaitForIdleAsync(Token);

		Assert.AreEqual(TransferState.Canceled, manager.Get(first)!.State);
		Assert.AreEqual(TransferState.Completed, manager.Get(second)!.State, "the other transfer of the login was not canceled with it");
		Assert.AreEqual(2, Volatile.Read(ref calls));
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task Cancel_all_ends_what_waits_and_what_runs_and_the_sessions_are_given_back()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options(perLogin: 2));
		RemoteTarget login = ScriptedWorld.Login("a");

		Guid[] ids = [.. Enumerable.Range(1, 5).Select(number => manager.Enqueue(world.Download(login, $"f{number}.bin")).Id)];

		await WaitUntilAsync(() => world.Started == 2, "two transfers started");

		Assert.AreEqual(5, manager.CancelAll());
		await manager.WaitForIdleAsync(Token);
		await WaitUntilAsync(() => world.ActiveLeases == 0, "every session was given back");

		Assert.IsTrue(ids.All(id => manager.Get(id)!.State is TransferState.Canceled));
		Assert.AreEqual(2, world.Started, "nothing that waited was started afterwards");
		Assert.AreEqual(0, manager.CancelAll(), "nothing is left to cancel");
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_cancel_that_arrives_after_the_transfer_ended_changes_nothing()
	{
		await using ScriptedWorld world = new() { CompleteWith = 3 };
		TransferManager manager = world.CreateManager(Options());

		Guid id = manager.Enqueue(world.Download(ScriptedWorld.Login("a"))).Id;
		await manager.WaitForIdleAsync(Token);

		Assert.IsFalse(manager.Cancel(id));
		Assert.IsFalse(manager.Cancel(Guid.NewGuid()));
		Assert.AreEqual(TransferState.Completed, manager.Get(id)!.State);
	}

	// ---- Who gives way, and what a lane announces ----

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_lane_goes_on_with_the_next_transfer_of_its_login_when_the_login_that_waits_longer_has_a_lane_of_its_own()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options(active: 2, perLogin: 1));
		RemoteTarget a = ScriptedWorld.Login("a");
		RemoteTarget b = ScriptedWorld.Login("b");

		_ = manager.Enqueue(world.Download(a, "a1.bin"));
		_ = manager.Enqueue(world.Download(b, "b1.bin"));
		_ = manager.Enqueue(world.Download(b, "b2.bin"));
		_ = manager.Enqueue(world.Download(a, "a2.bin"));

		_ = await world.WaitForTransferAsync(2, Token);

		ScriptedTransfer a1 = world.Transfers.Single(static transfer => transfer.RemotePath is "/data/a1.bin");
		ScriptedTransfer b1 = world.Transfers.Single(static transfer => transfer.RemotePath is "/data/b1.bin");

		// Every place is taken, and b has waited with b2 for longer than a with a2. But b has a lane, so it is not left without one, and the lane of a goes on.
		a1.Complete();

		ScriptedTransfer a2 = await world.WaitForTransferAsync(3, Token);

		Assert.AreEqual("/data/a2.bin", a2.RemotePath);
		Assert.AreSame(a1.Session, a2.Session, "on the session it has");
		Assert.AreEqual(2, world.Leased, "which costs no new connection");

		b1.Complete();

		ScriptedTransfer b2 = await world.WaitForTransferAsync(4, Token);

		Assert.AreEqual("/data/b2.bin", b2.RemotePath);
		Assert.AreSame(b1.Session, b2.Session);

		a2.Complete();
		b2.Complete();
		await manager.WaitForIdleAsync(Token);

		Assert.AreEqual(2, world.Leased);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_transfer_that_was_canceled_while_it_waited_and_is_started_again_waits_at_the_end_of_the_line()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options(active: 1, perLogin: 1));
		RemoteTarget login = ScriptedWorld.Login("a");

		_ = manager.Enqueue(world.Download(login, "a1.bin"));

		Guid second = manager.Enqueue(world.Download(login, "a2.bin")).Id;

		_ = manager.Enqueue(world.Download(login, "a3.bin"));

		ScriptedTransfer first = await world.WaitForTransferAsync(1, Token);

		Assert.IsTrue(manager.Cancel(second));
		Assert.IsTrue(manager.Retry(second), "a2 is in line again, behind a3, which was there before");

		first.Complete();

		ScriptedTransfer next = await world.WaitForTransferAsync(2, Token);

		Assert.AreEqual("/data/a3.bin", next.RemotePath, "the place that a2 had before it was canceled is gone");

		next.Complete();

		ScriptedTransfer last = await world.WaitForTransferAsync(3, Token);

		Assert.AreEqual("/data/a2.bin", last.RemotePath);

		last.Complete();
		await manager.WaitForIdleAsync(Token);

		Assert.AreEqual(3, world.Started, "and it ran once, not once for each entry that it left in the line");
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_transfer_is_announced_as_connecting_only_when_its_lane_has_to_open_a_session_for_it()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options(perLogin: 1));
		ChangeRecorder recorder = new(manager);
		RemoteTarget login = ScriptedWorld.Login("a");
		Guid first = manager.Enqueue(world.Download(login, "f1.bin")).Id;
		Guid second = manager.Enqueue(world.Download(login, "f2.bin")).Id;
		Guid third = manager.Enqueue(world.Download(login, "f3.bin")).Id;

		ScriptedTransfer one = await world.WaitForTransferAsync(1, Token);

		one.Complete();

		ScriptedTransfer two = await world.WaitForTransferAsync(2, Token);

		// What an FTP session is after a transfer that was canceled: ended, so that the next transfer needs a session of its own.
		two.Session.State = RemoteSessionState.Faulted;
		two.Complete();

		(await world.WaitForTransferAsync(3, Token)).Complete();
		await manager.WaitForIdleAsync(Token);

		CollectionAssert.AreEqual(new[] { TransferState.Queued, TransferState.Connecting, TransferState.Running, TransferState.Completed }, recorder.StatesOf(first).ToArray());
		CollectionAssert.AreEqual(new[] { TransferState.Queued, TransferState.Running, TransferState.Completed }, recorder.StatesOf(second).ToArray(), "it uses the session of the one before it: nothing to connect");
		CollectionAssert.AreEqual(new[] { TransferState.Queued, TransferState.Connecting, TransferState.Running, TransferState.Completed }, recorder.StatesOf(third).ToArray(), "its session was gone");
	}
}
