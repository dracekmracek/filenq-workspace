// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using FilenQ.TestSupport;

namespace FilenQ.Ftp.Tests;

/// <summary>
/// What a session does with a connection that the server closed while nothing was sent. The client library does not take the end of the stream for a lost connection: it sends the request and waits
/// for the reply for the whole time limit of a request. The session asks an idle connection first, with a time limit of its own (<see cref="FtpOptions.ConnectionCheckTimeout"/>). These tests use a
/// server in the process that ends its side of the stream without a reset, which is what the library cannot see.
/// </summary>
[TestClass]
public sealed class FtpIdleConnectionTests
{
	private static readonly TimeSpan s_idle = TimeSpan.FromMilliseconds(200);

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	private static FtpOptions Options(TimeSpan? check = null, TimeSpan? operation = null, TimeSpan? keepAlive = null)
		=> new()
		{
			OperationTimeout = operation ?? TimeSpan.FromSeconds(30),
			ConnectionCheckTimeout = check ?? TimeSpan.FromSeconds(2),
			KeepAliveInterval = keepAlive ?? TimeSpan.Zero,
		};

	private static FakeFtpServer ServerWithFile()
	{
		FakeFtpServer server = FakeFtpServer.Start();
		server.Files["/a.txt"] = new FakeFile([1, 2, 3], new DateTimeOffset(2024, 5, 6, 7, 8, 9, TimeSpan.Zero));

		return server;
	}

	private async Task<FtpSession> ConnectIdleAfterAsync(FakeFtpServer server, FtpOptions options, TimeSpan idleAfter)
	{
		FtpSession session = await server.ConnectAsync(Token, options);
		session.ConnectionCheckAfterIdle = idleAfter;

		return session;
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_connection_that_the_server_closed_while_it_was_idle_is_found_out_before_the_request_is_sent()
	{
		await using FakeFtpServer server = ServerWithFile();
		await using FtpSession session = await ConnectIdleAfterAsync(server, Options(), s_idle);
		int faults = 0;
		session.Faulted += (_, _) => Interlocked.Increment(ref faults);

		Assert.IsTrue(await session.ExistsAsync("/a.txt", Token));

		server.HalfCloseControl();
		await Task.Delay(500, Token);

		Stopwatch watch = Stopwatch.StartNew();
		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.StatAsync("/a.txt", Token));

		Assert.AreEqual(FtpFailureReason.ConnectionLost, failure.Reason, failure.ToString());
		Assert.IsLessThan(10_000L, watch.ElapsedMilliseconds, "The call waited for the time limit of a request (30 seconds) instead of the one of the check (2).");
		Assert.AreEqual(FtpSessionState.Faulted, session.State);
		Assert.IsTrue(await TestWait.UntilAsync(() => Volatile.Read(ref faults) == 1, TimeSpan.FromSeconds(10)), "The loss was not reported once.");

		string[] commands = [.. server.Commands];

		Assert.Contains("NOOP", commands, "The connection was not asked.");
		Assert.AreEqual(1, commands.Count(c => c.StartsWith("MLST", StringComparison.Ordinal)), "The request itself went out on a connection that did not answer.");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_connection_that_answers_the_check_goes_on_with_the_request_after_it()
	{
		await using FakeFtpServer server = ServerWithFile();
		await using FtpSession session = await ConnectIdleAfterAsync(server, Options(), s_idle);

		Assert.IsTrue(await session.ExistsAsync("/a.txt", Token));
		await Task.Delay(500, Token);

		FtpEntry entry = await session.StatAsync("/a.txt", Token);
		_ = await session.StatAsync("/a.txt", Token);

		Assert.AreEqual(3L, entry.Size);
		Assert.AreEqual(FtpSessionState.Connected, session.State);

		string[] commands = [.. server.Commands];
		int noop = Array.IndexOf(commands, "NOOP");
		int firstAfterPause = Array.FindIndex(commands, noop + 1, c => c.StartsWith("MLST", StringComparison.Ordinal));

		Assert.AreEqual(1, commands.Count(c => c == "NOOP"), "One question for one pause: the second call came right after the first.");
		Assert.IsGreaterThan(noop, firstAfterPause, "The question did not come before the request.");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_connection_that_was_used_a_moment_ago_is_not_asked_and_the_pause_has_to_be_long_enough()
	{
		await using FakeFtpServer server = ServerWithFile();
		await using FtpSession session = await server.ConnectAsync(Token, Options());

		Assert.AreEqual(TimeSpan.FromSeconds(10), session.ConnectionCheckAfterIdle, "The usual pause before a connection is asked.");
		Assert.IsTrue(await session.ExistsAsync("/a.txt", Token));
		_ = await session.StatAsync("/a.txt", Token);

		Assert.DoesNotContain("NOOP", server.Commands, "A connection in use was asked whether it lives.");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_check_that_is_switched_off_asks_nothing()
	{
		await using FakeFtpServer server = ServerWithFile();
		await using FtpSession session = await ConnectIdleAfterAsync(server, Options(check: TimeSpan.Zero), s_idle);

		Assert.IsTrue(await session.ExistsAsync("/a.txt", Token));
		await Task.Delay(500, Token);
		_ = await session.StatAsync("/a.txt", Token);

		Assert.DoesNotContain("NOOP", server.Commands, "The check was off.");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_connection_that_stays_silent_when_asked_is_lost_after_the_time_of_the_check_and_not_of_a_request()
	{
		await using FakeFtpServer server = ServerWithFile();
		await using FtpSession session = await ConnectIdleAfterAsync(server, Options(), s_idle);

		Assert.IsTrue(await session.ExistsAsync("/a.txt", Token));

		server.IgnoreOn = static verb => verb is "NOOP";
		await Task.Delay(500, Token);

		Stopwatch watch = Stopwatch.StartNew();
		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.StatAsync("/a.txt", Token));

		Assert.AreEqual(FtpFailureReason.ConnectionLost, failure.Reason, failure.ToString());
		Assert.IsGreaterThanOrEqualTo(1_500L, watch.ElapsedMilliseconds, "The check gave up before its time.");
		Assert.IsLessThan(10_000L, watch.ElapsedMilliseconds, "The call waited for the time limit of a request instead of the one of the check.");
		Assert.AreEqual(FtpSessionState.Faulted, session.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_time_of_the_check_is_never_more_than_the_time_of_a_request()
	{
		await using FakeFtpServer server = ServerWithFile();
		await using FtpSession session = await ConnectIdleAfterAsync(server, Options(check: TimeSpan.FromSeconds(30), operation: TimeSpan.FromSeconds(3)), s_idle);

		Assert.IsTrue(await session.ExistsAsync("/a.txt", Token));

		server.IgnoreOn = static verb => verb is "NOOP";
		await Task.Delay(500, Token);

		Stopwatch watch = Stopwatch.StartNew();
		_ = await Assert.ThrowsAsync<FtpOperationException>(() => session.StatAsync("/a.txt", Token));

		Assert.IsLessThan(15_000L, watch.ElapsedMilliseconds, "The check was given more time than a request has.");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_keep_alive_has_the_time_of_the_check_and_not_the_time_of_a_request()
	{
		await using FakeFtpServer server = ServerWithFile();
		await using FtpSession session = await server.ConnectAsync(Token, Options(check: TimeSpan.FromSeconds(2), operation: TimeSpan.FromSeconds(60), keepAlive: TimeSpan.FromSeconds(1)));
		int faults = 0;
		session.Faulted += (_, _) => Interlocked.Increment(ref faults);

		Assert.IsTrue(await session.ExistsAsync("/a.txt", Token));

		server.IgnoreOn = static verb => verb is "NOOP";

		Assert.IsTrue(await TestWait.UntilAsync(() => Volatile.Read(ref faults) > 0, TimeSpan.FromSeconds(20)), "The keep-alive waited for the time limit of a request (60 seconds).");
		Assert.AreEqual(FtpSessionState.Faulted, session.State);
	}
}
