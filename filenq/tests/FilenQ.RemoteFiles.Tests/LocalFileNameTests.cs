// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers;
using System.Text;

namespace FilenQ.RemoteFiles.Tests;

/// <summary>The mapping of a remote name to a local one: the Windows rules, on every platform, proven by names that are valid on the remote side and not on the local one.</summary>
[TestClass]
public sealed class LocalFileNameTests
{
	private static readonly SearchValues<char> InvalidOnWindows = SearchValues.Create("<>:\"\\|?*");

	[TestMethod]
	[DataRow("a.txt")]
	[DataRow("Ünïcode 日本 😀.txt")]
	[DataRow("archive.tar.gz")]
	[DataRow(".bashrc")]
	[DataRow("with space")]
	[DataRow("name (1).txt")]
	[DataRow("CONSOLE.txt")]
	[DataRow("COM10")]
	[DataRow("LPT10.txt")]
	[DataRow("auxiliary")]
	[DataRow("NULL")]
	[DataRow("COMA")]
	[DataRow("foo.CON")]
	[DataRow("a..b")]
	[DataRow(" leading space")]
	[DataRow("-dash")]
	[DataRow("~tilde")]
	public void An_ordinary_name_is_used_as_it_is(string name)
	{
		LocalFileNameResult result = LocalFileName.Map(name);

		Assert.AreEqual(name, result.Name);
		Assert.AreEqual(LocalFileNameChange.None, result.Changes);
		Assert.IsFalse(result.IsChanged);
		Assert.IsTrue(LocalFileName.IsSafe(name));
	}

	[TestMethod]
	[DataRow("a:b", "a_b")]
	[DataRow("file.txt:stream", "file.txt_stream")]
	[DataRow("file::$DATA", "file__$DATA")]
	[DataRow("a<b>c", "a_b_c")]
	[DataRow("say \"hi\"", "say _hi_")]
	[DataRow("a|b", "a_b")]
	[DataRow("what?", "what_")]
	[DataRow("star*", "star_")]
	[DataRow("..\\x", ".._x")]
	[DataRow("a\\b\\c", "a_b_c")]
	[DataRow("C:\\Windows\\system32", "C__Windows_system32")]
	[DataRow("tab\there", "tab_here")]
	[DataRow("bell\a", "bell_")]
	[DataRow("line\nbreak", "line_break")]
	[DataRow("del\u007F", "del_")]
	[DataRow("c1\u0085control", "c1_control")]
	public void Characters_that_windows_does_not_allow_become_underscores(string remote, string expected)
	{
		LocalFileNameResult result = LocalFileName.Map(remote);

		Assert.AreEqual(expected, result.Name);
		Assert.AreEqual(LocalFileNameChange.InvalidCharacters, result.Changes & LocalFileNameChange.InvalidCharacters);
		Assert.IsFalse(LocalFileName.IsSafe(remote));
	}

	[TestMethod]
	public void Characters_that_reverse_the_direction_of_text_cannot_disguise_an_extension()
	{
		// Shown as "eviltxt.exe" by a program that honors the override, while the file is an .exe: the classic trick.
		foreach (char control in new[] { '\u202E', '\u202D', '\u202A', '\u202B', '\u202C', '\u2066', '\u2067', '\u2068', '\u2069', '\u200E', '\u200F', '\u061C' })
		{
			LocalFileNameResult result = LocalFileName.Map($"evil{control}txt.exe");

			Assert.AreEqual("evil_txt.exe", result.Name, $"U+{(int)control:X4}");
			Assert.AreEqual(LocalFileNameChange.InvalidCharacters, result.Changes);
		}
	}

	[TestMethod]
	[DataRow("name.", "name_")]
	[DataRow("name ", "name_")]
	[DataRow("name. . ", "name____")]
	[DataRow("nul.", "nul_")]
	[DataRow("...", "___")]
	[DataRow(" ", "_")]
	[DataRow("a.b.", "a.b_")]
	public void Dots_and_spaces_at_the_end_are_replaced_because_windows_would_drop_them(string remote, string expected)
	{
		LocalFileNameResult result = LocalFileName.Map(remote);

		Assert.AreEqual(expected, result.Name);
		Assert.AreEqual(LocalFileNameChange.TrailingDotOrSpace, result.Changes);
	}

	[TestMethod]
	[DataRow("CON")]
	[DataRow("con")]
	[DataRow("Con.txt")]
	[DataRow("PRN.tar.gz")]
	[DataRow("aux")]
	[DataRow("NUL")]
	[DataRow("COM1")]
	[DataRow("com9.log")]
	[DataRow("COM0")]
	[DataRow("LPT1")]
	[DataRow("lpt9.txt")]
	[DataRow("LPT0")]
	[DataRow("COM\u00B9")]
	[DataRow("LPT\u00B2.txt")]
	[DataRow("COM\u00B3")]
	[DataRow("CONIN$")]
	[DataRow("conout$.txt")]
	[DataRow("NUL .txt")]
	public void A_name_of_a_windows_device_gets_an_underscore_in_front_with_or_without_an_extension(string remote)
	{
		LocalFileNameResult result = LocalFileName.Map(remote);

		Assert.IsTrue(result.Name.StartsWith('_'), result.Name);
		Assert.IsTrue(result.Changes.HasFlag(LocalFileNameChange.ReservedDeviceName));
		Assert.IsFalse(LocalFileName.IsSafe(remote));
	}

	[TestMethod]
	public void A_trailing_space_and_a_device_name_are_both_reported_and_a_device_name_that_loses_its_dot_is_no_longer_one()
	{
		// The space goes first, and what is left is a device name with an extension.
		LocalFileNameResult both = LocalFileName.Map("NUL.txt ");

		Assert.AreEqual("_NUL.txt_", both.Name);
		Assert.AreEqual(LocalFileNameChange.TrailingDotOrSpace | LocalFileNameChange.ReservedDeviceName, both.Changes);

		// Windows would take "nul." for the device NUL; with the dot replaced it is an ordinary name.
		Assert.AreEqual(new LocalFileNameResult("nul_", LocalFileNameChange.TrailingDotOrSpace), LocalFileName.Map("nul."));
	}

	[TestMethod]
	public void A_name_that_the_remote_side_would_not_have_delivered_is_refused()
	{
		foreach (string name in new[] { string.Empty, ".", "..", "a/b", "a\0b", new string('x', 256) })
			Assert.Throws<ArgumentException>(() => LocalFileName.Map(name), name.Length > 10 ? "long name" : name);

		Assert.Throws<ArgumentNullException>(() => LocalFileName.Map(null!));
	}

	[TestMethod]
	public void Whatever_the_character_the_result_is_a_name_windows_takes_and_mapping_it_again_changes_nothing()
	{
		for (int unit = 1; unit <= 0xFFFF; unit++)
		{
			char c = (char)unit;

			// A name with the character in front, in the middle and at the end.
			foreach (string remote in new[] { $"{c}name", $"na{c}me", $"name{c}" })
			{
				if (c is '/' || !IsValidRemoteName(remote))
					continue;

				LocalFileNameResult result = LocalFileName.Map(remote);

				AssertSafeOnWindows(result.Name, $"U+{unit:X4} in \"{remote}\"");
				Assert.AreEqual(result.Name, LocalFileName.Map(result.Name).Name, $"mapping twice, U+{unit:X4}");
				Assert.IsFalse(LocalFileName.Map(result.Name).IsChanged, $"U+{unit:X4}");
			}
		}
	}

	[TestMethod]
	public void A_lone_half_of_a_surrogate_pair_is_replaced_and_a_whole_pair_is_kept()
	{
		Assert.AreEqual("a_b", LocalFileName.Map("a\uD83Db").Name, "a high half alone");
		Assert.AreEqual("a_b", LocalFileName.Map("a\uDE00b").Name, "a low half alone");
		Assert.AreEqual("a😀b", LocalFileName.Map("a😀b").Name, "both halves");
		Assert.AreEqual("a_😀", LocalFileName.Map("a\uDE00😀").Name, "a stray half in front of a pair");
	}

	[TestMethod]
	public void The_longest_name_with_a_device_name_is_cut_to_fit_after_the_underscore_in_front_of_it()
	{
		string remote = "con." + new string('x', 249) + "..";
		Assert.AreEqual(255, Encoding.UTF8.GetByteCount(remote), "the longest name there can be");

		LocalFileNameResult result = LocalFileName.Map(remote);

		AssertSafeOnWindows(result.Name, "cut");
		Assert.AreEqual(LocalFileNameChange.TrailingDotOrSpace | LocalFileNameChange.ReservedDeviceName | LocalFileNameChange.Shortened, result.Changes);
		Assert.IsTrue(result.Name.StartsWith("_con.", StringComparison.Ordinal));
	}

	[TestMethod]
	public void A_cut_never_splits_a_character_that_takes_four_bytes()
	{
		// 255 bytes: "con.", three letters and 62 emojis. The underscore in front makes it 256, and the cut has to take the whole last emoji.
		string remote = "con.aaa" + string.Concat(Enumerable.Repeat("😀", 62));
		Assert.AreEqual(255, Encoding.UTF8.GetByteCount(remote), "setup");

		LocalFileNameResult result = LocalFileName.Map(remote);

		AssertSafeOnWindows(result.Name, "cut pairs");
		Assert.AreEqual(LocalFileNameChange.ReservedDeviceName | LocalFileNameChange.Shortened, result.Changes);
		Assert.StartsWith("_con.aaa", result.Name);
		Assert.EndsWith(string.Concat(Enumerable.Repeat("😀", 61)), result.Name);
		Assert.AreEqual(8 + (61 * 4), Encoding.UTF8.GetByteCount(result.Name));
	}

	[TestMethod]
	public void A_name_that_is_longer_than_the_caller_allows_is_cut_and_keeps_its_extension()
	{
		LocalFileNameResult result = LocalFileName.Map(new string('a', 120) + ".docx", 60);

		Assert.AreEqual(new string('a', 55) + ".docx", result.Name);
		Assert.AreEqual(LocalFileNameChange.Shortened, result.Changes);
		Assert.IsTrue(result.IsChanged);
	}

	[TestMethod]
	public void A_name_that_fits_the_limit_of_the_caller_is_not_touched()
	{
		string name = new string('a', 56) + ".docx";
		Assert.AreEqual(61, Encoding.UTF8.GetByteCount(name), "setup");

		Assert.AreEqual(new LocalFileNameResult(name, LocalFileNameChange.None), LocalFileName.Map(name, 61));
		Assert.AreEqual(new LocalFileNameResult(new string('a', 55) + ".docx", LocalFileNameChange.Shortened), LocalFileName.Map(name, 60));
	}

	[TestMethod]
	public void A_name_with_exactly_the_room_it_has_is_not_touched_even_when_a_space_or_a_dot_stands_in_front_of_its_extension()
	{
		// Windows drops a space or a dot only at the end of a whole name; in front of an extension it is a character like any other.
		foreach (string name in new[] { new string('a', 20) + " .txt", new string('a', 20) + "..txt" })
		{
			Assert.AreEqual(25, Encoding.UTF8.GetByteCount(name), "setup");
			Assert.AreEqual(new LocalFileNameResult(name, LocalFileNameChange.None), LocalFileName.Map(name, 25));
		}
	}

	[TestMethod]
	public void An_extension_that_takes_more_than_a_quarter_of_the_room_is_cut_with_the_rest()
	{
		// At 40 bytes an extension may take 10: ".docx" stays, a 61-byte one does not.
		Assert.AreEqual(new string('a', 35) + ".docx", LocalFileName.Map(new string('a', 100) + ".docx", 40).Name);
		Assert.AreEqual("name." + new string('e', 35), LocalFileName.Map("name." + new string('e', 60), 40).Name);

		// The limit is exact: ten bytes of extension stay, eleven do not.
		Assert.AreEqual(new string('a', 30) + "." + new string('e', 9), LocalFileName.Map(new string('a', 100) + "." + new string('e', 9), 40).Name);
		Assert.AreEqual(new string('a', 40), LocalFileName.Map(new string('a', 100) + "." + new string('e', 10), 40).Name, "an extension of eleven bytes goes with the rest");
	}

	[TestMethod]
	public void A_cut_in_front_of_the_extension_does_not_leave_a_dot_or_a_space_at_the_end_of_the_stem()
	{
		Assert.AreEqual(new string('a', 20) + "_.txt", LocalFileName.Map(new string('a', 20) + " " + new string('b', 40) + ".txt", 25).Name);
		Assert.AreEqual(new string('a', 20) + "_.txt", LocalFileName.Map(new string('a', 20) + "." + new string('b', 40) + ".txt", 25).Name);
	}

	[TestMethod]
	public void A_name_that_begins_with_a_dot_has_no_extension_to_keep()
	{
		Assert.AreEqual("." + new string('c', 39), LocalFileName.Map("." + new string('c', 100), 40).Name);
	}

	[TestMethod]
	public void A_limit_outside_of_what_makes_sense_is_refused()
	{
		Assert.Throws<ArgumentOutOfRangeException>(() => LocalFileName.Map("a", LocalFileName.MinMaxBytes - 1));
		Assert.Throws<ArgumentOutOfRangeException>(() => LocalFileName.Map("a", LocalFileName.MaxBytes + 1));
		Assert.Throws<ArgumentOutOfRangeException>(() => LocalFileName.MakeUnique("a", static _ => true, LocalFileName.MinMaxBytes - 1));
		Assert.Throws<ArgumentOutOfRangeException>(() => LocalFileName.MakeUnique("a", static _ => true, LocalFileName.MaxBytes + 1));
		Assert.AreEqual("a", LocalFileName.Map("a", LocalFileName.MinMaxBytes).Name);
		Assert.AreEqual("a", LocalFileName.Map("a", LocalFileName.MaxBytes).Name);
	}

	[TestMethod]
	[DataRow(16)]
	[DataRow(17)]
	[DataRow(40)]
	[DataRow(100)]
	[DataRow(254)]
	[DataRow(255)]
	public void Whatever_a_name_is_made_of_the_result_is_safe_within_the_limit_and_would_not_be_changed_again(int maxBytes)
	{
		string[] stems = ["con", "nul.", "aux ", "COM1", "x", "日本語", "😀", "..", " ", "a.b", "CONOUT$"];
		string[] suffixes = ["", ".txt", ". ", "..", ".verylongextensionname", ":s", " .md", "\evil.exe"];
		int checkedNames = 0;

		foreach (string stem in stems)
		{
			foreach (int repeat in new[] { 1, 5, 40, 90 })
			{
				foreach (string suffix in suffixes)
				{
					string remote = string.Concat(Enumerable.Repeat(stem, repeat)) + suffix;

					if (!IsValidRemoteName(remote))
						continue;

					LocalFileNameResult result = LocalFileName.Map(remote, maxBytes);
					string context = $"{maxBytes}: {stem}×{repeat}{suffix}";

					AssertSafeOnWindows(result.Name, context, maxBytes);

					LocalFileNameResult again = LocalFileName.Map(result.Name, maxBytes);
					Assert.AreEqual(result.Name, again.Name, $"not stable ({context})");
					Assert.AreEqual(LocalFileNameChange.None, again.Changes, $"changed again ({context})");
					checkedNames++;
				}
			}
		}

		Assert.IsGreaterThan(200, checkedNames, "the combinations that are valid names");
	}

	[TestMethod]
	public void A_free_name_is_returned_as_it_is()
	{
		Assert.AreEqual("a.txt", LocalFileName.MakeUnique("a.txt", static _ => false));
	}

	[TestMethod]
	public void A_taken_name_gets_the_first_free_number_before_its_extension()
	{
		HashSet<string> taken = ["a.txt"];
		Assert.AreEqual("a (2).txt", LocalFileName.MakeUnique("a.txt", taken.Contains));

		taken.Add("a (2).txt");
		taken.Add("a (3).txt");
		Assert.AreEqual("a (4).txt", LocalFileName.MakeUnique("a.txt", taken.Contains));
	}

	[TestMethod]
	[DataRow("README", "README (2)")]
	[DataRow(".bashrc", ".bashrc (2)")]
	[DataRow("archive.tar.gz", "archive.tar (2).gz")]
	[DataRow("a.b.c", "a.b (2).c")]
	public void The_number_goes_before_the_last_extension_and_not_before_a_leading_dot(string name, string expected)
	{
		Assert.AreEqual(expected, LocalFileName.MakeUnique(name, static candidate => !candidate.Contains("(2)", StringComparison.Ordinal)));
	}

	[TestMethod]
	public void Names_that_differ_only_in_case_collide_when_the_caller_says_the_file_system_ignores_case()
	{
		HashSet<string> taken = new(["File.TXT"], StringComparer.OrdinalIgnoreCase);

		Assert.AreEqual("file (2).txt", LocalFileName.MakeUnique("file.txt", taken.Contains));
	}

	[TestMethod]
	public void A_number_never_pushes_the_name_past_the_limit_and_never_cuts_a_character_in_two()
	{
		// 255 bytes of letters, and 252 bytes of which most are emojis: the stem has to give way by one emoji.
		foreach ((string name, string extension) in new[] { (new string('n', 251) + ".txt", ".txt"), ("a" + string.Concat(Enumerable.Repeat("😀", 62)) + ".md", ".md") })
		{
			string unique = LocalFileName.MakeUnique(name, candidate => candidate == name);

			AssertSafeOnWindows(unique, name[..4]);
			Assert.EndsWith(" (2)" + extension, unique, StringComparison.Ordinal);
		}
	}

	[TestMethod]
	public void A_number_fits_the_limit_the_caller_gave()
	{
		string name = new string('a', 30) + ".txt";

		string unique = LocalFileName.MakeUnique(name, candidate => candidate == name, 20);

		Assert.AreEqual(new string('a', 12) + " (2).txt", unique);
		Assert.AreEqual(20, Encoding.UTF8.GetByteCount(unique));
	}

	[TestMethod]
	public void A_very_long_extension_is_part_of_the_name_and_the_number_comes_after_it()
	{
		string name = "a." + new string('e', 200);

		string unique = LocalFileName.MakeUnique(name, candidate => candidate == name);

		Assert.AreEqual(name + " (2)", unique);
	}

	[TestMethod]
	public void When_every_candidate_is_taken_it_gives_up_instead_of_looping()
	{
		Assert.Throws<InvalidOperationException>(() => LocalFileName.MakeUnique("a.txt", static _ => true));
	}

	[TestMethod]
	public void A_name_of_the_longest_length_a_file_system_takes_is_used_as_it_is_and_one_byte_more_is_no_name()
	{
		string longest = new('a', LocalFileName.MaxBytes);

		LocalFileNameResult result = LocalFileName.Map(longest);

		Assert.AreEqual(longest, result.Name);
		Assert.IsFalse(result.IsChanged);
		Assert.IsTrue(LocalFileName.IsSafe(longest));

		// The remote side does not take it either, so it never gets here as a name.
		Assert.Throws<ArgumentException>(() => LocalFileName.Map(longest + "a"));
	}

	[TestMethod]
	[DataRow("")]
	[DataRow(".")]
	[DataRow("..")]
	[DataRow("a/b")]
	[DataRow("a\0b")]
	public void What_is_no_name_at_all_is_not_a_safe_name_and_asking_does_not_throw(string notAName)
	{
		Assert.IsFalse(LocalFileName.IsSafe(notAName));
		Assert.Throws<ArgumentException>(() => LocalFileName.Map(notAName));
	}

	/// <summary>The rule that a listing of a server obeys, stated here once more for the tests that choose names by it: a name, no way to another folder, no longer than a file system takes.</summary>
	private static bool IsValidRemoteName(string name)
		=> name.Length > 0 && name is not ("." or "..") && !name.Contains('/', StringComparison.Ordinal) && !name.Contains('\0', StringComparison.Ordinal) && Encoding.UTF8.GetByteCount(name) <= LocalFileName.MaxBytes;

	private static void AssertSafeOnWindows(string name, string context, int maxBytes = LocalFileName.MaxBytes)
	{
		Assert.IsFalse(string.IsNullOrEmpty(name), context);
		Assert.IsLessThanOrEqualTo(maxBytes, Encoding.UTF8.GetByteCount(name), $"too long ({context})");
		Assert.IsFalse(name.AsSpan().ContainsAny(InvalidOnWindows), $"invalid character ({context})");
		Assert.IsFalse(name.Any(static c => char.IsControl(c)), $"control character ({context})");
		Assert.IsFalse(name[^1] is '.' or ' ', $"ends in a dot or a space ({context})");
		Assert.AreNotEqual(".", name, context);
		Assert.AreNotEqual("..", name, context);

		// No lone half of a surrogate pair, which no file system takes.
		_ = new UTF8Encoding(false, true).GetBytes(name);

		string stem = name.Contains('.', StringComparison.Ordinal) ? name[..name.IndexOf('.', StringComparison.Ordinal)] : name;
		stem = stem.TrimEnd(' ');

		foreach (string reserved in new[] { "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$" })
			Assert.IsFalse(stem.Equals(reserved, StringComparison.OrdinalIgnoreCase), $"device name ({context})");

		if (stem.Length is 4 && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)))
			Assert.IsFalse(char.IsDigit(stem[3]) || stem[3] is '\u00B9' or '\u00B2' or '\u00B3', $"port name ({context})");
	}
}
