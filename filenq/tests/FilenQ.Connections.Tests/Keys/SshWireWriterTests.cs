// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.Keys;

namespace FilenQ.Connections.Tests.Keys;

/// <summary>The data types of RFC 4251 section 5, with the examples of the RFC.</summary>
[TestClass]
public sealed class SshWireWriterTests
{
	[TestMethod]
	public void A_uint32_is_four_bytes_big_endian()
	{
		// RFC 4251: 0x29b7f4aa is 29 b7 f4 aa.
		Assert.AreEqual("29b7f4aa", Hex(new SshWireWriter().WriteUInt32(0x29B7F4AA)));
		Assert.AreEqual("00000000", Hex(new SshWireWriter().WriteUInt32(0)));
		Assert.AreEqual("ffffffff", Hex(new SshWireWriter().WriteUInt32(uint.MaxValue)));
	}

	[TestMethod]
	public void A_string_is_its_length_and_its_bytes()
	{
		// RFC 4251: "testing" is 00 00 00 07 74 65 73 74 69 6e 67.
		Assert.AreEqual("0000000774657374696e67", Hex(new SshWireWriter().WriteString("testing")));
		Assert.AreEqual("0000000774657374696e67", Hex(new SshWireWriter().WriteString("testing"u8)));
		Assert.AreEqual("00000000", Hex(new SshWireWriter().WriteString(ReadOnlySpan<byte>.Empty)));
		Assert.AreEqual("00000000", Hex(new SshWireWriter().WriteString(string.Empty)));
	}

	[TestMethod]
	public void Text_is_written_in_utf8_and_the_length_is_that_of_the_bytes()
	{
		// "kůň" is five bytes in UTF-8 and three characters.
		Assert.AreEqual("000000056bc5afc588", Hex(new SshWireWriter().WriteString("kůň")));
	}

	// Positive numbers of the RFC, and the cases around its rules: zero is empty, leading zeros go, a set top bit gets one zero byte in front.
	[TestMethod]
	[DataRow("", "00000000")]
	[DataRow("00", "00000000")]
	[DataRow("000000", "00000000")]
	[DataRow("09a378f9b2e332a7", "0000000809a378f9b2e332a7")]
	[DataRow("9a378f9b2e332a7", "0000000809a378f9b2e332a7")]
	[DataRow("80", "000000020080")]
	[DataRow("0080", "000000020080")]
	[DataRow("00ff", "0000000200ff")]
	[DataRow("7f", "000000017f")]
	[DataRow("00007f", "000000017f")]
	[DataRow("0100", "000000020100")]
	[DataRow("ff", "0000000200ff")]
	[DataRow("ffff", "0000000300ffff")]
	public void An_mpint_has_no_leading_zeros_and_never_reads_as_negative(string unsignedHex, string expectedHex)
	{
		// An odd number of digits is a number written without its leading zero, as in the RFC.
		string padded = unsignedHex.Length % 2 == 0 ? unsignedHex : "0" + unsignedHex;

		Assert.AreEqual(expectedHex, Hex(new SshWireWriter().WriteMpint(Convert.FromHexString(padded))));
	}

	[TestMethod]
	public void Raw_bytes_and_single_bytes_are_written_as_they_are()
	{
		SshWireWriter writer = new();
		writer.WriteByte(1).WriteRaw([2, 3, 4]).WriteByte(5);

		Assert.AreEqual("0102030405", Hex(writer));
		Assert.AreEqual(5, writer.Length);
	}

	[TestMethod]
	public void The_buffer_grows_as_far_as_needed_and_keeps_what_was_written()
	{
		SshWireWriter writer = new(capacity: 4);
		byte[] big = new byte[10_000];
		new Random(3).NextBytes(big);

		writer.WriteUInt32(7).WriteString(big).WriteByte(9).WriteString(new string('a', 5000));

		byte[] written = writer.ToArray();
		Assert.AreEqual(4 + 4 + big.Length + 1 + 4 + 5000, written.Length);
		Assert.AreEqual(written.Length, writer.Length);
		CollectionAssert.AreEqual(big, written.AsSpan(8, big.Length).ToArray());
		Assert.AreEqual(9, written[8 + big.Length]);
	}

	[TestMethod]
	public void A_cleared_writer_is_empty_and_starts_again()
	{
		SshWireWriter writer = new();
		writer.WriteString("secret");

		writer.Clear();
		Assert.AreEqual(0, writer.Length);
		Assert.IsTrue(writer.AsSpan().IsEmpty);

		writer.WriteByte(1);
		Assert.AreEqual("01", Hex(writer));
	}

	[TestMethod]
	public void A_copy_does_not_change_when_the_writer_goes_on_or_is_cleared()
	{
		SshWireWriter writer = new();
		writer.WriteUInt32(1);
		byte[] copy = writer.ToArray();

		writer.WriteUInt32(2);
		writer.Clear();

		Assert.AreEqual("00000001", Convert.ToHexStringLower(copy));
	}

	private static string Hex(SshWireWriter writer)
		=> Convert.ToHexStringLower(writer.AsSpan());
}
