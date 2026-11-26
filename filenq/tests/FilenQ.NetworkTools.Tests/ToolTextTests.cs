// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;

namespace FilenQ.NetworkTools.Tests;

[TestClass]
public sealed class ToolTextTests
{
	[TestMethod]
	[DataRow(null, "")]
	[DataRow("", "")]
	[DataRow("plain text", "plain text")]
	[DataRow("caf\u00E9 \u4E2D\u6587 \U0001F600", "caf\u00E9 \u4E2D\u6587 \U0001F600")]
	public void Text_that_is_safe_is_kept_as_it_is(string? text, string expected)
		=> Assert.AreEqual(expected, ToolText.Sanitize(text, 100));

	[TestMethod]
	[DataRow("a\nb", "a?b")]
	[DataRow("a\rb", "a?b")]
	[DataRow("a\r\nb", "a??b")]
	[DataRow("a\tb", "a?b")]
	[DataRow("a\0b", "a?b")]
	[DataRow("\u001B[31mred\u001B[0m", "?[31mred?[0m")]
	[DataRow("a\u007Fb", "a?b")]
	[DataRow("a\u0085b", "a?b")]
	[DataRow("a\u2028b", "a?b")]
	[DataRow("a\u2029b", "a?b")]
	[DataRow("a\u202Eb", "a?b")]
	[DataRow("a\u200Fb", "a?b")]
	[DataRow("a\u2066b", "a?b")]
	[DataRow("a\u200Bb", "a?b")]
	[DataRow("a\uFEFFb", "a?b")]
	[DataRow("a\uE000b", "a?b")]
	[DataRow("a\uFFFFb", "a?b")]
	public void A_character_that_could_change_what_a_window_shows_becomes_a_question_mark(string text, string expected)
		=> Assert.AreEqual(expected, ToolText.Sanitize(text, 100));

	[TestMethod]
	public void Half_of_a_character_becomes_a_question_mark()
	{
		Assert.AreEqual("a?b", ToolText.Sanitize("a\uD83Db", 100));
		Assert.AreEqual("a?b", ToolText.Sanitize("a\uDE00b", 100));
		Assert.AreEqual("a?", ToolText.Sanitize("a\uD83D", 100));
	}

	[TestMethod]
	public void Text_that_is_too_long_is_cut_and_ends_in_an_ellipsis()
	{
		Assert.AreEqual("abcde", ToolText.Sanitize("abcde", 5));
		Assert.AreEqual("abcd\u2026", ToolText.Sanitize("abcdef", 5));
		Assert.AreEqual("a\u2026", ToolText.Sanitize("abc", 2));
	}

	[TestMethod]
	public void A_cut_never_splits_a_pair_of_surrogates()
	{
		// "ab" and a character outside the plane that holds most characters (two code units): cutting at five would leave half of it.
		string cut = ToolText.Sanitize("abc\U0001F600def", 5);

		Assert.AreEqual("abc\u2026", cut);
		Assert.IsLessThanOrEqualTo(5, cut.Length);

		string fits = ToolText.Sanitize("abc\U0001F600", 5);

		Assert.AreEqual("abc\U0001F600", fits);
	}

	[TestMethod]
	public void The_cut_is_made_after_the_replacement_so_a_replaced_character_counts_as_one()
		=> Assert.AreEqual("???\u2026", ToolText.Sanitize("\n\n\n\n\n", 4));

	[TestMethod]
	public void The_limit_must_leave_room_for_something_and_the_ellipsis()
	{
		Assert.Throws<ArgumentOutOfRangeException>(() => ToolText.Sanitize("a", 1));
		Assert.Throws<ArgumentOutOfRangeException>(() => ToolText.Sanitize("a", 0));
		Assert.Throws<ArgumentOutOfRangeException>(() => ToolText.Sanitize("a", -1));
	}

	[TestMethod]
	public void What_comes_out_never_holds_a_control_character_whatever_went_in()
	{
		Random random = new(20261125);
		StringBuilder input = new();

		for (int i = 0; i < 5_000; i++)
			_ = input.Append((char)random.Next(0, 0x10000));

		string output = ToolText.Sanitize(input.ToString(), 100_000);

		foreach (Rune rune in output.EnumerateRunes())
		{
			System.Globalization.UnicodeCategory category = Rune.GetUnicodeCategory(rune);

			Assert.IsFalse(category is System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator or System.Globalization.UnicodeCategory.PrivateUse or System.Globalization.UnicodeCategory.Surrogate, $"U+{rune.Value:X4}");
		}
	}

	[TestMethod]
	public void Lines_end_at_a_line_feed_a_carriage_return_or_both_and_empty_lines_are_not_kept()
	{
		IReadOnlyList<string> lines = ToolText.SanitizeLines("one\r\ntwo\nthree\rfour\n\n\r\nfive"u8, 20, 100);

		CollectionAssert.AreEqual(new[] { "one", "two", "three", "four", "five" }, lines.ToArray());
	}

	[TestMethod]
	public void A_greeting_without_a_line_end_is_one_line()
		=> CollectionAssert.AreEqual(new[] { "SSH-2.0-OpenSSH_9.9" }, ToolText.SanitizeLines("SSH-2.0-OpenSSH_9.9"u8, 8, 200).ToArray());

	[TestMethod]
	public void Nothing_or_only_line_ends_is_no_lines()
	{
		Assert.IsEmpty(ToolText.SanitizeLines([], 8, 200));
		Assert.IsEmpty(ToolText.SanitizeLines("\r\n\r\n\n"u8, 8, 200));
	}

	[TestMethod]
	public void Only_as_many_lines_as_asked_for_are_kept()
		=> CollectionAssert.AreEqual(new[] { "1", "2", "3" }, ToolText.SanitizeLines("1\n2\n3\n4\n5\n"u8, 3, 100).ToArray());

	[TestMethod]
	public void Each_line_is_made_safe_and_cut_on_its_own()
	{
		byte[] bytes = Encoding.UTF8.GetBytes("\u001B[2Jclear\n" + new string('x', 30) + "\nok\u202Eevil\n");

		IReadOnlyList<string> lines = ToolText.SanitizeLines(bytes, 8, 10);

		CollectionAssert.AreEqual(new[] { "?[2Jclear", new string('x', 9) + "\u2026", "ok?evil" }, lines.ToArray());
	}

	[TestMethod]
	public void Bytes_that_are_not_text_show_as_the_replacement_character_and_never_as_something_else()
	{
		IReadOnlyList<string> lines = ToolText.SanitizeLines([0x41, 0xFF, 0xFE, 0x42, 0x0A, 0xC3, 0x28], 8, 100);

		CollectionAssert.AreEqual(new[] { "A\uFFFD\uFFFDB", "\uFFFD(" }, lines.ToArray());
	}

	[TestMethod]
	public void At_least_one_line_must_be_asked_for()
		=> Assert.Throws<ArgumentOutOfRangeException>(() => ToolText.SanitizeLines("a"u8, 0, 100));
}
