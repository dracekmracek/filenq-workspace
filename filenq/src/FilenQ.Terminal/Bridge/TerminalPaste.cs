// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;

namespace FilenQ.Terminal.Bridge;

/// <summary>What is done with a pasted text before it goes to a program: cleaned, and marked as a paste when the program wants that.</summary>
internal static class TerminalPaste
{
	/// <summary>What a program that has asked for bracketed paste is sent before a paste.</summary>
	public const string BracketStart = "\u001b[200~";

	/// <summary>What it is sent after a paste.</summary>
	public const string BracketEnd = "\u001b[201~";

	/// <summary>
	/// Makes a text safe to type into a terminal: every line break becomes the carriage return that the Enter key sends, and everything that a terminal would
	/// act on is dropped (the characters below the space except the tab, the delete character, the controls of the 8-bit range, which a terminal may read as
	/// the start of a sequence, and the controls of the direction of text, which make a text read differently from what it is). In particular no escape
	/// character survives, so a pasted text cannot end a bracketed paste early and type what follows as commands.
	/// </summary>
	public static string Clean(string text)
	{
		ArgumentNullException.ThrowIfNull(text);

		StringBuilder cleaned = new(text.Length);

		for (int i = 0; i < text.Length; i++)
		{
			char c = text[i];

			if (c is '\r')
			{
				// A carriage return and a line feed are one line break.
				if (i + 1 < text.Length && text[i + 1] is '\n')
					i++;

				_ = cleaned.Append('\r');
			}
			else if (c is '\n')
			{
				_ = cleaned.Append('\r');
			}
			else if (c is '\t' || !TerminalText.IsControlOrDirection(c))
			{
				_ = cleaned.Append(c);
			}
		}

		return cleaned.ToString();
	}

	/// <summary>The number of line breaks in a cleaned text.</summary>
	public static int CountLineBreaks(string cleaned)
	{
		ArgumentNullException.ThrowIfNull(cleaned);

		return cleaned.AsSpan().Count('\r');
	}

	/// <summary>The bytes that go to the program: the text as UTF-8, between the markers of a bracketed paste when the program asked for one.</summary>
	public static byte[] ToBytes(string cleaned, bool bracketed)
	{
		ArgumentNullException.ThrowIfNull(cleaned);

		int body = Encoding.UTF8.GetByteCount(cleaned);

		if (!bracketed)
		{
			byte[] plain = new byte[body];

			_ = Encoding.UTF8.GetBytes(cleaned, plain);

			return plain;
		}

		int start = BracketStart.Length;
		int end = BracketEnd.Length;
		byte[] bytes = new byte[start + body + end];

		_ = Encoding.UTF8.GetBytes(BracketStart, bytes);
		_ = Encoding.UTF8.GetBytes(cleaned, bytes.AsSpan(start));
		_ = Encoding.UTF8.GetBytes(BracketEnd, bytes.AsSpan(start + body));

		return bytes;
	}
}
