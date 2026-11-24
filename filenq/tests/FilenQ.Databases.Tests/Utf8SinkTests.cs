// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.Databases.Export;

namespace FilenQ.Databases.Tests;

/// <summary>The encoding of text into a buffer of a fixed size: the bytes that reach the stream are those of the text however it was cut, and the size that is counted is the size of the file.</summary>
[TestClass]
public sealed class Utf8SinkTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	public async Task The_bytes_that_reach_the_stream_are_those_of_the_text_however_it_was_cut_and_the_count_is_their_number()
	{
		// Characters of one, two, three and four bytes, and the text is cut at random places, which splits the pairs of units that make the characters of four bytes.
		string[] alphabet = ["a", "Z", " ", "\r\n", "é", "ž", "日", "本", "€", "😀", "🎉"];
		Random random = new(20260123);
		StringBuilder builder = new();

		while (builder.Length < 400_000)
			_ = builder.Append(alphabet[random.Next(alphabet.Length)]);

		string text = builder.ToString();

		using MemoryStream stream = new();
		Utf8Sink sink = new(stream);

		for (int position = 0; position < text.Length;)
		{
			int length = Math.Min(random.Next(1, 700), text.Length - position);

			await sink.WriteAsync(text.AsMemory(position, length), Token);

			position += length;
		}

		await sink.CompleteAsync(Token);

		byte[] expected = Encoding.UTF8.GetBytes(text);

		CollectionAssert.AreEqual(expected, stream.ToArray());
		Assert.AreEqual(expected.Length, sink.BytesTotal);
	}

	[TestMethod]
	public async Task A_write_that_is_larger_than_the_buffer_goes_through_in_pieces_and_is_whole_at_the_end()
	{
		string text = new('é', (3 * Utf8Sink.BufferSize) + 7);

		using MemoryStream stream = new();
		Utf8Sink sink = new(stream);

		await sink.WriteAsync(text.AsMemory(), Token);
		await sink.CompleteAsync(Token);

		Assert.AreEqual(text, Encoding.UTF8.GetString(stream.ToArray()));
		Assert.AreEqual(2L * text.Length, sink.BytesTotal);
	}

	[TestMethod]
	public async Task Nothing_reaches_the_stream_until_the_buffer_is_full_or_the_sink_is_flushed()
	{
		RecordingStream stream = new();
		Utf8Sink sink = new(stream);

		await sink.WriteAsync("hello".AsMemory(), Token);

		Assert.IsEmpty(stream.Writes);
		Assert.AreEqual(5, sink.BytesTotal, "the count includes what is held");

		await sink.FlushAsync(Token);

		CollectionAssert.AreEqual(new[] { 5 }, stream.Writes);

		await sink.FlushAsync(Token);

		CollectionAssert.AreEqual(new[] { 5 }, stream.Writes, "a flush with nothing to write writes nothing");
	}

	[TestMethod]
	public async Task A_buffer_that_is_full_is_written_in_one_call_and_what_is_left_at_the_end_in_another()
	{
		RecordingStream stream = new();
		Utf8Sink sink = new(stream);

		await sink.WriteAsync(new string('a', (2 * Utf8Sink.BufferSize) + 1000).AsMemory(), Token);
		await sink.CompleteAsync(Token);

		Assert.IsGreaterThanOrEqualTo(3, stream.Writes.Count);

		foreach (int size in stream.Writes)
			Assert.IsLessThanOrEqualTo(Utf8Sink.BufferSize, size);

		// A buffer is written before there is too little room left for a character, and not much before.
		foreach (int size in stream.Writes.Take(stream.Writes.Count - 1))
			Assert.IsGreaterThanOrEqualTo(Utf8Sink.BufferSize - 16, size);

		Assert.AreEqual((2 * Utf8Sink.BufferSize) + 1000, stream.Writes.Sum());
	}

	[TestMethod]
	public async Task Empty_text_writes_nothing()
	{
		RecordingStream stream = new();
		Utf8Sink sink = new(stream);

		await sink.WriteAsync(ReadOnlyMemory<char>.Empty, Token);
		await sink.CompleteAsync(Token);

		Assert.IsEmpty(stream.Writes);
		Assert.AreEqual(0, sink.BytesTotal);
	}

	[TestMethod]
	public async Task The_byte_order_mark_is_three_bytes_before_the_text_and_is_counted()
	{
		using MemoryStream stream = new();
		Utf8Sink sink = new(stream);

		sink.WriteByteOrderMark();
		await sink.WriteAsync("x".AsMemory(), Token);
		await sink.CompleteAsync(Token);

		CollectionAssert.AreEqual(new byte[] { 0xEF, 0xBB, 0xBF, (byte)'x' }, stream.ToArray());
		Assert.AreEqual(4, sink.BytesTotal);
	}

	[TestMethod]
	public async Task The_first_half_of_a_pair_at_the_end_of_the_text_is_written_as_the_replacement_character_and_is_counted()
	{
		using MemoryStream stream = new();
		Utf8Sink sink = new(stream);

		await sink.WriteAsync("a\uD83D".AsMemory(), Token);

		Assert.AreEqual(1, sink.BytesTotal, "the half is held back until it is known what follows");

		await sink.CompleteAsync(Token);

		CollectionAssert.AreEqual(new byte[] { (byte)'a', 0xEF, 0xBF, 0xBD }, stream.ToArray());
		Assert.AreEqual(4, sink.BytesTotal);
	}

	[TestMethod]
	public async Task The_replacement_for_a_half_that_ends_the_text_is_written_when_the_buffer_has_almost_no_room_left()
	{
		using MemoryStream stream = new();
		Utf8Sink sink = new(stream);
		string text = new string('a', Utf8Sink.BufferSize - 2) + "\uD83D";

		// The half is taken without a byte of its own, so the buffer is still two bytes from full when the text ends, and the three bytes of the replacement do not fit in them.
		await sink.WriteAsync(text.AsMemory(), Token);

		Assert.AreEqual(Utf8Sink.BufferSize - 2, sink.BytesTotal);

		await sink.CompleteAsync(Token);

		byte[] written = stream.ToArray();

		Assert.AreEqual(Utf8Sink.BufferSize + 1, written.Length);
		Assert.AreEqual(Utf8Sink.BufferSize + 1, sink.BytesTotal);
		CollectionAssert.AreEqual(new byte[] { 0xEF, 0xBF, 0xBD }, written[^3..]);
	}

	[TestMethod]
	public async Task A_stream_that_fails_fails_the_write_with_its_own_exception_and_a_canceled_token_cancels_it()
	{
		Utf8Sink failing = new(new ThrowingStream());

		await failing.WriteAsync("x".AsMemory(), Token);

		_ = await Assert.ThrowsExactlyAsync<IOException>(async () => await failing.FlushAsync(Token));

		using MemoryStream stream = new();
		using CancellationTokenSource canceled = new();
		Utf8Sink canceling = new(stream);

		await canceling.WriteAsync("x".AsMemory(), Token);
		await canceled.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await canceling.FlushAsync(canceled.Token));
	}

	private sealed class RecordingStream : Stream
	{
		public List<int> Writes { get; } = [];

		public override bool CanRead => false;

		public override bool CanSeek => false;

		public override bool CanWrite => true;

		public override long Length => throw new NotSupportedException();

		public override long Position
		{
			get => throw new NotSupportedException();
			set => throw new NotSupportedException();
		}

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
			=> Writes.Add(count);

		public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
		{
			Writes.Add(buffer.Length);

			return ValueTask.CompletedTask;
		}
	}

	private sealed class ThrowingStream : Stream
	{
		public override bool CanRead => false;

		public override bool CanSeek => false;

		public override bool CanWrite => true;

		public override long Length => throw new NotSupportedException();

		public override long Position
		{
			get => throw new NotSupportedException();
			set => throw new NotSupportedException();
		}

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
			=> throw new IOException("The disk is gone.");

		public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
			=> throw new IOException("The disk is gone.");
	}
}
