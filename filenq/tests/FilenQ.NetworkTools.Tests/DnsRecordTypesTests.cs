// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using FilenQ.NetworkTools.Dns;

namespace FilenQ.NetworkTools.Tests;

[TestClass]
public sealed class DnsRecordTypesTests
{
	// ---- the names of types ---------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	[DataRow(DnsRecordType.A, "A")]
	[DataRow(DnsRecordType.NS, "NS")]
	[DataRow(DnsRecordType.CNAME, "CNAME")]
	[DataRow(DnsRecordType.SOA, "SOA")]
	[DataRow(DnsRecordType.PTR, "PTR")]
	[DataRow(DnsRecordType.MX, "MX")]
	[DataRow(DnsRecordType.TXT, "TXT")]
	[DataRow(DnsRecordType.AAAA, "AAAA")]
	[DataRow(DnsRecordType.SRV, "SRV")]
	[DataRow(DnsRecordType.DS, "DS")]
	[DataRow(DnsRecordType.SSHFP, "SSHFP")]
	[DataRow(DnsRecordType.RRSIG, "RRSIG")]
	[DataRow(DnsRecordType.NSEC, "NSEC")]
	[DataRow(DnsRecordType.DNSKEY, "DNSKEY")]
	[DataRow(DnsRecordType.TLSA, "TLSA")]
	[DataRow(DnsRecordType.SVCB, "SVCB")]
	[DataRow(DnsRecordType.HTTPS, "HTTPS")]
	[DataRow(DnsRecordType.ANY, "ANY")]
	[DataRow(DnsRecordType.CAA, "CAA")]
	public void A_known_type_is_named_as_a_zone_file_names_it(DnsRecordType type, string expected)
		=> Assert.AreEqual(expected, DnsRecordTypes.Name(type));

	[TestMethod]
	[DataRow(0)]
	[DataRow(3)]
	[DataRow(41)]
	[DataRow(99)]
	[DataRow(256)]
	[DataRow(65280)]
	[DataRow(65535)]
	public void A_type_without_a_name_is_written_as_type_and_its_number(int number)
		=> Assert.AreEqual("TYPE" + number.ToString(CultureInfo.InvariantCulture), DnsRecordTypes.Name((DnsRecordType)number));

	[TestMethod]
	public void The_numbers_of_the_known_types_are_the_ones_that_the_protocol_assigns()
	{
		// RFC 1035, 3596, 2782, 4034, 4255, 6844 and 6698, and the registry of IANA for SVCB and HTTPS.
		int[] expected = [1, 2, 5, 6, 12, 15, 16, 28, 33, 43, 44, 46, 47, 48, 52, 64, 65, 255, 257];

		CollectionAssert.AreEquivalent(expected, Enum.GetValues<DnsRecordType>().Select(static type => (int)type).ToArray());
	}

	[TestMethod]
	public void Every_known_name_is_read_back_to_its_type_in_any_case()
	{
		foreach (DnsRecordType type in Enum.GetValues<DnsRecordType>())
		{
			string name = DnsRecordTypes.Name(type);

			foreach (string written in new[] { name, name.ToLowerInvariant(), name[..1] + name[1..].ToLowerInvariant(), "  " + name + "\t" })
			{
				Assert.IsTrue(DnsRecordTypes.TryParse(written, out DnsRecordType parsed), written);
				Assert.AreEqual(type, parsed, written);
			}
		}
	}

	[TestMethod]
	[DataRow("TYPE1", 1)]
	[DataRow("type28", 28)]
	[DataRow("Type257", 257)]
	[DataRow("TYPE65280", 65280)]
	[DataRow("TYPE65535", 65535)]
	[DataRow("TYPE00001", 1)]
	[DataRow("TYPE99", 99)]
	public void A_type_can_be_written_as_type_and_its_number(string written, int expected)
	{
		Assert.IsTrue(DnsRecordTypes.TryParse(written, out DnsRecordType parsed));
		Assert.AreEqual((DnsRecordType)expected, parsed);
	}

	[TestMethod]
	public void A_type_without_a_name_is_read_back_from_its_written_form()
	{
		foreach (int number in new[] { 3, 99, 256, 65280, 65534 })
		{
			DnsRecordType type = (DnsRecordType)number;

			Assert.IsTrue(DnsRecordTypes.TryParse(DnsRecordTypes.Name(type), out DnsRecordType parsed));
			Assert.AreEqual(type, parsed);
		}
	}

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow("   ")]
	[DataRow("TYPE")]
	[DataRow("TYPE0")]
	[DataRow("TYPE000000")]
	[DataRow("TYPE000001")]
	[DataRow("TYPE065535")]
	[DataRow("TYPE65536")]
	[DataRow("TYPE100000")]
	[DataRow("TYPE-1")]
	[DataRow("TYPE+1")]
	[DataRow("TYPE 1")]
	[DataRow("TYPE1x")]
	[DataRow("TYPE0x1")]
	[DataRow("TYPE\uff11")]
	[DataRow("1")]
	[DataRow("28")]
	[DataRow("AAA")]
	[DataRow("AAAAA")]
	[DataRow("A A")]
	[DataRow("MXX")]
	[DataRow("ANYTHING")]
	[DataRow("AXFR")]
	[DataRow("OPT")]
	public void A_text_that_is_not_the_name_of_a_type_is_not_read(string? written)
	{
		Assert.IsFalse(DnsRecordTypes.TryParse(written, out DnsRecordType parsed));
		Assert.AreEqual(default, parsed);
	}

	// ---- what may be asked ---------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	[DataRow(1)]
	[DataRow(2)]
	[DataRow(5)]
	[DataRow(6)]
	[DataRow(12)]
	[DataRow(15)]
	[DataRow(16)]
	[DataRow(28)]
	[DataRow(33)]
	[DataRow(43)]
	[DataRow(44)]
	[DataRow(46)]
	[DataRow(47)]
	[DataRow(48)]
	[DataRow(52)]
	[DataRow(64)]
	[DataRow(65)]
	[DataRow(255)]
	[DataRow(257)]
	[DataRow(99)]
	[DataRow(65280)]
	[DataRow(65534)]
	public void A_type_of_data_can_be_asked_for(int number)
	{
		Assert.IsTrue(DnsRecordTypes.CanBeAsked((DnsRecordType)number, out string? reason));
		Assert.IsNull(reason);
	}

	[TestMethod]
	[DataRow(0, "reserved")]
	[DataRow(65535, "reserved")]
	[DataRow(251, "zone transfer")]
	[DataRow(252, "zone transfer")]
	[DataRow(41, "OPT")]
	[DataRow(249, "TKEY")]
	[DataRow(250, "TKEY")]
	public void A_type_that_is_not_a_lookup_is_refused_with_its_reason(int number, string word)
	{
		Assert.IsFalse(DnsRecordTypes.CanBeAsked((DnsRecordType)number, out string? reason));
		Assert.Contains(word, reason);
	}

	[TestMethod]
	public void A_question_cannot_ask_for_a_type_that_is_refused()
	{
		foreach (int number in new[] { 0, 41, 249, 250, 251, 252, 65535 })
		{
			ArgumentException error = Assert.ThrowsExactly<ArgumentException>(() => new DnsQuestion(DnsName.Parse("example.com"), (DnsRecordType)number));

			Assert.AreEqual("type", error.ParamName);
		}
	}

	[TestMethod]
	public void A_question_needs_a_name()
		=> Assert.ThrowsExactly<ArgumentNullException>(() => new DnsQuestion(null!, DnsRecordType.A));

	[TestMethod]
	public void A_question_is_written_as_a_person_writes_it()
	{
		Assert.AreEqual("example.com. MX", new DnsQuestion(DnsName.Parse("Example.com"), DnsRecordType.MX).ToString());
		Assert.AreEqual("example.com. TYPE65280", new DnsQuestion(DnsName.Parse("example.com"), (DnsRecordType)65280).ToString());
	}

	[TestMethod]
	public void Two_questions_are_equal_when_their_name_and_type_are()
	{
		Assert.AreEqual(new DnsQuestion(DnsName.Parse("EXAMPLE.com"), DnsRecordType.A), new DnsQuestion(DnsName.Parse("example.com."), DnsRecordType.A));
		Assert.AreNotEqual(new DnsQuestion(DnsName.Parse("example.com"), DnsRecordType.A), new DnsQuestion(DnsName.Parse("example.com"), DnsRecordType.AAAA));
	}

	// ---- response codes -------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	[DataRow(0, "NOERROR")]
	[DataRow(1, "FORMERR")]
	[DataRow(2, "SERVFAIL")]
	[DataRow(3, "NXDOMAIN")]
	[DataRow(4, "NOTIMP")]
	[DataRow(5, "REFUSED")]
	[DataRow(6, "YXDOMAIN")]
	[DataRow(7, "YXRRSET")]
	[DataRow(8, "NXRRSET")]
	[DataRow(9, "NOTAUTH")]
	[DataRow(10, "NOTZONE")]
	[DataRow(16, "BADVERS")]
	[DataRow(23, "BADCOOKIE")]
	[DataRow(11, "RCODE11")]
	[DataRow(15, "RCODE15")]
	[DataRow(17, "RCODE17")]
	[DataRow(4095, "RCODE4095")]
	public void A_response_code_is_named_as_dig_names_it(int code, string expected)
		=> Assert.AreEqual(expected, DnsResponseCodes.Name((DnsResponseCode)code));
}
