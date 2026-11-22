// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Text;

namespace FilenQ.Terminal;

/// <summary>
/// The text that <c>CreateProcess</c> takes as a command line: the program and its arguments, quoted by the rules that the C runtime (and so nearly every Windows
/// program) uses to split a command line again, as described in "Everyone quotes command line arguments the wrong way" (Daniel Colascione, Microsoft, 2011).
/// </summary>
internal static class CommandLine
{
	/// <summary>The most characters that <c>CreateProcess</c> accepts in a command line, with its terminating NUL.</summary>
	internal const int MaxChars = 32766;

	/// <summary>The command line that starts <paramref name="executable"/> with <paramref name="arguments"/>.</summary>
	/// <exception cref="ArgumentException">The program is not a full path (see <see cref="LocalShell"/>), or the line is longer than Windows allows.</exception>
	public static string Build(string executable, ImmutableArray<string> arguments)
	{
		if (!LocalShell.IsFullPath(executable))
			throw new ArgumentException("The program is given by its full path, without quotation marks or control characters.", nameof(executable));

		// A path has no quotation mark (checked above), so a pair around it is all that it needs; the rules for arguments would double a trailing backslash.
		StringBuilder line = new(executable.Length + 2);

		_ = line.Append('"').Append(executable).Append('"');

		if (!arguments.IsDefault)
		{
			foreach (string argument in arguments)
			{
				ArgumentNullException.ThrowIfNull(argument);

				if (argument.Contains('\0', StringComparison.Ordinal))
					throw new ArgumentException("An argument is text without a NUL.", nameof(arguments));

				_ = line.Append(' ');
				Append(line, argument);
			}
		}

		if (line.Length > MaxChars)
			throw new ArgumentException("The command line is longer than Windows allows.", nameof(arguments));

		return line.ToString();
	}

	/// <summary>Adds one argument, in quotes when it needs them: an empty one, or one with a space, a tab, a line break or a quotation mark.</summary>
	private static void Append(StringBuilder line, string argument)
	{
		if (argument.Length > 0 && argument.AsSpan().IndexOfAny(" \t\n\v\"") < 0)
		{
			_ = line.Append(argument);

			return;
		}

		_ = line.Append('"');

		for (int index = 0; ; index++)
		{
			int backslashes = 0;

			while (index < argument.Length && argument[index] == '\\')
			{
				index++;
				backslashes++;
			}

			if (index == argument.Length)
			{
				// Backslashes before the closing quotation mark would escape it: they are doubled.
				_ = line.Append('\\', backslashes * 2);

				break;
			}

			if (argument[index] == '"')
			{
				// Backslashes before a quotation mark are doubled, and one more escapes the quotation mark.
				_ = line.Append('\\', (backslashes * 2) + 1).Append('"');
			}
			else
			{
				_ = line.Append('\\', backslashes).Append(argument[index]);
			}
		}

		_ = line.Append('"');
	}
}
