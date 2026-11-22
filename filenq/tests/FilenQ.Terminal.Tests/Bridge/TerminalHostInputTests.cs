// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.Terminal.Bridge;
using static FilenQ.Terminal.Tests.TerminalTestHelpers;

namespace FilenQ.Terminal.Tests.Bridge;

/// <summary>
/// The way in: what the person types, the keys that are no text, and the size of the window reach the program in order and exactly, after the page has said
/// that it is ready and not before, and the arrays that carried them (a typed password among them) are cleared whichever way they ended.
/// </summary>
[TestClass]
public sealed class TerminalHostInputTests
{
	private static readonly TimeSpan Absence = TimeSpan.FromMilliseconds(300);

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	private static bool AllZero(ReadOnlyMemory<byte> memory)
		=> memory.Span.IndexOfAnyExcept((byte)0) < 0;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task What_the_person_types_reaches_the_program_as_utf8()
	{
		await using HostHarness harness = new(Token);

		_ = harness.StartReady();

		harness.Receive(Page.Input("h\u00e9llo \u20ac \U0001F600"));

		await WaitUntilAsync(() => harness.Session.WrittenText == "h\u00e9llo \u20ac \U0001F600", Patience, "the typed text", Token);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Typed_text_keeps_its_order()
	{
		await using HostHarness harness = new(Token);
		StringBuilder expected = new();

		_ = harness.StartReady();

		for (int i = 0; i < 300; i++)
		{
			harness.Receive(Page.Input(i.ToString(System.Globalization.CultureInfo.InvariantCulture) + ","));

			_ = expected.Append(i).Append(',');
		}

		await WaitUntilAsync(() => harness.Session.WrittenText.Length == expected.Length, Patience, "all the typed text", Token);

		Assert.AreEqual(expected.ToString(), harness.Session.WrittenText);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_sequences_that_keys_send_reach_the_program_unchanged()
	{
		await using HostHarness harness = new(Token);

		_ = harness.StartReady();

		harness.Receive(Page.Input("\u001b[A"));
		harness.Receive(Page.Input("\u0003"));
		harness.Receive(Page.Input("\u007f"));

		await WaitUntilAsync(() => harness.Session.Writes.Sum(static write => write.Length) == 5, Patience, "five bytes", Token);

		CollectionAssert.AreEqual(new byte[] { 0x1B, 0x5B, 0x41, 0x03, 0x7F }, harness.Session.Writes.SelectMany(static write => write).ToArray());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Binary_input_reaches_the_program_byte_for_byte()
	{
		await using HostHarness harness = new(Token);
		byte[] mouseReport = [0x1B, 0x5B, 0x4D, 0x20, 0x21, 0x22, 0xFF, 0x00, 0x80];

		_ = harness.StartReady();

		harness.Receive(Page.Binary(mouseReport));

		await WaitUntilAsync(() => harness.Session.Writes.Count == 1, Patience, "the report", Token);

		CollectionAssert.AreEqual(mouseReport, harness.Session.Writes[0]);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Whatever_the_page_posts_before_it_is_ready_is_dropped_logged_and_never_reaches_the_program()
	{
		await using HostHarness harness = new(Token);

		_ = harness.Start();

		harness.Receive(Page.Input("early"));
		harness.Receive(Page.Binary(1, 2, 3));
		harness.Receive(Page.Ack(1));
		harness.Receive(Page.Size(90, 30));
		harness.Receive(Page.Title("a title"));
		harness.Receive(Page.Link("https://example.org/"));
		harness.Receive(Page.Paste("one\ntwo"));
		harness.Receive(Page.Ready());
		harness.Receive(Page.Input("late"));

		await WaitUntilAsync(() => harness.Session.WrittenText == "late", Patience, "the text that came after ready", Token);
		await Task.Delay(Absence, Token);

		Assert.AreEqual(1, harness.Session.Writes.Count, "only what came after ready");
		Assert.AreEqual(0, harness.Session.Resizes.Count);
		Assert.AreEqual(0, harness.Ui.Titles.Count);
		Assert.AreEqual(0, harness.Ui.Links.Count);
		Assert.AreEqual(0, harness.Ui.ConfirmCalls);
		Assert.AreEqual(7, harness.Logger.Messages.Count(static message => message.Contains(nameof(ProtocolViolation.MessageBeforeReady), StringComparison.Ordinal)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Input_that_follows_ready_at_once_is_kept_even_before_the_host_has_started()
	{
		await using HostHarness harness = new(Token);

		harness.Receive(Page.Ready());
		harness.Receive(Page.Input("a"));
		harness.Receive(Page.Input("b"));

		Assert.AreEqual(0, harness.Session.WritesStarted, "nothing runs yet");

		_ = harness.Start();

		await WaitUntilAsync(() => harness.Session.WrittenText == "ab", Patience, "the text typed at once", Token);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	[DataRow(BridgeLimits.ProtocolVersion)]
	[DataRow(BridgeLimits.ProtocolVersion + 98)]
	public async Task A_page_that_says_it_is_ready_a_second_time_is_not_believed_whatever_version_it_speaks_then(int version)
	{
		await using HostHarness harness = new(Token);

		_ = harness.StartReady();

		harness.Receive(Page.Ready(100, 30, version));
		harness.Receive(Page.Input("x"));

		await WaitUntilAsync(() => harness.Session.WrittenText == "x", Patience, "the text after the second ready", Token);

		Assert.AreEqual(0, harness.Session.Resizes.Count, "the second size was not taken");
		Assert.IsTrue(harness.LogMentions(nameof(ProtocolViolation.DuplicateReady)));
		Assert.IsFalse(harness.LogMentions("speaks protocol version"), "a second ready is no first one whose version is looked at");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_array_that_carried_typed_text_is_back_in_the_pool_cleared_once_the_text_was_sent()
	{
		await using HostHarness harness = new(Token);

		_ = harness.StartReady();

		// The pump of the output rents an array of its own once the page is ready, and that is not the one that is looked for: count from after it.
		await WaitUntilAsync(() => harness.Pool.Rented >= 1, Patience, "the pump of the output has its array", Token);

		int rented = harness.Pool.Rented;

		harness.Receive(Page.Input("correct horse battery staple"));

		await WaitUntilAsync(() => harness.Session.Writes.Count == 1 && harness.Pool.Returned >= 1, Patience, "the text was sent and its array returned", Token);

		Assert.AreEqual(rented + 1, harness.Pool.Rented, "one array for the text");
		Assert.IsTrue(AllZero(harness.Session.WrittenMemory[0]), "what the program was given is cleared by now");
		harness.Pool.AssertNothingWentWrong();
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Binary_input_and_pastes_are_cleared_too_once_they_were_sent()
	{
		await using HostHarness harness = new(Token);

		_ = harness.StartReady();

		harness.Receive(Page.Binary(1, 2, 3, 4));
		harness.Receive(Page.Paste("a password", bracketed: true));

		await WaitUntilAsync(() => harness.Session.Writes.Count == 2, Patience, "both writes", Token);
		await WaitUntilAsync(() => harness.Session.WrittenMemory.All(AllZero), Patience, "both arrays cleared", Token);

		Assert.AreEqual(4, harness.Session.Writes[0].Length);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	[DataRow(false)]
	[DataRow(true)]
	public async Task A_write_that_fails_because_the_session_is_over_stops_the_input_and_drops_what_follows_but_the_output_goes_on(bool disposed)
	{
		await using HostHarness harness = new(Token);

		harness.Session.OnWrite = (_, _) =>
		{
			ObjectDisposedException.ThrowIf(disposed, "session");

			throw new TerminalException(TerminalFailureReason.ConnectionLost, "The connection is gone.");
		};

		Task<TerminalHostEnd> run = harness.StartReady();

		harness.Receive(Page.Input("first"));

		await WaitUntilAsync(() => harness.Session.WritesStarted == 1, Patience, "the write that fails", Token);
		await WaitUntilAsync(() => harness.Host.QueuedInputBytes == 0, Patience, "the failed text was let go", Token);

		harness.Receive(Page.Input("second"));
		harness.Receive(Page.Binary(9, 9));
		harness.Receive(Page.Paste("third"));

		harness.Session.Print("the output goes on");

		await WaitUntilAsync(() => harness.Surface.Text == "the output goes on", Patience, "the output", Token);

		Assert.AreEqual(1, harness.Session.WritesStarted, "nothing is written after the first failure");
		Assert.AreEqual(0, harness.Host.QueuedInputBytes);
		Assert.IsFalse(run.IsCompleted, "the host goes on until the session ends");

		harness.Session.End(new TerminalEnd(TerminalEndReason.ConnectionLost));

		_ = await run.WaitAsync(Patience, Token);

		Assert.AreEqual(0, harness.Pool.Outstanding, "every array is back");
		harness.Pool.AssertNothingWentWrong();
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task What_waits_behind_a_write_that_fails_because_the_session_is_over_is_dropped_at_once_and_not_only_when_the_host_ends()
	{
		await using HostHarness harness = new(Token);
		TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

		harness.Session.OnWrite = async (_, cancellationToken) =>
		{
			await gate.Task.WaitAsync(cancellationToken);

			throw new TerminalException(TerminalFailureReason.ConnectionLost, "The connection is gone.");
		};

		Task<TerminalHostEnd> run = harness.StartReady();

		harness.Receive(Page.Input("first"));

		await WaitUntilAsync(() => harness.Session.WritesStarted == 1, Patience, "the write that is held", Token);

		harness.Receive(Page.Input("second"));
		harness.Receive(Page.Binary(1, 2, 3));

		Assert.AreEqual(5 + 6 + 3, harness.Host.QueuedInputBytes, "the text that is being written and what waits behind it");

		gate.SetResult();

		await WaitUntilAsync(() => harness.Host.QueuedInputBytes == 0, Patience, "what waited behind the failed write to be let go", Token);

		Assert.AreEqual(1, harness.Session.WritesStarted, "nothing is written after the failure");
		Assert.IsFalse(run.IsCompleted, "the host goes on until the session ends");

		harness.Session.End(new TerminalEnd(TerminalEndReason.ConnectionLost));

		_ = await run.WaitAsync(Patience, Token);

		Assert.AreEqual(0, harness.Pool.Outstanding, "every array is back");
		harness.Pool.AssertNothingWentWrong();
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Input_beyond_what_the_host_holds_is_dropped_reported_and_logged_and_what_was_queued_is_still_sent()
	{
		await using HostHarness harness = new(Token, maxQueuedInputBytes: 100);
		TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

		harness.Session.OnWrite = async (_, cancellationToken) => await gate.Task.WaitAsync(cancellationToken);

		_ = harness.StartReady();

		harness.Receive(Page.Input(new string('a', 60)));

		await WaitUntilAsync(() => harness.Session.WritesStarted == 1, Patience, "the first write, which waits", Token);

		harness.Receive(Page.Input(new string('b', 30)));
		harness.Receive(Page.Input(new string('c', 30)));

		Assert.AreEqual(90, harness.Host.QueuedInputBytes, "60 that are being written and 30 that wait: the 30 that did not fit are not counted");
		CollectionAssert.AreEqual(new[] { TerminalHostProblem.InputDropped }, harness.Ui.Problems.ToArray());
		Assert.IsTrue(harness.LogMentions("Input to the terminal was dropped"));

		gate.SetResult();

		await WaitUntilAsync(() => harness.Session.WrittenText == new string('a', 60) + new string('b', 30), Patience, "what was queued", Token);
		await WaitUntilAsync(() => harness.Host.QueuedInputBytes == 0, Patience, "the queue to be empty", Token);

		Assert.AreEqual(2, harness.Session.Writes.Count, "the text that did not fit was never sent");
		Assert.AreEqual(1, harness.Pool.Outstanding, "the dropped text went back to the pool at once, and so did the sent: only the array of the output pump is out");
		harness.Pool.AssertNothingWentWrong();
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_single_input_that_alone_exceeds_the_budget_is_dropped_too()
	{
		await using HostHarness harness = new(Token, maxQueuedInputBytes: 10);

		_ = harness.StartReady();

		harness.Receive(Page.Input("0123456789A"));

		Assert.AreEqual(0, harness.Host.QueuedInputBytes);
		CollectionAssert.AreEqual(new[] { TerminalHostProblem.InputDropped }, harness.Ui.Problems.ToArray());

		harness.Receive(Page.Input("0123456789"));

		await WaitUntilAsync(() => harness.Session.WrittenText == "0123456789", Patience, "ten bytes, which fit exactly", Token);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Input_from_many_threads_at_once_is_all_delivered()
	{
		await using HostHarness harness = new(Token);

		_ = harness.StartReady();

		await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(
			() =>
			{
				for (int i = 0; i < 250; i++)
				{
					harness.Receive(Page.Input("x"));
				}
			},
			Token)));

		await WaitUntilAsync(() => harness.Session.WrittenText.Length == 2000, Patience, "2000 characters", Token);
		await WaitUntilAsync(() => harness.Host.QueuedInputBytes == 0, Patience, "nothing waiting", Token);

		Assert.AreEqual(new string('x', 2000), harness.Session.WrittenText);
		harness.Pool.AssertNothingWentWrong();
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_new_size_of_the_page_is_passed_on_to_the_program()
	{
		await using HostHarness harness = new(Token);

		_ = harness.StartReady();

		harness.Receive(Page.Size(100, 30));

		await WaitUntilAsync(() => harness.Session.Resizes.Count == 1, Patience, "the resize", Token);

		Assert.AreEqual(new TerminalSize(100, 30), harness.Session.Resizes[0]);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_size_that_the_program_has_already_is_not_sent_again()
	{
		await using HostHarness harness = new(Token);

		_ = harness.StartReady();

		harness.Receive(Page.Size(100, 30));

		await WaitUntilAsync(() => harness.Session.Resizes.Count == 1, Patience, "the first resize", Token);

		// Each size is given time to be looked at: sizes that arrive together are one, and would hide a size that is sent twice.
		harness.Receive(Page.Size(100, 30));

		await Task.Delay(Absence, Token);

		Assert.AreEqual(1, harness.Session.Resizes.Count, "the size that the program has is not sent again");

		harness.Receive(Page.Size(80, 24));

		await WaitUntilAsync(() => harness.Session.Resizes.Count == 2, Patience, "the resize back to 80 by 24", Token);

		harness.Receive(Page.Size(80, 24));

		await Task.Delay(Absence, Token);

		CollectionAssert.AreEqual(new[] { new TerminalSize(100, 30), new TerminalSize(80, 24) }, harness.Session.Resizes.ToArray());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_size_that_the_session_began_with_is_sent_when_the_page_goes_back_to_it_after_the_size_that_the_page_measured_was_applied()
	{
		await using HostHarness harness = new(Token);

		_ = harness.StartReady(100, 30);

		await WaitUntilAsync(() => harness.Session.Resizes.Count == 1, Patience, "the size that the page measured", Token);

		harness.Receive(Page.Size(100, 30));
		harness.Receive(Page.Size(80, 24));

		await WaitUntilAsync(() => harness.Session.Resizes.Count == 2, Patience, "the resize back to the first guess", Token);
		await Task.Delay(Absence, Token);

		CollectionAssert.AreEqual(new[] { new TerminalSize(100, 30), new TerminalSize(80, 24) }, harness.Session.Resizes.ToArray());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_window_of_the_page_being_dragged_costs_the_program_the_first_size_and_the_last_and_not_every_one_in_between()
	{
		await using HostHarness harness = new(Token);
		TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

		harness.Session.OnResize = async (size, cancellationToken) =>
		{
			if (size == new TerminalSize(90, 30))
			{
				entered.SetResult();

				await gate.Task.WaitAsync(cancellationToken);
			}
		};

		_ = harness.StartReady();

		harness.Receive(Page.Size(90, 30));

		await entered.Task.WaitAsync(Patience, Token);

		for (int columns = 91; columns <= 99; columns++)
		{
			harness.Receive(Page.Size(columns, 30));
		}

		gate.SetResult();

		await WaitUntilAsync(() => harness.Session.Resizes.Count == 2, Patience, "the first and the last size", Token);
		await Task.Delay(Absence, Token);

		CollectionAssert.AreEqual(new[] { new TerminalSize(90, 30), new TerminalSize(99, 30) }, harness.Session.Resizes.ToArray());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	[DataRow("""{"t":"size","cols":0,"rows":24}""")]
	[DataRow("""{"t":"size","cols":1001,"rows":24}""")]
	[DataRow("""{"t":"size","cols":80,"rows":501}""")]
	[DataRow("""{"t":"size","cols":"90","rows":30}""")]
	[DataRow("""{"t":"size","cols":90.5,"rows":30}""")]
	[DataRow("""{"t":"size","cols":90}""")]
	public async Task A_size_that_is_not_one_is_refused_and_the_program_does_not_hear_of_it(string message)
	{
		await using HostHarness harness = new(Token);

		_ = harness.StartReady();

		harness.Receive(message);
		harness.Receive(Page.Input("after"));

		await WaitUntilAsync(() => harness.Session.WrittenText == "after", Patience, "the text after the refused size", Token);

		Assert.AreEqual(0, harness.Session.Resizes.Count);
		Assert.IsTrue(harness.Logger.Messages.Any(static text => text.Contains("was refused", StringComparison.Ordinal)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_resize_that_fails_because_the_session_is_over_ends_resizing_and_leaves_the_rest_alone()
	{
		await using HostHarness harness = new(Token);
		int attempts = 0;

		harness.Session.OnResize = (_, _) =>
		{
			_ = Interlocked.Increment(ref attempts);

			throw new TerminalException(TerminalFailureReason.Closed, "The terminal is closed.");
		};

		_ = harness.StartReady();

		harness.Receive(Page.Size(100, 30));

		await WaitUntilAsync(() => Volatile.Read(ref attempts) == 1, Patience, "the failing resize", Token);

		harness.Receive(Page.Size(110, 40));
		harness.Receive(Page.Input("still typing"));

		await WaitUntilAsync(() => harness.Session.WrittenText == "still typing", Patience, "the text typed after the failed resize", Token);
		await Task.Delay(Absence, Token);

		Assert.AreEqual(1, Volatile.Read(ref attempts), "no second try");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_null_message_is_refused_like_any_other_that_is_not_one_and_never_throws()
	{
		await using HostHarness harness = new(Token);

		_ = harness.StartReady();

		harness.Host.ReceiveFromPage(null!);
		harness.Receive(Page.Input("x"));

		await WaitUntilAsync(() => harness.Session.WrittenText == "x", Patience, "the text after the null message", Token);

		Assert.IsTrue(harness.LogMentions(nameof(MessageProblem.NotJson)));
	}
}
