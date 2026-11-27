// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Text;

namespace FilenQ.Connections.Ssh;

/// <summary>
/// Makes the text that an SSH server sends with its questions fit to show. The server is not trusted with what appears on the screen of the person: a line of text can hold control characters
/// (escape sequences that a terminal acts on), characters that reverse the direction of what follows (so that a question reads differently than it was sent), characters that are
/// not shown at all, or a size that pushes the real question out of view.
/// </summary>
internal static class KeyboardInteractiveText
{
	/// <summary>What replaces the end of a text that was too long.</summary>
	internal const char Ellipsis = '\u2026';

	/// <summary>
	/// The text without control characters, formatting characters (the ones that reverse the direction of text and the invisible ones), private-use and unassigned code points; line breaks
	/// of every kind become <c>\n</c>, a tab becomes a space, and a text longer than <paramref name="maxLength"/> UTF-16 code units ends with <see cref="Ellipsis"/> and is not longer than that.
	/// A character that is not valid UTF-16 (half of a surrogate pair) becomes U+FFFD.
	/// </summary>
	internal static string Clean(string? text, int maxLength)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(maxLength, 2);

		if (string.IsNullOrEmpty(text))
			return string.Empty;

		StringBuilder builder = new(Math.Min(text.Length, maxLength));
		bool afterCarriageReturn = false;
		bool truncated = false;

		foreach (Rune rune in text.EnumerateRunes())
		{
			bool wasCarriageReturn = afterCarriageReturn;
			afterCarriageReturn = false;

			Rune? mapped;

			if (rune.Value is '\r')
			{
				afterCarriageReturn = true;
				mapped = new Rune('\n');
			}
			else if (rune.Value is '\n')
			{
				// The second half of CR LF: the line break was written already.
				mapped = wasCarriageReturn ? null : new Rune('\n');
			}
			else
			{
				mapped = Map(rune);
			}

			if (mapped is not { } keep)
				continue;

			if (builder.Length + keep.Utf16SequenceLength > maxLength)
			{
				truncated = true;
				break;
			}

			builder.Append(keep.ToString());
		}

		if (!truncated)
			return builder.ToString();

		// Room for the ellipsis, without cutting a surrogate pair in two.
		while (builder.Length > maxLength - 1)
			builder.Length -= builder.Length > 1 && char.IsLowSurrogate(builder[^1]) ? 2 : 1;

		return builder.Append(Ellipsis).ToString();
	}

	private static Rune? Map(Rune rune)
	{
		if (rune.Value is '\t')
			return new Rune(' ');

		return Rune.GetUnicodeCategory(rune) switch
		{
			UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator => new Rune('\n'),
			UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned or UnicodeCategory.Surrogate => null,
			_ => rune,
		};
	}
}
