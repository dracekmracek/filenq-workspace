// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases.Tests;

/// <summary>How wide the columns of a result are, what is copied from it, and what a person is told next to it.</summary>
[TestClass]
public sealed class SqlResultViewTests
{
	private static QueryResultSet Set(string[] columns, params string?[][] rows)
		=> SqlTestResults.Set(columns, rows);

	[TestMethod]
	public void A_column_is_as_wide_as_its_widest_cell_or_its_name()
	{
		QueryResultSet set = Set(["id", "description"], ["1", "short"], ["22", "a longer description"], ["333", null]);

		CollectionAssert.AreEqual(new[] { 4, 20 }, SqlColumnWidths.Estimate(set), "id: the minimum of four; description: the longer value");

		QueryResultSet named = Set(["a_rather_long_name", "n"], ["1", "2"]);

		CollectionAssert.AreEqual(new[] { 18, 4 }, SqlColumnWidths.Estimate(named), "the name counts");
	}

	[TestMethod]
	public void A_column_is_never_narrower_than_the_minimum_nor_wider_than_the_maximum()
	{
		QueryResultSet set = Set(["a", "b"], ["x", new string('y', 500)]);

		CollectionAssert.AreEqual(new[] { SqlColumnWidths.MinChars, SqlColumnWidths.MaxChars }, SqlColumnWidths.Estimate(set));
		CollectionAssert.AreEqual(new[] { 2, 6 }, SqlColumnWidths.Estimate(set, minChars: 2, maxChars: 6));
	}

	[TestMethod]
	public void A_value_that_is_cut_counts_as_much_as_it_shows_and_a_long_name_is_clamped_too()
	{
		QueryResultSet set = Set([new string('n', 100)], ["x"]);

		Assert.AreEqual(SqlColumnWidths.MaxChars, SqlColumnWidths.Estimate(set)[0]);
	}

	[TestMethod]
	public void Null_is_as_wide_as_its_marker_and_what_is_escaped_is_as_wide_as_it_is_shown()
	{
		QueryResultSet nulls = Set(["abcdefghij"], new string?[] { null });

		Assert.AreEqual(10, SqlColumnWidths.Estimate(nulls, minChars: 1)[0]);
		Assert.AreEqual(4, SqlColumnWidths.Estimate(Set(["a"], new string?[] { null }), minChars: 1)[0], "NULL is four characters");
		Assert.AreEqual(2, SqlColumnWidths.Estimate(Set(["a"], ["\n"]), minChars: 1)[0], "an escape of a line break is two");
		Assert.AreEqual(8, SqlColumnWidths.Estimate(Set(["a"], ["\u202E"]), minChars: 1)[0], "an escape of a code is eight");
	}

	[TestMethod]
	public void Only_the_first_rows_are_looked_at()
	{
		string[][] rows = [.. Enumerable.Range(0, SqlColumnWidths.SampleRows).Select(static _ => new[] { "x" }), [new string('y', 30)]];
		QueryResultSet set = Set(["c"], rows);

		Assert.AreEqual(SqlColumnWidths.MinChars, SqlColumnWidths.Estimate(set)[0], "the long value is in row 101");
		Assert.AreEqual(30, SqlColumnWidths.Estimate(set, sampleRows: SqlColumnWidths.SampleRows + 1)[0]);
		Assert.AreEqual(30, SqlColumnWidths.Estimate(Set(["c"], [new string('y', 30)]), sampleRows: 1)[0]);
		Assert.AreEqual(SqlColumnWidths.MinChars, SqlColumnWidths.Estimate(Set(["c"], ["x"], [new string('y', 30)]), sampleRows: 1)[0]);
	}

	[TestMethod]
	public void A_result_without_rows_is_as_wide_as_its_names_and_a_result_without_columns_has_no_widths()
	{
		CollectionAssert.AreEqual(new[] { 5, 4 }, SqlColumnWidths.Estimate(Set(["count", "n"])));
		Assert.IsEmpty(SqlColumnWidths.Estimate(Set([])));
		CollectionAssert.AreEqual(new[] { 4 }, SqlColumnWidths.Estimate(Set(["c"], ["x"]), sampleRows: 0));
	}

	[TestMethod]
	public void A_row_with_fewer_cells_than_there_are_columns_does_not_stop_the_estimate()
	{
		QueryResultSet set = new()
		{
			Columns = [new QueryColumn("a", "text"), new QueryColumn("b", "text")],
			Rows = [[new QueryCell("only one cell here", false)], [new QueryCell("x", false), new QueryCell("0123456789", false)]],
		};

		CollectionAssert.AreEqual(new[] { 18, 10 }, SqlColumnWidths.Estimate(set));
	}

	[TestMethod]
	public void A_row_with_more_cells_than_there_are_columns_does_not_stop_the_estimate_either()
	{
		QueryResultSet set = new()
		{
			Columns = [new QueryColumn("a", "text")],
			Rows = [[new QueryCell("x", false), new QueryCell("extra and long", false)]],
		};

		CollectionAssert.AreEqual(new[] { 4 }, SqlColumnWidths.Estimate(set));
	}

	[TestMethod]
	public void The_widths_are_asked_for_with_numbers_that_make_sense()
	{
		QueryResultSet set = Set(["a"], ["x"]);

		_ = Assert.Throws<ArgumentNullException>(() => SqlColumnWidths.Estimate(null!));
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => SqlColumnWidths.Estimate(set, minChars: 0));
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => SqlColumnWidths.Estimate(set, minChars: 5, maxChars: 4));
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => SqlColumnWidths.Estimate(set, maxChars: SqlCellText.MaxAllowedChars + 1));
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => SqlColumnWidths.Estimate(set, sampleRows: -1));
		CollectionAssert.AreEqual(new[] { 5 }, SqlColumnWidths.Estimate(Set(["abc"], ["x"]), minChars: 5, maxChars: 5));
		CollectionAssert.AreEqual(new[] { SqlCellText.MaxAllowedChars }, SqlColumnWidths.Estimate(Set(["a"], [new string('x', 20_000)]), minChars: 1, maxChars: SqlCellText.MaxAllowedChars));
	}

	[TestMethod]
	public void What_a_cell_copies_is_the_value_itself_and_nothing_for_null()
	{
		Assert.AreEqual("a\nb\u202E", SqlResultExport.CellText(new QueryCell("a\nb\u202E", false)), "not the preview");
		Assert.AreEqual(string.Empty, SqlResultExport.CellText(new QueryCell(null, false)));
		Assert.AreEqual("NULL", SqlResultExport.CellText(new QueryCell("NULL", false)), "the text NULL is a value");
		Assert.AreEqual("cut", SqlResultExport.CellText(new QueryCell("cut", true)), "what was read is what is copied");
	}

	[TestMethod]
	public void Rows_are_copied_in_the_order_asked_for_with_tabs_between_cells_and_line_breaks_between_rows()
	{
		QueryResultSet set = Set(["id", "name"], ["1", "ann"], ["2", "bob"], ["3", "cyd"]);

		Assert.AreEqual("3\tcyd\r\n1\tann", SqlResultExport.ToTabSeparated(set, [2, 0], includeHeader: false));
		Assert.AreEqual("id\tname\r\n2\tbob", SqlResultExport.ToTabSeparated(set, [1], includeHeader: true));
		Assert.AreEqual("2\tbob\r\n2\tbob", SqlResultExport.ToTabSeparated(set, [1, 1], includeHeader: false), "a row asked for twice is copied twice");
	}

	[TestMethod]
	public void There_is_no_separator_after_the_last_row()
	{
		QueryResultSet set = Set(["a"], ["1"], ["2"]);

		Assert.AreEqual("1\r\n2", SqlResultExport.ToTabSeparated(set, [0, 1], includeHeader: false));
		Assert.IsFalse(SqlResultExport.ToTabSeparated(set, [0, 1], includeHeader: true).EndsWith('\n'));
	}

	[TestMethod]
	public void No_rows_gives_nothing_or_the_header_alone()
	{
		QueryResultSet set = Set(["a", "b"], ["1", "2"]);

		Assert.AreEqual(string.Empty, SqlResultExport.ToTabSeparated(set, [], includeHeader: false));
		Assert.AreEqual("a\tb", SqlResultExport.ToTabSeparated(set, [], includeHeader: true));
	}

	[TestMethod]
	public void Null_is_an_empty_cell_and_an_empty_value_is_one_too()
	{
		QueryResultSet set = Set(["a", "b", "c"], [null, "", "x"], ["y", null, null]);

		Assert.AreEqual("\t\tx\r\ny\t\t", SqlResultExport.ToTabSeparated(set, [0, 1], includeHeader: false));
	}

	[TestMethod]
	[DataRow("a\tb", "\"a\tb\"")]
	[DataRow("a\nb", "\"a\nb\"")]
	[DataRow("a\rb", "\"a\rb\"")]
	[DataRow("a\r\nb", "\"a\r\nb\"")]
	[DataRow("say \"hi\"", "\"say \"\"hi\"\"\"")]
	[DataRow("\"", "\"\"\"\"")]
	[DataRow("plain", "plain")]
	[DataRow("it's, fine; ok", "it's, fine; ok")]
	[DataRow("back\\slash", "back\\slash")]
	public void A_value_with_a_tab_a_line_break_or_a_quote_is_quoted_as_a_spreadsheet_writes_and_reads_it(string value, string expected)
	{
		QueryResultSet set = Set(["v"], [value]);

		Assert.AreEqual(expected, SqlResultExport.ToTabSeparated(set, [0], includeHeader: false));
	}

	[TestMethod]
	public void The_names_of_the_columns_are_quoted_in_the_same_way()
	{
		QueryResultSet set = Set(["a\tb", "c\"d", "e"], ["1", "2", "3"]);

		Assert.AreEqual("\"a\tb\"\t\"c\"\"d\"\te\r\n1\t2\t3", SqlResultExport.ToTabSeparated(set, [0], includeHeader: true));
	}

	[TestMethod]
	public void A_row_that_is_not_in_the_result_is_refused_and_nothing_is_copied()
	{
		QueryResultSet set = Set(["a"], ["1"], ["2"]);

		_ = Assert.Throws<ArgumentOutOfRangeException>(() => SqlResultExport.ToTabSeparated(set, [2], includeHeader: false));
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => SqlResultExport.ToTabSeparated(set, [-1], includeHeader: false));
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => SqlResultExport.ToTabSeparated(set, [0, 5], includeHeader: true), "one bad index among good ones is refused as a whole");
		_ = Assert.Throws<ArgumentNullException>(() => SqlResultExport.ToTabSeparated(null!, [0], includeHeader: false));
		_ = Assert.Throws<ArgumentNullException>(() => SqlResultExport.ToTabSeparated(set, null!, includeHeader: false));
	}

	[TestMethod]
	public void A_large_result_is_copied_whole_and_in_order()
	{
		string[][] rows = [.. Enumerable.Range(0, 1000).Select(static index => new[] { index.ToString(System.Globalization.CultureInfo.InvariantCulture), "v" })];
		QueryResultSet set = Set(["n", "t"], rows);

		string text = SqlResultExport.ToTabSeparated(set, [.. Enumerable.Range(0, 1000)], includeHeader: true);
		string[] lines = text.Split("\r\n");

		Assert.HasCount(1001, lines);
		Assert.AreEqual("n\tt", lines[0]);
		Assert.AreEqual("999\tv", lines[1000]);
	}

	[TestMethod]
	public void A_result_that_has_nothing_to_note_has_no_notes()
	{
		QueryExecutionResult result = SqlTestResults.Table(["a"], ["1"]);

		Assert.AreEqual(SqlResultNote.None, SqlResultNotes.For(result, 0, allowsWrites: false));
		Assert.AreEqual(SqlResultNote.None, SqlResultNotes.For(result, 0, allowsWrites: true));
	}

	[TestMethod]
	public void A_request_that_returned_no_columns_says_so()
	{
		QueryExecutionResult result = new([], false, TimeSpan.Zero) { RowsAffected = 3 };

		Assert.AreEqual(SqlResultNote.NoRowsReturned, SqlResultNotes.For(result, 0, allowsWrites: true));
		Assert.AreEqual(SqlResultNote.NoRowsReturned, SqlResultNotes.For(result, -1, allowsWrites: false));
	}

	[TestMethod]
	public void Rows_that_were_cut_are_noted_for_the_result_set_that_is_shown_and_not_for_another()
	{
		QueryResultSet cut = new() { Columns = [new QueryColumn("a", "text")], Rows = [], RowsTruncated = true };
		QueryResultSet whole = Set(["a"], ["1"]);
		QueryExecutionResult result = new([whole, cut], false, TimeSpan.Zero);

		Assert.AreEqual(SqlResultNote.None, SqlResultNotes.For(result, 0, allowsWrites: false));
		Assert.AreEqual(SqlResultNote.RowsCut, SqlResultNotes.For(result, 1, allowsWrites: false));
		Assert.AreEqual(SqlResultNote.None, SqlResultNotes.For(result, 2, allowsWrites: false), "none is shown");
		Assert.AreEqual(SqlResultNote.None, SqlResultNotes.For(result, -1, allowsWrites: false), "none is shown");
	}

	[TestMethod]
	public void Values_that_were_cut_are_noted_for_the_result_set_that_is_shown()
	{
		QueryResultSet cells = new() { Columns = [new QueryColumn("a", "text")], Rows = [[new QueryCell("x", true)]], HasTruncatedCells = true };
		QueryExecutionResult result = new([Set(["a"], ["1"]), cells], false, TimeSpan.Zero);

		Assert.AreEqual(SqlResultNote.None, SqlResultNotes.For(result, 0, allowsWrites: false));
		Assert.AreEqual(SqlResultNote.ValuesCut, SqlResultNotes.For(result, 1, allowsWrites: false));
	}

	[TestMethod]
	public void Rows_and_values_cut_together_are_both_noted()
	{
		QueryResultSet both = new() { Columns = [new QueryColumn("a", "text")], Rows = [[new QueryCell("x", true)]], RowsTruncated = true, HasTruncatedCells = true };
		QueryExecutionResult result = new([both], false, TimeSpan.Zero);

		Assert.AreEqual(SqlResultNote.RowsCut | SqlResultNote.ValuesCut, SqlResultNotes.For(result, 0, allowsWrites: false));
	}

	[TestMethod]
	public void Result_sets_that_were_cut_are_noted_whatever_is_shown()
	{
		QueryExecutionResult result = new([Set(["a"], ["1"])], ResultSetsTruncated: true, TimeSpan.Zero);

		Assert.AreEqual(SqlResultNote.ResultSetsCut, SqlResultNotes.For(result, 0, allowsWrites: false));
		Assert.AreEqual(SqlResultNote.ResultSetsCut, SqlResultNotes.For(result, 5, allowsWrites: false));
	}

	[TestMethod]
	public void A_limit_that_stopped_a_request_that_could_change_data_is_noted_with_what_that_means_and_a_read_only_request_is_not()
	{
		QueryResultSet cut = new() { Columns = [new QueryColumn("a", "text")], Rows = [], RowsTruncated = true };
		QueryExecutionResult byRows = new([cut], false, TimeSpan.Zero);
		QueryExecutionResult bySets = new([Set(["a"], ["1"])], true, TimeSpan.Zero);

		Assert.AreEqual(SqlResultNote.RowsCut | SqlResultNote.StoppedAfterLimitWhileWritable, SqlResultNotes.For(byRows, 0, allowsWrites: true));
		Assert.AreEqual(SqlResultNote.RowsCut, SqlResultNotes.For(byRows, 0, allowsWrites: false));
		Assert.AreEqual(SqlResultNote.ResultSetsCut | SqlResultNote.StoppedAfterLimitWhileWritable, SqlResultNotes.For(bySets, 0, allowsWrites: true));
		Assert.AreEqual(SqlResultNote.ResultSetsCut, SqlResultNotes.For(bySets, 0, allowsWrites: false));
	}

	[TestMethod]
	public void A_limit_that_stopped_a_result_set_that_is_not_shown_is_still_noted_for_a_connection_that_could_change_data()
	{
		QueryResultSet cut = new() { Columns = [new QueryColumn("a", "text")], Rows = [], RowsTruncated = true };
		QueryExecutionResult result = new([Set(["a"], ["1"]), cut], false, TimeSpan.Zero);

		Assert.AreEqual(SqlResultNote.StoppedAfterLimitWhileWritable, SqlResultNotes.For(result, 0, allowsWrites: true), "the stop concerns the request, whichever set is shown");
		Assert.AreEqual(SqlResultNote.None, SqlResultNotes.For(result, 0, allowsWrites: false));
	}

	[TestMethod]
	public void The_notes_are_asked_for_a_result()
	{
		_ = Assert.Throws<ArgumentNullException>(() => SqlResultNotes.For(null!, 0, allowsWrites: false));
	}
}
