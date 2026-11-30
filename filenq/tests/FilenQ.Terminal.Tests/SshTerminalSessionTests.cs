// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using Microsoft.Extensions.Logging;
using static FilenQ.Terminal.Tests.TerminalTestHelpers;

namespace FilenQ.Terminal.Tests;

/// <summary>What a terminal on a real SSH server shows and does: its type and size, what is typed and what comes back, byte for byte.</summary>
[TestClass]
public sealed class SshTerminalSessionTests
{
	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_program_is_told_the_terminal_type_and_the_size_that_was_asked_for()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken, new TerminalSize(100, 30));
		TerminalScreen screen = new(session);

		Assert.AreEqual("READY TERM=xterm-256color SIZE=30 100\r\n", await screen.ReadReadyAsync(TestContext.CancellationToken));
		Assert.AreEqual(new TerminalSize(100, 30), session.Size);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_terminal_name_that_the_caller_chose_is_what_the_program_sees()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken, options: new SshTerminalOptions { TerminalName = "vt100" });
		TerminalScreen screen = new(session);

		Assert.AreEqual("READY TERM=vt100 SIZE=24 80\r\n", await screen.ReadReadyAsync(TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_title_names_the_login_and_the_server_and_the_negotiated_algorithms_are_known()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);

		Assert.AreEqual($"{server.Sshd.UserName}@127.0.0.1:{server.Sshd.Port}", session.Title);
		Assert.IsFalse(string.IsNullOrEmpty(session.Negotiated.ClientCipher));
		Assert.IsFalse(session.Completion.IsCompleted);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_resize_reaches_the_program_and_the_size_of_the_session_follows()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);
		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);
		Assert.AreEqual("24 80", await session.AskSizeAsync(screen, TestContext.CancellationToken));

		await session.ResizeAsync(new TerminalSize(132, 43), TestContext.CancellationToken);

		Assert.AreEqual(new TerminalSize(132, 43), session.Size);
		Assert.AreEqual("43 132", await session.AskSizeAsync(screen, TestContext.CancellationToken));

		await session.ResizeAsync(new TerminalSize(2, 1), TestContext.CancellationToken);

		Assert.AreEqual("1 2", await session.AskSizeAsync(screen, TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Resizes_that_race_each_other_leave_the_program_with_the_size_that_the_session_reports()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);
		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);

		await Task.WhenAll(Enumerable.Range(0, 40).Select(i => session.ResizeAsync(new TerminalSize(40 + i, 10 + i), TestContext.CancellationToken).AsTask()));

		// Whichever call ran last, the session says what the program was told last.
		TerminalSize reported = session.Size;

		Assert.AreEqual($"{reported.Rows} {reported.Columns}", await session.AskSizeAsync(screen, TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task What_is_typed_is_echoed_by_the_terminal_and_answered_by_the_program()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);
		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);

		await session.SendLineAsync("hello world", TestContext.CancellationToken);

		Assert.AreEqual("hello world\r\nGOT hello world\r\n", await screen.ReadUntilAsync("GOT hello world\r\n", Patience, TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Output_with_escape_codes_and_multi_byte_characters_arrives_byte_for_byte()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);
		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);

		await session.SendLineAsync("bytes", TestContext.CancellationToken);

		_ = await screen.ReadUntilAsync("bytes\r\n", Patience, TestContext.CancellationToken);
		byte[] printed = await screen.ReadBytesUntilAsync(Encoding.UTF8.GetBytes("\U0001F642\r\n"), Patience, TestContext.CancellationToken);

		// The escape codes are the program's own; the terminal changed nothing but the line end, as a terminal does.
		CollectionAssert.AreEqual(Encoding.UTF8.GetBytes("\u001b[1;31mred\u001b[0m \u00e9 \u20ac \U0001F642\r\n"), printed);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Multi_byte_input_reaches_the_program_byte_for_byte()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);
		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);

		await session.SendLineAsync("hex \u00e9\u20ac\U0001F642 A", TestContext.CancellationToken);

		_ = await screen.ReadUntilAsync("HEX=", Patience, TestContext.CancellationToken);

		// é € 🙂 and an A, as UTF-8.
		Assert.AreEqual("c3a9e282acf09f998220" + "41\r\n", await screen.ReadUntilAsync("\r\n", Patience, TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_control_character_gets_through_unchanged_so_that_ctrl_c_ends_the_running_program()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);
		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);

		await session.SendLineAsync("sleep", TestContext.CancellationToken);
		_ = await screen.ReadUntilAsync("SLEEPING\r\n", Patience, TestContext.CancellationToken);

		// The program has printed that it is going to sleep; give it the moment it needs to start the sleeping.
		await Task.Delay(500, TestContext.CancellationToken);
		await session.WriteAsync(new byte[] { 0x03 }, TestContext.CancellationToken);

		// The terminal turns 0x03 into an interrupt of the program that runs in it; the shell script that started it traps the signal and goes on.
		_ = await screen.ReadUntilAsync("INT\r\n", Patience, TestContext.CancellationToken);

		await session.SendLineAsync("still here", TestContext.CancellationToken);
		_ = await screen.ReadUntilAsync("GOT still here\r\n", Patience, TestContext.CancellationToken);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Calls_at_the_same_time_send_each_text_whole_and_never_mix_two_into_each_other()
	{
		// The terminal does not echo: the echo of one line and the answer to another are written by two parts of the system, and on Linux they were seen cut into each other (4 of 60 answers
		// had lost their start in the first run), which the system does and the session does not. What the program answers is what it received, and that is what is checked.
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync("stty -echo\n" + FixtureProgram.Default));
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);
		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);

		const int Count = 60;
		string Line(int i) => $"line-{i:D3}-{new string((char)('a' + (i % 26)), 40)}";

		await Task.WhenAll(Enumerable.Range(0, Count).Select(i => Task.Run(() => session.SendLineAsync(Line(i), TestContext.CancellationToken).AsTask(), TestContext.CancellationToken)));

		StringBuilder output = new();

		while (CountOf(output.ToString(), "\r\n") < Count)
			output.Append(await screen.ReadUntilAsync("\r\n", Patience, TestContext.CancellationToken));

		string[] lines = output.ToString().Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
		string[] answers = [.. lines.Where(static l => l.StartsWith("GOT ", StringComparison.Ordinal)).Select(static l => l[4..])];

		Assert.HasCount(Count, answers, string.Join(" | ", lines.Where(static l => !l.StartsWith("GOT ", StringComparison.Ordinal))));

		// Whatever order the calls ran in, each text arrived whole.
		for (int i = 0; i < Count; i++)
			Assert.Contains(Line(i), answers, $"the answer to line {i} is whole");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_paste_of_a_megabyte_is_delivered_whole_while_the_answers_are_read()
	{
		// Without the echo of the terminal: the terminal of macOS writes what it echoes into the same queue as the program writes its answers, one character at a
		// time, so that under load an answer was seen cut in two by the echo of the next line (25 rounds at a load of ten: two of them, with all 9,000 lines
		// received by the program). That is a quirk of the terminal, and the answers are what this test counts.
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync("stty -echo\n" + FixtureProgram.Default));
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);
		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);

		// Lines, because a terminal that is not in raw mode passes a line at a time and keeps only so many bytes of one (a thousand on a Mac).
		const int Lines = 9000;
		StringBuilder paste = new();

		for (int i = 0; i < Lines; i++)
			paste.Append("paste-").Append(i.ToString("D5", System.Globalization.CultureInfo.InvariantCulture)).Append('-').Append('p', 100).Append('\r');

		byte[] bytes = Encoding.UTF8.GetBytes(paste.ToString());

		Assert.IsGreaterThan(900_000, bytes.Length);

		// The answers are a megabyte of output for the reader to take while the paste goes in.
		Task write = session.WriteAsync(bytes, TestContext.CancellationToken).AsTask();
		string lastAnswer = $"GOT paste-{Lines - 1:D5}-{new string('p', 100)}\r\n";
		string output = await screen.ReadUntilAsync(lastAnswer, Patience, TestContext.CancellationToken);

		await write.WaitAsync(Patience, TestContext.CancellationToken);

		for (int i = 0; i < Lines; i += 997)
			Assert.Contains($"GOT paste-{i:D5}-{new string('p', 100)}\r\n", output, $"the answer to line {i}");

		Assert.AreEqual(Lines, CountOf(output, "GOT paste-"), "one answer for every line, none lost, none twice");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_read_that_is_canceled_loses_no_output()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);
		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);

		using (CancellationTokenSource cancel = new())
		{
			Task<string> waiting = screen.ReadUntilAsync("NEVER-PRINTED", Patience, cancel.Token);

			await Task.Delay(100, TestContext.CancellationToken);
			await cancel.CancelAsync();
			await Assert.ThrowsAsync<OperationCanceledException>(() => waiting);
		}

		await session.SendLineAsync("after the cancel", TestContext.CancellationToken);

		Assert.AreEqual("after the cancel\r\nGOT after the cancel\r\n", await screen.ReadUntilAsync("GOT after the cancel\r\n", Patience, TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Output_that_nobody_has_read_yet_waits_for_the_reader()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);

		await WaitUntilAsync(() => session.BufferedBytes > 0, Patience, "the first line of the program is queued", TestContext.CancellationToken);
		await Task.Delay(300, TestContext.CancellationToken);

		TerminalScreen screen = new(session);

		Assert.AreEqual("READY TERM=xterm-256color SIZE=24 80\r\n", await screen.ReadReadyAsync(TestContext.CancellationToken));
		Assert.AreEqual(0, session.BufferedBytes);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_program_that_prints_without_end_is_held_back_by_a_reader_that_is_behind_and_loses_nothing()
	{
		const int Limit = 256 * 1024;
		const int Flood = 32 * 1024 * 1024;

		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken, options: new SshTerminalOptions { OutputBufferLimit = Limit });
		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);

		await session.SendLineAsync($"flood {Flood}", TestContext.CancellationToken);

		// Nobody reads. The program prints at once, and the queue fills up to its limit, and stays there.
		await WaitUntilAsync(() => session.BufferedBytes >= Limit, Patience, "the queue reaches its limit", TestContext.CancellationToken);
		await Task.Delay(1500, TestContext.CancellationToken);

		long held = session.BufferedBytes;

		Assert.IsGreaterThanOrEqualTo(Limit, held);
		Assert.IsLessThanOrEqualTo(Limit - 1 + 32 * 1024, session.PeakBufferedBytes, "the queue holds the limit and the one chunk that was on its way, not what the program prints");
		Assert.IsLessThanOrEqualTo(Limit - 1 + 32 * 1024, held);

		// The reader catches up, and every byte is there: the echo of the command, the flood, and the end.
		byte[] all = await screen.ReadBytesUntilAsync(Encoding.UTF8.GetBytes("FLOODDONE\r\n"), TimeSpan.FromMinutes(1), TestContext.CancellationToken);
		byte[] expectedEnd = Encoding.UTF8.GetBytes("\r\nFLOODDONE\r\n");
		byte[] echo = Encoding.UTF8.GetBytes($"flood {Flood}\r\n");

		Assert.AreEqual(echo.Length + Flood + expectedEnd.Length, all.Length);
		CollectionAssert.AreEqual(echo, all[..echo.Length]);
		CollectionAssert.AreEqual(expectedEnd, all[^expectedEnd.Length..]);
		Assert.AreEqual(-1, all.AsSpan(echo.Length, Flood).IndexOfAnyExcept((byte)'x'), "nothing but the flood between the echo and the end");
		Assert.IsLessThanOrEqualTo(Limit - 1 + 32 * 1024, session.PeakBufferedBytes, "the queue stayed bounded to the very end");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Nothing_that_was_typed_or_printed_and_no_secret_is_ever_logged()
	{
		CapturingLogger logger = new();
		string typed = "typed-" + Guid.NewGuid().ToString("N");

		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());

		await using (SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken, logger: logger))
		{
			TerminalScreen screen = new(session);

			_ = await screen.ReadReadyAsync(TestContext.CancellationToken);

			await session.SendLineAsync(typed, TestContext.CancellationToken);
			_ = await screen.ReadUntilAsync("GOT " + typed + "\r\n", Patience, TestContext.CancellationToken);
			await session.ResizeAsync(new TerminalSize(90, 20), TestContext.CancellationToken);
			await session.SendLineAsync("exit 1", TestContext.CancellationToken);
			_ = await session.Completion.WaitAsync(Patience, TestContext.CancellationToken);
		}

		string everything = string.Join('\n', logger.Messages);

		Assert.IsNotEmpty(logger.Messages, "positive control: the session does log");
		Assert.Contains("Terminal on", everything, "it says that a terminal was opened and ended");
		Assert.DoesNotContain(typed, everything, StringComparison.Ordinal);
		Assert.DoesNotContain("GOT", everything, StringComparison.Ordinal);
		Assert.DoesNotContain("READY", everything, StringComparison.Ordinal);
		Assert.DoesNotContain("exit 1", everything, StringComparison.Ordinal);
		Assert.DoesNotContain(server.Sshd.AuthorizedClientKeyPath, everything, StringComparison.Ordinal);
		Assert.DoesNotContain(server.Sshd.Passphrase, everything, StringComparison.Ordinal);
		Assert.IsFalse(logger.Entries.Any(static e => e.Level >= LogLevel.Error), "an orderly session has nothing to report as an error");
	}

	private static int CountOf(string text, string part)
	{
		int count = 0;
		int at = 0;

		while ((at = text.IndexOf(part, at, StringComparison.Ordinal)) >= 0)
		{
			count++;
			at += part.Length;
		}

		return count;
	}
}
