// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Terminal.Bridge;

namespace FilenQ.Terminal.Tests.Bridge;

/// <summary>
/// A program (so a server) chooses the title of its terminal. It ends up in a tab and in a window, so it is cleaned to text that cannot do anything but
/// be read, and cut where it would be a wall of text.
/// </summary>
[TestClass]
public sealed class TerminalTitleTextTests
{
	[TestMethod]
	public void An_ordinary_title_is_shown_as_it_is()
	{
		Assert.AreEqual("anna@build-01: ~/src", TerminalTitleText.Clean("anna@build-01: ~/src"));
		Assert.AreEqual("\u00e9\u00e8 \u4e2d\u6587 \U0001F600", TerminalTitleText.Clean("\u00e9\u00e8 \u4e2d\u6587 \U0001F600"));
	}

	[TestMethod]
	public void A_title_that_is_nothing_is_no_title_so_that_the_tab_shows_its_own_again()
	{
		Assert.IsNull(TerminalTitleText.Clean(string.Empty));
		Assert.IsNull(TerminalTitleText.Clean("   "));
		Assert.IsNull(TerminalTitleText.Clean("\u001b\u0007\r\n\t"));
		Assert.IsNull(TerminalTitleText.Clean("\u202e\u200f"));
	}

	[TestMethod]
	public void Control_characters_are_dropped_not_replaced_so_that_nothing_is_shown_for_them()
	{
		Assert.AreEqual("ab", TerminalTitleText.Clean("a\u001bb"));
		Assert.AreEqual("ab", TerminalTitleText.Clean("a\u0000b"));
		Assert.AreEqual("ab", TerminalTitleText.Clean("a\u0007b"));
		Assert.AreEqual("ab", TerminalTitleText.Clean("a\r\nb"));
		Assert.AreEqual("ab", TerminalTitleText.Clean("a\tb"));
		Assert.AreEqual("ab", TerminalTitleText.Clean("a\u007fb"));
		Assert.AreEqual("ab", TerminalTitleText.Clean("a\u0085\u009bb"));
	}

	[TestMethod]
	public void Characters_that_set_the_direction_of_text_and_the_separators_of_lines_are_dropped()
	{
		Assert.AreEqual("evil.txt", TerminalTitleText.Clean("\u202eevil.txt"));
		Assert.AreEqual("ab", TerminalTitleText.Clean("a\u202a\u202b\u202c\u202d\u202eb"));
		Assert.AreEqual("ab", TerminalTitleText.Clean("a\u2066\u2067\u2068\u2069b"));
		Assert.AreEqual("ab", TerminalTitleText.Clean("a\u200e\u200f\u061cb"));
		Assert.AreEqual("ab", TerminalTitleText.Clean("a\u2028\u2029b"));
	}

	[TestMethod]
	public void The_ends_are_trimmed_and_the_inside_is_not_touched()
		=> Assert.AreEqual("a  b", TerminalTitleText.Clean(" \u00a0 a  b \t "));

	[TestMethod]
	public void Surrogates_without_a_partner_are_dropped_and_pairs_are_kept()
	{
		Assert.AreEqual("ab", TerminalTitleText.Clean("a\ud800b"));
		Assert.AreEqual("ab", TerminalTitleText.Clean("a\udc00b"));
		Assert.AreEqual("a\U0001F600b", TerminalTitleText.Clean("a\ud83d\ude00b"));
		Assert.AreEqual("ab", TerminalTitleText.Clean("a\ud83d\ud83db"));
		Assert.AreEqual("a", TerminalTitleText.Clean("a\ud83d"));
	}

	[TestMethod]
	public void A_title_of_exactly_the_longest_length_is_kept_and_one_more_character_is_cut_with_an_ellipsis()
	{
		string longest = new('a', BridgeLimits.MaxShownTitleChars);

		Assert.AreEqual(longest, TerminalTitleText.Clean(longest));

		string cut = TerminalTitleText.Clean(longest + "b")!;

		Assert.AreEqual(BridgeLimits.MaxShownTitleChars, cut.Length);
		Assert.AreEqual(new string('a', BridgeLimits.MaxShownTitleChars - 1) + "\u2026", cut);
	}

	[TestMethod]
	public void A_very_long_title_is_cut_to_the_same_length()
		=> Assert.AreEqual(BridgeLimits.MaxShownTitleChars, TerminalTitleText.Clean(new string('x', BridgeLimits.MaxTitleChars))!.Length);

	[TestMethod]
	public void A_pair_of_surrogates_is_not_cut_in_the_middle()
	{
		// The 127th character would be the first half of an emoji: the cut goes before it, and the title is one character shorter.
		string title = new string('a', BridgeLimits.MaxShownTitleChars - 2) + "\U0001F600" + "tail";

		string cut = TerminalTitleText.Clean(title)!;

		Assert.AreEqual(new string('a', BridgeLimits.MaxShownTitleChars - 2) + "\u2026", cut);
		Assert.IsTrue(cut.Length <= BridgeLimits.MaxShownTitleChars);
	}

	[TestMethod]
	public void A_pair_that_ends_just_inside_the_limit_is_kept_whole()
	{
		string title = new string('a', BridgeLimits.MaxShownTitleChars - 3) + "\U0001F600" + "tail";

		Assert.AreEqual(new string('a', BridgeLimits.MaxShownTitleChars - 3) + "\U0001F600" + "\u2026", TerminalTitleText.Clean(title));
	}

	[TestMethod]
	public void Spaces_before_the_ellipsis_are_not_left_dangling()
	{
		string title = new string('a', BridgeLimits.MaxShownTitleChars - 3) + "   " + "tail";

		Assert.AreEqual(new string('a', BridgeLimits.MaxShownTitleChars - 3) + "\u2026", TerminalTitleText.Clean(title));
	}

	[TestMethod]
	public void What_is_dropped_does_not_count_towards_the_length()
	{
		string title = string.Concat(Enumerable.Repeat("a\u001b", BridgeLimits.MaxShownTitleChars));

		Assert.AreEqual(new string('a', BridgeLimits.MaxShownTitleChars), TerminalTitleText.Clean(title));
	}

	[TestMethod]
	public void Null_is_a_programming_error()
		=> Assert.ThrowsExactly<ArgumentNullException>(() => TerminalTitleText.Clean(null!));
}
