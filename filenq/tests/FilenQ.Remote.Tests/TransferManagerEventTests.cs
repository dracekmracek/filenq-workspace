// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote.Transfers;
using FilenQ.RemoteFiles;

namespace FilenQ.Remote.Tests;

/// <summary>
/// What the transfer queue tells and how: the order and the one-at-a-time delivery, a handler that is slow or throws or calls back, the progress that is told only so often, the speed, the list that the
/// queue keeps, the limits, the requests it refuses and what it logs.
/// </summary>
[TestClass]
public sealed class TransferManagerEventTests
{
	private const int TestTimeoutMilliseconds = 60_000;

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	private static TransferManagerOptions Options(int perLogin = 3, TimeSpan? progress = null, int finishedKept = 1_000, int unfinished = 10_000)
		=> new()
		{
			MaxTransfersPerLogin = perLogin,
			MaxAutomaticRetries = 0,
			ProgressInterval = progress ?? TimeSpan.Zero,
			MaxFinishedKept = finishedKept,
			MaxUnfinished = unfinished,
		};

	private Task WaitUntilAsync(Func<bool> condition, string what)
		=> ScriptedWorld.WaitUntilAsync(condition, what, Token);

	private static async Task SettleAsync()
		=> await Task.Delay(100);

	// ---- Order and one at a time ----

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task Changes_are_told_one_at_a_time_in_the_order_they_were_made_while_a_handler_holds_the_line_and_the_queue_works_on()
	{
		await using ScriptedWorld world = new() { CompleteWith = 10 };
		TransferManager manager = world.CreateManager(Options());
		ChangeRecorder recorder = new(manager);
		RemoteTarget login = ScriptedWorld.Login("a");
		using ManualResetEventSlim hold = new(false);

		recorder.OnEvent = args =>
		{
			if (args.Change is TransferChange.Added && args.Transfer.Request.RemotePath.EndsWith("slow.bin", StringComparison.Ordinal))
				_ = hold.Wait(TimeSpan.FromSeconds(30), CancellationToken.None);
		};

		// The first change is told by the thread that adds the transfer, and that thread stays in the handler.
		Task<TransferSnapshot> slow = Task.Run(() => manager.Enqueue(world.Download(login, "slow.bin")), Token);

		await WaitUntilAsync(() => recorder.Changes.Count == 1, "the handler holds the first change");

		Guid second = manager.Enqueue(world.Download(login, "second.bin")).Id;
		Guid third = manager.Enqueue(world.Download(login, "third.bin")).Id;

		await WaitUntilAsync(() => manager.UnfinishedCount == 0, "the transfers ended while the handler holds");

		Assert.AreEqual(1, recorder.Changes.Count, "nothing is told while a handler is in the middle of a change");
		Assert.AreEqual(3, world.Started);

		hold.Set();

		TransferSnapshot added = await slow;

		await manager.WaitForIdleAsync(Token);

		Assert.AreEqual(0, recorder.Overlaps, "never two handler calls at the same time");
		Assert.AreEqual(12, recorder.Changes.Count);
		Assert.AreEqual(added.Id, recorder.Changes[0].Transfer.Id);
		Assert.AreEqual(TransferChange.Added, recorder.Changes[0].Change);

		foreach (Guid id in new[] { added.Id, second, third })
			CollectionAssert.AreEqual(new[] { TransferState.Queued, TransferState.Connecting, TransferState.Running, TransferState.Completed }, recorder.StatesOf(id).ToArray());

		// What a change says is how the transfer was when it was made, not how it is when it is told.
		TransferChangedEventArgs first = recorder.Changes[0];

		Assert.AreEqual(TransferState.Queued, first.Transfer.State);
		Assert.AreEqual(TransferState.Completed, manager.Get(added.Id)!.State);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_handler_that_adds_a_transfer_does_not_get_in_its_own_way_and_what_it_caused_is_told_after_it_returns()
	{
		await using ScriptedWorld world = new() { CompleteWith = 5 };
		TransferManager manager = world.CreateManager(Options());
		ChangeRecorder recorder = new(manager);
		RemoteTarget login = ScriptedWorld.Login("a");
		Guid? follow = null;

		recorder.OnEvent = args =>
		{
			if (args.Change is TransferChange.State && args.Transfer.State is TransferState.Completed && args.Transfer.Request.RemotePath.EndsWith("first.bin", StringComparison.Ordinal))
				follow = manager.Enqueue(world.Download(login, "follow.bin")).Id;
		};

		Guid first = manager.Enqueue(world.Download(login, "first.bin")).Id;

		await WaitUntilAsync(() => follow is not null, "the handler added a transfer");
		await manager.WaitForIdleAsync(Token);

		Assert.AreEqual(0, recorder.Overlaps);
		Assert.AreEqual(TransferState.Completed, manager.Get(follow!.Value)!.State);

		int completedFirst = Index(recorder, first, TransferState.Completed);
		int addedFollow = recorder.Changes.ToList().FindIndex(change => change.Change is TransferChange.Added && change.Transfer.Id == follow.Value);

		Assert.IsGreaterThan(completedFirst, addedFollow, "the new transfer was told after the change whose handler added it");
	}

	private static int Index(ChangeRecorder recorder, Guid id, TransferState state)
		=> recorder.Changes.ToList().FindIndex(change => change.Transfer.Id == id && change.Transfer.State == state && change.Change is TransferChange.State);

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_handler_that_throws_is_logged_by_its_type_only_and_the_other_handlers_still_hear_everything()
	{
		await using ScriptedWorld world = new() { CompleteWith = 5 };
		CapturingLogger logger = new();
		TransferManager manager = world.CreateManager(Options(), logger: logger);
		RemoteTarget login = ScriptedWorld.Login("a");

		manager.Changed += static (_, _) => throw new InvalidOperationException("The message has /data/secret-name.bin in it.");

		ChangeRecorder recorder = new(manager);
		Guid id = manager.Enqueue(world.Download(login, "secret-name.bin")).Id;

		await manager.WaitForIdleAsync(Token);

		Assert.AreEqual(TransferState.Completed, manager.Get(id)!.State);
		CollectionAssert.AreEqual(new[] { TransferState.Queued, TransferState.Connecting, TransferState.Running, TransferState.Completed }, recorder.StatesOf(id).ToArray());
		Assert.IsTrue(logger.All.Contains("InvalidOperationException", StringComparison.Ordinal), "the type is logged");
		Assert.IsFalse(logger.All.Contains("secret-name", StringComparison.Ordinal), "the message of a handler's exception may hold anything and is not logged");
		Assert.IsFalse(logger.Messages.Any(static message => message.Contains("   at ", StringComparison.Ordinal)), "no stack trace either");
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task Waiting_for_idle_returns_at_once_for_a_queue_with_nothing_to_do_and_obeys_its_token()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options());

		await manager.WaitForIdleAsync(Token);

		_ = manager.Enqueue(world.Download(ScriptedWorld.Login("a")));
		_ = await world.WaitForTransferAsync(1, Token);

		using CancellationTokenSource cancel = new();
		Task waiting = manager.WaitForIdleAsync(cancel.Token);

		Assert.IsFalse(waiting.IsCompleted);

		await cancel.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => waiting);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task Waiting_for_idle_does_not_return_before_the_last_change_was_told()
	{
		await using ScriptedWorld world = new() { CompleteWith = 5 };
		TransferManager manager = world.CreateManager(Options());
		ChangeRecorder recorder = new(manager);
		using ManualResetEventSlim hold = new(false);
		int held = 0;

		recorder.OnEvent = args =>
		{
			if (args.Transfer.State is TransferState.Completed)
			{
				_ = Interlocked.Exchange(ref held, 1);
				_ = hold.Wait(TimeSpan.FromSeconds(30), CancellationToken.None);
			}
		};

		// Whoever makes a change tells the ones that are in the line, so the thread that adds the transfer can be the one that tells its last change and stays in the handler: it is not the thread of the test.
		Task<TransferSnapshot> adding = Task.Run(() => manager.Enqueue(world.Download(ScriptedWorld.Login("a"))), Token);

		await WaitUntilAsync(() => Volatile.Read(ref held) == 1, "the handler holds the last change");

		Assert.AreEqual(0, manager.UnfinishedCount);

		Task idle = manager.WaitForIdleAsync(Token);

		await SettleAsync();
		Assert.IsFalse(idle.IsCompleted, "the change that ended the last transfer was not told yet");

		hold.Set();
		await idle;
		_ = await adding;
	}

	// ---- Progress and speed ----

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task Progress_is_told_at_most_once_in_the_progress_interval_while_the_snapshot_is_always_current()
	{
		await using ScriptedWorld world = new();
		TransferClock clock = new();
		TransferManager manager = world.CreateManager(Options(progress: TimeSpan.FromMilliseconds(250)), clock);
		ChangeRecorder recorder = new(manager);
		Guid id = manager.Enqueue(world.Download(ScriptedWorld.Login("a"))).Id;
		ScriptedTransfer transfer = await world.WaitForTransferAsync(1, Token);

		transfer.Report(10, 1_000);
		clock.Advance(TimeSpan.FromMilliseconds(100));
		transfer.Report(20, 1_000);

		Assert.AreEqual(0, ProgressEvents(recorder, id).Count, "less than the interval since the transfer started");
		Assert.AreEqual(20, manager.Get(id)!.Progress.BytesTransferred, "but what a caller asks for is current");

		clock.Advance(TimeSpan.FromMilliseconds(150));
		transfer.Report(30, 1_000);
		transfer.Report(40, 1_000);

		Assert.AreEqual(1, ProgressEvents(recorder, id).Count);
		Assert.AreEqual(30, ProgressEvents(recorder, id)[0].Transfer.Progress.BytesTransferred);
		Assert.AreEqual(40, manager.Get(id)!.Progress.BytesTransferred);

		clock.Advance(TimeSpan.FromMilliseconds(249));
		transfer.Report(50, 1_000);

		Assert.AreEqual(1, ProgressEvents(recorder, id).Count, "one millisecond short of the interval");

		clock.Advance(TimeSpan.FromMilliseconds(1));
		transfer.Report(60, 1_000);

		CollectionAssert.AreEqual(new long[] { 30, 60 }, ProgressEvents(recorder, id).Select(static change => change.Transfer.Progress.BytesTransferred).ToArray());

		transfer.Complete(1_000);
		await manager.WaitForIdleAsync(Token);
	}

	private static List<TransferChangedEventArgs> ProgressEvents(ChangeRecorder recorder, Guid id)
		=> [.. recorder.ChangesOf(id).Where(static change => change.Change is TransferChange.Progress)];

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_progress_that_comes_after_the_transfer_ended_is_ignored()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options());
		ChangeRecorder recorder = new(manager);
		Guid id = manager.Enqueue(world.Download(ScriptedWorld.Login("a"))).Id;
		ScriptedTransfer transfer = await world.WaitForTransferAsync(1, Token);

		transfer.Report(40, 100);
		transfer.Complete(100);
		await manager.WaitForIdleAsync(Token);

		TransferSnapshot ended = manager.Get(id)!;
		int told = recorder.Changes.Count;

		transfer.Report(70, 100);
		await manager.WaitForIdleAsync(Token);

		Assert.AreEqual(ended.Progress, manager.Get(id)!.Progress, "a finished transfer keeps what it ended with");
		Assert.AreEqual(told, recorder.Changes.Count, "and nothing is told about it");
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_progress_made_after_a_state_change_is_told_after_it_and_does_not_take_the_place_of_the_one_before()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(new TransferManagerOptions
		{
			MaxTransfersPerLogin = 1,
			MaxAutomaticRetries = 1,
			RetryDelay = TimeSpan.Zero,
			MaxRetryDelay = TimeSpan.Zero,
			ProgressInterval = TimeSpan.Zero,
		});
		ChangeRecorder recorder = new(manager);
		RemoteTarget login = ScriptedWorld.Login("a");
		using ManualResetEventSlim hold = new(false);

		recorder.OnEvent = args =>
		{
			if (args.Change is TransferChange.Added)
				_ = hold.Wait(TimeSpan.FromSeconds(30), CancellationToken.None);
		};

		Task<TransferSnapshot> adding = Task.Run(() => manager.Enqueue(world.Download(login)), Token);

		await WaitUntilAsync(() => recorder.Changes.Count == 1, "the handler holds the first change");

		// Nothing is told meanwhile: the first attempt moves a little and is lost, the second moves a little more and ends.
		ScriptedTransfer first = await world.WaitForTransferAsync(1, Token);

		first.Report(10, 100);
		first.Fail(new RemoteFileException(RemoteFailureReason.ConnectionLost, "The connection was lost.", "/data/file.bin"));

		ScriptedTransfer second = await world.WaitForTransferAsync(2, Token);

		second.Report(20, 100);
		second.Complete(100);

		await WaitUntilAsync(() => manager.UnfinishedCount == 0, "the transfer ended while the handler holds");

		hold.Set();

		TransferSnapshot added = await adding;

		await manager.WaitForIdleAsync(Token);

		IReadOnlyList<TransferChangedEventArgs> told = recorder.ChangesOf(added.Id);
		int[] attempts = [.. told.Select(static change => change.Transfer.Attempt)];
		TransferChangedEventArgs[] progress = [.. told.Where(static change => change.Change is TransferChange.Progress)];

		CollectionAssert.AreEqual(attempts.Order().ToArray(), attempts, "every change is told in the order it was made, so the attempts only count up");
		Assert.HasCount(2, progress);
		Assert.AreEqual(10, progress[0].Transfer.Progress.BytesTransferred);
		Assert.AreEqual(1, progress[0].Transfer.Attempt);
		Assert.AreEqual(20, progress[1].Transfer.Progress.BytesTransferred);
		Assert.AreEqual(2, progress[1].Transfer.Attempt);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task Progress_that_was_not_told_yet_is_replaced_by_a_newer_one_so_that_a_slow_handler_is_not_buried()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options());
		ChangeRecorder recorder = new(manager);
		using ManualResetEventSlim hold = new(false);

		recorder.OnEvent = args =>
		{
			if (args.Change is TransferChange.Added)
				_ = hold.Wait(TimeSpan.FromSeconds(30), CancellationToken.None);
		};

		Task<TransferSnapshot> add = Task.Run(() => manager.Enqueue(world.Download(ScriptedWorld.Login("a"))), Token);
		ScriptedTransfer transfer = await world.WaitForTransferAsync(1, Token);

		for (int bytes = 1; bytes <= 1_000; bytes++)
			transfer.Report(bytes, 1_000);

		transfer.Complete(1_000);
		await WaitUntilAsync(() => manager.UnfinishedCount == 0, "the transfer ended");

		hold.Set();

		TransferSnapshot added = await add;

		await manager.WaitForIdleAsync(Token);

		List<TransferChangedEventArgs> progress = ProgressEvents(recorder, added.Id);

		Assert.AreEqual(1, progress.Count, "a thousand reports behind a held handler are one change");
		Assert.AreEqual(1_000, progress[0].Transfer.Progress.BytesTransferred, "the newest");
		Assert.AreEqual(0, recorder.Overlaps);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task The_speed_is_what_the_last_seconds_moved_and_is_gone_when_the_link_stands_still()
	{
		await using ScriptedWorld world = new();
		TransferClock clock = new();
		TransferManager manager = world.CreateManager(Options(), clock);
		Guid id = manager.Enqueue(world.Download(ScriptedWorld.Login("a"))).Id;
		ScriptedTransfer transfer = await world.WaitForTransferAsync(1, Token);

		Assert.IsNull(manager.Get(id)!.BytesPerSecond, "nothing has moved");

		transfer.Report(0, 10_000_000);
		clock.Advance(TimeSpan.FromSeconds(1));
		transfer.Report(1_000_000, 10_000_000);

		Assert.AreEqual(1_000_000, manager.Get(id)!.BytesPerSecond!.Value, 0.5);

		clock.Advance(TimeSpan.FromSeconds(1));
		transfer.Report(1_500_000, 10_000_000);

		Assert.AreEqual(750_000, manager.Get(id)!.BytesPerSecond!.Value, 0.5);

		clock.Advance(TimeSpan.FromSeconds(4));

		Assert.AreEqual(500_000, manager.Get(id)!.BytesPerSecond!.Value, 0.5, "the first sample is older than the window now");

		clock.Advance(TimeSpan.FromSeconds(2));

		Assert.IsNull(manager.Get(id)!.BytesPerSecond, "no sample is left: it stands still");

		transfer.Complete(10_000_000);
		await manager.WaitForIdleAsync(Token);

		Assert.IsNull(manager.Get(id)!.BytesPerSecond, "a transfer that ended has no speed");
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_transfer_that_ended_has_no_speed_even_when_it_moved_data_a_moment_ago()
	{
		await using ScriptedWorld world = new();
		TransferClock clock = new();
		TransferManager manager = world.CreateManager(Options(), clock);

		for (int attempt = 1; attempt <= 3; attempt++)
		{
			Guid id = manager.Enqueue(world.Download(ScriptedWorld.Login("a" + attempt))).Id;
			ScriptedTransfer transfer = await world.WaitForTransferAsync(attempt, Token);

			transfer.Report(0, 10_000_000);
			clock.Advance(TimeSpan.FromSeconds(1));
			transfer.Report(1_000_000, 10_000_000);

			Assert.AreEqual(1_000_000, manager.Get(id)!.BytesPerSecond!.Value, 0.5, "it is running and has moved data");

			switch (attempt)
			{
				case 1:
					transfer.Complete(10_000_000);
					break;
				case 2:
					transfer.Fail(new IOException("The disk is full."));
					break;
				default:
					Assert.IsTrue(manager.Cancel(id));
					break;
			}

			await WaitUntilAsync(() => manager.Get(id)!.IsFinished, "the transfer ended");

			Assert.IsNull(manager.Get(id)!.BytesPerSecond, "the samples are a second old and still in the window, but it does not run");
		}
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_fast_link_that_reports_thousands_of_times_a_second_still_has_a_speed()
	{
		await using ScriptedWorld world = new();
		TransferClock clock = new();
		TransferManager manager = world.CreateManager(Options(progress: TimeSpan.FromSeconds(1)), clock);
		Guid id = manager.Enqueue(world.Download(ScriptedWorld.Login("a"))).Id;
		ScriptedTransfer transfer = await world.WaitForTransferAsync(1, Token);

		for (int step = 1; step <= 8_000; step++)
		{
			clock.Advance(TimeSpan.FromMilliseconds(1));
			transfer.Report(step * 1_000L, 100_000_000);
		}

		double? speed = manager.Get(id)!.BytesPerSecond;

		Assert.IsNotNull(speed, "a report every millisecond must not push the whole window out of the samples");
		Assert.AreEqual(1_000_000, speed.Value, 1_000, "a megabyte per second");

		transfer.Complete();
		await manager.WaitForIdleAsync(Token);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_new_attempt_starts_counting_the_speed_again()
	{
		await using ScriptedWorld world = new();
		TransferClock clock = new();
		TransferManager manager = world.CreateManager(Options(), clock);
		Guid id = manager.Enqueue(world.Download(ScriptedWorld.Login("a"))).Id;
		ScriptedTransfer first = await world.WaitForTransferAsync(1, Token);

		first.Report(0);
		clock.Advance(TimeSpan.FromSeconds(1));
		first.Report(1_000_000);
		first.Fail(new IOException("The disk is full."));
		await WaitUntilAsync(() => manager.Get(id)!.State is TransferState.Failed, "the first attempt failed");

		Assert.IsTrue(manager.Retry(id));

		ScriptedTransfer second = await world.WaitForTransferAsync(2, Token);

		Assert.IsNull(manager.Get(id)!.BytesPerSecond, "what the first attempt moved says nothing about the second");
		Assert.AreEqual(0, manager.Get(id)!.Progress.BytesTransferred);

		second.Complete();
		await manager.WaitForIdleAsync(Token);
	}

	// ---- The list ----

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task The_list_keeps_as_many_finished_transfers_as_it_may_and_the_oldest_go_first_with_a_change_each()
	{
		await using ScriptedWorld world = new() { CompleteWith = 1 };
		TransferManager manager = world.CreateManager(Options(perLogin: 1, finishedKept: 3));
		ChangeRecorder recorder = new(manager);
		RemoteTarget login = ScriptedWorld.Login("a");
		Guid[] ids = [.. Enumerable.Range(1, 6).Select(number => manager.Enqueue(world.Download(login, $"f{number}.bin")).Id)];

		await manager.WaitForIdleAsync(Token);

		CollectionAssert.AreEqual(ids[3..], manager.GetTransfers().Select(static transfer => transfer.Id).ToArray(), "the newest three are kept, in the order they were added");

		TransferChangedEventArgs[] removed = [.. recorder.Changes.Where(static change => change.Change is TransferChange.Removed)];

		CollectionAssert.AreEqual(ids[..3], removed.Select(static change => change.Transfer.Id).ToArray(), "the oldest went first");
		Assert.IsNull(manager.Get(ids[0]));
		Assert.IsNotNull(manager.Get(ids[5]));
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task Transfers_that_are_not_finished_are_never_trimmed_from_the_list()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options(perLogin: 1, finishedKept: 0));
		RemoteTarget login = ScriptedWorld.Login("a");
		Guid[] ids = [.. Enumerable.Range(1, 4).Select(number => manager.Enqueue(world.Download(login, $"f{number}.bin")).Id)];

		ScriptedTransfer one = await world.WaitForTransferAsync(1, Token);

		one.Complete();

		ScriptedTransfer two = await world.WaitForTransferAsync(2, Token);

		Assert.IsNull(manager.Get(ids[0]), "none are kept: the finished one is gone");
		Assert.AreEqual(3, manager.GetTransfers().Count, "but the running one and the two that wait are in the list");

		two.Complete();
		(await world.WaitForTransferAsync(3, Token)).Complete();
		(await world.WaitForTransferAsync(4, Token)).Complete();
		await manager.WaitForIdleAsync(Token);

		Assert.AreEqual(0, manager.GetTransfers().Count);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task Remove_takes_a_finished_transfer_out_and_says_so_and_refuses_one_that_has_not_ended()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options(perLogin: 1));
		ChangeRecorder recorder = new(manager);
		RemoteTarget login = ScriptedWorld.Login("a");
		Guid first = manager.Enqueue(world.Download(login, "f1.bin")).Id;
		Guid second = manager.Enqueue(world.Download(login, "f2.bin")).Id;
		ScriptedTransfer one = await world.WaitForTransferAsync(1, Token);

		Assert.IsFalse(manager.Remove(first), "it runs");
		Assert.IsFalse(manager.Remove(second), "it waits");
		Assert.IsFalse(manager.Remove(Guid.NewGuid()));

		one.Complete();
		await WaitUntilAsync(() => manager.Get(first)!.State is TransferState.Completed, "the first transfer completed");

		Assert.IsTrue(manager.Remove(first));
		Assert.IsNull(manager.Get(first));
		Assert.IsFalse(manager.Remove(first), "it is not there any more");
		Assert.AreEqual(1, recorder.Changes.Count(static change => change.Change is TransferChange.Removed));
		Assert.AreEqual(1, manager.UnfinishedCount);

		(await world.WaitForTransferAsync(2, Token)).Complete();
		await manager.WaitForIdleAsync(Token);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task Remove_finished_takes_out_what_ended_and_leaves_what_waits_and_runs()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options(perLogin: 1));
		RemoteTarget login = ScriptedWorld.Login("a");
		Guid failed = manager.Enqueue(world.Download(login, "failed.bin")).Id;
		Guid completed = manager.Enqueue(world.Download(login, "completed.bin")).Id;
		Guid running = manager.Enqueue(world.Download(login, "running.bin")).Id;
		Guid waiting = manager.Enqueue(world.Download(login, "waiting.bin")).Id;

		(await world.WaitForTransferAsync(1, Token)).Fail(new IOException("The disk is full."));
		(await world.WaitForTransferAsync(2, Token)).Complete();
		_ = await world.WaitForTransferAsync(3, Token);
		await WaitUntilAsync(() => manager.Get(completed)!.State is TransferState.Completed, "the second transfer completed");

		Assert.AreEqual(2, manager.RemoveFinished());
		Assert.IsNull(manager.Get(failed));
		Assert.IsNull(manager.Get(completed));
		Assert.AreEqual(TransferState.Running, manager.Get(running)!.State);
		Assert.AreEqual(TransferState.Queued, manager.Get(waiting)!.State);
		Assert.AreEqual(0, manager.RemoveFinished());

		Assert.AreEqual(2, manager.CancelAll());
		await manager.WaitForIdleAsync(Token);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task The_list_is_in_the_order_the_transfers_were_added()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options());
		RemoteTarget login = ScriptedWorld.Login("a");
		Guid[] ids = [.. new[] { "x", "y", "z", "w" }.Select(name => manager.Enqueue(world.Download(login, name)).Id)];

		CollectionAssert.AreEqual(ids, manager.GetTransfers().Select(static transfer => transfer.Id).ToArray());
		Assert.AreEqual(4, manager.UnfinishedCount);
		Assert.AreEqual(4, manager.CancelAll());
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_queue_that_holds_as_many_unfinished_transfers_as_it_takes_refuses_another_and_finished_ones_do_not_count()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options(perLogin: 1, unfinished: 3));
		RemoteTarget login = ScriptedWorld.Login("a");
		Guid first = manager.Enqueue(world.Download(login, "f1.bin")).Id;

		_ = manager.Enqueue(world.Download(login, "f2.bin"));
		_ = manager.Enqueue(world.Download(login, "f3.bin"));

		_ = Assert.Throws<InvalidOperationException>(() => manager.Enqueue(world.Download(login, "f4.bin")));
		Assert.AreEqual(3, manager.GetTransfers().Count, "the refused one was not added");

		Assert.IsTrue(manager.Cancel(first));
		await WaitUntilAsync(() => manager.UnfinishedCount == 2, "the canceled transfer is not counted");

		_ = manager.Enqueue(world.Download(login, "f4.bin"));

		Assert.AreEqual(3, manager.UnfinishedCount);
		Assert.AreEqual(3, manager.CancelAll());
	}

	// ---- Requests and options ----

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_request_that_names_no_usable_path_or_has_no_meaning_is_refused_and_nothing_is_added()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options());
		TransferRequest good = world.Download(ScriptedWorld.Login("a"));

		_ = Assert.Throws<ArgumentNullException>(() => manager.Enqueue(null!));
		_ = Assert.Throws<ArgumentNullException>(() => manager.Enqueue(good with { Target = null! }));
		_ = Assert.Throws<ArgumentException>(() => manager.Enqueue(good with { RemotePath = string.Empty }));
		_ = Assert.Throws<ArgumentException>(() => manager.Enqueue(good with { RemotePath = "data/relative.bin" }));
		_ = Assert.Throws<ArgumentException>(() => manager.Enqueue(good with { RemotePath = "/data/new\nline.bin" }));
		_ = Assert.Throws<ArgumentException>(() => manager.Enqueue(good with { RemotePath = "/data/separator\u2028.bin" }));
		_ = Assert.Throws<ArgumentException>(() => manager.Enqueue(good with { LocalPath = "   " }));
		_ = Assert.Throws<ArgumentException>(() => manager.Enqueue(good with { LocalPath = "relative.bin" }));
		_ = Assert.Throws<ArgumentException>(() => manager.Enqueue(good with { LocalPath = good.LocalPath + "\u0001" }));
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => manager.Enqueue(good with { Direction = (TransferDirection)9 }));
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => manager.Enqueue(good with { Kind = (TransferItemKind)9 }));
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => manager.Enqueue(good with { ExistingFiles = (RemoteExistingFilePolicy)9 }));

		Assert.AreEqual(0, manager.GetTransfers().Count);
		Assert.AreEqual(0, manager.UnfinishedCount);
		Assert.AreEqual(0, world.Leased);
	}

	[TestMethod]
	public void Options_outside_their_ranges_are_refused_and_the_edges_are_taken()
	{
		static ValueTask<RemoteSessionLease> NoLease(RemoteTarget target, CancellationToken token)
			=> throw new InvalidOperationException();

		TransferManagerOptions[] refused =
		[
			new() { MaxActiveTransfers = 0 },
			new() { MaxActiveTransfers = 65 },
			new() { MaxTransfersPerLogin = 0 },
			new() { MaxTransfersPerLogin = RemoteSessions.MaxTransferSessionsLimit + 1 },
			new() { MaxAutomaticRetries = -1 },
			new() { MaxAutomaticRetries = 11 },
			new() { RetryDelay = TimeSpan.FromSeconds(-1) },
			new() { RetryDelay = TimeSpan.FromMinutes(2) },
			new() { ProgressInterval = TimeSpan.FromMilliseconds(-1) },
			new() { MaxUnfinished = 0 },
			new() { MaxFinishedKept = -1 },
		];

		foreach (TransferManagerOptions options in refused)
			_ = Assert.Throws<ArgumentOutOfRangeException>(() => new TransferManager(NoLease, options));

		TransferManagerOptions[] taken =
		[
			new() { MaxActiveTransfers = 1 },
			new() { MaxActiveTransfers = 64 },
			new() { MaxTransfersPerLogin = 1 },
			new() { MaxTransfersPerLogin = RemoteSessions.MaxTransferSessionsLimit },
			new() { MaxAutomaticRetries = 0 },
			new() { MaxAutomaticRetries = 10 },
			new() { RetryDelay = TimeSpan.Zero, MaxRetryDelay = TimeSpan.Zero },
			new() { RetryDelay = TimeSpan.FromMinutes(1), MaxRetryDelay = TimeSpan.FromMinutes(1) },
			new() { ProgressInterval = TimeSpan.Zero },
			new() { MaxUnfinished = 1 },
			new() { MaxFinishedKept = 0 },
		];

		foreach (TransferManagerOptions options in taken)
			_ = new TransferManager(NoLease, options);

		_ = Assert.Throws<ArgumentNullException>(() => new TransferManager((Func<RemoteTarget, CancellationToken, ValueTask<RemoteSessionLease>>)null!));
		_ = Assert.Throws<ArgumentNullException>(() => new TransferManager((RemoteSessions)null!));
	}

	[TestMethod]
	public void The_defaults_are_the_ones_the_documentation_names()
	{
		TransferManagerOptions options = new();

		Assert.AreEqual(8, options.MaxActiveTransfers);
		Assert.AreEqual(RemoteSessions.DefaultMaxTransferSessions, options.MaxTransfersPerLogin);
		Assert.AreEqual(3, options.MaxAutomaticRetries);
		Assert.AreEqual(TimeSpan.FromSeconds(5), options.RetryDelay);
		Assert.AreEqual(TimeSpan.FromMinutes(1), options.MaxRetryDelay);
		Assert.AreEqual(TimeSpan.FromMilliseconds(250), options.ProgressInterval);
		Assert.AreEqual(10_000, options.MaxUnfinished);
		Assert.AreEqual(1_000, options.MaxFinishedKept);
	}

	// ---- What is logged ----

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task The_log_holds_counts_and_reasons_and_never_a_path_a_name_or_an_address()
	{
		await using ScriptedWorld world = new();
		TransferClock clock = new();
		CapturingLogger logger = new();
		RemoteTarget secretLogin = RemoteTarget.ForUrl(RemoteUrl.Parse("sftp://secret-user@secret-host.example/"));
		RemoteConnectionException refusal = new(RemoteConnectionFailure.HostKeyChanged, "The key of secret-host.example changed.");
		int leases = 0;

		world.BeforeLease = (_, _) => Interlocked.Increment(ref leases) <= 2 ? Task.CompletedTask : Task.FromException(refusal);

		TransferManager manager = world.CreateManager(
			new TransferManagerOptions { MaxTransfersPerLogin = 1, MaxAutomaticRetries = 2, RetryDelay = TimeSpan.FromSeconds(1), ProgressInterval = TimeSpan.Zero },
			clock,
			logger);

		Guid retried = manager.Enqueue(world.Download(secretLogin, "secret-name.bin")).Id;

		(await world.WaitForTransferAsync(1, Token)).Fail(new RemoteFileException(RemoteFailureReason.ConnectionLost, "Lost the connection while reading /data/secret-name.bin.", "/data/secret-name.bin"));
		await WaitUntilAsync(() => manager.Get(retried)!.RetryAt is not null, "the transfer waits to be tried again");
		clock.Advance(TimeSpan.FromSeconds(1));

		ScriptedTransfer second = await world.WaitForTransferAsync(2, Token);

		second.Report(500, 1_000);
		second.Fail(new RemoteFileException(RemoteFailureReason.PermissionDenied, "Permission denied for /data/secret-name.bin.", "/data/secret-name.bin"));
		await WaitUntilAsync(() => manager.Get(retried)!.State is TransferState.Failed, "the transfer failed");

		Guid refused = manager.Enqueue(world.Download(secretLogin, "secret-other.bin")).Id;

		await WaitUntilAsync(() => manager.Get(refused)!.State is TransferState.Failed, "the login was refused");
		await manager.WaitForIdleAsync(Token);

		string log = logger.All;

		Assert.IsFalse(log.Contains("secret", StringComparison.OrdinalIgnoreCase), "no name, user or host in the log: " + log);
		Assert.IsFalse(log.Contains(world.Directory.Path, StringComparison.Ordinal), "no local path in the log");
		Assert.IsFalse(log.Contains("/data/", StringComparison.Ordinal), "no path of the server in the log");
		Assert.IsTrue(log.Contains("ConnectionLost", StringComparison.Ordinal), "the reason of the failure is");
		Assert.IsTrue(log.Contains("PermissionDenied", StringComparison.Ordinal));
		Assert.IsTrue(log.Contains("HostKeyChanged", StringComparison.Ordinal));
		Assert.IsTrue(log.Contains("tried again in 1 s", StringComparison.Ordinal), "and the retry that was scheduled");
	}

	// ---- Telling: what is taken for telling, and when idle is over ----

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_progress_that_is_made_while_another_one_from_the_line_is_being_told_is_told_after_it()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options());
		ChangeRecorder recorder = new(manager);
		using ManualResetEventSlim holdAdded = new(false);
		using ManualResetEventSlim holdProgress = new(false);

		recorder.OnEvent = args =>
		{
			if (args.Change is TransferChange.Added)
				_ = holdAdded.Wait(TimeSpan.FromSeconds(30), CancellationToken.None);
			else if (args.Change is TransferChange.Progress)
				_ = holdProgress.Wait(TimeSpan.FromSeconds(30), CancellationToken.None);
		};

		Task<TransferSnapshot> adding = Task.Run(() => manager.Enqueue(world.Download(ScriptedWorld.Login("a"))), Token);

		await WaitUntilAsync(() => recorder.Changes.Count == 1, "the handler holds the first change");

		ScriptedTransfer transfer = await world.WaitForTransferAsync(1, Token);

		// Two progresses while the line is held: they are one change in the line, with the newer numbers.
		transfer.Report(10, 100);
		transfer.Report(20, 100);
		holdAdded.Set();

		await WaitUntilAsync(() => recorder.Changes.Count(static change => change.Change is TransferChange.Progress) == 1, "the handler holds the progress");

		// This one is made while the progress that was in the line is being told: it cannot be folded into it, and it must not be lost.
		transfer.Report(30, 100);
		holdProgress.Set();

		TransferSnapshot added = await adding;

		transfer.Complete(100);
		await manager.WaitForIdleAsync(Token);

		CollectionAssert.AreEqual(new long[] { 20, 30 }, ProgressEvents(recorder, added.Id).Select(static change => change.Transfer.Progress.BytesTransferred).ToArray());
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_progress_that_waits_for_its_turn_takes_the_newer_numbers_even_when_a_change_before_it_is_being_told()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options());
		ChangeRecorder recorder = new(manager);
		using ManualResetEventSlim holdAdded = new(false);
		using ManualResetEventSlim holdConnecting = new(false);
		int atConnecting = 0;

		recorder.OnEvent = args =>
		{
			if (args.Change is TransferChange.Added)
			{
				_ = holdAdded.Wait(TimeSpan.FromSeconds(30), CancellationToken.None);
			}
			else if (args.Transfer.State is TransferState.Connecting)
			{
				_ = Interlocked.Exchange(ref atConnecting, 1);
				_ = holdConnecting.Wait(TimeSpan.FromSeconds(30), CancellationToken.None);
			}
		};

		Task<TransferSnapshot> adding = Task.Run(() => manager.Enqueue(world.Download(ScriptedWorld.Login("a"))), Token);

		await WaitUntilAsync(() => recorder.Changes.Count == 1, "the handler holds the first change");

		ScriptedTransfer transfer = await world.WaitForTransferAsync(1, Token);

		// The line holds: the change to connecting, the change to running, and, behind them, a progress.
		transfer.Report(10, 100);
		holdAdded.Set();

		await WaitUntilAsync(() => Volatile.Read(ref atConnecting) == 1, "the handler holds the change to connecting while the progress waits behind it");

		// The progress that waits is not the change that is being told, so it is still the one that takes the newer numbers.
		transfer.Report(20, 100);
		holdConnecting.Set();

		TransferSnapshot added = await adding;

		transfer.Complete(100);
		await manager.WaitForIdleAsync(Token);

		CollectionAssert.AreEqual(new long[] { 20 }, ProgressEvents(recorder, added.Id).Select(static change => change.Transfer.Progress.BytesTransferred).ToArray());
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task Waiting_for_idle_is_ended_by_the_thread_that_tells_the_last_change_when_nothing_else_will_tell_anything()
	{
		await using ScriptedWorld world = new();
		TransferClock clock = new();
		TransferManager manager = world.CreateManager(
			new TransferManagerOptions { MaxTransfersPerLogin = 1, MaxAutomaticRetries = 1, RetryDelay = TimeSpan.FromSeconds(30), ProgressInterval = TimeSpan.Zero },
			clock);
		ChangeRecorder recorder = new(manager);
		using ManualResetEventSlim hold = new(false);
		int held = 0;

		recorder.OnEvent = args =>
		{
			if (args.Transfer.State is TransferState.Canceled)
			{
				_ = Interlocked.Exchange(ref held, 1);
				_ = hold.Wait(TimeSpan.FromSeconds(30), CancellationToken.None);
			}
		};

		Guid id = manager.Enqueue(world.Download(ScriptedWorld.Login("a"))).Id;

		(await world.WaitForTransferAsync(1, Token)).Fail(new RemoteFileException(RemoteFailureReason.ConnectionLost, "The connection was lost.", "/data/file.bin"));

		await WaitUntilAsync(() => manager.Get(id)!.RetryAt is not null, "the transfer waits to be tried again");
		await WaitUntilAsync(() => world.Released == 1, "its lane gave the session back");
		await SettleAsync();

		// The transfer is not running and has no lane: the cancel ends it, and the thread that cancels is the one that tells it.
		Task<bool> cancel = Task.Run(() => manager.Cancel(id), Token);

		await WaitUntilAsync(() => Volatile.Read(ref held) == 1, "the handler holds the change that ended the last transfer");

		Assert.AreEqual(0, manager.UnfinishedCount);

		Task idle = manager.WaitForIdleAsync(Token);

		await SettleAsync();
		Assert.IsFalse(idle.IsCompleted, "the change was not told yet");

		hold.Set();

		Assert.IsTrue(await cancel);
		await idle.WaitAsync(TimeSpan.FromSeconds(10), Token);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task Waiting_for_idle_does_not_return_while_the_change_that_ended_the_last_transfer_waits_to_be_told()
	{
		await using ScriptedWorld world = new();
		CapturingLogger logger = new();
		TransferManager manager = world.CreateManager(Options(), logger: logger);
		Task? idle = null;
		bool? idleAtOnce = null;

		logger.OnLog = _ =>
		{
			// The queue logs that a transfer ended with its lock held, after it noted the change and before it told it: somebody who asks for idle at that moment must wait for the change.
			if (idle is null && manager.UnfinishedCount == 0)
			{
				idle = manager.WaitForIdleAsync();
				idleAtOnce = idle.IsCompleted;
			}
		};

		_ = manager.Enqueue(world.Download(ScriptedWorld.Login("a")));

		ScriptedTransfer transfer = await world.WaitForTransferAsync(1, Token);

		await SettleAsync();
		Assert.IsNull(idleAtOnce, "nothing has ended yet");

		transfer.Complete();
		await WaitUntilAsync(() => idle is not null, "the transfer ended");
		await idle!.WaitAsync(TimeSpan.FromSeconds(10), Token);

		Assert.IsFalse(idleAtOnce, "the change that ended the transfer was not told when idle was asked for");
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_transfer_that_waits_in_front_of_finished_ones_is_not_trimmed_with_them()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options(perLogin: 2, finishedKept: 1));
		RemoteTarget login = ScriptedWorld.Login("a");
		Guid slow = manager.Enqueue(world.Download(login, "slow.bin")).Id;
		Guid[] quick = [.. Enumerable.Range(1, 3).Select(number => manager.Enqueue(world.Download(login, $"q{number}.bin")).Id)];

		// Two lanes start at the same moment, so the slow transfer is not always the first to be counted: it is the one that asked for the slow file.
		ScriptedTransfer first = await world.WaitForTransferAsync(1, Token);
		ScriptedTransfer second = await world.WaitForTransferAsync(2, Token);
		bool firstIsSlow = string.Equals(first.RemotePath, "/data/slow.bin", StringComparison.Ordinal);
		ScriptedTransfer slowTransfer = firstIsSlow ? first : second;

		Assert.AreEqual("/data/slow.bin", slowTransfer.RemotePath);
		(firstIsSlow ? second : first).Complete();

		for (int number = 3; number <= 4; number++)
			(await world.WaitForTransferAsync(number, Token)).Complete();

		await WaitUntilAsync(() => manager.Get(quick[2])?.State is TransferState.Completed, "the last quick transfer ended");

		Assert.IsNotNull(manager.Get(slow), "it is first in the list, and it is not finished");
		Assert.AreEqual(TransferState.Running, manager.Get(slow)!.State);
		Assert.IsNull(manager.Get(quick[0]));
		Assert.IsNull(manager.Get(quick[1]));
		Assert.AreEqual(2, manager.GetTransfers().Count, "the one that runs and the last of the finished ones");

		slowTransfer.Complete();
		await manager.WaitForIdleAsync(Token);
	}
}
