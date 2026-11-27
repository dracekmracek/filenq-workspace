// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.Ssh;

namespace FilenQ.Connections.Tests;

/// <summary>What is shown of the text that an SSH server sends with its questions: it is not trusted with the screen.</summary>
[TestClass]
public sealed class KeyboardInteractiveTextTests
{
	private const int Limit = 100;

	[TestMethod]
	[DataRow(null, "")]
	[DataRow("", "")]
	[DataRow("Password: ", "Password: ")]
	[DataRow("Verification code (6 digits): ", "Verification code (6 digits): ")]
	[DataRow("Passwort für Käthe: ", "Passwort für Käthe: ")]
	[DataRow("Пароль: ", "Пароль: ")]
	[DataRow("密码：", "密码：")]
	[DataRow("emoji \U0001F600 ok", "emoji \U0001F600 ok")]
	public void Ordinary_text_is_not_changed(string? text, string expected)
		=> Assert.AreEqual(expected, KeyboardInteractiveText.Clean(text, Limit));

	[TestMethod]
	[DataRow("A\u001B[31mB", "A[31mB", DisplayName = "the escape character that starts a terminal sequence")]
	[DataRow("bell\u0007here", "bellhere", DisplayName = "bell")]
	[DataRow("nul\0byte", "nulbyte", DisplayName = "NUL")]
	[DataRow("back\bspace", "backspace", DisplayName = "backspace")]
	[DataRow("c1\u009Bcontrol", "c1control", DisplayName = "C1 control (CSI)")]
	[DataRow("del\u007Fchar", "delchar", DisplayName = "DEL")]
	[DataRow("next\u0085line", "nextline", DisplayName = "NEL")]
	public void Control_characters_are_removed(string text, string expected)
		=> Assert.AreEqual(expected, KeyboardInteractiveText.Clean(text, Limit));

	[TestMethod]
	[DataRow("Pass\u202Eword", "Password", DisplayName = "right-to-left override")]
	[DataRow("Pass\u202Dword", "Password", DisplayName = "left-to-right override")]
	[DataRow("Pass\u202Aword\u202C", "Password", DisplayName = "embedding and pop")]
	[DataRow("Pass\u2066word\u2069", "Password", DisplayName = "isolates")]
	[DataRow("Pass\u200Fword", "Password", DisplayName = "right-to-left mark")]
	[DataRow("Pass\u061Cword", "Password", DisplayName = "Arabic letter mark")]
	[DataRow("Pass\u200Bword", "Password", DisplayName = "zero-width space")]
	[DataRow("Pass\u2060word", "Password", DisplayName = "word joiner")]
	[DataRow("\uFEFFPassword", "Password", DisplayName = "byte order mark")]
	[DataRow("Pass\u00ADword", "Password", DisplayName = "soft hyphen")]
	public void Characters_that_reverse_or_hide_text_are_removed(string text, string expected)
		=> Assert.AreEqual(expected, KeyboardInteractiveText.Clean(text, Limit));

	[TestMethod]
	[DataRow("a\r\nb", "a\nb", DisplayName = "CR LF")]
	[DataRow("a\rb", "a\nb", DisplayName = "CR")]
	[DataRow("a\nb", "a\nb", DisplayName = "LF")]
	[DataRow("a\n\nb", "a\n\nb", DisplayName = "two LF stay two")]
	[DataRow("a\r\rb", "a\n\nb", DisplayName = "two CR are two breaks")]
	[DataRow("a\r\n\r\nb", "a\n\nb", DisplayName = "two CR LF")]
	[DataRow("a\u2028b\u2029c", "a\nb\nc", DisplayName = "line and paragraph separators")]
	[DataRow("a\tb", "a b", DisplayName = "tab")]
	public void Line_breaks_become_one_form_and_a_tab_becomes_a_space(string text, string expected)
		=> Assert.AreEqual(expected, KeyboardInteractiveText.Clean(text, Limit));

	[TestMethod]
	public void Private_use_and_unassigned_code_points_are_removed()
		=> Assert.AreEqual("ab", KeyboardInteractiveText.Clean("a\uE000\u0378b", Limit));

	[TestMethod]
	public void Half_of_a_surrogate_pair_becomes_the_replacement_character_and_a_whole_pair_stays()
	{
		Assert.AreEqual("\uFFFDx", KeyboardInteractiveText.Clean("\uD800x", Limit));
		Assert.AreEqual("x\uFFFD", KeyboardInteractiveText.Clean("x\uDC00", Limit));
		Assert.AreEqual("\U0001F512", KeyboardInteractiveText.Clean("\U0001F512", Limit));
	}

	[TestMethod]
	public void A_text_that_is_exactly_as_long_as_the_limit_is_kept_whole()
	{
		string text = new('x', Limit);

		Assert.AreEqual(text, KeyboardInteractiveText.Clean(text, Limit));
	}

	[TestMethod]
	public void A_longer_text_is_cut_to_the_limit_and_ends_with_an_ellipsis()
	{
		string cut = KeyboardInteractiveText.Clean(new string('x', Limit + 1), Limit);

		Assert.AreEqual(Limit, cut.Length);
		Assert.AreEqual(new string('x', Limit - 1) + "\u2026", cut);
	}

	[TestMethod]
	public void A_huge_text_is_cut_to_the_limit()
	{
		string cut = KeyboardInteractiveText.Clean(new string('y', 1_000_000), 4096);

		Assert.AreEqual(4096, cut.Length);
		Assert.AreEqual('\u2026', cut[^1]);
	}

	[TestMethod]
	public void A_surrogate_pair_is_not_cut_in_two()
	{
		// Ten units are allowed. Eight letters and a pair end at ten; one more letter makes the text too long, and the pair would be cut by the room for the ellipsis.
		string text = "12345678" + "\U0001F512" + "9";

		string cut = KeyboardInteractiveText.Clean(text, 10);

		Assert.IsLessThanOrEqualTo(10, cut.Length);
		Assert.AreEqual("12345678\u2026", cut);
		Assert.IsFalse(cut.Any(char.IsSurrogate), "no half of a pair may be left");
	}

	[TestMethod]
	public void What_is_removed_does_not_count_toward_the_limit()
	{
		string text = string.Concat(Enumerable.Repeat("a\u202E", Limit));

		Assert.AreEqual(new string('a', Limit), KeyboardInteractiveText.Clean(text, Limit));
	}

	[TestMethod]
	public void The_result_never_exceeds_the_limit_whatever_the_text_is()
	{
		Random random = new(20260527);
		char[] pool = ['a', 'b', ' ', '\n', '\r', '\t', '\u202E', '\u200B', '\uD83D', '\uDD12', '\u00E9', '\u2028', '\0', '\uE000'];

		for (int round = 0; round < 2_000; round++)
		{
			string text = string.Concat(Enumerable.Range(0, random.Next(0, 300)).Select(_ => pool[random.Next(pool.Length)]));
			int limit = random.Next(2, 60);

			string cleaned = KeyboardInteractiveText.Clean(text, limit);

			Assert.IsLessThanOrEqualTo(limit, cleaned.Length, $"limit {limit}, text {text.Length} units");

			// Whatever came out, none of it is a character that was to be removed, and no half of a pair is left.
			Assert.IsFalse(cleaned.Any(static c => c is '\r' or '\t' or '\0' or '\u202E' or '\u200B' or '\u2028' or '\uE000'));

			for (int index = 0; index < cleaned.Length; index++)
			{
				if (char.IsHighSurrogate(cleaned[index]))
				{
					Assert.IsLessThan(cleaned.Length - 1, index);
					Assert.IsTrue(char.IsLowSurrogate(cleaned[index + 1]));
					index++;
				}
				else
				{
					Assert.IsFalse(char.IsLowSurrogate(cleaned[index]), "a low surrogate stands alone");
				}
			}
		}
	}

	[TestMethod]
	[DataRow(1)]
	[DataRow(0)]
	[DataRow(-5)]
	public void A_limit_that_leaves_no_room_for_text_and_ellipsis_is_refused(int limit)
		=> Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => KeyboardInteractiveText.Clean("x", limit));
}
