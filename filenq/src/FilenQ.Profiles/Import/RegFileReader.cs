// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Text;

namespace FilenQ.Profiles.Import;

/// <summary>
/// Reads the text of a registry export (<c>.reg</c>) for the keys that lie directly under one registry path, which is how the saved sessions of PuTTY and WinSCP are exported from the registry.
/// Only text values (<c>"name"="text"</c>) and numbers (<c>dword:</c>) are taken; binary values are skipped, including those that go over several lines.
/// </summary>
internal static class RegFileReader
{
	/// <summary>
	/// The keys directly under <paramref name="parentPath"/> (a path below the hive, such as <c>Software\SimonTatham\PuTTY\Sessions</c>), each with its values. The hive is not compared (an
	/// export may say <c>HKEY_CURRENT_USER</c> or <c>HKCU</c>) and neither is the case, as the registry itself does not.
	/// </summary>
	public static IReadOnlyList<ImportSection> ReadSections(string text, string parentPath)
	{
		ArgumentNullException.ThrowIfNull(text);
		ArgumentException.ThrowIfNullOrEmpty(parentPath);

		string marker = @"\" + parentPath.Trim('\\') + @"\";
		List<ImportSection> sections = [];
		Dictionary<string, string>? current = null;
		string? currentName = null;
		bool continuation = false;

		foreach (string rawLine in text.Split('\n'))
		{
			string line = rawLine.Trim();

			// A binary value goes on in the next line while a line ends in a backslash.
			if (continuation)
			{
				continuation = line.EndsWith('\\');

				continue;
			}

			if (line.Length == 0 || line[0] is ';')
				continue;

			if (line[0] is '[')
			{
				Flush(sections, currentName, current);
				currentName = null;
				current = null;

				if (sections.Count >= ImportRules.MaxSections)
					break;

				(currentName, current) = StartKey(line, marker);

				continue;
			}

			if (current is null)
				continue;

			if (!TryReadValue(line, out string? name, out string? value, out bool goesOn))
			{
				continuation = goesOn;

				continue;
			}

			if (current.Count < ImportRules.MaxValuesPerSection && !ImportRules.IsSecretSetting(name))
				current[name] = value;
		}

		Flush(sections, currentName, current);

		return sections;
	}

	private static void Flush(List<ImportSection> sections, string? name, Dictionary<string, string>? values)
	{
		if (name is not null && values is not null)
			sections.Add(new ImportSection(name, values));
	}

	private static (string? Name, Dictionary<string, string>? Values) StartKey(string line, string marker)
	{
		int end = line.LastIndexOf(']');

		if (end < 0)
			return (null, null);

		string path = line[1..end];
		int at = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);

		if (at < 0)
			return (null, null);

		string name = path[(at + marker.Length)..];

		// Only the keys directly below the path are sessions; what is deeper belongs to a session, and a key that is being deleted ("[-...") is none.
		return name.Length == 0 || name.Contains('\\', StringComparison.Ordinal) || path[0] is '-' ? (null, null) : (name, ImportRules.NewValues());
	}

	/// <summary>
	/// Reads <c>"name"="text"</c> and <c>"name"=dword:00000016</c>. Returns false for anything else; <paramref name="goesOn"/> says that a value of binary data continues in the next line.
	/// </summary>
	private static bool TryReadValue(string line, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value, out bool goesOn)
	{
		name = null;
		value = null;
		goesOn = false;

		// The default value of a key (@="...") has no name and is of no interest.
		if (line[0] is not '"' || !TryReadQuoted(line, 0, out string? key, out int after) || after >= line.Length || line[after] is not '=')
			return false;

		string rest = line[(after + 1)..].TrimStart();

		if (rest.StartsWith('"'))
		{
			if (!TryReadQuoted(rest, 0, out string? text, out _))
				return false;

			name = key;
			value = text;

			return true;
		}

		if (rest.StartsWith("dword:", StringComparison.OrdinalIgnoreCase)
			&& uint.TryParse(rest.AsSpan(6).Trim(), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint number))
		{
			name = key;
			value = number.ToString(CultureInfo.InvariantCulture);

			return true;
		}

		// Binary values (hex:, hex(7):, ...) and deletions (=-) are not taken; a hex value may go on in the next line.
		goesOn = rest.StartsWith("hex", StringComparison.OrdinalIgnoreCase) && rest.EndsWith('\\');

		return false;
	}

	/// <summary>A quoted text that starts at <paramref name="start"/>; <c>\\</c> and <c>\"</c> are the only escapes of a registry export.</summary>
	private static bool TryReadQuoted(string text, int start, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? result, out int after)
	{
		StringBuilder builder = new();
		result = null;
		after = start;

		for (int i = start + 1; i < text.Length; i++)
		{
			char c = text[i];

			if (c is '\\' && i + 1 < text.Length && text[i + 1] is '\\' or '"')
			{
				_ = builder.Append(text[++i]);
			}
			else if (c is '"')
			{
				result = builder.ToString();
				after = i + 1;

				return true;
			}
			else
			{
				_ = builder.Append(c);
			}
		}

		return false;
	}
}
