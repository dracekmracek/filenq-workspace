// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;

namespace FilenQ.Terminal.Bridge;

/// <summary>
/// The title that a program asks for (the escape sequences OSC 0 and OSC 2). A server chooses it, so it is text from a stranger that ends up in a tab and
/// in a window: it is shown, and used for nothing else (never as a command, a path or a file name).
/// </summary>
internal static class TerminalTitleText
{
	/// <summary>
	/// Makes a title that is safe to show: control characters, characters that set the direction of text (a title that reads differently from what it is),
	/// separators of lines and unpaired surrogates are dropped, the ends are trimmed, and what is longer than <see cref="BridgeLimits.MaxShownTitleChars"/>
	/// is cut and ends with an ellipsis.
	/// </summary>
	/// <returns>The title; <see langword="null"/> when nothing is left, which means that the title is the one the session has.</returns>
	public static string? Clean(string raw)
	{
		ArgumentNullException.ThrowIfNull(raw);

		StringBuilder kept = new(Math.Min(raw.Length, BridgeLimits.MaxTitleChars));

		for (int i = 0; i < raw.Length; i++)
		{
			char c = raw[i];

			if (char.IsHighSurrogate(c) && i + 1 < raw.Length && char.IsLowSurrogate(raw[i + 1]))
			{
				_ = kept.Append(c).Append(raw[i + 1]);
				i++;
			}
			else if (!char.IsSurrogate(c) && !TerminalText.IsControlOrDirection(c) && c is not ('\u2028' or '\u2029'))
			{
				_ = kept.Append(c);
			}
		}

		string title = kept.ToString().Trim();

		if (title.Length is 0)
			return null;

		if (title.Length <= BridgeLimits.MaxShownTitleChars)
			return title;

		// One character is left for the ellipsis, and a pair of surrogates is not cut in the middle.
		int length = BridgeLimits.MaxShownTitleChars - 1;

		if (char.IsHighSurrogate(title[length - 1]))
			length--;

		return title[..length].TrimEnd() + "\u2026";
	}
}
