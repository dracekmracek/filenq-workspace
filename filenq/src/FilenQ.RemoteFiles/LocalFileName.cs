// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Text;

namespace FilenQ.RemoteFiles;

/// <summary>Why a remote file name is not used as it is on the local side.</summary>
[Flags]
public enum LocalFileNameChange
{
	/// <summary>The name is used as it is.</summary>
	None = 0,

	/// <summary>
	/// Characters that Windows does not allow in a file name (<c>&lt; &gt; : " \ | ? *</c>, control characters), or that disguise a name
	/// (the characters that reverse the direction of text), were replaced by <c>_</c>. A remote name may hold all of them: only <c>/</c> and NUL are ruled out there.
	/// </summary>
	InvalidCharacters = 1,

	/// <summary>Dots and spaces at the end were replaced by <c>_</c>: Windows drops them silently, so that <c>a.</c> and <c>a</c> would be the same file.</summary>
	TrailingDotOrSpace = 2,

	/// <summary>The name is one of Windows' device names (<c>CON</c>, <c>NUL</c>, <c>COM1</c>, ...), with or without an extension, and got a <c>_</c> in front: such a file cannot be created or opened as a file.</summary>
	ReservedDeviceName = 4,

	/// <summary>Another name of the same folder came out as the same local name, or differs only in case, and a number was added (<see cref="LocalFileName.MakeUnique"/>).</summary>
	Collision = 8,

	/// <summary>The name was longer than the caller allows and was cut, keeping its extension where that is short enough (the extension decides which program opens the file).</summary>
	Shortened = 16,
}

/// <summary>A remote name as it is to be written on the local side, and what had to change.</summary>
public readonly record struct LocalFileNameResult(string Name, LocalFileNameChange Changes)
{
	public bool IsChanged
		=> Changes is not LocalFileNameChange.None;
}

/// <summary>
/// Turns the name of a remote file into a name that is safe to create locally. A server is not trusted to name things sanely, and the rules of the local
/// side are not the rules of the remote one: a remote name may hold a backslash, a colon, a device name of Windows or end in a dot, and written as it is it would
/// reach another folder (<c>..\x</c>), another stream of a file (<c>name:stream</c>), a device (<c>CON</c>) or another file (<c>a.</c> is <c>a</c>). The mapping
/// is the same on every platform, on purpose: a folder downloaded on a Mac that is then copied to Windows must not break there, and tests on any platform
/// prove the Windows rules. It is deterministic, never makes a name longer than a file system takes, and gives back a name that it would not change again.
/// <para>
/// This is about one name, not a path: the path of a file in a downloaded folder is made of mapped names only, and its result must still be checked to be inside
/// the target folder before anything is created.
/// </para>
/// </summary>
public static class LocalFileName
{
	/// <summary>
	/// The most bytes of UTF-8 a name may have: Linux and macOS count bytes, Windows counts UTF-16 code units (255), and a name never has more units than bytes,
	/// so this one limit serves all three.
	/// </summary>
	public const int MaxBytes = 255;

	/// <summary>The least that a caller may allow: room for a stem and an extension.</summary>
	public const int MinMaxBytes = 16;

	private const int MaxExtensionLengthKept = 100;
	private const int MaxUniqueAttempts = 10_000;

	/// <summary>
	/// The local name for a remote name that is valid on the remote side (<see cref="IRemoteFileSession.IsValidName"/>): not empty, not <c>.</c> or <c>..</c>, without <c>/</c> or NUL, and at most
	/// <see cref="MaxBytes"/> bytes of UTF-8.
	/// </summary>
	/// <exception cref="ArgumentException"><paramref name="remoteName"/> is not a valid name, which would mean the listing that delivered it was not checked.</exception>
	public static LocalFileNameResult Map(string remoteName)
		=> Map(remoteName, MaxBytes);

	/// <summary>
	/// Like <see cref="Map(string)"/>, for a place that allows less than a file system does, such as a folder deep in a path of which the whole is limited
	/// (260 characters in the programs of Windows that do not take long paths). A name over <paramref name="maxBytes"/> is cut, which <see cref="LocalFileNameChange.Shortened"/> says.
	/// </summary>
	/// <param name="maxBytes">At most this many bytes of UTF-8, between <see cref="MinMaxBytes"/> and <see cref="MaxBytes"/>.</param>
	public static LocalFileNameResult Map(string remoteName, int maxBytes)
	{
		ArgumentNullException.ThrowIfNull(remoteName);
		ArgumentOutOfRangeException.ThrowIfLessThan(maxBytes, MinMaxBytes);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(maxBytes, MaxBytes);

		if (!IsPlausibleRemoteName(remoteName))
			throw new ArgumentException("Not a valid file name.", nameof(remoteName));

		LocalFileNameChange changes = LocalFileNameChange.None;
		char[] characters = remoteName.ToCharArray();

		for (int i = 0; i < characters.Length; i++)
		{
			// The two halves of a surrogate pair are one character, and a valid one.
			if (char.IsHighSurrogate(characters[i]) && i + 1 < characters.Length && char.IsLowSurrogate(characters[i + 1]))
			{
				i++;
				continue;
			}

			if (IsUnsafe(characters[i]))
			{
				characters[i] = '_';
				changes |= LocalFileNameChange.InvalidCharacters;
			}
		}

		if (ReplaceTrailingDotsAndSpaces(characters))
			changes |= LocalFileNameChange.TrailingDotOrSpace;

		string name = new(characters);

		if (IsReservedDeviceName(name))
		{
			name = "_" + name;
			changes |= LocalFileNameChange.ReservedDeviceName;
		}

		string fitted = Fit(name, maxBytes);

		if (!string.Equals(fitted, name, StringComparison.Ordinal))
			changes |= LocalFileNameChange.Shortened;

		return new LocalFileNameResult(fitted, changes);
	}

	/// <summary>True when <see cref="Map"/> would use <paramref name="name"/> as it is.</summary>
	public static bool IsSafe(string name)
		=> IsPlausibleRemoteName(name) && !Map(name).IsChanged;

	/// <summary>True when <see cref="Map(string)"/> takes <paramref name="name"/>: what every protocol requires of the name of an entry (a name, not a way to another folder, no longer than a file system takes).</summary>
	public static bool CanMap(string? name)
		=> IsPlausibleRemoteName(name);

	private static bool IsPlausibleRemoteName(string? name)
		=> !string.IsNullOrEmpty(name) && name is not ("." or "..") && name.AsSpan().IndexOfAny('/', '\0') < 0 && Encoding.UTF8.GetByteCount(name) <= MaxBytes;

	/// <summary>
	/// A name that <paramref name="isTaken"/> does not know, made from <paramref name="name"/> by a number before its extension (<c>a (2).txt</c>). The caller says what taken
	/// means, because it depends on the file system: on Windows, names that differ only in case are the same file. Names that are free are returned as they are.
	/// </summary>
	/// <exception cref="InvalidOperationException">There was no free name among thousands of candidates.</exception>
	public static string MakeUnique(string name, Func<string, bool> isTaken, int maxBytes = MaxBytes)
	{
		ArgumentException.ThrowIfNullOrEmpty(name);
		ArgumentNullException.ThrowIfNull(isTaken);
		ArgumentOutOfRangeException.ThrowIfLessThan(maxBytes, MinMaxBytes);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(maxBytes, MaxBytes);

		if (!isTaken(name))
			return name;

		// A dot at the start begins a name (".bashrc"), not an extension. An extension that is very long is part of the name.
		int dot = name.LastIndexOf('.');
		string stem = name;
		string extension = string.Empty;

		if (dot > 0 && name.Length - dot <= MaxExtensionLengthKept)
		{
			stem = name[..dot];
			extension = name[dot..];
		}

		for (int number = 2; number <= MaxUniqueAttempts; number++)
		{
			string suffix = string.Create(CultureInfo.InvariantCulture, $" ({number})");
			string candidate = CutToBytes(stem, maxBytes - suffix.Length - Encoding.UTF8.GetByteCount(extension)) + suffix + extension;

			if (!isTaken(candidate))
				return candidate;
		}

		throw new InvalidOperationException("No free name was found.");
	}

	private static bool IsUnsafe(char c)
		=> c < 0x20
		|| c is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*'
		|| c is >= '\u007F' and <= '\u009F'
		|| char.IsSurrogate(c)

		// Characters that reverse the direction of text, which can make "evil\u202Etxt.exe" look like "eviltxt.exe": the Arabic letter mark, the marks, the
		// embeddings and overrides, the isolates.
		|| c is '\u061C' or '\u200E' or '\u200F' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');

	private static bool ReplaceTrailingDotsAndSpaces(char[] characters)
	{
		int end = characters.Length;

		while (end > 0 && characters[end - 1] is '.' or ' ')
			end--;

		for (int i = end; i < characters.Length; i++)
			characters[i] = '_';

		return end < characters.Length;
	}

	/// <summary>Windows takes the part before the first dot, ignoring spaces at its end, for a device whatever follows it.</summary>
	private static bool IsReservedDeviceName(string name)
	{
		int dot = name.IndexOf('.');
		ReadOnlySpan<char> stem = (dot < 0 ? name.AsSpan() : name.AsSpan(0, dot)).TrimEnd(' ');

		if (stem.Length is 3)
		{
			return stem.Equals("CON", StringComparison.OrdinalIgnoreCase)
				|| stem.Equals("PRN", StringComparison.OrdinalIgnoreCase)
				|| stem.Equals("AUX", StringComparison.OrdinalIgnoreCase)
				|| stem.Equals("NUL", StringComparison.OrdinalIgnoreCase);
		}

		// COM and LPT with a digit, and with the superscript digits that Windows counts as digits (COM0 and LPT0 included: the documentation lists them).
		if (stem.Length is 4)
		{
			return (stem[..3].Equals("COM", StringComparison.OrdinalIgnoreCase) || stem[..3].Equals("LPT", StringComparison.OrdinalIgnoreCase))
				&& stem[3] is (>= '0' and <= '9') or '\u00B9' or '\u00B2' or '\u00B3';
		}

		return stem.Equals("CONIN$", StringComparison.OrdinalIgnoreCase) || stem.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase);
	}

	/// <summary>
	/// A name of at most <paramref name="maxBytes"/> bytes that ends in neither a dot nor a space (the cut can leave one there). The extension is kept when it
	/// takes up to a quarter of the room: it decides which program opens the file, and what is cut then is the stem.
	/// </summary>
	private static string Fit(string name, int maxBytes)
	{
		if (Encoding.UTF8.GetByteCount(name) <= maxBytes)
			return name;

		string stem = name;
		string extension = string.Empty;
		int dot = name.LastIndexOf('.');

		if (dot > 0 && Encoding.UTF8.GetByteCount(name.AsSpan(dot)) <= maxBytes / 4)
		{
			stem = name[..dot];
			extension = name[dot..];
		}

		char[] cut = CutToBytes(stem, maxBytes - Encoding.UTF8.GetByteCount(extension)).ToCharArray();
		_ = ReplaceTrailingDotsAndSpaces(cut);

		return new string(cut) + extension;
	}

	/// <summary>The longest beginning of <paramref name="text"/> that has at most <paramref name="maxBytes"/> bytes in UTF-8, cut between characters (never inside a surrogate pair).</summary>
	public static string CutToBytes(string text, int maxBytes)
	{
		if (maxBytes <= 0)
			return string.Empty;

		if (Encoding.UTF8.GetByteCount(text) <= maxBytes)
			return text;

		int length = 0;
		int bytes = 0;

		while (length < text.Length)
		{
			int step = char.IsHighSurrogate(text[length]) && length + 1 < text.Length ? 2 : 1;
			int size = Encoding.UTF8.GetByteCount(text.AsSpan(length, step));

			if (bytes + size > maxBytes)
				break;

			bytes += size;
			length += step;
		}

		return text[..length];
	}
}
