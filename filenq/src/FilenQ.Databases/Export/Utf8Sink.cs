// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;

namespace FilenQ.Databases.Export;

/// <summary>
/// Encodes text as UTF-8 into a buffer of a fixed size and writes the buffer to a stream when it is full, so that what is held in memory does not depend on how much is written. The encoder keeps
/// its state between calls, so a character that is split between two calls (a surrogate pair that two chunks of a long value share) is written as the one character it is. Text that cannot be
/// encoded (a lone surrogate) is written as the replacement character, and never throws.
/// </summary>
internal sealed class Utf8Sink
{
	/// <summary>The size of the buffer; the bytes of a few characters must always fit in what is free, so it is never small.</summary>
	internal const int BufferSize = 64 * 1024;

	// The most bytes that one call of the encoder can add for one character, with a pending high surrogate before it.
	private const int LeastFreeBytes = 16;

	private static readonly byte[] s_byteOrderMark = [0xEF, 0xBB, 0xBF];

	private readonly Stream _stream;
	private readonly Encoder _encoder = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetEncoder();
	private readonly byte[] _buffer = new byte[BufferSize];
	private int _filled;

	public Utf8Sink(Stream stream)
	{
		ArgumentNullException.ThrowIfNull(stream);

		_stream = stream;
	}

	/// <summary>The bytes of everything written so far, those still in the buffer included.</summary>
	public long BytesTotal { get; private set; }

	/// <summary>Writes the byte order mark of UTF-8; only at the start of a file.</summary>
	public void WriteByteOrderMark()
	{
		s_byteOrderMark.CopyTo(_buffer, _filled);
		_filled += s_byteOrderMark.Length;
		BytesTotal += s_byteOrderMark.Length;
	}

	/// <summary>Writes text; the buffer goes to the stream whenever it is full.</summary>
	public async ValueTask WriteAsync(ReadOnlyMemory<char> text, CancellationToken cancellationToken)
	{
		while (!text.IsEmpty)
		{
			if (_buffer.Length - _filled < LeastFreeBytes)
				await FlushAsync(cancellationToken).ConfigureAwait(false);

			_encoder.Convert(text.Span, _buffer.AsSpan(_filled), flush: false, out int charsUsed, out int bytesUsed, out _);

			_filled += bytesUsed;
			BytesTotal += bytesUsed;
			text = text[charsUsed..];
		}
	}

	/// <summary>Writes what the buffer holds to the stream.</summary>
	public async ValueTask FlushAsync(CancellationToken cancellationToken)
	{
		if (_filled is 0)
			return;

		int count = _filled;
		_filled = 0;

		await _stream.WriteAsync(_buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
	}

	/// <summary>Ends the text, which writes the replacement character for a surrogate that is left without its pair, and writes the buffer to the stream.</summary>
	public async ValueTask CompleteAsync(CancellationToken cancellationToken)
	{
		if (_buffer.Length - _filled < LeastFreeBytes)
			await FlushAsync(cancellationToken).ConfigureAwait(false);

		_encoder.Convert([], _buffer.AsSpan(_filled), flush: true, out _, out int bytesUsed, out _);

		_filled += bytesUsed;
		BytesTotal += bytesUsed;

		await FlushAsync(cancellationToken).ConfigureAwait(false);
	}
}
