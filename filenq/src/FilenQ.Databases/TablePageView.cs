// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases;

/// <summary>What a person must be told next to a page of a table, besides its rows.</summary>
[Flags]
public enum TablePageNote
{
	None = 0,

	/// <summary>At least one value was longer than the limit and was cut.</summary>
	ValuesCut = 1,

	/// <summary>
	/// The rows are in no order that the server promises, and the table is read in more than one page: when rows change between two pages, one can be shown twice or not at all.
	/// </summary>
	NoOrder = 2,

	/// <summary>The table has no rows.</summary>
	TableEmpty = 4,

	/// <summary>The page starts after the last row: rows were removed since the page before was read.</summary>
	PastTheEnd = 8,

	/// <summary>
	/// The page holds fewer rows than were asked for although the table has more: the rows are so wide that the budget of characters ran out. The next page continues where this
	/// one ends, so no row is skipped.
	/// </summary>
	CutShortByWidth = 16,
}

/// <summary>The numbers, counted from one, of the first and the last row that a page holds.</summary>
public readonly record struct TablePageRange(long First, long Last);

/// <summary>Works out what a window says about a page of a table.</summary>
public static class TablePageNotes
{
	/// <summary>The notes for a page.</summary>
	public static TablePageNote For(PostgreSqlTablePage page)
	{
		ArgumentNullException.ThrowIfNull(page);

		TablePageNote notes = TablePageNote.None;
		int rows = page.Result.Rows.Count;

		if (page.Result.HasTruncatedCells)
			notes |= TablePageNote.ValuesCut;

		if (page.Order is PostgreSqlPageOrder.None && (page.Offset > 0 || page.HasMore))
			notes |= TablePageNote.NoOrder;

		if (rows is 0)
			notes |= page.Offset > 0 ? TablePageNote.PastTheEnd : TablePageNote.TableEmpty;

		if (page.HasMore && rows < page.PageSize)
			notes |= TablePageNote.CutShortByWidth;

		return notes;
	}

	/// <summary>The rows the page holds, as numbers counted from one; <see langword="null"/> for a page without rows.</summary>
	public static TablePageRange? RowsOf(PostgreSqlTablePage page)
	{
		ArgumentNullException.ThrowIfNull(page);

		int rows = page.Result.Rows.Count;

		return rows is 0 ? null : new TablePageRange(page.Offset + 1, page.Offset + rows);
	}
}
