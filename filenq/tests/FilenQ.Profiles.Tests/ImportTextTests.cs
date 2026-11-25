// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.Profiles.Import;

namespace FilenQ.Profiles.Tests;

[TestClass]
public sealed class ImportTextTests
{
	private const string Sample = "Host příklad\r\n  HostName 日本語.example\r\n";

	[TestMethod]
	public void Text_without_a_byte_order_mark_is_utf8()
		=> Assert.AreEqual(Sample, ImportText.Decode(Encoding.UTF8.GetBytes(Sample)));

	[TestMethod]
	public void A_utf8_byte_order_mark_says_so_and_is_not_part_of_the_text()
		=> Assert.AreEqual(Sample, ImportText.Decode([.. new byte[] { 0xEF, 0xBB, 0xBF }, .. Encoding.UTF8.GetBytes(Sample)]));

	[TestMethod]
	public void A_little_endian_utf16_byte_order_mark_says_so_and_is_not_part_of_the_text()
		=> Assert.AreEqual(Sample, ImportText.Decode([.. new byte[] { 0xFF, 0xFE }, .. Encoding.Unicode.GetBytes(Sample)]));

	[TestMethod]
	public void A_big_endian_utf16_byte_order_mark_says_so_and_is_not_part_of_the_text()
		=> Assert.AreEqual(Sample, ImportText.Decode([.. new byte[] { 0xFE, 0xFF }, .. Encoding.BigEndianUnicode.GetBytes(Sample)]));

	[TestMethod]
	public void Nothing_and_a_mark_alone_are_empty_text()
	{
		Assert.AreEqual(string.Empty, ImportText.Decode([]));
		Assert.AreEqual(string.Empty, ImportText.Decode([0xEF, 0xBB, 0xBF]));
		Assert.AreEqual(string.Empty, ImportText.Decode([0xFF, 0xFE]));
		Assert.AreEqual(string.Empty, ImportText.Decode([0xFE, 0xFF]));
	}

	[TestMethod]
	public void A_byte_that_is_no_part_of_a_character_becomes_the_replacement_character_and_the_rest_stays()
	{
		Assert.AreEqual("Host a\uFFFDb", ImportText.Decode([.. "Host a"u8.ToArray(), 0xFF, .. "b"u8.ToArray()]));
		Assert.AreEqual("a\uFFFD", ImportText.Decode([(byte)'a', 0xC3]), "a character that is cut short");
	}

	[TestMethod]
	public void Two_bytes_that_only_look_like_a_mark_are_text_when_they_are_not_at_the_start()
	{
		Assert.AreEqual("a\uFEFF", ImportText.Decode([(byte)'a', 0xEF, 0xBB, 0xBF]), "a mark behind the first byte is a character like any other");
		Assert.AreEqual("\uFFFD", ImportText.Decode([0xFE]), "one byte is not a mark");
		Assert.AreEqual("\uFFFD", ImportText.Decode([0xEF, 0xBB]), "two bytes of a three-byte mark are not one");
	}

	[TestMethod]
	public void No_bytes_at_all_is_refused()
		=> _ = Assert.Throws<ArgumentNullException>(() => ImportText.Decode(null!));
}
