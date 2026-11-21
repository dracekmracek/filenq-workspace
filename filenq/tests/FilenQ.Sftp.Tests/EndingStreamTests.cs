// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Sftp.Tests;

[TestClass]
public sealed class EndingStreamTests
{
	public TestContext TestContext { get; set; } = null!;

	private static async Task<byte[]> ReadAllAsync(EndingStream stream, int block, CancellationToken cancellationToken)
	{
		using MemoryStream all = new();
		byte[] buffer = new byte[block];

		while (true)
		{
			int read = await stream.ReadAsync(buffer.AsMemory(), cancellationToken);

			if (read == 0)
				return all.ToArray();

			all.Write(buffer, 0, read);
		}
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task The_data_arrives_unchanged_and_nothing_is_reported_when_nothing_goes_wrong()
	{
		byte[] data = new byte[100_000];
		new Random(5).NextBytes(data);
		using MemoryStream source = new(data);
		using EndingStream stream = new(source, CancellationToken.None);

		byte[] read = await ReadAllAsync(stream, 7_000, TestContext.CancellationToken);

		CollectionAssert.AreEqual(data, read);
		stream.ThrowIfEnded();
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task A_cancellation_ends_the_data_without_an_exception_and_is_reported_afterwards()
	{
		using MemoryStream source = new(new byte[10_000]);
		using CancellationTokenSource stop = new();
		using EndingStream stream = new(source, stop.Token);
		byte[] buffer = new byte[1_000];

		Assert.AreEqual(1_000, await stream.ReadAsync(buffer.AsMemory(), TestContext.CancellationToken));

		await stop.CancelAsync();

		Assert.AreEqual(0, await stream.ReadAsync(buffer.AsMemory(), TestContext.CancellationToken), "the library sees the end of the file");
		Assert.AreEqual(0, await stream.ReadAsync(buffer.AsMemory(), TestContext.CancellationToken), "and goes on seeing it");

		OperationCanceledException canceled = Assert.Throws<OperationCanceledException>(stream.ThrowIfEnded);
		Assert.AreEqual(stop.Token, canceled.CancellationToken);
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task A_token_that_is_canceled_before_the_first_read_ends_the_data_at_once()
	{
		using MemoryStream source = new(new byte[10_000]);
		using EndingStream stream = new(source, new CancellationToken(canceled: true));

		Assert.AreEqual(0, await stream.ReadAsync(new byte[100].AsMemory(), TestContext.CancellationToken));
		Assert.AreEqual(0, source.Position, "nothing was read from the file");
		Assert.Throws<OperationCanceledException>(stream.ThrowIfEnded);
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task A_cancellation_while_a_read_is_pending_ends_the_data_too()
	{
		using CancellationTokenSource stop = new();
		using PendingStream source = new();
		using EndingStream stream = new(source, stop.Token);

		ValueTask<int> read = stream.ReadAsync(new byte[100].AsMemory(), TestContext.CancellationToken);
		Assert.IsFalse(read.IsCompleted);

		await stop.CancelAsync();

		Assert.AreEqual(0, await read);
		Assert.Throws<OperationCanceledException>(stream.ThrowIfEnded);
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task A_failure_of_the_local_file_ends_the_data_and_is_thrown_as_it_was_afterwards()
	{
		using FailingStream source = new(5_000, new IOException("the disk went away"));
		using EndingStream stream = new(source, CancellationToken.None);
		byte[] buffer = new byte[4_000];

		Assert.AreEqual(4_000, await stream.ReadAsync(buffer.AsMemory(), TestContext.CancellationToken));
		Assert.AreEqual(1_000, await stream.ReadAsync(buffer.AsMemory(), TestContext.CancellationToken));
		Assert.AreEqual(0, await stream.ReadAsync(buffer.AsMemory(), TestContext.CancellationToken), "the failure is the end of the data for the library");

		int readsSoFar = source.Reads;
		Assert.AreEqual(0, await stream.ReadAsync(buffer.AsMemory(), TestContext.CancellationToken));
		Assert.AreEqual(readsSoFar, source.Reads, "the file is not asked again");

		IOException failure = Assert.Throws<IOException>(stream.ThrowIfEnded);
		Assert.AreEqual("the disk went away", failure.Message);
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task The_overload_with_an_array_reads_the_same()
	{
		byte[] data = new byte[3_000];
		new Random(6).NextBytes(data);
		using MemoryStream source = new(data);
		using EndingStream stream = new(source, CancellationToken.None);
		byte[] buffer = new byte[2_000];

#pragma warning disable CA1835 // The overload with an array is the one under test.
		Assert.AreEqual(1_500, await stream.ReadAsync(buffer, 100, 1_500, TestContext.CancellationToken));
		CollectionAssert.AreEqual(data[..1_500], buffer[100..1_600]);
		Assert.AreEqual(1_500, await stream.ReadAsync(buffer, 0, 2_000, TestContext.CancellationToken));
		Assert.AreEqual(0, await stream.ReadAsync(buffer, 0, 2_000, TestContext.CancellationToken));
#pragma warning restore CA1835
	}

	[TestMethod]
	[Timeout(10_000)]
	public void It_is_a_read_only_stream_that_is_read_asynchronously_and_does_not_own_its_source()
	{
		using MemoryStream source = new(new byte[10]);
		EndingStream stream = new(source, CancellationToken.None);

		Assert.IsTrue(stream.CanRead);
		Assert.IsFalse(stream.CanSeek);
		Assert.IsFalse(stream.CanWrite);
		Assert.Throws<NotSupportedException>(() => stream.Length);
		Assert.Throws<NotSupportedException>(() => stream.Position);
		Assert.Throws<NotSupportedException>(() => stream.Position = 0);
		Assert.Throws<NotSupportedException>(() => stream.Seek(0, SeekOrigin.Begin));
		Assert.Throws<NotSupportedException>(() => stream.SetLength(0));
		Assert.Throws<NotSupportedException>(() => stream.Write(new byte[1], 0, 1));
		Assert.Throws<NotSupportedException>(() => stream.Read(new byte[1], 0, 1));
		stream.Flush();

		stream.Dispose();

		Assert.IsTrue(source.CanRead, "disposing the wrapper leaves the file to its owner");
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task A_source_that_ignores_its_token_is_not_read_again_once_the_transfer_was_told_to_stop()
	{
		using TokenIgnoringStream source = new();
		using CancellationTokenSource stop = new();
		using EndingStream stream = new(source, stop.Token);
		byte[] buffer = new byte[100];

		Assert.AreEqual(100, await stream.ReadAsync(buffer.AsMemory(), TestContext.CancellationToken));
		Assert.AreEqual(1, source.Reads);

		await stop.CancelAsync();

		Assert.AreEqual(0, await stream.ReadAsync(buffer.AsMemory(), TestContext.CancellationToken), "the data ends although the source has more");
		Assert.AreEqual(1, source.Reads, "and the source is not asked for it");
		Assert.Throws<OperationCanceledException>(stream.ThrowIfEnded);
	}

	/// <summary>A source whose reads always succeed at once, whatever token they are given.</summary>
	private sealed class TokenIgnoringStream : Stream
	{
		public int Reads { get; private set; }

		public override bool CanRead => true;

		public override bool CanSeek => false;

		public override bool CanWrite => false;

		public override long Length => throw new NotSupportedException();

		public override long Position
		{
			get => throw new NotSupportedException();
			set => throw new NotSupportedException();
		}

		public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
		{
			Reads++;

			return ValueTask.FromResult(buffer.Length);
		}

		public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

		public override void Flush()
		{
		}

		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

		public override void SetLength(long value) => throw new NotSupportedException();

		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	}

	/// <summary>A source whose read never ends by itself, only by its cancellation.</summary>
	private sealed class PendingStream : Stream
	{
		public override bool CanRead => true;

		public override bool CanSeek => false;

		public override bool CanWrite => false;

		public override long Length => throw new NotSupportedException();

		public override long Position
		{
			get => throw new NotSupportedException();
			set => throw new NotSupportedException();
		}

		public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
		{
			await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);

			return 0;
		}

		public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

		public override void Flush()
		{
		}

		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

		public override void SetLength(long value) => throw new NotSupportedException();

		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	}

	/// <summary>A source that delivers a number of bytes and then fails.</summary>
	private sealed class FailingStream(int bytes, Exception failure) : Stream
	{
		private int _left = bytes;

		public int Reads { get; private set; }

		public override bool CanRead => true;

		public override bool CanSeek => false;

		public override bool CanWrite => false;

		public override long Length => throw new NotSupportedException();

		public override long Position
		{
			get => throw new NotSupportedException();
			set => throw new NotSupportedException();
		}

		public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
		{
			Reads++;

			if (_left == 0)
				return ValueTask.FromException<int>(failure);

			int count = Math.Min(_left, buffer.Length);
			_left -= count;

			return ValueTask.FromResult(count);
		}

		public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

		public override void Flush()
		{
		}

		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

		public override void SetLength(long value) => throw new NotSupportedException();

		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	}
}
