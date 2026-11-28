// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Concurrent;
using FilenQ.NetworkTools.Workbench;

namespace FilenQ.NetworkTools.Tests;

/// <summary>The state that a window keeps for one tool: one run at a time, a run that is stopped, and a run that ends late.</summary>
[TestClass]
public sealed class ToolSlotTests
{
	private static ToolReport Report(string headline = "done")
		=> new(NetworkTool.Tcp, ReportSeverity.Good, headline, []);

	private static TaskCompletionSource<ToolReport> Gate()
		=> new(TaskCreationOptions.RunContinuationsAsynchronously);

	[TestMethod]
	public void A_new_slot_is_idle_and_shows_nothing()
	{
		using ToolSlot slot = new(NetworkTool.Dns);

		Assert.AreEqual(NetworkTool.Dns, slot.Tool);
		Assert.IsFalse(slot.IsRunning);
		Assert.IsNull(slot.Report);
		Assert.IsNull(slot.Problem);
		Assert.AreEqual(0L, slot.Revision);
	}

	[TestMethod]
	public async Task A_run_that_ends_leaves_its_report_and_changes_the_state_twice()
	{
		using ToolSlot slot = new(NetworkTool.Tcp);
		List<(bool Running, bool HasReport)> seen = [];
		ToolReport report = Report();

		slot.Changed += (_, _) => seen.Add((slot.IsRunning, slot.Report is not null));

		bool started = await slot.RunAsync(_ => Task.FromResult(report));

		Assert.IsTrue(started);
		Assert.IsFalse(slot.IsRunning);
		Assert.AreSame(report, slot.Report);
		Assert.IsNull(slot.Problem);
		Assert.AreEqual(2L, slot.Revision);
		CollectionAssert.AreEqual(new[] { (true, false), (false, true) }, seen);
	}

	[TestMethod]
	public async Task While_a_run_is_under_way_the_slot_is_busy_and_shows_neither_report_nor_problem()
	{
		using ToolSlot slot = new(NetworkTool.Tcp);
		TaskCompletionSource<ToolReport> gate = Gate();

		slot.SetProblem("old problem");

		Task<bool> running = slot.RunAsync(_ => gate.Task);

		Assert.IsTrue(slot.IsRunning);
		Assert.IsNull(slot.Report);
		Assert.IsNull(slot.Problem);

		gate.SetResult(Report());

		Assert.IsTrue(await running);
	}

	[TestMethod]
	public async Task A_second_run_is_refused_while_one_is_under_way_and_does_not_start_its_work()
	{
		using ToolSlot slot = new(NetworkTool.Tcp);
		TaskCompletionSource<ToolReport> gate = Gate();
		int started = 0;

		Task<bool> first = slot.RunAsync(_ => gate.Task);
		bool second = await slot.RunAsync(_ =>
		{
			started++;

			return Task.FromResult(Report("second"));
		});

		Assert.IsFalse(second);
		Assert.AreEqual(0, started);
		Assert.IsTrue(slot.IsRunning);

		gate.SetResult(Report("first"));

		Assert.IsTrue(await first);
		Assert.AreEqual("first", slot.Report!.Headline);
	}

	[TestMethod]
	public async Task A_run_may_start_again_after_the_last_one_ended()
	{
		using ToolSlot slot = new(NetworkTool.Tcp);

		Assert.IsTrue(await slot.RunAsync(_ => Task.FromResult(Report("one"))));
		Assert.IsTrue(await slot.RunAsync(_ => Task.FromResult(Report("two"))));

		Assert.AreEqual("two", slot.Report!.Headline);
		Assert.AreEqual(4L, slot.Revision);
	}

	[TestMethod]
	public async Task A_new_run_clears_the_report_and_the_problem_of_the_one_before()
	{
		using ToolSlot slot = new(NetworkTool.Tcp);
		TaskCompletionSource<ToolReport> gate = Gate();

		Assert.IsTrue(await slot.RunAsync(_ => Task.FromResult(Report("old"))));

		Task<bool> running = slot.RunAsync(_ => gate.Task);

		Assert.IsNull(slot.Report);
		Assert.IsNull(slot.Problem);

		gate.SetResult(Report("new"));
		_ = await running;
	}

	[TestMethod]
	public async Task A_run_that_throws_is_a_problem_with_the_type_and_the_message_and_not_an_exception_for_the_window()
	{
		using ToolSlot slot = new(NetworkTool.Tcp);

		bool started = await slot.RunAsync(_ => throw new InvalidOperationException("the socket broke"));

		Assert.IsTrue(started);
		Assert.IsFalse(slot.IsRunning);
		Assert.IsNull(slot.Report);
		Assert.AreEqual("The check failed: InvalidOperationException - the socket broke", slot.Problem);
	}

	[TestMethod]
	public async Task A_run_that_throws_after_it_awaited_is_a_problem_as_well()
	{
		using ToolSlot slot = new(NetworkTool.Tcp);

		_ = await slot.RunAsync(async _ =>
		{
			await Task.Yield();

			throw new FormatException("late");
		});

		Assert.AreEqual("The check failed: FormatException - late", slot.Problem);
	}

	[TestMethod]
	public async Task A_message_with_line_breaks_and_escape_characters_is_made_safe_before_it_is_shown()
	{
		using ToolSlot slot = new(NetworkTool.Tcp);

		_ = await slot.RunAsync(_ => throw new InvalidOperationException("first\nsecond\u001b[31m"));

		string? problem = slot.Problem;

		Assert.IsNotNull(problem);
		Assert.IsFalse(problem.Any(static c => char.IsControl(c)));
		Assert.Contains("first?second?[31m", problem);
	}

	[TestMethod]
	public async Task A_very_long_message_is_cut()
	{
		using ToolSlot slot = new(NetworkTool.Tcp);

		_ = await slot.RunAsync(_ => throw new InvalidOperationException(new string('x', 5000)));

		Assert.AreEqual("The check failed: ".Length + 300, slot.Problem!.Length);
		Assert.EndsWith("\u2026", slot.Problem);
	}

	[TestMethod]
	public async Task An_exception_without_a_message_is_named_by_its_type_alone()
	{
		using ToolSlot slot = new(NetworkTool.Tcp);

		_ = await slot.RunAsync(_ => throw new InvalidOperationException(string.Empty));

		Assert.AreEqual("The check failed: InvalidOperationException", slot.Problem);
	}

	[TestMethod]
	public async Task A_run_that_ends_by_cancellation_on_its_own_says_that_the_check_was_stopped()
	{
		using ToolSlot slot = new(NetworkTool.Tcp);

		_ = await slot.RunAsync(_ => throw new OperationCanceledException());

		Assert.IsFalse(slot.IsRunning);
		Assert.IsNull(slot.Report);
		Assert.AreEqual("The check was stopped.", slot.Problem);
	}

	[TestMethod]
	public async Task A_run_that_makes_no_report_says_so()
	{
		using ToolSlot slot = new(NetworkTool.Tcp);

		_ = await slot.RunAsync(_ => Task.FromResult<ToolReport>(null!));

		Assert.IsNull(slot.Report);
		Assert.AreEqual("The check ended without a report.", slot.Problem);
	}

	[TestMethod]
	public async Task Stopping_a_run_frees_the_slot_at_once_cancels_its_token_and_says_that_the_check_was_stopped()
	{
		using ToolSlot slot = new(NetworkTool.Tcp);
		TaskCompletionSource<ToolReport> gate = Gate();
		CancellationToken token = default;
		int changes = 0;

		slot.Changed += (_, _) => changes++;

		Task<bool> running = slot.RunAsync(seen =>
		{
			token = seen;

			return gate.Task;
		});

		slot.Cancel();

		Assert.IsFalse(slot.IsRunning);
		Assert.IsNull(slot.Report);
		Assert.AreEqual("The check was stopped.", slot.Problem);
		Assert.IsTrue(token.IsCancellationRequested);
		Assert.AreEqual(2, changes);
		Assert.AreEqual(2L, slot.Revision);

		gate.SetCanceled(token);

		Assert.IsTrue(await running);
	}

	[TestMethod]
	public async Task A_run_that_was_stopped_changes_nothing_when_it_ends_even_with_a_report()
	{
		using ToolSlot slot = new(NetworkTool.Tcp);
		TaskCompletionSource<ToolReport> gate = Gate();
		int changes = 0;

		Task<bool> running = slot.RunAsync(_ => gate.Task);

		slot.Cancel();
		slot.Changed += (_, _) => changes++;
		gate.SetResult(Report("too late"));

		Assert.IsTrue(await running);
		Assert.IsNull(slot.Report);
		Assert.AreEqual("The check was stopped.", slot.Problem);
		Assert.AreEqual(0, changes);
		Assert.AreEqual(2L, slot.Revision);
	}

	[TestMethod]
	public async Task A_run_that_was_stopped_and_ends_by_failing_changes_nothing_either()
	{
		using ToolSlot slot = new(NetworkTool.Tcp);
		TaskCompletionSource<ToolReport> gate = Gate();

		Task<bool> running = slot.RunAsync(_ => gate.Task);

		slot.Cancel();
		gate.SetException(new InvalidOperationException("after the stop"));

		Assert.IsTrue(await running);
		Assert.AreEqual("The check was stopped.", slot.Problem);
	}

	[TestMethod]
	public async Task The_late_end_of_a_stopped_run_does_not_touch_the_run_that_followed_it()
	{
		using ToolSlot slot = new(NetworkTool.Tcp);
		TaskCompletionSource<ToolReport> first = Gate();
		TaskCompletionSource<ToolReport> second = Gate();

		Task<bool> firstRun = slot.RunAsync(_ => first.Task);

		slot.Cancel();

		Task<bool> secondRun = slot.RunAsync(_ => second.Task);

		first.SetResult(Report("first"));

		Assert.IsTrue(await firstRun);
		Assert.IsTrue(slot.IsRunning, "The second run is still under way.");
		Assert.IsNull(slot.Report);

		second.SetResult(Report("second"));

		Assert.IsTrue(await secondRun);
		Assert.IsFalse(slot.IsRunning);
		Assert.AreEqual("second", slot.Report!.Headline);
		Assert.IsNull(slot.Problem);
	}

	[TestMethod]
	public void Stopping_when_nothing_runs_changes_nothing()
	{
		using ToolSlot slot = new(NetworkTool.Tcp);
		int changes = 0;

		slot.Changed += (_, _) => changes++;
		slot.Cancel();

		Assert.AreEqual(0, changes);
		Assert.AreEqual(0L, slot.Revision);
		Assert.IsNull(slot.Problem);
	}

	[TestMethod]
	public async Task A_problem_with_the_form_replaces_the_last_report_and_is_replaced_by_the_next_run()
	{
		using ToolSlot slot = new(NetworkTool.Tcp);
		int changes = 0;

		slot.Changed += (_, _) => changes++;

		_ = await slot.RunAsync(_ => Task.FromResult(Report()));
		slot.SetProblem("Add the port.");

		Assert.IsNull(slot.Report);
		Assert.AreEqual("Add the port.", slot.Problem);
		Assert.AreEqual(3, changes);
		Assert.AreEqual(3L, slot.Revision);

		_ = await slot.RunAsync(_ => Task.FromResult(Report("again")));

		Assert.IsNull(slot.Problem);
		Assert.AreEqual("again", slot.Report!.Headline);
	}

	[TestMethod]
	public async Task A_problem_with_the_form_is_not_shown_while_a_run_is_under_way()
	{
		using ToolSlot slot = new(NetworkTool.Tcp);
		TaskCompletionSource<ToolReport> gate = Gate();
		int changes = 0;

		Task<bool> running = slot.RunAsync(_ => gate.Task);

		slot.Changed += (_, _) => changes++;
		slot.SetProblem("ignored");

		Assert.IsNull(slot.Problem);
		Assert.AreEqual(0, changes);

		gate.SetResult(Report());
		_ = await running;
	}

	[TestMethod]
	public void A_problem_without_words_is_refused()
	{
		using ToolSlot slot = new(NetworkTool.Tcp);

		Assert.ThrowsExactly<ArgumentNullException>(() => slot.SetProblem(null!));
		Assert.ThrowsExactly<ArgumentException>(() => slot.SetProblem(string.Empty));
	}

	[TestMethod]
	public async Task A_missing_run_is_refused()
	{
		using ToolSlot slot = new(NetworkTool.Tcp);

		await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => slot.RunAsync(null!));
		Assert.IsFalse(slot.IsRunning);
	}

	[TestMethod]
	public async Task Disposing_the_slot_stops_the_run_and_refuses_new_ones()
	{
		ToolSlot slot = new(NetworkTool.Tcp);
		TaskCompletionSource<ToolReport> gate = Gate();
		CancellationToken token = default;

		Task<bool> running = slot.RunAsync(seen =>
		{
			token = seen;

			return gate.Task;
		});

		slot.Dispose();

		Assert.IsTrue(token.IsCancellationRequested);
		Assert.IsFalse(slot.IsRunning);
		Assert.IsFalse(await slot.RunAsync(_ => Task.FromResult(Report())));

		gate.SetResult(Report("late"));

		Assert.IsTrue(await running);
		Assert.IsNull(slot.Report, "A run that ends after the slot was disposed shows nothing.");
	}

	[TestMethod]
	public void A_disposed_slot_ignores_problems_and_may_be_disposed_again()
	{
		ToolSlot slot = new(NetworkTool.Tcp);

		slot.Dispose();
		slot.SetProblem("ignored");
		slot.Cancel();
		slot.Dispose();

		Assert.IsNull(slot.Problem);
		Assert.AreEqual(0L, slot.Revision);
	}

	[TestMethod]
	public async Task A_slot_that_is_disposed_when_idle_runs_nothing()
	{
		ToolSlot slot = new(NetworkTool.Tcp);
		int started = 0;

		slot.Dispose();

		Assert.IsFalse(await slot.RunAsync(_ =>
		{
			started++;

			return Task.FromResult(Report());
		}));
		Assert.AreEqual(0, started);
	}

	[TestMethod]
	public async Task The_end_of_a_run_is_reported_on_the_thread_of_the_window_whichever_thread_the_work_ended_on()
	{
		using SingleThreadContext window = new();
		using ToolSlot slot = new(NetworkTool.Tcp);
		List<int> threads = [];
		TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);

		slot.Changed += (_, _) => threads.Add(Environment.CurrentManagedThreadId);

		window.Post(
			async _ =>
			{
#pragma warning disable CA1031 // The thread of the window must not end on an exception: the test is told instead.
				try
				{
					_ = await slot.RunAsync(async token =>
					{
						// The work goes on in the pool after this wait, as the work of a check does after a socket call.
						await Task.Delay(20, token).ConfigureAwait(false);

						return Report();
					});

					finished.SetResult();
				}
				catch (Exception ex)
				{
					finished.SetException(ex);
				}
#pragma warning restore CA1031
			},
			null);

		await finished.Task.WaitAsync(TimeSpan.FromSeconds(30));

		CollectionAssert.AreEqual(new[] { window.ThreadId, window.ThreadId }, threads);
	}

	/// <summary>A context with one thread, like the thread of a window: what is posted to it runs there, one after another.</summary>
	private sealed class SingleThreadContext : SynchronizationContext, IDisposable
	{
		private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = [];
		private readonly Thread _thread;

		public SingleThreadContext()
		{
			_thread = new Thread(Loop) { IsBackground = true, Name = "the thread of a test window" };
			_thread.Start();
		}

		public int ThreadId => _thread.ManagedThreadId;

		public override void Post(SendOrPostCallback d, object? state)
			=> _queue.Add((d, state));

		public void Dispose()
		{
			_queue.CompleteAdding();
			_thread.Join();
			_queue.Dispose();
		}

		private void Loop()
		{
			SetSynchronizationContext(this);

			foreach ((SendOrPostCallback callback, object? state) in _queue.GetConsumingEnumerable())
				callback(state);
		}
	}
}
