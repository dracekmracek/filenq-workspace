// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.Terminal.Bridge;
using static FilenQ.Terminal.Tests.TerminalTestHelpers;

namespace FilenQ.Terminal.Tests.Bridge;

/// <summary>
/// The way out: what the program prints reaches the page as text in numbered pieces, no faster than the page draws it, and the page is told how it ended.
/// The session and the page are fakes, so that every read, every piece and every acknowledgement is under the control of the test.
/// </summary>
[TestClass]
public sealed class TerminalHostOutputTests
{
	private static readonly TimeSpan Absence = TimeSpan.FromMilliseconds(300);

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Nothing_is_posted_until_the_page_says_that_it_is_ready()
	{
		await using HostHarness harness = new(Token);

		harness.Session.Print("early output");

		Task<TerminalHostEnd> run = harness.Start();

		await Task.Delay(Absence, Token);

		Assert.AreEqual(0, harness.Surface.Messages.Count);
		Assert.IsFalse(run.IsCompleted);

		harness.Receive(Page.Ready());

		await WaitUntilAsync(() => harness.Surface.Text == "early output", Patience, "the output that waited for the page", Token);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_output_reaches_the_page_in_numbered_pieces_in_the_order_that_it_was_printed()
	{
		await using HostHarness harness = new(Token);

		harness.Session.Print("one");
		harness.Session.Print("two");
		harness.Session.Print("three");

		_ = harness.StartReady();

		await WaitUntilAsync(() => harness.Surface.Pieces.Count == 3, Patience, "three pieces", Token);

		CollectionAssert.AreEqual(new long[] { 1, 2, 3 }, harness.Surface.Pieces.Select(static piece => piece.Sequence).ToArray());
		Assert.AreEqual("onetwothree", harness.Surface.Text);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_session_gets_the_size_of_the_page_before_any_output_is_sent_when_the_two_differ()
	{
		await using HostHarness harness = new(Token);
		int postedWhenResized = -1;

		harness.Session.OnResize = (_, _) =>
		{
			postedWhenResized = harness.Surface.Messages.Count;

			return ValueTask.CompletedTask;
		};
		harness.Session.Print("prompt");

		_ = harness.StartReady(100, 30);

		await WaitUntilAsync(() => harness.Surface.Text == "prompt", Patience, "the output", Token);

		CollectionAssert.AreEqual(new[] { new TerminalSize(100, 30) }, harness.Session.Resizes.ToArray());
		Assert.AreEqual(0, postedWhenResized, "the program learns the size of the window before it is shown anything");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_page_of_the_size_that_the_session_has_leaves_it_alone()
	{
		await using HostHarness harness = new(Token, sessionSize: new TerminalSize(100, 30));

		harness.Session.Print("x");

		_ = harness.StartReady(100, 30);

		await WaitUntilAsync(() => harness.Surface.Text == "x", Patience, "the output", Token);

		Assert.AreEqual(0, harness.Session.Resizes.Count);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_that_is_over_by_the_time_the_page_is_ready_is_not_a_failure_of_the_host_and_the_page_still_hears_how_it_ended()
	{
		await using HostHarness harness = new(Token);

		harness.Session.OnResize = static (_, _) => throw new TerminalException(TerminalFailureReason.Closed, "The terminal is closed.");
		harness.Session.Print("last words");
		harness.Session.End(new TerminalEnd(TerminalEndReason.Closed));

		TerminalHostEnd end = await harness.StartReady(120, 40).WaitAsync(Patience, Token);

		Assert.AreEqual(new TerminalHostEnd(TerminalHostEndReason.SessionEnded, new TerminalEnd(TerminalEndReason.Closed)), end);
		Assert.AreEqual("last words", harness.Surface.Text);
		Assert.AreEqual(1, harness.Surface.Ends.Count);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_character_that_is_cut_by_the_end_of_a_read_is_not_split_between_two_pieces()
	{
		await using HostHarness harness = new(Token);

		// The euro sign is E2 82 AC.
		harness.Session.Print(0xE2, 0x82);
		harness.Session.Print(0xAC);

		_ = harness.StartReady();

		await WaitUntilAsync(() => harness.Surface.Text.Length > 0, Patience, "the character", Token);
		await Task.Delay(Absence, Token);

		Assert.AreEqual("\u20ac", harness.Surface.Text);
		Assert.AreEqual(1, harness.Surface.Pieces.Count, "the first read had no complete character, so nothing was sent for it");
		Assert.AreEqual(1, harness.Surface.Pieces[0].Sequence);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_character_that_the_end_of_the_output_cuts_off_is_one_replacement_character_before_the_end()
	{
		await using HostHarness harness = new(Token);

		harness.Session.Print(0x61, 0xE2, 0x82);
		harness.Session.End(new TerminalEnd(TerminalEndReason.Closed));

		_ = await harness.StartReady().WaitAsync(Patience, Token);

		Assert.AreEqual("a\ufffd", harness.Surface.Text);
		Assert.AreEqual(1, harness.Surface.Ends.Count);
		Assert.IsTrue(harness.Surface.Messages[^1].Contains("\"end\"", StringComparison.Ordinal), "the end is the last message");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Bytes_that_are_no_text_do_not_break_the_message_they_become_replacement_characters()
	{
		await using HostHarness harness = new(Token);

		harness.Session.Print(0x61, 0xFF, 0xFE, 0x62, 0x80, 0x63);
		harness.Session.End(new TerminalEnd(TerminalEndReason.Closed));

		_ = await harness.StartReady().WaitAsync(Patience, Token);

		Assert.AreEqual("a\ufffd\ufffdb\ufffdc", harness.Surface.Text);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Everything_a_program_can_print_stays_inside_the_message_that_carries_it()
	{
		await using HostHarness harness = new(Token);
		string printed = "\u001b[1;31mred\u001b[0m \"quoted\" \\ back \u0000 \u0007 </script> \",\"t\":\"end\",\"r\":\"failed\",\"c\":null,\"x\":\" \u00e9 \U0001F600\r\n";

		harness.Session.Print(printed);
		harness.Session.End(new TerminalEnd(TerminalEndReason.Closed));

		_ = await harness.StartReady().WaitAsync(Patience, Token);

		Assert.AreEqual(printed, harness.Surface.Text);
		Assert.AreEqual(1, harness.Surface.Ends.Count, "what looked like an end message in the output was text");
		Assert.AreEqual("closed", harness.Surface.Ends[0].Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	[DataRow(TerminalEndReason.Exited, "exited", 3)]
	[DataRow(TerminalEndReason.Exited, "exited", 0)]
	[DataRow(TerminalEndReason.Closed, "closed", null)]
	[DataRow(TerminalEndReason.ConnectionLost, "connectionLost", null)]
	[DataRow(TerminalEndReason.Disposed, "disposed", null)]
	[DataRow(TerminalEndReason.Failed, "failed", null)]
	public async Task The_end_follows_all_the_output_and_says_how_the_session_ended(TerminalEndReason reason, string name, int? code)
	{
		await using HostHarness harness = new(Token);
		TerminalEnd sessionEnd = new(reason, code);

		harness.Session.Print("bye\r\n");
		harness.Session.End(sessionEnd);

		TerminalHostEnd end = await harness.StartReady().WaitAsync(Patience, Token);

		Assert.AreEqual(new TerminalHostEnd(TerminalHostEndReason.SessionEnded, sessionEnd), end);
		Assert.AreEqual("bye\r\n", harness.Surface.Text);
		Assert.AreEqual(new EndMessage(name, code), harness.Surface.Ends.Single());
		Assert.IsTrue(harness.Surface.Messages[^1].Contains("\"end\"", StringComparison.Ordinal), "and nothing is posted after it");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_that_ended_before_the_host_started_is_shown_all_the_same()
	{
		await using HostHarness harness = new(Token);

		harness.Session.Print("x");
		harness.Session.End(new TerminalEnd(TerminalEndReason.Exited, 5));

		TerminalHostEnd end = await harness.StartReady().WaitAsync(Patience, Token);

		Assert.AreEqual(TerminalHostEndReason.SessionEnded, end.Reason);
		Assert.AreEqual("x", harness.Surface.Text);
		Assert.AreEqual(new EndMessage("exited", 5), harness.Surface.Ends.Single());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_page_that_is_slow_holds_the_output_back_and_with_it_the_program()
	{
		await using HostHarness harness = new(Token, ackWindowChars: 1024);

		for (int i = 0; i < 20; i++)
		{
			harness.Session.Print(new string('x', 400));
		}

		_ = harness.StartReady();

		await WaitUntilAsync(() => harness.Surface.Pieces.Count == 2, Patience, "two pieces, which is as many as the window holds", Token);
		await Task.Delay(Absence, Token);

		Assert.AreEqual(2, harness.Surface.Pieces.Count, "800 characters are in flight and 400 more would be 1200 of 1024");
		Assert.AreEqual(800, harness.Host.CharsInFlight);
		Assert.AreEqual(17, harness.Session.UnreadChunks, "20 printed, 2 sent, 1 read and waiting: the rest is left in the session, where the program is held back");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Each_acknowledgement_lets_more_through_and_everything_arrives_without_ever_exceeding_the_window()
	{
		await using HostHarness harness = new(Token, ackWindowChars: 1024);

		for (int i = 0; i < 20; i++)
		{
			harness.Session.Print(new string((char)('a' + i), 400));
		}

		_ = harness.StartReady();

		await WaitUntilAsync(
			() =>
			{
				harness.AckEverythingPosted();

				return harness.Surface.Text.Length == 8000;
			},
			Patience,
			"all 8000 characters, as the page draws them",
			Token);

		Assert.IsLessThanOrEqualTo(1024, harness.Host.PeakCharsInFlight);
		Assert.IsGreaterThan(400, harness.Host.PeakCharsInFlight, "more than one piece was in flight at times");
		Assert.AreEqual(string.Concat(Enumerable.Range(0, 20).Select(static i => new string((char)('a' + i), 400))), harness.Surface.Text);
		CollectionAssert.AreEqual(Enumerable.Range(1, 20).Select(static i => (long)i).ToArray(), harness.Surface.Pieces.Select(static piece => piece.Sequence).ToArray());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_end_is_not_posted_while_output_that_the_page_has_not_drawn_is_waiting()
	{
		await using HostHarness harness = new(Token, ackWindowChars: 1024);

		harness.Session.Print(new string('a', 600));
		harness.Session.Print(new string('b', 600));
		harness.Session.Print(new string('c', 600));
		harness.Session.End(new TerminalEnd(TerminalEndReason.Closed));

		Task<TerminalHostEnd> run = harness.StartReady();

		await WaitUntilAsync(() => harness.Surface.Pieces.Count == 1, Patience, "the first piece", Token);
		await Task.Delay(Absence, Token);

		Assert.AreEqual(1, harness.Surface.Pieces.Count);
		Assert.AreEqual(0, harness.Surface.Ends.Count, "the session has ended, but the page has not drawn what it printed");
		Assert.IsFalse(run.IsCompleted);

		harness.Receive(Page.Ack(1));

		await WaitUntilAsync(() => harness.Surface.Pieces.Count == 2, Patience, "the second piece", Token);

		harness.Receive(Page.Ack(2));

		await WaitUntilAsync(() => harness.Surface.Pieces.Count == 3, Patience, "the third piece", Token);

		_ = await run.WaitAsync(Patience, Token);

		Assert.AreEqual(new string('a', 600) + new string('b', 600) + new string('c', 600), harness.Surface.Text);
		Assert.AreEqual(1, harness.Surface.Ends.Count);
		Assert.IsTrue(harness.Surface.Messages[^1].Contains("\"end\"", StringComparison.Ordinal));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_read_larger_than_a_piece_is_sent_in_pieces_of_a_bounded_size()
	{
		await using HostHarness harness = new(Token);

		harness.Session.Print(new string('z', 200 * 1024));
		harness.Session.End(new TerminalEnd(TerminalEndReason.Closed));
		harness.AutoAcknowledge();

		_ = await harness.StartReady().WaitAsync(Patience, Token);

		Assert.AreEqual(200 * 1024, harness.Surface.Text.Length);
		Assert.IsGreaterThanOrEqualTo(7, harness.Surface.Pieces.Count);
		Assert.IsTrue(harness.Surface.Pieces.All(static piece => piece.Text.Length <= 32 * 1024), "no piece is larger than one read of the session");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_flood_through_a_page_that_keeps_up_arrives_complete_and_in_order()
	{
		await using HostHarness harness = new(Token, ackWindowChars: 128 * 1024);
		StringBuilder expected = new();
		int total = 3 * 1024 * 1024;

		harness.AutoAcknowledge();

		for (int sent = 0; sent < total; sent += 64 * 1024)
		{
			byte[] chunk = new byte[64 * 1024];

			for (int i = 0; i < chunk.Length; i++)
			{
				chunk[i] = i % 80 is 79 ? (byte)'\n' : (byte)('a' + ((sent + i) % 26));
			}

			_ = expected.Append(Encoding.ASCII.GetString(chunk));

			harness.Session.Print(chunk);
		}

		harness.Session.End(new TerminalEnd(TerminalEndReason.Closed));

		_ = await harness.StartReady().WaitAsync(Patience, Token);

		Assert.AreEqual(expected.ToString(), harness.Surface.Text);
		Assert.IsLessThanOrEqualTo(128 * 1024, harness.Host.PeakCharsInFlight, "no more than the window was ever in flight");
		Assert.IsGreaterThan(0L, harness.Host.PeakCharsInFlight);
		Assert.AreEqual(0, harness.Pool.Outstanding, "the buffers of the output are back in the pool");
		harness.Pool.AssertNothingWentWrong();
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_buffer_that_held_the_output_is_cleared_when_the_host_is_done()
	{
		await using HostHarness harness = new(Token);

		harness.Session.Print("a secret that a program printed");
		harness.Session.End(new TerminalEnd(TerminalEndReason.Closed));

		_ = await harness.StartReady().WaitAsync(Patience, Token);

		Assert.AreEqual(1, harness.Pool.Rented);
		Assert.AreEqual(0, harness.Pool.Outstanding);
		harness.Pool.AssertNothingWentWrong();
	}
}
