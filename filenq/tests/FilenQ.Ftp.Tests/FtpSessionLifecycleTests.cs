// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Concurrent;
using System.Diagnostics;
using FilenQ.TestSupport;
using FluentFTP;
using FluentFTP.Exceptions;
using static FilenQ.Ftp.Tests.FtpTestHelpers;

namespace FilenQ.Ftp.Tests;

/// <summary>
/// What happens to a session when the server dies, hangs, or the caller gives up: against a real server that is killed, and a proxy that swallows the answers of a server that is alive.
/// </summary>
[TestClass]
public sealed class FtpSessionLifecycleTests
{
	private static readonly FtpServerOptions s_plain = new() { Mode = FtpServerMode.Plain };

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	private static FtpOptions Options(TimeSpan? operationTimeout = null, TimeSpan? keepAlive = null)
		=> new() { OperationTimeout = operationTimeout ?? TimeSpan.FromSeconds(30), KeepAliveInterval = keepAlive ?? TimeSpan.Zero };

	// ------------------------------------------------------------------ closing

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_closed_session_says_so_and_closing_twice_is_harmless()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		FtpSession session = await server.ConnectAsync(Token);
		int faults = 0;
		session.Faulted += (_, _) => Interlocked.Increment(ref faults);

		await session.DisposeAsync();
		await session.DisposeAsync();

		Assert.AreEqual(FtpSessionState.Closed, session.State);
		_ = await Assert.ThrowsAsync<ObjectDisposedException>(() => session.StatAsync("/", Token));
		_ = await Assert.ThrowsAsync<ObjectDisposedException>(() => session.CreateDirectoryAsync("/x", cancellationToken: Token));
		_ = await Assert.ThrowsAsync<ObjectDisposedException>(() => session.ListAsync("/", Token).ReadAsync(Token));
		Assert.AreEqual(0, faults, "Closing is the caller's own decision and not a fault.");
		Assert.IsTrue(await TestWait.UntilAsync(() => server.Fixture.ReadCommands().Contains("QUIT"), TimeSpan.FromSeconds(10)), "The server was not told goodbye.");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Closing_the_session_ends_a_call_that_waits_for_a_server_that_does_not_answer()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await File.WriteAllTextAsync(server.Path("a.txt"), "x", Token);
		await using TcpRecordingProxy proxy = new(server.Fixture.Port);
		FtpSession session = await FtpSession.ConnectAsync(server.Connection(port: proxy.Port), Options(), Token);

		proxy.StallReplies();

		Task<FtpEntry> waiting = session.StatAsync("/a.txt", Token);
		Assert.IsTrue(await TestWait.UntilAsync(() => server.Fixture.ReadCommands().Any(static line => line.StartsWith("MLST", StringComparison.Ordinal)), TimeSpan.FromSeconds(10)), "The request did not reach the server.");

		Stopwatch watch = Stopwatch.StartNew();
		session.DisposeTimeout = TimeSpan.FromSeconds(2);
		await session.DisposeAsync();

		_ = await Assert.ThrowsAsync<ObjectDisposedException>(() => waiting);
		Assert.IsLessThan(10_000L, watch.ElapsedMilliseconds, "Closing waited for a server that never answers.");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Closing_an_idle_session_does_not_wait_longer_than_the_close_limit_for_a_server_that_does_not_answer_the_goodbye()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await using TcpRecordingProxy proxy = new(server.Fixture.Port);
		FtpSession session = await FtpSession.ConnectAsync(server.Connection(port: proxy.Port), Options(operationTimeout: TimeSpan.FromSeconds(40)), Token);

		proxy.StallReplies();

		session.DisposeTimeout = TimeSpan.FromSeconds(1);
		Stopwatch watch = Stopwatch.StartNew();
		await session.DisposeAsync();

		// The client library waits for the answer to the goodbye for the whole time limit of the operations, which is forty seconds here.
		Assert.IsLessThan(10_000L, watch.ElapsedMilliseconds, "Closing waited for a server that does not answer the goodbye.");
		Assert.AreEqual(FtpSessionState.Closed, session.State);
		Assert.Contains("QUIT", server.Fixture.ReadCommands(), "The server was not told goodbye, so the test did not test what it says.");
	}

	// ------------------------------------------------------------------ a server that dies

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_dies_faults_the_session_once_and_every_later_call_fails_at_once()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await File.WriteAllTextAsync(server.Path("a.txt"), "x", Token);
		await using FtpSession session = await server.ConnectAsync(Token);
		int faults = 0;
		FtpOperationException? reported = null;

		session.Faulted += (_, e) =>
		{
			reported = e.Exception;
			Interlocked.Increment(ref faults);
		};

		Assert.IsTrue(await session.ExistsAsync("/a.txt", Token));

		server.Fixture.KillServer();

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.StatAsync("/a.txt", Token));

		Assert.AreEqual(FtpFailureReason.ConnectionLost, failure.Reason);
		Assert.AreEqual(FtpSessionState.Faulted, session.State);
		Assert.IsTrue(await TestWait.UntilAsync(() => Volatile.Read(ref faults) > 0, TimeSpan.FromSeconds(10)), "The fault was not reported.");
		Assert.AreEqual(FtpFailureReason.ConnectionLost, reported?.Reason);

		Stopwatch watch = Stopwatch.StartNew();

		FtpOperationException second = await Assert.ThrowsAsync<FtpOperationException>(() => session.CreateDirectoryAsync("/x", cancellationToken: Token));
		FtpOperationException third = await Assert.ThrowsAsync<FtpOperationException>(() => session.ListAsync("/", Token).ReadAsync(Token));

		Assert.AreEqual(FtpFailureReason.ConnectionLost, second.Reason);
		Assert.AreEqual(FtpFailureReason.ConnectionLost, third.Reason);
		Assert.IsLessThan(2_000L, watch.ElapsedMilliseconds, "A faulted session tried the connection again.");

		await Task.Delay(300, Token);
		Assert.AreEqual(1, Volatile.Read(ref faults), "The fault was reported more than once.");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_dead_connection_is_noticed_by_the_keep_alive_without_any_call()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await using FtpSession session = await FtpSession.ConnectAsync(server.Connection(), Options(operationTimeout: TimeSpan.FromSeconds(5), keepAlive: TimeSpan.FromSeconds(1)), Token);
		int faults = 0;
		session.Faulted += (_, _) => Interlocked.Increment(ref faults);

		server.Fixture.KillServer();

		// Two things on the connection can find the server gone first: the loop of the session, whose NOOP gets the reset, and the keep-alive of the library, which disconnects and from then on fails every
		// request with a plain exception. Whichever it is, the session has to end (the second used to leave it "connected" for good: A_call_on_a_connection_that_the_library_gave_up_by_itself_...).
		Assert.IsTrue(await TestWait.UntilAsync(() => Volatile.Read(ref faults) > 0, TimeSpan.FromSeconds(30)), "Nobody noticed that the server was gone.");
		Assert.AreEqual(FtpSessionState.Faulted, session.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_call_on_a_connection_that_the_library_gave_up_by_itself_is_told_that_the_connection_was_lost()
	{
		// The library keeps an idle connection alive with a command of its own (NOOP, PWD or TYPE, picked at random). When one of them fails it disconnects, and every request after that fails with a plain
		// exception that says nothing about a lost connection ("a reconnect is needed but forbidden"). Here the server resets the connection at anything but a NOOP and the keep-alive request of the session
		// is silenced, so the library is the only one that finds out: without the question whether the library still has its connection, the session stayed "connected" and answered every call with a
		// failure of no particular kind.
		await using FakeFtpServer server = FakeFtpServer.Start();
		CapturingLogger logger = new();
		await using FtpSession session = await server.ConnectAsync(Token, Options(operationTimeout: TimeSpan.FromSeconds(5), keepAlive: TimeSpan.FromSeconds(1)), logger);
		ConcurrentQueue<FtpOperationException> faults = [];
		session.Faulted += (_, e) => faults.Enqueue(e.Exception);
		session.KeepAliveRequest = static (_, _) => Task.CompletedTask;
		server.ResetOn = static verb => verb is not "NOOP";

		await server.ControlClosed.WaitAsync(TimeSpan.FromSeconds(60), Token);

		// The library disconnects as soon as it knows; the time is for the slowest machine.
		await Task.Delay(1_000, Token);

		Assert.AreEqual(FtpSessionState.Connected, session.State, "Nothing else is watching the connection: the session cannot have known.");

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.StatAsync("/a.txt", Token));

		Assert.AreEqual(FtpFailureReason.ConnectionLost, failure.Reason, failure.ToString());
		Assert.AreEqual(FtpSessionState.Faulted, session.State);
		Assert.IsInstanceOfType<FtpException>(failure.InnerException, "The scenario is the one of the plain exception of the library, not the reset that the request itself would have got.");
		Assert.IsTrue(await TestWait.UntilAsync(() => faults.Count == 1, TimeSpan.FromSeconds(10)), "The fault was not reported once.");

		FtpOperationException later = await Assert.ThrowsAsync<FtpOperationException>(() => session.StatAsync("/a.txt", Token));

		Assert.AreEqual(FtpFailureReason.ConnectionLost, later.Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_keep_alive_that_fails_in_a_way_nobody_foresaw_ends_the_session_and_says_why()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		CapturingLogger logger = new();
		await using FtpSession session = await server.ConnectAsync(Token, Options(keepAlive: TimeSpan.FromSeconds(1)), logger);
		ConcurrentQueue<FtpOperationException> faults = [];
		session.Faulted += (_, e) => faults.Enqueue(e.Exception);
		FormatException cause = new("the library could not read what the server said");
		session.KeepAliveRequest = (_, _) => throw cause;

		Assert.IsTrue(await TestWait.UntilAsync(() => session.State is FtpSessionState.Faulted, TimeSpan.FromSeconds(20)), "A keep-alive that failed in an unforeseen way ended the loop and left the session connected.");
		Assert.IsTrue(await TestWait.UntilAsync(() => faults.Count == 1, TimeSpan.FromSeconds(10)));

		Assert.AreEqual(FtpFailureReason.ConnectionLost, faults.Single().Reason);
		Assert.AreSame(cause, faults.Single().InnerException);
		Assert.Contains("lost its connection: System.FormatException", string.Join(" | ", logger.Messages), "The log does not say what ended the session.");

		FtpOperationException later = await Assert.ThrowsAsync<FtpOperationException>(() => session.StatAsync("/", Token));

		Assert.AreEqual(FtpFailureReason.ConnectionLost, later.Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_keep_alive_that_fails_with_a_plain_failure_of_the_library_ends_the_session_too()
	{
		// The translation of a failure that says nothing about the connection (while the library has it) does not fault a session, which is right for a request of a caller: it learns of the failure and goes
		// on. A keep-alive has nobody to tell, and a loop that ended without faulting the session would leave nobody watching.
		await using FakeFtpServer server = FakeFtpServer.Start();
		await using FtpSession session = await server.ConnectAsync(Token, Options(keepAlive: TimeSpan.FromSeconds(1)));
		ConcurrentQueue<FtpOperationException> faults = [];
		session.Faulted += (_, e) => faults.Enqueue(e.Exception);
		FtpException cause = new("a failure that says nothing about the connection");
		session.KeepAliveRequest = (_, _) => throw cause;

		Assert.IsTrue(await TestWait.UntilAsync(() => session.State is FtpSessionState.Faulted, TimeSpan.FromSeconds(20)), "A plain failure of the keep-alive ended the loop and left the session connected.");
		Assert.IsTrue(await TestWait.UntilAsync(() => faults.Count == 1, TimeSpan.FromSeconds(10)));

		Assert.AreEqual(FtpFailureReason.ConnectionLost, faults.Single().Reason);
		Assert.AreSame(cause, faults.Single().InnerException);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_keep_alive_that_gets_no_answer_in_time_ends_the_session_as_a_timeout()
	{
		// The scripted server answers whatever the library sends on its own, so the request of the session is the only one that hangs and nothing else can decide the reason.
		await using FakeFtpServer server = FakeFtpServer.Start();
		await using FtpSession session = await server.ConnectAsync(Token, Options(operationTimeout: TimeSpan.FromSeconds(1), keepAlive: TimeSpan.FromSeconds(1)));
		ConcurrentQueue<FtpOperationException> faults = [];
		session.Faulted += (_, e) => faults.Enqueue(e.Exception);
		session.KeepAliveRequest = static (_, cancellationToken) => Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);

		Assert.IsTrue(await TestWait.UntilAsync(() => !faults.IsEmpty, TimeSpan.FromSeconds(30)), "A keep-alive that nobody answered did not end the session.");

		Assert.AreEqual(FtpSessionState.Faulted, session.State);
		Assert.AreEqual(FtpFailureReason.OperationTimedOut, faults.First().Reason, faults.First().ToString());
		Assert.IsInstanceOfType<TimeoutException>(faults.First().InnerException);
	}

	// ------------------------------------------------------------------ a server that hangs

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_does_not_answer_times_out_and_faults_the_session()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await File.WriteAllTextAsync(server.Path("a.txt"), "x", Token);
		await using TcpRecordingProxy proxy = new(server.Fixture.Port);
		await using FtpSession session = await FtpSession.ConnectAsync(server.Connection(port: proxy.Port), Options(operationTimeout: TimeSpan.FromSeconds(1)), Token);
		int faults = 0;
		session.Faulted += (_, _) => Interlocked.Increment(ref faults);

		proxy.StallReplies();

		Stopwatch watch = Stopwatch.StartNew();

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.StatAsync("/a.txt", Token));

		Assert.AreEqual(FtpFailureReason.OperationTimedOut, failure.Reason, failure.ToString());
		Assert.IsGreaterThanOrEqualTo(900L, watch.ElapsedMilliseconds, "It gave up before the time was up.");
		Assert.IsLessThan(20_000L, watch.ElapsedMilliseconds);
		Assert.AreEqual(FtpSessionState.Faulted, session.State);
		Assert.IsTrue(await TestWait.UntilAsync(() => Volatile.Read(ref faults) == 1, TimeSpan.FromSeconds(10)));

		watch.Restart();

		FtpOperationException later = await Assert.ThrowsAsync<FtpOperationException>(() => session.StatAsync("/a.txt", Token));

		Assert.AreEqual(FtpFailureReason.ConnectionLost, later.Reason, "A conversation that lost an answer was taken up again.");
		Assert.IsLessThan(1_000L, watch.ElapsedMilliseconds);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_canceled_call_returns_at_once_and_a_call_that_was_waiting_for_its_turn_never_begins()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await File.WriteAllTextAsync(server.Path("a.txt"), "x", Token);
		await using TcpRecordingProxy proxy = new(server.Fixture.Port);
		await using FtpSession session = await FtpSession.ConnectAsync(server.Connection(port: proxy.Port), Options(operationTimeout: TimeSpan.FromSeconds(3)), Token);

		proxy.StallReplies();

		using CancellationTokenSource firstCancel = new();
		using CancellationTokenSource secondCancel = new();

		Task<FtpEntry> first = session.StatAsync("/a.txt", firstCancel.Token);
		Assert.IsTrue(await TestWait.UntilAsync(() => server.Fixture.ReadCommands().Any(static line => line.StartsWith("MLST", StringComparison.Ordinal)), TimeSpan.FromSeconds(10)), "The first request did not reach the server.");

		// The second call is behind the first, which holds the connection.
		Task second = session.CreateDirectoryAsync("/never", cancellationToken: secondCancel.Token);

		await secondCancel.CancelAsync();
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => second);

		Stopwatch watch = Stopwatch.StartNew();
		await firstCancel.CancelAsync();
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => first);
		Assert.IsLessThan(1_000L, watch.ElapsedMilliseconds, "A canceled call did not return at once.");

		// The request that had begun hits the timeout in the background and ends the session; the one that had not begun was never sent.
		Assert.IsTrue(await TestWait.UntilAsync(() => session.State is FtpSessionState.Faulted, TimeSpan.FromSeconds(20)));
		Assert.IsEmpty(Received(server.Fixture, "MKD"), "A request that was canceled before it began was sent.");
		Assert.IsFalse(Directory.Exists(server.Path("never")));
	}

	// ------------------------------------------------------------------ keep-alive and ordering

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_idle_session_sends_noop_again_and_again_and_works_afterwards()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await using FtpSession session = await FtpSession.ConnectAsync(server.Connection(), Options(keepAlive: TimeSpan.FromSeconds(1)), Token);

		Assert.IsTrue(await TestWait.UntilAsync(() => Received(server.Fixture, "NOOP").Length >= 2, TimeSpan.FromSeconds(30)), "An idle session sent no NOOP.");
		Assert.AreEqual(FtpSessionState.Connected, session.State);
		await File.WriteAllTextAsync(server.Path("a.txt"), "x", Token);

		Assert.IsTrue(await session.ExistsAsync("/a.txt", Token), "The session does not work after a NOOP.");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_that_is_busy_sends_no_keep_alive_and_an_idle_one_sends_one_in_each_interval()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await File.WriteAllTextAsync(server.Path("a.txt"), "x", Token);
		await using FtpSession session = await FtpSession.ConnectAsync(server.Connection(), Options(keepAlive: TimeSpan.FromSeconds(1)), Token);

		// The requests of the loop are counted by the request itself. The NOOPs that the server receives do not tell them from the library's own keep-alive, which sends a command of its own at idle (a NOOP in one
		// of four, at random), so a count of NOOPs on the wire cannot be exact. What is checked on the wire is that every request of the loop is one NOOP more there.
		int requests = 0;
		ConcurrentQueue<bool> wasNoop = [];
		Func<AsyncFtpClient, CancellationToken, Task> send = session.KeepAliveRequest;
		session.KeepAliveRequest = async (client, cancellationToken) =>
		{
			Interlocked.Increment(ref requests);

			int before = Received(server.Fixture, "NOOP").Length;

			await send(client, cancellationToken);
			wasNoop.Enqueue(Received(server.Fixture, "NOOP").Length > before);
		};

		// A request every tenth of a second for three intervals: the connection is never idle for a whole interval.
		Stopwatch busy = Stopwatch.StartNew();

		while (busy.Elapsed < TimeSpan.FromSeconds(3))
		{
			Assert.IsTrue(await session.ExistsAsync("/a.txt", Token));
			await Task.Delay(100, Token);
		}

		Assert.AreEqual(0, Volatile.Read(ref requests), "A session that was busy was sent a keep-alive request: " + string.Join(" | ", server.Fixture.ReadCommands()));

		// Idle for three and a half intervals: the request is activity too, so the next one is an interval after it, not at every look of the loop (which looks four times in an interval).
		await Task.Delay(3_500, Token);

		int idle = Volatile.Read(ref requests);

		Assert.IsGreaterThanOrEqualTo(2, idle, "An idle session was sent too few keep-alive requests: " + string.Join(" | ", server.Fixture.ReadCommands()));
		Assert.IsLessThan(5, idle, "A keep-alive request was sent at every look of the loop and not once in an interval: " + string.Join(" | ", server.Fixture.ReadCommands()));
		Assert.IsNotEmpty(wasNoop, "No keep-alive request ran to its end.");
		Assert.IsTrue(wasNoop.All(static noop => noop), "A keep-alive request of the loop was not a NOOP: " + string.Join(" | ", server.Fixture.ReadCommands()));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_keep_alive_that_the_server_does_not_answer_ends_the_session_at_the_time_limit_of_the_operations()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await using TcpRecordingProxy proxy = new(server.Fixture.Port);
		await using FtpSession session = await FtpSession.ConnectAsync(server.Connection(port: proxy.Port), Options(operationTimeout: TimeSpan.FromSeconds(2), keepAlive: TimeSpan.FromSeconds(1)), Token);

		proxy.StallReplies();

		Assert.IsTrue(await TestWait.UntilAsync(() => session.State is FtpSessionState.Faulted, TimeSpan.FromSeconds(20)), "A connection that does not answer the keep-alive was not given up.");

		// The session shuts the connection down by itself and not when the caller gets round to closing it.
		await proxy.ClientClosed.WaitAsync(TimeSpan.FromSeconds(10), Token);

		FtpOperationException later = await Assert.ThrowsAsync<FtpOperationException>(() => session.StatAsync("/", Token));

		Assert.AreEqual(FtpFailureReason.ConnectionLost, later.Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_transfer_that_takes_longer_than_the_keep_alive_interval_arrives_complete_with_the_control_connection_kept_alive()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Plain, BytesPerSecond = 1024 * 1024 }));
		using TempDirectory local = new("filenq-ftp-local");
		byte[] downloaded = FtpTestServer.WriteRandomFile(server.Path("down.bin"), 3 * 1024 * 1024, seed: 5);
		byte[] uploaded = FtpTestServer.WriteRandomFile(local.Combine("up.bin"), 3 * 1024 * 1024, seed: 6);
		await using FtpSession session = await FtpSession.ConnectAsync(server.Connection(), Options(keepAlive: TimeSpan.FromSeconds(1)), Token);
		Stopwatch watch = Stopwatch.StartNew();

		_ = await session.DownloadFileAsync("/down.bin", local.Combine("down.bin"), cancellationToken: Token);
		_ = await session.UploadFileAsync(local.Combine("up.bin"), "/up.bin", cancellationToken: Token);

		Assert.IsGreaterThan(3_000L, watch.ElapsedMilliseconds, "The transfers were too quick to say anything about the keep-alive.");
		CollectionAssert.AreEqual(downloaded, FtpTestServer.Sha256(local.Combine("down.bin")));
		CollectionAssert.AreEqual(uploaded, FtpTestServer.Sha256(server.Path("up.bin")));
		Assert.AreEqual(FtpSessionState.Connected, session.State, string.Join(" | ", server.Fixture.ReadCommands()));
		Assert.IsTrue(await session.ExistsAsync("/up.bin", Token), "The session does not work after long transfers: " + string.Join(" | ", server.Fixture.ReadCommands()));

		// What keeps the control connection alive while the data goes (the session's own loop does not: the connection is in use) is the client library; a server that closes a control connection that is idle for a
		// minute would otherwise end a long transfer at its last byte, when it asks for the reply.
		int noops = Received(server.Fixture, "NOOP").Length;

		Assert.IsGreaterThanOrEqualTo(2, noops, "The control connection was not kept alive during the long transfers: " + string.Join(" | ", server.Fixture.ReadCommands()));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Without_a_keep_alive_interval_nothing_is_sent_while_the_session_is_idle()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await using FtpSession session = await server.ConnectAsync(Token);
		int before = server.Fixture.ReadCommands().Count;

		await Task.Delay(2_500, Token);

		Assert.HasCount(before, server.Fixture.ReadCommands());
		Assert.AreEqual(FtpSessionState.Connected, session.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Calls_made_at_the_same_time_are_answered_one_by_one_each_with_its_own_answer()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));

		for (int i = 0; i < 24; i++)
			await File.WriteAllBytesAsync(server.Path($"file {i}.bin"), new byte[(i + 1) * 100], Token);

		await using FtpSession session = await server.ConnectAsync(Token);

		Task<FtpEntry>[] stats = [.. Enumerable.Range(0, 24).Select(i => session.StatAsync($"/file {i}.bin", Token))];
		Task<List<FtpEntry>> listing = session.ListAsync("/", Token).ReadAsync(Token);
		Task<bool>[] exists = [.. Enumerable.Range(0, 24).Select(i => session.ExistsAsync(i % 2 is 0 ? $"/file {i}.bin" : $"/nothing {i}", Token))];

		FtpEntry[] results = await Task.WhenAll(stats);
		List<FtpEntry> listed = await listing;
		bool[] found = await Task.WhenAll(exists);

		for (int i = 0; i < 24; i++)
		{
			Assert.AreEqual($"file {i}.bin", results[i].Name);
			Assert.AreEqual((i + 1) * 100L, results[i].Size, $"The answer of request {i} belongs to another one.");
			Assert.AreEqual(i % 2 is 0, found[i]);
		}

		Assert.HasCount(24, listed);
		Assert.AreEqual(FtpSessionState.Connected, session.State);
	}
}
