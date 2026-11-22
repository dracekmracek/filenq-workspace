// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using FilenQ.Terminal.Bridge;

namespace FilenQ.Terminal;

/// <summary>
/// A program that a terminal on this computer can run: a shell that was found on it, and the arguments that start it for a person to type into. The identity
/// is a short key and not a path: what a saved tab keeps is the key, the path is looked up again at every start (a text read back from the file of saved tabs is
/// not trusted, and a key can only select from what <see cref="LocalShellCatalog"/> found).
/// </summary>
public sealed record LocalShell
{
	/// <summary>The longest <see cref="Id"/>.</summary>
	public const int MaxIdChars = 64;

	/// <summary>The longest <see cref="Name"/>, in characters.</summary>
	public const int MaxNameChars = 128;

	/// <param name="id">Letters, digits and <c>. _ : -</c>, 1 to <see cref="MaxIdChars"/> of them (<see cref="IsValidId"/>).</param>
	/// <param name="name">What the person sees: no control characters, at most <see cref="MaxNameChars"/> characters.</param>
	/// <param name="executable">The full path of the program, with a drive letter or as a UNC path, and no quotation mark or control character.</param>
	/// <param name="arguments">The arguments, one by one; <see langword="default"/> for none. None may hold a NUL.</param>
	/// <exception cref="ArgumentException">One of the values is not allowed.</exception>
	public LocalShell(string id, string name, string executable, ImmutableArray<string> arguments = default)
	{
		if (!IsValidId(id))
			throw new ArgumentException("A shell is named by letters, digits and . _ : - (1 to 64 of them).", nameof(id));

		if (string.IsNullOrWhiteSpace(name) || name.Length > MaxNameChars || name.Any(TerminalText.IsControlOrDirection))
			throw new ArgumentException("A shell has a name of up to 128 characters without control characters.", nameof(name));

		if (!IsFullPath(executable))
			throw new ArgumentException("The program of a shell is given by its full path, without quotation marks or control characters.", nameof(executable));

		ImmutableArray<string> given = arguments.IsDefault ? [] : arguments;

		if (given.Any(static argument => argument is null || argument.Contains('\0', StringComparison.Ordinal)))
			throw new ArgumentException("An argument of a shell is text without a NUL.", nameof(arguments));

		Id = id;
		Name = name;
		Executable = executable;
		Arguments = given;
	}

	/// <summary>The key of the shell (<c>pwsh</c>, <c>cmd</c>, ...).</summary>
	public string Id { get; }

	/// <summary>What the person sees.</summary>
	public string Name { get; }

	/// <summary>The full path of the program.</summary>
	public string Executable { get; }

	/// <summary>The arguments that start the program for a person to type into.</summary>
	public ImmutableArray<string> Arguments { get; }

	/// <summary>Whether <paramref name="id"/> can be the key of a shell: ASCII letters and digits and <c>. _ : -</c>, 1 to <see cref="MaxIdChars"/> characters.</summary>
	public static bool IsValidId([NotNullWhen(true)] string? id)
		=> id is { Length: >= 1 and <= MaxIdChars } && id.All(static c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or ':' or '-');

	/// <summary>
	/// Whether <paramref name="path"/> names a program by a path that does not depend on the current directory: a drive letter, a colon and a separator, or a UNC path.
	/// This is a rule about the text and not about the system the code runs on, so that it gives the same answer everywhere.
	/// </summary>
	internal static bool IsFullPath([NotNullWhen(true)] string? path)
	{
		if (string.IsNullOrEmpty(path) || path.Any(static c => c is '"' or '\0' || char.IsControl(c)))
			return false;

		bool drive = path.Length >= 4 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/';
		bool unc = path.Length >= 5 && path.StartsWith(@"\\", StringComparison.Ordinal) && path[2] != '\\';

		return drive || unc;
	}
}
