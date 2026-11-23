// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Sql.PostgreSql;
using System.Globalization;

namespace FilenQ.Databases.Tests;

/// <summary>What a window says about a page of a table: the notes next to the rows, and which rows the page holds.</summary>
[TestClass]
public sealed class TablePageNotesTests
{
	private static PostgreSqlTablePage Page(long offset, int pageSize, int rows, bool hasMore, PostgreSqlPageOrder order = PostgreSqlPageOrder.PrimaryKey, bool cut = false)
		=> new(
			new QueryResultSet
			{
				Columns = [new QueryColumn("id", "integer")],
				Rows = [.. Enumerable.Range(0, rows).Select(index => (IReadOnlyList<QueryCell>)[new QueryCell((offset + index + 1).ToString(CultureInfo.InvariantCulture), cut && index is 0)])],
				RowsTruncated = hasMore,
				HasTruncatedCells = cut,
			},
			offset,
			pageSize,
			order,
			order is PostgreSqlPageOrder.PrimaryKey ? ["id"] : [],
			TimeSpan.Zero);

	[TestMethod]
	public void A_page_that_holds_the_whole_table_in_key_order_has_nothing_to_say()
		=> Assert.AreEqual(TablePageNote.None, TablePageNotes.For(Page(0, 200, 12, hasMore: false)));

	[TestMethod]
	public void A_full_page_that_is_followed_by_more_has_nothing_to_say()
		=> Assert.AreEqual(TablePageNote.None, TablePageNotes.For(Page(200, 200, 200, hasMore: true)));

	[TestMethod]
	public void A_table_without_rows_is_said_to_be_empty()
		=> Assert.AreEqual(TablePageNote.TableEmpty, TablePageNotes.For(Page(0, 200, 0, hasMore: false)));

	[TestMethod]
	public void A_view_without_rows_is_empty_and_has_no_order_to_warn_about()
		=> Assert.AreEqual(TablePageNote.TableEmpty, TablePageNotes.For(Page(0, 200, 0, hasMore: false, PostgreSqlPageOrder.None)));

	[TestMethod]
	public void A_page_after_the_last_row_is_said_to_be_past_the_end_and_not_to_be_an_empty_table()
		=> Assert.AreEqual(TablePageNote.PastTheEnd, TablePageNotes.For(Page(400, 200, 0, hasMore: false)));

	[TestMethod]
	public void A_page_of_a_view_after_the_last_row_is_past_the_end_and_the_order_is_in_doubt()
		=> Assert.AreEqual(TablePageNote.PastTheEnd | TablePageNote.NoOrder, TablePageNotes.For(Page(400, 200, 0, hasMore: false, PostgreSqlPageOrder.None)));

	[TestMethod]
	public void A_value_that_was_cut_is_said_to_be_cut()
		=> Assert.AreEqual(TablePageNote.ValuesCut, TablePageNotes.For(Page(0, 200, 3, hasMore: false, cut: true)));

	[TestMethod]
	public void A_view_read_in_one_page_has_no_order_to_warn_about_because_there_is_no_second_page_to_overlap_with()
		=> Assert.AreEqual(TablePageNote.None, TablePageNotes.For(Page(0, 200, 30, hasMore: false, PostgreSqlPageOrder.None)));

	[TestMethod]
	public void A_first_page_of_a_view_that_is_followed_by_more_is_said_to_have_no_order()
		=> Assert.AreEqual(TablePageNote.NoOrder, TablePageNotes.For(Page(0, 200, 200, hasMore: true, PostgreSqlPageOrder.None)));

	[TestMethod]
	public void The_last_page_of_a_view_is_said_to_have_no_order_because_the_pages_before_it_could_overlap_with_it()
		=> Assert.AreEqual(TablePageNote.NoOrder, TablePageNotes.For(Page(200, 200, 40, hasMore: false, PostgreSqlPageOrder.None)));

	[TestMethod]
	public void A_table_with_a_key_is_never_said_to_have_no_order()
	{
		Assert.AreEqual(TablePageNote.None, TablePageNotes.For(Page(200, 200, 40, hasMore: false)));
		Assert.AreEqual(TablePageNote.None, TablePageNotes.For(Page(0, 200, 200, hasMore: true)));
	}

	[TestMethod]
	public void A_page_that_was_cut_short_by_the_width_of_the_rows_says_so()
		=> Assert.AreEqual(TablePageNote.CutShortByWidth, TablePageNotes.For(Page(0, 200, 31, hasMore: true)));

	[TestMethod]
	public void A_short_page_that_is_the_end_of_the_table_was_not_cut_short()
		=> Assert.AreEqual(TablePageNote.None, TablePageNotes.For(Page(0, 200, 31, hasMore: false)));

	[TestMethod]
	public void A_page_of_one_row_that_is_followed_by_more_is_cut_short_when_more_were_asked_for()
	{
		Assert.AreEqual(TablePageNote.CutShortByWidth, TablePageNotes.For(Page(0, 50, 1, hasMore: true)));
		Assert.AreEqual(TablePageNote.None, TablePageNotes.For(Page(0, 1, 1, hasMore: true)));
	}

	[TestMethod]
	public void The_notes_of_a_page_are_all_given_together()
		=> Assert.AreEqual(
			TablePageNote.ValuesCut | TablePageNote.NoOrder | TablePageNote.CutShortByWidth,
			TablePageNotes.For(Page(400, 200, 5, hasMore: true, PostgreSqlPageOrder.None, cut: true)));

	[TestMethod]
	public void The_rows_of_a_page_are_counted_from_one_after_the_rows_before_it()
	{
		Assert.AreEqual(new TablePageRange(1, 12), TablePageNotes.RowsOf(Page(0, 200, 12, hasMore: false)));
		Assert.AreEqual(new TablePageRange(201, 400), TablePageNotes.RowsOf(Page(200, 200, 200, hasMore: true)));
		Assert.AreEqual(new TablePageRange(1_001, 1_003), TablePageNotes.RowsOf(Page(1_000, 200, 3, hasMore: false)));
		Assert.AreEqual(new TablePageRange(8, 8), TablePageNotes.RowsOf(Page(7, 1, 1, hasMore: true)));
	}

	[TestMethod]
	public void A_page_without_rows_holds_no_numbers_at_all()
	{
		Assert.IsNull(TablePageNotes.RowsOf(Page(0, 200, 0, hasMore: false)));
		Assert.IsNull(TablePageNotes.RowsOf(Page(400, 200, 0, hasMore: false)));
	}

	[TestMethod]
	public void A_page_that_is_not_there_is_refused()
	{
		_ = Assert.ThrowsExactly<ArgumentNullException>(() => TablePageNotes.For(null!));
		_ = Assert.ThrowsExactly<ArgumentNullException>(() => TablePageNotes.RowsOf(null!));
	}
}
