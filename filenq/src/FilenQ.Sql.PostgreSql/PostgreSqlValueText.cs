// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;

namespace FilenQ.Sql.PostgreSql;

/// <summary>
/// The text of one value, decoded from the stream of its bytes (UTF-8, as the server writes it) into buffers of the size the caller chooses. It holds a few kilobytes whatever the size of the value
/// and it answers on the thread that asks for as long as the stream does. It is not a <see cref="TextReader"/> on purpose: the driver's reader for a value that is already in its buffer does not
/// override <c>ReadBlockAsync</c>, the call that fills a buffer, so the base class runs each such read on the thread pool (twice for every value: one that returns characters and one that returns none), and it makes a string of every value first.
/// </summary>
/// <remarks>Invalid UTF-8 is an error and not the replacement character, as it is in the driver's own readers: a value is never changed on its way to a file. PostgreSQL itself does not send it to a client of UTF-8.</remarks>
internal sealed class PostgreSqlValueText
{
	/// <summary>The size of the buffer the bytes of the stream are read into.</summary>
	internal const int ByteBufferSize = 8 * 1024;

	// A byte makes at most one character, except the byte that finishes a character of four bytes (which the call before may have left half done), and that one makes two. A little room is left on top.
	private const int CharBufferSize = ByteBufferSize + 4;

	private static readonly UTF8Encoding s_strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

	private readonly byte[] _bytes = new byte[ByteBufferSize];
	private readonly char[] _chars = new char[CharBufferSize];
	private readonly Decoder _decoder = s_strict.GetDecoder();
	private Stream? _stream;
	private int _next;
	private int _decoded;
	private bool _ended;

	/// <summary>Begins the text of a value; the one that was being read is let go, and its stream disposed.</summary>
	public void Start(Stream stream)
	{
		ArgumentNullException.ThrowIfNull(stream);

		End();

		_stream = stream;
		_decoder.Reset();
		_ended = false;
	}

	/// <summary>
	/// Fills the buffer with the next characters of the value. The buffer is full unless the value ended in it, so a count below its length is the last piece, and 0 says there is nothing more.
	/// When the value is over its stream is disposed, so that the driver can go on to the next column.
	/// </summary>
	/// <exception cref="ArgumentException">The buffer is empty, so that a count of 0 could not tell the end from no room.</exception>
	/// <exception cref="InvalidOperationException">No value was started.</exception>
	/// <exception cref="DecoderFallbackException">The bytes are not valid UTF-8.</exception>
	public async ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken)
	{
		if (buffer.IsEmpty)
			throw new ArgumentException("A piece of text needs room for at least one character.", nameof(buffer));

		if (_stream is null && !_ended)
			throw new InvalidOperationException("No value is being read.");

		int filled = 0;

		while (filled < buffer.Length)
		{
			if (_next < _decoded)
			{
				int count = Math.Min(_decoded - _next, buffer.Length - filled);

				_chars.AsSpan(_next, count).CopyTo(buffer.Span[filled..]);
				_next += count;
				filled += count;

				continue;
			}

			if (_ended)
				break;

			await DecodeNextAsync(cancellationToken).ConfigureAwait(false);
		}

		return filled;
	}

	/// <summary>Lets go of the value that is being read, which disposes its stream; what was not read of it is gone.</summary>
	public void End()
	{
		Stream? stream = _stream;

		_stream = null;
		_ended = true;
		_decoded = 0;

		stream?.Dispose();
	}

	private async ValueTask DecodeNextAsync(CancellationToken cancellationToken)
	{
		Stream stream = _stream!;
		int read = await stream.ReadAsync(_bytes.AsMemory(), cancellationToken).ConfigureAwait(false);

		_next = 0;

		if (read is 0)
		{
			// The end of the value: a character that is cut off is an error here and not before.
			_decoded = _decoder.GetChars([], _chars, flush: true);
			_ended = true;
			_stream = null;

			await stream.DisposeAsync().ConfigureAwait(false);

			return;
		}

		_decoded = _decoder.GetChars(_bytes.AsSpan(0, read), _chars, flush: false);
	}
}
