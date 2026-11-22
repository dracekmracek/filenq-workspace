// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Text;
using Renci.SshNet;
using static FilenQ.Terminal.Tests.TerminalTestHelpers;

namespace FilenQ.Terminal.Tests;

/// <summary>What happens to output and to failures while a session is still being opened: nobody can read yet, and the server goes on.</summary>
[TestClass]
public sealed class SshTerminalOpeningTests
{
	private const string Ready = "READY\n";

	public TestContext TestContext { get; set; } = null!;

	/// <summary>The numbers from <paramref name="from"/> to <paramref name="to"/> as the terminal prints them, and the line that ends them.</summary>
	private static string Printed(int from, int to)
	{
		StringBuilder text = new();

		for (int number = from; number <= to; number++)
			_ = text.Append(CultureInfo.InvariantCulture, $"{number}\n");

		return text.Append(CultureInfo.InvariantCulture, $"END {to}\n").ToString();
	}

	/// <summary>Compares two byte sequences and, where they differ, shows what is around the first difference: an index alone says nothing about a stream.</summary>
	private static void AssertSameBytes(byte[] expected, byte[] actual)
	{
		int common = Math.Min(expected.Length, actual.Length);
		int at = 0;

		while (at < common && expected[at] == actual[at])
			at++;

		if (at == common && expected.Length == actual.Length)
			return;

		static string Around(byte[] bytes, int index)
			=> Encoding.ASCII.GetString(bytes, Math.Max(0, index - 30), Math.Min(60, bytes.Length - Math.Max(0, index - 30))).Replace("\r", "<CR>", StringComparison.Ordinal).Replace("\n", "<LF>", StringComparison.Ordinal);

		Assert.Fail($"The streams differ at byte {at} (expected {expected.Length} bytes, got {actual.Length}). Expected around it: [{Around(expected, at)}] Got: [{Around(actual, at)}]");
	}

	private static Task AskForNumbersAsync(ShellStream shell, int from, int to)
	{
		return Task.Run(() =>
		{
			shell.Write(Encoding.ASCII.GetBytes(FormattableString.Invariant($"{from} {to}\n")));
			shell.Flush();
		});
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Output_that_arrives_while_the_session_is_still_opening_is_neither_lost_nor_reordered_nor_waited_for()
	{
		const int Early = 5_000;
		const int Late = 200_000;

		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync(FixtureProgram.Numbers));
		SshTerminalOptions options = new() { OutputBufferLimit = SshTerminalOptions.MinOutputBufferLimit };
		long queuedWhileOpening = 0;

		async Task AtStageAsync(SshTerminalSession opening, OpeningStage stage)
		{
			switch (stage)
			{
				case OpeningStage.ShellCreated:
					ShellStream shell = opening.RawShell;

					// Nobody listens to the stream yet: what the program prints from here on waits in it, and nothing announces that it is there.
					await WaitUntilAsync(() => shell.Length >= Ready.Length, Patience, "the program printed its first line", TestContext.CancellationToken);
					await AskForNumbersAsync(shell, 1, Early);
					await WaitUntilAsync(() => shell.Length >= Ready.Length + Encoding.ASCII.GetByteCount(Printed(1, Early)), Patience, "the first numbers wait in the stream", TestContext.CancellationToken);
					break;

				case OpeningStage.Subscribed:
					// The session listens and nobody reads yet. Output goes on arriving, far more than the limit: the session may not wait for room now.
					await AskForNumbersAsync(opening.RawShell, Early + 1, Late);
					await WaitUntilAsync(() => opening.BufferedBytes >= 10 * SshTerminalOptions.MinOutputBufferLimit, Patience, "output queues up past the limit while the session opens", TestContext.CancellationToken);
					queuedWhileOpening = opening.BufferedBytes;
					break;

				default:
					break;
			}
		}

		await using SshTerminalSession session = await SshTerminalSession.ConnectAsync(server.Connection(), TerminalSize.Default, options, AtStageAsync, TestContext.CancellationToken);
		TerminalScreen screen = new(session);

		byte[] got = await screen.ReadBytesUntilAsync(Encoding.ASCII.GetBytes($"END {Late}\n"), Patience, TestContext.CancellationToken);

		AssertSameBytes(Encoding.ASCII.GetBytes(Ready + Printed(1, Early) + Printed(Early + 1, Late)), got);
		Assert.IsGreaterThanOrEqualTo(10 * SshTerminalOptions.MinOutputBufferLimit, queuedWhileOpening);

		Assert.AreEqual(0, session.BufferedBytes, "everything that was queued has been read");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Output_that_was_all_there_before_the_session_listened_is_delivered_whole_although_nothing_comes_after_it()
	{
		const int OutputBytes = 102_400;
		const string Last = "THE END\n";

		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync(FixtureProgram.PrintsMuchAtOnce));

		async Task AtStageAsync(SshTerminalSession opening, OpeningStage stage)
		{
			if (stage is not OpeningStage.ShellCreated)
				return;

			ShellStream shell = opening.RawShell;

			// Nobody listens to the stream yet, and the program has nothing more to print: no event will tell that the output is there, and it is more than one read takes.
			await WaitUntilAsync(() => shell.Length >= OutputBytes + 1 + Last.Length, Patience, "all of the output waits in the stream", TestContext.CancellationToken);
		}

		await using SshTerminalSession session = await SshTerminalSession.ConnectAsync(server.Connection(), TerminalSize.Default, null, AtStageAsync, TestContext.CancellationToken);
		TerminalScreen screen = new(session);

		byte[] got = await screen.ReadBytesUntilAsync(Encoding.ASCII.GetBytes(Last), Patience, TestContext.CancellationToken);

		Assert.HasCount(OutputBytes + 1 + Last.Length, got);
		Assert.AreEqual(-1, got.AsSpan(0, OutputBytes).IndexOfAnyExcept((byte)'x'), "what the program printed, and nothing else");
		Assert.AreEqual("\n" + Last, Encoding.ASCII.GetString(got.AsSpan(OutputBytes)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_stops_answering_while_the_terminal_is_opened_is_a_timeout_that_names_it_and_the_connection_is_released()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		SshTerminalOptions options = new() { OpenTimeout = TimeSpan.FromSeconds(1) };

		try
		{
			TerminalException timedOut = await Assert.ThrowsAsync<TerminalException>(
				() => SshTerminalSession.ConnectAsync(
					server.Connection(),
					TerminalSize.Default,
					options,
					async (_, stage) =>
					{
						// Authenticated, and the terminal is not asked for yet: from here on the server answers nothing.
						if (stage is OpeningStage.Connected)
							await server.Sshd.FreezeServerAsync();
					},
					TestContext.CancellationToken));

			Assert.AreEqual(TerminalFailureReason.TimedOut, timedOut.Reason);
			Assert.IsInstanceOfType<TimeoutException>(timedOut.InnerException);
			Assert.Contains("[127.0.0.1]:" + server.Sshd.Port.ToString(CultureInfo.InvariantCulture), timedOut.Message, "it says which server");
		}
		finally
		{
			await server.Sshd.ResumeServerAsync();
		}

		await WaitUntilAsync(async () => await server.Sshd.CountConnectionsAsync() is 0, Patience, "the server has no connection left", TestContext.CancellationToken);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_watch_of_the_connection_stops_when_the_session_ends_however_it_ends()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());

		// The watch would look again only after half a minute: what stops it sooner is the end of the session.
		static Task SlowWatchAsync(SshTerminalSession opening, OpeningStage stage)
		{
			if (stage is OpeningStage.Connected)
			{
				opening.WatchInterval = TimeSpan.FromSeconds(30);
				opening.WatchGrace = TimeSpan.FromSeconds(30);
			}

			return Task.CompletedTask;
		}

		await using (SshTerminalSession exited = await SshTerminalSession.ConnectAsync(server.Connection(), TerminalSize.Default, null, SlowWatchAsync, TestContext.CancellationToken))
		{
			_ = await new TerminalScreen(exited).ReadReadyAsync(TestContext.CancellationToken);

			Assert.IsFalse(exited.WatchTask.IsCompleted, "the watch runs as long as the terminal is open");

			await exited.SendLineAsync("exit", TestContext.CancellationToken);
			_ = await exited.Completion.WaitAsync(Patience, TestContext.CancellationToken);

			await exited.WatchTask.WaitAsync(Patience, TestContext.CancellationToken);
		}

		SshTerminalSession closing = await SshTerminalSession.ConnectAsync(server.Connection(), TerminalSize.Default, null, SlowWatchAsync, TestContext.CancellationToken);
		_ = await new TerminalScreen(closing).ReadReadyAsync(TestContext.CancellationToken);

		Assert.IsFalse(closing.WatchTask.IsCompleted);

		Task watch = closing.WatchTask;

		await closing.DisposeAsync();
		await watch.WaitAsync(Patience, TestContext.CancellationToken);
	}
}
