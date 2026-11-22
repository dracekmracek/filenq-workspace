// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using FilenQ.Terminal.Bridge;
using static FilenQ.Terminal.Tests.TerminalTestHelpers;

namespace FilenQ.Terminal.Tests.Bridge;

/// <summary>
/// How a host starts, ends and is stopped: a page that is never ready or speaks another protocol, a page that cannot be reached, a window that does not
/// answer, a host that is disposed in the middle of everything, and what has to be true afterwards (nothing left running, every array cleared and back).
/// </summary>
[TestClass]
public sealed class TerminalHostLifecycleTests
{
	private static readonly TimeSpan Absence = TimeSpan.FromMilliseconds(300);

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_page_that_is_never_ready_ends_the_host_after_the_time_that_it_was_given_and_nothing_is_sent()
	{
		await using HostHarness harness = new(Token, readyTimeout: TimeSpan.FromMilliseconds(200));

		harness.Session.Print("output that has nowhere to go");

		TerminalHostEnd end = await harness.Start().WaitAsync(Patience, Token);

		Assert.AreEqual(new TerminalHostEnd(TerminalHostEndReason.PageNotReady), end);
		Assert.AreEqual(0, harness.Surface.Messages.Count);
		Assert.IsTrue(harness.LogMentions("did not become ready"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_page_that_is_ready_too_late_is_not_believed()
	{
		await using HostHarness harness = new(Token, readyTimeout: TimeSpan.FromMilliseconds(150));

		_ = await harness.Start().WaitAsync(Patience, Token);

		harness.Receive(Page.Ready());
		harness.Receive(Page.Input("late"));

		await Task.Delay(Absence, Token);

		Assert.AreEqual(0, harness.Session.WritesStarted);
		Assert.AreEqual(0, harness.Surface.Messages.Count);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	[DataRow(0)]
	[DataRow(2)]
	[DataRow(1000)]
	public async Task A_page_that_speaks_another_version_ends_the_host_and_is_sent_nothing(int version)
	{
		await using HostHarness harness = new(Token);

		harness.Session.Print("output that must not be sent to a page that cannot read it");

		Task<TerminalHostEnd> run = harness.Start();

		harness.Receive(Page.Ready(version: version));
		harness.Receive(Page.Input("typed"));
		harness.Receive(Page.Size(100, 30));

		TerminalHostEnd end = await run.WaitAsync(Patience, Token);

		Assert.AreEqual(new TerminalHostEnd(TerminalHostEndReason.PageVersionNotSupported), end);
		Assert.AreEqual(0, harness.Surface.Messages.Count);
		Assert.AreEqual(0, harness.Session.WritesStarted);
		Assert.AreEqual(0, harness.Session.Resizes.Count);
		Assert.IsTrue(harness.LogMentions($"speaks protocol version {version}"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_page_that_cannot_be_reached_ends_the_host_and_is_logged_by_the_type_of_the_error_alone()
	{
		await using HostHarness harness = new(Token);

		harness.Surface.OnPost = static (_, _) => throw new IOException("SURFACE-SECRET-MESSAGE");
		harness.Session.Print("something to send");

		TerminalHostEnd end = await harness.StartReady().WaitAsync(Patience, Token);

		Assert.AreEqual(new TerminalHostEnd(TerminalHostEndReason.SurfaceFailed), end);
		Assert.IsTrue(harness.LogMentions(nameof(IOException)));
		Assert.IsFalse(harness.LogMentions("SURFACE-SECRET-MESSAGE"));
		Assert.IsFalse(harness.Session.IsDisposed, "the session is not the host's to dispose");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_page_that_is_lost_before_it_hears_the_end_ends_the_host_with_the_same_reason()
	{
		await using HostHarness harness = new(Token);

		harness.Surface.OnPost = static (message, _) => message.Contains("\"end\"", StringComparison.Ordinal) ? throw new InvalidOperationException("gone") : ValueTask.CompletedTask;
		harness.Session.Print("x");
		harness.Session.End(new TerminalEnd(TerminalEndReason.Closed));
		harness.AutoAcknowledge();

		TerminalHostEnd end = await harness.StartReady().WaitAsync(Patience, Token);

		Assert.AreEqual(TerminalHostEndReason.SurfaceFailed, end.Reason);
		Assert.AreEqual("x", harness.Surface.Text);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_post_that_is_in_progress_when_the_host_is_disposed_is_canceled_and_is_no_failure_of_the_page()
	{
		await using HostHarness harness = new(Token);
		TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);

		harness.Surface.OnPost = async (_, cancellationToken) =>
		{
			entered.SetResult();

			await Task.Delay(Timeout.Infinite, cancellationToken);
		};
		harness.Session.Print("x");

		Task<TerminalHostEnd> run = harness.StartReady();

		await entered.Task.WaitAsync(Patience, Token);
		await harness.Host.DisposeAsync();

		Assert.AreEqual(new TerminalHostEnd(TerminalHostEndReason.Disposed), await run.WaitAsync(Patience, Token));
		Assert.IsFalse(harness.LogMentions("could not be reached"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_surface_that_throws_something_else_while_the_host_is_stopping_is_still_no_failure_of_the_page()
	{
		await using HostHarness harness = new(Token);
		TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

		harness.Surface.OnPost = async (_, _) =>
		{
			entered.SetResult();

			await release.Task;

			throw new ObjectDisposedException("page");
		};
		harness.Session.Print("x");

		Task<TerminalHostEnd> run = harness.StartReady();

		await entered.Task.WaitAsync(Patience, Token);

		Task dispose = harness.Host.DisposeAsync().AsTask();

		await Task.Delay(Absence, Token);

		release.SetResult();

		await dispose.WaitAsync(Patience, Token);

		Assert.AreEqual(TerminalHostEndReason.Disposed, (await run.WaitAsync(Patience, Token)).Reason);
		Assert.IsFalse(harness.LogMentions("could not be reached"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Disposing_the_host_ends_the_run_and_leaves_the_session_alone()
	{
		await using HostHarness harness = new(Token);

		Task<TerminalHostEnd> run = harness.StartReady();

		harness.Session.Print("x");

		await WaitUntilAsync(() => harness.Surface.Text == "x", Patience, "the output", Token);
		await harness.Host.DisposeAsync();

		Assert.AreEqual(new TerminalHostEnd(TerminalHostEndReason.Disposed), await run.WaitAsync(Patience, Token));
		Assert.IsFalse(harness.Session.IsDisposed);
		Assert.AreEqual(0, harness.Surface.Ends.Count, "the page was not told that the session ended, because it did not");
		Assert.AreEqual(0, harness.Pool.Outstanding);
		harness.Pool.AssertNothingWentWrong();
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Disposing_twice_is_fine_and_a_message_after_it_is_ignored()
	{
		await using HostHarness harness = new(Token);

		_ = harness.StartReady();

		await harness.Host.DisposeAsync();
		await harness.Host.DisposeAsync();

		harness.Receive(Page.Input("too late"));
		harness.Receive(Page.Size(100, 30));
		harness.Receive(Page.Link("https://example.org/"));
		harness.Host.ReceiveFromPage("garbage");

		await Task.Delay(Absence, Token);

		Assert.AreEqual(0, harness.Session.WritesStarted);
		Assert.AreEqual(0, harness.Session.Resizes.Count);
		Assert.AreEqual(0, harness.Ui.OpenCalls);
		Assert.AreEqual(0, harness.Pool.Outstanding, "what came after the dispose was not even copied");
		Assert.AreEqual(0, TimesLogged(harness, "was refused"), "and what was not a message was not even looked at");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_host_that_was_never_started_can_be_disposed_and_lets_go_of_what_it_was_given()
	{
		HostHarness harness = new(Token);

		harness.Receive(Page.Ready());
		harness.Receive(Page.Input("typed before the start"));

		Assert.AreEqual(1, harness.Pool.Outstanding, "the typed text waits in an array");

		await harness.Host.DisposeAsync();

		Assert.AreEqual(0, harness.Pool.Outstanding, "and goes back cleared");
		Assert.AreEqual(0, harness.Host.QueuedInputBytes);
		harness.Pool.AssertNothingWentWrong();

		await harness.DisposeAsync();
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_host_runs_once_and_not_after_it_was_disposed()
	{
		await using HostHarness harness = new(Token);

		_ = harness.Start();

		_ = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => harness.Host.RunAsync(Token));

		await harness.Host.DisposeAsync();

		_ = await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => harness.Host.RunAsync(Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Canceling_the_token_stops_everything_and_comes_back_as_a_cancellation_and_not_as_an_end()
	{
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
		await using HostHarness harness = new(cancel.Token);

		Task<TerminalHostEnd> run = harness.StartReady();

		harness.Session.Print("x");

		await WaitUntilAsync(() => harness.Surface.Text == "x", Patience, "the output", Token);
		await cancel.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => run);

		Assert.IsFalse(harness.Session.IsDisposed);

		harness.Receive(Page.Input("after the cancel"));

		await Task.Delay(Absence, Token);

		Assert.AreEqual(0, harness.Session.WritesStarted);
		Assert.AreEqual(0, harness.Pool.Outstanding);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Canceling_while_the_page_is_not_ready_yet_comes_back_as_a_cancellation_too()
	{
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
		await using HostHarness harness = new(cancel.Token);

		Task<TerminalHostEnd> run = harness.Start();

		await cancel.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => run);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_window_that_never_answers_does_not_hold_back_the_disposal_for_longer_than_the_time_it_is_given()
	{
		await using HostHarness harness = new(Token, disposeTimeout: TimeSpan.FromMilliseconds(400));
		TaskCompletionSource never = new(TaskCreationOptions.RunContinuationsAsynchronously);

		harness.Ui.OnOpenLink = (_, _) => new ValueTask(never.Task);

		Task<TerminalHostEnd> run = harness.StartReady();

		harness.Receive(Page.Link("https://example.org/"));

		await WaitUntilAsync(() => harness.Ui.OpenCalls == 1, Patience, "the link that is never dealt with", Token);

		Stopwatch clock = Stopwatch.StartNew();

		await harness.Host.DisposeAsync();

		Assert.IsLessThan(10_000, clock.ElapsedMilliseconds, "disposing is bounded by the dispose timeout, not by the window");

		TerminalHostEnd end = await run.WaitAsync(Patience, Token);

		Assert.AreEqual(TerminalHostEndReason.Disposed, end.Reason);
		Assert.IsTrue(harness.LogMentions("takes long"));

		never.SetResult();
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_that_does_not_stop_reading_when_asked_does_not_hold_back_the_disposal_and_a_second_disposal_does_not_wait_again()
	{
		await using HostHarness harness = new(Token, disposeTimeout: TimeSpan.FromMilliseconds(500));
		TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

		harness.Session.OnRead = _ => new ValueTask(release.Task);

		Task<TerminalHostEnd> run = harness.StartReady();

		try
		{
			await WaitUntilAsync(() => harness.Session.ReadsStarted == 1, Patience, "the read that does not look at its token", Token);
			await harness.Host.DisposeAsync();

			Assert.AreEqual(1, TimesLogged(harness, "takes long"), "the disposal gave up waiting, and said so");
			Assert.IsFalse(run.IsCompleted, "the read goes on");

			Stopwatch clock = Stopwatch.StartNew();

			await harness.Host.DisposeAsync();

			Assert.IsLessThan(250, clock.ElapsedMilliseconds, "a second disposal has nothing to wait for");
			Assert.AreEqual(1, TimesLogged(harness, "takes long"), "and nothing to say");
		}
		finally
		{
			release.SetResult();
		}

		Assert.AreEqual(TerminalHostEndReason.Disposed, (await run.WaitAsync(Patience, Token)).Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task What_the_page_says_after_a_disposal_that_gave_up_waiting_is_not_heard()
	{
		await using HostHarness harness = new(Token, disposeTimeout: TimeSpan.FromMilliseconds(300));
		TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

		harness.Session.OnRead = _ => new ValueTask(release.Task);

		Task<TerminalHostEnd> run = harness.StartReady();

		try
		{
			await WaitUntilAsync(() => harness.Session.ReadsStarted == 1, Patience, "the read that does not look at its token", Token);
			await harness.Host.DisposeAsync();

			// The run has not ended: only the disposal has said that the host is over.
			harness.Receive(Page.Title("said late"));
			harness.Receive(Page.Link("https://example.org/"));
			harness.Receive(Page.Input("typed late"));
			harness.Receive(Page.Paste("pasted\nlate"));

			await Task.Delay(Absence, Token);

			Assert.AreEqual(0, harness.Ui.Titles.Count);
			Assert.AreEqual(0, harness.Ui.OpenCalls);
			Assert.AreEqual(0, harness.Ui.ConfirmCalls);
			Assert.AreEqual(0, harness.Session.WritesStarted);
			Assert.AreEqual(1, harness.Pool.Outstanding, "nothing but the buffer of the read that has not ended is held");
			Assert.IsFalse(harness.LogMentions(nameof(ProtocolViolation.TooManyRequests)));
		}
		finally
		{
			release.SetResult();
		}

		_ = await run.WaitAsync(Patience, Token);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task When_the_token_is_canceled_and_the_host_is_disposed_together_the_run_is_the_cancellation_that_the_caller_asked_for()
	{
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
		await using HostHarness harness = new(cancel.Token, disposeTimeout: TimeSpan.FromSeconds(5));
		TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

		harness.Session.OnRead = _ => new ValueTask(release.Task);

		Task<TerminalHostEnd> run = harness.StartReady();
		ValueTask disposal = default;

		try
		{
			await WaitUntilAsync(() => harness.Session.ReadsStarted == 1, Patience, "the read that does not look at its token", Token);
			await cancel.CancelAsync();

			disposal = harness.Host.DisposeAsync();
		}
		finally
		{
			// The read ends only now, with the token of the caller and the end of the host both asked for.
			release.SetResult();
		}

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => run);

		await disposal;
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_canceled_run_clears_what_waits_to_be_typed_and_says_so_when_the_program_does_not_take_its_input()
	{
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
		await using HostHarness harness = new(cancel.Token, disposeTimeout: TimeSpan.FromMilliseconds(400));
		TaskCompletionSource stuck = new(TaskCreationOptions.RunContinuationsAsynchronously);

		harness.Session.OnWrite = (_, _) => new ValueTask(stuck.Task);

		Task<TerminalHostEnd> run = harness.StartReady();

		try
		{
			harness.Receive(Page.Input("one"));

			await WaitUntilAsync(() => harness.Session.WritesStarted == 1, Patience, "the write that does not end", Token);

			harness.Receive(Page.Input("two"));
			harness.Receive(Page.Input("three"));

			Assert.AreEqual(3 + 3 + 5, harness.Host.QueuedInputBytes, "the text that is being written and the two that wait");

			await cancel.CancelAsync();

			_ = await Assert.ThrowsAsync<OperationCanceledException>(() => run);

			Assert.AreEqual(1, TimesLogged(harness, "takes long"), "the run gave up waiting for the write, and said so");
			Assert.AreEqual(3, harness.Host.QueuedInputBytes, "what waited is cleared, and only what the program holds is left");
			Assert.AreEqual(1, harness.Pool.Outstanding);
		}
		finally
		{
			stuck.SetResult();
		}

		await WaitUntilAsync(() => harness.Host.QueuedInputBytes == 0 && harness.Pool.Outstanding == 0, Patience, "the write that ended", Token);
		harness.Pool.AssertNothingWentWrong();
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_paste_that_the_person_confirms_after_the_run_gave_up_waiting_for_a_window_that_does_not_answer_is_not_kept()
	{
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
		await using HostHarness harness = new(cancel.Token, disposeTimeout: TimeSpan.FromMilliseconds(400));
		TaskCompletionSource stuck = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource<bool> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

		// Neither the write nor the question looks at its token, so the loops do not end with the run, and the run gives up waiting for them.
		harness.Session.OnWrite = (_, _) => new ValueTask(stuck.Task);
		harness.Ui.OnConfirmPaste = (_, _) => new ValueTask<bool>(answer.Task);

		Task<TerminalHostEnd> run = harness.StartReady();

		try
		{
			harness.Receive(Page.Input("one"));

			await WaitUntilAsync(() => harness.Session.WritesStarted == 1, Patience, "the write that does not end", Token);

			harness.Receive(Page.Paste("two\nlines"));

			await WaitUntilAsync(() => harness.Ui.ConfirmCalls == 1, Patience, "the question that is not answered", Token);

			await cancel.CancelAsync();

			_ = await Assert.ThrowsAsync<OperationCanceledException>(() => run);

			Assert.AreEqual(1, TimesLogged(harness, "takes long"), "the run gave up waiting for the loops, and said so");
			Assert.AreEqual(3, harness.Host.QueuedInputBytes, "only what the program holds is left");

			answer.SetResult(true);

			await Task.Delay(Absence, Token);

			Assert.AreEqual(3, harness.Host.QueuedInputBytes, "what was confirmed after the end is not kept, and nobody will ever send or clear it");
		}
		finally
		{
			stuck.SetResult();
		}

		await WaitUntilAsync(() => harness.Host.QueuedInputBytes == 0 && harness.Pool.Outstanding == 0, Patience, "the write that ended", Token);
		harness.Pool.AssertNothingWentWrong();
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Input_that_waits_for_a_program_that_does_not_read_is_dropped_cleared_and_returned_when_the_host_is_disposed()
	{
		await using HostHarness harness = new(Token);

		harness.Session.OnWrite = async (_, cancellationToken) => await Task.Delay(Timeout.Infinite, cancellationToken);

		Task<TerminalHostEnd> run = harness.StartReady();

		harness.Receive(Page.Input("one"));

		await WaitUntilAsync(() => harness.Session.WritesStarted == 1, Patience, "the write that waits", Token);

		harness.Receive(Page.Input("two"));
		harness.Receive(Page.Binary(1, 2));
		harness.Receive(Page.Paste("three"));

		Assert.IsGreaterThan(0L, harness.Host.QueuedInputBytes);

		await harness.Host.DisposeAsync();

		_ = await run.WaitAsync(Patience, Token);

		Assert.AreEqual(0, harness.Host.QueuedInputBytes);
		Assert.AreEqual(0, harness.Pool.Outstanding, "every array that carried typed text is back");
		harness.Pool.AssertNothingWentWrong();
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_message_after_the_session_has_ended_and_the_page_was_told_is_ignored()
	{
		await using HostHarness harness = new(Token);

		harness.Session.End(new TerminalEnd(TerminalEndReason.Closed));

		_ = await harness.StartReady().WaitAsync(Patience, Token);

		harness.Receive(Page.Input("typed into nothing"));
		harness.Receive(Page.Link("https://example.org/"));
		harness.Receive(Page.Title("said after the end"));

		await Task.Delay(Absence, Token);

		Assert.AreEqual(0, harness.Session.WritesStarted);
		Assert.AreEqual(0, harness.Ui.OpenCalls);
		Assert.AreEqual(0, harness.Ui.Titles.Count);
		Assert.AreEqual(0, harness.Pool.Outstanding);
		Assert.IsFalse(harness.LogMentions(nameof(ProtocolViolation.TooManyRequests)), "a link that has nobody to serve it is not a protocol violation of the page");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_that_fails_the_read_because_it_was_disposed_is_an_end_and_not_a_crash()
	{
		await using HostHarness harness = new(Token);

		harness.Session.ReadFailure = new ObjectDisposedException("session");
		harness.Session.End(new TerminalEnd(TerminalEndReason.Disposed));

		TerminalHostEnd end = await harness.StartReady().WaitAsync(Patience, Token);

		Assert.AreEqual(new TerminalHostEnd(TerminalHostEndReason.SessionEnded, new TerminalEnd(TerminalEndReason.Disposed)), end);
		Assert.AreEqual("disposed", harness.Surface.Ends.Single().Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_acknowledgement_of_what_was_never_sent_or_acknowledged_already_is_logged_and_changes_nothing()
	{
		await using HostHarness harness = new(Token, ackWindowChars: 1024);

		harness.Session.Print(new string('a', 300));

		_ = harness.StartReady();

		await WaitUntilAsync(() => harness.Host.CharsInFlight == 300, Patience, "the piece", Token);

		harness.Receive(Page.Ack(5));
		harness.Receive(Page.Ack(1));
		harness.Receive(Page.Ack(1));

		await WaitUntilAsync(() => harness.Host.CharsInFlight == 0, Patience, "the acknowledgement that counts", Token);

		Assert.AreEqual(2, harness.Logger.Messages.Count(static text => text.Contains(nameof(ProtocolViolation.UnknownAcknowledgement), StringComparison.Ordinal)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	[DataRow("")]
	[DataRow("null")]
	[DataRow("[]")]
	[DataRow("{}")]
	[DataRow("""{"t":"input"}""")]
	[DataRow("""{"t":"input","d":"REFUSED-SECRET","d":"again"}""")]
	[DataRow("""{"t":"input","d":"REFUSED-SECRET","x":1}""")]
	[DataRow("""{"t":"input","d":["REFUSED-SECRET"]}""")]
	[DataRow("""{"t":"input","d":"REFUSED-SECRET"} REFUSED-SECRET""")]
	[DataRow("""{"t":"exec","d":"REFUSED-SECRET"}""")]
	[DataRow("""{"t":"paste","d":"REFUSED-SECRET"}""")]
	[DataRow("""{"t":"size","cols":"80","rows":24}""")]
	[DataRow("""{"t":"input","d":"\ud800REFUSED-SECRET"}""")]
	public async Task A_message_that_does_not_fit_the_protocol_has_no_effect_at_all_and_is_logged_by_its_reason_alone(string message)
	{
		await using HostHarness harness = new(Token);

		_ = harness.StartReady();

		harness.Receive(message);

		await Task.Delay(100, Token);

		Assert.AreEqual(0, harness.Session.WritesStarted);
		Assert.AreEqual(0, harness.Session.Resizes.Count);
		Assert.AreEqual(0, harness.Ui.Titles.Count + harness.Ui.OpenCalls + harness.Ui.ConfirmCalls + harness.Ui.Problems.Count);
		Assert.AreEqual(0, harness.Host.QueuedInputBytes);
		Assert.AreEqual(1, harness.Logger.Messages.Count(static text => text.Contains("was refused", StringComparison.Ordinal)));
		Assert.IsFalse(harness.LogMentions("REFUSED-SECRET"));
	}

	private static int TimesLogged(HostHarness harness, string text)
		=> harness.Logger.Messages.Count(message => message.Contains(text, StringComparison.Ordinal));
}
