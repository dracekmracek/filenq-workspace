// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using static FilenQ.Terminal.Tests.TerminalTestHelpers;

namespace FilenQ.Terminal.Tests;

/// <summary>
/// The arrays that carry what is typed and what is printed. Both can hold a secret (a typed password, a printed key), so every array of the session must
/// come back to its pool exactly once and cleared, whichever way it was used: these tests give the session a <see cref="RecordingArrayPool"/> and look.
/// </summary>
[TestClass]
public sealed class SshTerminalBufferTests
{
	/// <summary>
	/// Prints one line, then reads lines and says nothing: no echo, and no bell for input that does not fit (a terminal that has too much input rings one,
	/// and that would be output). Nothing but what the test does makes the session read or write.
	/// </summary>
	private const string Silent = """
		stty -echo -imaxbel
		printf 'READY\n'
		while read -r line; do :; done
		""";

	public TestContext TestContext { get; set; } = null!;

	private static SshTerminalOptions With(RecordingArrayPool pool, int outputBufferLimit = 1024 * 1024)
		=> new() { Pool = pool, OutputBufferLimit = outputBufferLimit };

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task What_was_typed_is_copied_to_an_array_that_is_back_in_the_pool_and_cleared_when_the_write_returns()
	{
		RecordingArrayPool pool = new();

		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync(Silent));
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken, options: With(pool));
		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);
		await WaitUntilAsync(() => pool.Outstanding is 0, Patience, "the first line of output was read and its array is back", TestContext.CancellationToken);

		int rented = pool.Rented;

		await session.TypeAsync("correct horse battery staple\r", TestContext.CancellationToken);

		Assert.AreEqual(rented + 1, pool.Rented, "the text went through one array of the pool");
		Assert.AreEqual(0, pool.Outstanding, "and the array is back when the write is over");
		Assert.AreEqual(0, session.BufferedBytes, "nothing was echoed");
		pool.AssertNothingWentWrong();
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task What_was_typed_arrives_exactly_although_the_array_it_was_copied_to_is_longer_and_not_empty()
	{
		RecordingArrayPool pool = new();

		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken, options: With(pool));
		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);

		await session.SendLineAsync("hello world", TestContext.CancellationToken);

		// The echo shows what reached the terminal of the server: the text and the line end, and nothing of what the array held besides.
		Assert.AreEqual("hello world\r\nGOT hello world\r\n", await screen.ReadUntilAsync("GOT hello world\r\n", Patience, TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_chunks_of_the_output_go_back_to_the_pool_cleared_as_the_reader_takes_them()
	{
		RecordingArrayPool pool = new();

		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync(FixtureProgram.Numbers));
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken, options: With(pool));
		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);

		await session.SendLineAsync("1 100000", TestContext.CancellationToken);
		_ = await screen.ReadUntilAsync("END 100000\n", Patience, TestContext.CancellationToken);

		await WaitUntilAsync(() => pool.Outstanding is 0, Patience, "every chunk that was read is back in the pool", TestContext.CancellationToken);

		Assert.IsGreaterThan(5, pool.Rented, "about 600 kilobytes arrived in more than a few chunks");
		Assert.AreEqual(pool.Rented, pool.Returned);
		pool.AssertNothingWentWrong();
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_chunk_whose_read_failed_goes_back_to_the_pool_cleared_and_the_failure_ends_the_terminal()
	{
		RecordingArrayPool pool = new();

		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken, options: With(pool));

		try
		{
			TerminalScreen screen = new(session);

			_ = await screen.ReadReadyAsync(TestContext.CancellationToken);
			await WaitUntilAsync(() => pool.Outstanding is 0, Patience, "the first line of output was read and its array is back", TestContext.CancellationToken);

			// What the library does when its stream is disposed in the middle of a read.
			session.ReadFromShell = static (_, _) => throw new ObjectDisposedException("the stream");

			int rented = pool.Rented;

			await session.SendLineAsync("size", TestContext.CancellationToken);

			Assert.AreEqual(TerminalEndReason.Failed, (await session.Completion.WaitAsync(Patience, TestContext.CancellationToken)).Reason);
			Assert.IsGreaterThan(rented, pool.Rented, "a chunk was rented for the read that failed");
		}
		finally
		{
			await session.DisposeAsync();
		}

		await WaitUntilAsync(() => pool.Outstanding is 0, Patience, "every array is back in the pool, the one of the failed read too", TestContext.CancellationToken);
		pool.AssertNothingWentWrong();
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Output_that_nobody_has_read_goes_back_to_the_pool_cleared_when_the_session_is_closed()
	{
		RecordingArrayPool pool = new();

		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken, options: With(pool, SshTerminalOptions.MinOutputBufferLimit));

		try
		{
			TerminalScreen screen = new(session);

			_ = await screen.ReadReadyAsync(TestContext.CancellationToken);

			// A flood that nobody reads: the queue fills up to its limit and the program is held back.
			await session.SendLineAsync("flood 33554432", TestContext.CancellationToken);
			await WaitUntilAsync(() => session.BufferedBytes >= SshTerminalOptions.MinOutputBufferLimit, Patience, "output is queued that nobody reads", TestContext.CancellationToken);

			Assert.IsGreaterThan(0, pool.Outstanding, "the queued output is in arrays of the pool");
		}
		finally
		{
			await session.DisposeAsync();
		}

		await WaitUntilAsync(() => pool.Outstanding is 0, Patience, "every array is back in the pool", TestContext.CancellationToken);
		pool.AssertNothingWentWrong();
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_send_that_was_left_behind_keeps_its_copy_until_it_ends_and_then_gives_it_back_cleared()
	{
		RecordingArrayPool pool = new();

		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync(Silent));
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken, options: With(pool));
		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);
		await WaitUntilAsync(() => pool.Outstanding is 0, Patience, "the first line of output was read and its array is back", TestContext.CancellationToken);

		await server.Sshd.FreezeServerAsync();

		try
		{
			using CancellationTokenSource cancel = new();

			// More than the SSH window and the buffers of the sockets hold together: the send waits for a server that does not read.
			Task stuck = session.WriteAsync(new byte[16 * 1024 * 1024], cancel.Token).AsTask();

			await Assert.ThrowsAsync<TimeoutException>(() => stuck.WaitAsync(TimeSpan.FromSeconds(2)));
			Assert.AreEqual(1, pool.Outstanding, "the copy of the chunk that is being sent");

			await cancel.CancelAsync();
			await Assert.ThrowsAsync<OperationCanceledException>(() => stuck.WaitAsync(Patience));
			Assert.AreEqual(1, pool.Outstanding, "the send that was left behind still holds its copy");

			await server.Sshd.ResumeServerAsync();
			await WaitUntilAsync(() => pool.Outstanding is 0, Patience, "the send that was left behind has ended and gave its copy back", TestContext.CancellationToken);

			pool.AssertNothingWentWrong();
		}
		finally
		{
			await server.Sshd.ResumeServerAsync();
		}
	}
}
