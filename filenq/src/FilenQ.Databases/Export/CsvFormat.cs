// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Databases.Export;

/// <summary>What separates the values of a row in a CSV file.</summary>
public enum CsvDelimiter
{
	/// <summary>A comma, as RFC 4180 has it.</summary>
	Comma,

	/// <summary>A semicolon, which spreadsheet programs of countries that write the decimal comma expect.</summary>
	Semicolon,

	/// <summary>A tab, for tools that take tab-separated text.</summary>
	Tab,
}

/// <summary>What ends a row in a CSV file.</summary>
public enum CsvLineEnding
{
	/// <summary>Carriage return and line feed, as RFC 4180 has it and as Windows tools expect.</summary>
	CrLf,

	/// <summary>A line feed, as tools of Unix expect.</summary>
	Lf,
}

/// <summary>
/// How a CSV file is written. Values are the server's own text for them, in UTF-8; a value that holds the delimiter, a double quote or a line break is put in double quotes with the quotes in it doubled;
/// <c>NULL</c> is an empty field and the empty text is <c>""</c>, so that the two can be told apart.
/// </summary>
public sealed record CsvFormat
{
	/// <summary>What separates the values of a row.</summary>
	public CsvDelimiter Delimiter { get; init; } = CsvDelimiter.Comma;

	/// <summary>What ends a row.</summary>
	public CsvLineEnding LineEnding { get; init; } = CsvLineEnding.CrLf;

	/// <summary>Whether the first row holds the names of the columns.</summary>
	public bool IncludeHeader { get; init; } = true;

	/// <summary>
	/// Whether a value that a spreadsheet program would take for a formula (it starts with <c>=</c>, <c>+</c>, <c>-</c>, <c>@</c>, a tab or a carriage return) is written with an apostrophe before it, so that it
	/// is shown as the text it is and nothing is run when the file is opened. It applies to text, not to the columns of numbers, dates and the like, whose values the server writes in forms of its own. On by
	/// default: a table that holds what other people typed can hold <c>=HYPERLINK(...)</c>.
	/// </summary>
	public bool GuardFormulas { get; init; } = true;

	/// <summary>Whether the file starts with the byte order mark of UTF-8, which Excel needs to read accented letters when it opens the file by itself; other tools take it for a part of the first name.</summary>
	public bool ByteOrderMark { get; init; }

	internal char DelimiterCharacter => Delimiter switch
	{
		CsvDelimiter.Semicolon => ';',
		CsvDelimiter.Tab => '\t',
		_ => ',',
	};

	internal string LineEndingText => LineEnding is CsvLineEnding.Lf ? "\n" : "\r\n";
}
