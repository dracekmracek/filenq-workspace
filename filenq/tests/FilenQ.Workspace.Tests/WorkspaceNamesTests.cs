// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.Workspace.Controller;
using FilenQ.Workspace.Storage;

namespace FilenQ.Workspace.Tests;

/// <summary>The names that the program gives to a workspace: repaired so that the file accepts them, and kept apart from the names that exist.</summary>
[TestClass]
public sealed class WorkspaceNamesTests
{
	private const string Emoji = "\U0001F600";

	[TestMethod]
	[DataRow("Main", "Main")]
	[DataRow("  Main  ", "Main")]
	[DataRow("db-prod 01", "db-prod 01")]
	[DataRow("Servery \u010Ce\u0161tina \u2014 \u65E5\u672C\u8A9E", "Servery \u010Ce\u0161tina \u2014 \u65E5\u672C\u8A9E")]
	[DataRow("prod\tdb", "prod db")]
	[DataRow("prod\r\ndb", "prod  db")]
	[DataRow("a\u0001b", "a b")]
	[DataRow("a\u007Fb", "a b")]
	[DataRow("a\u0085b", "a b")]
	[DataRow("\u0001\u0002 Main", "Main")]
	[DataRow("Main\u0001", "Main")]
	[DataRow("\u00A0Main\u00A0", "Main")]
	public void A_name_that_the_file_accepts_is_kept_and_what_it_does_not_accept_is_repaired(string text, string expected)
		=> Assert.AreEqual(expected, WorkspaceNames.Clean(text, "Fallback"));

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow(" ")]
	[DataRow("   \t\r\n  ")]
	[DataRow("\u0001\u0002\u0003")]
	[DataRow("\u00A0\u2003")]
	public void A_text_with_nothing_usable_in_it_is_the_fallback(string? text)
	{
		Assert.AreEqual("Fallback", WorkspaceNames.Clean(text, "Fallback"));
		Assert.IsFalse(WorkspaceNames.TryClean(text, out string name));
		Assert.AreEqual(string.Empty, name);
	}

	[TestMethod]
	public void The_fallback_is_cleaned_like_the_text_and_when_it_is_no_good_either_the_name_of_last_resort_is_used()
	{
		Assert.AreEqual("My work", WorkspaceNames.Clean(null, "  My\twork "));
		Assert.AreEqual("Workspace", WorkspaceNames.Clean(null, null));
		Assert.AreEqual("Workspace", WorkspaceNames.Clean(null, string.Empty));
		Assert.AreEqual("Workspace", WorkspaceNames.Clean("  ", " \t "));
		Assert.AreEqual("Workspace", WorkspaceNames.LastResort);
	}

	[TestMethod]
	public void TryClean_says_whether_something_is_left_and_gives_the_name()
	{
		Assert.IsTrue(WorkspaceNames.TryClean(" a\tb ", out string name));
		Assert.AreEqual("a b", name);
		Assert.IsTrue(WorkspaceNames.TryClean("x", out name));
		Assert.AreEqual("x", name);
	}

	[TestMethod]
	public void Half_of_a_surrogate_pair_becomes_the_replacement_character_where_it_stands_and_a_whole_pair_is_kept()
	{
		string high = "a" + '\uD83D' + "b";
		string low = "a" + '\uDE00' + "b";
		string two = "" + '\uDE00' + '\uD83D';

		Assert.AreEqual("a\uFFFDb", WorkspaceNames.Clean(high, "x"));
		Assert.AreEqual("a\uFFFDb", WorkspaceNames.Clean(low, "x"));
		Assert.AreEqual("\uFFFD\uFFFD", WorkspaceNames.Clean(two, "x"), "A low surrogate before a high one is two halves.");
		Assert.AreEqual("a" + Emoji + "b", WorkspaceNames.Clean("a" + Emoji + "b", "x"));
		Assert.AreEqual("\uFFFD", WorkspaceNames.Clean("\uD83D", "x"), "A text that is half of a pair is not nothing.");
		Assert.AreEqual("a\uFFFD", WorkspaceNames.Clean("a\uD83D", "x"), "Half of a pair at the end of the text.");
	}

	[TestMethod]
	public void A_name_is_cut_to_the_longest_that_the_file_accepts_and_the_cut_never_splits_a_pair_nor_leaves_a_space()
	{
		string exact = new('a', WorkspaceLimits.MaxNameLength);
		string longer = exact + "bcd";
		string splitting = new string('a', WorkspaceLimits.MaxNameLength - 1) + Emoji + "tail";
		string endingInSpace = new string('a', WorkspaceLimits.MaxNameLength - 1) + " tail";
		string pairJustFits = new string('a', WorkspaceLimits.MaxNameLength - 2) + Emoji;

		Assert.AreEqual(exact, WorkspaceNames.Clean(exact, "x"));
		Assert.AreEqual(exact, WorkspaceNames.Clean(longer, "x"));
		Assert.AreEqual(new string('a', WorkspaceLimits.MaxNameLength - 1), WorkspaceNames.Clean(splitting, "x"), "The pair would be cut in two, so it is left out whole.");
		Assert.AreEqual(new string('a', WorkspaceLimits.MaxNameLength - 1), WorkspaceNames.Clean(endingInSpace, "x"));
		Assert.AreEqual(pairJustFits, WorkspaceNames.Clean(pairJustFits, "x"));
		Assert.AreEqual(WorkspaceLimits.MaxNameLength, WorkspaceNames.Clean(pairJustFits, "x").Length);
	}

	[TestMethod]
	public void White_space_at_the_start_does_not_use_up_the_room_of_the_name()
	{
		string name = new string(' ', 200) + "Main";

		Assert.AreEqual("Main", WorkspaceNames.Clean(name, "x"));
		Assert.AreEqual("Main", WorkspaceNames.Clean(new string('\u0001', 200) + "Main", "x"));
	}

	[TestMethod]
	public void A_very_long_text_is_cut_without_reading_all_of_it()
	{
		string huge = new('x', 10_000_000);

		Assert.AreEqual(WorkspaceLimits.MaxNameLength, WorkspaceNames.Clean(huge, "y").Length);
	}

	[TestMethod]
	public void What_the_cleaning_makes_is_always_accepted_by_the_file_for_texts_of_every_odd_kind()
	{
		char[] alphabet =
		[
			'a', 'Z', '0', ' ', ' ', '\t', '\r', '\n', '\u0000', '\u0001', '\u001F', '\u007F', '\u0085', '\u00A0', '\u200B', '\uFEFF', '\u2028',
			'\uD83D', '\uDE00', '\uD800', '\uDBFF', '\uDC00', '\uDFFF', '\uFFFD', '\u010D', '\u65E5',
		];
		Random random = new(20261128);

		for (int run = 0; run < 3000; run++)
		{
			int length = random.Next(0, 160);
			StringBuilder text = new();

			for (int index = 0; index < length; index++)
				text.Append(alphabet[random.Next(alphabet.Length)]);

			string input = text.ToString();
			string name = WorkspaceNames.Clean(input, run % 2 == 0 ? "Fallback" : null);

			Assert.IsNull(W.Doc(1, name).FindProblem(), $"Run {run}: the name made from this text is refused: {Describe(input)}");
			Assert.AreEqual(name, name.Trim(), $"Run {run}: the name has a space at an end.");
			Assert.AreNotEqual(string.Empty, name, $"Run {run}: the name is empty.");
			Assert.IsLessThanOrEqualTo(WorkspaceLimits.MaxNameLength, name.Length, $"Run {run}: the name is too long.");
			Assert.AreEqual(name, WorkspaceNames.Clean(name, "Other"), $"Run {run}: cleaning a clean name changes it.");
		}
	}

	[TestMethod]
	public void A_name_that_is_not_taken_stays_as_it_is_and_one_that_is_taken_gets_the_first_free_number()
	{
		Assert.AreEqual("Main", WorkspaceNames.MakeUnique("Main", []));
		Assert.AreEqual("Main", WorkspaceNames.MakeUnique("Main", ["Other", "Main 2"]));
		Assert.AreEqual("Main 2", WorkspaceNames.MakeUnique("Main", ["Main"]));
		Assert.AreEqual("Main 3", WorkspaceNames.MakeUnique("Main", ["Main", "Main 2"]));
		Assert.AreEqual("Main 2", WorkspaceNames.MakeUnique("Main", ["Main", "Main 3"]), "The first number that is free, not the one after the highest.");
		Assert.AreEqual("Main 12", WorkspaceNames.MakeUnique("Main", ["Main", .. Enumerable.Range(2, 10).Select(n => "Main " + n)]));
	}

	[TestMethod]
	public void Names_are_compared_without_regard_to_the_case_of_letters_and_a_null_name_is_ignored()
	{
		Assert.AreEqual("main 2", WorkspaceNames.MakeUnique("main", ["MAIN"]));
		Assert.AreEqual("Main 2", WorkspaceNames.MakeUnique("Main", [null, "main", null]));
		Assert.AreEqual("Main", WorkspaceNames.MakeUnique("Main", [null]));
		Assert.AreEqual("Main 3", WorkspaceNames.MakeUnique("Main", ["main", "MAIN 2"]));
	}

	[TestMethod]
	public void A_name_of_the_longest_length_is_cut_to_make_room_for_the_number_and_a_pair_is_not_split()
	{
		string longest = new('a', WorkspaceLimits.MaxNameLength);
		string second = WorkspaceNames.MakeUnique(longest, [longest]);
		string third = WorkspaceNames.MakeUnique(longest, [longest, second]);
		string pairAtTheCut = new string('b', WorkspaceLimits.MaxNameLength - 3) + Emoji + "c";
		string pairCut = WorkspaceNames.MakeUnique(pairAtTheCut, [pairAtTheCut]);

		Assert.AreEqual(new string('a', WorkspaceLimits.MaxNameLength - 2) + " 2", second);
		Assert.AreEqual(new string('a', WorkspaceLimits.MaxNameLength - 2) + " 3", third);
		Assert.AreEqual(new string('b', WorkspaceLimits.MaxNameLength - 3) + " 2", pairCut, "The pair that the cut would split is left out, and the space before the number does not follow it.");
		Assert.IsNull(W.Doc(1, pairCut).FindProblem());
		Assert.AreEqual(WorkspaceLimits.MaxNameLength, WorkspaceNames.MakeUnique(longest, [longest, second, third]).Length, "The room for the number is made at every length.");

		string many = longest;
		List<string> taken = [longest];

		for (int count = 0; count < 40; count++)
		{
			many = WorkspaceNames.MakeUnique(longest, taken);

			Assert.IsLessThanOrEqualTo(WorkspaceLimits.MaxNameLength, many.Length);
			Assert.DoesNotContain(many, taken, StringComparer.OrdinalIgnoreCase);
			taken.Add(many);
		}

		Assert.HasCount(41, taken.Distinct(StringComparer.OrdinalIgnoreCase));
	}

	[TestMethod]
	public void A_trailing_space_that_a_cut_for_the_number_would_leave_is_removed()
	{
		// 61 letters, a space and two more: the cut that makes room for " 2" ends in the space.
		string name = new string('a', WorkspaceLimits.MaxNameLength - 3) + " bc";
		// 60 letters, three spaces and one more: the cut ends in two spaces.
		string spaced = new string('a', WorkspaceLimits.MaxNameLength - 4) + "   c";

		Assert.AreEqual(WorkspaceLimits.MaxNameLength, name.Length);
		Assert.AreEqual(WorkspaceLimits.MaxNameLength, spaced.Length);
		Assert.AreEqual(new string('a', WorkspaceLimits.MaxNameLength - 3) + " 2", WorkspaceNames.MakeUnique(name, [name]));
		Assert.AreEqual(new string('a', WorkspaceLimits.MaxNameLength - 4) + " 2", WorkspaceNames.MakeUnique(spaced, [spaced]), "Every space that the cut ends in is removed before the number.");
	}

	[TestMethod]
	public void The_arguments_are_checked()
	{
		Assert.ThrowsExactly<ArgumentNullException>(() => WorkspaceNames.MakeUnique(null!, []));
		Assert.ThrowsExactly<ArgumentNullException>(() => WorkspaceNames.MakeUnique("a", null!));
	}

	private static string Describe(string text)
		=> string.Join(' ', text.Select(character => ((int)character).ToString("X4", System.Globalization.CultureInfo.InvariantCulture)));
}
