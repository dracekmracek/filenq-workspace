// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Runtime.CompilerServices;

namespace FilenQ.Sftp.Tests;

/// <summary>
/// The watch over a transfer, on a clock that moves only when the test says so: nothing here waits for real time, and nothing can fail because a machine is slow.
/// </summary>
[TestClass]
public sealed class TransferGuardTests
{
	private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
	private static readonly TimeSpan Grace = TimeSpan.FromSeconds(3);

	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[Timeout(10_000)]
	public async Task A_transfer_that_ends_by_itself_is_never_given_up_and_leaves_no_timer_behind()
	{
		Harness harness = new();

		await harness.RunAsync(static _ => Task.CompletedTask);

		Assert.IsEmpty(harness.Abandoned);
		Assert.AreEqual(0, harness.Time.PendingTimers);
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task A_transfer_that_fails_by_itself_throws_its_own_exception_and_is_not_given_up()
	{
		Harness harness = new();

		InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(
			() => harness.RunAsync(static _ => Task.FromException(new InvalidOperationException("its own"))));

		Assert.AreEqual("its own", failure.Message);
		Assert.IsEmpty(harness.Abandoned);
		Assert.AreEqual(0, harness.Time.PendingTimers);
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task A_transfer_that_does_not_move_is_given_up_exactly_when_the_limit_has_passed()
	{
		Harness harness = new();
		TaskCompletionSource never = new();
		CancellationToken told = default;

		Task run = harness.RunAsync(token =>
		{
			told = token;
			return never.Task;
		});

		await harness.Time.WaitForPendingTimersAsync(1, TestContext.CancellationToken);

		harness.Time.Advance(Limit - TimeSpan.FromTicks(1));
		await harness.Time.WaitForPendingTimersAsync(1, TestContext.CancellationToken);
		Assert.IsFalse(run.IsCompleted, "a tick before the limit it is still waited for");

		harness.Time.Advance(TimeSpan.FromTicks(1));
		await Assert.ThrowsAsync<TransferStalledException>(() => run);

		CollectionAssert.AreEqual(new[] { TransferAbandonReason.Stalled }, harness.Abandoned);
		Assert.IsTrue(told.IsCancellationRequested, "the transfer was told to stop");
		Assert.AreEqual(0, harness.Time.PendingTimers);
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task The_limit_counts_from_the_last_sign_of_life_and_not_from_the_start()
	{
		Harness harness = new();
		TaskCompletionSource never = new();
		Task run = harness.RunAsync(_ => never.Task);

		await harness.Time.WaitForPendingTimersAsync(1, TestContext.CancellationToken);

		harness.Time.Advance(TimeSpan.FromSeconds(9));
		harness.Touch();

		// The first timer fires at 10 s: only 1 s has passed since the sign of life at 9 s.
		harness.Time.Advance(TimeSpan.FromSeconds(1));
		await harness.Time.WaitForPendingTimersAsync(1, TestContext.CancellationToken);
		Assert.IsFalse(run.IsCompleted);

		// The limit after the sign of life ends at 19 s, not at 20 s.
		harness.Time.Advance(TimeSpan.FromSeconds(9));
		await Assert.ThrowsAsync<TransferStalledException>(() => run);
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task A_transfer_that_keeps_moving_is_never_given_up_however_long_it_takes()
	{
		Harness harness = new();
		TaskCompletionSource done = new();
		Task run = harness.RunAsync(_ => done.Task);

		await harness.Time.WaitForPendingTimersAsync(1, TestContext.CancellationToken);

		// Ten minutes of transfer with a sign of life every 3 seconds: sixty times the limit.
		for (int second = 0; second < 600; second += 3)
		{
			harness.Time.Advance(TimeSpan.FromSeconds(3));
			harness.Touch();
			await harness.Time.WaitForPendingTimersAsync(1, TestContext.CancellationToken);

			Assert.IsFalse(run.IsCompleted, $"given up after {second + 3} seconds although data kept moving");
		}

		Assert.IsEmpty(harness.Abandoned);

		done.SetResult();
		await run;
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task A_cancel_that_the_transfer_acts_on_ends_with_its_own_cancellation_and_nothing_is_given_up()
	{
		Harness harness = new();
		using CancellationTokenSource cancel = new();

		Task run = harness.RunAsync(static token => Task.Delay(Timeout.InfiniteTimeSpan, token), cancel.Token);

		await harness.Time.WaitForPendingTimersAsync(1, TestContext.CancellationToken);
		await cancel.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(() => run);

		Assert.IsEmpty(harness.Abandoned);
		Assert.AreEqual(0, harness.Time.PendingTimers);
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task A_cancel_that_the_transfer_ignores_gives_it_up_when_the_grace_period_has_passed()
	{
		Harness harness = new();
		using CancellationTokenSource cancel = new();
		TaskCompletionSource never = new();
		CancellationToken told = default;

		Task run = harness.RunAsync(
			token =>
			{
				told = token;
				return never.Task;
			},
			cancel.Token);

		await harness.Time.WaitForPendingTimersAsync(1, TestContext.CancellationToken);
		await cancel.CancelAsync();

		// The stall timer and the grace timer.
		await harness.Time.WaitForPendingTimersAsync(2, TestContext.CancellationToken);

		harness.Time.Advance(Grace - TimeSpan.FromTicks(1));
		Assert.IsFalse(run.IsCompleted, "a tick before the end of the grace period it is still waited for");

		harness.Time.Advance(TimeSpan.FromTicks(1));
		OperationCanceledException canceled = await Assert.ThrowsAsync<OperationCanceledException>(() => run);

		Assert.AreEqual(cancel.Token, canceled.CancellationToken, "the caller's own token, so that the call looks canceled like any other");
		CollectionAssert.AreEqual(new[] { TransferAbandonReason.CancelIgnored }, harness.Abandoned);
		Assert.IsTrue(told.IsCancellationRequested);
		Assert.AreEqual(0, harness.Time.PendingTimers);
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task A_cancel_tells_the_transfer_to_stop_but_only_giving_it_up_cancels_the_token_for_the_library()
	{
		Harness harness = new();
		using CancellationTokenSource cancel = new();
		TaskCompletionSource never = new();
		TaskCompletionSource<(CancellationToken Stop, CancellationToken Forced)> started = new(TaskCreationOptions.RunContinuationsAsynchronously);

		Task run = harness.RunAsync(
			(first, second) =>
			{
				started.SetResult((first, second));

				return never.Task;
			},
			cancel.Token);

		// The work starts on a thread of the pool, and the guard sets its timer before that: waiting for the timer alone lets the test read tokens that the work has not been given yet.
		(CancellationToken stop, CancellationToken forced) = await started.Task.WaitAsync(TestContext.CancellationToken);

		await harness.Time.WaitForPendingTimersAsync(1, TestContext.CancellationToken);
		Assert.IsFalse(stop.IsCancellationRequested);
		Assert.IsFalse(forced.IsCancellationRequested);

		await cancel.CancelAsync();
		await harness.Time.WaitForPendingTimersAsync(2, TestContext.CancellationToken);

		Assert.IsTrue(stop.IsCancellationRequested, "the transfer is told to stop");
		Assert.IsFalse(forced.IsCancellationRequested, "the library is let alone while it finishes in order");

		harness.Time.Advance(Grace);
		await Assert.ThrowsAsync<OperationCanceledException>(() => run);

		Assert.IsTrue(forced.IsCancellationRequested, "given up: the library is told as well");
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task Giving_up_a_stalled_transfer_cancels_both_tokens()
	{
		Harness harness = new();
		TaskCompletionSource never = new();
		TaskCompletionSource<(CancellationToken Stop, CancellationToken Forced)> started = new(TaskCreationOptions.RunContinuationsAsynchronously);

		Task run = harness.RunAsync(
			(first, second) =>
			{
				started.SetResult((first, second));

				return never.Task;
			});

		// The work starts on a thread of the pool, and the guard sets its timer before that (seen on a Windows runner: the tokens were still the defaults when they were read).
		(CancellationToken stop, CancellationToken forced) = await started.Task.WaitAsync(TestContext.CancellationToken);

		await harness.Time.WaitForPendingTimersAsync(1, TestContext.CancellationToken);
		harness.Time.Advance(Limit);
		await Assert.ThrowsAsync<TransferStalledException>(() => run);

		Assert.IsTrue(stop.IsCancellationRequested);
		Assert.IsTrue(forced.IsCancellationRequested);
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task A_transfer_that_is_finishing_in_order_after_a_cancel_is_not_cut_short_as_long_as_it_shows_signs_of_life()
	{
		// A stall limit that never comes up here: only the grace period after the cancel is looked at.
		Harness harness = new(TimeSpan.FromHours(1));
		using CancellationTokenSource cancel = new();
		TaskCompletionSource finish = new();
		Task run = harness.RunAsync(_ => finish.Task, cancel.Token);

		await harness.Time.WaitForPendingTimersAsync(1, TestContext.CancellationToken);
		await cancel.CancelAsync();
		await harness.Time.WaitForPendingTimersAsync(2, TestContext.CancellationToken);

		// Twenty seconds with an answer every 2 seconds: more than six times the grace period, and never silent for the whole of it.
		for (int second = 0; second < 20; second += 2)
		{
			harness.Time.Advance(TimeSpan.FromSeconds(2));
			harness.Touch();
			await harness.Time.WaitForPendingTimersAsync(2, TestContext.CancellationToken);

			Assert.IsFalse(run.IsCompleted, $"cut short after {second + 2} seconds although answers kept arriving");
		}

		Assert.IsEmpty(harness.Abandoned);

		finish.SetResult();
		await run;
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task After_a_cancel_the_last_sign_of_life_decides_when_the_silence_has_lasted_long_enough()
	{
		Harness harness = new();
		using CancellationTokenSource cancel = new();
		TaskCompletionSource never = new();
		Task run = harness.RunAsync(_ => never.Task, cancel.Token);

		await harness.Time.WaitForPendingTimersAsync(1, TestContext.CancellationToken);
		await cancel.CancelAsync();
		await harness.Time.WaitForPendingTimersAsync(2, TestContext.CancellationToken);

		// An answer arrives 2 seconds into the grace period of 3: the transfer has until second 5.
		harness.Time.Advance(TimeSpan.FromSeconds(2));
		harness.Touch();
		harness.Time.Advance(TimeSpan.FromSeconds(1));
		await harness.Time.WaitForPendingTimersAsync(2, TestContext.CancellationToken);
		Assert.IsFalse(run.IsCompleted, "the silence lasted 1 second so far");

		harness.Time.Advance(TimeSpan.FromSeconds(2) - TimeSpan.FromTicks(1));
		await harness.Time.WaitForPendingTimersAsync(2, TestContext.CancellationToken);
		Assert.IsFalse(run.IsCompleted, "a tick before the silence has lasted the grace period");

		harness.Time.Advance(TimeSpan.FromTicks(1));
		await Assert.ThrowsAsync<OperationCanceledException>(() => run);
		CollectionAssert.AreEqual(new[] { TransferAbandonReason.CancelIgnored }, harness.Abandoned);
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task A_sign_of_life_from_before_the_cancel_does_not_shorten_the_grace_period()
	{
		Harness harness = new();
		using CancellationTokenSource cancel = new();
		TaskCompletionSource never = new();
		Task run = harness.RunAsync(_ => never.Task, cancel.Token);

		await harness.Time.WaitForPendingTimersAsync(1, TestContext.CancellationToken);

		// Nine seconds without data (the stall limit is ten), then the cancel: the grace period of 3 seconds starts now, not nine seconds ago.
		harness.Time.Advance(TimeSpan.FromSeconds(9) - TimeSpan.FromTicks(1));
		await cancel.CancelAsync();
		await harness.Time.WaitForPendingTimersAsync(2, TestContext.CancellationToken);

		// The stall limit (second 10) passes on the way and no longer matters: the transfer was told to stop.
		harness.Time.Advance(Grace - TimeSpan.FromTicks(1));
		await harness.Time.WaitForPendingTimersAsync(1, TestContext.CancellationToken);
		Assert.IsFalse(run.IsCompleted);

		harness.Time.Advance(TimeSpan.FromTicks(1));
		await Assert.ThrowsAsync<OperationCanceledException>(() => run);
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task A_transfer_that_finishes_inside_the_grace_period_after_a_late_cancel_has_finished_and_is_not_an_error()
	{
		Harness harness = new();
		using CancellationTokenSource cancel = new();
		TaskCompletionSource finish = new();

		Task run = harness.RunAsync(_ => finish.Task, cancel.Token);

		await harness.Time.WaitForPendingTimersAsync(1, TestContext.CancellationToken);
		await cancel.CancelAsync();
		await harness.Time.WaitForPendingTimersAsync(2, TestContext.CancellationToken);

		finish.SetResult();
		await run;

		Assert.IsEmpty(harness.Abandoned);
		Assert.AreEqual(0, harness.Time.PendingTimers);
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task A_transfer_that_fails_inside_the_grace_period_after_a_cancel_reports_that_failure()
	{
		Harness harness = new();
		using CancellationTokenSource cancel = new();
		TaskCompletionSource finish = new();

		Task run = harness.RunAsync(_ => finish.Task, cancel.Token);

		await harness.Time.WaitForPendingTimersAsync(1, TestContext.CancellationToken);
		await cancel.CancelAsync();
		await harness.Time.WaitForPendingTimersAsync(2, TestContext.CancellationToken);

		finish.SetException(new IOException("the disk is full"));

		IOException failure = await Assert.ThrowsAsync<IOException>(() => run);

		Assert.AreEqual("the disk is full", failure.Message);
		Assert.IsEmpty(harness.Abandoned);
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task A_token_that_was_canceled_before_the_start_still_gives_the_transfer_its_grace_period()
	{
		Harness harness = new();
		using CancellationTokenSource cancel = new();
		await cancel.CancelAsync();

		TaskCompletionSource never = new();
		Task run = harness.RunAsync(_ => never.Task, cancel.Token);

		await harness.Time.WaitForPendingTimersAsync(2, TestContext.CancellationToken);
		harness.Time.Advance(Grace);

		await Assert.ThrowsAsync<OperationCanceledException>(() => run);
		CollectionAssert.AreEqual(new[] { TransferAbandonReason.CancelIgnored }, harness.Abandoned);
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task A_transfer_that_is_given_up_and_fails_later_leaves_no_exception_unobserved()
	{
		List<string> unobserved = [];

		void Record(object? sender, UnobservedTaskExceptionEventArgs e)
		{
			lock (unobserved)
				unobserved.AddRange(e.Exception.InnerExceptions.Select(static inner => inner.Message));
		}

		TaskScheduler.UnobservedTaskException += Record;

		try
		{
			await GiveUpAndFailLaterAsync();

			// An exception that nobody looked at is reported when its task is finalized.
			for (int round = 0; round < 3; round++)
			{
				GC.Collect();
				GC.WaitForPendingFinalizers();
			}
		}
		finally
		{
			TaskScheduler.UnobservedTaskException -= Record;
		}

		lock (unobserved)
			Assert.DoesNotContain("the socket is closed", unobserved);
	}

	// Its own method so that none of its tasks is still referenced when the collection runs.
	[MethodImpl(MethodImplOptions.NoInlining)]
	private async Task GiveUpAndFailLaterAsync()
	{
		Harness harness = new();
		TaskCompletionSource never = new();
		Task run = harness.RunAsync(_ => never.Task);

		await harness.Time.WaitForPendingTimersAsync(1, TestContext.CancellationToken);
		harness.Time.Advance(Limit);
		await Assert.ThrowsAsync<TransferStalledException>(() => run);

		// SSH.NET gets out of its send, much later, and throws. Nobody awaits the transfer any more.
		never.SetException(new IOException("the socket is closed"));
		await Task.Yield();

		Assert.HasCount(1, harness.Abandoned);
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task A_transfer_that_blocks_before_it_returns_a_task_does_not_hold_the_caller()
	{
		Harness harness = new();
		using CancellationTokenSource cancel = new();
		using ManualResetEventSlim release = new();

		try
		{
			// What SSH.NET does before its first await is a blocking send. It must happen on a pool thread, or this very call would not return.
			Task run = harness.RunAsync(
				_ =>
				{
					release.Wait(TestContext.CancellationToken);

					return Task.CompletedTask;
				},
				cancel.Token);

			await harness.Time.WaitForPendingTimersAsync(1, TestContext.CancellationToken);
			await cancel.CancelAsync();
			await harness.Time.WaitForPendingTimersAsync(2, TestContext.CancellationToken);

			harness.Time.Advance(Grace);
			await Assert.ThrowsAsync<OperationCanceledException>(() => run);
			CollectionAssert.AreEqual(new[] { TransferAbandonReason.CancelIgnored }, harness.Abandoned);
		}
		finally
		{
			release.Set();
		}
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task A_transfer_that_ends_while_the_watch_reads_the_clock_is_not_called_stalled()
	{
		Harness harness = new();
		TaskCompletionSource done = new();
		int started = 0;

		// By the clock the limit has passed. At the very moment the watch looks at it the transfer ends: the transfer won.
		harness.Time.Advance(Limit);
		harness.OnActivityRead = () => EndTransferNow(done, () => Volatile.Read(ref started) is 1);

		Task run = harness.RunAsync(_ =>
		{
			Volatile.Write(ref started, 1);

			return done.Task;
		});

		await run;

		Assert.IsEmpty(harness.Abandoned);
		Assert.AreEqual(0, harness.Time.PendingTimers);
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task A_transfer_that_ends_while_the_watch_reads_the_clock_after_a_cancel_is_not_given_up()
	{
		Harness harness = new();
		using CancellationTokenSource cancel = new();
		TaskCompletionSource done = new();
		int started = 0;

		Task run = harness.RunAsync(
			_ =>
			{
				Volatile.Write(ref started, 1);

				return done.Task;
			},
			cancel.Token);

		await harness.Time.WaitForPendingTimersAsync(1, TestContext.CancellationToken);

		// The next reading is the first one after the cancel. During it the grace period runs out and the transfer ends.
		harness.OnActivityRead = () =>
		{
			harness.Time.Advance(Grace);
			EndTransferNow(done, () => Volatile.Read(ref started) is 1);
		};

		await cancel.CancelAsync();
		await run;

		Assert.IsEmpty(harness.Abandoned);
		Assert.AreEqual(0, harness.Time.PendingTimers);
	}

	/// <summary>Lets the transfer end and waits until the watch can see that it has: its task completes on the pool, right after the transfer's own.</summary>
	private static void EndTransferNow(TaskCompletionSource done, Func<bool> started)
	{
		Assert.IsTrue(SpinWait.SpinUntil(started, TimeSpan.FromSeconds(10)), "the transfer did not start");
		done.SetResult();
		Thread.Sleep(200);
	}

	private sealed class Harness
	{
		private readonly TimeSpan _limit;
		private long _activity;

		public Harness(TimeSpan? limit = null)
		{
			_limit = limit ?? Limit;
			_activity = Time.GetTimestamp();
		}

		public ManualTimeProvider Time { get; } = new();

		public List<TransferAbandonReason> Abandoned { get; } = [];

		/// <summary>Runs whenever the watch reads the last sign of life, which is when it decides: a test can make something happen exactly then.</summary>
		public Action? OnActivityRead { get; set; }

		/// <summary>Counts the moment as a sign of life of the transfer.</summary>
		public void Touch()
			=> Volatile.Write(ref _activity, Time.GetTimestamp());

		public Task RunAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken = default)
			=> RunAsync((stop, _) => work(stop), cancellationToken);

		public Task RunAsync(Func<CancellationToken, CancellationToken, Task> work, CancellationToken cancellationToken = default)
			=> TransferGuard.RunAsync(
				work,
				() =>
				{
					OnActivityRead?.Invoke();

					return Volatile.Read(ref _activity);
				},
				_limit,
				Grace,
				Abandoned.Add,
				Time,
				cancellationToken);
	}
}
