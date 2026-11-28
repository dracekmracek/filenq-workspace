// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Text;
using FilenQ.Workspace.Storage;

namespace FilenQ.Workspace.Controller;

/// <summary>
/// Makes the names that the program gives to a workspace (the name of a host, a word of the window) into names that the file accepts, and keeps the names of one person's workspaces apart.
/// What a person types is checked by the file, which refuses it; what the program takes from somewhere else is repaired here, so that the program never fails on a host that has an odd name.
/// </summary>
public static class WorkspaceNames
{
	/// <summary>The name of last resort, for a caller whose own word is not usable either. The window passes its own word, which is in its language.</summary>
	internal const string LastResort = "Workspace";

	/// <summary>
	/// A name that <see cref="WorkspaceDocument.FindProblem"/> accepts, made from <paramref name="text"/>: a control character becomes a space, half of a surrogate pair becomes U+FFFD (the file would
	/// otherwise save another character without a word), the ends are trimmed and the text is cut to <see cref="WorkspaceLimits.MaxNameLength"/> without cutting a character in two.
	/// </summary>
	/// <param name="text">The text, or null.</param>
	/// <param name="fallback">What the name is when nothing usable is left of <paramref name="text"/>; it is cleaned the same way.</param>
	public static string Clean(string? text, string? fallback)
	{
		if (TryClean(text, out string name))
			return name;

		return TryClean(fallback, out name) ? name : LastResort;
	}

	/// <summary>Makes a name as <see cref="Clean"/> does, and says false, with the empty text, when nothing usable is left of <paramref name="text"/> (no text, or only white space and control characters).</summary>
	public static bool TryClean(string? text, out string name)
	{
		name = Repair(text);

		return name.Length > 0;
	}

	/// <summary>
	/// <paramref name="name"/> when no name in <paramref name="taken"/> is the same (letters of different case are the same), else the name followed by a space and the first number from 2 that
	/// makes it a name that is not taken. The result is never longer than a name may be: a long name is cut to make room for the number.
	/// </summary>
	/// <param name="name">A name that the file accepts (see <see cref="Clean"/>).</param>
	/// <param name="taken">The names that exist. A null entry is ignored.</param>
	public static string MakeUnique(string name, IEnumerable<string?> taken)
	{
		ArgumentNullException.ThrowIfNull(name);
		ArgumentNullException.ThrowIfNull(taken);

		HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);

		foreach (string? other in taken)
		{
			if (other is not null)
				_ = names.Add(other);
		}

		if (!names.Contains(name))
			return name;

		// Every candidate differs from the others in its number, which is the last word, so no two are the same and there are more candidates than names: one is free.
		for (int number = 2; ; number++)
		{
			string suffix = " " + number.ToString(CultureInfo.InvariantCulture);
			string candidate = Cut(name, WorkspaceLimits.MaxNameLength - suffix.Length).TrimEnd() + suffix;

			if (!names.Contains(candidate))
				return candidate;
		}
	}

	private static string Repair(string? text)
	{
		if (string.IsNullOrEmpty(text))
			return string.Empty;

		StringBuilder repaired = new(Math.Min(text.Length, WorkspaceLimits.MaxNameLength + 2));

		for (int index = 0; index < text.Length && repaired.Length <= WorkspaceLimits.MaxNameLength; index++)
		{
			char character = text[index];

			if (char.IsHighSurrogate(character) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
			{
				_ = repaired.Append(character).Append(text[++index]);
			}
			else if (char.IsSurrogate(character))
			{
				_ = repaired.Append('\uFFFD');
			}
			else if (repaired.Length > 0 || !(char.IsWhiteSpace(character) || char.IsControl(character)))
			{
				// White space and controls at the start are left out, so that they do not use up the room that the name has.
				_ = repaired.Append(char.IsControl(character) ? ' ' : character);
			}
		}

		// The second trim is for a cut that ends in a space, and for the end of a text that was not cut.
		return Cut(repaired.ToString(), WorkspaceLimits.MaxNameLength).Trim();
	}

	/// <summary>The first <paramref name="length"/> characters of <paramref name="text"/>, or fewer when the cut would split a surrogate pair.</summary>
	private static string Cut(string text, int length)
	{
		if (text.Length <= length)
			return text;

		return char.IsHighSurrogate(text[length - 1]) && char.IsLowSurrogate(text[length]) ? text[..(length - 1)] : text[..length];
	}
}
