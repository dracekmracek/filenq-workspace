// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers;
using System.Text;
using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases;

/// <summary>
/// How wide the columns of a result are, in characters, so that a grid can lay them out without measuring every cell: the widest of the name of the column and of the
/// cells in the first rows, kept between a minimum and a maximum. The rest of a long value is a click away; a column that was as wide as its widest value would push the
/// others off the screen.
/// </summary>
public static class SqlColumnWidths
{
	/// <summary>The narrowest column.</summary>
	public const int MinChars = 4;

	/// <summary>The widest column.</summary>
	public const int MaxChars = 48;

	/// <summary>How many rows are looked at: enough to see what the values are like, and never the whole result.</summary>
	public const int SampleRows = 100;

	/// <summary>The width of each column of <paramref name="set"/>.</summary>
	public static int[] Estimate(QueryResultSet set, int minChars = MinChars, int maxChars = MaxChars, int sampleRows = SampleRows)
	{
		ArgumentNullException.ThrowIfNull(set);
		ArgumentOutOfRangeException.ThrowIfLessThan(minChars, 1);
		ArgumentOutOfRangeException.ThrowIfLessThan(maxChars, minChars);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(maxChars, SqlCellText.MaxAllowedChars);
		ArgumentOutOfRangeException.ThrowIfNegative(sampleRows);

		int[] widths = new int[set.Columns.Count];

		for (int column = 0; column < widths.Length; column++)
			widths[column] = SqlCellText.Preview(new QueryCell(set.Columns[column].Name, IsTruncated: false), maxChars).Text.Length;

		int rows = Math.Min(sampleRows, set.Rows.Count);

		for (int row = 0; row < rows; row++)
		{
			IReadOnlyList<QueryCell> cells = set.Rows[row];

			for (int column = 0; column < widths.Length && column < cells.Count; column++)
				widths[column] = Math.Max(widths[column], SqlCellText.Preview(cells[column], maxChars).Text.Length);
		}

		for (int column = 0; column < widths.Length; column++)
			widths[column] = Math.Clamp(widths[column], minChars, maxChars);

		return widths;
	}
}

/// <summary>What a person copies from a result: the values themselves, not what the grid shows of them.</summary>
public static class SqlResultExport
{
	private const string RowSeparator = "\r\n";

	/// <summary>What makes a value need quotes.</summary>
	private static readonly SearchValues<char> s_needsQuotes = SearchValues.Create("\t\r\n\"");

	/// <summary>The value of a cell as the server printed it; nothing for NULL (a cell that is NULL pastes as an empty cell).</summary>
	public static string CellText(QueryCell cell)
		=> cell.Text ?? string.Empty;

	/// <summary>
	/// Rows as text that a spreadsheet pastes into cells: the values of a row separated by tabs, rows by line breaks. A value that holds a tab, a line break or a double quote
	/// is put in double quotes, with its own double quotes doubled, as a spreadsheet writes and reads them; NULL is an empty cell.
	/// </summary>
	/// <param name="set">The result.</param>
	/// <param name="rowIndexes">The rows to copy, in the order to copy them.</param>
	/// <param name="includeHeader">Whether the names of the columns are the first row.</param>
	/// <exception cref="ArgumentOutOfRangeException">A row index is not a row of the result.</exception>
	public static string ToTabSeparated(QueryResultSet set, IReadOnlyList<int> rowIndexes, bool includeHeader)
	{
		ArgumentNullException.ThrowIfNull(set);
		ArgumentNullException.ThrowIfNull(rowIndexes);

		foreach (int index in rowIndexes)
		{
			if ((uint)index >= (uint)set.Rows.Count)
				throw new ArgumentOutOfRangeException(nameof(rowIndexes), index, "A row to copy is not in the result.");
		}

		StringBuilder builder = new();
		bool first = true;

		if (includeHeader)
		{
			AppendRow(builder, set.Columns.Select(static column => column.Name));
			first = false;
		}

		foreach (int index in rowIndexes)
		{
			if (!first)
				builder.Append(RowSeparator);

			first = false;

			AppendRow(builder, set.Rows[index].Select(static cell => cell.Text ?? string.Empty));
		}

		return builder.ToString();
	}

	private static void AppendRow(StringBuilder builder, IEnumerable<string> fields)
	{
		bool first = true;

		foreach (string field in fields)
		{
			if (!first)
				builder.Append('\t');

			first = false;

			if (!field.AsSpan().ContainsAny(s_needsQuotes))
			{
				builder.Append(field);

				continue;
			}

			builder.Append('"').Append(field.Replace("\"", "\"\"", StringComparison.Ordinal)).Append('"');
		}
	}
}

/// <summary>What a person must be told next to a result, besides the rows.</summary>
[Flags]
public enum SqlResultNote
{
	None = 0,

	/// <summary>The server had more rows than the limit. The rest was not downloaded.</summary>
	RowsCut = 1,

	/// <summary>At least one value was longer than the limit and was cut.</summary>
	ValuesCut = 2,

	/// <summary>The request had more result sets than the limit. The rest was not downloaded.</summary>
	ResultSetsCut = 4,

	/// <summary>
	/// A limit stopped the request on the server while the connection could change data: whether the changes of the request were kept or rolled back depends on whether the
	/// server had finished when the stop arrived.
	/// </summary>
	StoppedAfterLimitWhileWritable = 8,

	/// <summary>No statement of the request returned columns: there are no rows to show, and the count of the changed rows, if there is one, is all there is.</summary>
	NoRowsReturned = 16,
}

/// <summary>Works out which notes go with a result.</summary>
public static class SqlResultNotes
{
	/// <summary>The notes for the result set that is shown.</summary>
	/// <param name="result">What the request returned.</param>
	/// <param name="shownSet">The index of the result set that the window shows, or a negative number or none when it shows none.</param>
	/// <param name="allowsWrites">Whether the connection could change data.</param>
	public static SqlResultNote For(QueryExecutionResult result, int shownSet, bool allowsWrites)
	{
		ArgumentNullException.ThrowIfNull(result);

		SqlResultNote notes = SqlResultNote.None;

		if (result.ResultSets.Count is 0)
			notes |= SqlResultNote.NoRowsReturned;

		if (result.ResultSetsTruncated)
			notes |= SqlResultNote.ResultSetsCut;

		if (allowsWrites && result.CanceledAfterLimit)
			notes |= SqlResultNote.StoppedAfterLimitWhileWritable;

		if ((uint)shownSet < (uint)result.ResultSets.Count)
		{
			QueryResultSet set = result.ResultSets[shownSet];

			if (set.RowsTruncated)
				notes |= SqlResultNote.RowsCut;

			if (set.HasTruncatedCells)
				notes |= SqlResultNote.ValuesCut;
		}

		return notes;
	}
}
