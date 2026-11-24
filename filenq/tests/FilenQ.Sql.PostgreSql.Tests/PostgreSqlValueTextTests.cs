// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;

namespace FilenQ.Sql.PostgreSql.Tests;

/// <summary>
/// The text of one value as the stream of its bytes gives it: whole pieces of the size that was asked for, whatever the stream does with the bytes and wherever a character is cut, what is an error,
/// and what is let go of. The stream is a double that holds the rules of the driver's column stream: it returns what it has, at most what was asked for, and the end is a read of 0.
/// </summary>
[TestClass]
public sealed class PostgreSqlValueTextTests
{
	// Characters of one, two, three and four bytes; the last two are written with two units each in a string.
	private static readonly string[] s_alphabet = ["a", "Z", " ", "\u00e9", "\u017e", "\u20ac", "\u65e5", "\U0001F600", "\U0001F389"];

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	[TestMethod]
	public async Task A_value_that_is_shorter_than_the_buffer_is_one_piece_and_then_nothing()
	{
		PostgreSqlValueText text = new();
		ColumnBytes stream = new(Encoding.UTF8.GetBytes("hello"), perRead: 100);
		char[] buffer = new char[100];

		text.Start(stream);

		Assert.AreEqual(5, await text.ReadAsync(buffer, Token));
		Assert.AreEqual("hello", new string(buffer, 0, 5));
		Assert.IsTrue(stream.Disposed, "the stream is let go of as soon as its end was seen, so that the driver can go to the next column");
		Assert.AreEqual(0, await text.ReadAsync(buffer, Token));
		Assert.AreEqual(0, await text.ReadAsync(buffer, Token), "and the end stays the end");

		// The driver refuses to move on while a stream of a column is open, and a stream that is disposed after the driver moved on is a stream of another column.
		text.End();

		Assert.AreEqual(1, stream.Disposals, "a stream is disposed once, whether its end was read or the value was let go of afterwards");
	}

	[TestMethod]
	public async Task The_stream_is_asked_for_as_many_bytes_as_the_buffer_holds_and_not_for_a_few()
	{
		PostgreSqlValueText text = new();
		ColumnBytes stream = new(Encoding.UTF8.GetBytes(new string('x', 100_000)), perRead: 1_000_000);
		char[] buffer = new char[100];

		text.Start(stream);

		while (await text.ReadAsync(buffer, Token) > 0)
		{
		}

		Assert.AreEqual(PostgreSqlValueText.ByteBufferSize, stream.LargestRequest, "a request for a byte at a time would be a call of the driver for each character");
	}

	[TestMethod]
	public async Task A_value_of_no_characters_is_nothing_at_the_first_call()
	{
		PostgreSqlValueText text = new();
		ColumnBytes stream = new([], perRead: 100);

		text.Start(stream);

		Assert.AreEqual(0, await text.ReadAsync(new char[10], Token));
		Assert.IsTrue(stream.Disposed);
	}

	[TestMethod]
	public async Task A_long_value_is_cut_into_full_pieces_with_a_shorter_one_last_however_the_stream_cuts_the_bytes()
	{
		int[] sizes = [1, 7, 4_096, 8_192, 1_000_000];

		foreach (int perRead in sizes)
		{
			PostgreSqlValueText text = new();

			text.Start(new ColumnBytes(Encoding.UTF8.GetBytes(new string('x', 10_000)), perRead));

			char[] buffer = new char[4_096];

			Assert.AreEqual(4_096, await text.ReadAsync(buffer, Token), $"{perRead} bytes per read");
			Assert.AreEqual(4_096, await text.ReadAsync(buffer, Token));
			Assert.AreEqual(1_808, await text.ReadAsync(buffer, Token), "the rest is the last piece");
			Assert.AreEqual(0, await text.ReadAsync(buffer, Token));
		}
	}

	[TestMethod]
	public async Task A_value_that_fills_the_buffer_exactly_is_followed_by_a_piece_of_nothing()
	{
		PostgreSqlValueText text = new();

		text.Start(new ColumnBytes(Encoding.UTF8.GetBytes(new string('x', 4_096)), perRead: 8_192));

		char[] buffer = new char[4_096];

		Assert.AreEqual(4_096, await text.ReadAsync(buffer, Token), "a writer cannot tell from this that the value is over");
		Assert.AreEqual(0, await text.ReadAsync(buffer, Token), "so the next call says it");
	}

	[TestMethod]
	public async Task Every_character_is_whole_wherever_the_stream_cuts_the_bytes_and_the_buffer_cuts_the_text()
	{
		StringBuilder builder = new();
		Random random = new(20260124);

		while (builder.Length < 6_000)
			_ = builder.Append(s_alphabet[random.Next(s_alphabet.Length)]);

		string expected = builder.ToString();
		byte[] bytes = Encoding.UTF8.GetBytes(expected);

		// The sizes of what the stream returns cut a character of each length at each place, and one is far more than the buffers of the reader.
		int[] perReads = [1, 2, 3, 4, 5, 7, 8_191, 8_192, 8_193, 1_000_000];

		// Buffers of one and of two units cut a pair of units in two; the others do not hold a whole number of the characters of four bytes.
		int[] bufferSizes = [1, 2, 3, 5, 4_096];

		foreach (int perRead in perReads)
		{
			foreach (int size in bufferSizes)
			{
				PostgreSqlValueText text = new();
				StringBuilder read = new();
				char[] buffer = new char[size];
				int count;
				int pieces = 0;

				text.Start(new ColumnBytes(bytes, perRead));

				while ((count = await text.ReadAsync(buffer, Token)) > 0)
				{
					if (read.Length + count < expected.Length)
						Assert.AreEqual(size, count, $"a piece that is not the last is full ({perRead} bytes per read, buffers of {size})");

					_ = read.Append(buffer, 0, count);
					pieces++;
				}

				Assert.AreEqual(expected, read.ToString(), $"{perRead} bytes per read, buffers of {size}");
				Assert.AreEqual((expected.Length + size - 1) / size, pieces, $"{perRead} bytes per read, buffers of {size}");
			}
		}
	}

	[TestMethod]
	public async Task A_character_of_four_bytes_that_one_read_ends_in_the_middle_of_and_a_full_read_after_it_make_more_characters_than_bytes_and_still_fit()
	{
		// The first read ends after three bytes of the character, and the second brings its last byte and a full buffer of one-byte characters: one character more than there are bytes in it.
		string expected = new string('a', PostgreSqlValueText.ByteBufferSize - 3) + "\U0001F600" + new string('b', PostgreSqlValueText.ByteBufferSize);
		byte[] bytes = Encoding.UTF8.GetBytes(expected);

		Assert.AreEqual(PostgreSqlValueText.ByteBufferSize - 3 + 4 + PostgreSqlValueText.ByteBufferSize, bytes.Length);

		PostgreSqlValueText text = new();
		StringBuilder read = new();
		char[] buffer = new char[4_096];
		int count;

		text.Start(new ColumnBytes(bytes, perRead: PostgreSqlValueText.ByteBufferSize));

		while ((count = await text.ReadAsync(buffer, Token)) > 0)
			_ = read.Append(buffer, 0, count);

		Assert.AreEqual(expected, read.ToString());
	}

	[TestMethod]
	public async Task A_stream_that_answers_on_another_thread_gives_the_same_text()
	{
		string expected = string.Concat(Enumerable.Repeat("ab\u20ac\U0001F600 ", 3_000));
		PostgreSqlValueText text = new();
		ColumnBytes stream = new(Encoding.UTF8.GetBytes(expected), perRead: 1_000, yields: true);
		StringBuilder read = new();
		char[] buffer = new char[777];
		int count;

		text.Start(stream);

		while ((count = await text.ReadAsync(buffer, Token)) > 0)
			_ = read.Append(buffer, 0, count);

		Assert.AreEqual(expected, read.ToString());
		Assert.IsTrue(stream.Disposed);
	}

	[TestMethod]
	[DataRow("ff", DisplayName = "a byte that is in no sequence")]
	[DataRow("c3", DisplayName = "the first byte of a sequence, with nothing after it")]
	[DataRow("e282", DisplayName = "a character of three bytes that is cut off after two")]
	[DataRow("f09f98", DisplayName = "a character of four bytes that is cut off after three")]
	[DataRow("c080", DisplayName = "a character written in more bytes than it needs")]
	[DataRow("eda080", DisplayName = "half of a pair of units written as a character of its own")]
	[DataRow("61ff62", DisplayName = "a good byte on each side of a bad one")]
	public async Task Bytes_that_are_not_utf8_are_an_error_and_not_a_replacement_character(string hex)
	{
		int[] perReads = [1, 100];

		foreach (int perRead in perReads)
		{
			PostgreSqlValueText text = new();
			ColumnBytes stream = new(Convert.FromHexString(hex), perRead);

			text.Start(stream);

			_ = await Assert.ThrowsExactlyAsync<DecoderFallbackException>(async () =>
			{
				char[] buffer = new char[100];

				while (await text.ReadAsync(buffer, Token) > 0)
				{
				}
			});
		}
	}

	[TestMethod]
	public async Task A_character_that_is_cut_off_at_the_end_is_an_error_only_when_the_end_is_reached()
	{
		PostgreSqlValueText text = new();

		// Two characters of one byte and the first two bytes of a character of three. A buffer of two takes the good characters, and the cut one is found when the stream says it is over.
		text.Start(new ColumnBytes([(byte)'a', (byte)'b', 0xE2, 0x82], perRead: 100));

		char[] buffer = new char[2];

		Assert.AreEqual(2, await text.ReadAsync(buffer, Token));
		Assert.AreEqual("ab", new string(buffer));

		_ = await Assert.ThrowsExactlyAsync<DecoderFallbackException>(async () => await text.ReadAsync(buffer, Token));
	}

	[TestMethod]
	public async Task An_empty_buffer_is_refused_because_nothing_read_would_look_like_the_end()
	{
		PostgreSqlValueText text = new();

		text.Start(new ColumnBytes(Encoding.UTF8.GetBytes("a"), perRead: 1));

		ArgumentException refused = await Assert.ThrowsExactlyAsync<ArgumentException>(async () => await text.ReadAsync(Memory<char>.Empty, Token));

		Assert.AreEqual("buffer", refused.ParamName);
		Assert.AreEqual(1, await text.ReadAsync(new char[5], Token), "and the value is still there");
	}

	[TestMethod]
	public async Task A_value_that_was_not_started_cannot_be_read()
	{
		PostgreSqlValueText text = new();

		_ = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await text.ReadAsync(new char[5], Token));
	}

	[TestMethod]
	public void A_stream_that_is_missing_is_refused()
		=> Assert.ThrowsExactly<ArgumentNullException>(() => new PostgreSqlValueText().Start(null!));

	[TestMethod]
	public async Task The_stream_of_a_value_is_disposed_when_another_is_started_and_when_the_value_is_let_go()
	{
		PostgreSqlValueText text = new();
		ColumnBytes first = new(Encoding.UTF8.GetBytes(new string('a', 100)), perRead: 100);
		ColumnBytes second = new(Encoding.UTF8.GetBytes(new string('b', 100)), perRead: 100);
		char[] buffer = new char[10];

		text.Start(first);

		// The stream gave all of the value at once, so ninety characters are decoded and not yet given: starting another value must not give them.
		Assert.AreEqual(10, await text.ReadAsync(buffer, Token));
		Assert.IsFalse(first.Disposed, "the value is not over");

		text.Start(second);

		Assert.AreEqual(1, first.Disposals, "starting another value lets go of the one that was not read to its end");
		Assert.AreEqual(10, await text.ReadAsync(buffer, Token));
		Assert.AreEqual("bbbbbbbbbb", new string(buffer));
		Assert.IsFalse(second.Disposed);

		text.End();

		Assert.AreEqual(1, second.Disposals);
		Assert.AreEqual(0, await text.ReadAsync(buffer, Token), "what was not read is gone, the ninety characters that were decoded too");

		text.End();

		Assert.AreEqual(1, second.Disposals, "letting go twice disposes once");
		Assert.AreEqual(1, first.Disposals);
	}

	[TestMethod]
	public async Task A_value_that_is_started_again_is_read_from_its_own_first_byte_with_no_state_of_the_one_before()
	{
		PostgreSqlValueText text = new();

		// The first value stops in the middle of a character of three bytes; the next must not take its bytes for the start of its own first character.
		text.Start(new ColumnBytes([(byte)'a', 0xE2, 0x82], perRead: 3));

		char[] buffer = new char[1];

		Assert.AreEqual(1, await text.ReadAsync(buffer, Token));
		Assert.AreEqual('a', buffer[0]);

		text.Start(new ColumnBytes(Encoding.UTF8.GetBytes("\u20ac!"), perRead: 3));

		char[] both = new char[10];

		Assert.AreEqual(2, await text.ReadAsync(both, Token));
		Assert.AreEqual("\u20ac!", new string(both, 0, 2));
	}

	[TestMethod]
	public async Task A_failure_of_the_stream_is_the_failure_of_the_read_and_the_token_goes_to_the_stream()
	{
		PostgreSqlValueText text = new();

		text.Start(new ColumnBytes(Encoding.UTF8.GetBytes(new string('a', 100)), perRead: 10, failAfter: 30));

		char[] buffer = new char[10];

		Assert.AreEqual(10, await text.ReadAsync(buffer, Token));
		Assert.AreEqual(10, await text.ReadAsync(buffer, Token));
		Assert.AreEqual(10, await text.ReadAsync(buffer, Token));
		_ = await Assert.ThrowsExactlyAsync<IOException>(async () => await text.ReadAsync(buffer, Token));

		using CancellationTokenSource canceled = new();

		text.Start(new ColumnBytes(Encoding.UTF8.GetBytes(new string('a', 100)), perRead: 10));

		Assert.AreEqual(10, await text.ReadAsync(buffer, canceled.Token));

		await canceled.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await text.ReadAsync(buffer, canceled.Token));
	}

	[TestMethod]
	public async Task A_value_of_a_hundred_megabytes_is_read_in_the_memory_of_its_buffers()
	{
		const long Length = 100L * 1024 * 1024;
		PostgreSqlValueText text = new();
		char[] buffer = new char[4_096];

		// Everything the reader needs is made before the measurement; what is allocated after is what reading costs.
		text.Start(new EndlessBytes((byte)'x', 1));
		_ = await text.ReadAsync(buffer, Token);

		EndlessBytes stream = new((byte)'y', Length);
		long characters = 0;
		long before = GC.GetAllocatedBytesForCurrentThread();
		int count;

		text.Start(stream);

		while ((count = await text.ReadAsync(buffer, Token)) > 0)
			characters += count;

		long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

		Assert.AreEqual(Length, characters);
		Assert.IsLessThan(64L * 1024, allocated, $"{allocated:N0} bytes were allocated for {Length:N0} characters");
	}

	[TestMethod]
	public async Task Many_short_values_are_read_without_handing_any_work_to_the_thread_pool()
	{
		PostgreSqlValueText text = new();
		byte[] value = Encoding.UTF8.GetBytes("a value of a few characters");
		char[] buffer = new char[4_096];
		long before = ThreadPool.CompletedWorkItemCount;

		for (int i = 0; i < 100_000; i++)
		{
			text.Start(new ColumnBytes(value, perRead: 1_000));

			Assert.AreEqual(value.Length, await text.ReadAsync(buffer, Token));
			Assert.AreEqual(0, await text.ReadAsync(buffer, Token));
		}

		long items = ThreadPool.CompletedWorkItemCount - before;

		// A text reader read with ReadBlockAsync, as the driver's own reader of a buffered value was, queues two for every value: two hundred thousand here.
		Assert.IsLessThan(1_000L, items, $"{items:N0} work items for 100,000 values");
	}

	/// <summary>The bytes of a value as the stream of a column gives them: at most what is asked for and at most <c>perRead</c> of them, and then 0.</summary>
	private sealed class ColumnBytes(byte[] bytes, int perRead, bool yields = false, int failAfter = -1) : Stream
	{
		private int _position;

		public int Disposals { get; private set; }

		public int LargestRequest { get; private set; }

		public bool Disposed => Disposals > 0;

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
			cancellationToken.ThrowIfCancellationRequested();

			LargestRequest = Math.Max(LargestRequest, buffer.Length);

			if (failAfter >= 0 && _position >= failAfter)
				throw new IOException("The connection ended.");

			if (yields)
				await Task.Yield();

			int count = Math.Min(Math.Min(perRead, buffer.Length), bytes.Length - _position);

			bytes.AsMemory(_position, count).CopyTo(buffer);
			_position += count;

			return count;
		}

		public override int Read(byte[] buffer, int offset, int count)
			=> throw new NotSupportedException("The reader asks for the bytes asynchronously.");

		public override void Flush()
		{
		}

		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

		public override void SetLength(long value) => throw new NotSupportedException();

		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

		protected override void Dispose(bool disposing)
		{
			Disposals++;
			base.Dispose(disposing);
		}
	}

	/// <summary>A given number of one byte that holds nothing in memory, for a value that is larger than a test may keep.</summary>
	private sealed class EndlessBytes(byte value, long length) : Stream
	{
		private readonly long _length = length;
		private long _left = length;

		public override bool CanRead => true;

		public override bool CanSeek => false;

		public override bool CanWrite => false;

		public override long Length => _length;

		public override long Position
		{
			get => _length - _left;
			set => throw new NotSupportedException();
		}

		public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
		{
			int count = (int)Math.Min(buffer.Length, _left);

			buffer.Span[..count].Fill(value);
			_left -= count;

			return ValueTask.FromResult(count);
		}

		public override int Read(byte[] buffer, int offset, int count)
			=> throw new NotSupportedException("The reader asks for the bytes asynchronously.");

		public override void Flush()
		{
		}

		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

		public override void SetLength(long value) => throw new NotSupportedException();

		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	}
}
