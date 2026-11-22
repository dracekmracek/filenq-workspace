// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Runtime.CompilerServices;

namespace FilenQ.Terminal.Tests;

[TestClass]
public sealed class BlockingCallGateTests
{
	private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

	/// <summary>How long a test watches for something that must not happen. The tests that pass wait this long for each such thing.</summary>
	private static readonly TimeSpan Absence = TimeSpan.FromMilliseconds(300);

	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_call_runs_on_a_pool_thread_and_the_caller_is_back_when_it_ends()
	{
		BlockingCallGate gate = new();
		using BlockingCallGate.Turn turn = await gate.EnterAsync(TestContext.CancellationToken);
		bool? onPool = null;

		await turn.RunAsync(() => onPool = Thread.CurrentThread.IsThreadPoolThread, TestContext.CancellationToken);

		Assert.IsTrue(onPool, "the call ran on a thread of the pool, and it had ended when the caller came back");
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task Calls_of_one_turn_follow_each_other()
	{
		BlockingCallGate gate = new();
		using BlockingCallGate.Turn turn = await gate.EnterAsync(TestContext.CancellationToken);
		List<int> order = [];

		await turn.RunAsync(() => order.Add(1), TestContext.CancellationToken);
		await turn.RunAsync(() => order.Add(2), TestContext.CancellationToken);

		CollectionAssert.AreEqual(new[] { 1, 2 }, order);
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task Callers_take_turns_and_the_next_one_waits_until_the_turn_is_given_back()
	{
		BlockingCallGate gate = new();
		BlockingCallGate.Turn first = await gate.EnterAsync(TestContext.CancellationToken);
		Task<BlockingCallGate.Turn> second = gate.EnterAsync(TestContext.CancellationToken).AsTask();

		await Assert.ThrowsAsync<TimeoutException>(() => second.WaitAsync(Absence));

		first.Dispose();

		using BlockingCallGate.Turn turn = await second.WaitAsync(Patience, TestContext.CancellationToken);
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_cancel_returns_the_caller_while_the_call_goes_on_and_the_next_caller_waits_for_the_call()
	{
		BlockingCallGate gate = new();
		using ManualResetEventSlim started = new();
		using ManualResetEventSlim release = new();
		using CancellationTokenSource cancel = new();

		BlockingCallGate.Turn first = await gate.EnterAsync(TestContext.CancellationToken);
		Task run = first.RunAsync(
			() =>
			{
				started.Set();
				_ = release.Wait(Patience);
			},
			cancel.Token);

		Assert.IsTrue(started.Wait(Patience), "the call is running");

		await cancel.CancelAsync();
		await Assert.ThrowsAsync<OperationCanceledException>(() => run.WaitAsync(Patience));

		Assert.IsFalse(release.IsSet, "the call itself was not interrupted");

		first.Dispose();

		Task<BlockingCallGate.Turn> second = gate.EnterAsync(TestContext.CancellationToken).AsTask();

		await Assert.ThrowsAsync<TimeoutException>(() => second.WaitAsync(Absence));

		release.Set();

		using BlockingCallGate.Turn turn = await second.WaitAsync(Patience, TestContext.CancellationToken);
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_call_that_fails_gives_its_failure_to_the_caller_and_the_gate_is_free_after_the_turn()
	{
		BlockingCallGate gate = new();
		BlockingCallGate.Turn turn = await gate.EnterAsync(TestContext.CancellationToken);

		InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(
			() => turn.RunAsync(() => throw new InvalidOperationException("the call failed"), TestContext.CancellationToken));

		Assert.AreEqual("the call failed", failure.Message);

		turn.Dispose();

		using BlockingCallGate.Turn next = await gate.EnterAsync(TestContext.CancellationToken).AsTask().WaitAsync(Patience, TestContext.CancellationToken);
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_call_that_was_left_behind_and_fails_later_opens_the_gate_and_its_failure_is_read()
	{
		BlockingCallGate gate = new();
		using ManualResetEventSlim release = new();
		List<string> unobserved = [];

		void Note(object? sender, UnobservedTaskExceptionEventArgs e)
		{
			lock (unobserved)
				unobserved.Add(e.Exception.InnerException?.Message ?? "?");
		}

		TaskScheduler.UnobservedTaskException += Note;

		try
		{
			await LeaveFailingCallBehindAsync(gate, release, TestContext.CancellationToken);

			Task<BlockingCallGate.Turn> next = gate.EnterAsync(TestContext.CancellationToken).AsTask();

			await Assert.ThrowsAsync<TimeoutException>(() => next.WaitAsync(Absence));

			release.Set();

			using BlockingCallGate.Turn turn = await next.WaitAsync(Patience, TestContext.CancellationToken);

			// A faulted task whose failure nobody read reports it when it is collected.
			for (int i = 0; i < 3; i++)
			{
				GC.Collect();
				GC.WaitForPendingFinalizers();
			}

			lock (unobserved)
				Assert.DoesNotContain("left behind and failed", unobserved, "the failure of the call that was left behind was read");
		}
		finally
		{
			TaskScheduler.UnobservedTaskException -= Note;
		}
	}

	/// <summary>In a method of its own, so that nothing of the left-behind call stays reachable from the test while it collects garbage.</summary>
	[MethodImpl(MethodImplOptions.NoInlining)]
	private static async Task LeaveFailingCallBehindAsync(BlockingCallGate gate, ManualResetEventSlim release, CancellationToken cancellationToken)
	{
		using ManualResetEventSlim started = new();
		using CancellationTokenSource cancel = new();

		BlockingCallGate.Turn turn = await gate.EnterAsync(cancellationToken);
		Task run = turn.RunAsync(
			() =>
			{
				started.Set();
				_ = release.Wait(Patience);

				throw new InvalidOperationException("left behind and failed");
			},
			cancel.Token);

		Assert.IsTrue(started.Wait(Patience, cancellationToken), "the call is running");

		await cancel.CancelAsync();
		await Assert.ThrowsAsync<OperationCanceledException>(() => run.WaitAsync(Patience));

		turn.Dispose();
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_cancel_while_waiting_for_the_gate_leaves_it_as_it_was()
	{
		BlockingCallGate gate = new();
		BlockingCallGate.Turn first = await gate.EnterAsync(TestContext.CancellationToken);
		using CancellationTokenSource cancel = new();
		Task<BlockingCallGate.Turn> waiting = gate.EnterAsync(cancel.Token).AsTask();

		await Assert.ThrowsAsync<TimeoutException>(() => waiting.WaitAsync(Absence));
		await cancel.CancelAsync();
		await Assert.ThrowsAsync<OperationCanceledException>(() => waiting.WaitAsync(Patience));

		first.Dispose();

		// The one that gave up took nothing with it, and the gate is still for one at a time.
		using BlockingCallGate.Turn next = await gate.EnterAsync(TestContext.CancellationToken).AsTask().WaitAsync(Patience, TestContext.CancellationToken);
		Task<BlockingCallGate.Turn> third = gate.EnterAsync(TestContext.CancellationToken).AsTask();

		await Assert.ThrowsAsync<TimeoutException>(() => third.WaitAsync(Absence));
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_call_whose_token_was_canceled_before_it_began_is_stopped_by_its_own_look_at_the_token()
	{
		BlockingCallGate gate = new();
		using ManualResetEventSlim looked = new();
		using CancellationTokenSource cancel = new();
		bool didIt = false;

		await cancel.CancelAsync();

		BlockingCallGate.Turn turn = await gate.EnterAsync(TestContext.CancellationToken);

		await Assert.ThrowsAsync<OperationCanceledException>(
			() => turn.RunAsync(
				() =>
				{
					try
					{
						cancel.Token.ThrowIfCancellationRequested();
						didIt = true;
					}
					finally
					{
						looked.Set();
					}
				},
				cancel.Token));

		Assert.IsTrue(looked.Wait(Patience), "the call began, and so owned what it was given");
		Assert.IsFalse(didIt, "and did nothing");

		turn.Dispose();

		// Whether the call had ended when the caller left or not, the gate opens as soon as it has.
		using BlockingCallGate.Turn next = await gate.EnterAsync(TestContext.CancellationToken).AsTask().WaitAsync(Patience, TestContext.CancellationToken);
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_turn_that_left_a_call_behind_refuses_another()
	{
		BlockingCallGate gate = new();
		using ManualResetEventSlim started = new();
		using ManualResetEventSlim release = new();
		using CancellationTokenSource cancel = new();

		BlockingCallGate.Turn turn = await gate.EnterAsync(TestContext.CancellationToken);
		Task run = turn.RunAsync(
			() =>
			{
				started.Set();
				_ = release.Wait(Patience);
			},
			cancel.Token);

		Assert.IsTrue(started.Wait(Patience));

		await cancel.CancelAsync();
		await Assert.ThrowsAsync<OperationCanceledException>(() => run.WaitAsync(Patience));
		await Assert.ThrowsAsync<InvalidOperationException>(() => turn.RunAsync(static () => { }, TestContext.CancellationToken));

		release.Set();
		turn.Dispose();
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_call_that_fails_with_a_cancellation_of_its_own_is_a_failure_and_not_a_call_left_behind()
	{
		BlockingCallGate gate = new();
		using BlockingCallGate.Turn turn = await gate.EnterAsync(TestContext.CancellationToken);
		using CancellationTokenSource own = new();

		await own.CancelAsync();

		// The caller did not cancel: the call ended, with the exception that it chose, so nothing is left behind and the turn goes on.
		await Assert.ThrowsAsync<OperationCanceledException>(() => turn.RunAsync(() => own.Token.ThrowIfCancellationRequested(), CancellationToken.None));

		bool ran = false;

		await turn.RunAsync(() => ran = true, TestContext.CancellationToken);

		Assert.IsTrue(ran);
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task Giving_a_turn_back_twice_opens_the_gate_once()
	{
		BlockingCallGate gate = new();
		BlockingCallGate.Turn first = await gate.EnterAsync(TestContext.CancellationToken);

		first.Dispose();
		first.Dispose();

		using BlockingCallGate.Turn second = await gate.EnterAsync(TestContext.CancellationToken).AsTask().WaitAsync(Patience, TestContext.CancellationToken);
		Task<BlockingCallGate.Turn> third = gate.EnterAsync(TestContext.CancellationToken).AsTask();

		await Assert.ThrowsAsync<TimeoutException>(() => third.WaitAsync(Absence));
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_call_that_is_not_given_is_refused_and_leaves_the_turn_as_it_was()
	{
		BlockingCallGate gate = new();
		using BlockingCallGate.Turn turn = await gate.EnterAsync(TestContext.CancellationToken);

		ArgumentNullException refused = await Assert.ThrowsAsync<ArgumentNullException>(() => turn.RunAsync(null!, TestContext.CancellationToken));

		Assert.AreEqual("work", refused.ParamName, "the gate refuses it by its own check (the pool would refuse it too, naming another parameter)");

		bool ran = false;

		await turn.RunAsync(() => ran = true, TestContext.CancellationToken);

		Assert.IsTrue(ran);
	}
}
