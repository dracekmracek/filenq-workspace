// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Sql.PostgreSql;

/// <summary>How the rows of a page of a relation are ordered.</summary>
public enum PostgreSqlPageOrder
{
	/// <summary>By the columns of the primary key, in the order of the key. Pages follow one another without a gap or an overlap as long as the rows do not change.</summary>
	PrimaryKey,

	/// <summary>
	/// In no order that the server promises: the relation has no primary key, which is the case of every view, materialized view and foreign table. When rows change between two pages, a row can
	/// be shown twice or not at all.
	/// </summary>
	None,
}

/// <summary>One page of the rows of a relation, read by <see cref="PostgreSqlSession.ReadTablePageAsync"/>.</summary>
/// <param name="Result">The columns of the relation and the rows of the page, with the cell bounds of <see cref="QueryLimits"/>. <see cref="QueryResultSet.RowsTruncated"/> is true when the server had a row after the last one.</param>
/// <param name="Offset">The number of rows that come before the page.</param>
/// <param name="PageSize">The number of rows that were asked for. A page can hold fewer when the relation ends, and also when the rows are so wide that the budget of <see cref="QueryLimits.MaxTotalCellCharacters"/> is spent first.</param>
/// <param name="Order">How the rows are ordered.</param>
/// <param name="OrderColumns">The columns of the primary key, in the order of the key, when <paramref name="Order"/> is <see cref="PostgreSqlPageOrder.PrimaryKey"/>; empty otherwise.</param>
/// <param name="Elapsed">How long the server and the network took, connecting included.</param>
public sealed record PostgreSqlTablePage(QueryResultSet Result, long Offset, int PageSize, PostgreSqlPageOrder Order, IReadOnlyList<string> OrderColumns, TimeSpan Elapsed)
{
	/// <summary>Whether the relation has rows after this page, as far as the server said when it was read.</summary>
	public bool HasMore => Result.RowsTruncated;

	/// <summary>
	/// The offset of the page that follows. It is the offset plus the rows this page holds and not plus <see cref="PageSize"/>: a page that was cut short by the budget of characters has fewer rows, and
	/// the page that starts <see cref="PageSize"/> rows further would skip the ones in between.
	/// </summary>
	public long NextOffset => Offset + Result.Rows.Count;
}

/// <summary>The bounds of a page of a relation.</summary>
public static class PostgreSqlTablePageLimits
{
	/// <summary>The most rows one page holds, which is also what a request of a person keeps by default.</summary>
	public const int MaxPageSize = 1_000;

	/// <summary>The page size a window starts with.</summary>
	public const int DefaultPageSize = 200;

	/// <summary>The furthest offset that is asked for. A relation has fewer rows than this, so a page at it is empty.</summary>
	public const long MaxOffset = 1_000_000_000_000_000L;
}
