// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Text;

namespace FilenQ.Profiles.Import;

/// <summary>One line of an OpenSSH client configuration, split the way OpenSSH splits it: a keyword and its arguments.</summary>
internal readonly record struct SshConfigLine(string Keyword, ImmutableArray<string> Arguments);

/// <summary>
/// The words of a line of an OpenSSH client configuration (<c>ssh_config</c>) and the patterns of its <c>Host</c> lines. Written after the way OpenSSH reads them (<c>argv_split</c> and
/// <c>strdelim</c> of <c>misc.c</c>, <c>match_pattern</c> of <c>match.c</c>) and checked against the output of <c>ssh -G</c> by the tests.
/// </summary>
internal static class SshConfigText
{
	/// <summary>The most characters of a line that are read; a longer line is not a line of a configuration.</summary>
	public const int MaxLineLength = 8 * 1024;

	/// <summary>
	/// Reads one line. <see langword="false"/> with no problem: the line says nothing (it is empty or a comment). <see langword="false"/> with a problem: the line is malformed (a quotation mark that is
	/// not closed, or too long) and is left out.
	/// </summary>
	public static bool TryRead(string text, out SshConfigLine line, out string? problem)
	{
		line = default;
		problem = null;

		if (text.Length > MaxLineLength)
		{
			problem = "The line is too long.";
			return false;
		}

		// Trailing white space goes first (a form feed too, which OpenSSH allows at the end only), then the keyword: up to white space or an equals sign.
		ReadOnlySpan<char> span = text.AsSpan().TrimEnd(" \t\r\n\f");
		int position = SkipBlank(span, 0);

		if (position >= span.Length || span[position] == '#')
			return false;

		int start = position;

		while (position < span.Length && !IsBlank(span[position]) && span[position] != '=')
			position++;

		string keyword = span[start..position].ToString();

		// One equals sign may stand between the keyword and its arguments, with white space around it.
		position = SkipBlank(span, position);

		if (position < span.Length && span[position] == '=')
			position = SkipBlank(span, position + 1);

		if (!TrySplit(span[position..], out ImmutableArray<string> arguments))
		{
			problem = "A quotation mark is not closed.";
			return false;
		}

		line = new SshConfigLine(keyword, arguments);

		return true;
	}

	/// <summary>
	/// Splits arguments at white space. A quotation mark (single or double) holds white space together; a backslash takes away the meaning of the quotation mark or backslash that follows it (and
	/// of a space, outside quotation marks); a word that starts with <c>#</c> and everything after it is a comment.
	/// </summary>
	private static bool TrySplit(ReadOnlySpan<char> text, out ImmutableArray<string> arguments)
	{
		ImmutableArray<string>.Builder words = ImmutableArray.CreateBuilder<string>();
		int position = 0;

		while (position < text.Length)
		{
			position = SkipBlank(text, position, includeLineBreaks: false);

			if (position >= text.Length || text[position] == '#')
				break;

			StringBuilder word = new();
			char quote = '\0';

			for (; position < text.Length; position++)
			{
				char c = text[position];

				if (c == '\\')
				{
					if (position + 1 < text.Length && (text[position + 1] is '\'' or '"' or '\\' || (quote == '\0' && text[position + 1] == ' ')))
					{
						position++;
						_ = word.Append(text[position]);
					}
					else
					{
						_ = word.Append(c);
					}
				}
				else if (quote == '\0' && (c is ' ' or '\t'))
				{
					break;
				}
				else if (quote == '\0' && c is '"' or '\'')
				{
					quote = c;
				}
				else if (quote != '\0' && c == quote)
				{
					quote = '\0';
				}
				else
				{
					_ = word.Append(c);
				}
			}

			if (quote != '\0')
			{
				arguments = default;

				return false;
			}

			words.Add(word.ToString());
		}

		arguments = words.ToImmutable();

		return true;
	}

	private static bool IsBlank(char c)
		=> c is ' ' or '\t' or '\r' or '\n';

	private static int SkipBlank(ReadOnlySpan<char> text, int position, bool includeLineBreaks = true)
	{
		while (position < text.Length && (includeLineBreaks ? IsBlank(text[position]) : text[position] is ' ' or '\t'))
			position++;

		return position;
	}

	/// <summary>
	/// Whether <paramref name="text"/> matches <paramref name="pattern"/>, in which <c>*</c> stands for any characters and <c>?</c> for one; every other character stands for itself, and case matters
	/// (OpenSSH matches the name that was typed, exactly as it was typed, against the patterns of <c>Host</c>).
	/// </summary>
	public static bool MatchesPattern(string text, string pattern)
	{
		int t = 0;
		int p = 0;
		int star = -1;
		int resume = 0;

		while (t < text.Length)
		{
			if (p < pattern.Length && pattern[p] == '*')
			{
				star = p++;
				resume = t;
			}
			else if (p < pattern.Length && (pattern[p] == '?' || pattern[p] == text[t]))
			{
				p++;
				t++;
			}
			else if (star >= 0)
			{
				p = star + 1;
				t = ++resume;
			}
			else
			{
				return false;
			}
		}

		while (p < pattern.Length && pattern[p] == '*')
			p++;

		return p == pattern.Length;
	}

	/// <summary>Whether a pattern of a <c>Host</c> line names no one host: it has a wildcard.</summary>
	public static bool HasWildcard(string pattern)
		=> pattern.AsSpan().IndexOfAny('*', '?') >= 0;
}
