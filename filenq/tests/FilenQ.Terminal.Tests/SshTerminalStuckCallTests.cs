// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using static FilenQ.Terminal.Tests.TerminalTestHelpers;

namespace FilenQ.Terminal.Tests;

/// <summary>
/// What a caller of a write or a resize gets when the call waits for a server that does not answer. The library cannot interrupt such a call, so the
/// session lets the caller go and keeps the call in the background; these tests show that the caller is never held, and that nothing runs into the call that
/// was left behind.
/// </summary>
[TestClass]
public sealed class SshTerminalStuckCallTests
{
	private static readonly TimeSpan Absence = TimeSpan.FromMilliseconds(500);

	public TestContext TestContext { get; set; } = null!;

	/// <summary>More than the SSH window and the buffers of the sockets hold together, so that a frozen server makes the send wait.</summary>
	private static byte[] MoreThanFits()
		=> new byte[16 * 1024 * 1024];

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_write_that_the_server_does_not_take_is_given_back_by_a_cancel_and_the_next_write_waits_for_it()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);

		session.DisposeTimeout = TimeSpan.FromSeconds(1);

		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);

		await server.Sshd.FreezeServerAsync();

		try
		{
			using CancellationTokenSource cancel = new();
			Task stuck = session.WriteAsync(MoreThanFits(), cancel.Token).AsTask();

			// What the window and the buffers hold goes in; then the send waits for a server that does not read.
			await Assert.ThrowsAsync<TimeoutException>(() => stuck.WaitAsync(TimeSpan.FromSeconds(2)));

			Task next = session.WriteAsync(new byte[] { 65 }, TestContext.CancellationToken).AsTask();

			await cancel.CancelAsync();
			await Assert.ThrowsAsync<OperationCanceledException>(() => stuck.WaitAsync(Patience));

			// The send that was left behind is still waiting, and what is written after it waits for it.
			await Assert.ThrowsAsync<TimeoutException>(() => next.WaitAsync(Absence));
			Assert.IsFalse(session.Completion.IsCompleted, "a write that was canceled does not end the session");

			await server.Sshd.ResumeServerAsync();
			await next.WaitAsync(Patience, TestContext.CancellationToken);
			await session.ResizeAsync(new TerminalSize(90, 30), TestContext.CancellationToken);

			Assert.IsFalse(session.Completion.IsCompleted);
		}
		finally
		{
			await server.Sshd.ResumeServerAsync();
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Closing_the_session_gives_back_a_write_that_is_stuck_and_the_one_that_waits_behind_it()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);

		session.DisposeTimeout = TimeSpan.FromSeconds(1);

		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);

		await server.Sshd.FreezeServerAsync();

		try
		{
			Task stuck = session.WriteAsync(MoreThanFits(), TestContext.CancellationToken).AsTask();

			await Assert.ThrowsAsync<TimeoutException>(() => stuck.WaitAsync(TimeSpan.FromSeconds(2)));

			Task next = session.WriteAsync(new byte[] { 65 }, TestContext.CancellationToken).AsTask();

			await Assert.ThrowsAsync<TimeoutException>(() => next.WaitAsync(Absence));

			await session.DisposeAsync();

			// Neither waits for the network any more: the owner closed the session, and that is what both are told.
			await Assert.ThrowsAsync<ObjectDisposedException>(() => stuck.WaitAsync(Patience));
			await Assert.ThrowsAsync<ObjectDisposedException>(() => next.WaitAsync(Patience));
		}
		finally
		{
			await server.Sshd.ResumeServerAsync();
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_resize_that_is_stuck_is_given_back_by_a_cancel_and_the_next_resize_waits_for_it()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);
		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);

		using ManualResetEventSlim entered = new();
		using ManualResetEventSlim release = new();

		session.SendResize = (shell, size) =>
		{
			entered.Set();
			_ = release.Wait(Patience);

			shell.ChangeWindowSize((uint)size.Columns, (uint)size.Rows, 0, 0);
		};

		try
		{
			TerminalSize first = new(100, 30);
			TerminalSize second = new(120, 40);
			using CancellationTokenSource cancel = new();
			Task stuck = session.ResizeAsync(first, cancel.Token).AsTask();

			Assert.IsTrue(entered.Wait(Patience), "the resize is being sent");

			Task next = session.ResizeAsync(second, TestContext.CancellationToken).AsTask();

			await cancel.CancelAsync();
			await Assert.ThrowsAsync<OperationCanceledException>(() => stuck.WaitAsync(Patience));

			Assert.AreEqual(TerminalSize.Default, session.Size, "nothing has reached the program yet");

			await Assert.ThrowsAsync<TimeoutException>(() => next.WaitAsync(Absence));

			release.Set();
			await next.WaitAsync(Patience, TestContext.CancellationToken);

			Assert.AreEqual(second, session.Size, "the resize that was left behind came first and the later one last");
			Assert.AreEqual("40 120", await session.AskSizeAsync(screen, TestContext.CancellationToken));
		}
		finally
		{
			release.Set();
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_resize_that_was_left_behind_by_a_cancel_still_reaches_the_program_and_is_the_size_of_the_session()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);
		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);

		using ManualResetEventSlim entered = new();
		using ManualResetEventSlim release = new();

		session.SendResize = (shell, size) =>
		{
			entered.Set();
			_ = release.Wait(Patience);

			shell.ChangeWindowSize((uint)size.Columns, (uint)size.Rows, 0, 0);
		};

		try
		{
			TerminalSize wanted = new(100, 30);
			using CancellationTokenSource cancel = new();
			Task stuck = session.ResizeAsync(wanted, cancel.Token).AsTask();

			Assert.IsTrue(entered.Wait(Patience));

			await cancel.CancelAsync();
			await Assert.ThrowsAsync<OperationCanceledException>(() => stuck.WaitAsync(Patience));

			release.Set();

			await WaitUntilAsync(() => session.Size == wanted, Patience, "the size of the session follows the resize that was left behind", TestContext.CancellationToken);

			Assert.AreEqual("30 100", await session.AskSizeAsync(screen, TestContext.CancellationToken));
		}
		finally
		{
			release.Set();
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Closing_the_session_gives_back_a_resize_that_is_stuck_and_the_one_that_waits_behind_it()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);
		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);

		using ManualResetEventSlim entered = new();
		using ManualResetEventSlim release = new();

		session.SendResize = (shell, size) =>
		{
			entered.Set();
			_ = release.Wait(Patience);

			shell.ChangeWindowSize((uint)size.Columns, (uint)size.Rows, 0, 0);
		};

		try
		{
			Task stuck = session.ResizeAsync(new TerminalSize(100, 30), TestContext.CancellationToken).AsTask();

			Assert.IsTrue(entered.Wait(Patience));

			Task next = session.ResizeAsync(new TerminalSize(120, 40), TestContext.CancellationToken).AsTask();

			await Assert.ThrowsAsync<TimeoutException>(() => next.WaitAsync(Absence));

			await session.DisposeAsync();

			await Assert.ThrowsAsync<ObjectDisposedException>(() => stuck.WaitAsync(Patience));
			await Assert.ThrowsAsync<ObjectDisposedException>(() => next.WaitAsync(Patience));
		}
		finally
		{
			release.Set();
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_resize_does_not_wait_behind_a_write_that_is_stuck()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);

		session.DisposeTimeout = TimeSpan.FromSeconds(1);

		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);

		await server.Sshd.FreezeServerAsync();

		try
		{
			using CancellationTokenSource cancel = new();
			Task stuck = session.WriteAsync(MoreThanFits(), cancel.Token).AsTask();

			await Assert.ThrowsAsync<TimeoutException>(() => stuck.WaitAsync(TimeSpan.FromSeconds(2)));

			// What the library does with a resize while a send is stuck depends on where that send waits; here the resize itself is instant, so that the
			// only thing that could hold it back is the session making it wait for the write.
			session.SendResize = static (_, _) => { };

			await session.ResizeAsync(new TerminalSize(100, 30), TestContext.CancellationToken).AsTask().WaitAsync(Patience, TestContext.CancellationToken);

			Assert.AreEqual(new TerminalSize(100, 30), session.Size);

			await cancel.CancelAsync();
		}
		finally
		{
			await server.Sshd.ResumeServerAsync();
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_send_whose_token_was_canceled_before_it_began_sends_nothing()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);
		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);

		using CancellationTokenSource canceled = new();

		await canceled.CancelAsync();

		// A send that waited for a thread of the pool while its caller canceled: it looks at the token first.
		RecordingArrayPool pool = new();
		byte[] copy = pool.Rent(3);

		"BAD"u8.CopyTo(copy);

		Assert.Throws<OperationCanceledException>(() => SshTerminalSession.Send(session.RawShell, copy, 3, pool, canceled.Token));

		// It did not send them, and the copy is back in the pool, cleared, all the same.
		Assert.AreEqual(0, pool.Outstanding);
		pool.AssertNothingWentWrong();

		// Had it sent the bytes, the line that follows would have been BADok.
		await session.SendLineAsync("ok", TestContext.CancellationToken);

		string output = await screen.ReadUntilAsync("GOT ok\r\n", Patience, TestContext.CancellationToken);

		Assert.DoesNotContain("BAD", output);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_write_or_resize_that_waits_behind_a_connection_that_is_lost_is_told_so_and_not_that_it_was_canceled()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);
		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);

		using ManualResetEventSlim entered = new();
		using ManualResetEventSlim release = new();

		session.SendResize = (shell, size) =>
		{
			entered.Set();
			_ = release.Wait(Patience);
		};

		try
		{
			Task stuck = session.ResizeAsync(new TerminalSize(100, 30), TestContext.CancellationToken).AsTask();

			Assert.IsTrue(entered.Wait(Patience));

			Task waitingResize = session.ResizeAsync(new TerminalSize(120, 40), TestContext.CancellationToken).AsTask();

			await server.Sshd.KillServerAsync();

			TerminalEnd end = await session.Completion.WaitAsync(Patience, TestContext.CancellationToken);

			Assert.AreEqual(TerminalEndReason.ConnectionLost, end.Reason);

			TerminalException lost = await Assert.ThrowsAsync<TerminalException>(() => waitingResize.WaitAsync(Patience));

			Assert.AreEqual(TerminalFailureReason.ConnectionLost, lost.Reason);

			TerminalException lostStuck = await Assert.ThrowsAsync<TerminalException>(() => stuck.WaitAsync(Patience));

			Assert.AreEqual(TerminalFailureReason.ConnectionLost, lostStuck.Reason);
		}
		finally
		{
			release.Set();
		}
	}
}
