// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases.Tests;

/// <summary>
/// How a cell of a result is shown in a grid. A value comes from a database and can hold anything, so what cannot be seen is written out, and a value cannot make a row taller
/// or look like something it is not.
/// </summary>
[TestClass]
public sealed class SqlCellTextTests
{
	private const string Cut = "\u2026";

	private static SqlCellView Preview(string? text, int maxChars = SqlCellText.DefaultMaxChars, bool truncated = false)
		=> SqlCellText.Preview(new QueryCell(text, truncated), maxChars);

	[TestMethod]
	public void NULL_is_shown_as_a_marker_that_is_a_kind_of_its_own()
	{
		SqlCellView view = Preview(null);

		Assert.AreEqual(new SqlCellView("NULL", SqlCellKind.Null, IsCut: false), view);
		Assert.AreEqual(SqlCellText.NullText, view.Text);
	}

	[TestMethod]
	public void The_text_NULL_is_a_value_and_not_a_NULL()
	{
		Assert.AreEqual(new SqlCellView("NULL", SqlCellKind.Value, IsCut: false), Preview("NULL"));
		Assert.AreNotEqual(Preview(null), Preview("NULL"));
	}

	[TestMethod]
	public void A_cell_that_is_null_says_nothing_of_having_been_cut()
	{
		Assert.IsFalse(Preview(null, truncated: true).IsCut, "there is nothing to cut in NULL");
	}

	[TestMethod]
	[DataRow("")]
	[DataRow("plain")]
	[DataRow("příliš žluťoučký kůň úpěl ďábelské ódy")]
	[DataRow("日本語のテキスト")]
	[DataRow("C:\\Users\\app\\file.txt")]
	[DataRow("\"quoted\" 'text' <b>&amp;</b>")]
	[DataRow("\U0001F600 emoji")]
	[DataRow("e\u0301 combining")]
	[DataRow("\u00A0no-break space")]
	public void Text_that_can_be_seen_is_shown_as_it_is_and_is_not_cut(string text)
	{
		SqlCellView view = Preview(text);

		Assert.AreEqual(new SqlCellView(text, SqlCellKind.Value, IsCut: false), view);
	}

	[TestMethod]
	public void A_soft_hyphen_is_formatting_and_is_written_out_like_any_other()
	{
		Assert.AreEqual("a\\u{00AD}b", Preview("a\u00ADb").Text);
	}

	[TestMethod]
	public void A_line_break_a_carriage_return_and_a_tab_are_written_as_what_they_are()
	{
		Assert.AreEqual("one\\ntwo\\r\\nthree\\tfour", Preview("one\ntwo\r\nthree\tfour").Text);
	}

	[TestMethod]
	[DataRow("\u0000", "\\u{0000}")]
	[DataRow("\u0007", "\\u{0007}")]
	[DataRow("\u001B", "\\u{001B}")]
	[DataRow("\u007F", "\\u{007F}")]
	[DataRow("\u0085", "\\u{0085}")]
	[DataRow("\u009F", "\\u{009F}")]
	[DataRow("\u200B", "\\u{200B}")]
	[DataRow("\u200D", "\\u{200D}")]
	[DataRow("\u2028", "\\u{2028}")]
	[DataRow("\u2029", "\\u{2029}")]
	[DataRow("\u202A", "\\u{202A}")]
	[DataRow("\u202E", "\\u{202E}")]
	[DataRow("\u2066", "\\u{2066}")]
	[DataRow("\u2069", "\\u{2069}")]
	[DataRow("\u061C", "\\u{061C}")]
	[DataRow("\uFEFF", "\\u{FEFF}")]
	public void A_character_that_cannot_be_seen_or_that_turns_the_text_around_it_is_written_as_its_code(string character, string expected)
	{
		Assert.AreEqual($"a{expected}b", Preview($"a{character}b").Text);
	}

	[TestMethod]
	public void A_value_that_looks_like_something_else_by_turning_around_is_shown_with_the_turn_visible()
	{
		// "txt.exe" written so that it looks like "exe.txt" on a screen that honours the override.
		Assert.AreEqual("report\\u{202E}fdp.exe", Preview("report\u202Efdp.exe").Text);
	}

	[TestMethod]
	public void A_lone_surrogate_is_written_as_its_code_and_a_pair_is_shown_as_the_character_it_makes()
	{
		Assert.AreEqual("a\\u{D800}b", Preview("a\uD800b").Text, "a high surrogate that is not followed by a low one");
		Assert.AreEqual("a\\u{DC00}b", Preview("a\uDC00b").Text, "a low surrogate that is not preceded by a high one");
		Assert.AreEqual("a\\u{D800}", Preview("a\uD800").Text, "a high surrogate at the end");
		Assert.AreEqual("a\U0001F600b", Preview("a\U0001F600b").Text, "a pair is one character");
	}

	[TestMethod]
	public void A_character_of_the_tag_block_that_is_a_pair_of_surrogates_is_written_by_its_code_point()
	{
		// U+E0067 is a tag letter that follows an emoji flag. It is formatting and cannot be seen, and it is two UTF-16 characters.
		Assert.AreEqual("\U0001F3F4\\u{E0067}", Preview("\U0001F3F4\U000E0067").Text);
	}

	[TestMethod]
	public void A_code_point_above_the_basic_plane_is_written_with_all_its_digits()
	{
		Assert.AreEqual("\\u{E0001}", Preview("\U000E0001").Text, "the language tag, a formatting character");
		Assert.AreEqual("\\u{E007F}", Preview("\U000E007F").Text, "the tag that cancels the others");
	}

	[TestMethod]
	public void A_text_that_fits_exactly_is_not_cut()
	{
		SqlCellView view = Preview("abcde", maxChars: 5);

		Assert.AreEqual(new SqlCellView("abcde", SqlCellKind.Value, IsCut: false), view);
	}

	[TestMethod]
	public void A_text_that_is_longer_is_cut_and_ends_with_an_ellipsis_that_is_not_counted()
	{
		SqlCellView view = Preview("abcdef", maxChars: 5);

		Assert.AreEqual(new SqlCellView("abcde" + Cut, SqlCellKind.Value, IsCut: true), view);
	}

	[TestMethod]
	public void A_cell_that_the_result_cut_when_it_was_read_ends_with_an_ellipsis_though_what_is_left_fits()
	{
		SqlCellView view = Preview("short", truncated: true);

		Assert.AreEqual(new SqlCellView("short" + Cut, SqlCellKind.Value, IsCut: true), view);
	}

	[TestMethod]
	public void A_cell_that_was_cut_twice_has_one_ellipsis()
	{
		SqlCellView view = Preview("abcdef", maxChars: 3, truncated: true);

		Assert.AreEqual("abc" + Cut, view.Text);
		Assert.IsTrue(view.IsCut);
	}

	[TestMethod]
	public void An_escape_counts_as_it_is_written_and_is_never_cut_in_two()
	{
		Assert.AreEqual("ab" + Cut, Preview("ab\ncd", maxChars: 3).Text, "the escape of the line break takes two characters and one is left");
		Assert.AreEqual("ab\\n" + Cut, Preview("ab\ncd", maxChars: 4).Text, "the escape fits whole");
		Assert.AreEqual("a" + Cut, Preview("a\u202Eb", maxChars: 7).Text, "\\u{202E} takes eight characters and seven are left");
		Assert.AreEqual("a\\u{202E}" + Cut, Preview("a\u202Eb", maxChars: 9).Text, "and fits when nine are");
		Assert.AreEqual("\\n", Preview("\n", maxChars: 2).Text);
		Assert.IsFalse(Preview("\n", maxChars: 2).IsCut);
	}

	[TestMethod]
	public void A_pair_of_surrogates_is_never_cut_in_two()
	{
		Assert.AreEqual("a" + Cut, Preview("a\U0001F600", maxChars: 2).Text, "the pair takes two characters and one is left");
		Assert.AreEqual("a\U0001F600", Preview("a\U0001F600", maxChars: 3).Text);
		Assert.IsFalse(Preview("a\U0001F600", maxChars: 3).IsCut);
	}

	[TestMethod]
	public void A_lone_surrogate_that_would_be_the_last_character_is_written_whole_or_not_at_all()
	{
		Assert.AreEqual("ab" + Cut, Preview("ab\uD800", maxChars: 5).Text);
		Assert.AreEqual("ab\\u{D800}", Preview("ab\uD800", maxChars: 10).Text);
	}

	[TestMethod]
	public void A_text_that_cannot_start_to_fit_gives_just_the_ellipsis()
	{
		SqlCellView view = Preview("\u202E", maxChars: 3);

		Assert.AreEqual(new SqlCellView(Cut, SqlCellKind.Value, IsCut: true), view);
	}

	[TestMethod]
	public void The_preview_never_holds_a_line_break_or_anything_that_cannot_be_seen_whatever_the_value_is()
	{
		string everything = string.Concat(Enumerable.Range(0, 0x3000).Select(static code => (char)code)) + "\U0001F600\U000E0067\uD800\uDC00x\uDC00";

		SqlCellView view = Preview(everything, maxChars: SqlCellText.MaxAllowedChars);

		foreach (char c in view.Text)
		{
			UnicodeCategory category = char.GetUnicodeCategory(c);

			Assert.IsFalse(category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator,
				$"U+{(int)c:X4} is shown as it is");
		}

		Assert.DoesNotContain('\n', view.Text);
		Assert.DoesNotContain('\r', view.Text);
	}

	[TestMethod]
	public void A_value_of_the_largest_size_that_a_cell_has_is_shown_in_the_size_that_was_asked_for()
	{
		string text = new('x', 4096);

		SqlCellView view = Preview(text, maxChars: SqlCellText.MaxAllowedChars);

		Assert.AreEqual(text, view.Text);
		Assert.IsFalse(view.IsCut);
		Assert.AreEqual(200 + 1, Preview(text).Text.Length, "the default is 200 characters and an ellipsis");
	}

	[TestMethod]
	[DataRow(0)]
	[DataRow(-1)]
	[DataRow(SqlCellText.MaxAllowedChars + 1)]
	public void A_size_that_is_not_one_is_refused(int maxChars)
	{
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => Preview("x", maxChars));
	}

	[TestMethod]
	[DataRow(1)]
	[DataRow(SqlCellText.MaxAllowedChars)]
	public void The_smallest_and_the_largest_size_are_accepted(int maxChars)
	{
		Assert.AreEqual("x", Preview("x", maxChars).Text);
	}

	[TestMethod]
	public void A_size_of_one_shows_one_character_of_a_longer_text_and_an_ellipsis()
	{
		Assert.AreEqual("a" + Cut, Preview("abc", maxChars: 1).Text);
	}

	[TestMethod]
	public void A_backslash_is_left_alone_which_is_why_the_details_of_a_cell_show_the_value_as_it_is()
	{
		Assert.AreEqual("a\\nb", Preview("a\\nb").Text, "the two characters backslash and n look like the escape of a line break");
		Assert.AreEqual("a\\nb", Preview("a\nb").Text);
	}

	[TestMethod]
	public void A_definition_keeps_its_lines_and_its_tabs_because_it_cannot_be_read_without_them()
	{
		const string definition = "SELECT a,\r\n\tb\nFROM t";

		SqlCellView view = SqlCellText.PreviewLines(definition);

		Assert.AreEqual(new SqlCellView(definition, SqlCellKind.Value, IsCut: false), view);
	}

	[TestMethod]
	public void A_cell_that_is_one_line_writes_the_same_breaks_out()
	{
		Assert.AreEqual("a\\nb\\rc\\td", Preview("a\nb\rc\td").Text);
	}

	[TestMethod]
	[DataRow("\u202E", "\\u{202E}")]
	[DataRow("\u200B", "\\u{200B}")]
	[DataRow("\u0000", "\\u{0000}")]
	[DataRow("\u0007", "\\u{0007}")]
	[DataRow("\u001B", "\\u{001B}")]
	[DataRow("\u0085", "\\u{0085}")]
	[DataRow("\u2028", "\\u{2028}")]
	[DataRow("\u2029", "\\u{2029}")]
	[DataRow("\u000B", "\\u{000B}")]
	[DataRow("\u000C", "\\u{000C}")]
	public void A_definition_still_writes_out_what_cannot_be_seen_apart_from_its_lines_and_tabs(string hidden, string written)
	{
		Assert.AreEqual($"a\n{written}b", SqlCellText.PreviewLines($"a\n{hidden}b").Text);
	}

	[TestMethod]
	public void A_definition_that_turns_the_text_around_cannot_hide_it()
	{
		// "txt.exe" written so that it looks like "exe.txt" on a screen that honours the override.
		string text = SqlCellText.PreviewLines("SELECT '\u202Etxt.exe'").Text;

		Assert.AreEqual("SELECT '\\u{202E}txt.exe'", text);
		Assert.DoesNotContain('\u202E', text);
	}

	[TestMethod]
	public void A_definition_is_cut_where_it_does_not_fit_and_says_so()
	{
		SqlCellView view = SqlCellText.PreviewLines("line one\nline two", maxChars: 12);

		Assert.AreEqual("line one\nlin" + Cut, view.Text);
		Assert.IsTrue(view.IsCut);
	}

	[TestMethod]
	public void A_definition_is_not_cut_by_the_ellipsis_when_it_fits_exactly()
	{
		SqlCellView view = SqlCellText.PreviewLines("abc\ndef", maxChars: 7);

		Assert.AreEqual("abc\ndef", view.Text);
		Assert.IsFalse(view.IsCut);
	}

	[TestMethod]
	public void A_definition_that_ends_in_the_middle_of_an_escape_leaves_the_whole_escape_out()
	{
		Assert.AreEqual("ab" + Cut, SqlCellText.PreviewLines("ab\u202Ec", maxChars: 5).Text, "the escape needs 8 characters, and half of one is nothing that can be read");
	}

	[TestMethod]
	public void A_definition_keeps_a_pair_of_surrogates_together_or_leaves_both_out()
	{
		Assert.AreEqual("a\U0001F600", SqlCellText.PreviewLines("a\U0001F600", maxChars: 3).Text);
		Assert.AreEqual("a" + Cut, SqlCellText.PreviewLines("a\U0001F600", maxChars: 2).Text);
	}

	[TestMethod]
	public void An_empty_definition_is_empty_and_not_cut()
	{
		Assert.AreEqual(new SqlCellView(string.Empty, SqlCellKind.Value, IsCut: false), SqlCellText.PreviewLines(string.Empty));
	}

	[TestMethod]
	[DataRow(0)]
	[DataRow(-1)]
	[DataRow(SqlCellText.MaxAllowedLinesChars + 1)]
	public void A_size_of_a_definition_that_is_not_one_is_refused(int maxChars)
	{
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => SqlCellText.PreviewLines("x", maxChars));
	}

	[TestMethod]
	[DataRow(1)]
	[DataRow(SqlCellText.MaxAllowedLinesChars)]
	public void The_smallest_and_the_largest_size_of_a_definition_are_accepted(int maxChars)
	{
		Assert.AreEqual("x", SqlCellText.PreviewLines("x", maxChars).Text);
	}

	[TestMethod]
	public void A_definition_that_is_not_there_is_refused()
	{
		_ = Assert.ThrowsExactly<ArgumentNullException>(() => SqlCellText.PreviewLines(null!));
	}

	[TestMethod]
	public void Every_definition_that_the_library_reads_can_be_shown_whole()
	{
		Assert.IsLessThanOrEqualTo(SqlCellText.MaxAllowedLinesChars, PostgreSqlCatalogLimits.MaxDefinitionLength, "a view that is read up to its limit must fit in the preview");
		Assert.IsLessThanOrEqualTo(SqlCellText.MaxAllowedLinesChars, PostgreSqlCatalogLimits.MaxTextLength);

		string text = new('x', PostgreSqlCatalogLimits.MaxDefinitionLength);

		Assert.AreEqual(new SqlCellView(text, SqlCellKind.Value, IsCut: false), SqlCellText.PreviewLines(text, PostgreSqlCatalogLimits.MaxDefinitionLength));
	}

	[TestMethod]
	public void A_definition_longer_than_the_size_a_cell_may_show_can_be_shown_up_to_its_own_limit()
	{
		string text = new('x', SqlCellText.MaxAllowedChars + 500);

		Assert.AreEqual(text, SqlCellText.PreviewLines(text).Text);
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => Preview(text, SqlCellText.MaxAllowedChars + 500));
	}
}
