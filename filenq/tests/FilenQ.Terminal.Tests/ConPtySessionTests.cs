// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using Microsoft.Extensions.Logging;
using static FilenQ.Terminal.Tests.ConPtyTestSupport;
using static FilenQ.Terminal.Tests.TerminalTestHelpers;

namespace FilenQ.Terminal.Tests;

/// <summary>
/// The logic of a terminal on this computer, on a fake pseudo-console whose pipes are real: what the program prints arrives whole and in order and holds the program
/// back when nobody reads, what is typed arrives unchanged, the end of the program is reported once its last output was queued, and closing the session ends
/// the program and closes the console without waiting for a reader. The Windows side of the console is tested on Windows (<c>ConPtyWindowsTests</c>).
/// </summary>
[TestClass]
public sealed class ConPtySessionTests
{
	public TestContext TestContext { get; set; } = null!;

	private static bool Said(CapturingLogger logger, LogLevel level, string text)
		=> logger.Entries.Any(e => e.Level == level && e.Text.Contains(text, StringComparison.Ordinal));

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task What_the_program_prints_is_read_in_order_and_whole()
	{
		(ConPtySession session, FakePseudoConsole console) = await StartAsync(TestContext.CancellationToken);

		await using (session)
		{
			console.Say("one ");
			console.Say("two ");
			console.Say("three");

			Assert.AreEqual("one two three", await new TerminalScreen(session).ReadUntilAsync("three", Patience, TestContext.CancellationToken));
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task A_program_that_prints_more_than_is_read_is_held_back_and_nothing_is_lost()
	{
		const int Limit = SshTerminalOptions.MinOutputBufferLimit;

		(ConPtySession session, FakePseudoConsole console) = await StartAsync(TestContext.CancellationToken, Options(limit: Limit));

		await using (session)
		{
			byte[] expected = Pattern(2 * 1024 * 1024);
			Task program = Task.Run(() => console.Say(expected), TestContext.CancellationToken);

			await WaitUntilAsync(() => session.BufferedBytes >= Limit, Patience, "the queue to fill up", TestContext.CancellationToken);
			await Task.Delay(300, TestContext.CancellationToken);

			Assert.IsFalse(program.IsCompleted, "nobody reads, so the program waits for room in the pipe");
			Assert.IsLessThanOrEqualTo(Limit + (32 * 1024), session.PeakBufferedBytes, "the queue holds the limit and at most the chunk that was being added");

			byte[] actual = await ReadBytesAsync(session, expected.Length, TestContext.CancellationToken);

			await program;

			Assert.IsTrue(expected.AsSpan().SequenceEqual(actual), "every byte arrived, once, in order");
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task What_is_typed_reaches_the_program_byte_for_byte()
	{
		(ConPtySession session, FakePseudoConsole console) = await StartAsync(TestContext.CancellationToken);

		await using (session)
		{
			byte[] typed = [.. Encoding.UTF8.GetBytes("ř ✓ 😀"), 0x03, 0x1B, (byte)'[', (byte)'A', (byte)'\r'];

			await session.WriteAsync(ReadOnlyMemory<byte>.Empty, TestContext.CancellationToken);
			await session.WriteAsync(typed, TestContext.CancellationToken);

			CollectionAssert.AreEqual(typed, await console.ReadInputAsync(typed.Length, TestContext.CancellationToken), "nothing from the empty write, then every byte");
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task A_long_write_goes_out_in_pieces_and_in_order()
	{
		(ConPtySession session, FakePseudoConsole console) = await StartAsync(TestContext.CancellationToken);

		await using (session)
		{
			byte[] typed = Pattern(200 * 1024);
			Task write = session.WriteAsync(typed, TestContext.CancellationToken).AsTask();
			byte[] received = await console.ReadInputAsync(typed.Length, TestContext.CancellationToken);

			await write;

			Assert.IsTrue(typed.AsSpan().SequenceEqual(received), "the program got every byte, once, in order");
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task A_resize_reaches_the_program_and_the_session_knows_its_new_size()
	{
		TerminalSize first = new(100, 30);
		(ConPtySession session, FakePseudoConsole console) = await StartAsync(TestContext.CancellationToken, size: first);

		await using (session)
		{
			Assert.AreEqual(first, session.Size);

			await session.ResizeAsync(new TerminalSize(120, 40), TestContext.CancellationToken);
			await session.ResizeAsync(new TerminalSize(90, 25), TestContext.CancellationToken);

			CollectionAssert.AreEqual(new[] { new TerminalSize(120, 40), new TerminalSize(90, 25) }, console.Resizes.ToArray());
			Assert.AreEqual(new TerminalSize(90, 25), session.Size);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task Something_that_is_no_size_is_refused_and_changes_nothing()
	{
		(ConPtySession session, FakePseudoConsole console) = await StartAsync(TestContext.CancellationToken);

		await using (session)
		{
			await Assert.ThrowsAsync<ArgumentException>(async () => await session.ResizeAsync(default, TestContext.CancellationToken));

			Assert.AreEqual(0, console.Resizes.Count);
			Assert.AreEqual(TerminalSize.Default, session.Size);
		}

		await Assert.ThrowsAsync<ArgumentException>(async () => await ConPtySession.StartAsync(new FakePseudoConsoleFactory(), Shell, default, null, null, TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task A_program_that_exits_ends_the_session_with_its_exit_code_and_its_last_words_are_still_read()
	{
		CapturingLogger logger = new();
		(ConPtySession session, FakePseudoConsole console) = await StartAsync(TestContext.CancellationToken, logger: logger);

		await using (session)
		{
			console.Say("goodbye");
			console.Exit(3);

			TerminalEnd end = await session.Completion.WaitAsync(Patience, TestContext.CancellationToken);

			Assert.AreEqual(new TerminalEnd(TerminalEndReason.Exited, 3), end);
			Assert.AreEqual("goodbye", Encoding.UTF8.GetString(await new TerminalScreen(session).ReadToEndAsync(Patience, TestContext.CancellationToken)));
			Assert.AreEqual(1, console.CloseCalls, "the console is closed once the program is gone");
			Assert.AreEqual(0, console.TerminateCalls, "a program that ended by itself is not ended again");

			await WaitUntilAsync(() => Said(logger, LogLevel.Information, "ended: Exited"), Patience, "the end to be logged", TestContext.CancellationToken);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task After_the_program_ended_typing_and_resizing_are_refused_as_a_closed_terminal()
	{
		(ConPtySession session, FakePseudoConsole console) = await StartAsync(TestContext.CancellationToken);

		await using (session)
		{
			console.Exit(0);

			await session.Completion.WaitAsync(Patience, TestContext.CancellationToken);

			TerminalException typing = await Assert.ThrowsAsync<TerminalException>(async () => await session.WriteAsync(new byte[] { 1 }, TestContext.CancellationToken));
			TerminalException resizing = await Assert.ThrowsAsync<TerminalException>(async () => await session.ResizeAsync(new TerminalSize(90, 25), TestContext.CancellationToken));

			Assert.AreEqual(TerminalFailureReason.Closed, typing.Reason);
			Assert.AreEqual(TerminalFailureReason.Closed, resizing.Reason);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task A_console_that_never_ends_its_pipe_does_not_hold_the_session_after_the_program_ended()
	{
		CapturingLogger logger = new();
		(ConPtySession session, FakePseudoConsole console) = await StartAsync(TestContext.CancellationToken, Options(disposeTimeout: TimeSpan.FromMilliseconds(300)), logger, prepare: static console => console.EndOutputOnClose = false);

		try
		{
			console.Say("last words");
			console.Exit(7);

			TerminalEnd end = await session.Completion.WaitAsync(Patience, TestContext.CancellationToken);

			Assert.AreEqual(new TerminalEnd(TerminalEndReason.Exited, 7), end);
			Assert.IsTrue(Said(logger, LogLevel.Warning, "stayed silent"), "it is said that the system did not end the pipe");
			Assert.AreEqual("last words", Encoding.UTF8.GetString(await ReadBytesAsync(session, 10, TestContext.CancellationToken)), "what was printed is not lost");

			await session.DisposeAsync();

			Assert.IsTrue(Said(logger, LogLevel.Warning, "takes long"), "closing a console that does not end is said, and not waited for");
		}
		finally
		{
			console.EndOutput();
			await session.Teardown.WaitAsync(Patience, TestContext.CancellationToken);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task Output_that_waits_for_a_slow_reader_is_not_a_silent_pipe()
	{
		const int Limit = SshTerminalOptions.MinOutputBufferLimit;

		CapturingLogger logger = new();
		(ConPtySession session, FakePseudoConsole console) = await StartAsync(TestContext.CancellationToken, Options(limit: Limit), logger);

		await using (session)
		{
			byte[] expected = Pattern(1024 * 1024);
			Task program = Task.Run(() => console.Say(expected), TestContext.CancellationToken);

			await WaitUntilAsync(() => session.BufferedBytes >= Limit, Patience, "the queue to fill up", TestContext.CancellationToken);

			// The program is gone, and its output is still on its way: a reader that is slower than the quiet time is not a pipe that ended without a word.
			console.Exit(0);

			await Task.Delay(700, TestContext.CancellationToken);

			Assert.IsFalse(session.Completion.IsCompleted, "the output is not read yet, so the session is not over");
			Assert.IsFalse(Said(logger, LogLevel.Warning, "stayed silent"));

			byte[] actual = await ReadBytesAsync(session, expected.Length, TestContext.CancellationToken);

			await program;

			TerminalEnd end = await session.Completion.WaitAsync(Patience, TestContext.CancellationToken);

			Assert.AreEqual(new TerminalEnd(TerminalEndReason.Exited, 0), end);
			Assert.IsTrue(expected.AsSpan().SequenceEqual(actual), "every byte arrived");
			Assert.IsFalse(Said(logger, LogLevel.Warning, "stayed silent"));
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task Disposing_ends_the_program_and_closes_the_console_and_the_reader_gets_no_more()
	{
		(ConPtySession session, FakePseudoConsole console) = await StartAsync(TestContext.CancellationToken);

		console.Say("never read");

		await session.DisposeAsync();

		Assert.AreEqual(new TerminalEnd(TerminalEndReason.Disposed, null), await session.Completion.WaitAsync(Patience, TestContext.CancellationToken));
		Assert.AreEqual(1, console.TerminateCalls, "the program is ended");
		Assert.IsGreaterThanOrEqualTo(1, console.CloseCalls, "the console is closed");
		Assert.AreEqual(1, console.DisposeCalls, "the handles are closed");
		Assert.AreEqual(0, await session.ReadAsync(new byte[16], TestContext.CancellationToken), "a reader gets nothing more");
		Assert.AreEqual(0, session.BufferedBytes);

		await session.DisposeAsync();

		Assert.AreEqual(1, console.TerminateCalls, "a second disposal does nothing");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task A_console_that_closes_only_when_its_output_is_read_does_not_make_the_disposal_wait_for_a_reader()
	{
		CapturingLogger logger = new();
		(ConPtySession session, FakePseudoConsole console) = await StartAsync(TestContext.CancellationToken, Options(disposeTimeout: TimeSpan.FromSeconds(10)), logger, prepare: static console => console.FinalFrame = Pattern(1024 * 1024));

		await session.DisposeAsync();

		Assert.AreEqual(1, console.DisposeCalls, "the handles were closed within the time that the disposal waits");
		Assert.IsFalse(Said(logger, LogLevel.Warning, "takes long"), "it did not time out");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task Disposing_gives_back_a_write_that_waits_for_the_program_and_the_one_behind_it()
	{
		(ConPtySession session, FakePseudoConsole _) = await StartAsync(TestContext.CancellationToken);

		// The program does not read what is typed: the first write waits in the pipe, the second waits for the first.
		Task first = session.WriteAsync(new byte[2 * 1024 * 1024], TestContext.CancellationToken).AsTask();
		Task second = session.WriteAsync(new byte[] { 1 }, TestContext.CancellationToken).AsTask();

		await Task.Delay(300, TestContext.CancellationToken);

		Assert.IsFalse(first.IsCompleted);
		Assert.IsFalse(second.IsCompleted);

		await session.DisposeAsync();

		await Assert.ThrowsAsync<ObjectDisposedException>(async () => await first.WaitAsync(Patience, TestContext.CancellationToken));
		await Assert.ThrowsAsync<ObjectDisposedException>(async () => await second.WaitAsync(Patience, TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task A_write_that_is_canceled_returns_its_caller_and_a_canceled_one_does_not_begin()
	{
		(ConPtySession session, FakePseudoConsole console) = await StartAsync(TestContext.CancellationToken);

		await using (session)
		{
			using CancellationTokenSource cancel = new();
			Task stuck = session.WriteAsync(new byte[2 * 1024 * 1024], cancel.Token).AsTask();

			await Task.Delay(300, TestContext.CancellationToken);
			await cancel.CancelAsync();

			await Assert.ThrowsAsync<OperationCanceledException>(async () => await stuck.WaitAsync(Patience, TestContext.CancellationToken));

			using CancellationTokenSource canceled = new();

			await canceled.CancelAsync();

			await Assert.ThrowsAsync<OperationCanceledException>(async () => await session.WriteAsync(new byte[] { 1 }, canceled.Token));
			await Assert.ThrowsAsync<OperationCanceledException>(async () => await session.ResizeAsync(new TerminalSize(90, 25), canceled.Token));

			Assert.AreEqual(0, console.Resizes.Count, "a resize that was canceled before it began is not made");
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task What_is_typed_after_a_canceled_write_comes_after_the_piece_that_was_on_its_way_and_nothing_is_reordered()
	{
		(ConPtySession session, FakePseudoConsole console) = await StartAsync(TestContext.CancellationToken);

		await using (session)
		{
			using CancellationTokenSource cancel = new();
			byte[] big = Pattern(512 * 1024);
			Task stuck = session.WriteAsync(big, cancel.Token).AsTask();

			await Task.Delay(300, TestContext.CancellationToken);
			await cancel.CancelAsync();
			await Assert.ThrowsAsync<OperationCanceledException>(async () => await stuck.WaitAsync(Patience, TestContext.CancellationToken));

			// The piece that waits for the pipe is still being written; the next write waits for it, and the program reads only now.
			Task next = session.WriteAsync(new byte[] { 9, 9, 9 }, TestContext.CancellationToken).AsTask();
			Task<byte[]> reading = console.ReadInputToEndAsync(TestContext.CancellationToken);

			await next.WaitAsync(Patience, TestContext.CancellationToken);

			console.EndInput();

			byte[] received = await reading.WaitAsync(Patience, TestContext.CancellationToken);
			int before = received.Length - 3;

			Assert.IsGreaterThan(0, before);
			Assert.AreEqual(0, before % ConPtySession.WriteChunkSize, "whole pieces: a cancel stops between two of them");
			Assert.IsLessThan(big.Length, before, "the rest of the canceled write was not sent");
			Assert.IsTrue(big.AsSpan(0, before).SequenceEqual(received.AsSpan(0, before)), "what came first is the start of what was typed first, whole and in order");
			CollectionAssert.AreEqual(new byte[] { 9, 9, 9 }, received[before..], "what was typed later comes last");
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task A_program_that_cannot_be_started_is_a_terminal_exception_and_is_logged_by_its_type_only()
	{
		CapturingLogger logger = new();
		TerminalException refused = new(TerminalFailureReason.Refused, "the system said no");
		FakePseudoConsoleFactory factory = new() { Create = _ => throw refused };

		TerminalException thrown = await Assert.ThrowsAsync<TerminalException>(async () => await ConPtySession.StartAsync(factory, Shell, TerminalSize.Default, Options(), logger, TestContext.CancellationToken));

		Assert.AreSame(refused, thrown, "what the system side says is not wrapped again");
		Assert.IsTrue(Said(logger, LogLevel.Warning, "could not be started"));
		Assert.IsFalse(logger.Messages.Any(message => message.Contains("the system said no", StringComparison.Ordinal)), "what the failure said stays out of the log");
		Assert.IsFalse(logger.Messages.Any(message => message.Contains(Shell.Executable, StringComparison.Ordinal)), "the path of the program stays out of the log");

		InvalidOperationException other = new("words that must stay out of the log");

		factory.Create = _ => throw other;
		logger = new CapturingLogger();

		TerminalException wrapped = await Assert.ThrowsAsync<TerminalException>(async () => await ConPtySession.StartAsync(factory, Shell, TerminalSize.Default, Options(), logger, TestContext.CancellationToken));

		Assert.AreEqual(TerminalFailureReason.Failed, wrapped.Reason);
		Assert.AreSame(other, wrapped.InnerException, "the cause is kept for the one who debugs");
		Assert.IsTrue(Said(logger, LogLevel.Warning, nameof(InvalidOperationException)));
		Assert.IsFalse(logger.Messages.Any(message => message.Contains("must stay out of the log", StringComparison.Ordinal)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task A_start_that_is_canceled_while_the_system_works_closes_what_the_system_made()
	{
		using ManualResetEventSlim release = new();
		using ManualResetEventSlim began = new();
		FakePseudoConsole made = new();
		FakePseudoConsoleFactory factory = new()
		{
			Create = _ =>
			{
				began.Set();
				release.Wait();

				return made;
			},
		};

		using CancellationTokenSource cancel = new();
		Task<ConPtySession> starting = ConPtySession.StartAsync(factory, Shell, TerminalSize.Default, Options(), null, cancel.Token);

		await WaitUntilAsync(() => began.IsSet, Patience, "the system to begin", TestContext.CancellationToken);
		await cancel.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(async () => await starting.WaitAsync(Patience, TestContext.CancellationToken));

		release.Set();

		await WaitUntilAsync(() => made.DisposeCalls is 1, Patience, "what the system made to be closed", TestContext.CancellationToken);

		Assert.IsGreaterThanOrEqualTo(1, made.TerminateCalls, "its program was ended");

		using CancellationTokenSource early = new();

		await early.CancelAsync();
		factory.Create = _ => throw new InvalidOperationException("must not be called");

		await Assert.ThrowsAsync<OperationCanceledException>(async () => await ConPtySession.StartAsync(factory, Shell, TerminalSize.Default, Options(), null, early.Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task The_program_is_started_with_the_command_line_the_shell_describes_in_the_folder_it_was_given()
	{
		FakePseudoConsoleFactory factory = new();
		LocalShell shell = new("gitbash", "Git Bash", @"C:\Program Files\Git\bin\bash.exe", ["--login", "-i"]);
		ConPtyOptions options = new() { WorkingDirectory = @"C:\Work\Project" };
		TerminalSize size = new(132, 43);

		await using ConPtySession session = await ConPtySession.StartAsync(factory, shell, size, options, null, TestContext.CancellationToken);

		Assert.AreEqual(new PseudoConsoleStart(@"C:\Program Files\Git\bin\bash.exe", "\"C:\\Program Files\\Git\\bin\\bash.exe\" --login -i", @"C:\Work\Project", size), factory.Started);
		Assert.AreEqual("Git Bash", session.Title);
		Assert.AreEqual(size, session.Size);
		Assert.AreEqual(4242, session.ProcessId);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task Every_buffer_goes_back_to_the_pool_cleared_whatever_was_read_and_whatever_was_not()
	{
		RecordingArrayPool pool = new();
		(ConPtySession session, FakePseudoConsole console) = await StartAsync(TestContext.CancellationToken, Options(pool));

		// Less than the queue takes at once, so that the program is not held back and the output is still waiting when the session is closed.
		console.Say(Pattern(30 * 1024));

		await Task.WhenAll(session.WriteAsync(Pattern(40 * 1024), TestContext.CancellationToken).AsTask(), console.ReadInputAsync(40 * 1024, TestContext.CancellationToken));
		await WaitUntilAsync(() => session.BufferedBytes > 0, Patience, "output to wait", TestContext.CancellationToken);
		await session.DisposeAsync();
		await session.Teardown.WaitAsync(Patience, TestContext.CancellationToken);

		await WaitUntilAsync(() => pool.Outstanding is 0, Patience, "every buffer to be given back", TestContext.CancellationToken);

		Assert.IsGreaterThan(0, pool.Rented);
		pool.AssertNothingWentWrong();
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task A_failure_of_ours_while_the_output_is_read_ends_the_terminal_as_failed_and_is_logged_by_its_type_only()
	{
		CapturingLogger logger = new();
		(ConPtySession session, FakePseudoConsole console) = await StartAsync(TestContext.CancellationToken, logger: logger, prepare: static console => console.OutputOverride = new FailingStream(new InvalidOperationException("words of the failure that must stay out of the log")));

		await using (session)
		{
			TerminalEnd end = await session.Completion.WaitAsync(Patience, TestContext.CancellationToken);

			Assert.AreEqual(TerminalEndReason.Failed, end.Reason);
			Assert.IsTrue(Said(logger, LogLevel.Error, nameof(InvalidOperationException)));
			Assert.IsFalse(logger.Messages.Any(static message => message.Contains("must stay out of the log", StringComparison.Ordinal)));

			await WaitUntilAsync(() => console.TerminateCalls > 0, Patience, "the program to be ended", TestContext.CancellationToken);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task A_pipe_that_breaks_under_the_read_is_the_end_of_the_output_and_a_program_that_outlives_it_is_ended()
	{
		CapturingLogger logger = new();
		(ConPtySession session, FakePseudoConsole console) = await StartAsync(TestContext.CancellationToken, logger: logger, prepare: static console => console.OutputOverride = new FailingStream(new IOException("The pipe is being closed.")));

		await using (session)
		{
			TerminalEnd end = await session.Completion.WaitAsync(Patience, TestContext.CancellationToken);

			Assert.AreEqual(TerminalEndReason.Failed, end.Reason, "the program did not end, so something went wrong");
			Assert.IsTrue(Said(logger, LogLevel.Warning, "while its program still ran"));
			Assert.IsFalse(Said(logger, LogLevel.Error, "error of its own"), "a broken pipe is the end of a pipe, not a defect");
			Assert.IsGreaterThanOrEqualTo(1, console.TerminateCalls, "the program was ended");
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task The_exit_code_of_a_program_that_is_reported_after_its_pipe_ended_is_still_the_end_of_the_session()
	{
		CapturingLogger logger = new();
		(ConPtySession session, FakePseudoConsole console) = await StartAsync(TestContext.CancellationToken, Options(exitGrace: TimeSpan.FromSeconds(20)), logger);

		await using (session)
		{
			console.Say("tail");
			console.EndOutput();

			await Task.Delay(50, TestContext.CancellationToken);

			Assert.IsFalse(session.Completion.IsCompleted, "the program has not been reported yet");

			console.Exit(5);

			Assert.AreEqual(new TerminalEnd(TerminalEndReason.Exited, 5), await session.Completion.WaitAsync(Patience, TestContext.CancellationToken));
			Assert.AreEqual("tail", Encoding.UTF8.GetString(await new TerminalScreen(session).ReadToEndAsync(Patience, TestContext.CancellationToken)));
			Assert.IsFalse(Said(logger, LogLevel.Warning, "while its program still ran"));
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task A_read_that_is_canceled_loses_no_output()
	{
		(ConPtySession session, FakePseudoConsole console) = await StartAsync(TestContext.CancellationToken);

		await using (session)
		{
			using CancellationTokenSource cancel = new();
			byte[] buffer = new byte[64];
			Task<int> waiting = session.ReadAsync(buffer, cancel.Token).AsTask();

			await Task.Delay(100, TestContext.CancellationToken);
			await cancel.CancelAsync();

			await Assert.ThrowsAsync<OperationCanceledException>(async () => await waiting);

			console.Say("after");

			Assert.AreEqual("after", await new TerminalScreen(session).ReadUntilAsync("after", Patience, TestContext.CancellationToken));
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task A_resize_that_is_canceled_still_reaches_the_program_before_the_one_that_came_after_it()
	{
		using ManualResetEventSlim busy = new();
		(ConPtySession session, FakePseudoConsole console) = await StartAsync(TestContext.CancellationToken, prepare: console => console.ResizeGate = busy);

		await using (session)
		{
			using CancellationTokenSource cancel = new();
			TerminalSize older = new(100, 30);
			TerminalSize newer = new(120, 40);
			Task first = session.ResizeAsync(older, cancel.Token).AsTask();

			await Task.Delay(200, TestContext.CancellationToken);
			await cancel.CancelAsync();
			await Assert.ThrowsAsync<OperationCanceledException>(async () => await first.WaitAsync(Patience, TestContext.CancellationToken));

			Task second = session.ResizeAsync(newer, TestContext.CancellationToken).AsTask();

			await Task.Delay(200, TestContext.CancellationToken);

			Assert.IsFalse(second.IsCompleted, "the newer size waits for the older one, or the program would end with the older");

			busy.Set();

			await second.WaitAsync(Patience, TestContext.CancellationToken);

			CollectionAssert.AreEqual(new[] { older, newer }, console.Resizes.ToArray(), "both reached the program, in the order they were asked");
			Assert.AreEqual(newer, session.Size);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task A_size_is_the_size_of_the_session_only_once_the_console_has_it()
	{
		(ConPtySession session, FakePseudoConsole console) = await StartAsync(TestContext.CancellationToken, prepare: console => console.ResizeFailure = new IOException("The console is gone."));

		await using (session)
		{
			TerminalException failure = await Assert.ThrowsAsync<TerminalException>(async () => await session.ResizeAsync(new TerminalSize(120, 40), TestContext.CancellationToken));

			Assert.AreEqual(TerminalFailureReason.Closed, failure.Reason);
			Assert.IsInstanceOfType<IOException>(failure.InnerException);
			Assert.AreEqual(TerminalSize.Default, session.Size, "the size did not change");
			Assert.AreEqual(0, console.Resizes.Count);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task Typing_into_a_pipe_that_is_broken_is_a_closed_terminal_and_a_defect_of_ours_is_not_hidden()
	{
		(ConPtySession broken, FakePseudoConsole _) = await StartAsync(TestContext.CancellationToken, prepare: console => console.InputOverride = new FailingStream(new IOException("Broken pipe")));

		await using (broken)
		{
			TerminalException failure = await Assert.ThrowsAsync<TerminalException>(async () => await broken.WriteAsync(new byte[] { 1 }, TestContext.CancellationToken));

			Assert.AreEqual(TerminalFailureReason.Closed, failure.Reason);
			Assert.IsInstanceOfType<IOException>(failure.InnerException);
		}

		(ConPtySession defective, FakePseudoConsole _) = await StartAsync(TestContext.CancellationToken, prepare: console => console.InputOverride = new FailingStream(new InvalidOperationException("a defect")));

		await using (defective)
		{
			InvalidOperationException found = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await defective.WriteAsync(new byte[] { 1 }, TestContext.CancellationToken));

			Assert.AreEqual("a defect", found.Message);
		}
	}

	[TestMethod]
	public async Task One_chunk_is_written_and_flushed_and_the_copy_goes_back_to_the_pool_cleared_in_every_case()
	{
		RecordingArrayPool pool = new();
		byte[] copy = pool.Rent(10);
		using MemoryStream target = new();

		copy.AsSpan(0, 4).Fill(7);

		ConPtySession.Send(target, copy, 4, pool, TestContext.CancellationToken);

		CollectionAssert.AreEqual(new byte[] { 7, 7, 7, 7 }, target.ToArray(), "only the length that was asked for");
		Assert.AreEqual(0, pool.Outstanding);

		byte[] canceled = pool.Rent(10);
		using CancellationTokenSource cancel = new();

		await cancel.CancelAsync();

		_ = Assert.Throws<OperationCanceledException>(() => ConPtySession.Send(target, canceled, 4, pool, cancel.Token));

		Assert.AreEqual(4, target.Length, "a canceled call writes nothing");
		Assert.AreEqual(0, pool.Outstanding);

		byte[] failing = pool.Rent(10);

		_ = Assert.Throws<IOException>(() => ConPtySession.Send(new FailingStream(new IOException()), failing, 4, pool, TestContext.CancellationToken));

		Assert.AreEqual(0, pool.Outstanding, "a failed write gives the copy back too");
		pool.AssertNothingWentWrong();
	}

	[TestMethod]
	public void What_a_call_that_needs_a_running_terminal_fails_with_depends_on_how_the_session_ended()
	{
		InvalidOperationException inner = new();

		Assert.IsInstanceOfType<ObjectDisposedException>(ConPtySession.EndedError(new TerminalEnd(TerminalEndReason.Disposed, null)));

		foreach (TerminalEndReason reason in new[] { TerminalEndReason.Exited, TerminalEndReason.Closed, TerminalEndReason.ConnectionLost })
		{
			TerminalException closed = Assert.IsInstanceOfType<TerminalException>(ConPtySession.EndedError(new TerminalEnd(reason, 0), inner));

			Assert.AreEqual(TerminalFailureReason.Closed, closed.Reason, reason.ToString());
			Assert.AreSame(inner, closed.InnerException);
		}

		TerminalException failed = Assert.IsInstanceOfType<TerminalException>(ConPtySession.EndedError(new TerminalEnd(TerminalEndReason.Failed, null), inner));

		Assert.AreEqual(TerminalFailureReason.Failed, failed.Reason);
		Assert.AreSame(inner, failed.InnerException);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task A_program_that_stays_and_a_pipe_that_never_ends_are_not_waited_for_longer_than_the_disposal_may_take()
	{
		CapturingLogger logger = new();
		(ConPtySession session, FakePseudoConsole console) = await StartAsync(TestContext.CancellationToken, Options(disposeTimeout: TimeSpan.FromMilliseconds(300)), logger, prepare: static console =>
		{
			console.TerminateExitCode = null;
			console.ExitOnClose = false;
			console.EndOutputOnClose = false;
		});

		try
		{
			await session.DisposeAsync();

			Assert.IsTrue(Said(logger, LogLevel.Warning, "takes long"));
			Assert.AreEqual(0, console.DisposeCalls, "the handles are closed when the program and the pipe are done, not before");
		}
		finally
		{
			console.Exit(0);
			console.EndOutput();
			await session.Teardown.WaitAsync(Patience, TestContext.CancellationToken);
		}

		Assert.AreEqual(1, console.DisposeCalls, "and then they are closed");
	}
}
