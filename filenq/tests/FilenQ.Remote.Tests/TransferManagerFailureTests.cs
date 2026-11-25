// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote.Transfers;
using FilenQ.RemoteFiles;

namespace FilenQ.Remote.Tests;

/// <summary>
/// What the transfer queue does when something goes wrong: one transfer that fails, a login that cannot be opened, a connection that is lost (tried again by itself, later and later), a transfer that a
/// person starts again, and a queue that is closed while it works.
/// </summary>
[TestClass]
public sealed class TransferManagerFailureTests
{
	private const int TestTimeoutMilliseconds = 60_000;

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	private static TransferManagerOptions Options(int retries = 0, TimeSpan? delay = null, TimeSpan? longest = null)
		=> new()
		{
			MaxTransfersPerLogin = 1,
			MaxAutomaticRetries = retries,
			RetryDelay = delay ?? TimeSpan.FromSeconds(5),
			MaxRetryDelay = longest ?? TimeSpan.FromMinutes(1),
			ProgressInterval = TimeSpan.Zero,
		};

	private static RemoteFileException Lost()
		=> new(RemoteFailureReason.ConnectionLost, "The connection was lost.", "/data/secret-name.bin");

	private static RemoteFileException Denied()
		=> new(RemoteFailureReason.PermissionDenied, "Permission denied.", "/data/secret-name.bin");

	private Task WaitUntilAsync(Func<bool> condition, string what)
		=> ScriptedWorld.WaitUntilAsync(condition, what, Token);

	private static async Task SettleAsync()
		=> await Task.Delay(100);

	private Task WaitForStateAsync(TransferManager manager, Guid id, TransferState state)
		=> WaitUntilAsync(() => manager.Get(id)?.State == state, $"the transfer is {state}");

	/// <summary>Waits until the transfer waits for the time of its next try, and returns it so.</summary>
	private async Task<TransferSnapshot> WaitForRetryWaitAsync(TransferManager manager, Guid id)
	{
		await WaitUntilAsync(() => manager.Get(id)?.RetryAt is not null, "the transfer waits to be tried again").ConfigureAwait(false);

		return manager.Get(id)!;
	}

	// ---- A failing transfer ----

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_failing_transfer_ends_failed_with_its_exception_and_the_lane_goes_on_with_the_next_one_on_the_same_session()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options());
		RemoteTarget login = ScriptedWorld.Login("a");

		Guid first = manager.Enqueue(world.Download(login, "f1.bin")).Id;
		Guid second = manager.Enqueue(world.Download(login, "f2.bin")).Id;
		RemoteFileException denied = Denied();

		ScriptedTransfer one = await world.WaitForTransferAsync(1, Token);

		one.Fail(denied);

		ScriptedTransfer two = await world.WaitForTransferAsync(2, Token);
		TransferSnapshot failed = manager.Get(first)!;

		Assert.AreEqual(TransferState.Failed, failed.State);
		Assert.AreSame(denied, failed.Failure);
		Assert.IsNull(failed.Outcome);
		Assert.IsNotNull(failed.FinishedAt);
		Assert.IsTrue(failed.CanRetry);
		Assert.IsFalse(failed.CanCancel);
		Assert.AreSame(one.Session, two.Session, "a failure of the transfer does not cost the session");

		two.Complete();
		await manager.WaitForIdleAsync(Token);

		Assert.AreEqual(TransferState.Completed, manager.Get(second)!.State);
		Assert.AreEqual(1, world.Leased);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_transfer_that_throws_whatever_it_throws_ends_failed_and_the_queue_goes_on()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options());
		RemoteTarget login = ScriptedWorld.Login("a");
		Exception[] failures = [new IOException("The disk is full."), new InvalidOperationException("A bug."), new UnauthorizedAccessException()];
		Guid[] ids = [.. failures.Select((_, index) => manager.Enqueue(world.Download(login, $"f{index}.bin")).Id)];

		for (int index = 0; index < failures.Length; index++)
		{
			ScriptedTransfer transfer = await world.WaitForTransferAsync(index + 1, Token);

			transfer.Fail(failures[index]);
		}

		await manager.WaitForIdleAsync(Token);

		for (int index = 0; index < failures.Length; index++)
		{
			Assert.AreEqual(TransferState.Failed, manager.Get(ids[index])!.State);
			Assert.AreSame(failures[index], manager.Get(ids[index])!.Failure);
		}
	}

	// ---- A login that cannot be opened ----

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_login_that_cannot_be_opened_ends_every_waiting_transfer_of_it_with_the_same_exception_and_leaves_other_logins_alone()
	{
		await using ScriptedWorld world = new() { CompleteWith = 5 };
		RemoteTarget a = ScriptedWorld.Login("a");
		RemoteTarget b = ScriptedWorld.Login("b");
		TaskCompletionSource refuse = new(TaskCreationOptions.RunContinuationsAsynchronously);
		RemoteConnectionException refusal = new(RemoteConnectionFailure.HostKeyChanged, "The key of the host changed.");

		world.BeforeLease = async (target, token) =>
		{
			if (target.Key == a.Key)
			{
				await refuse.Task.WaitAsync(token);

				throw refusal;
			}
		};

		TransferManager manager = world.CreateManager(Options());
		Guid a1 = manager.Enqueue(world.Download(a, "a1.bin")).Id;
		Guid a2 = manager.Enqueue(world.Download(a, "a2.bin")).Id;
		Guid a3 = manager.Enqueue(world.Download(a, "a3.bin")).Id;
		Guid b1 = manager.Enqueue(world.Download(b, "b1.bin")).Id;

		await WaitForStateAsync(manager, b1, TransferState.Completed);
		Assert.AreEqual(TransferState.Connecting, manager.Get(a1)!.State);

		refuse.SetResult();
		await manager.WaitForIdleAsync(Token);

		foreach (Guid id in new[] { a1, a2, a3 })
		{
			TransferSnapshot ended = manager.Get(id)!;

			Assert.AreEqual(TransferState.Failed, ended.State);
			Assert.AreSame(refusal, ended.Failure, "they all meet the same reason, and the person is not asked the same question for each");
			Assert.IsNull(ended.Outcome);
		}

		Assert.AreEqual(1, manager.Get(a1)!.Attempt);
		Assert.AreEqual(0, manager.Get(a2)!.Attempt, "the others never started");
		Assert.AreEqual(0, manager.Get(a3)!.Attempt);
		Assert.AreEqual(1, world.Leased, "only the login that could be opened got a session");
		Assert.AreEqual(1, world.Started);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_question_that_the_person_declined_cancels_every_waiting_transfer_of_the_login_and_shows_no_failure()
	{
		await using ScriptedWorld world = new() { CompleteWith = 5 };
		RemoteTarget a = ScriptedWorld.Login("a");
		RemoteTarget b = ScriptedWorld.Login("b");
		TaskCompletionSource decline = new(TaskCreationOptions.RunContinuationsAsynchronously);

		int asked = 0;

		world.BeforeLease = async (target, token) =>
		{
			if (target.Key == a.Key)
			{
				_ = Interlocked.Increment(ref asked);

				await decline.Task.WaitAsync(token);

				throw new OperationCanceledException("The person declined.");
			}
		};

		TransferManager manager = world.CreateManager(Options());
		Guid[] ids = [.. new[] { "a1", "a2", "a3" }.Select(name => manager.Enqueue(world.Download(a, name + ".bin")).Id)];
		Guid other = manager.Enqueue(world.Download(b, "b1.bin")).Id;

		await WaitForStateAsync(manager, other, TransferState.Completed);

		decline.SetResult();
		await manager.WaitForIdleAsync(Token);

		foreach (Guid id in ids)
		{
			Assert.AreEqual(TransferState.Canceled, manager.Get(id)!.State);
			Assert.IsNull(manager.Get(id)!.Failure, "a declined question is no failure");
		}

		Assert.AreEqual(TransferState.Completed, manager.Get(other)!.State);
		Assert.AreEqual(1, asked, "the person was asked once, and not again for each transfer that waited");
		Assert.AreEqual(0, manager.Get(ids[1])!.Attempt, "the others never started");
		Assert.AreEqual(0, manager.Get(ids[2])!.Attempt);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_login_that_cannot_be_opened_also_ends_a_transfer_of_it_that_waits_to_try_again()
	{
		await using ScriptedWorld world = new();
		TransferClock clock = new();
		RemoteTarget login = ScriptedWorld.Login("a");
		RemoteConnectionException refusal = new(RemoteConnectionFailure.HostKeyChanged, "The key of the host changed.");
		int leases = 0;

		world.BeforeLease = (_, _) => Interlocked.Increment(ref leases) == 1 ? Task.CompletedTask : Task.FromException(refusal);

		TransferManager manager = world.CreateManager(Options(retries: 3), clock);
		Guid first = manager.Enqueue(world.Download(login, "f1.bin")).Id;
		ScriptedTransfer one = await world.WaitForTransferAsync(1, Token);

		one.Fail(Lost());
		_ = await WaitForRetryWaitAsync(manager, first);

		Guid second = manager.Enqueue(world.Download(login, "f2.bin")).Id;

		await WaitForStateAsync(manager, second, TransferState.Failed);

		TransferSnapshot ended = manager.Get(first)!;

		Assert.AreEqual(TransferState.Failed, ended.State, "the login is known not to open: waiting for another try would only end the same way");
		Assert.AreSame(refusal, ended.Failure);
		Assert.IsNull(ended.RetryAt);
		Assert.AreEqual(0, clock.PendingTimers, "its timer is gone");
	}

	// ---- Tried again by itself ----

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_transfer_that_lost_its_connection_is_tried_again_after_waits_that_double_until_the_tries_are_used_up()
	{
		await using ScriptedWorld world = new();
		TransferClock clock = new();
		TransferManager manager = world.CreateManager(Options(retries: 3), clock);
		ChangeRecorder recorder = new(manager);
		Guid id = manager.Enqueue(world.Download(ScriptedWorld.Login("a"))).Id;
		RemoteFileException lost = Lost();

		ScriptedTransfer attempt = await world.WaitForTransferAsync(1, Token);

		attempt.Fail(lost);

		TransferSnapshot waiting = await WaitForRetryWaitAsync(manager, id);

		Assert.AreEqual(TransferState.Queued, waiting.State);
		Assert.AreEqual(clock.GetUtcNow() + TimeSpan.FromSeconds(5), waiting.RetryAt);
		Assert.AreSame(lost, waiting.Failure, "why it waits");
		Assert.AreEqual(1, waiting.Attempt);
		Assert.AreEqual(1, manager.UnfinishedCount, "a transfer that waits to try again is not finished");
		Assert.IsTrue(waiting.CanCancel);
		Assert.IsFalse(waiting.CanRetry);

		clock.Advance(TimeSpan.FromSeconds(4.9));
		await SettleAsync();
		Assert.AreEqual(1, world.Started, "not before its time");

		clock.Advance(TimeSpan.FromSeconds(0.1));
		attempt = await world.WaitForTransferAsync(2, Token);

		TransferSnapshot again = manager.Get(id)!;

		Assert.AreEqual(2, again.Attempt);
		Assert.AreEqual(TransferState.Running, again.State);
		Assert.IsNull(again.RetryAt);
		Assert.IsNull(again.Failure);

		foreach (int seconds in new[] { 10, 20 })
		{
			attempt.Fail(lost);
			waiting = await WaitForRetryWaitAsync(manager, id);

			Assert.AreEqual(clock.GetUtcNow() + TimeSpan.FromSeconds(seconds), waiting.RetryAt, "twice as long as the last wait");

			clock.Advance(TimeSpan.FromSeconds(seconds));
			attempt = await world.WaitForTransferAsync(waiting.Attempt + 1, Token);
		}

		Assert.AreEqual(4, manager.Get(id)!.Attempt);

		attempt.Fail(lost);
		await manager.WaitForIdleAsync(Token);

		TransferSnapshot failed = manager.Get(id)!;

		Assert.AreEqual(TransferState.Failed, failed.State, "three automatic tries were all that it got");
		Assert.AreEqual(4, failed.Attempt);
		Assert.AreSame(lost, failed.Failure);
		Assert.AreEqual(0, clock.PendingTimers);
		Assert.AreEqual(4, recorder.StatesOf(id).Count(static state => state is TransferState.Running));
		Assert.AreEqual(TransferState.Failed, recorder.StatesOf(id)[^1]);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_transfer_that_finishes_on_its_second_try_ends_completed_and_each_try_got_a_session_of_its_own()
	{
		await using ScriptedWorld world = new();
		TransferClock clock = new();
		TransferManager manager = world.CreateManager(Options(retries: 3), clock);
		Guid id = manager.Enqueue(world.Download(ScriptedWorld.Login("a"))).Id;

		ScriptedTransfer one = await world.WaitForTransferAsync(1, Token);

		one.Fail(Lost());
		_ = await WaitForRetryWaitAsync(manager, id);
		clock.Advance(TimeSpan.FromSeconds(5));

		ScriptedTransfer two = await world.WaitForTransferAsync(2, Token);

		two.Complete(42);
		await manager.WaitForIdleAsync(Token);

		TransferSnapshot done = manager.Get(id)!;

		Assert.AreEqual(TransferState.Completed, done.State);
		Assert.AreEqual(2, done.Attempt);
		Assert.AreEqual(42, done.Outcome!.BytesTransferred);
		Assert.IsNull(done.Failure, "the failure of the first try is not carried along");
		Assert.AreEqual(2, world.Leased, "a lost connection is not kept: the second try connects anew");
		Assert.AreNotSame(one.Session, two.Session);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task The_wait_between_tries_never_grows_beyond_the_longest_wait()
	{
		await using ScriptedWorld world = new();
		TransferClock clock = new();
		TransferManager manager = world.CreateManager(Options(retries: 4, delay: TimeSpan.FromSeconds(5), longest: TimeSpan.FromSeconds(8)), clock);
		Guid id = manager.Enqueue(world.Download(ScriptedWorld.Login("a"))).Id;
		ScriptedTransfer attempt = await world.WaitForTransferAsync(1, Token);

		foreach (int seconds in new[] { 5, 8, 8, 8 })
		{
			attempt.Fail(Lost());

			TransferSnapshot waiting = await WaitForRetryWaitAsync(manager, id);

			Assert.AreEqual(clock.GetUtcNow() + TimeSpan.FromSeconds(seconds), waiting.RetryAt);

			clock.Advance(TimeSpan.FromSeconds(seconds));
			attempt = await world.WaitForTransferAsync(waiting.Attempt + 1, Token);
		}
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_wait_of_no_time_puts_the_transfer_in_line_at_once_without_a_timer()
	{
		await using ScriptedWorld world = new();
		TransferClock clock = new();
		TransferManager manager = world.CreateManager(Options(retries: 1, delay: TimeSpan.Zero), clock);
		Guid id = manager.Enqueue(world.Download(ScriptedWorld.Login("a"))).Id;
		ScriptedTransfer one = await world.WaitForTransferAsync(1, Token);

		one.Fail(Lost());

		ScriptedTransfer two = await world.WaitForTransferAsync(2, Token);

		Assert.AreEqual(2, manager.Get(id)!.Attempt);
		Assert.AreEqual(0, clock.PendingTimers);

		two.Complete();
		await manager.WaitForIdleAsync(Token);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task Only_the_failures_that_may_pass_by_themselves_are_tried_again()
	{
		string[] mismatches = [];

		foreach (RemoteFailureReason reason in Enum.GetValues<RemoteFailureReason>())
		{
			await using ScriptedWorld world = new();
			TransferClock clock = new();
			TransferManager manager = world.CreateManager(Options(retries: 1), clock);
			Guid id = manager.Enqueue(world.Download(ScriptedWorld.Login("a"))).Id;
			ScriptedTransfer attempt = await world.WaitForTransferAsync(1, Token);
			bool transient = reason is RemoteFailureReason.ConnectionLost or RemoteFailureReason.OperationTimedOut or RemoteFailureReason.ServiceUnavailable;

			attempt.Fail(new RemoteFileException(reason, "It failed.", "/data/secret-name.bin"));
			await WaitUntilAsync(() => manager.Get(id)!.State is not TransferState.Running, "the attempt ended");

			TransferState expected = transient ? TransferState.Queued : TransferState.Failed;

			if (manager.Get(id)!.State != expected || (manager.Get(id)!.RetryAt is not null) != transient || clock.PendingTimers != (transient ? 1 : 0))
				mismatches = [.. mismatches, reason.ToString()];
		}

		Assert.AreEqual(0, mismatches.Length, "Wrongly handled: " + string.Join(", ", mismatches));
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task With_no_automatic_tries_a_lost_connection_ends_the_transfer_at_once()
	{
		await using ScriptedWorld world = new();
		TransferClock clock = new();
		TransferManager manager = world.CreateManager(Options(retries: 0), clock);
		Guid id = manager.Enqueue(world.Download(ScriptedWorld.Login("a"))).Id;
		ScriptedTransfer attempt = await world.WaitForTransferAsync(1, Token);

		attempt.Fail(Lost());
		await manager.WaitForIdleAsync(Token);

		Assert.AreEqual(TransferState.Failed, manager.Get(id)!.State);
		Assert.AreEqual(0, clock.PendingTimers);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_cancel_of_a_transfer_that_waits_to_try_again_ends_it_and_takes_its_timer_away()
	{
		await using ScriptedWorld world = new();
		TransferClock clock = new();
		TransferManager manager = world.CreateManager(Options(retries: 3), clock);
		Guid id = manager.Enqueue(world.Download(ScriptedWorld.Login("a"))).Id;
		ScriptedTransfer attempt = await world.WaitForTransferAsync(1, Token);

		attempt.Fail(Lost());
		_ = await WaitForRetryWaitAsync(manager, id);

		Assert.IsTrue(manager.Cancel(id));

		TransferSnapshot canceled = manager.Get(id)!;

		Assert.AreEqual(TransferState.Canceled, canceled.State);
		Assert.IsNull(canceled.RetryAt);
		Assert.AreEqual(0, clock.PendingTimers);

		clock.Advance(TimeSpan.FromMinutes(5));
		await SettleAsync();

		Assert.AreEqual(1, world.Started, "the time that passed starts nothing");
		Assert.AreEqual(TransferState.Canceled, manager.Get(id)!.State);
		Assert.AreEqual(0, manager.UnfinishedCount);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_transfer_that_is_canceled_is_never_tried_again_by_itself()
	{
		await using ScriptedWorld world = new();
		TransferClock clock = new();
		TransferManager manager = world.CreateManager(Options(retries: 3), clock);
		Guid id = manager.Enqueue(world.Download(ScriptedWorld.Login("a"))).Id;
		ScriptedTransfer attempt = await world.WaitForTransferAsync(1, Token);

		Assert.IsTrue(manager.Cancel(id));
		await manager.WaitForIdleAsync(Token);

		TransferSnapshot canceled = manager.Get(id)!;

		Assert.AreEqual(TransferState.Canceled, canceled.State);
		Assert.IsTrue(attempt.CancellationToken.IsCancellationRequested);
		Assert.AreEqual(0, clock.PendingTimers);
	}

	// ---- Started again by a person ----

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task Retry_puts_a_failed_transfer_at_the_end_of_the_line_with_nothing_of_the_last_attempt_and_leaves_files_that_are_there_alone()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options());
		ChangeRecorder recorder = new(manager);
		RemoteTarget login = ScriptedWorld.Login("a");

		Guid failing = manager.Enqueue(world.Download(login, "failing.bin")).Id;
		ScriptedTransfer first = await world.WaitForTransferAsync(1, Token);

		Assert.AreEqual(RemoteExistingFilePolicy.Fail, manager.Get(failing)!.Request.ExistingFiles);

		first.Fail(Denied());
		await WaitForStateAsync(manager, failing, TransferState.Failed);

		// A transfer of the same login holds the only place, so that the retried one is seen waiting.
		Guid blocker = manager.Enqueue(world.Download(login, "blocker.bin")).Id;
		ScriptedTransfer holder = await world.WaitForTransferAsync(2, Token);

		Assert.IsTrue(manager.Retry(failing));

		TransferSnapshot queued = manager.Get(failing)!;

		Assert.AreEqual(TransferState.Queued, queued.State);
		Assert.IsNull(queued.Failure);
		Assert.IsNull(queued.Outcome);
		Assert.IsNull(queued.FinishedAt);
		Assert.IsNull(queued.StartedAt);
		Assert.AreEqual(RemoteExistingFilePolicy.Skip, queued.Request.ExistingFiles, "what the first attempt found there is not a failure the second should repeat");
		Assert.AreEqual(1, queued.Attempt, "the number of attempts goes on counting");
		Assert.AreEqual(2, manager.UnfinishedCount);
		Assert.IsTrue(queued.CanCancel);

		holder.Complete();

		ScriptedTransfer second = await world.WaitForTransferAsync(3, Token);

		Assert.AreEqual("/data/failing.bin", second.RemotePath);
		Assert.IsFalse(((RemoteDownloadOptions)second.Options!).Overwrite);
		Assert.AreEqual(2, manager.Get(failing)!.Attempt);

		second.Complete();
		await manager.WaitForIdleAsync(Token);

		Assert.AreEqual(TransferState.Completed, manager.Get(failing)!.State);
		Assert.AreEqual(TransferState.Completed, manager.Get(blocker)!.State);

		// The second attempt runs on the session that the lane already has, so it does not pass through Connecting.
		CollectionAssert.AreEqual(
			new[] { TransferState.Queued, TransferState.Connecting, TransferState.Running, TransferState.Failed, TransferState.Queued, TransferState.Running, TransferState.Completed },
			recorder.StatesOf(failing).ToArray());
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task Retry_may_say_what_to_do_with_a_file_that_is_there_and_that_rule_is_kept()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options());
		Guid id = manager.Enqueue(world.Download(ScriptedWorld.Login("a"))).Id;
		ScriptedTransfer first = await world.WaitForTransferAsync(1, Token);

		first.Fail(Denied());
		await WaitForStateAsync(manager, id, TransferState.Failed);

		Assert.IsTrue(manager.Retry(id, RemoteExistingFilePolicy.Overwrite));

		ScriptedTransfer second = await world.WaitForTransferAsync(2, Token);

		Assert.IsTrue(((RemoteDownloadOptions)second.Options!).Overwrite);
		Assert.AreEqual(RemoteExistingFilePolicy.Overwrite, manager.Get(id)!.Request.ExistingFiles);

		second.Fail(Denied());
		await WaitForStateAsync(manager, id, TransferState.Failed);

		Assert.IsTrue(manager.Retry(id), "no rule given: the rule of the request stays");

		ScriptedTransfer third = await world.WaitForTransferAsync(3, Token);

		Assert.IsTrue(((RemoteDownloadOptions)third.Options!).Overwrite);

		third.Complete();
		await manager.WaitForIdleAsync(Token);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task Retry_refuses_a_transfer_that_has_not_ended_one_that_completed_and_one_that_is_not_there()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options());
		RemoteTarget login = ScriptedWorld.Login("a");
		Guid running = manager.Enqueue(world.Download(login, "f1.bin")).Id;
		Guid waiting = manager.Enqueue(world.Download(login, "f2.bin")).Id;
		ScriptedTransfer one = await world.WaitForTransferAsync(1, Token);

		Assert.IsFalse(manager.Retry(running));
		Assert.IsFalse(manager.Retry(waiting));
		Assert.IsFalse(manager.Retry(Guid.NewGuid()));

		one.Complete();

		ScriptedTransfer two = await world.WaitForTransferAsync(2, Token);

		two.Complete();
		await manager.WaitForIdleAsync(Token);

		Assert.IsFalse(manager.Retry(running), "a transfer that completed is done");
		Assert.IsFalse(manager.Retry(waiting));
		Assert.AreEqual(2, world.Started);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task Retry_with_a_rule_that_does_not_exist_is_refused()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options());

		_ = Assert.Throws<ArgumentOutOfRangeException>(() => manager.Retry(Guid.NewGuid(), (RemoteExistingFilePolicy)99));
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task Retry_of_a_canceled_transfer_runs_it_again()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options());
		Guid id = manager.Enqueue(world.Download(ScriptedWorld.Login("a"))).Id;

		_ = await world.WaitForTransferAsync(1, Token);

		Assert.IsTrue(manager.Cancel(id));
		await WaitForStateAsync(manager, id, TransferState.Canceled);

		Assert.IsTrue(manager.Get(id)!.CanRetry);
		Assert.IsTrue(manager.Retry(id));

		ScriptedTransfer second = await world.WaitForTransferAsync(2, Token);

		Assert.IsTrue(((RemoteDownloadOptions)second.Options!).Resume, "a download goes on in its part file");
		Assert.IsFalse(second.CancellationToken.IsCancellationRequested, "the new attempt does not carry the cancel of the old one");

		second.Complete();
		await manager.WaitForIdleAsync(Token);

		Assert.AreEqual(TransferState.Completed, manager.Get(id)!.State);
		Assert.AreEqual(2, manager.Get(id)!.Attempt);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_transfer_that_a_person_started_again_gets_its_automatic_tries_back()
	{
		await using ScriptedWorld world = new();
		TransferClock clock = new();
		TransferManager manager = world.CreateManager(Options(retries: 1, delay: TimeSpan.FromSeconds(1)), clock);
		Guid id = manager.Enqueue(world.Download(ScriptedWorld.Login("a"))).Id;
		ScriptedTransfer attempt = await world.WaitForTransferAsync(1, Token);

		attempt.Fail(Lost());
		_ = await WaitForRetryWaitAsync(manager, id);
		clock.Advance(TimeSpan.FromSeconds(1));
		attempt = await world.WaitForTransferAsync(2, Token);
		attempt.Fail(Lost());
		await WaitForStateAsync(manager, id, TransferState.Failed);

		Assert.IsTrue(manager.Retry(id));

		attempt = await world.WaitForTransferAsync(3, Token);
		attempt.Fail(Lost());

		TransferSnapshot waiting = await WaitForRetryWaitAsync(manager, id);

		Assert.AreEqual(TransferState.Queued, waiting.State, "it is tried again by itself once more");
		Assert.AreEqual(3, waiting.Attempt);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task Retry_failed_starts_the_failed_ones_again_and_not_the_canceled_or_the_completed_ones()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options());
		RemoteTarget login = ScriptedWorld.Login("a");
		Guid failed = manager.Enqueue(world.Download(login, "failed.bin")).Id;
		Guid canceled = manager.Enqueue(world.Download(login, "canceled.bin")).Id;
		Guid completed = manager.Enqueue(world.Download(login, "completed.bin")).Id;

		(await world.WaitForTransferAsync(1, Token)).Fail(Denied());

		_ = await world.WaitForTransferAsync(2, Token);

		Assert.IsTrue(manager.Cancel(canceled));

		(await world.WaitForTransferAsync(3, Token)).Complete();
		await manager.WaitForIdleAsync(Token);

		Assert.AreEqual(1, manager.RetryFailed());

		ScriptedTransfer again = await world.WaitForTransferAsync(4, Token);

		Assert.AreEqual("/data/failed.bin", again.RemotePath);

		again.Complete();
		await manager.WaitForIdleAsync(Token);

		Assert.AreEqual(TransferState.Completed, manager.Get(failed)!.State);
		Assert.AreEqual(TransferState.Canceled, manager.Get(canceled)!.State);
		Assert.AreEqual(TransferState.Completed, manager.Get(completed)!.State);
		Assert.AreEqual(0, manager.RetryFailed(), "nothing is left that failed");
		Assert.AreEqual(4, world.Started);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task Retry_failed_starts_a_folder_that_ended_with_errors_again()
	{
		await using ScriptedWorld world = new();
		world.OnSession = session => ScriptedWorld.Serve(session, "/data/dir", "a.bin", "b.bin");
		TransferManager manager = world.CreateManager(Options());
		Guid id = manager.Enqueue(world.DownloadFolder(ScriptedWorld.Login("a"))).Id;

		(await world.WaitForTransferAsync(1, Token)).Complete();
		(await world.WaitForTransferAsync(2, Token)).Fail(Denied());
		await manager.WaitForIdleAsync(Token);

		Assert.AreEqual(TransferState.CompletedWithErrors, manager.Get(id)!.State);
		Assert.AreEqual(1, manager.RetryFailed(), "a folder that ended with errors is a transfer that failed in part");

		(await world.WaitForTransferAsync(3, Token)).Complete();
		(await world.WaitForTransferAsync(4, Token)).Complete();
		await manager.WaitForIdleAsync(Token);

		Assert.AreEqual(TransferState.Completed, manager.Get(id)!.State);
		Assert.AreEqual(0, manager.RetryFailed(), "nothing is left that failed");
	}

	// ---- Closing the queue ----

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task Dispose_cancels_what_runs_ends_what_waits_gives_the_sessions_back_and_refuses_more()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options());
		RemoteTarget login = ScriptedWorld.Login("a");
		Guid running = manager.Enqueue(world.Download(login, "f1.bin")).Id;
		Guid waiting = manager.Enqueue(world.Download(login, "f2.bin")).Id;
		ScriptedTransfer one = await world.WaitForTransferAsync(1, Token);

		await manager.DisposeAsync();

		Assert.AreEqual(TransferState.Canceled, manager.Get(running)!.State);
		Assert.AreEqual(TransferState.Canceled, manager.Get(waiting)!.State);
		Assert.IsTrue(one.CancellationToken.IsCancellationRequested);
		Assert.AreEqual(0, world.ActiveLeases, "every session was given back before it returned");
		Assert.AreEqual(1, world.Started, "what waited never started");
		Assert.AreEqual(0, manager.UnfinishedCount);

		_ = Assert.Throws<ObjectDisposedException>(() => manager.Enqueue(world.Download(login, "f3.bin")));
		Assert.IsFalse(manager.Retry(running));
		Assert.AreEqual(0, manager.RetryFailed());
		Assert.AreEqual(0, manager.CancelAll());

		await manager.DisposeAsync();
		await manager.WaitForIdleAsync(Token);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_transfer_that_fails_by_itself_while_the_queue_closes_is_not_tried_again_later()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options(retries: 3, delay: TimeSpan.Zero, longest: TimeSpan.Zero));
		ChangeRecorder recorder = new(manager);
		RemoteTarget login = ScriptedWorld.Login("a");
		Guid running = manager.Enqueue(world.Download(login, "f1.bin")).Id;
		Guid waiting = manager.Enqueue(world.Download(login, "f2.bin")).Id;
		ScriptedTransfer one = await world.WaitForTransferAsync(1, Token);

		// The queue ends what waits and tells it before it stops what runs: in between, the transfer that runs fails by itself, in a way that a queue that is open would try again.
		recorder.OnEvent = args =>
		{
			if (args.Change is TransferChange.State && args.Transfer.Id == waiting && args.Transfer.State is TransferState.Canceled)
			{
				one.Fail(Lost());
				_ = SpinWait.SpinUntil(() => manager.Get(running)!.State is not TransferState.Running, TimeSpan.FromSeconds(10));
			}
		};

		await manager.DisposeAsync();

		Assert.AreEqual(TransferState.Failed, manager.Get(running)!.State, "a queue that is closed starts nothing, so a wait for a next try would never end");
		Assert.AreEqual(0, manager.UnfinishedCount);
		Assert.AreEqual(1, world.Started, "it was not started again");
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task Dispose_ends_a_transfer_that_waits_to_try_again_and_its_timer_is_gone()
	{
		await using ScriptedWorld world = new();
		TransferClock clock = new();
		TransferManager manager = world.CreateManager(Options(retries: 3), clock);
		Guid id = manager.Enqueue(world.Download(ScriptedWorld.Login("a"))).Id;

		(await world.WaitForTransferAsync(1, Token)).Fail(Lost());
		_ = await WaitForRetryWaitAsync(manager, id);

		await manager.DisposeAsync();

		Assert.AreEqual(TransferState.Canceled, manager.Get(id)!.State);
		Assert.AreEqual(0, manager.UnfinishedCount);

		clock.Advance(TimeSpan.FromMinutes(5));
		await SettleAsync();

		Assert.AreEqual(1, world.Started);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_session_that_will_not_close_changes_nothing_about_the_result_of_a_transfer()
	{
		await using ScriptedWorld world = new() { CompleteWith = 3, ThrowOnRelease = true };
		TransferManager manager = world.CreateManager(Options());
		Guid id = manager.Enqueue(world.Download(ScriptedWorld.Login("a"))).Id;

		await manager.WaitForIdleAsync(Token);
		await WaitUntilAsync(() => world.Released == 1, "the session was given back");

		Assert.AreEqual(TransferState.Completed, manager.Get(id)!.State);

		Guid next = manager.Enqueue(world.Download(ScriptedWorld.Login("a"), "f2.bin")).Id;

		await manager.WaitForIdleAsync(Token);

		Assert.AreEqual(TransferState.Completed, manager.Get(next)!.State, "the lane that failed to close a session does not break the queue");
	}

	// ---- What a failed login leaves alone, and what a new attempt starts from ----

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_login_that_cannot_be_opened_leaves_alone_what_waits_for_another_login_and_what_ended_before()
	{
		await using ScriptedWorld world = new() { CompleteWith = 5 };
		RemoteTarget a = ScriptedWorld.Login("a");
		RemoteTarget b = ScriptedWorld.Login("b");
		TaskCompletionSource refuse = new(TaskCreationOptions.RunContinuationsAsynchronously);
		RemoteConnectionException refusal = new(RemoteConnectionFailure.HostKeyChanged, "The key of the host changed.");
		int leases = 0;

		world.BeforeLease = async (target, token) =>
		{
			// The first session of a is made as asked; the second is refused once the test says so.
			if (target.Key == a.Key && Interlocked.Increment(ref leases) > 1)
			{
				await refuse.Task.WaitAsync(token);

				throw refusal;
			}
		};

		TransferManager manager = world.CreateManager(new TransferManagerOptions { MaxActiveTransfers = 1, MaxTransfersPerLogin = 1, MaxAutomaticRetries = 0, ProgressInterval = TimeSpan.Zero });
		Guid before = manager.Enqueue(world.Download(a, "a0.bin")).Id;

		await manager.WaitForIdleAsync(Token);
		Assert.AreEqual(TransferState.Completed, manager.Get(before)!.State);

		Guid refused = manager.Enqueue(world.Download(a, "a1.bin")).Id;
		Guid waitsForA = manager.Enqueue(world.Download(a, "a2.bin")).Id;
		Guid waitsForB = manager.Enqueue(world.Download(b, "b1.bin")).Id;

		await WaitForStateAsync(manager, refused, TransferState.Connecting);
		Assert.AreEqual(TransferState.Queued, manager.Get(waitsForB)!.State, "the only place is taken by the login that is being opened");

		refuse.SetResult();
		await manager.WaitForIdleAsync(Token);

		Assert.AreEqual(TransferState.Failed, manager.Get(refused)!.State);
		Assert.AreEqual(TransferState.Failed, manager.Get(waitsForA)!.State, "it waited for the same login");
		Assert.AreEqual(TransferState.Completed, manager.Get(waitsForB)!.State, "this one never needed it");
		Assert.AreEqual(TransferState.Completed, manager.Get(before)!.State, "and what ended before is not ended again");
		Assert.IsNotNull(manager.Get(before)!.Outcome);
		Assert.IsNull(manager.Get(before)!.Failure);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_transfer_that_is_tried_again_by_itself_shows_how_far_it_got_while_it_waits_and_starts_counting_afresh()
	{
		await using ScriptedWorld world = new();
		TransferClock clock = new();
		TransferManager manager = world.CreateManager(
			new TransferManagerOptions { MaxTransfersPerLogin = 1, MaxAutomaticRetries = 2, RetryDelay = TimeSpan.FromSeconds(5), MaxRetryDelay = TimeSpan.FromMinutes(1), ProgressInterval = TimeSpan.FromSeconds(1) },
			clock);
		ChangeRecorder recorder = new(manager);
		Guid id = manager.Enqueue(world.Download(ScriptedWorld.Login("a"))).Id;
		ScriptedTransfer first = await world.WaitForTransferAsync(1, Token);

		first.Report(4_000, 10_000);
		first.Fail(Lost());

		TransferSnapshot waiting = await WaitForRetryWaitAsync(manager, id);

		Assert.AreEqual(4_000, waiting.Progress.BytesTransferred, "while it waits, it shows how far it got");
		Assert.IsNotNull(waiting.Failure, "and why it waits");

		clock.Advance(TimeSpan.FromSeconds(5));

		ScriptedTransfer second = await world.WaitForTransferAsync(2, Token);
		TransferSnapshot claimed = recorder.ChangesOf(id).First(static change => change.Transfer.Attempt == 2).Transfer;

		Assert.AreEqual(TransferState.Connecting, claimed.State);
		Assert.AreEqual(0, claimed.Progress.BytesTransferred, "the new attempt starts at nothing");
		Assert.IsNull(claimed.Failure, "and the failure of the last one is not its own");
		Assert.IsNull(claimed.RetryAt);

		second.Report(10, 10_000);

		Assert.AreEqual(0, ProgressEvents(recorder, id).Count, "the interval counts from the start of the attempt, and it was not over");

		clock.Advance(TimeSpan.FromSeconds(1));
		second.Report(20, 10_000);

		Assert.AreEqual(1, ProgressEvents(recorder, id).Count);

		second.Complete(10_000);
		await manager.WaitForIdleAsync(Token);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_transfer_that_a_person_started_again_shows_nothing_of_its_last_attempt_while_it_waits_and_no_longer_counts_as_finished()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(new TransferManagerOptions { MaxActiveTransfers = 1, MaxTransfersPerLogin = 1, MaxAutomaticRetries = 0, ProgressInterval = TimeSpan.Zero, MaxFinishedKept = 2 });
		RemoteTarget login = ScriptedWorld.Login("a");
		Guid failing = manager.Enqueue(world.Download(login, "f1.bin")).Id;
		ScriptedTransfer first = await world.WaitForTransferAsync(1, Token);

		first.Report(300, 1_000);
		first.Fail(Denied());

		await WaitForStateAsync(manager, failing, TransferState.Failed);

		Guid holder = manager.Enqueue(world.Download(login, "f2.bin")).Id;
		ScriptedTransfer second = await world.WaitForTransferAsync(2, Token);

		Assert.IsTrue(manager.Retry(failing));

		TransferSnapshot waiting = manager.Get(failing)!;

		Assert.AreEqual(TransferState.Queued, waiting.State, "the only place is taken by the other transfer");
		Assert.AreEqual(0, waiting.Progress.BytesTransferred, "what it moved before is not shown as what it moved now");
		Assert.IsNull(waiting.Failure);
		Assert.IsNull(waiting.FinishedAt);
		Assert.IsNull(waiting.StartedAt);
		Assert.IsNull(waiting.Outcome);

		// Two finished transfers are kept. The one that was started again is not finished, so it does not count: after it ends again, the other two are the ones that were kept.
		world.CompleteWith = 5;
		second.Complete();
		await manager.WaitForIdleAsync(Token);

		Guid last = manager.Enqueue(world.Download(login, "f3.bin")).Id;

		await manager.WaitForIdleAsync(Token);

		Assert.IsNull(manager.Get(failing), "the oldest of three finished transfers is trimmed");
		Assert.IsNotNull(manager.Get(holder));
		Assert.IsNotNull(manager.Get(last));
		Assert.AreEqual(2, manager.GetTransfers().Count);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task Retry_failed_after_the_queue_was_closed_starts_nothing()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options());
		Guid id = manager.Enqueue(world.Download(ScriptedWorld.Login("a"))).Id;

		(await world.WaitForTransferAsync(1, Token)).Fail(Denied());
		await WaitForStateAsync(manager, id, TransferState.Failed);
		await manager.DisposeAsync();

		Assert.AreEqual(0, manager.RetryFailed());
		Assert.IsFalse(manager.Retry(id));
		Assert.AreEqual(TransferState.Failed, manager.Get(id)!.State);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task Closing_the_queue_waits_for_the_sessions_to_be_given_back_but_not_for_ever()
	{
		await using ScriptedWorld world = new();
		TransferClock clock = new();
		TaskCompletionSource closing = new(TaskCreationOptions.RunContinuationsAsynchronously);
		int closed = 0;

		world.OnRelease = async () =>
		{
			await closing.Task;
			_ = Interlocked.Exchange(ref closed, 1);
		};

		TransferManager manager = world.CreateManager(Options(), clock);
		Guid id = manager.Enqueue(world.Download(ScriptedWorld.Login("a"))).Id;

		_ = await world.WaitForTransferAsync(1, Token);

		Task dispose = manager.DisposeAsync().AsTask();

		await WaitForStateAsync(manager, id, TransferState.Canceled);
		await SettleAsync();

		Assert.IsFalse(dispose.IsCompleted, "the session is still being closed");

		clock.Advance(TimeSpan.FromSeconds(14));
		await SettleAsync();

		Assert.IsFalse(dispose.IsCompleted, "the wait is fifteen seconds");

		clock.Advance(TimeSpan.FromSeconds(1));
		await dispose.WaitAsync(TimeSpan.FromSeconds(10), Token);

		Assert.AreEqual(0, Volatile.Read(ref closed), "a session that would not close was given up on, not waited for");

		closing.SetResult();
		await WaitUntilAsync(() => Volatile.Read(ref closed) == 1, "the session is closed in the end");
	}

	private static List<TransferChangedEventArgs> ProgressEvents(ChangeRecorder recorder, Guid id)
		=> [.. recorder.ChangesOf(id).Where(static change => change.Change is TransferChange.Progress)];
}
