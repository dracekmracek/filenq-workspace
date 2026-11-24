// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Databases.Export;

/// <summary>
/// What a person types or picks as the file of an export, made into the path that the exporter takes, and the name that a file is offered under. These are rules about text, so they behave the same on
/// every machine; whether a path is a full one, whether its folder exists and whether it can be written is what <see cref="DataExporter"/> finds out when it opens the file.
/// </summary>
public static class ExportPaths
{
	/// <summary>The extension that a file gets when its name has none.</summary>
	public const string DefaultExtension = ".csv";

	/// <summary>The name that the file of the result of a statement is offered under.</summary>
	public const string StatementFileName = "query-result" + DefaultExtension;

	/// <summary>The most characters of the name of a table or view that go into the name of the file; Windows allows 255 for the whole name, and the folder has a limit of its own.</summary>
	internal const int MaxSuggestedNameLength = 120;

	// Characters that Windows does not allow in the name of a file; the control characters are added where it is checked. Fixed here and not asked of the platform, because the platform that runs
	// this may not be the one that the file is opened on.
	private const string ForbiddenInFileNames = "\\/:*?\"<>|";

	private static readonly string[] s_deviceNames = ["CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"];

	/// <summary>
	/// Makes what was entered into a path: the spaces around it and a pair of double quotes around it (which Explorer puts there when a path is copied) are taken off, and a file name with no
	/// extension gets <see cref="DefaultExtension"/>. A path that ends with a separator, or whose name is nothing but dots, is a folder and is left as it is for the exporter to refuse in its own words.
	/// </summary>
	/// <param name="text">What was entered; may be null.</param>
	/// <returns>The path, or the empty text when nothing was entered.</returns>
	public static string Clean(string? text)
	{
		if (string.IsNullOrWhiteSpace(text))
			return string.Empty;

		string path = text.Trim();

		if (path.Length >= 2 && path[0] is '"' && path[^1] is '"')
			path = path[1..^1].Trim();

		if (path.Length is 0 || path[^1] is '\\' or '/')
			return path;

		int separator = path.LastIndexOfAny(['\\', '/']);
		string name = path[(separator + 1)..];

		// A dot that has a character after it is an extension; ".csv" is one, "report." and "report" are not.
		int dot = name.LastIndexOf('.');

		if (dot >= 0 && dot < name.Length - 1)
			return path;

		string stem = name.TrimEnd('.', ' ');

		return stem.Length is 0 ? path : string.Concat(path.AsSpan(0, separator + 1), stem, DefaultExtension);
	}

	/// <summary>
	/// The name that the file of a table or view is offered under: the schema and the name, as <c>schema.name.csv</c>, or only the name for the schema <c>public</c>. A character that Windows does
	/// not allow in a file name becomes an underscore, a name that Windows keeps for a device (such as <c>con</c> or <c>com1</c>) gets an underscore before it, a name that is too long is cut, and a
	/// name that is nothing but what was removed is <c>export</c>.
	/// </summary>
	/// <param name="schema">The schema; null or empty for none.</param>
	/// <param name="relation">The name of the table or view.</param>
	public static string SuggestFileName(string? schema, string? relation)
	{
		string name = string.IsNullOrEmpty(schema) || schema is "public"
			? relation ?? string.Empty
			: $"{schema}.{relation}";

		return Sanitize(name) + DefaultExtension;
	}

	private static string Sanitize(string name)
	{
		char[] kept = new char[Math.Min(name.Length, MaxSuggestedNameLength)];
		int length = 0;

		foreach (char character in name)
		{
			if (length == kept.Length)
				break;

			kept[length++] = character < ' ' || ForbiddenInFileNames.Contains(character, StringComparison.Ordinal) ? '_' : character;
		}

		// A cut must not leave half of a character that is written as two.
		if (length == MaxSuggestedNameLength && char.IsHighSurrogate(kept[length - 1]))
			length--;

		string text = new string(kept, 0, length).Trim().TrimEnd('.', ' ');

		if (text.Length is 0)
			return "export";

		// The device names are reserved with any extension, so the part before the first dot is the one that counts.
		int dot = text.IndexOf('.', StringComparison.Ordinal);
		string firstPart = dot < 0 ? text : text[..dot];

		return Array.Exists(s_deviceNames, device => string.Equals(device, firstPart.TrimEnd(), StringComparison.OrdinalIgnoreCase)) ? "_" + text : text;
	}
}
