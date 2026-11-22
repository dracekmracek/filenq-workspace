// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Globalization;
using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using Microsoft.Extensions.Logging;
using static FilenQ.Terminal.Tests.TerminalTestHelpers;

namespace FilenQ.Terminal.Tests;

/// <summary>How a terminal ends, who is told, and what is left of the program and of the connection afterwards.</summary>
[TestClass]
public sealed class SshTerminalLifecycleTests
{
	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_program_that_exits_ends_the_session_as_closed_and_what_it_printed_is_still_read()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);
		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);

		await session.SendLineAsync("exit 3", TestContext.CancellationToken);

		TerminalEnd end = await session.Completion.WaitAsync(Patience, TestContext.CancellationToken);

		// The server sends the exit code, but the SSH library does not hand it out: the end is known, the code is not.
		Assert.AreEqual(TerminalEndReason.Closed, end.Reason);
		Assert.IsNull(end.ExitCode);

		// The echo of the last command was printed before the end, and is read after it.
		Assert.AreEqual("exit 3\r\n", System.Text.Encoding.UTF8.GetString(await screen.ReadToEndAsync(Patience, TestContext.CancellationToken)));
		Assert.IsTrue(screen.AtEnd);
		Assert.AreEqual(0, await session.ReadAsync(new byte[16], TestContext.CancellationToken), "the end stays the end");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_program_that_ends_at_once_still_has_its_last_words_read_and_is_a_closed_terminal_not_a_lost_connection()
	{
		// The server closes the channel and then the connection within moments of the shell starting, before and while the terminal is being set up:
		// the order in which the library notices these things is not ours to choose. Repeated, because the race is in the timing.
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync(FixtureProgram.PrintsAndExits));

		for (int round = 0; round < 25; round++)
		{
			await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);
			TerminalScreen screen = new(session);

			Assert.AreEqual("LAST WORDS\r\n", System.Text.Encoding.UTF8.GetString(await screen.ReadToEndAsync(Patience, TestContext.CancellationToken)), $"round {round}");

			TerminalEnd end = await session.Completion.WaitAsync(Patience, TestContext.CancellationToken);

			Assert.AreEqual(TerminalEndReason.Closed, end.Reason, $"round {round}: the program ended, the connection did not break");
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Closing_the_session_hangs_up_the_program_that_runs_in_it()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);
		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);

		await session.SendLineAsync("pid", TestContext.CancellationToken);
		_ = await screen.ReadUntilAsync("PID=", Patience, TestContext.CancellationToken);
		int processId = ParseProcessId("PID=" + await screen.ReadUntilAsync("\r\n", Patience, TestContext.CancellationToken));

		await session.SendLineAsync("sleep", TestContext.CancellationToken);
		_ = await screen.ReadUntilAsync("SLEEPING\r\n", Patience, TestContext.CancellationToken);

		Assert.IsTrue(IsProcessRunning(processId), "positive control: the program is there before the session is closed");

		await session.DisposeAsync();

		await WaitUntilAsync(() => !IsProcessRunning(processId), Patience, "the program on the server is gone", TestContext.CancellationToken);
		await WaitUntilAsync(async () => await server.Sshd.CountConnectionsAsync() is 0, Patience, "the server has no connection left", TestContext.CancellationToken);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Closing_a_session_whose_program_prints_without_end_and_whose_reader_is_gone_does_not_wait_for_the_reader()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken, options: new SshTerminalOptions { OutputBufferLimit = SshTerminalOptions.MinOutputBufferLimit });
		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);

		await session.SendLineAsync($"flood {256 * 1024 * 1024}", TestContext.CancellationToken);
		await WaitUntilAsync(() => session.BufferedBytes >= SshTerminalOptions.MinOutputBufferLimit, Patience, "the producer is held back", TestContext.CancellationToken);

		Stopwatch clock = Stopwatch.StartNew();

		await session.DisposeAsync();

		Assert.IsLessThan(TimeSpan.FromSeconds(8), clock.Elapsed, "the thread that the library delivers output on was let go, so closing did not wait for it");
		Assert.AreEqual(0, session.BufferedBytes, "what was queued is dropped");
		Assert.AreEqual(0, await session.ReadAsync(new byte[16], TestContext.CancellationToken));

		await WaitUntilAsync(async () => await server.Sshd.CountConnectionsAsync() is 0, Patience, "the server has no connection left", TestContext.CancellationToken);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_reader_that_waits_for_output_is_released_when_the_session_is_closed()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);
		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);

		ValueTask<int> waiting = session.ReadAsync(new byte[16], TestContext.CancellationToken);

		await Task.Delay(200, TestContext.CancellationToken);
		Assert.IsFalse(waiting.IsCompleted, "the program prints nothing more");

		await session.DisposeAsync();

		Assert.AreEqual(0, await waiting.AsTask().WaitAsync(Patience, TestContext.CancellationToken));
		Assert.AreEqual(TerminalEndReason.Disposed, (await session.Completion).Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_closed_session_refuses_what_needs_the_program_and_closing_twice_is_fine()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);

		await session.DisposeAsync();
		await session.DisposeAsync();

		await Assert.ThrowsAsync<ObjectDisposedException>(async () => await session.WriteAsync(new byte[] { 65 }, TestContext.CancellationToken));
		await Assert.ThrowsAsync<ObjectDisposedException>(async () => await session.ResizeAsync(new TerminalSize(90, 30), TestContext.CancellationToken));
		Assert.AreEqual(TerminalEndReason.Disposed, (await session.Completion).Reason);
		Assert.AreEqual(TerminalSize.Default, session.Size, "a resize that was refused changed nothing");

		// Nothing to send is nothing to do, but not for a session that is gone.
		await Assert.ThrowsAsync<ObjectDisposedException>(async () => await session.WriteAsync(ReadOnlyMemory<byte>.Empty, TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Closing_the_session_from_several_places_at_once_closes_it_once()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);

		await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => session.DisposeAsync().AsTask(), TestContext.CancellationToken)));
		await session.DisposeAsync();

		await WaitUntilAsync(async () => await server.Sshd.CountConnectionsAsync() is 0, Patience, "the server has no connection left", TestContext.CancellationToken);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task After_the_program_ended_writing_and_resizing_fail_with_a_terminal_that_is_closed()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);
		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);
		await session.SendLineAsync("exit", TestContext.CancellationToken);
		_ = await session.Completion.WaitAsync(Patience, TestContext.CancellationToken);

		TerminalException write = await Assert.ThrowsAsync<TerminalException>(async () => await session.WriteAsync(new byte[] { 65 }, TestContext.CancellationToken));
		TerminalException resize = await Assert.ThrowsAsync<TerminalException>(async () => await session.ResizeAsync(new TerminalSize(90, 30), TestContext.CancellationToken));

		Assert.AreEqual(TerminalFailureReason.Closed, write.Reason);
		Assert.AreEqual(TerminalFailureReason.Closed, resize.Reason);
		Assert.AreEqual(TerminalSize.Default, session.Size);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_vanishes_ends_the_session_as_a_lost_connection_and_says_so_once()
	{
		CapturingLogger logger = new();

		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken, logger: logger);
		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);

		await server.Sshd.KillServerAsync();

		TerminalEnd end = await session.Completion.WaitAsync(Patience, TestContext.CancellationToken);

		Assert.AreEqual(TerminalEndReason.ConnectionLost, end.Reason);
		Assert.IsEmpty(await screen.ReadToEndAsync(Patience, TestContext.CancellationToken), "nothing was printed after the kill");

		TerminalException write = await Assert.ThrowsAsync<TerminalException>(async () => await session.WriteAsync(new byte[] { 65 }, TestContext.CancellationToken));

		Assert.AreEqual(TerminalFailureReason.ConnectionLost, write.Reason);

		await Task.Delay(300, TestContext.CancellationToken);

		Assert.AreEqual(1, logger.Messages.Count(static m => m.Contains("lost its connection", StringComparison.Ordinal)), "a loss is reported exactly once");
		Assert.AreEqual(TerminalEndReason.ConnectionLost, (await session.Completion).Reason, "the first reason stays");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_connection_that_is_taken_down_without_the_library_saying_so_is_found_by_the_watch()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);
		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);

		// What a disconnect message from the server does to the library: the stream is disposed, no event is raised, no error is reported.
		int errors = 0;

		session.RawClient.ErrorOccurred += (_, _) => Interlocked.Increment(ref errors);
		session.RawClient.Disconnect();

		TerminalEnd end = await session.Completion.WaitAsync(Patience, TestContext.CancellationToken);

		Assert.AreEqual(TerminalEndReason.ConnectionLost, end.Reason);
		Assert.AreEqual(0, errors, "positive control: the library really said nothing, so the watch is what noticed");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_stream_that_was_closed_without_the_library_saying_so_on_a_connection_that_is_still_up_is_a_terminal_that_is_closed()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);
		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);

		session.RawShell.Dispose();

		TerminalEnd end = await session.Completion.WaitAsync(Patience, TestContext.CancellationToken);

		Assert.AreEqual(TerminalEndReason.Closed, end.Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_gives_no_terminal_refuses_it_and_the_connection_is_released()
	{
		CapturingLogger logger = new();

		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync(program: null));

		TerminalException refused = await Assert.ThrowsAsync<TerminalException>(() => server.ConnectAsync(TestContext.CancellationToken, logger: logger));

		Assert.AreEqual(TerminalFailureReason.Refused, refused.Reason);
		Assert.IsFalse(string.IsNullOrWhiteSpace(refused.Message));
		Assert.Contains("[127.0.0.1]:" + server.Sshd.Port.ToString(CultureInfo.InvariantCulture), refused.Message, "it says which server");

		await WaitUntilAsync(async () => await server.Sshd.CountConnectionsAsync() is 0, Patience, "the server has no connection left", TestContext.CancellationToken);
		Assert.IsTrue(logger.Entries.Any(static e => e.Level is LogLevel.Warning && e.Text.Contains("did not give a terminal", StringComparison.Ordinal)));
		Assert.IsFalse(logger.Messages.Any(static m => m.Contains("is open", StringComparison.Ordinal)), "a terminal that never opened is not reported as open");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_key_that_the_server_does_not_accept_is_a_failed_connection_and_not_a_terminal_that_was_refused()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());

		SshConnectionFailedException failed = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => SshTerminalSession.ConnectAsync(server.Connection(privateKeyPath: server.Sshd.UnauthorizedClientKeyPath), TerminalSize.Default, cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.AuthenticationFailed, failed.Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_host_whose_key_is_not_trusted_is_refused_before_any_credential_is_sent_and_the_terminal_trusts_nothing_by_itself()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync(trustHostKey: false));
		HostEndpoint endpoint = new("127.0.0.1", server.Sshd.Port);

		SshHostKeyVerificationException refused = await Assert.ThrowsAsync<SshHostKeyVerificationException>(
			() => server.ConnectAsync(TestContext.CancellationToken));

		Assert.AreEqual(HostKeyTrust.UnknownHost, refused.Verdict.Trust);
		Assert.AreEqual(server.Sshd.HostKey, refused.Verdict.Presented);

		Assert.IsTrue(
			await server.Sshd.WaitForLogAsync("[preauth]", TimeSpan.FromSeconds(10)),
			"the server never logged the end of the pre-authentication connection. Log:" + Environment.NewLine + server.Sshd.Log);

		foreach (string marker in new[] { "Accepted publickey", "Failed publickey", "Postponed publickey", "Accepted password", "Failed password" })
			Assert.DoesNotContain(marker, server.Sshd.Log, StringComparison.Ordinal, "the server saw an authentication attempt although the host key was not trusted");

		Assert.IsEmpty(await server.HostKeys.GetKeysAsync(endpoint, TestContext.CancellationToken), "opening a terminal never trusts a key by itself");

		// After the person has approved the key, the same call works.
		await server.TrustHostKeyAsync(TestContext.CancellationToken);
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);
		TerminalScreen screen = new(session);

		Assert.StartsWith("READY", await screen.ReadReadyAsync(TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_token_that_is_already_canceled_connects_to_nothing()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(() => server.ConnectAsync(canceled.Token));

		Assert.AreEqual(0, await server.Sshd.CountConnectionsAsync());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_arguments_of_connect_are_checked_before_anything_is_sent()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());

		await Assert.ThrowsAsync<ArgumentNullException>(() => SshTerminalSession.ConnectAsync(null!, TerminalSize.Default, cancellationToken: TestContext.CancellationToken));
		await Assert.ThrowsAsync<ArgumentException>(() => SshTerminalSession.ConnectAsync(server.Connection(), default, cancellationToken: TestContext.CancellationToken));
		await Assert.ThrowsAsync<ArgumentException>(() => SshTerminalSession.ConnectAsync(server.Connection(), TerminalSize.Default, new SshTerminalOptions { TerminalName = "no good" }, TestContext.CancellationToken));
		await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => SshTerminalSession.ConnectAsync(server.Connection(), TerminalSize.Default, new SshTerminalOptions { OutputBufferLimit = 1 }, TestContext.CancellationToken));

		// The options of the connection are the same as for every SSH connection, and are checked here too: a keep-alive that is too short is refused, not tried.
		await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => SshTerminalSession.ConnectAsync(server.Connection(keepAlive: TimeSpan.FromMilliseconds(100)), TerminalSize.Default, cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(0, await server.Sshd.CountConnectionsAsync());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Several_terminals_on_one_server_are_independent_of_each_other()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());

		SshTerminalSession[] sessions = await Task.WhenAll(Enumerable.Range(0, 4).Select(i => server.ConnectAsync(TestContext.CancellationToken, new TerminalSize(60 + i, 20 + i))));

		try
		{
			await Task.WhenAll(sessions.Select(async (session, i) =>
			{
				TerminalScreen screen = new(session);

				Assert.AreEqual($"READY TERM=xterm-256color SIZE={20 + i} {60 + i}\r\n", await screen.ReadReadyAsync(TestContext.CancellationToken));

				await session.SendLineAsync($"only-for-{i}", TestContext.CancellationToken);

				string output = await screen.ReadUntilAsync($"GOT only-for-{i}\r\n", Patience, TestContext.CancellationToken);

				Assert.DoesNotContain("only-for-" + ((i + 1) % 4).ToString(CultureInfo.InvariantCulture), output, StringComparison.Ordinal);
			}));

			// Closing one leaves the others open.
			await sessions[0].DisposeAsync();

			Assert.IsFalse(sessions[1].Completion.IsCompleted);
			Assert.AreEqual("23 63", await sessions[3].AskSizeAsync(new TerminalScreen(sessions[3]), TestContext.CancellationToken));
		}
		finally
		{
			foreach (SshTerminalSession session in sessions)
				await session.DisposeAsync();
		}
	}
}
