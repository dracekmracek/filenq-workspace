// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;

namespace FilenQ.Connections.Tests.Keys;

/// <summary>
/// The forms in which a key file reaches SSH.NET, which reads much more than <c>ssh-keygen</c> writes: a byte order mark, any number of dashes and blanks in the markers, a comment line, another
/// opening in front of the real one, lines of any length, an empty line before the footer. Each form here was found to open a key with SSH.NET (<c>PrivateKeyFileFormsTests</c> checks that
/// again on every run), so that a guard that looks at a key file is tried against everything that SSH.NET would read.
/// </summary>
internal static class OpenSshKeyForms
{
	public const string OptionsLengthOfOne = "the length of the options says one";

	private const string Begin = "-----BEGIN OPENSSH PRIVATE KEY-----";
	private const string End = "-----END OPENSSH PRIVATE KEY-----";

	public static IReadOnlyList<string> Names { get; } =
	[
		"as ssh-keygen writes it",
		"four dashes",
		"one dash",
		"blanks in the markers",
		"a comment line",
		"another opening in front",
		"lines of eight characters",
		"Windows line breaks",
		"an empty line before the footer",
		"text in front",
		"a byte order mark of UTF-8",
		"UTF-16 little endian",
		"UTF-16 big endian",
		"UTF-32 little endian",
		"UTF-32 big endian",
		OptionsLengthOfOne,
	];

	/// <summary>A file of the form that holds the key of <paramref name="file"/> (an OpenSSH file with a passphrase) with the given rounds of <c>bcrypt_pbkdf</c> in its container.</summary>
	public static byte[] Make(string form, byte[] file, uint rounds)
	{
		byte[] container = OpenSshKeyEdit.ContainerWithBcryptRounds(file, rounds, declaredOptionsLength: form == OptionsLengthOfOne ? 1u : null);
		string base64 = Convert.ToBase64String(container);
		string body = string.Join('\n', Chunks(base64, 70));
		string usual = $"{Begin}\n{body}\n{End}\n";

		return form switch
		{
			"as ssh-keygen writes it" or OptionsLengthOfOne => Encoding.UTF8.GetBytes(usual),
			"four dashes" => Encoding.UTF8.GetBytes($"----BEGIN OPENSSH PRIVATE KEY----\n{body}\n----END OPENSSH PRIVATE KEY----\n"),
			"one dash" => Encoding.UTF8.GetBytes($"-BEGIN OPENSSH PRIVATE KEY-\n{body}\n-END OPENSSH PRIVATE KEY-\n"),
			"blanks in the markers" => Encoding.UTF8.GetBytes($"----- BEGIN OPENSSH PRIVATE KEY -----\n{body}\n----- END OPENSSH PRIVATE KEY -----\n"),
			"a comment line" => Encoding.UTF8.GetBytes($"{Begin}\nComment: \"a comment\"\n{body}\n{End}\n"),
			"another opening in front" => Encoding.UTF8.GetBytes($"{Begin}\nAAAA\n{usual}"),
			"lines of eight characters" => Encoding.UTF8.GetBytes($"{Begin}\n{string.Join('\n', Chunks(base64, 8))}\n{End}\n"),
			"Windows line breaks" => Encoding.UTF8.GetBytes(usual.Replace("\n", "\r\n", StringComparison.Ordinal)),
			"an empty line before the footer" => Encoding.UTF8.GetBytes($"{Begin}\n{body}\n\n{End}\n"),
			"text in front" => Encoding.UTF8.GetBytes($"some words in front of the key\n{usual}"),
			"a byte order mark of UTF-8" => WithMark(new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), usual),
			"UTF-16 little endian" => WithMark(new UnicodeEncoding(bigEndian: false, byteOrderMark: true), usual),
			"UTF-16 big endian" => WithMark(new UnicodeEncoding(bigEndian: true, byteOrderMark: true), usual),
			"UTF-32 little endian" => WithMark(new UTF32Encoding(bigEndian: false, byteOrderMark: true), usual),
			"UTF-32 big endian" => WithMark(new UTF32Encoding(bigEndian: true, byteOrderMark: true), usual),
			_ => throw new ArgumentOutOfRangeException(nameof(form), form, "no such form"),
		};
	}

	/// <summary>The bytes of a text in an encoding, preceded by the byte order mark of that encoding.</summary>
	public static byte[] WithMark(Encoding encoding, string text)
		=> [.. encoding.GetPreamble(), .. encoding.GetBytes(text)];

	private static IEnumerable<string> Chunks(string text, int size)
	{
		for (int start = 0; start < text.Length; start += size)
			yield return text.Substring(start, Math.Min(size, text.Length - start));
	}
}
