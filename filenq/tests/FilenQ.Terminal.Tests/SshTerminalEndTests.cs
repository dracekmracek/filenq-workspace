// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using static FilenQ.Terminal.Tests.TerminalTestHelpers;

namespace FilenQ.Terminal.Tests;

/// <summary>
/// How a session ends and what it says about it: the first report of an end is the one that counts, the aftermath of a program that ended is not a loss, the watch gives
/// the library its grace, closing waits for the connection and says when it does not finish, and a failure of our own ends the terminal. Where the end itself is the point,
/// the tests tell the session about it directly instead of waiting for a server to do it at some moment.
/// </summary>
[TestClass]
public sealed class SshTerminalEndTests
{
	public TestContext TestContext { get; set; } = null!;

	/// <summary>The watch would look again only after half a minute: what ends the session sooner is what the test does.</summary>
	private static Task SlowWatchAsync(SshTerminalSession opening, OpeningStage stage)
	{
		if (stage is OpeningStage.Connected)
		{
			opening.WatchInterval = TimeSpan.FromSeconds(30);
			opening.WatchGrace = TimeSpan.FromSeconds(30);
		}

		return Task.CompletedTask;
	}

	private static int CountLossReports(CapturingLogger logger)
		=> logger.Messages.Count(static message => message.Contains("lost its connection", StringComparison.Ordinal));

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_connection_that_breaks_under_an_open_stream_is_a_loss_and_only_the_first_report_of_it_counts()
	{
		CapturingLogger logger = new();

		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await SshTerminalSession.ConnectAsync(server.Connection(logger), TerminalSize.Default, null, SlowWatchAsync, TestContext.CancellationToken);

		session.OnConnectionLost(new IOException("the first report"));
		session.OnConnectionLost(new SocketException((int)SocketError.ConnectionReset));

		Assert.AreEqual(TerminalEndReason.ConnectionLost, (await session.Completion.WaitAsync(Patience, TestContext.CancellationToken)).Reason);
		Assert.AreEqual(1, CountLossReports(logger), "a loss is reported once, however many times it is noticed");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_connection_that_breaks_after_the_stream_was_closed_is_the_end_of_the_program_and_not_a_loss()
	{
		CapturingLogger logger = new();

		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await SshTerminalSession.ConnectAsync(server.Connection(logger), TerminalSize.Default, null, SlowWatchAsync, TestContext.CancellationToken);

		// The channel is closed and the library says nothing; then the connection is noticed to be gone: the server hung up after the last channel.
		session.RawShell.Dispose();
		session.OnConnectionLost(new IOException("the server hung up"));

		Assert.AreEqual(TerminalEndReason.Closed, (await session.Completion.WaitAsync(Patience, TestContext.CancellationToken)).Reason);
		Assert.AreEqual(0, CountLossReports(logger), "nothing was lost: the program had ended");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task What_a_call_that_failed_means_depends_on_the_stream_and_on_whether_the_session_has_ended()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await SshTerminalSession.ConnectAsync(server.Connection(), TerminalSize.Default, null, SlowWatchAsync, TestContext.CancellationToken);

#pragma warning disable CA2201 // What the library answers a call with when it races the end of the session is what is simulated.
		NullReferenceException raced = new();
#pragma warning restore CA2201

		// While the terminal is open a defect is a defect, and what the library throws for a broken connection is that.
		Assert.IsTrue(session.IsFailureOfConnection(new IOException()));
		Assert.IsTrue(session.IsFailureOfConnection(new SocketException((int)SocketError.ConnectionReset)));
		Assert.IsTrue(session.IsFailureOfConnection(new Renci.SshNet.Common.SshConnectionException("gone")));
		Assert.IsTrue(session.IsFailureOfConnection(new ObjectDisposedException("stream")));
		Assert.IsFalse(session.IsFailureOfConnection(new InvalidOperationException("a defect")));
		Assert.IsFalse(session.IsFailureOfConnection(raced));
		Assert.IsFalse(session.IsFailureOfConnection(new ArgumentException("a defect")));

		// A disposed stream is a terminal that ended, and the library says so first: the call does not end the session, its event does.
		ObjectDisposedException disposed = new("stream");
		TerminalException closed = Assert.IsInstanceOfType<TerminalException>(session.Translate(disposed));

		Assert.AreEqual(TerminalFailureReason.Closed, closed.Reason);
		Assert.AreSame(disposed, closed.InnerException);
		Assert.IsFalse(session.Completion.IsCompleted);

		// Anything else that broke means that the connection did, and the session ends with it.
		IOException broken = new("the connection broke");
		TerminalException lost = Assert.IsInstanceOfType<TerminalException>(session.Translate(broken));

		Assert.AreEqual(TerminalFailureReason.ConnectionLost, lost.Reason);
		Assert.AreSame(broken, lost.InnerException);
		Assert.AreEqual(TerminalEndReason.ConnectionLost, (await session.Completion.WaitAsync(Patience, TestContext.CancellationToken)).Reason);

		// Once the session has ended, what the library throws for a call that raced the end is that end, and the first reason stays.
		Assert.IsTrue(session.IsFailureOfConnection(new InvalidOperationException("raced the end")));
		Assert.IsTrue(session.IsFailureOfConnection(raced));
		Assert.IsFalse(session.IsFailureOfConnection(new ArgumentException("still a defect")));

		TerminalException afterwards = Assert.IsInstanceOfType<TerminalException>(session.Translate(new ObjectDisposedException("stream")));

		Assert.AreEqual(TerminalFailureReason.ConnectionLost, afterwards.Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_watch_gives_the_library_its_grace_before_it_says_that_the_connection_is_gone()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());

		static Task LongGraceAsync(SshTerminalSession opening, OpeningStage stage)
		{
			if (stage is OpeningStage.Connected)
			{
				opening.WatchInterval = TimeSpan.FromMilliseconds(50);
				opening.WatchGrace = TimeSpan.FromSeconds(3);
			}

			return Task.CompletedTask;
		}

		await using SshTerminalSession session = await SshTerminalSession.ConnectAsync(server.Connection(), TerminalSize.Default, null, LongGraceAsync, TestContext.CancellationToken);

		// The library says nothing about this (see the watch test in SshTerminalLifecycleTests); the watch sees it within moments and gives the library its grace.
		session.RawClient.Disconnect();

		await Assert.ThrowsAsync<TimeoutException>(() => session.Completion.WaitAsync(TimeSpan.FromMilliseconds(1500)));

		Assert.AreEqual(TerminalEndReason.ConnectionLost, (await session.Completion.WaitAsync(Patience, TestContext.CancellationToken)).Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Closing_a_session_that_has_ended_drops_the_output_that_nobody_read()
	{
		RecordingArrayPool pool = new();

		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());

		SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken, options: new SshTerminalOptions { Pool = pool });

		await session.SendLineAsync("exit", TestContext.CancellationToken);
		_ = await session.Completion.WaitAsync(Patience, TestContext.CancellationToken);

		Assert.IsGreaterThan(0, session.BufferedBytes, "positive control: what the program printed waits for a reader that never came");

		await session.DisposeAsync();

		Assert.AreEqual(0, session.BufferedBytes);
		Assert.AreEqual(0, await session.ReadAsync(new byte[16], TestContext.CancellationToken), "the reader is told that there is nothing more");
		Assert.AreEqual(0, pool.Outstanding, "everything that was queued is back in the pool");
		pool.AssertNothingWentWrong();
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Closing_the_session_waits_for_the_connection_to_be_closed_and_says_so_when_it_does_not_finish_in_time()
	{
		CapturingLogger logger = new();

		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());

		SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken, logger: logger);

		session.DisposeTimeout = TimeSpan.FromMilliseconds(100);

		await server.Sshd.FreezeServerAsync();

		try
		{
			await session.DisposeAsync();

			Assert.IsTrue(logger.Entries.Any(static e => e.Level is LogLevel.Warning && e.Text.Contains("takes long", StringComparison.Ordinal)), "it is said that the connection is not closed yet");
		}
		finally
		{
			await server.Sshd.ResumeServerAsync();
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_that_is_closed_is_not_connected_and_a_close_that_finishes_in_time_says_nothing()
	{
		CapturingLogger logger = new();

		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());

		SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken, logger: logger);

		Assert.IsTrue(session.IsConnected(), "positive control: it is connected while it is open");

		await session.DisposeAsync();

		Assert.IsFalse(session.IsConnected());
		Assert.IsFalse(logger.Messages.Any(static message => message.Contains("takes long", StringComparison.Ordinal)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_terminal_that_opened_is_logged_once_with_the_server_and_nothing_of_what_it_does()
	{
		CapturingLogger logger = new();

		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken, new TerminalSize(100, 30), logger: logger);

		string[] opened = [.. logger.Messages.Where(static message => message.Contains("is open", StringComparison.Ordinal))];

		Assert.HasCount(1, opened);
		StringAssert.Contains(opened[0], "[127.0.0.1]:" + server.Sshd.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
		Assert.IsTrue(logger.Entries.Any(static e => e.Level is LogLevel.Information && e.Text.Contains("is open", StringComparison.Ordinal)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_failure_of_ours_while_the_output_is_taken_from_the_library_ends_the_terminal_as_failed_and_is_logged()
	{
		CapturingLogger logger = new();
		PoolThatFails pool = new();

		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken, options: new SshTerminalOptions { Pool = pool }, logger: logger);
		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);

		pool.StartFailing();

		// What is typed is short, and the pool serves it; what the program answers is taken in chunks, and the pool fails for those.
		await session.SendLineAsync("size", TestContext.CancellationToken);

		Assert.AreEqual(TerminalEndReason.Failed, (await session.Completion.WaitAsync(Patience, TestContext.CancellationToken)).Reason);
		Assert.IsTrue(logger.Entries.Any(static e => e.Level is LogLevel.Error && e.Text.Contains("failed on an error of its own", StringComparison.Ordinal) && e.Text.Contains(nameof(InvalidOperationException), StringComparison.Ordinal)));

		TerminalException failure = await Assert.ThrowsAsync<TerminalException>(async () => await session.WriteAsync(new byte[] { 65 }, TestContext.CancellationToken));

		Assert.AreEqual(TerminalFailureReason.Failed, failure.Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_shutdown_that_fails_is_logged_by_the_type_of_its_failure_only_and_does_not_escape()
	{
		CapturingLogger logger = new();

		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken, logger: logger);

		session.CleanUp(null);

		Assert.IsFalse(logger.Messages.Any(static message => message.Contains("Cleaning up", StringComparison.Ordinal)), "positive control: nothing to clean up is nothing to say");

		session.CleanUp(new DisposableThatFails(new InvalidOperationException("words of the failure that must stay out of the log")));

		string[] said = [.. logger.Entries.Where(static e => e.Level is LogLevel.Debug && e.Text.Contains("Cleaning up", StringComparison.Ordinal)).Select(static e => e.Text)];

		Assert.HasCount(1, said);
		StringAssert.Contains(said[0], nameof(InvalidOperationException));
		Assert.IsFalse(said[0].Contains("must stay out of the log", StringComparison.Ordinal), "the type is logged, the words are not");
	}

	private sealed class DisposableThatFails(Exception failure) : IDisposable
	{
		public void Dispose()
			=> throw failure;
	}

	/// <summary>A pool that works until it is told to fail for arrays of the size that output is read in: what breaks is the session, not the test.</summary>
	private sealed class PoolThatFails : ArrayPool<byte>
	{
		private volatile bool _failing;

		public void StartFailing()
			=> _failing = true;

		public override byte[] Rent(int minimumLength)
			=> _failing && minimumLength >= 1024 ? throw new InvalidOperationException("The pool is broken.") : Shared.Rent(minimumLength);

		public override void Return(byte[] array, bool clearArray = false)
			=> Shared.Return(array, clearArray);
	}
}
