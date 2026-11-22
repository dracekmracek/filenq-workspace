// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers;
using System.Net.Sockets;
using Renci.SshNet;
using Renci.SshNet.Common;
using static FilenQ.Terminal.Tests.TerminalTestHelpers;

namespace FilenQ.Terminal.Tests;

/// <summary>
/// What a write and a resize do with a text that is longer than one chunk, with an empty text, with a cancel and with a call that fails, seen through the seams that
/// replace the send of one chunk and of a size. Each of these needs a moment that a real server cannot be made to produce on demand (a connection that breaks exactly
/// while a chunk goes out, a stream that is disposed under a call). The tests that send to a server that really takes the text are in <see cref="SshTerminalSessionTests"/>.
/// </summary>
[TestClass]
public sealed class SshTerminalWriteTests
{
	private const int ChunkSize = 32 * 1024;

	public TestContext TestContext { get; set; } = null!;

	/// <summary>A replacement for the send of a chunk that records what it was given, and gives the copy back to the pool as the real send does.</summary>
	private static Action<ShellStream, byte[], int, ArrayPool<byte>, CancellationToken> Recording(List<byte[]> chunks, Action<int>? afterChunk = null)
	{
		return (_, copy, length, pool, token) =>
		{
			try
			{
				token.ThrowIfCancellationRequested();
				chunks.Add(copy.AsSpan(0, length).ToArray());
			}
			finally
			{
				pool.Return(copy, clearArray: true);
			}

			afterChunk?.Invoke(chunks.Count);
		};
	}

	/// <summary>A replacement for the send of a chunk that gives the copy back and fails with <paramref name="failure"/>.</summary>
	private static Action<ShellStream, byte[], int, ArrayPool<byte>, CancellationToken> Failing(Exception failure)
	{
		return (_, copy, _, pool, _) =>
		{
			pool.Return(copy, clearArray: true);

			throw failure;
		};
	}

	[TestMethod]
	[DataRow(1)]
	[DataRow(ChunkSize)]
	[DataRow(ChunkSize + 1)]
	[DataRow((3 * ChunkSize) + 1696)]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_text_goes_out_in_chunks_of_at_most_32_KiB_in_order_and_whole(int length)
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);
		List<byte[]> chunks = [];
		byte[] text = new byte[length];

		for (int index = 0; index < text.Length; index++)
			text[index] = (byte)(index % 251);

		session.SendChunk = Recording(chunks);

		await session.WriteAsync(text, TestContext.CancellationToken);

		List<int> expected = [];

		for (int left = length; left > 0; left -= ChunkSize)
			expected.Add(Math.Min(left, ChunkSize));

		CollectionAssert.AreEqual(expected, chunks.ConvertAll(static chunk => chunk.Length), "the sizes of the chunks");
		CollectionAssert.AreEqual(text, chunks.SelectMany(static chunk => chunk).ToArray(), "the bytes, in order");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_cancel_that_comes_while_a_chunk_goes_out_stops_the_text_before_the_next_chunk()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);
		using CancellationTokenSource cancel = new();
		List<byte[]> chunks = [];

		session.SendChunk = Recording(
			chunks,
			count =>
			{
				if (count is 1)
					cancel.Cancel();
			});

		await Assert.ThrowsAsync<OperationCanceledException>(async () => await session.WriteAsync(new byte[3 * ChunkSize], cancel.Token));

		Assert.HasCount(1, chunks, "the chunk that was going out went out, and the others never did");
		Assert.IsFalse(session.Completion.IsCompleted, "a write that is canceled does not end the session");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_empty_write_returns_at_once_and_does_not_wait_behind_a_write_that_is_stuck()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);
		using ManualResetEventSlim entered = new();
		using ManualResetEventSlim release = new();
		Task? stuck = null;

		session.SendChunk = (shell, copy, length, pool, _) =>
		{
			entered.Set();
			release.Wait(Patience, CancellationToken.None);
			SshTerminalSession.Send(shell, copy, length, pool, CancellationToken.None);
		};

		try
		{
			stuck = session.WriteAsync(new byte[] { 65 }, TestContext.CancellationToken).AsTask();

			Assert.IsTrue(entered.Wait(Patience), "the first write is being sent");

			await session.WriteAsync(ReadOnlyMemory<byte>.Empty, TestContext.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(5), TestContext.CancellationToken);

			Assert.IsFalse(stuck.IsCompleted, "positive control: the first write is still stuck");
		}
		finally
		{
			release.Set();

			if (stuck is not null)
				await stuck.WaitAsync(Patience, TestContext.CancellationToken);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_write_whose_token_is_canceled_fails_even_when_there_is_nothing_to_send()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);
		using CancellationTokenSource canceled = new();

		await canceled.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(async () => await session.WriteAsync(ReadOnlyMemory<byte>.Empty, canceled.Token));
		await Assert.ThrowsAsync<OperationCanceledException>(async () => await session.WriteAsync(new byte[] { 65 }, canceled.Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_send_that_fails_with_the_connection_is_told_as_a_lost_connection_and_ends_the_session()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());

		Func<Exception>[] failures =
		[
			static () => new IOException("The pipe is broken."),
			static () => new SocketException((int)SocketError.ConnectionReset),
			static () => new SshConnectionException("The connection was terminated."),
			static () => new SshException("The channel was closed."),
		];

		foreach (Func<Exception> make in failures)
		{
			CapturingLogger logger = new();

			await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken, logger: logger);
			Exception cause = make();

			session.SendChunk = Failing(cause);

			TerminalException lost = await Assert.ThrowsAsync<TerminalException>(async () => await session.WriteAsync(new byte[] { 65 }, TestContext.CancellationToken));

			string kind = cause.GetType().Name;

			Assert.AreEqual(TerminalFailureReason.ConnectionLost, lost.Reason, kind);
			Assert.AreSame(cause, lost.InnerException, kind);
			Assert.AreEqual(TerminalEndReason.ConnectionLost, (await session.Completion.WaitAsync(Patience, TestContext.CancellationToken)).Reason, kind);
			Assert.AreEqual(1, logger.Messages.Count(static message => message.Contains("lost its connection", StringComparison.Ordinal)), kind);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_stream_that_was_disposed_under_a_send_is_a_terminal_that_ended_and_the_library_is_left_to_say_so()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);
		ObjectDisposedException cause = new("ShellStream");

		session.SendChunk = Failing(cause);

		TerminalException ended = await Assert.ThrowsAsync<TerminalException>(async () => await session.WriteAsync(new byte[] { 65 }, TestContext.CancellationToken));

		Assert.AreEqual(TerminalFailureReason.Closed, ended.Reason);
		Assert.AreSame(cause, ended.InnerException);
		Assert.IsFalse(session.Completion.IsCompleted, "the call does not end the session: the event of the library does, within moments");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_defect_of_ours_is_not_taken_for_a_failure_of_the_connection()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);

		session.SendChunk = Failing(new InvalidOperationException("a defect"));

		InvalidOperationException defect = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await session.WriteAsync(new byte[] { 65 }, TestContext.CancellationToken));

		Assert.AreEqual("a defect", defect.Message);
		Assert.IsFalse(session.Completion.IsCompleted, "a defect does not end the terminal");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_resize_that_fails_with_the_connection_is_told_as_a_lost_connection_and_the_size_stays_what_it_was()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);
		IOException cause = new("The pipe is broken.");

		session.SendResize = (_, _) => throw cause;

		TerminalException lost = await Assert.ThrowsAsync<TerminalException>(async () => await session.ResizeAsync(new TerminalSize(90, 30), TestContext.CancellationToken));

		Assert.AreEqual(TerminalFailureReason.ConnectionLost, lost.Reason);
		Assert.AreSame(cause, lost.InnerException);
		Assert.AreEqual(TerminalSize.Default, session.Size, "a size that was not sent is not the size of the session");
		Assert.AreEqual(TerminalEndReason.ConnectionLost, (await session.Completion.WaitAsync(Patience, TestContext.CancellationToken)).Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_resize_whose_token_was_canceled_before_it_began_sends_nothing_and_records_nothing()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(TestContext.CancellationToken);
		TerminalScreen screen = new(session);

		_ = await screen.ReadReadyAsync(TestContext.CancellationToken);

		using CancellationTokenSource canceled = new();

		await canceled.CancelAsync();

		// The work of a resize that waited for a thread of the pool while its caller canceled: it looks at the token first.
		Assert.Throws<OperationCanceledException>(() => session.ResizeStream(session.RawShell, new TerminalSize(90, 30), canceled.Token));

		Assert.AreEqual(TerminalSize.Default, session.Size);
		Assert.AreEqual("24 80", await session.AskSizeAsync(screen, TestContext.CancellationToken), "the program was not told");
	}
}
