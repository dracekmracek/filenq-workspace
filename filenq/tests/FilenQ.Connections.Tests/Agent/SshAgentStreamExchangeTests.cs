// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net.Sockets;
using FilenQ.Connections.Agent;

namespace FilenQ.Connections.Tests.Agent;

/// <summary>
/// What is made of the ways in which a stream to an agent can fail, with streams that fail as the test says. A real socket or pipe fails differently on every system (a cancellation may
/// surface as an I/O error, a write to a closed pipe as another), so what the exchange makes of each kind of failure is decided here and not left to what a system happens to do.
/// </summary>
[TestClass]
public sealed class SshAgentStreamExchangeTests
{
	private static readonly TimeSpan Generous = TimeSpan.FromSeconds(20);

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	[DataRow("io")]
	[DataRow("socket")]
	[DataRow("disposed")]
	[Timeout(30_000)]
	public async Task A_stream_that_fails_when_the_request_is_written_is_a_disconnect_and_is_closed(string failure)
	{
		using ScriptedStream stream = new(
			static (_, _) => throw new InvalidOperationException("the answer is never read"),
			(_, _) => throw FailureOf(failure));

		SshAgentException thrown = await Assert.ThrowsExactlyAsync<SshAgentException>(() => Exchange(stream));

		Assert.AreEqual(SshAgentFailureReason.Disconnected, thrown.Reason);
		Assert.IsTrue(stream.IsDisposed, "the stream is closed after a failure");
	}

	[TestMethod]
	[DataRow("io")]
	[DataRow("socket")]
	[DataRow("disposed")]
	[Timeout(30_000)]
	public async Task A_stream_that_fails_when_the_answer_is_read_is_a_disconnect_and_is_closed(string failure)
	{
		using ScriptedStream stream = new((_, _) => throw FailureOf(failure), static (_, _) => ValueTask.CompletedTask);

		SshAgentException thrown = await Assert.ThrowsExactlyAsync<SshAgentException>(() => Exchange(stream));

		Assert.AreEqual(SshAgentFailureReason.Disconnected, thrown.Reason);
		Assert.IsTrue(stream.IsDisposed, "the stream is closed after a failure");
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_read_that_fails_because_the_time_is_over_is_the_time_that_ended_and_not_a_disconnect()
	{
		// Some systems report a read that was canceled as an I/O error.
		using ScriptedStream stream = new(
			async (_, token) =>
			{
				try
				{
					await Task.Delay(Timeout.Infinite, token);
				}
				catch (OperationCanceledException)
				{
					throw new IOException("The I/O operation has been aborted.");
				}

				return 0;
			},
			static (_, _) => ValueTask.CompletedTask);

		SshAgentException thrown = await Assert.ThrowsExactlyAsync<SshAgentException>(() => Exchange(stream, TimeSpan.FromMilliseconds(300)));

		Assert.AreEqual(SshAgentFailureReason.TimedOut, thrown.Reason);
		Assert.IsTrue(stream.IsDisposed);
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_read_that_fails_because_the_caller_canceled_is_a_cancellation_and_not_a_failure_of_the_agent()
	{
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
		using ScriptedStream stream = new(
			async (_, token) =>
			{
				await cancel.CancelAsync();

				try
				{
					await Task.Delay(Timeout.Infinite, token);
				}
				catch (OperationCanceledException)
				{
					throw new IOException("The I/O operation has been aborted.");
				}

				return 0;
			},
			static (_, _) => ValueTask.CompletedTask);

		await Assert.ThrowsAsync<OperationCanceledException>(() => SshAgentStreamExchange.ExchangeAsync(_ => Task.FromResult<Stream>(stream), new byte[] { 11 }, Generous, cancel.Token));

		Assert.IsTrue(stream.IsDisposed);
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task The_stream_is_closed_when_the_exchange_is_over()
	{
		byte[] answer = [12, 0, 0, 0, 0];
		int offered = 0;
		using ScriptedStream stream = new(
			(buffer, _) =>
			{
				// The length first, then the message, as a stream hands them out.
				byte[] bytes = offered is 0 ? [0, 0, 0, (byte)answer.Length] : answer;
				offered++;
				bytes.CopyTo(buffer);

				return ValueTask.FromResult(bytes.Length);
			},
			static (_, _) => ValueTask.CompletedTask);

		byte[] received = await Exchange(stream);

		CollectionAssert.AreEqual(answer, received);
		Assert.IsTrue(stream.IsDisposed, "the connection to the agent is not kept after the answer");
	}

	private static Exception FailureOf(string kind)
		=> kind switch
		{
			"io" => new IOException("Broken pipe."),
			"socket" => new SocketException((int)SocketError.ConnectionReset),
			"disposed" => new ObjectDisposedException("stream"),
			_ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
		};

	private Task<byte[]> Exchange(Stream stream, TimeSpan? timeout = null)
		=> SshAgentStreamExchange.ExchangeAsync(_ => Task.FromResult(stream), new byte[] { 11 }, timeout ?? Generous, Token);

	/// <summary>A stream whose reads and writes do what the test says, and which knows whether it was closed.</summary>
	private sealed class ScriptedStream(Func<Memory<byte>, CancellationToken, ValueTask<int>> read, Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask> write) : Stream
	{
		public bool IsDisposed { get; private set; }

		public override bool CanRead
			=> true;

		public override bool CanSeek
			=> false;

		public override bool CanWrite
			=> true;

		public override long Length
			=> throw new NotSupportedException();

		public override long Position
		{
			get => throw new NotSupportedException();
			set => throw new NotSupportedException();
		}

		public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
			=> read(buffer, cancellationToken);

		public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
			=> write(buffer, cancellationToken);

		public override Task FlushAsync(CancellationToken cancellationToken)
			=> Task.CompletedTask;

		public override void Flush()
		{
		}

		public override int Read(byte[] buffer, int offset, int count)
			=> throw new NotSupportedException();

		public override long Seek(long offset, SeekOrigin origin)
			=> throw new NotSupportedException();

		public override void SetLength(long value)
			=> throw new NotSupportedException();

		public override void Write(byte[] buffer, int offset, int count)
			=> throw new NotSupportedException();

		protected override void Dispose(bool disposing)
		{
			IsDisposed = true;
			base.Dispose(disposing);
		}
	}
}
