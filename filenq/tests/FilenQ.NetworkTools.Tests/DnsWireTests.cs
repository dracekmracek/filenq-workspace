// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Net;
using System.Text;
using FilenQ.NetworkTools.Dns;

namespace FilenQ.NetworkTools.Tests;

/// <summary>
/// The bytes of the protocol. A message is written here by hand (<see cref="WireBuilder"/>, or hexadecimal digits that were copied from the RFCs and from what <c>dig</c> sends) and never by the code that is
/// tested, so that a mistake of the reader and the same mistake of the writer cannot hide each other.
/// </summary>
[TestClass]
public sealed class DnsWireTests
{
	private static readonly DnsQuestion ExampleA = new(DnsName.Parse("example.com"), DnsRecordType.A);

	/// <summary>The start of a response to a question about <c>example.com</c>: the header and the question, which ends at offset 29.</summary>
	private static WireBuilder Message(int answers = 0, int authority = 0, int additional = 0, int flags = 0x8180, int id = 0x1234, string name = "example.com", int type = 1)
		=> new WireBuilder().Header(id, flags, 1, answers, authority, additional).Question(name, type);

	private static DnsResponse Parse(byte[] message)
	{
		Assert.IsTrue(DnsResponseParser.TryParse(message, out DnsResponse? response, out string? problem), problem);
		Assert.IsNull(problem);

		return response;
	}

	private static string Problem(byte[] message)
	{
		Assert.IsFalse(DnsResponseParser.TryParse(message, out DnsResponse? response, out string? problem), "The message must not be read.");
		Assert.IsNull(response);
		Assert.IsNotNull(problem);

		return problem;
	}

	private static T DataOf<T>(DnsRecord record)
		where T : DnsRecordData
	{
		Assert.IsInstanceOfType<T>(record.Data);

		return (T)record.Data;
	}

	/// <summary>A message with an answer whose owner is a pointer to the question and whose data is written as the test says.</summary>
	private static byte[] OneAnswer(int type, Action<WireBuilder> data, int recordClass = 1, long ttl = 300)
		=> Message(1).Record(static b => b.Pointer(12), type, recordClass, ttl, data).ToArray();

	// ---- the question that is sent ---------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public void The_question_that_is_sent_is_the_bytes_of_the_rfc_with_the_edns_record_after_it()
	{
		byte[] query = DnsQueryWriter.Build(0x1234, ExampleA, new DnsQueryOptions(), edns: true);

		// Header (ID, RD, one question, one additional), the question, then the EDNS record: the root, OPT, 1232 bytes, extended code 0, version 0, no flags, no options.
		CollectionAssert.AreEqual(
			Convert.FromHexString("123401000001000000000001" + "076578616d706c6503636f6d00" + "00010001" + "00" + "0029" + "04d0" + "00" + "00" + "0000" + "0000"),
			query);
	}

	[TestMethod]
	public void A_question_without_the_edns_record_has_no_additional_section()
	{
		byte[] query = DnsQueryWriter.Build(0xABCD, ExampleA, new DnsQueryOptions(), edns: false);

		CollectionAssert.AreEqual(
			Convert.FromHexString("abcd01000001000000000000" + "076578616d706c6503636f6d00" + "00010001"),
			query);
	}

	[TestMethod]
	public void The_flags_of_the_options_are_written_into_the_header_and_the_record()
	{
		DnsQueryOptions options = new() { RecursionDesired = false };

		Assert.AreEqual(0x0000, DnsQueryInfo.Read(DnsQueryWriter.Build(1, ExampleA, options, true)).Flags);
		Assert.AreEqual(0x0100, DnsQueryInfo.Read(DnsQueryWriter.Build(1, ExampleA, new DnsQueryOptions(), true)).Flags);
		Assert.AreEqual(0x0110, DnsQueryInfo.Read(DnsQueryWriter.Build(1, ExampleA, new DnsQueryOptions { CheckingDisabled = true }, true)).Flags);
		Assert.AreEqual(0x0010, DnsQueryInfo.Read(DnsQueryWriter.Build(1, ExampleA, new DnsQueryOptions { RecursionDesired = false, CheckingDisabled = true }, true)).Flags);
	}

	[TestMethod]
	public void The_do_bit_is_in_the_flags_of_the_edns_record_and_in_nothing_else()
	{
		byte[] plain = DnsQueryWriter.Build(7, ExampleA, new DnsQueryOptions(), true);
		byte[] signed = DnsQueryWriter.Build(7, ExampleA, new DnsQueryOptions { DnssecOk = true }, true);

		Assert.IsFalse(DnsQueryInfo.Read(plain).DnssecOk);
		Assert.IsTrue(DnsQueryInfo.Read(signed).DnssecOk);

		// Only the first of the two flag bytes of the record differs (and nothing before it).
		int different = plain.Select((b, i) => (b, i)).Count(pair => pair.b != signed[pair.i]);

		Assert.AreEqual(1, different);
		Assert.AreEqual(0x80, signed[^4]);
		Assert.AreEqual(0x00, signed[^3]);
	}

	[TestMethod]
	[DataRow(512, "0200")]
	[DataRow(1232, "04d0")]
	[DataRow(1452, "05ac")]
	[DataRow(4096, "1000")]
	public void The_size_of_datagram_is_written_in_the_class_of_the_edns_record(int size, string expected)
	{
		byte[] query = DnsQueryWriter.Build(7, ExampleA, new DnsQueryOptions { UdpPayloadSize = size }, true);

		Assert.AreEqual(expected, Convert.ToHexString(query.AsSpan(query.Length - 8, 2)).ToLowerInvariant());
		Assert.AreEqual(size, DnsQueryInfo.Read(query).EdnsPayloadSize);
	}

	[TestMethod]
	[DataRow(DnsRecordType.A, "0001")]
	[DataRow(DnsRecordType.NS, "0002")]
	[DataRow(DnsRecordType.MX, "000f")]
	[DataRow(DnsRecordType.TXT, "0010")]
	[DataRow(DnsRecordType.AAAA, "001c")]
	[DataRow(DnsRecordType.ANY, "00ff")]
	[DataRow(DnsRecordType.CAA, "0101")]
	[DataRow((DnsRecordType)65280, "ff00")]
	public void The_type_is_written_after_the_name_and_the_class_is_always_the_internet(DnsRecordType type, string expectedType)
	{
		byte[] query = DnsQueryWriter.Build(7, new DnsQuestion(DnsName.Parse("a.b"), type), new DnsQueryOptions(), false);

		// "a.b": 12 + 1+1 + 1+1 + 1 = 17, so the type is at 17 and the class after it.
		Assert.AreEqual(expectedType, Convert.ToHexString(query.AsSpan(17, 2)).ToLowerInvariant());
		Assert.AreEqual("0001", Convert.ToHexString(query.AsSpan(19, 2)));
	}

	[TestMethod]
	[DataRow(0)]
	[DataRow(1)]
	[DataRow(0x7FFF)]
	[DataRow(0x8000)]
	[DataRow(0xFFFF)]
	public void The_id_is_written_in_the_first_two_bytes(int id)
	{
		byte[] query = DnsQueryWriter.Build((ushort)id, ExampleA, new DnsQueryOptions(), true);

		Assert.AreEqual(id, (query[0] << 8) | query[1]);
		Assert.AreEqual(id, DnsQueryInfo.Read(query).Id);
	}

	[TestMethod]
	public void The_root_is_asked_about_with_a_single_zero_for_a_name()
	{
		byte[] query = DnsQueryWriter.Build(1, new DnsQuestion(DnsName.Root, DnsRecordType.NS), new DnsQueryOptions(), false);

		CollectionAssert.AreEqual(Convert.FromHexString("000101000001000000000000" + "00" + "0002" + "0001"), query);
	}

	[TestMethod]
	public void The_longest_name_makes_a_query_that_a_reader_that_is_not_ours_reads_as_it_was_asked()
	{
		string text = string.Join('.', new string('a', 63), new string('b', 63), new string('c', 63), new string('d', 61));
		byte[] query = DnsQueryWriter.Build(1, new DnsQuestion(DnsName.Parse(text), DnsRecordType.TXT), new DnsQueryOptions(), true);
		DnsQueryInfo info = DnsQueryInfo.Read(query);

		Assert.AreEqual(text + ".", info.Name);
		Assert.AreEqual(16, info.Type);
		Assert.AreEqual(1, info.Class);
		Assert.AreEqual(12 + 255 + 4 + 11, query.Length);
	}

	[TestMethod]
	public void What_is_sent_is_read_back_by_the_parser_as_a_question_with_the_edns_record()
	{
		byte[] query = DnsQueryWriter.Build(0x5A5A, new DnsQuestion(DnsName.Parse("Www.Example.com"), DnsRecordType.MX), new DnsQueryOptions { DnssecOk = true, UdpPayloadSize = 1400 }, true);
		DnsResponse parsed = Parse(query);

		Assert.AreEqual(0x5A5A, parsed.Id);
		Assert.AreEqual(DnsHeaderBits.RecursionDesired, parsed.Flags);
		Assert.AreEqual(new DnsQuestionSection("www.example.com.", DnsRecordType.MX, 1), parsed.Question);
		Assert.IsEmpty(parsed.Answers);
		Assert.IsEmpty(parsed.Authority);
		Assert.IsEmpty(parsed.Additional);
		Assert.AreEqual(1400, parsed.Edns!.UdpPayloadSize);
		Assert.IsTrue(parsed.Edns.DnssecOk);
		Assert.AreEqual(query.Length, parsed.Size);
	}

	// ---- what an answer says ---------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public void An_answer_with_one_address_is_read_with_every_field()
	{
		byte[] message = Message(1).Answer(1, 3600, static b => b.Bytes(93, 184, 216, 34)).ToArray();
		DnsResponse response = Parse(message);

		Assert.AreEqual(0x1234, response.Id);
		Assert.AreEqual(0, response.Opcode);
		Assert.AreEqual(DnsResponseCode.NoError, response.Code);
		Assert.AreEqual(DnsHeaderBits.Response | DnsHeaderBits.RecursionDesired | DnsHeaderBits.RecursionAvailable, response.Flags);
		Assert.AreEqual(new DnsQuestionSection("example.com.", DnsRecordType.A, 1), response.Question);
		Assert.HasCount(1, response.Answers);
		Assert.IsEmpty(response.Authority);
		Assert.IsEmpty(response.Additional);
		Assert.IsNull(response.Edns);
		Assert.AreEqual(message.Length, response.Size);
		Assert.IsFalse(response.IsTruncated);
		Assert.IsFalse(response.IsAuthoritative);

		DnsRecord record = response.Answers[0];

		Assert.AreEqual("example.com.", record.Name);
		Assert.AreEqual(DnsRecordType.A, record.Type);
		Assert.AreEqual(1, record.Class);
		Assert.AreEqual(3600u, record.Ttl);
		Assert.AreEqual(IPAddress.Parse("93.184.216.34"), DataOf<DnsAddressData>(record).Address);
		Assert.AreEqual("example.com.\t3600\tIN\tA\t93.184.216.34", record.ToString());
	}

	[TestMethod]
	public void A_response_to_the_question_that_is_the_example_of_rfc_1035_is_read_with_its_compressed_names()
	{
		// RFC 1035, section 4.1.4: F.ISI.ARPA is written in full once; FOO.F.ISI.ARPA is a label and a pointer to it, ARPA a pointer to the last label of it, and the root is a zero.
		WireBuilder builder = new WireBuilder().Header(0x0042, 0x8400, 1, 3, 1, 0);
		int f = builder.Position;

		_ = builder.Label("F");

		int isi = builder.Position;

		_ = builder.Label("ISI");

		int arpa = builder.Position;

		_ = builder.Label("ARPA").U8(0).U16(1).U16(1);
		_ = builder.Record(b => b.Label("FOO").Pointer(f), 1, 1, 10, static b => b.Bytes(1, 2, 3, 4));
		_ = builder.Record(b => b.Pointer(isi), 2, 1, 20, b => b.Label("NS").Pointer(isi));
		_ = builder.Record(b => b.Pointer(arpa), 16, 1, 30, static b => b.U8(2).Bytes((byte)'h', (byte)'i'));
		_ = builder.Record(static b => b.U8(0), 2, 1, 40, b => b.Pointer(arpa));

		DnsResponse response = Parse(builder.ToArray());

		Assert.AreEqual("F.ISI.ARPA.", response.Question!.Name);
		Assert.AreEqual("FOO.F.ISI.ARPA.", response.Answers[0].Name);
		Assert.AreEqual("ISI.ARPA.", response.Answers[1].Name);
		Assert.AreEqual("NS.ISI.ARPA.", DataOf<DnsNameData>(response.Answers[1]).Name);
		Assert.AreEqual("ARPA.", response.Answers[2].Name);
		Assert.AreEqual("\"hi\"", response.Answers[2].Data.ToString());
		Assert.AreEqual(".", response.Authority[0].Name);
		Assert.AreEqual("ARPA.", DataOf<DnsNameData>(response.Authority[0]).Name);
		Assert.IsTrue(response.IsAuthoritative);
	}

	[TestMethod]
	public void The_flags_of_the_header_are_read_one_by_one()
	{
		(int Bit, DnsHeaderBits Expected)[] cases =
		[
			(0x8000, DnsHeaderBits.Response),
			(0x0400, DnsHeaderBits.Authoritative),
			(0x0200, DnsHeaderBits.Truncated),
			(0x0100, DnsHeaderBits.RecursionDesired),
			(0x0080, DnsHeaderBits.RecursionAvailable),
			(0x0020, DnsHeaderBits.AuthenticData),
			(0x0010, DnsHeaderBits.CheckingDisabled),
			(0x0000, DnsHeaderBits.None),
		];

		foreach ((int bit, DnsHeaderBits expected) in cases)
		{
			DnsResponse response = Parse(Message(flags: bit).ToArray());

			Assert.AreEqual(expected, response.Flags, $"0x{bit:X4}");
			Assert.AreEqual(0, response.Opcode);
			Assert.AreEqual(DnsResponseCode.NoError, response.Code);
		}
	}

	[TestMethod]
	public void The_reserved_bit_and_the_opcode_and_the_code_are_not_flags()
	{
		// The Z bit (0x0040) is reserved, the opcode is bits 11 to 14 and the code is the last four bits: none of them is reported as a flag.
		DnsResponse response = Parse(Message(flags: 0x0040 | (4 << 11) | 5).ToArray());

		Assert.AreEqual(DnsHeaderBits.None, response.Flags);
		Assert.AreEqual(4, response.Opcode);
		Assert.AreEqual(DnsResponseCode.Refused, response.Code);
	}

	[TestMethod]
	public void The_opcode_and_the_response_code_take_every_value_that_four_bits_hold()
	{
		for (int value = 0; value < 16; value++)
		{
			DnsResponse response = Parse(Message(flags: 0x8000 | (value << 11) | value).ToArray());

			Assert.AreEqual(value, response.Opcode);
			Assert.AreEqual((DnsResponseCode)value, response.Code);
		}
	}

	[TestMethod]
	public void The_response_code_is_completed_by_the_extended_code_of_the_edns_record()
	{
		// RFC 6891: the high eight bits of a twelve-bit code are in the record, the low four in the header.
		(int Extended, int Header, DnsResponseCode Expected)[] cases =
		[
			(0, 0, DnsResponseCode.NoError),
			(0, 3, DnsResponseCode.NameError),
			(1, 0, DnsResponseCode.BadVersion),
			(1, 7, DnsResponseCode.BadCookie),
			(0xFF, 0xF, (DnsResponseCode)4095),
			(2, 1, (DnsResponseCode)33),
		];

		foreach ((int extended, int header, DnsResponseCode expected) in cases)
		{
			DnsResponse response = Parse(Message(additional: 1, flags: 0x8000 | header).Opt(1232, extendedCode: extended).ToArray());

			Assert.AreEqual(expected, response.Code, $"{extended}/{header}");
		}
	}

	[TestMethod]
	public void An_answer_without_a_question_is_read_when_it_holds_none()
	{
		byte[] message = new WireBuilder().Header(0x4242, 0x8182, 0, 0, 0, 0).ToArray();
		DnsResponse response = Parse(message);

		Assert.IsNull(response.Question);
		Assert.AreEqual(DnsResponseCode.ServerFailure, response.Code);
		Assert.AreEqual(12, response.Size);
	}

	// ---- the data of each type ---------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public void An_ipv6_address_is_read_from_sixteen_bytes()
	{
		DnsResponse response = Parse(OneAnswer(28, static b => b.Hex("2001 0db8 0000 0000 0000 0000 0000 0001")));

		Assert.AreEqual(IPAddress.Parse("2001:db8::1"), DataOf<DnsAddressData>(response.Answers[0]).Address);
		Assert.AreEqual(DnsRecordType.AAAA, response.Answers[0].Type);
	}

	[TestMethod]
	public void A_name_server_an_alias_and_a_pointer_are_read_as_names_in_full_or_compressed()
	{
		DnsResponse response = Parse(Message(3)
			.Answer(2, 1, static b => b.Label("ns1").Pointer(12))
			.Answer(5, 2, static b => b.Name("target.example.org"))
			.Answer(12, 3, static b => b.U8(0))
			.ToArray());

		Assert.AreEqual("ns1.example.com.", DataOf<DnsNameData>(response.Answers[0]).Name);
		Assert.AreEqual("target.example.org.", DataOf<DnsNameData>(response.Answers[1]).Name);
		Assert.AreEqual(".", DataOf<DnsNameData>(response.Answers[2]).Name);
		Assert.AreEqual(DnsRecordType.NS, response.Answers[0].Type);
		Assert.AreEqual(DnsRecordType.CNAME, response.Answers[1].Type);
		Assert.AreEqual(DnsRecordType.PTR, response.Answers[2].Type);
	}

	[TestMethod]
	public void A_mail_exchanger_is_read_with_its_preference()
	{
		DnsResponse response = Parse(OneAnswer(15, static b => b.U16(10).Label("mail").Pointer(12)));
		DnsMxData data = DataOf<DnsMxData>(response.Answers[0]);

		Assert.AreEqual(10, data.Preference);
		Assert.AreEqual("mail.example.com.", data.Exchange);
	}

	[TestMethod]
	public void Text_is_read_as_the_strings_that_it_is_made_of()
	{
		DnsResponse response = Parse(OneAnswer(16, static b => b.U8(5).Bytes("hello"u8.ToArray()).U8(0).U8(2).Bytes((byte)'h', (byte)'i')));
		DnsTextData data = DataOf<DnsTextData>(response.Answers[0]);

		Assert.HasCount(3, data.Strings);
		CollectionAssert.AreEqual("hello"u8.ToArray(), data.Strings[0]);
		Assert.IsEmpty(data.Strings[1]);
		CollectionAssert.AreEqual("hi"u8.ToArray(), data.Strings[2]);
		Assert.AreEqual("hellohi", data.Text);
	}

	[TestMethod]
	public void A_string_of_text_can_be_255_bytes_long()
	{
		DnsResponse response = Parse(OneAnswer(16, static b => b.U8(255).Bytes([.. Enumerable.Repeat((byte)'x', 255)])));

		Assert.AreEqual(255, DataOf<DnsTextData>(response.Answers[0]).Strings[0].Length);
	}

	[TestMethod]
	public void A_start_of_authority_is_read_with_its_two_names_and_five_numbers()
	{
		DnsResponse response = Parse(OneAnswer(6, static b => b.Label("ns1").Pointer(12).Label("hostmaster").Pointer(12).U32(2020010101).U32(7200).U32(3600).U32(1209600).U32(300)));

		Assert.AreEqual("ns1.example.com. hostmaster.example.com. 2020010101 7200 3600 1209600 300", DataOf<DnsSoaData>(response.Answers[0]).ToString());
	}

	[TestMethod]
	public void A_service_is_read_with_its_priority_weight_port_and_target()
	{
		DnsResponse response = Parse(OneAnswer(33, static b => b.U16(1).U16(2).U16(5060).Label("sip").Pointer(12)));
		DnsSrvData data = DataOf<DnsSrvData>(response.Answers[0]);

		Assert.AreEqual(1, data.Priority);
		Assert.AreEqual(2, data.Weight);
		Assert.AreEqual(5060, data.Port);
		Assert.AreEqual("sip.example.com.", data.Target);
	}

	[TestMethod]
	public void A_certification_authority_record_is_read_with_its_flags_tag_and_value()
	{
		DnsResponse response = Parse(OneAnswer(257, static b => b.U8(128).U8(5).Bytes("issue"u8.ToArray()).Bytes("letsencrypt.org"u8.ToArray())));
		DnsCaaData data = DataOf<DnsCaaData>(response.Answers[0]);

		Assert.AreEqual(128, data.Flags);
		Assert.AreEqual("issue", data.Tag);
		Assert.AreEqual("letsencrypt.org", Encoding.ASCII.GetString(data.Value));
	}

	[TestMethod]
	public void A_certification_authority_record_of_three_bytes_has_a_tag_of_one_letter_and_no_value()
	{
		DnsCaaData data = DataOf<DnsCaaData>(Parse(OneAnswer(257, static b => b.U8(0).U8(1).Bytes((byte)'a'))).Answers[0]);

		Assert.AreEqual("a", data.Tag);
		Assert.IsEmpty(data.Value);
	}

	[TestMethod]
	public void A_tag_of_15_bytes_is_the_longest_that_a_certification_authority_record_has()
	{
		DnsCaaData data = DataOf<DnsCaaData>(Parse(OneAnswer(257, static b => b.U8(0).U8(15).Bytes("abcdefghijklmno"u8.ToArray()).Bytes("v"u8.ToArray()))).Answers[0]);

		Assert.AreEqual("abcdefghijklmno", data.Tag);
		Assert.AreEqual("v", Encoding.ASCII.GetString(data.Value));
		Assert.IsInstanceOfType<DnsUnknownData>(Parse(OneAnswer(257, static b => b.U8(0).U8(16).Bytes("abcdefghijklmnop"u8.ToArray()).Bytes("v"u8.ToArray()))).Answers[0].Data);
	}

	[TestMethod]
	[DataRow(3, 2)]
	[DataRow(5, 4)]
	[DataRow(15, 14)]
	public void A_certification_authority_record_whose_tag_is_cut_short_by_one_byte_is_kept_as_the_bytes_that_it_is(int tagLength, int tagBytes)
	{
		byte[] data = [0, (byte)tagLength, .. new string('a', tagBytes).Select(static c => (byte)c)];

		Assert.IsInstanceOfType<DnsUnknownData>(Parse(OneAnswer(257, b => b.Bytes(data))).Answers[0].Data);
	}

	[TestMethod]
	public void A_certification_authority_record_may_have_an_empty_value()
	{
		DnsCaaData data = DataOf<DnsCaaData>(Parse(OneAnswer(257, static b => b.U8(0).U8(5).Bytes("issue"u8.ToArray()))).Answers[0]);

		Assert.IsEmpty(data.Value);
		Assert.AreEqual("0 issue \"\"", data.ToString());
	}

	[TestMethod]
	public void A_fingerprint_of_a_key_is_read_with_its_algorithm_and_type()
	{
		DnsSshfpData data = DataOf<DnsSshfpData>(Parse(OneAnswer(44, static b => b.U8(4).U8(2).Hex("0a0b0cdd"))).Answers[0]);

		Assert.AreEqual(4, data.Algorithm);
		Assert.AreEqual(2, data.FingerprintType);
		CollectionAssert.AreEqual(new byte[] { 0x0A, 0x0B, 0x0C, 0xDD }, data.Fingerprint);
	}

	[TestMethod]
	public void A_fingerprint_of_one_byte_is_still_a_fingerprint()
	{
		DnsSshfpData data = DataOf<DnsSshfpData>(Parse(OneAnswer(44, static b => b.U8(1).U8(1).U8(0xAB))).Answers[0]);

		Assert.AreEqual(1, data.Algorithm);
		Assert.AreEqual(1, data.FingerprintType);
		CollectionAssert.AreEqual(new byte[] { 0xAB }, data.Fingerprint);
	}

	[TestMethod]
	[DataRow(43, "DS")]
	[DataRow(46, "RRSIG")]
	[DataRow(47, "NSEC")]
	[DataRow(48, "DNSKEY")]
	[DataRow(52, "TLSA")]
	[DataRow(64, "SVCB")]
	[DataRow(65, "HTTPS")]
	[DataRow(65280, "TYPE65280")]
	[DataRow(99, "TYPE99")]
	public void Data_that_has_no_fields_is_kept_as_the_bytes_that_it_is(int type, string typeName)
	{
		DnsResponse response = Parse(OneAnswer(type, static b => b.Hex("00 01 ff 7e")));
		DnsRecord record = response.Answers[0];

		Assert.AreEqual(typeName, record.TypeName);
		CollectionAssert.AreEqual(new byte[] { 0x00, 0x01, 0xFF, 0x7E }, DataOf<DnsUnknownData>(record).Bytes);
		Assert.AreEqual("\\# 4 0001FF7E", record.Data.ToString());
	}

	[TestMethod]
	public void A_record_without_data_is_kept_as_no_bytes()
	{
		DnsResponse response = Parse(OneAnswer(65280, static _ => { }));

		Assert.IsEmpty(DataOf<DnsUnknownData>(response.Answers[0]).Bytes);
		Assert.AreEqual("\\# 0", response.Answers[0].Data.ToString());
	}

	[TestMethod]
	[DataRow(1)]
	[DataRow(2)]
	[DataRow(3)]
	[DataRow(4)]
	[DataRow(254)]
	[DataRow(255)]
	[DataRow(1000)]
	[DataRow(0)]
	public void Data_of_a_class_that_is_not_the_internet_is_kept_as_bytes_whatever_its_type(int recordClass)
	{
		DnsResponse response = Parse(OneAnswer(1, static b => b.Bytes(192, 0, 2, 1), recordClass));
		DnsRecord record = response.Answers[0];

		Assert.AreEqual(recordClass, record.Class);

		if (recordClass is 1)
			Assert.AreEqual(IPAddress.Parse("192.0.2.1"), DataOf<DnsAddressData>(record).Address);
		else
			CollectionAssert.AreEqual(new byte[] { 192, 0, 2, 1 }, DataOf<DnsUnknownData>(record).Bytes);
	}

	[TestMethod]
	public void The_time_to_live_is_kept_as_it_was_sent_with_every_bit()
	{
		DnsResponse response = Parse(Message(4)
			.Answer(1, 0, static b => b.Bytes(1, 1, 1, 1))
			.Answer(1, 0x7FFFFFFF, static b => b.Bytes(1, 1, 1, 2))
			.Answer(1, 0x80000000, static b => b.Bytes(1, 1, 1, 3))
			.Answer(1, 0xFFFFFFFF, static b => b.Bytes(1, 1, 1, 4))
			.ToArray());

		CollectionAssert.AreEqual(new[] { 0u, 0x7FFFFFFFu, 0x80000000u, 0xFFFFFFFFu }, response.Answers.Select(static r => r.Ttl).ToArray());
	}

	// ---- data that is not of the form of its type -----------------------------------------------------------------------------------------------------------

	[TestMethod]
	[DataRow(1, "01 02 03")]
	[DataRow(1, "01 02 03 04 05")]
	[DataRow(1, "")]
	[DataRow(28, "20 01 0d b8 00 00 00 00 00 00 00 00 00 00 00")]
	[DataRow(28, "20 01 0d b8 00 00 00 00 00 00 00 00 00 00 00 01 02")]
	[DataRow(2, "03 6e 73 31 00 99")]
	[DataRow(5, "03 6e 73 31")]
	[DataRow(12, "05 61 62")]
	[DataRow(15, "00 0a")]
	[DataRow(15, "00 0a 00 99")]
	[DataRow(15, "00 0a 04 6d 61 69 6c 00 00")]
	[DataRow(16, "")]
	[DataRow(16, "05 61 62")]
	[DataRow(16, "02 61 62 03 63")]
	[DataRow(6, "01 61 00 01 62 00 00 00 00 01")]
	[DataRow(6, "01 61 00 01 62 00 00 00 00 01 00 00 00 02 00 00 00 03 00 00 00 04 00 00 00 05 99")]
	[DataRow(33, "00 01 00 02 00 03")]
	[DataRow(33, "00 01 00 02 00 03 00 99")]
	[DataRow(257, "00 00")]
	[DataRow(257, "00 00 61")]
	[DataRow(257, "00 05 61 62")]
	[DataRow(257, "00 10 61 62 63 64 65 66 67 68 69 6a 6b 6c 6d 6e 6f 70 71")]
	[DataRow(257, "00 05 69 73 73 75 21 61")]
	[DataRow(44, "01 01")]
	[DataRow(44, "01")]
	public void Data_of_a_known_type_that_is_not_of_its_form_is_kept_as_bytes_and_the_other_records_are_still_read(int type, string hex)
	{
		byte[] bytes = Convert.FromHexString(hex.Replace(" ", string.Empty, StringComparison.Ordinal));
		DnsResponse response = Parse(Message(2)
			.Answer(type, 1, b => b.Bytes(bytes))
			.Answer(1, 2, static b => b.Bytes(9, 9, 9, 9))
			.ToArray());

		CollectionAssert.AreEqual(bytes, DataOf<DnsUnknownData>(response.Answers[0]).Bytes);
		Assert.AreEqual(IPAddress.Parse("9.9.9.9"), DataOf<DnsAddressData>(response.Answers[1]).Address);
	}

	[TestMethod]
	public void A_name_inside_the_data_that_points_forward_makes_the_data_bytes_and_not_a_failure_of_the_message()
	{
		// The pointer of the name of the target points to the end of the message, which is after it.
		DnsResponse response = Parse(OneAnswer(2, static b => b.Label("ns").Pointer(0x3000)));

		Assert.IsInstanceOfType<DnsUnknownData>(response.Answers[0].Data);
	}

	// ---- names -------------------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public void A_pointer_to_an_earlier_name_is_followed_and_the_name_goes_on_after_it()
	{
		// The second answer is "x.www" followed by a pointer to "example.com" of the question at 12 ("www" is a label of its own, then the name of the question).
		WireBuilder builder = Message(2);

		_ = builder.Record(static b => b.Label("www").Pointer(12), 1, 1, 1, static b => b.Bytes(1, 1, 1, 1));
		_ = builder.Record(static b => b.Label("x").Pointer(12), 1, 1, 1, static b => b.Bytes(1, 1, 1, 2));

		DnsResponse response = Parse(builder.ToArray());

		Assert.AreEqual("www.example.com.", response.Answers[0].Name);
		Assert.AreEqual("x.example.com.", response.Answers[1].Name);
	}

	[TestMethod]
	public void A_pointer_to_a_name_that_is_itself_a_pointer_is_followed_to_the_end()
	{
		WireBuilder builder = Message(2);
		int first = builder.Position;

		_ = builder.Record(b => b.Label("a").Pointer(12), 1, 1, 1, static b => b.Bytes(1, 1, 1, 1));
		_ = builder.Record(b => b.Label("b").Pointer(first), 1, 1, 1, static b => b.Bytes(1, 1, 1, 2));

		DnsResponse response = Parse(builder.ToArray());

		Assert.AreEqual("a.example.com.", response.Answers[0].Name);
		Assert.AreEqual("b.a.example.com.", response.Answers[1].Name);
	}

	[TestMethod]
	public void A_name_may_follow_sixteen_pointers_and_not_seventeen()
	{
		foreach ((int hops, bool readable) in new[] { (1, true), (2, true), (15, true), (16, true), (17, false), (18, false), (61, false) })
		{
			// The data of the first record (of a type that is not read) is a chain of pointers, each to the one before it and the first to the name of the question. The owner of the second record
			// is a pointer to the last of the chain, so that its name takes the pointer of its own and every pointer of the chain.
			List<int> places = [];
			WireBuilder builder = new WireBuilder().Header(1, 0x8180, 1, 2, 0, 0).Question("example.com", 1);

			_ = builder.Record(static b => b.Pointer(12), 65280, 1, 1, b =>
			{
				int target = 12;

				for (int i = 0; i < hops - 1; i++)
				{
					places.Add(b.Position);
					_ = b.Pointer(target);
					target = places[^1];
				}
			});
			_ = builder.Record(b => b.Pointer(places.Count is 0 ? 12 : places[^1]), 1, 1, 1, static b => b.Bytes(1, 1, 1, 1));

			bool ok = DnsResponseParser.TryParse(builder.ToArray(), out DnsResponse? response, out string? problem);

			Assert.AreEqual(readable, ok, $"{hops} pointers: {problem}");

			if (readable)
				Assert.AreEqual("example.com.", response!.Answers[1].Name);
			else
				Assert.Contains("too many pointers", problem!);
		}
	}

	[TestMethod]
	[DataRow(256)]
	[DataRow(257)]
	[DataRow(511)]
	[DataRow(512)]
	[DataRow(1000)]
	[DataRow(4000)]
	public void A_pointer_may_point_to_any_place_before_it_and_not_only_to_one_of_the_first_256_bytes(int place)
	{
		// The first answer is filler that puts the name of the second where the test wants it; the owner of the third is a pointer to that name (its first byte is 0xC1 or more for these places).
		WireBuilder builder = new WireBuilder().Header(1, 0x8180, 1, 3, 0, 0).Question("example.com", 1);

		_ = builder.Answer(65280, 1, b => b.Bytes(new byte[place - 41]));

		Assert.AreEqual(place, builder.Position, "The name of the second answer starts where the test says.");

		_ = builder.Record("later.example.org", 65280, 1, 1, static _ => { });
		_ = builder.Record(b => b.Pointer(place), 1, 1, 1, static b => b.Bytes(1, 2, 3, 4));

		DnsResponse response = Parse(builder.ToArray());

		Assert.AreEqual("later.example.org.", response.Answers[1].Name);
		Assert.AreEqual("later.example.org.", response.Answers[2].Name);
		Assert.AreEqual(IPAddress.Parse("1.2.3.4"), DataOf<DnsAddressData>(response.Answers[2]).Address);
	}

	[TestMethod]
	public void A_name_that_a_pointer_leads_to_is_read_to_its_end_even_where_it_runs_past_the_data_of_the_record_with_the_pointer()
	{
		// The data of the first answer is the length of a label of 63 bytes, which cover the whole of the second answer and most of the third; the root that ends the name is the last byte of the third.
		// The data of the second answer is a pointer to the length of that label. Only the part of a name that is written in the data of a record is bound by that data.
		int labelAt = 0;
		WireBuilder builder = new WireBuilder().Header(1, 0x8180, 1, 3, 0, 0).Question("example.com", 1);

		_ = builder.Answer(65280, 1, b =>
		{
			labelAt = b.Position;
			_ = b.U8(63);
		});
		_ = builder.Answer(5, 1, b => b.Pointer(labelAt));
		_ = builder.Answer(65280, 1, static b => b.Bytes(new byte[37]).U8(0));

		DnsResponse response = Parse(builder.ToArray());

		Assert.IsInstanceOfType<DnsNameData>(response.Answers[1].Data);
		Assert.IsInstanceOfType<DnsUnknownData>(response.Answers[2].Data);
	}

	[TestMethod]
	public void A_label_of_63_bytes_and_a_name_of_255_bytes_are_read()
	{
		string name = string.Join('.', new string('a', 63), new string('b', 63), new string('c', 63), new string('d', 61));
		DnsResponse response = Parse(new WireBuilder().Header(1, 0x8180, 1, 1, 0, 0).Question(name, 1).Answer(1, 1, static b => b.Bytes(1, 2, 3, 4)).ToArray());

		Assert.AreEqual(name + ".", response.Question!.Name);
		Assert.AreEqual(name + ".", response.Answers[0].Name);
	}

	[TestMethod]
	public void A_name_of_256_bytes_is_refused()
	{
		string name = string.Join('.', new string('a', 63), new string('b', 63), new string('c', 63), new string('d', 62));

		Assert.Contains("longer than 255", Problem(new WireBuilder().Header(1, 0x8180, 1, 0, 0, 0).Question(name, 1).ToArray()));
	}

	[TestMethod]
	public void A_name_that_grows_beyond_255_bytes_through_a_pointer_is_refused()
	{
		// Four labels of 63 bytes come to 253 with their lengths; a pointer to the name of the question adds more than the limit allows.
		string longName = string.Join('.', new string('a', 63), new string('b', 63), new string('c', 63), new string('d', 55));
		WireBuilder builder = new WireBuilder().Header(1, 0x8180, 1, 1, 0, 0).Question(longName, 1);

		_ = builder.Record(static b => b.Label("0123456789").Pointer(12), 1, 1, 1, static b => b.Bytes(1, 2, 3, 4));

		Assert.Contains("longer than 255", Problem(builder.ToArray()));
	}

	[TestMethod]
	[DataRow(0x40)]
	[DataRow(0x41)]
	[DataRow(0x7F)]
	[DataRow(0x80)]
	[DataRow(0xBF)]
	public void A_part_of_a_name_that_is_neither_a_label_nor_a_pointer_is_refused(int first)
	{
		byte[] message = new WireBuilder().Header(1, 0x8180, 1, 0, 0, 0).U8(first).Bytes(1, 2, 3).U8(0).U16(1).U16(1).ToArray();

		Assert.Contains("kind that is not supported", Problem(message));
	}

	[TestMethod]
	public void A_pointer_must_point_back_and_not_to_itself_or_further()
	{
		// Pointer to a place after the pointer, to the pointer itself, and to the byte before the pointer's own second byte.
		foreach (Func<int, int> target in new Func<int, int>[] { position => position + 2, position => position, position => position + 1, position => position + 200 })
		{
			WireBuilder builder = Message(1);
			int at = builder.Position;
			byte[] message = builder.Record(b => b.Pointer(target(at)), 1, 1, 1, static b => b.Bytes(1, 2, 3, 4)).ToArray();

			Assert.Contains("does not point back", Problem(message));
		}
	}

	[TestMethod]
	[DataRow(0)]
	[DataRow(5)]
	[DataRow(11)]
	public void A_pointer_must_not_point_into_the_header(int target)
	{
		byte[] message = Message(1).Record(b => b.Pointer(target), 1, 1, 1, static b => b.Bytes(1, 2, 3, 4)).ToArray();

		Assert.Contains("does not point back", Problem(message));
	}

	[TestMethod]
	public void Two_pointers_that_point_at_each_other_are_refused_whatever_their_order()
	{
		// A loop needs a pointer that points forward, so one of the two is refused at once; no reader that follows pointers without that rule ever finishes.
		WireBuilder builder = Message(1);
		int first = builder.Position;
		byte[] message = builder.Record(b => b.Pointer(first + 12), 1, 1, 1, static b => b.Bytes(1, 2, 3, 4)).ToArray();

		Assert.Contains("does not point back", Problem(message));
	}

	[TestMethod]
	public void A_name_without_its_end_is_refused()
	{
		// The label says five bytes and the message ends after four; and labels that are whole but never end in a zero. (The messages are long enough for the counts of the header: a shorter one is refused for them.)
		byte[] header = new WireBuilder().Header(1, 0x8180, 1, 0, 0, 0).ToArray();

		Assert.Contains("part of a name runs past the end", Problem([.. header, 5, (byte)'a', (byte)'b', (byte)'c', (byte)'d']));
		Assert.Contains("A name runs past the end", Problem([.. header, 1, (byte)'a', 1, (byte)'b', 1, (byte)'c']));
		Assert.Contains("larger than the message can hold", Problem(header));
	}

	[TestMethod]
	public void A_pointer_that_is_cut_short_is_refused()
		=> Assert.Contains("pointer in a name is cut short", Problem([.. new WireBuilder().Header(1, 0x8180, 1, 0, 0, 0).ToArray(), 1, (byte)'a', 1, (byte)'b', 0xC0]));

	[TestMethod]
	public void A_name_inside_a_record_is_not_read_past_the_end_of_the_data_of_the_record()
	{
		// The data says that it is three bytes long, but the name in it needs more: the bytes after the data are the next record, which the name must not use.
		WireBuilder builder = Message(2);

		_ = builder.Record(static b => b.Pointer(12), 2, 1, 1, static b => b.Label("n"));
		_ = builder.Record(static b => b.Pointer(12), 1, 1, 1, static b => b.Bytes(1, 2, 3, 4));

		DnsResponse response = Parse(builder.ToArray());

		Assert.IsInstanceOfType<DnsUnknownData>(response.Answers[0].Data);
		Assert.IsInstanceOfType<DnsAddressData>(response.Answers[1].Data);
	}

	[TestMethod]
	public void The_bytes_of_a_name_are_written_as_a_zone_file_writes_them()
	{
		// A dot, a quotation mark, a backslash, a space, a control character and a byte above 127 inside labels.
		byte[] message = new WireBuilder()
			.Header(1, 0x8180, 1, 0, 0, 0)
			.U8(7).Bytes((byte)'a', (byte)'.', (byte)'b', (byte)'"', (byte)'\\', (byte)' ', 0x1B)
			.U8(2).Bytes(0xFF, 0x00)
			.U8(0)
			.U16(1).U16(1)
			.ToArray();

		Assert.AreEqual("a\\.b\\\"\\\\\\032\\027.\\255\\000.", Parse(message).Question!.Name);
	}

	[TestMethod]
	public void The_root_as_a_name_is_a_single_dot()
		=> Assert.AreEqual(".", Parse(new WireBuilder().Header(1, 0x8180, 1, 0, 0, 0).Question(".", 2).ToArray()).Question!.Name);

	// ---- the structure ------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	[DataRow(0)]
	[DataRow(1)]
	[DataRow(11)]
	public void A_message_shorter_than_a_header_is_refused(int length)
		=> Assert.Contains("12 bytes", Problem(new byte[length]));

	[TestMethod]
	public void A_message_with_two_questions_is_refused()
		=> Assert.Contains("more than one question", Problem(new WireBuilder().Header(1, 0x8180, 2, 0, 0, 0).Question("a.b", 1).Question("c.d", 1).ToArray()));

	[TestMethod]
	public void Counts_that_the_message_cannot_hold_are_refused_before_anything_is_made_of_them()
	{
		// 65535 records in each section, and not a byte of data after the question.
		byte[] message = new WireBuilder().Header(1, 0x8180, 1, 0xFFFF, 0xFFFF, 0xFFFF).Question("a.b", 1).ToArray();
		Stopwatch clock = Stopwatch.StartNew();

		Assert.Contains("larger than the message can hold", Problem(message));
		Assert.IsLessThan(1000, clock.ElapsedMilliseconds);
	}

	[TestMethod]
	public void A_count_that_is_one_more_than_the_records_that_follow_is_refused()
	{
		// The counts can be held (two records of eleven bytes at least), so the second record is looked for and its name is not there.
		byte[] oneMissing = Message(2).Answer(1, 1, static b => b.Bytes(1, 2, 3, 4)).ToArray();

		Assert.Contains("past the end", Problem(oneMissing));
	}

	[TestMethod]
	public void A_count_that_is_one_less_than_the_records_that_follow_is_refused_because_bytes_are_left()
	{
		byte[] oneExtra = Message(1).Answer(1, 1, static b => b.Bytes(1, 2, 3, 4)).Answer(1, 1, static b => b.Bytes(5, 6, 7, 8)).ToArray();

		Assert.Contains("after its last record", Problem(oneExtra));
	}

	[TestMethod]
	[DataRow(500, 0, 0)]
	[DataRow(0, 500, 0)]
	[DataRow(0, 0, 500)]
	[DataRow(0, 300, 200)]
	public void A_count_that_the_message_cannot_hold_is_refused_in_whichever_section_it_is(int answers, int authority, int additional)
	{
		byte[] message = new WireBuilder().Header(1, 0x8180, 1, answers, authority, additional).Question(".", 1).ToArray();

		Assert.Contains("larger than the message can hold", Problem(message));
	}

	[TestMethod]
	public void A_record_takes_at_least_eleven_bytes_and_the_counts_of_the_header_are_judged_by_that()
	{
		// A question of the root (5 bytes) and a record of the root whose data is empty (11 bytes) are the smallest that the counts promise, and such a message is read.
		byte[] smallest = [.. new WireBuilder().Header(1, 0x8180, 1, 0, 0, 1).Question(".", 1).Record(static b => b.U8(0), 65280, 1, 1, static _ => { }).ToArray()];
		byte[] oneByteShort = [.. new WireBuilder().Header(1, 0x8180, 1, 0, 0, 1).Question(".", 1).ToArray(), .. new byte[10]];

		Assert.HasCount(1, Parse(smallest).Additional);
		Assert.Contains("larger than the message can hold", Problem(oneByteShort));
	}

	[TestMethod]
	public void A_single_byte_after_the_last_record_is_refused()
	{
		byte[] message = [.. Message(1).Answer(1, 1, static b => b.Bytes(1, 2, 3, 4)).ToArray(), 0];

		Assert.Contains("after its last record", Problem(message));
	}

	[TestMethod]
	[DataRow(0)]
	[DataRow(1)]
	[DataRow(2)]
	[DataRow(3)]
	public void A_question_that_is_cut_short_is_refused(int bytesAfterTheName)
	{
		// The type and the class take four bytes after the name; the message ends after none, one, two or three of them.
		byte[] message = new WireBuilder().Header(1, 0x8180, 1, 0, 0, 0).Name("a.b").Bytes(new byte[bytesAfterTheName]).ToArray();

		Assert.Contains("question is cut short", Problem(message));
	}

	[TestMethod]
	public void The_data_of_a_record_that_runs_past_the_end_is_refused()
	{
		// The record says that it has 100 bytes of data and the message ends after four.
		byte[] message = Message(1).Record(static b => b.Pointer(12), 1, 1, 1, static b => b.Bytes(1, 2, 3, 4)).ToArray();

		message[^6] = 0;
		message[^5] = 100;

		Assert.Contains("runs past the end", Problem(message));
	}

	[TestMethod]
	public void A_record_that_is_cut_short_before_its_data_is_refused()
	{
		// Counts of one answer, which has a name and four of the ten bytes after it: the sizes of the records are checked against the counts first, so a message with the right counts is built.
		byte[] message = new WireBuilder().Header(1, 0x8180, 1, 0, 0, 1).Question("a.b", 1).Pointer(12).Bytes(0, 1, 0, 1).Bytes(0, 0, 0, 0, 0).ToArray();

		Assert.IsFalse(DnsResponseParser.TryParse(message, out _, out string? problem));
		Assert.IsNotNull(problem);
	}

	[TestMethod]
	public void A_message_with_two_thousand_records_is_read_without_delay()
	{
		WireBuilder builder = Message(2000);

		for (int i = 0; i < 2000; i++)
			_ = builder.Answer(1, 60, static b => b.Bytes(10, 0, 0, 1));

		Stopwatch clock = Stopwatch.StartNew();
		DnsResponse response = Parse(builder.ToArray());

		Assert.HasCount(2000, response.Answers);
		Assert.IsLessThan(2000, clock.ElapsedMilliseconds);
	}

	// ---- the edns record ----------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public void The_edns_record_is_read_and_is_not_one_of_the_additional_records()
	{
		byte[] message = Message(additional: 2)
			.Answer(1, 1, static b => b.Bytes(1, 2, 3, 4))
			.Opt(1232, version: 0, flags: 0x8000, options: static b => b.U16(10).U16(8).Bytes(1, 2, 3, 4, 5, 6, 7, 8).U16(15).U16(0))
			.ToArray();
		DnsResponse response = Parse(message);

		Assert.HasCount(1, response.Additional);
		Assert.AreEqual(DnsRecordType.A, response.Additional[0].Type);
		Assert.AreEqual(1232, response.Edns!.UdpPayloadSize);
		Assert.AreEqual(0, response.Edns.Version);
		Assert.IsTrue(response.Edns.DnssecOk);
		CollectionAssert.AreEqual(new ushort[] { 10, 15 }, response.Edns.OptionCodes.ToArray());
	}

	[TestMethod]
	public void An_edns_record_without_the_do_bit_and_with_another_version_is_read_as_it_is()
	{
		DnsResponse response = Parse(Message(additional: 1).Opt(4096, version: 3, flags: 0x7FFF).ToArray());

		Assert.AreEqual(4096, response.Edns!.UdpPayloadSize);
		Assert.AreEqual(3, response.Edns.Version);
		Assert.IsFalse(response.Edns.DnssecOk);
		Assert.IsEmpty(response.Edns.OptionCodes);
	}

	[TestMethod]
	public void A_second_edns_record_is_refused()
		=> Assert.Contains("more than one EDNS", Problem(Message(additional: 2).Opt(1232).Opt(1232).ToArray()));

	[TestMethod]
	public void An_edns_record_in_the_answer_or_the_authority_section_is_refused()
	{
		Assert.Contains("not the additional section", Problem(Message(1).Opt(1232).ToArray()));
		Assert.Contains("not the additional section", Problem(Message(authority: 1).Opt(1232).ToArray()));
	}

	[TestMethod]
	public void An_edns_record_that_is_not_owned_by_the_root_is_refused()
	{
		byte[] message = Message(additional: 1).Record(static b => b.Name("a.b"), 41, 1232, 0, static _ => { }).ToArray();

		Assert.Contains("not owned by the root", Problem(message));
	}

	[TestMethod]
	public void An_option_of_the_edns_record_that_is_cut_short_is_refused()
	{
		Assert.Contains("option of the EDNS record is cut short", Problem(Message(additional: 1).Opt(1232, options: static b => b.U16(10).U8(0)).ToArray()));
		Assert.Contains("runs past the end of the record", Problem(Message(additional: 1).Opt(1232, options: static b => b.U16(10).U16(9).Bytes(1, 2, 3)).ToArray()));
	}

	[TestMethod]
	public void An_option_of_the_edns_record_whose_data_is_short_by_one_byte_is_refused_and_one_that_fits_exactly_is_read()
	{
		Assert.Contains("runs past the end of the record", Problem(Message(additional: 1).Opt(1232, options: static b => b.U16(10).U16(1)).ToArray()));
		Assert.Contains("runs past the end of the record", Problem(Message(additional: 1).Opt(1232, options: static b => b.U16(10).U16(4).Bytes(1, 2, 3)).ToArray()));
		CollectionAssert.AreEqual(new ushort[] { 10 }, Parse(Message(additional: 1).Opt(1232, options: static b => b.U16(10).U16(3).Bytes(1, 2, 3)).ToArray()).Edns!.OptionCodes.ToArray());
	}

	// ---- no partial result, no exception, no waiting ------------------------------------------------------------------------------------------------------

	/// <summary>A message with a record of every kind that is read into fields and one that is not, in all three sections, with names that are compressed and the record of EDNS.</summary>
	private static byte[] EveryKind()
	{
		WireBuilder builder = Message(6, 2, 5, 0x8580);

		_ = builder.Answer(1, 300, static b => b.Bytes(192, 0, 2, 1));
		_ = builder.Answer(28, 300, static b => b.Hex("20010db8000000000000000000000001"));
		_ = builder.Answer(5, 300, static b => b.Label("alias").Pointer(12));
		_ = builder.Answer(15, 300, static b => b.U16(10).Label("mail").Pointer(12));
		_ = builder.Answer(16, 300, static b => b.U8(3).Bytes("abc"u8.ToArray()).U8(0));
		_ = builder.Answer(6, 300, static b => b.Label("ns").Pointer(12).Label("root").Pointer(12).U32(1).U32(2).U32(3).U32(4).U32(5));
		_ = builder.Answer(2, 300, static b => b.Label("ns1").Pointer(12));
		_ = builder.Answer(2, 300, static b => b.Label("ns2").Pointer(12));
		_ = builder.Answer(33, 300, static b => b.U16(1).U16(2).U16(3).Label("sip").Pointer(12));
		_ = builder.Answer(257, 300, static b => b.U8(0).U8(5).Bytes("issue"u8.ToArray()).Bytes("ca"u8.ToArray()));
		_ = builder.Answer(44, 300, static b => b.U8(4).U8(2).Hex("aabbcc"));
		_ = builder.Answer(65280, 300, static b => b.Hex("0102"));
		_ = builder.Opt(1232, flags: 0x8000, options: static b => b.U16(10).U16(2).Bytes(1, 2));

		return builder.ToArray();
	}

	[TestMethod]
	public void The_message_with_a_record_of_every_kind_is_read_whole()
	{
		DnsResponse response = Parse(EveryKind());

		Assert.HasCount(6, response.Answers);
		Assert.HasCount(2, response.Authority);
		Assert.HasCount(4, response.Additional);
		Assert.IsNotNull(response.Edns);
		Assert.IsInstanceOfType<DnsAddressData>(response.Answers[0].Data);
		Assert.IsInstanceOfType<DnsSoaData>(response.Answers[5].Data);
		Assert.IsInstanceOfType<DnsSrvData>(response.Additional[0].Data);
		Assert.IsInstanceOfType<DnsCaaData>(response.Additional[1].Data);
		Assert.IsInstanceOfType<DnsSshfpData>(response.Additional[2].Data);
	}

	[TestMethod]
	public void Every_message_that_is_cut_short_anywhere_is_refused_with_a_reason_and_without_a_partial_result()
	{
		byte[] message = EveryKind();

		for (int length = 0; length < message.Length; length++)
		{
			bool ok = DnsResponseParser.TryParse(message.AsSpan(0, length), out DnsResponse? response, out string? problem);

			Assert.IsFalse(ok, $"A message of {length} of {message.Length} bytes must not be read.");
			Assert.IsNull(response);
			Assert.IsFalse(string.IsNullOrEmpty(problem));
		}
	}

	[TestMethod]
	public void A_message_with_any_byte_changed_never_throws_and_is_read_quickly_or_refused()
	{
		byte[] message = EveryKind();
		byte[] values = [0x00, 0x01, 0x0B, 0x0C, 0x3F, 0x40, 0x7F, 0x80, 0xC0, 0xC1, 0xFE, 0xFF];
		Stopwatch clock = Stopwatch.StartNew();
		int read = 0;
		int refused = 0;

		for (int position = 0; position < message.Length; position++)
		{
			foreach (byte value in values)
			{
				byte[] copy = [.. message];

				copy[position] = value;

				if (DnsResponseParser.TryParse(copy, out DnsResponse? response, out string? problem))
				{
					read++;
					Assert.IsNotNull(response);
					Assert.IsNull(problem);
					Assert.AreEqual(copy.Length, response.Size);
				}
				else
				{
					refused++;
					Assert.IsNull(response);
					Assert.IsFalse(string.IsNullOrEmpty(problem));
				}
			}
		}

		Assert.IsGreaterThan(0, read, "Some changes (an address, a time to live) leave a message that can be read.");
		Assert.IsGreaterThan(0, refused);
		Assert.IsLessThan(20_000, clock.ElapsedMilliseconds);
	}

	[TestMethod]
	public void Random_bytes_never_throw_and_never_take_long()
	{
		Random random = new(20260101);
		Stopwatch clock = Stopwatch.StartNew();

		for (int round = 0; round < 3000; round++)
		{
			byte[] bytes = new byte[random.Next(0, 400)];

			random.NextBytes(bytes);

			if (bytes.Length >= 12 && round % 2 is 0)
			{
				// Keep the counts small so that the message gets as far as its records.
				bytes[4] = 0;
				bytes[5] = (byte)random.Next(0, 2);
				bytes[6] = 0;
				bytes[7] = (byte)random.Next(0, 4);
				bytes[8] = 0;
				bytes[9] = 0;
				bytes[10] = 0;
				bytes[11] = (byte)random.Next(0, 2);
			}

			_ = DnsResponseParser.TryParse(bytes, out DnsResponse? response, out string? problem);

			Assert.AreEqual(response is null, problem is not null);
		}

		Assert.IsLessThan(20_000, clock.ElapsedMilliseconds);
	}

	// ---- is this the answer to the question? ------------------------------------------------------------------------------------------------------------

	private static DnsQuestion QuestionOf(string name, DnsRecordType type)
		=> new(DnsName.Parse(name), type);

	private static byte[] Echo(int id = 0x1234, int flags = 0x8180, string name = "example.com", int type = 1, int recordClass = 1)
		=> new WireBuilder().Header(id, flags, 1, 0, 0, 0).Question(name, type, recordClass).ToArray();

	[TestMethod]
	public void A_response_that_carries_the_id_and_echoes_the_question_is_the_answer()
		=> Assert.IsTrue(DnsResponseParser.IsAnswerTo(Echo(), 0x1234, ExampleA));

	[TestMethod]
	public void The_name_of_the_question_is_compared_without_regard_to_case()
	{
		Assert.IsTrue(DnsResponseParser.IsAnswerTo(Echo(name: "EXAMPLE.COM"), 0x1234, ExampleA));
		Assert.IsTrue(DnsResponseParser.IsAnswerTo(Echo(name: "ExAmPlE.cOm"), 0x1234, ExampleA));
	}

	[TestMethod]
	public void A_response_with_another_id_is_not_the_answer()
	{
		Assert.IsFalse(DnsResponseParser.IsAnswerTo(Echo(id: 0x1235), 0x1234, ExampleA));
		Assert.IsFalse(DnsResponseParser.IsAnswerTo(Echo(id: 0x0034), 0x1234, ExampleA));
		Assert.IsFalse(DnsResponseParser.IsAnswerTo(Echo(id: 0x1200), 0x1234, ExampleA));
	}

	[TestMethod]
	public void A_response_to_another_question_is_not_the_answer()
	{
		Assert.IsFalse(DnsResponseParser.IsAnswerTo(Echo(name: "example.org"), 0x1234, ExampleA));
		Assert.IsFalse(DnsResponseParser.IsAnswerTo(Echo(name: "www.example.com"), 0x1234, ExampleA));
		Assert.IsFalse(DnsResponseParser.IsAnswerTo(Echo(name: "com"), 0x1234, ExampleA));
		Assert.IsFalse(DnsResponseParser.IsAnswerTo(Echo(type: 28), 0x1234, ExampleA));
		Assert.IsFalse(DnsResponseParser.IsAnswerTo(Echo(recordClass: 3), 0x1234, ExampleA));
		Assert.IsFalse(DnsResponseParser.IsAnswerTo(Echo(recordClass: 255), 0x1234, ExampleA));
	}

	[TestMethod]
	public void A_message_that_is_not_a_response_to_a_question_is_not_the_answer()
	{
		Assert.IsFalse(DnsResponseParser.IsAnswerTo(Echo(flags: 0x0100), 0x1234, ExampleA), "A question is not a response.");
		Assert.IsFalse(DnsResponseParser.IsAnswerTo(Echo(flags: 0x8180 | (4 << 11)), 0x1234, ExampleA), "A notification is not an answer.");
		Assert.IsFalse(DnsResponseParser.IsAnswerTo(Echo(flags: 0x8180 | (1 << 11)), 0x1234, ExampleA), "An inverse question is not an answer.");
		Assert.IsFalse(DnsResponseParser.IsAnswerTo(Echo(flags: 0x8180 | (2 << 11)), 0x1234, ExampleA), "A status request is not an answer.");
		Assert.IsFalse(DnsResponseParser.IsAnswerTo(Echo(flags: 0x8180 | (8 << 11)), 0x1234, ExampleA), "Only the operation 0 is an answer, whichever of its four bits is set.");
		Assert.IsFalse(DnsResponseParser.IsAnswerTo(Echo(flags: 0x8180 | (15 << 11)), 0x1234, ExampleA));
	}

	[TestMethod]
	[DataRow(0x0001)]
	[DataRow(0x0005)]
	[DataRow(0x0181)]
	[DataRow(0x0F8F)]
	[DataRow(0x7FFF & ~(0xF << 11))]
	public void A_question_is_not_a_response_whatever_else_its_flags_say(int flags)
		=> Assert.IsFalse(DnsResponseParser.IsAnswerTo(Echo(flags: flags), 0x1234, ExampleA));

	[TestMethod]
	public void The_codes_do_not_matter_to_whether_a_response_is_the_answer()
	{
		for (int code = 0; code < 16; code++)
			Assert.IsTrue(DnsResponseParser.IsAnswerTo(Echo(flags: 0x8180 | code), 0x1234, ExampleA), code.ToString(System.Globalization.CultureInfo.InvariantCulture));
	}

	[TestMethod]
	public void A_response_without_a_question_is_the_answer_only_when_it_says_that_the_server_failed_did_not_understand_or_refused()
	{
		for (int code = 0; code < 16; code++)
		{
			byte[] bare = new WireBuilder().Header(0x1234, 0x8180 | code, 0, 0, 0, 0).ToArray();
			bool expected = code is 1 or 2 or 4 or 5;

			Assert.AreEqual(expected, DnsResponseParser.IsAnswerTo(bare, 0x1234, ExampleA), $"code {code}");
		}
	}

	[TestMethod]
	public void A_response_with_two_questions_is_not_the_answer()
		=> Assert.IsFalse(DnsResponseParser.IsAnswerTo(new WireBuilder().Header(0x1234, 0x8180, 2, 0, 0, 0).Question("example.com", 1).Question("example.com", 1).ToArray(), 0x1234, ExampleA));

	[TestMethod]
	public void A_message_that_is_too_short_or_whose_question_is_broken_is_not_the_answer_and_does_not_throw()
	{
		Assert.IsFalse(DnsResponseParser.IsAnswerTo([], 0x1234, ExampleA));
		Assert.IsFalse(DnsResponseParser.IsAnswerTo(new byte[11], 0x1234, ExampleA));

		byte[] full = Echo();

		for (int length = 12; length < full.Length; length++)
			Assert.IsFalse(DnsResponseParser.IsAnswerTo(full.AsSpan(0, length), 0x1234, ExampleA), $"{length} bytes");

		// A name in the question that points to itself.
		Assert.IsFalse(DnsResponseParser.IsAnswerTo(new WireBuilder().Header(0x1234, 0x8180, 1, 0, 0, 0).Pointer(12).U16(1).U16(1).ToArray(), 0x1234, ExampleA));

		// A question name that is a reserved kind of label.
		Assert.IsFalse(DnsResponseParser.IsAnswerTo(new WireBuilder().Header(0x1234, 0x8180, 1, 0, 0, 0).U8(0x40).U8(0).U16(1).U16(1).ToArray(), 0x1234, ExampleA));
	}

	[TestMethod]
	public void The_question_of_the_root_is_matched_too()
	{
		DnsQuestion root = new(DnsName.Root, DnsRecordType.NS);

		Assert.IsTrue(DnsResponseParser.IsAnswerTo(Echo(name: ".", type: 2), 0x1234, root));
		Assert.IsFalse(DnsResponseParser.IsAnswerTo(Echo(name: ".", type: 1), 0x1234, root));
		Assert.IsFalse(DnsResponseParser.IsAnswerTo(Echo(name: "com", type: 2), 0x1234, root));
	}

	[TestMethod]
	public void A_name_with_characters_that_are_written_with_escapes_is_matched_against_the_name_that_was_asked()
	{
		DnsQuestion question = QuestionOf("_sip._tcp.example.com", DnsRecordType.SRV);

		Assert.IsTrue(DnsResponseParser.IsAnswerTo(Echo(name: "_SIP._tcp.example.com", type: 33), 0x1234, question));
		Assert.IsFalse(DnsResponseParser.IsAnswerTo(Echo(name: "_sip.tcp.example.com", type: 33), 0x1234, question));
	}
}
