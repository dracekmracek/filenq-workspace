// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Text;

namespace FilenQ.Profiles.Import;

/// <summary>
/// One saved session as another program keeps it: the name of the key or section that holds it (still coded, as the program writes it) and its settings as text. A number from the registry (a
/// <c>REG_DWORD</c>) is in it as a decimal number; anything that is not text or a number is not in it.
/// </summary>
internal sealed record ImportSection(string Name, IReadOnlyDictionary<string, string> Values)
{
	public string? Get(string name)
		=> Values.TryGetValue(name, out string? value) ? value : null;

	/// <summary>The setting as a whole number, or <see langword="null"/> when it is missing or no number.</summary>
	public int? GetInt(string name)
		=> Get(name) is { } text && int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value) ? value : null;
}

/// <summary>What the importers of other programs' sessions have in common.</summary>
internal static class ImportRules
{
	/// <summary>The most settings of one session that are kept; a session of a program has a few hundred.</summary>
	public const int MaxValuesPerSection = 2_000;

	/// <summary>The most sessions that are read from one source.</summary>
	public const int MaxSections = 5_000;

	public static Dictionary<string, string> NewValues()
		=> new(StringComparer.OrdinalIgnoreCase);

	/// <summary>
	/// True for a setting that holds a secret (a password, a passphrase). The readers never take these over: an import has no use for a secret, and one that is not read cannot end up in a log or in a
	/// profile.
	/// </summary>
	public static bool IsSecretSetting(string name)
		=> name.Contains("password", StringComparison.OrdinalIgnoreCase) || name.Contains("passphrase", StringComparison.OrdinalIgnoreCase);

	/// <summary>Text from a file of another program, made fit to show in a remark: control characters become <c>?</c> and a long text is cut.</summary>
	public static string Display(string text, int maxLength = 100)
	{
		StringBuilder builder = new(Math.Min(text.Length, maxLength + 1));

		foreach (char c in text)
		{
			if (builder.Length >= maxLength)
			{
				_ = builder.Append('\u2026');

				break;
			}

			_ = builder.Append(char.IsControl(c) ? '?' : c);
		}

		return builder.ToString();
	}

	/// <summary>
	/// Undoes the percent coding that PuTTY and WinSCP use for names and paths: <c>%20</c> is a space, the bytes are UTF-8. A <c>%</c> that is not followed by two hexadecimal digits stays as it is.
	/// </summary>
	public static string PercentDecode(string text)
	{
		if (!text.Contains('%', StringComparison.Ordinal))
			return text;

		List<byte> bytes = new(text.Length);

		for (int i = 0; i < text.Length; i++)
		{
			if (text[i] is '%' && i + 2 < text.Length && Uri.IsHexDigit(text[i + 1]) && Uri.IsHexDigit(text[i + 2]))
			{
				bytes.Add(byte.Parse(text.AsSpan(i + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
				i += 2;
			}
			else
			{
				// Characters that are not coded are put down as they are, as UTF-8.
				int length = char.IsHighSurrogate(text[i]) && i + 1 < text.Length ? 2 : 1;

				bytes.AddRange(Encoding.UTF8.GetBytes(text.AsSpan(i, length).ToString()));
				i += length - 1;
			}
		}

		return Encoding.UTF8.GetString([.. bytes]);
	}

	/// <summary>
	/// True for a path that does not depend on a current folder: a drive (<c>C:\</c> or <c>C:/</c>), a network path (<c>\\server\share</c>) or a path from the root (<c>/home</c>). It is a check of the
	/// text, not of this computer, because the settings of a Windows program are read the same way wherever the import runs.
	/// </summary>
	public static bool IsAbsolutePath(string path)
	{
		if (path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] is ':' && path[2] is '\\' or '/')
			return true;

		return path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith('/');
	}

	/// <summary>The port in <paramref name="text"/> when it is a number from 1 to 65535.</summary>
	public static bool TryPort(string? text, out int port)
	{
		if (text is not null
			&& int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed)
			&& parsed is >= 1 and <= 65535)
		{
			port = parsed;
			return true;
		}

		port = 0;
		return false;
	}
}
