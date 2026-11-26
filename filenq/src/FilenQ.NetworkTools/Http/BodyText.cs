// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

namespace FilenQ.NetworkTools.Http;

/// <summary>
/// Turns what was read of a body into something that can be shown. A body is what a server chose: if it is UTF-8 text it is shown, with line breaks and tabs kept and every other control
/// character (an escape sequence that would move a terminal's cursor, a character that reverses the direction of the text) replaced by <c>?</c>; if it is anything else only the first bytes are
/// shown, as hexadecimal.
/// </summary>
internal static class BodyText
{
	private static readonly byte[] ByteOrderMark = [0xEF, 0xBB, 0xBF];

	/// <summary>
	/// Reads <paramref name="bytes"/> as UTF-8. False when it is not text: a byte sequence that UTF-8 does not allow, or a NUL.
	/// </summary>
	/// <param name="bytes">What was read.</param>
	/// <param name="mayBeCut">True when the end of the body was not reached, so that half of a character at the end is the cut and not an error.</param>
	/// <param name="text">The text, made safe to show.</param>
	public static bool TryDecode(ReadOnlySpan<byte> bytes, bool mayBeCut, [NotNullWhen(true)] out string? text)
	{
		text = null;

		ReadOnlySpan<byte> rest = bytes.StartsWith(ByteOrderMark) ? bytes[ByteOrderMark.Length..] : bytes;
		StringBuilder builder = new(rest.Length);

		while (!rest.IsEmpty)
		{
			OperationStatus status = Rune.DecodeFromUtf8(rest, out Rune rune, out int consumed);

			if (status is OperationStatus.NeedMoreData && mayBeCut)
				break;

			if (status is not OperationStatus.Done || rune.Value is 0)
				return false;

			rest = rest[consumed..];

			if (rune.Value is '\r' && !rest.IsEmpty && rest[0] is (byte)'\n')
				continue;

			_ = IsShown(rune) ? builder.Append(rune.ToString()) : builder.Append('?');
		}

		text = builder.ToString();

		return true;
	}

	/// <summary>The first <paramref name="count"/> bytes (or fewer) as pairs of hexadecimal digits separated by spaces.</summary>
	public static string Hex(ReadOnlySpan<byte> bytes, int count)
	{
		ReadOnlySpan<byte> shown = bytes[..Math.Min(bytes.Length, count)];
		StringBuilder builder = new(shown.Length * 3);

		foreach (byte b in shown)
		{
			if (builder.Length > 0)
				_ = builder.Append(' ');

			_ = builder.Append(b.ToString("x2", CultureInfo.InvariantCulture));
		}

		return builder.ToString();
	}

	private static bool IsShown(Rune rune)
		=> rune.Value is '\n' or '\t' || !ToolText.IsUnsafe(rune);
}
