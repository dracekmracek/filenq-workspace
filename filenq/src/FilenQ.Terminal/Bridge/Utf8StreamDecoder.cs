// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;

namespace FilenQ.Terminal.Bridge;

/// <summary>
/// Turns the bytes of a program's output into text, across reads: a character of two to four bytes that is split between two reads is held until its
/// rest has come, and bytes that are no UTF-8 become U+FFFD one by one, so that the page never gets half a character or an unpaired surrogate (which the
/// JSON of the bridge could not carry).
/// </summary>
internal sealed class Utf8StreamDecoder
{
	private readonly Decoder _decoder = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false).GetDecoder();

	/// <summary>The most characters that <see cref="Decode"/> can produce from this many bytes, whatever was held back by the read before.</summary>
	public static int MaxChars(int byteCount)
		=> Encoding.UTF8.GetMaxCharCount(byteCount) + 4;

	/// <summary>Decodes a read. What ends in the middle of a character is kept for the next call, so the result can be shorter than the input, or empty.</summary>
	/// <param name="bytes">What was read.</param>
	/// <param name="chars">Room for at least <see cref="MaxChars"/> characters.</param>
	/// <returns>How many characters were written.</returns>
	public int Decode(ReadOnlySpan<byte> bytes, Span<char> chars)
		=> _decoder.GetChars(bytes, chars, flush: false);

	/// <summary>The output has ended: a character that was cut off at the end becomes U+FFFD, and the decoder starts from nothing.</summary>
	/// <param name="chars">Room for at least <see cref="MaxChars"/> of 0 bytes, which is 5.</param>
	public int Finish(Span<char> chars)
		=> _decoder.GetChars(ReadOnlySpan<byte>.Empty, chars, flush: true);
}
