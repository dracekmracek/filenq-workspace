// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers;
using System.Globalization;
using System.Text;

namespace FilenQ.NetworkTools;

/// <summary>
/// Makes what a server says fit to be shown and kept. A server chooses every byte of its greeting, of the names in its certificate and of the words of its errors, and a line
/// break, an escape sequence or a character that reverses the direction of the text could make a window or a file say something else than it does. Such characters (and half of a
/// character) become <c>?</c>, and text that is too long is cut and ends in an ellipsis.
/// </summary>
internal static class ToolText
{
	private const char Ellipsis = '\u2026';

	/// <summary>The text with every unsafe character replaced, at most <paramref name="maxLength"/> characters long.</summary>
	public static string Sanitize(string? text, int maxLength)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(maxLength, 2);

		if (string.IsNullOrEmpty(text))
			return string.Empty;

		StringBuilder builder = new(Math.Min(text.Length, maxLength));
		ReadOnlySpan<char> rest = text.AsSpan();

		while (!rest.IsEmpty)
		{
			bool usable = Rune.DecodeFromUtf16(rest, out Rune rune, out int consumed) is OperationStatus.Done && !IsUnsafe(rune);

			_ = usable ? builder.Append(rest[..consumed]) : builder.Append('?');
			rest = rest[consumed..];
		}

		if (builder.Length <= maxLength)
			return builder.ToString();

		// A cut must not split a pair of surrogates, which would leave half of a character.
		int length = maxLength - 1;

		if (char.IsHighSurrogate(builder[length - 1]))
			length--;

		builder.Length = length;

		return builder.Append(Ellipsis).ToString();
	}

	/// <summary>
	/// The lines of what a server sent, read as UTF-8 (a byte that is not text shows as the replacement character): at most <paramref name="maxLines"/> lines, each cut to <paramref name="maxLineLength"/>.
	/// A line ends at a line feed, a carriage return, or both; empty lines are not kept.
	/// </summary>
	public static IReadOnlyList<string> SanitizeLines(ReadOnlySpan<byte> bytes, int maxLines, int maxLineLength)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(maxLines, 1);

		List<string> lines = [];
		string text = Encoding.UTF8.GetString(bytes);
		int start = 0;

		for (int i = 0; i <= text.Length && lines.Count < maxLines; i++)
		{
			if (i < text.Length && text[i] is not ('\n' or '\r'))
				continue;

			if (i > start)
				lines.Add(Sanitize(text[start..i], maxLineLength));

			start = i + 1;
		}

		return lines;
	}

	internal static bool IsUnsafe(Rune rune)
		=> Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
			or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned;
}
