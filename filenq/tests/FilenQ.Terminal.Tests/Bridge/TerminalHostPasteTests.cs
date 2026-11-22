// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.Terminal.Bridge;
using static FilenQ.Terminal.Tests.TerminalTestHelpers;

namespace FilenQ.Terminal.Tests.Bridge;

/// <summary>
/// A paste is typed into a program that runs every line as it arrives, from text that can come from anywhere: it is cleaned, shown to the person when it
/// holds a line break, bounded, marked as a paste when the program asks for that, and sent only when the person agrees.
/// </summary>
[TestClass]
public sealed class TerminalHostPasteTests
{
	private static readonly TimeSpan Absence = TimeSpan.FromMilliseconds(300);

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	/// <summary>Types a marker and waits for it to arrive: whatever was sent before it has arrived by then, and what is not there was not sent.</summary>
	private async Task WaitForMarkerAsync(HostHarness harness, string marker)
	{
		harness.Receive(Page.Input(marker));

		await WaitUntilAsync(() => harness.Session.WrittenText.EndsWith(marker, StringComparison.Ordinal), Patience, "the marker that was typed after", Token);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_paste_of_one_line_is_typed_at_once_without_asking()
	{
		await using HostHarness harness = new(Token);

		_ = harness.StartReady();

		harness.Receive(Page.Paste("ls -la /var/log"));

		await WaitUntilAsync(() => harness.Session.WrittenText == "ls -la /var/log", Patience, "the paste", Token);

		Assert.AreEqual(0, harness.Ui.ConfirmCalls);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_paste_with_line_breaks_waits_for_the_person_and_shows_what_will_be_sent()
	{
		await using HostHarness harness = new(Token);
		TaskCompletionSource<bool> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

		harness.Ui.OnConfirmPaste = async (_, cancellationToken) => await answer.Task.WaitAsync(cancellationToken);

		_ = harness.StartReady();

		harness.Receive(Page.Paste("a\nb\r\nc"));

		await WaitUntilAsync(() => harness.Ui.ConfirmCalls == 1, Patience, "the question", Token);
		await Task.Delay(Absence, Token);

		Assert.AreEqual(new PasteRequest("a\rb\rc", 2, false), harness.Ui.PasteRequests.Single());
		Assert.AreEqual(0, harness.Session.WritesStarted, "nothing is sent while the person has not answered");

		answer.SetResult(true);

		await WaitUntilAsync(() => harness.Session.WrittenText == "a\rb\rc", Patience, "the paste, as shown", Token);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_paste_that_the_person_declines_is_dropped()
	{
		await using HostHarness harness = new(Token);

		harness.Ui.OnConfirmPaste = static (_, _) => ValueTask.FromResult(false);

		_ = harness.StartReady();

		harness.Receive(Page.Paste("rm -rf /\nyes"));

		await WaitUntilAsync(() => harness.Ui.ConfirmCalls == 1, Patience, "the question", Token);
		await WaitForMarkerAsync(harness, "z");

		Assert.AreEqual("z", harness.Session.WrittenText, "the declined paste was never sent");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_paste_that_the_person_cancels_by_closing_the_question_is_dropped_and_the_host_goes_on()
	{
		await using HostHarness harness = new(Token);

		harness.Ui.OnConfirmPaste = static (_, _) => throw new OperationCanceledException();

		_ = harness.StartReady();

		harness.Receive(Page.Paste("a\nb"));

		await WaitUntilAsync(() => harness.Ui.ConfirmCalls == 1, Patience, "the question", Token);
		await WaitForMarkerAsync(harness, "z");

		Assert.AreEqual("z", harness.Session.WrittenText);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_bracketed_paste_is_wrapped_in_the_markers_that_tell_the_program_it_is_a_paste()
	{
		await using HostHarness harness = new(Token);

		_ = harness.StartReady();

		harness.Receive(Page.Paste("one line", bracketed: true));

		await WaitUntilAsync(() => harness.Session.Writes.Count == 1, Patience, "the paste", Token);

		byte[] expected = [.. "\u001b[200~"u8, .. "one line"u8, .. "\u001b[201~"u8];

		CollectionAssert.AreEqual(expected, harness.Session.Writes[0]);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_bracketed_paste_with_line_breaks_is_asked_about_and_then_wrapped()
	{
		await using HostHarness harness = new(Token);

		_ = harness.StartReady();

		harness.Receive(Page.Paste("a\nb", bracketed: true));

		await WaitUntilAsync(() => harness.Session.Writes.Count == 1, Patience, "the paste", Token);

		byte[] expected = [.. "\u001b[200~"u8, .. "a\rb"u8, .. "\u001b[201~"u8];

		CollectionAssert.AreEqual(expected, harness.Session.Writes[0]);
		Assert.IsTrue(harness.Ui.PasteRequests.Single().Bracketed);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_paste_that_holds_the_end_marker_cannot_end_the_bracketed_paste_early()
	{
		await using HostHarness harness = new(Token);

		_ = harness.StartReady();

		harness.Receive(Page.Paste("ok\u001b[201~; rm -rf /", bracketed: true));

		await WaitUntilAsync(() => harness.Session.Writes.Count == 1, Patience, "the paste", Token);

		byte[] sent = harness.Session.Writes[0];
		byte[] expected = [.. "\u001b[200~"u8, .. "ok[201~; rm -rf /"u8, .. "\u001b[201~"u8];

		CollectionAssert.AreEqual(expected, sent);
		Assert.AreEqual(2, sent.Count(static b => b is 0x1B), "the two markers hold the only escape characters");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_person_is_shown_the_text_that_has_been_cleaned_of_what_a_terminal_acts_on()
	{
		await using HostHarness harness = new(Token);

		_ = harness.StartReady();

		harness.Receive(Page.Paste("echo \u202eok\u0007\u001b[31m\u0085\nsecond \u009b line\r\n"));

		await WaitUntilAsync(() => harness.Ui.ConfirmCalls == 1, Patience, "the question", Token);

		PasteRequest request = harness.Ui.PasteRequests.Single();

		Assert.AreEqual("echo ok[31m\rsecond  line\r", request.Text);
		Assert.AreEqual(2, request.LineBreaks);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	[DataRow(false)]
	[DataRow(true)]
	public async Task A_paste_that_is_nothing_once_cleaned_is_dropped_without_a_question_and_without_a_write(bool bracketed)
	{
		await using HostHarness harness = new(Token);

		_ = harness.StartReady();

		harness.Receive(Page.Paste("\u0007\u001b\u202e", bracketed));

		await WaitForMarkerAsync(harness, "z");

		Assert.AreEqual("z", harness.Session.WrittenText);
		Assert.AreEqual(1, harness.Session.Writes.Count, "the marker, and not an empty paste or the brackets of one");
		Assert.AreEqual(0, harness.Ui.ConfirmCalls);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_paste_of_the_largest_size_is_sent_and_one_character_more_is_refused_and_reported()
	{
		await using HostHarness harness = new(Token);

		_ = harness.StartReady();

		harness.Receive(Page.Paste(new string('p', BridgeLimits.MaxPasteChars + 1)));

		await WaitUntilAsync(() => harness.Ui.Problems.Count == 1, Patience, "the report", Token);

		Assert.AreEqual(TerminalHostProblem.PasteTooLarge, harness.Ui.Problems.Single());

		harness.Receive(Page.Paste(new string('p', BridgeLimits.MaxPasteChars)));

		await WaitUntilAsync(() => harness.Session.Writes.Count == 1, Patience, "the paste of the largest size", Token);

		Assert.AreEqual(BridgeLimits.MaxPasteChars, harness.Session.Writes[0].Length);
		Assert.AreEqual(1, harness.Ui.Problems.Count, "and no second report");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_size_of_a_paste_is_that_of_the_text_as_the_page_sent_it_so_that_a_paste_that_was_cut_short_is_refused_and_not_sent_in_part()
	{
		await using HostHarness harness = new(Token);

		_ = harness.StartReady();

		// Cleaning would take this below the limit, and the person still has to be told that it is too large: it is the page that cut it short.
		harness.Receive(Page.Paste(new string('p', 900_000) + new string('\u0007', 300_000)));

		await WaitUntilAsync(() => harness.Ui.Problems.Count == 1, Patience, "the report", Token);

		Assert.AreEqual(TerminalHostProblem.PasteTooLarge, harness.Ui.Problems.Single());
		Assert.AreEqual(0, harness.Session.WritesStarted);
		Assert.AreEqual(0, harness.Ui.ConfirmCalls);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_paste_of_the_largest_size_that_cleaning_makes_shorter_is_sent_as_cleaned()
	{
		await using HostHarness harness = new(Token);

		_ = harness.StartReady();

		harness.Receive(Page.Paste(new string('p', 400_000) + string.Concat(Enumerable.Repeat("\r\n", 300_000))));

		await WaitUntilAsync(() => harness.Session.Writes.Count == 1, Patience, "the paste", Token);

		Assert.AreEqual(700_000, harness.Session.Writes[0].Length);
		Assert.AreEqual(300_000, harness.Ui.PasteRequests.Single().LineBreaks);
		Assert.AreEqual(0, harness.Ui.Problems.Count);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_person_who_switched_the_question_off_is_not_asked()
	{
		await using HostHarness harness = new(Token, confirmMultiLinePaste: false);

		_ = harness.StartReady();

		harness.Receive(Page.Paste("a\nb"));

		await WaitUntilAsync(() => harness.Session.WrittenText == "a\rb", Patience, "the paste", Token);

		Assert.AreEqual(0, harness.Ui.ConfirmCalls);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Pastes_are_put_to_the_person_one_at_a_time_and_sent_in_the_order_that_they_came()
	{
		await using HostHarness harness = new(Token);
		TaskCompletionSource<bool> first = new(TaskCreationOptions.RunContinuationsAsynchronously);

		harness.Ui.OnConfirmPaste = async (request, cancellationToken) => request.Text.StartsWith("first", StringComparison.Ordinal) ? await first.Task.WaitAsync(cancellationToken) : true;

		_ = harness.StartReady();

		harness.Receive(Page.Paste("first\n1"));
		harness.Receive(Page.Paste("second\n2"));

		await WaitUntilAsync(() => harness.Ui.ConfirmCalls == 1, Patience, "the first question", Token);
		await Task.Delay(Absence, Token);

		Assert.AreEqual(1, harness.Ui.ConfirmCalls, "the second question waits for the first answer");

		first.SetResult(true);

		await WaitUntilAsync(() => harness.Session.WrittenText == "first\r1second\r2", Patience, "both pastes, in order", Token);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_page_that_asks_more_than_a_person_can_have_pasted_gets_the_surplus_dropped()
	{
		await using HostHarness harness = new(Token);
		TaskCompletionSource<bool> gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

		harness.Ui.OnConfirmPaste = async (_, cancellationToken) => await gate.Task.WaitAsync(cancellationToken);

		_ = harness.StartReady();

		harness.Receive(Page.Paste("p0\nx"));

		await WaitUntilAsync(() => harness.Ui.ConfirmCalls == 1, Patience, "the first question, which is being asked", Token);

		for (int i = 1; i <= 10; i++)
		{
			harness.Receive(Page.Paste($"p{i}\nx"));
		}

		gate.SetResult(true);

		await WaitUntilAsync(() => harness.Ui.ConfirmCalls == 5, Patience, "the one that was asked and the four that waited", Token);
		await WaitUntilAsync(() => harness.Session.Writes.Count == 5, Patience, "five pastes", Token);
		await Task.Delay(Absence, Token);

		Assert.AreEqual(5, harness.Ui.ConfirmCalls);
		Assert.AreEqual("p0\rxp1\rxp2\rxp3\rxp4\rx", harness.Session.WrittenText);
		Assert.AreEqual(6, harness.Logger.Messages.Count(static text => text.Contains(nameof(ProtocolViolation.TooManyRequests), StringComparison.Ordinal)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_window_that_fails_when_asked_is_logged_by_the_type_of_its_error_and_the_next_paste_is_served()
	{
		await using HostHarness harness = new(Token);

		harness.Ui.OnConfirmPaste = static (request, _) => request.Text.StartsWith("bad", StringComparison.Ordinal)
			? ValueTask.FromException<bool>(new InvalidOperationException("WINDOW-SECRET-MESSAGE"))
			: ValueTask.FromResult(true);

		_ = harness.StartReady();

		harness.Receive(Page.Paste("bad\n1"));
		harness.Receive(Page.Paste("good\n2"));

		await WaitUntilAsync(() => harness.Session.WrittenText == "good\r2", Patience, "the second paste", Token);

		Assert.IsTrue(harness.LogMentions(nameof(InvalidOperationException)));
		Assert.IsFalse(harness.LogMentions("WINDOW-SECRET-MESSAGE"), "the message of an error can hold anything");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_question_that_is_open_when_the_host_stops_is_canceled_and_the_paste_is_not_sent()
	{
		await using HostHarness harness = new(Token);
		bool canceled = false;

		harness.Ui.OnConfirmPaste = async (_, cancellationToken) =>
		{
			try
			{
				await Task.Delay(Timeout.Infinite, cancellationToken);
			}
			catch (OperationCanceledException)
			{
				canceled = true;

				throw;
			}

			return true;
		};

		Task<TerminalHostEnd> run = harness.StartReady();

		harness.Receive(Page.Paste("a\nb"));

		await WaitUntilAsync(() => harness.Ui.ConfirmCalls == 1, Patience, "the question", Token);

		await harness.Host.DisposeAsync();

		Assert.AreEqual(TerminalHostEndReason.Disposed, (await run.WaitAsync(Patience, Token)).Reason);
		Assert.IsTrue(canceled);
		Assert.AreEqual(0, harness.Session.WritesStarted);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_text_of_a_paste_is_never_logged_by_any_of_the_paths_that_it_can_take()
	{
		await using HostHarness harness = new(Token);
		int answered = 0;

		harness.Ui.OnConfirmPaste = (_, _) => ValueTask.FromResult(Interlocked.Increment(ref answered) is 1);

		_ = harness.StartReady();

		harness.Receive(Page.Paste("PASTE-SECRET-ONE\nline"));
		harness.Receive(Page.Paste("PASTE-SECRET-TWO\nline"));
		harness.Receive(Page.Paste("PASTE-SECRET-THREE"));
		harness.Receive(Page.Paste(new string('p', BridgeLimits.MaxPasteChars) + "PASTE-SECRET-FOUR"));

		await WaitUntilAsync(() => harness.Ui.ConfirmCalls == 2 && harness.Ui.Problems.Count == 1, Patience, "everything to be dealt with", Token);

		await WaitForMarkerAsync(harness, "z");

		Assert.IsFalse(harness.LogMentions("PASTE-SECRET"), string.Join(Environment.NewLine, harness.Logger.Messages));
		Assert.IsTrue(Encoding.UTF8.GetString(harness.Session.Writes.SelectMany(static write => write).ToArray()).Contains("PASTE-SECRET-ONE", StringComparison.Ordinal), "the first was sent: the test looked at the right thing");
	}
}
