// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.NetworkTools.Http;

namespace FilenQ.NetworkTools.Tests;

/// <summary>What a body that a server chose becomes when it is shown: text that cannot move a cursor or reverse a line, or the first bytes in hexadecimal.</summary>
[TestClass]
public sealed class BodyTextTests
{
	private static string Text(byte[] bytes, bool mayBeCut = false)
	{
		Assert.IsTrue(BodyText.TryDecode(bytes, mayBeCut, out string? text));

		return text;
	}

	private static string Text(string utf8)
		=> Text(Encoding.UTF8.GetBytes(utf8));

	[TestMethod]
	public void Plain_text_is_shown_as_it_is_with_its_line_breaks_and_tabs()
	{
		Assert.AreEqual("Hello,\n\tworld!\n", Text("Hello,\n\tworld!\n"));
		Assert.AreEqual(string.Empty, Text(""));
		Assert.AreEqual("<html>\n<body>caf\u00e9 \u4e2d\u6587 \U0001F600</body>\n</html>", Text("<html>\n<body>caf\u00e9 \u4e2d\u6587 \U0001F600</body>\n</html>"));
	}

	[TestMethod]
	public void A_carriage_return_before_a_line_feed_is_dropped_and_one_on_its_own_is_replaced()
	{
		Assert.AreEqual("a\nb\nc", Text("a\r\nb\r\nc"));
		Assert.AreEqual("a?b", Text("a\rb"));
		Assert.AreEqual("a?", Text("a\r"));
		Assert.AreEqual("a?\n", Text("a\r\r\n"));
		Assert.AreEqual("\n\n", Text("\r\n\r\n"));
	}

	[TestMethod]
	public void A_byte_order_mark_at_the_start_is_not_shown_and_one_elsewhere_is_replaced()
	{
		Assert.AreEqual("text", Text([0xEF, 0xBB, 0xBF, (byte)'t', (byte)'e', (byte)'x', (byte)'t']));
		Assert.AreEqual("a?b", Text([(byte)'a', 0xEF, 0xBB, 0xBF, (byte)'b']));
		Assert.AreEqual("?", Text([0xEF, 0xBB, 0xBF, 0xEF, 0xBB, 0xBF]));
	}

	[TestMethod]
	[DataRow("a\u001b[2Jb", "a?[2Jb")]
	[DataRow("a\u0007b", "a?b")]
	[DataRow("a\u0008b", "a?b")]
	[DataRow("a\u000bb", "a?b")]
	[DataRow("a\u000cb", "a?b")]
	[DataRow("a\u007fb", "a?b")]
	[DataRow("a\u0085b", "a?b")]
	[DataRow("a\u009bb", "a?b")]
	[DataRow("a\u202eb", "a?b")]
	[DataRow("a\u2066b", "a?b")]
	[DataRow("a\u200bb", "a?b")]
	[DataRow("a\u2028b", "a?b")]
	[DataRow("a\u2029b", "a?b")]
	[DataRow("a\ue000b", "a?b")]
	public void A_control_character_a_character_that_changes_the_direction_of_text_and_a_separator_are_replaced(string text, string shown)
	{
		Assert.AreEqual(shown, Text(text));
	}

	[TestMethod]
	public void A_nul_means_the_body_is_not_text()
	{
		Assert.IsFalse(BodyText.TryDecode("a\0b"u8, false, out string? text));
		Assert.IsNull(text);
		Assert.IsFalse(BodyText.TryDecode([0], true, out _));
	}

	[TestMethod]
	[DataRow(new byte[] { 0xFF })]
	[DataRow(new byte[] { 0xC0, 0x80 })]
	[DataRow(new byte[] { 0xC3, 0x28 })]
	[DataRow(new byte[] { 0xE2, 0x82 })]
	[DataRow(new byte[] { 0xED, 0xA0, 0x80 })]
	[DataRow(new byte[] { 0xF4, 0x90, 0x80, 0x80 })]
	[DataRow(new byte[] { 0x89, 0x50, 0x4E, 0x47 })]
	[DataRow(new byte[] { 0x1F, 0x8B, 0x08, 0x00 })]
	public void Bytes_that_are_not_utf8_are_not_text(byte[] bytes)
	{
		Assert.IsFalse(BodyText.TryDecode(bytes, false, out string? text));
		Assert.IsNull(text);
	}

	[TestMethod]
	public void Half_of_a_character_at_the_end_is_the_cut_of_a_body_that_was_not_read_in_full_and_an_error_otherwise()
	{
		byte[] cut = [.. Encoding.UTF8.GetBytes("ab"), 0xE2, 0x82];

		Assert.AreEqual("ab", Text(cut, mayBeCut: true));
		Assert.IsFalse(BodyText.TryDecode(cut, false, out _));

		byte[] fourByteCut = [.. Encoding.UTF8.GetBytes("a"), 0xF0, 0x9F, 0x98];

		Assert.AreEqual("a", Text(fourByteCut, mayBeCut: true));
	}

	[TestMethod]
	public void Half_of_a_character_in_the_middle_is_an_error_even_when_the_body_was_cut()
	{
		Assert.IsFalse(BodyText.TryDecode([0xE2, 0x82, (byte)'a', (byte)'b'], true, out _));
		Assert.IsFalse(BodyText.TryDecode([(byte)'a', 0xFF, (byte)'b'], true, out _));
	}

	[TestMethod]
	public void A_body_that_is_nothing_but_the_cut_of_one_character_is_empty_text()
	{
		Assert.AreEqual(string.Empty, Text([0xE2], mayBeCut: true));
	}

	// ---- hexadecimal --------------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public void The_first_bytes_are_shown_as_pairs_of_lower_case_hexadecimal_digits()
	{
		Assert.AreEqual("89 50 4e 47 0d 0a 1a 0a", BodyText.Hex([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], 64));
		Assert.AreEqual("00", BodyText.Hex([0], 64));
		Assert.AreEqual("0a ff", BodyText.Hex([0x0A, 0xFF], 2));
		Assert.AreEqual(string.Empty, BodyText.Hex([], 64));
	}

	[TestMethod]
	public void Only_as_many_bytes_as_are_asked_for_are_shown()
	{
		byte[] bytes = [.. Enumerable.Range(0, 100).Select(static i => (byte)i)];

		Assert.AreEqual(64 * 3 - 1, BodyText.Hex(bytes, HttpProbe.MaxHexBytes).Length);
		Assert.AreEqual("00 01 02", BodyText.Hex(bytes, 3));
		Assert.AreEqual("00", BodyText.Hex(bytes, 1));
		Assert.AreEqual(string.Empty, BodyText.Hex(bytes, 0));
	}
}
