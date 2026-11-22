// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.Terminal.Bridge;

namespace FilenQ.Terminal.Tests.Bridge;

/// <summary>
/// A paste is text from anywhere, typed into a program that acts on what it reads: a line break runs a command, an escape character can end the markers
/// of a bracketed paste early so that the rest is typed as commands, and the controls of text direction make a command read differently from what it is.
/// </summary>
[TestClass]
public sealed class TerminalPasteTests
{
	[TestMethod]
	public void Plain_text_is_not_changed()
	{
		Assert.AreEqual("ls -la /var/log", TerminalPaste.Clean("ls -la /var/log"));
		Assert.AreEqual("\u00e9 \u20ac \U0001F600 \u4e2d\u6587", TerminalPaste.Clean("\u00e9 \u20ac \U0001F600 \u4e2d\u6587"));
		Assert.AreEqual(string.Empty, TerminalPaste.Clean(string.Empty));
	}

	[TestMethod]
	public void Every_kind_of_line_break_becomes_the_carriage_return_that_the_Enter_key_sends()
	{
		Assert.AreEqual("a\rb", TerminalPaste.Clean("a\nb"), "a line feed");
		Assert.AreEqual("a\rb", TerminalPaste.Clean("a\r\nb"), "a carriage return and a line feed are one break");
		Assert.AreEqual("a\rb", TerminalPaste.Clean("a\rb"), "a carriage return");
		Assert.AreEqual("a\r\rb", TerminalPaste.Clean("a\n\nb"), "an empty line stays");
		Assert.AreEqual("a\r\rb", TerminalPaste.Clean("a\r\n\r\nb"));
		Assert.AreEqual("a\r\rb", TerminalPaste.Clean("a\r\rb"), "two carriage returns are two breaks");
		Assert.AreEqual("a\r\rb", TerminalPaste.Clean("a\n\rb"), "a line feed and a carriage return in this order are two breaks");
		Assert.AreEqual("a\r", TerminalPaste.Clean("a\r\n"), "at the end");
		Assert.AreEqual("\r", TerminalPaste.Clean("\n"));
		Assert.AreEqual("\r", TerminalPaste.Clean("\r"));
	}

	[TestMethod]
	public void The_tab_is_kept_because_it_is_text_and_a_shell_completes_on_it_only_when_it_is_typed_and_not_pasted()
		=> Assert.AreEqual("a\tb", TerminalPaste.Clean("a\tb"));

	[TestMethod]
	public void The_escape_character_never_survives_so_a_paste_cannot_end_the_markers_of_a_bracketed_paste_early()
	{
		Assert.AreEqual("[201~; rm -rf /", TerminalPaste.Clean("\u001b[201~; rm -rf /"));
		Assert.AreEqual("ok[200~", TerminalPaste.Clean("ok\u001b[200~"));
		Assert.IsFalse(TerminalPaste.Clean("a\u001bb\u001b\u001bc").Contains('\u001b', StringComparison.Ordinal));
	}

	[TestMethod]
	public void Every_control_character_below_the_space_is_dropped_except_the_line_break_and_the_tab()
	{
		StringBuilder all = new();

		for (char c = '\0'; c < ' '; c++)
		{
			_ = all.Append(c);
		}

		Assert.AreEqual("\t\r\r", TerminalPaste.Clean(all.ToString()), "the tab, the carriage return and the line feed (as a carriage return)");
	}

	[TestMethod]
	public void The_delete_character_and_the_controls_of_the_eight_bit_range_are_dropped_because_a_terminal_may_read_them_as_the_start_of_a_sequence()
	{
		StringBuilder all = new("a\u007fb");

		for (char c = '\u0080'; c <= '\u009f'; c++)
		{
			_ = all.Append(c);
		}

		_ = all.Append('c');

		Assert.AreEqual("abc", TerminalPaste.Clean(all.ToString()));
	}

	[TestMethod]
	public void The_characters_that_set_the_direction_of_text_are_dropped_because_they_make_a_command_look_like_another()
	{
		// After U+202E the text reads backwards: what is shown is not what is run.
		Assert.AreEqual("echo ok", TerminalPaste.Clean("echo \u202a\u202b\u202c\u202d\u202eok\u2066\u2067\u2068\u2069\u061c\u200e\u200f"));
	}

	[TestMethod]
	public void Characters_next_to_the_dropped_ones_stay_the_dropped_ones_do_not_swallow_a_neighbour()
	{
		Assert.AreEqual("\u2029\u200d\u200b\u00a0", TerminalPaste.Clean("\u2029\u200d\u200b\u00a0"), "the zero-width joiner of emoji, the paragraph separator and the spaces are text");
	}

	[TestMethod]
	public void A_letter_just_outside_each_dropped_range_is_kept()
	{
		// The characters on both sides of the ranges: U+001F/U+0020, U+007E/U+007F/U+00A0, U+009F/U+00A0, U+2029/U+202A, U+202E/U+202F, U+2065/U+2066, U+2069/U+206A, U+061B/U+061C/U+061D, U+200D/U+200E, U+200F/U+2010.
		string kept = "\u0020\u007e\u00a0\u2029\u202f\u2065\u206a\u061b\u061d\u200d\u2010";

		Assert.AreEqual(kept, TerminalPaste.Clean(kept));
	}

	[TestMethod]
	public void The_number_of_line_breaks_is_the_number_of_carriage_returns_of_the_cleaned_text()
	{
		Assert.AreEqual(0, TerminalPaste.CountLineBreaks("one line"));
		Assert.AreEqual(2, TerminalPaste.CountLineBreaks(TerminalPaste.Clean("a\nb\r\nc")));
		Assert.AreEqual(3, TerminalPaste.CountLineBreaks("\r\r\r"));
		Assert.AreEqual(0, TerminalPaste.CountLineBreaks(string.Empty));
	}

	[TestMethod]
	public void A_paste_goes_to_the_program_as_utf8_and_without_markers_unless_the_program_asked_for_them()
	{
		CollectionAssert.AreEqual(Encoding.UTF8.GetBytes("a\r\u00e9\u20ac\U0001F600"), TerminalPaste.ToBytes("a\r\u00e9\u20ac\U0001F600", bracketed: false));
		CollectionAssert.AreEqual(Array.Empty<byte>(), TerminalPaste.ToBytes(string.Empty, bracketed: false));
	}

	[TestMethod]
	public void A_bracketed_paste_is_between_the_two_markers_that_tell_the_program_that_it_is_a_paste()
	{
		byte[] expected = [.. "\u001b[200~"u8, .. "a\rb"u8, .. "\u001b[201~"u8];

		CollectionAssert.AreEqual(expected, TerminalPaste.ToBytes("a\rb", bracketed: true));
		Assert.AreEqual("\u001b[200~", TerminalPaste.BracketStart);
		Assert.AreEqual("\u001b[201~", TerminalPaste.BracketEnd);
	}

	[TestMethod]
	public void A_bracketed_paste_of_nothing_is_the_two_markers()
	{
		byte[] expected = [.. "\u001b[200~"u8, .. "\u001b[201~"u8];

		CollectionAssert.AreEqual(expected, TerminalPaste.ToBytes(string.Empty, bracketed: true));
	}

	[TestMethod]
	public void Null_is_a_programming_error()
	{
		_ = Assert.ThrowsExactly<ArgumentNullException>(() => TerminalPaste.Clean(null!));
		_ = Assert.ThrowsExactly<ArgumentNullException>(() => TerminalPaste.CountLineBreaks(null!));
		_ = Assert.ThrowsExactly<ArgumentNullException>(() => TerminalPaste.ToBytes(null!, bracketed: false));
	}
}
