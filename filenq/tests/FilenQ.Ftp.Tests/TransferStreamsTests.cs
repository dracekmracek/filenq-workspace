// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.TestSupport;

namespace FilenQ.Ftp.Tests;

[TestClass]
public sealed class TransferStreamsTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	private sealed class Collector : IProgress<FtpTransferProgress>
	{
		public List<FtpTransferProgress> Items { get; } = [];

		public void Report(FtpTransferProgress value)
			=> Items.Add(value);
	}

	/// <summary>A source that waits for the token that it is read with, as a slow local file would, then reports the cancellation as every stream does.</summary>
	private sealed class BlockingSource : Stream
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
			await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);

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

	/// <summary>Delivers some bytes and then fails, as a file on a disk that goes bad does.</summary>
	private sealed class FailingSource(byte[] first, Exception failure) : Stream
	{
		private bool _delivered;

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
			if (_delivered)
				return ValueTask.FromException<int>(failure);

			_delivered = true;
			first.CopyTo(buffer);

			return ValueTask.FromResult(first.Length);
		}

		public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

		public override void Flush()
		{
		}

		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

		public override void SetLength(long value) => throw new NotSupportedException();

		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	}

	/// <summary>A source that delivers data whatever the token says, as a stream that does not look at it.</summary>
	private sealed class DeafSource(int blocks) : Stream
	{
		private int _left = blocks;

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
			if (_left-- <= 0)
				return ValueTask.FromResult(0);

			buffer.Span[0] = 1;

			return ValueTask.FromResult(1);
		}

		public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

		public override void Flush()
		{
		}

		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

		public override void SetLength(long value) => throw new NotSupportedException();

		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	}

	/// <summary>Fails once and would deliver data after that, as a file that comes back.</summary>
	private sealed class RecoveringSource : Stream
	{
		private int _reads;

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
			if (_reads++ is 0)
				return ValueTask.FromException<int>(new IOException("A moment of failure."));

			buffer.Span[0] = 1;

			return ValueTask.FromResult(1);
		}

		public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

		public override void Flush()
		{
		}

		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

		public override void SetLength(long value) => throw new NotSupportedException();

		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	}

	private static TransferProgress Quiet()
		=> new(null, TransferProgress.DefaultInterval);

	[TestMethod]
	public async Task The_download_sink_writes_after_what_was_there_and_counts_what_it_wrote()
	{
		using TempDirectory directory = new("filenq-sink");
		string path = directory.Combine("a.part");
		await File.WriteAllBytesAsync(path, new byte[10], Token);
		Collector collector = new();
		TransferProgress progress = new(collector, TimeSpan.Zero);
		progress.Begin(10, 25);

		await using (FileStream file = new(path, FileMode.Open, FileAccess.Write, FileShare.None))
		{
			_ = file.Seek(0, SeekOrigin.End);
			DownloadSink sink = new(file, baseOffset: 10, progress);

			await sink.WriteAsync(new byte[] { 1, 2, 3 }, Token);
			await sink.WriteAsync(new byte[] { 4, 5 }.AsMemory(), Token);

			Assert.AreEqual(5L, sink.Written);
			Assert.IsNull(sink.LocalFailure);
		}

		Assert.AreEqual(15L, new FileInfo(path).Length);
		Assert.AreEqual(new FtpTransferProgress(15, 25), collector.Items[^1]);
	}

	[TestMethod]
	public async Task A_failure_of_the_local_file_is_kept_and_thrown_as_it_was()
	{
		using TempDirectory directory = new("filenq-sink");
		FileStream file = new(directory.Combine("a.part"), FileMode.Create, FileAccess.Write, FileShare.None);
		DownloadSink sink = new(file, 0, Quiet());
		await file.DisposeAsync();

		ObjectDisposedException thrown = await Assert.ThrowsAsync<ObjectDisposedException>(async () => await sink.WriteAsync(new byte[] { 1 }, Token));

		Assert.AreSame(thrown, sink.LocalFailure, "What the library makes of the failure is not what the caller needs; the caller needs the failure.");
	}

	[TestMethod]
	public async Task A_file_that_cannot_be_written_is_a_local_failure_too()
	{
		using TempDirectory directory = new("filenq-sink");
		await File.WriteAllBytesAsync(directory.Combine("a.part"), [1], Token);
		await using FileStream file = new(directory.Combine("a.part"), FileMode.Open, FileAccess.Read, FileShare.Read);
		DownloadSink sink = new(file, 0, Quiet());

		NotSupportedException thrown = await Assert.ThrowsAsync<NotSupportedException>(async () => await sink.WriteAsync(new byte[] { 1 }, Token));

		Assert.AreSame(thrown, sink.LocalFailure);
	}

	[TestMethod]
	public async Task The_download_sink_takes_data_up_to_the_size_that_the_server_named_and_refuses_the_first_byte_beyond_it()
	{
		using TempDirectory directory = new("filenq-sink");
		string path = directory.Combine("a.part");
		await File.WriteAllBytesAsync(path, new byte[500], Token);

		await using (FileStream file = new(path, FileMode.Open, FileAccess.Write, FileShare.None))
		{
			_ = file.Seek(0, SeekOrigin.End);
			DownloadSink sink = new(file, baseOffset: 500, Quiet(), limit: 1000);

			await sink.WriteAsync(new byte[300], Token);
			await sink.WriteAsync(new byte[200], Token);

			Assert.IsFalse(sink.Overflowed, "A file that is exactly as long as the server said is no overflow.");
			Assert.AreEqual(500L, sink.Written);

			InvalidDataException thrown = await Assert.ThrowsAsync<InvalidDataException>(async () => await sink.WriteAsync(new byte[1], Token));

			Assert.IsNotNull(thrown);
			Assert.IsTrue(sink.Overflowed);
			Assert.IsNull(sink.LocalFailure, "Data beyond the size is the server's fault, not the local file's.");
			Assert.AreEqual(500L, sink.Written, "Something of the refused data was written.");
		}

		Assert.AreEqual(1000L, new FileInfo(path).Length);
	}

	[TestMethod]
	public async Task A_block_that_would_cross_the_size_is_refused_whole_and_without_a_size_nothing_is_refused()
	{
		using TempDirectory directory = new("filenq-sink");

		await using (FileStream bounded = new(directory.Combine("a.part"), FileMode.Create, FileAccess.Write, FileShare.None))
		{
			DownloadSink sink = new(bounded, 0, Quiet(), limit: 1000);

			await sink.WriteAsync(new byte[600], Token);

			_ = await Assert.ThrowsAsync<InvalidDataException>(async () => await sink.WriteAsync(new byte[600], Token));

			Assert.AreEqual(600L, sink.Written);
		}

		await using (FileStream unbounded = new(directory.Combine("b.part"), FileMode.Create, FileAccess.Write, FileShare.None))
		{
			DownloadSink sink = new(unbounded, 0, Quiet());

			await sink.WriteAsync(new byte[5000], Token);

			Assert.IsFalse(sink.Overflowed);
			Assert.AreEqual(5000L, sink.Written);
		}
	}

	[TestMethod]
	public async Task The_download_sink_is_write_only_and_does_not_seek()
	{
		using TempDirectory directory = new("filenq-sink");
		await using FileStream file = new(directory.Combine("a.part"), FileMode.Create, FileAccess.Write, FileShare.None);
		DownloadSink sink = new(file, 0, Quiet());

		Assert.IsTrue(sink.CanWrite);
		Assert.IsFalse(sink.CanRead);
		Assert.IsFalse(sink.CanSeek);
		Assert.Throws<NotSupportedException>(() => sink.Read(new byte[1], 0, 1));
		Assert.Throws<NotSupportedException>(() => sink.Seek(0, SeekOrigin.Begin));
		Assert.Throws<NotSupportedException>(() => sink.SetLength(0));
		Assert.Throws<NotSupportedException>(() => sink.Position = 0);
		Assert.Throws<NotSupportedException>(() => sink.Write(new byte[1], 0, 1));
	}

	[TestMethod]
	public async Task The_upload_stream_reads_the_source_to_its_end_and_counts_it()
	{
		byte[] data = new byte[100_000];
		new Random(1).NextBytes(data);
		await using MemoryStream source = new(data);
		EndingStream stream = new(source, Quiet(), CancellationToken.None);
		using MemoryStream copy = new();

		await stream.CopyToAsync(copy, 4096, Token);

		CollectionAssert.AreEqual(data, copy.ToArray());
		Assert.AreEqual(100_000L, stream.BytesRead);
		Assert.AreEqual(100_000L, stream.Position);
		stream.ThrowIfEnded();
		Assert.IsNull(stream.LocalFailure);
	}

	[TestMethod]
	public async Task The_length_is_not_told_to_the_library_because_data_that_ends_early_would_then_hold_the_upload_for_ever()
	{
		await using MemoryStream source = new([1, 2, 3]);
		EndingStream stream = new(source, Quiet(), CancellationToken.None);

		Assert.Throws<NotSupportedException>(() => _ = stream.Length);
	}

	[TestMethod]
	public async Task A_stream_that_is_stopped_before_it_is_read_ends_the_data_and_keeps_ending_it()
	{
		await using MemoryStream source = new([1, 2, 3, 4]);
		using CancellationTokenSource stop = new();
		EndingStream stream = new(source, Quiet(), stop.Token);
		await stop.CancelAsync();
		byte[] buffer = new byte[10];

		Assert.AreEqual(0, await stream.ReadAsync(buffer, Token));
		Assert.AreEqual(0, await stream.ReadAsync(buffer, Token));
		Assert.AreEqual(0L, stream.BytesRead);
		Assert.Throws<OperationCanceledException>(stream.ThrowIfEnded);
	}

	[TestMethod]
	public async Task A_stream_that_is_stopped_ends_the_data_even_when_the_source_does_not_look_at_the_token()
	{
		using CancellationTokenSource stop = new();
		EndingStream stream = new(new DeafSource(blocks: 10), Quiet(), stop.Token);
		byte[] buffer = new byte[10];

		Assert.AreEqual(1, await stream.ReadAsync(buffer, Token));

		await stop.CancelAsync();

		Assert.AreEqual(0, await stream.ReadAsync(buffer, Token), "Data went on after the transfer was stopped.");
		Assert.AreEqual(1L, stream.BytesRead);
		Assert.Throws<OperationCanceledException>(stream.ThrowIfEnded);
	}

	[TestMethod]
	public async Task Once_the_data_has_ended_with_a_failure_it_does_not_go_on_when_the_source_recovers()
	{
		EndingStream stream = new(new RecoveringSource(), Quiet(), CancellationToken.None);
		byte[] buffer = new byte[10];

		Assert.AreEqual(0, await stream.ReadAsync(buffer, Token));
		Assert.AreEqual(0, await stream.ReadAsync(buffer, Token), "A file with a gap in the middle was sent as if it were whole.");
		Assert.AreEqual(0L, stream.BytesRead);
		Assert.Throws<IOException>(stream.ThrowIfEnded);
	}

	[TestMethod]
	public async Task A_stream_that_is_stopped_while_the_source_is_slow_ends_the_data_instead_of_throwing()
	{
		using CancellationTokenSource stop = new();
		EndingStream stream = new(new BlockingSource(), Quiet(), stop.Token);
		byte[] buffer = new byte[10];

		Task<int> read = stream.ReadAsync(buffer, Token).AsTask();
		await Task.Delay(50, Token);
		Assert.IsFalse(read.IsCompleted, "The read did not wait for the source.");

		await stop.CancelAsync();

		Assert.AreEqual(0, await read.WaitAsync(TimeSpan.FromSeconds(10), Token));
		Assert.Throws<OperationCanceledException>(stream.ThrowIfEnded);
	}

	[TestMethod]
	public async Task A_failure_of_the_local_file_ends_the_data_and_is_thrown_afterwards_as_it_was()
	{
		IOException failure = new("The disk failed.");
		EndingStream stream = new(new FailingSource([1, 2, 3], failure), Quiet(), CancellationToken.None);
		byte[] buffer = new byte[10];

		Assert.AreEqual(3, await stream.ReadAsync(buffer, Token));
		Assert.AreEqual(0, await stream.ReadAsync(buffer, Token), "The failure reached the library, which would have thrown it away or wrapped it.");
		Assert.AreEqual(0, await stream.ReadAsync(buffer, Token));
		Assert.AreSame(failure, stream.LocalFailure);

		IOException thrown = Assert.Throws<IOException>(stream.ThrowIfEnded);

		Assert.AreEqual("The disk failed.", thrown.Message);
	}

	[TestMethod]
	public async Task The_upload_stream_is_read_only_and_does_not_seek()
	{
		await using MemoryStream source = new([1]);
		EndingStream stream = new(source, Quiet(), CancellationToken.None);

		Assert.IsTrue(stream.CanRead);
		Assert.IsFalse(stream.CanWrite);
		Assert.IsFalse(stream.CanSeek);
		Assert.Throws<NotSupportedException>(() => stream.Read(new byte[1], 0, 1));
		Assert.Throws<NotSupportedException>(() => stream.Seek(0, SeekOrigin.Begin));
		Assert.Throws<NotSupportedException>(() => stream.SetLength(0));
		Assert.Throws<NotSupportedException>(() => stream.Position = 0);
		Assert.Throws<NotSupportedException>(() => stream.Write(new byte[1], 0, 1));
	}

	[TestMethod]
	public async Task Reading_the_source_is_a_sign_of_life_for_the_watch()
	{
		ManualTimeProvider time = new();
		TransferProgress progress = new(null, TransferProgress.DefaultInterval, time);
		await using MemoryStream source = new([1, 2, 3]);
		EndingStream stream = new(source, progress, CancellationToken.None);

		time.Advance(TimeSpan.FromSeconds(40));
		Assert.AreEqual(TimeSpan.FromSeconds(40), progress.Silence);

		_ = await stream.ReadAsync(new byte[10], Token);

		Assert.AreEqual(TimeSpan.Zero, progress.Silence);
	}
}
