// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Text;
using FilenQ.NetworkTools.Dns;

namespace FilenQ.NetworkTools.Tests;

[TestClass]
public sealed class DnsRecordsTests
{
	private static string Label(params byte[] bytes)
	{
		StringBuilder text = new();

		DnsPresentation.AppendLabel(text, bytes);

		return text.ToString();
	}

	private static DnsRecord Record(DnsRecordData data, DnsRecordType type = DnsRecordType.A, ushort recordClass = 1, uint ttl = 300, string name = "example.com.")
		=> new(name, type, recordClass, ttl, data);

	// ---- a record as a line of a zone file ------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public void A_record_is_written_as_a_line_of_a_zone_file_with_tabs_between_its_fields()
	{
		DnsRecord record = Record(new DnsAddressData(IPAddress.Parse("192.0.2.1")));

		Assert.AreEqual("example.com.\t300\tIN\tA\t192.0.2.1", record.ToString());
		Assert.AreEqual("IN", record.ClassName);
		Assert.AreEqual("A", record.TypeName);
	}

	[TestMethod]
	[DataRow(1, "IN")]
	[DataRow(3, "CH")]
	[DataRow(4, "HS")]
	[DataRow(254, "NONE")]
	[DataRow(255, "ANY")]
	[DataRow(0, "CLASS0")]
	[DataRow(2, "CLASS2")]
	[DataRow(7, "CLASS7")]
	[DataRow(65535, "CLASS65535")]
	public void A_class_is_named_as_a_zone_file_names_it(int number, string expected)
		=> Assert.AreEqual(expected, Record(new DnsUnknownData([]), recordClass: (ushort)number).ClassName);

	[TestMethod]
	public void The_time_to_live_is_shown_as_a_server_sent_it_even_when_it_is_larger_than_a_resolver_would_accept()
	{
		Assert.Contains("\t4294967295\t", Record(new DnsUnknownData([]), ttl: uint.MaxValue).ToString());
		Assert.Contains("\t0\t", Record(new DnsUnknownData([]), ttl: 0).ToString());
		Assert.Contains("\t2147483648\t", Record(new DnsUnknownData([]), ttl: 2147483648).ToString());
	}

	[TestMethod]
	public void The_type_of_a_record_without_a_name_is_written_with_its_number()
		=> Assert.AreEqual("example.com.\t60\tIN\tTYPE65280\t\\# 3 0A0B0C", Record(new DnsUnknownData([0x0A, 0x0B, 0x0C]), (DnsRecordType)65280, ttl: 60).ToString());

	// ---- the data of each type --------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	[DataRow("192.0.2.1", "192.0.2.1")]
	[DataRow("0.0.0.0", "0.0.0.0")]
	[DataRow("2001:db8::1", "2001:db8::1")]
	[DataRow("2001:0db8:0000:0000:0000:0000:0000:0001", "2001:db8::1")]
	[DataRow("::1", "::1")]
	[DataRow("::", "::")]
	[DataRow("fe80::1", "fe80::1")]
	[DataRow("2001:db8:0:0:1:0:0:1", "2001:db8::1:0:0:1")]
	[DataRow("1:0:0:2:0:0:0:3", "1:0:0:2::3")]
	[DataRow("1:0:2:0:3:0:4:5", "1:0:2:0:3:0:4:5")]
	[DataRow("2001:0:0:1::1", "2001:0:0:1::1")]
	[DataRow("::2:0:0", "::2:0:0")]
	[DataRow("1::", "1::")]
	[DataRow("0:0:0:0:0:0:0:2", "::2")]
	[DataRow("::0.0.0.1", "::1")]
	[DataRow("1:2:3:4:5:6:7:8", "1:2:3:4:5:6:7:8")]
	[DataRow("ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff", "ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff")]
	[DataRow("::ffff:192.0.2.1", "::ffff:192.0.2.1")]
	[DataRow("::192.0.2.1", "::192.0.2.1")]
	[DataRow("::1.2.3.4", "::1.2.3.4")]
	[DataRow("0:0:0:0:0:0:ffff:ffff", "::255.255.255.255")]
	[DataRow("0:0:0:0:0:ffff:0:0", "::ffff:0.0.0.0")]
	[DataRow("64:ff9b::192.0.2.33", "64:ff9b::c000:221")]
	[DataRow("5efe::1.2.3.4", "5efe::102:304")]
	[DataRow("::5efe:1.2.3.4", "::5efe:102:304")]
	[DataRow("0:0:0:0:ffff::1.2.3.4", "::ffff:0:102:304")]
	public void An_address_is_written_in_its_short_form(string address, string expected)
		=> Assert.AreEqual(expected, new DnsAddressData(IPAddress.Parse(address)).ToString());

	[TestMethod]
	public void A_name_a_preference_and_a_target_are_written_as_a_zone_file_writes_them()
	{
		Assert.AreEqual("ns1.example.com.", new DnsNameData("ns1.example.com.").ToString());
		Assert.AreEqual("10 mail.example.com.", new DnsMxData(10, "mail.example.com.").ToString());
		Assert.AreEqual("0 .", new DnsMxData(0, ".").ToString());
		Assert.AreEqual("65535 x.", new DnsMxData(ushort.MaxValue, "x.").ToString());
		Assert.AreEqual("1 2 3 target.example.com.", new DnsSrvData(1, 2, 3, "target.example.com.").ToString());
		Assert.AreEqual("0 0 0 .", new DnsSrvData(0, 0, 0, ".").ToString());
	}

	[TestMethod]
	public void A_start_of_authority_is_written_with_its_five_numbers_in_order()
		=> Assert.AreEqual(
			"ns1.example.com. hostmaster.example.com. 2020010101 7200 3600 1209600 300",
			new DnsSoaData("ns1.example.com.", "hostmaster.example.com.", 2020010101, 7200, 3600, 1209600, 300).ToString());

	[TestMethod]
	public void A_start_of_authority_keeps_the_numbers_that_are_larger_than_a_signed_integer()
		=> Assert.AreEqual(
			"a. b. 4294967295 4294967294 4294967293 4294967292 4294967291",
			new DnsSoaData("a.", "b.", uint.MaxValue, uint.MaxValue - 1, uint.MaxValue - 2, uint.MaxValue - 3, uint.MaxValue - 4).ToString());

	[TestMethod]
	public void A_fingerprint_is_written_in_upper_case_hexadecimal_after_its_two_numbers()
	{
		Assert.AreEqual("1 1 0A0B0CDD", new DnsSshfpData(1, 1, [0x0A, 0x0B, 0x0C, 0xDD]).ToString());
		Assert.AreEqual("4 2 ", new DnsSshfpData(4, 2, []).ToString());
	}

	[TestMethod]
	public void Data_that_is_not_read_into_fields_is_written_as_the_generic_form_of_rfc_3597()
	{
		Assert.AreEqual("\\# 0", new DnsUnknownData([]).ToString());
		Assert.AreEqual("\\# 1 00", new DnsUnknownData([0]).ToString());
		Assert.AreEqual("\\# 4 DEADBEEF", new DnsUnknownData([0xDE, 0xAD, 0xBE, 0xEF]).ToString());
	}

	// ---- text and what a server may put in it ----------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public void Text_is_written_in_quotation_marks_one_string_after_another()
	{
		Assert.AreEqual("\"v=spf1 -all\"", new DnsTextData([Encoding.ASCII.GetBytes("v=spf1 -all")]).ToString());
		Assert.AreEqual("\"a\" \"b c\" \"\"", new DnsTextData([[(byte)'a'], Encoding.ASCII.GetBytes("b c"), []]).ToString());
	}

	[TestMethod]
	public void A_quotation_mark_a_backslash_and_a_byte_that_is_not_printable_are_written_as_escapes()
	{
		DnsTextData text = new([Encoding.Latin1.GetBytes("a \"b\\c"), [0x01, 0xFF, (byte)'z', 0x7F, 0x0A, 0x0D, 0x1B, 0x00]]);

		Assert.AreEqual("\"a \\\"b\\\\c\" \"\\001\\255z\\127\\010\\013\\027\\000\"", text.ToString());
	}

	[TestMethod]
	public void What_is_written_for_a_string_has_nothing_in_it_that_could_end_a_line_or_start_an_escape_sequence()
	{
		byte[] all = [.. Enumerable.Range(0, 256).Select(static i => (byte)i)];
		string written = new DnsTextData([all]).ToString();

		Assert.IsTrue(written.All(static c => c is >= ' ' and <= '~'), "Only printable ASCII is left.");
		Assert.IsFalse(written.Contains('\u001b', StringComparison.Ordinal));
		Assert.IsFalse(written.Contains('\n', StringComparison.Ordinal));
	}

	[TestMethod]
	public void The_text_of_strings_is_read_as_utf_8_put_together_and_made_safe_to_show()
	{
		Assert.AreEqual("v=spf1 include:example.org -all", new DnsTextData([Encoding.UTF8.GetBytes("v=spf1 include:"), Encoding.UTF8.GetBytes("example.org -all")]).Text);
		Assert.AreEqual("p\u0159\u00edklad", new DnsTextData([Encoding.UTF8.GetBytes("p\u0159\u00edklad")]).Text);
		Assert.AreEqual("a?b", new DnsTextData([Encoding.UTF8.GetBytes("a\u001bb")]).Text, "A control character is replaced.");
		Assert.AreEqual("a\ufffdb", new DnsTextData([[(byte)'a', 0xFF, (byte)'b']]).Text, "A byte that is not UTF-8 shows as the replacement character.");
		Assert.AreEqual(string.Empty, new DnsTextData([[]]).Text);
	}

	[TestMethod]
	public void The_text_of_strings_is_cut_at_the_limit()
	{
		byte[] block = Encoding.ASCII.GetBytes(new string('x', 255));
		DnsTextData text = new([.. Enumerable.Repeat(block, 40)]);

		Assert.AreEqual(DnsTextData.MaxTextLength, text.Text.Length);
		Assert.EndsWith("\u2026", text.Text);
	}

	[TestMethod]
	public void The_limit_of_the_text_is_4096_characters_and_a_text_of_that_length_is_not_cut()
	{
		static DnsTextData OfLength(int length)
			=> new([.. Enumerable.Range(0, (length + 254) / 255).Select(index => Encoding.ASCII.GetBytes(new string('x', Math.Min(255, length - (index * 255)))))]);

		Assert.AreEqual(4096, OfLength(4096).Text.Length);
		Assert.DoesNotContain("\u2026", OfLength(4096).Text, "A text that fits is not cut.");
		Assert.AreEqual(4096, OfLength(4097).Text.Length, "One character more is cut to the limit, and the cut shows.");
		Assert.EndsWith("\u2026", OfLength(4097).Text);
	}

	[TestMethod]
	public void A_certification_authority_record_is_written_with_its_flags_its_tag_and_its_value_in_quotation_marks()
	{
		Assert.AreEqual("0 issue \"letsencrypt.org\"", new DnsCaaData(0, "issue", Encoding.ASCII.GetBytes("letsencrypt.org")).ToString());
		Assert.AreEqual("128 iodef \"mailto:a@example.com\"", new DnsCaaData(128, "iodef", Encoding.ASCII.GetBytes("mailto:a@example.com")).ToString());
		Assert.AreEqual("0 issue \";\"", new DnsCaaData(0, "issue", Encoding.ASCII.GetBytes(";")).ToString());
		Assert.AreEqual("0 issue \"\"", new DnsCaaData(0, "issue", []).ToString());
		Assert.AreEqual("0 issue \"a\\\"b\\\\c\\255\"", new DnsCaaData(0, "issue", [(byte)'a', (byte)'"', (byte)'b', (byte)'\\', (byte)'c', 0xFF]).ToString());
	}

	// ---- labels of names --------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public void A_plain_label_is_written_as_it_is()
	{
		Assert.AreEqual("example", Label(Encoding.ASCII.GetBytes("example")));
		Assert.AreEqual("a-b_c*1", Label(Encoding.ASCII.GetBytes("a-b_c*1")));
		Assert.AreEqual(string.Empty, Label());
	}

	[TestMethod]
	[DataRow('"')]
	[DataRow('(')]
	[DataRow(')')]
	[DataRow('.')]
	[DataRow(';')]
	[DataRow('\\')]
	[DataRow('@')]
	[DataRow('$')]
	public void A_character_that_a_zone_file_treats_as_special_is_written_after_a_backslash(char special)
		=> Assert.AreEqual("a\\" + special + "b", Label((byte)'a', (byte)special, (byte)'b'));

	[TestMethod]
	[DataRow(0x00, "\\000")]
	[DataRow(0x09, "\\009")]
	[DataRow(0x0A, "\\010")]
	[DataRow(0x0D, "\\013")]
	[DataRow(0x1B, "\\027")]
	[DataRow(0x20, "\\032")]
	[DataRow(0x7F, "\\127")]
	[DataRow(0x80, "\\128")]
	[DataRow(0xC3, "\\195")]
	[DataRow(0xFF, "\\255")]
	public void A_byte_that_is_not_between_the_space_and_the_tilde_is_written_as_three_decimal_digits(int value, string expected)
		=> Assert.AreEqual("a" + expected + "b", Label((byte)'a', (byte)value, (byte)'b'));

	[TestMethod]
	public void Every_printable_character_that_is_not_special_is_written_as_it_is()
	{
		string special = "\"();.\\@$";

		foreach (int value in Enumerable.Range(0x21, 0x7E - 0x21 + 1))
		{
			char c = (char)value;

			if (!special.Contains(c, StringComparison.Ordinal))
				Assert.AreEqual(c.ToString(), Label((byte)c), $"0x{value:X2}");
		}
	}

	[TestMethod]
	public void A_label_written_for_every_possible_byte_has_only_printable_ascii_in_it()
	{
		byte[] all = [.. Enumerable.Range(0, 256).Select(static i => (byte)i)];
		string written = Label(all);

		Assert.IsTrue(written.All(static c => c is >= '!' and <= '~'), "Only visible ASCII is left.");
	}
}
