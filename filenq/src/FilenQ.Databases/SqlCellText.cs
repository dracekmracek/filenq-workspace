// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Text;
using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases;

/// <summary>What a cell is, for a window that shows NULL differently from text.</summary>
public enum SqlCellKind
{
	/// <summary>A value: its text is what the window shows.</summary>
	Value,

	/// <summary>SQL NULL: the text is the marker <see cref="SqlCellText.NullText"/>, and a window shows it so that it cannot be taken for the text "NULL".</summary>
	Null,
}

/// <summary>A cell as one line of a grid.</summary>
/// <param name="Text">What to show. It holds no line break and no character that cannot be seen or that changes how text around it is drawn.</param>
/// <param name="Kind">Whether the cell is a value or NULL.</param>
/// <param name="IsCut">True when the cell has more than <paramref name="Text"/> shows (the preview was cut, or the result was cut when it was read); the text then ends with an ellipsis.</param>
public readonly record struct SqlCellView(string Text, SqlCellKind Kind, bool IsCut);

/// <summary>
/// How a cell of a result is shown in a grid: on one line, with what cannot be seen made visible. A value comes from a database, so it can hold anything: a line break
/// would make a row as tall as the value, and a control character, a zero-width character or a character that reverses the direction of the text around it would let a
/// value look like something it is not. Those are written as escapes (<c>\n</c>, <c>\t</c>, <c>\u{202E}</c>), so a person sees that they are there. The text that is copied
/// is the value itself, not this preview.
/// </summary>
/// <remarks>A backslash is not escaped (paths are common in data), so the two characters <c>\</c> and <c>n</c> look like a line break. The details of a cell show the value as it is.</remarks>
public static class SqlCellText
{
	/// <summary>What a NULL is shown as.</summary>
	public const string NullText = "NULL";

	/// <summary>Ends a text that was cut.</summary>
	public const char Ellipsis = '\u2026';

	/// <summary>How many characters of a value a grid shows when the window does not say.</summary>
	public const int DefaultMaxChars = 200;

	/// <summary>The most characters that a preview may be asked to show.</summary>
	public const int MaxAllowedChars = 10_000;

	/// <summary>The most characters that <see cref="PreviewLines"/> may be asked to show: the definition of a view is read up to 100,000 characters.</summary>
	public const int MaxAllowedLinesChars = 100_000;

	/// <summary>Makes the one-line form of a cell.</summary>
	/// <param name="cell">The cell as the PostgreSQL library read it.</param>
	/// <param name="maxChars">The most characters of the value to show (an escape counts as written). The ellipsis is added to that.</param>
	public static SqlCellView Preview(QueryCell cell, int maxChars = DefaultMaxChars)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(maxChars, 1);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(maxChars, MaxAllowedChars);

		if (cell.Text is not { } text)
			return new SqlCellView(NullText, SqlCellKind.Null, IsCut: false);

		return Render(text, cell.IsTruncated, maxChars, keepLayout: false);
	}

	/// <summary>
	/// Makes the text of a definition, which has lines, safe to read: the line breaks and the tabs stay as they are, because the definition of a view is unreadable without them, and
	/// every other character that cannot be seen is written out, as <see cref="Preview"/> does, so that a definition cannot hide what it says from the person who reads it.
	/// </summary>
	/// <param name="text">The text, as the server wrote it.</param>
	/// <param name="maxChars">The most characters to show (an escape counts as written). The ellipsis is added to that.</param>
	public static SqlCellView PreviewLines(string text, int maxChars = MaxAllowedLinesChars)
	{
		ArgumentNullException.ThrowIfNull(text);
		ArgumentOutOfRangeException.ThrowIfLessThan(maxChars, 1);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(maxChars, MaxAllowedLinesChars);

		return Render(text, isTruncated: false, maxChars, keepLayout: true);
	}

	private static SqlCellView Render(string text, bool isTruncated, int maxChars, bool keepLayout)
	{
		StringBuilder builder = new(Math.Min(text.Length, maxChars) + 1);
		int index = 0;

		while (index < text.Length)
		{
			string? escape = Escape(text, index, keepLayout, out int consumed);
			int width = escape?.Length ?? consumed;

			// What does not fit whole is not shown in part: half an escape, or half of a pair of surrogates, is nothing that a person can read.
			if (builder.Length + width > maxChars)
				break;

			if (escape is not null)
				builder.Append(escape);
			else
				builder.Append(text, index, consumed);

			index += consumed;
		}

		bool cut = index < text.Length || isTruncated;

		if (cut)
			builder.Append(Ellipsis);

		return new SqlCellView(builder.ToString(), SqlCellKind.Value, cut);
	}

	/// <returns>The escape for the character at <paramref name="index"/>, or <see langword="null"/> when it is shown as it is.</returns>
	private static string? Escape(string text, int index, bool keepLayout, out int consumed)
	{
		char c = text[index];

		consumed = 1;

		switch (c)
		{
			case '\n':
				return keepLayout ? null : "\\n";

			case '\r':
				return keepLayout ? null : "\\r";

			case '\t':
				return keepLayout ? null : "\\t";
		}

		if (char.IsHighSurrogate(c) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
			consumed = 2;

		// A character of the formatting category that is part of a supplementary pair (the tags of an emoji flag) is escaped like any other: it cannot be seen either.
		UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(text, index);

		if (category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Surrogate)
		{
			int codePoint = consumed is 2 ? char.ConvertToUtf32(c, text[index + 1]) : c;

			return string.Create(CultureInfo.InvariantCulture, $"\\u{{{codePoint:X4}}}");
		}

		return null;
	}
}
