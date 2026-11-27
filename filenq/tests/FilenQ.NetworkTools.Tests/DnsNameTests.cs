// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Text;
using FilenQ.NetworkTools.Dns;

namespace FilenQ.NetworkTools.Tests;

[TestClass]
public sealed class DnsNameTests
{
	private static string Label(char c, int length)
		=> new(c, length);

	// ---- names that are accepted, in their one form ---------------------------------------------------------------------------------------------------------

	[TestMethod]
	[DataRow("example.com", "example.com.")]
	[DataRow("example.com.", "example.com.")]
	[DataRow("Example.COM", "example.com.")]
	[DataRow("EXAMPLE.com.", "example.com.")]
	[DataRow("  example.com  ", "example.com.")]
	[DataRow("\texample.com\r\n", "example.com.")]
	[DataRow("a", "a.")]
	[DataRow("a.", "a.")]
	[DataRow("localhost", "localhost.")]
	[DataRow("_dmarc.example.com", "_dmarc.example.com.")]
	[DataRow("_sip._tcp.example.com", "_sip._tcp.example.com.")]
	[DataRow("a_b.example.com", "a_b.example.com.")]
	[DataRow("*.example.com", "*.example.com.")]
	[DataRow("*", "*.")]
	[DataRow("123.example", "123.example.")]
	[DataRow("1-2-3.example", "1-2-3.example.")]
	[DataRow("xn--bcher-kva.example", "xn--bcher-kva.example.")]
	public void A_valid_name_is_kept_in_lower_case_with_a_dot_at_its_end(string typed, string expected)
	{
		Assert.IsTrue(DnsName.TryParse(typed, out DnsName? name, out string? problem), problem);
		Assert.IsNull(problem);
		Assert.AreEqual(expected, name.Text);
		Assert.AreEqual(expected, name.ToString());
		Assert.IsFalse(name.IsRoot);
	}

	[TestMethod]
	[DataRow("bücher.example", "xn--bcher-kva.example.")]
	[DataRow("příklad.cz", "xn--pklad-zsa96e.cz.")]
	[DataRow("пример.рф", "xn--e1afmkfd.xn--p1ai.")]
	[DataRow("bücher.example.", "xn--bcher-kva.example.")]
	[DataRow("example\u3002com", "example.com.")]
	[DataRow("_dmarc.b\u00fccher.example", "_dmarc.xn--bcher-kva.example.")]
	[DataRow("_sip._tcp.p\u0159\u00edklad.cz", "_sip._tcp.xn--pklad-zsa96e.cz.")]
	[DataRow("*.b\u00fccher.example", "*.xn--bcher-kva.example.")]
	[DataRow("_acme-challenge.\u043f\u0440\u0438\u043c\u0435\u0440.\u0440\u0444", "_acme-challenge.xn--e1afmkfd.xn--p1ai.")]
	[DataRow("B\u00dcCHER.Example", "xn--bcher-kva.example.")]
	[DataRow("b\u00fccher\uFF0Eexample", "xn--bcher-kva.example.")]
	[DataRow("b\u00fccher\uFF61example", "xn--bcher-kva.example.")]
	[DataRow("_dmarc\u3002b\u00fccher.example", "_dmarc.xn--bcher-kva.example.")]
	[DataRow("_dmarc\uFF0Eb\u00fccher.example", "_dmarc.xn--bcher-kva.example.")]
	[DataRow("_dmarc\uFF61b\u00fccher.example", "_dmarc.xn--bcher-kva.example.")]
	public void An_international_name_is_turned_into_its_ascii_form(string typed, string expected)
	{
		Assert.IsTrue(DnsName.TryParse(typed, out DnsName? name, out string? problem), problem);
		Assert.AreEqual(expected, name.Text);
		Assert.IsTrue(name.Text.All(char.IsAscii));
	}

	[TestMethod]
	public void The_root_is_a_single_dot_and_takes_one_byte_in_a_message()
	{
		Assert.IsTrue(DnsName.TryParse(".", out DnsName? name, out _));
		Assert.AreSame(DnsName.Root, name);
		Assert.AreEqual(".", name.Text);
		Assert.IsTrue(name.IsRoot);
		Assert.IsEmpty(name.Labels);
		Assert.AreEqual(1, name.WireLength);

		Span<byte> bytes = [0xFF, 0xFF];

		Assert.AreEqual(1, name.WriteTo(bytes));
		Assert.AreEqual(0, bytes[0]);
		Assert.AreEqual(0xFF, bytes[1]);
	}

	[TestMethod]
	public void The_labels_of_a_name_are_its_parts_from_the_left()
	{
		DnsName name = DnsName.Parse("www.Example.com.");

		CollectionAssert.AreEqual(new[] { "www", "example", "com" }, name.Labels.ToArray());
		Assert.AreEqual(1 + 3 + 1 + 7 + 1 + 3 + 1, name.WireLength);
	}

	[TestMethod]
	public void Two_names_that_differ_only_in_how_they_were_typed_are_equal()
	{
		Assert.AreEqual(DnsName.Parse("Example.COM"), DnsName.Parse("example.com."));
		Assert.AreEqual(DnsName.Parse("bücher.example"), DnsName.Parse("xn--bcher-kva.example"));
		Assert.AreNotEqual(DnsName.Parse("example.com"), DnsName.Parse("example.org"));
	}

	// ---- names that are refused, each for its reason -------------------------------------------------------------------------------------------------------

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow(" ")]
	[DataRow("\t\r\n")]
	public void An_empty_name_is_refused(string? typed)
	{
		Assert.IsFalse(DnsName.TryParse(typed, out DnsName? name, out string? problem));
		Assert.IsNull(name);
		Assert.Contains("empty", problem);
	}

	[TestMethod]
	[DataRow("..")]
	[DataRow("a..b")]
	[DataRow(".a")]
	[DataRow(".example.com")]
	[DataRow("example.com..")]
	[DataRow("a...")]
	public void A_name_with_an_empty_part_is_refused(string typed)
	{
		Assert.IsFalse(DnsName.TryParse(typed, out DnsName? name, out string? problem));
		Assert.IsNull(name);
		Assert.Contains("empty parts", problem);
	}

	[TestMethod]
	[DataRow("-a.example")]
	[DataRow("a-.example")]
	[DataRow("example.-com")]
	[DataRow("example.com-")]
	[DataRow("-")]
	[DataRow("a.-.b")]
	[DataRow("*.-a.example")]
	[DataRow("*.example.com-")]
	public void A_part_that_begins_or_ends_with_a_hyphen_is_refused(string typed)
	{
		Assert.IsFalse(DnsName.TryParse(typed, out _, out string? problem));
		Assert.Contains("hyphen", problem);
	}

	[TestMethod]
	[DataRow("exa mple.com")]
	[DataRow("example.com:53")]
	[DataRow("example.com/path")]
	[DataRow("user@example.com")]
	[DataRow("http://example.com")]
	[DataRow("exa\0mple.com")]
	[DataRow("exa\u0001mple.com")]
	[DataRow("example.com\u007f")]
	[DataRow("a.b*.c")]
	[DataRow("a.*.c")]
	[DataRow("*a.example")]
	[DataRow("a*.example")]
	[DataRow("**.example")]
	[DataRow("[::1]")]
	[DataRow("exa+mple.com")]
	[DataRow("exa\"mple.com")]
	[DataRow("exa\\mple.com")]
	[DataRow("exa;mple.com")]
	[DataRow("*.exa mple.com")]
	[DataRow("*.example.com:53")]
	public void A_character_that_a_host_name_does_not_have_is_refused(string typed)
	{
		Assert.IsFalse(DnsName.TryParse(typed, out DnsName? name, out string? problem));
		Assert.IsNull(name);
		Assert.Contains("letters, digits, hyphens and underscores", problem);
	}

	[TestMethod]
	public void A_wildcard_is_allowed_only_as_the_whole_of_the_first_part()
	{
		Assert.IsTrue(DnsName.TryParse("*.example.com", out _, out _));
		Assert.IsTrue(DnsName.TryParse("*", out _, out _));
		Assert.IsFalse(DnsName.TryParse("www.*.example.com", out _, out _));
		Assert.IsFalse(DnsName.TryParse("example.com.*", out _, out _));
	}

	[TestMethod]
	public void A_part_of_63_characters_is_the_longest_that_is_allowed()
	{
		Assert.IsTrue(DnsName.TryParse(Label('a', 63) + ".example", out DnsName? name, out _));
		Assert.AreEqual(Label('a', 63) + ".example.", name.Text);

		Assert.IsFalse(DnsName.TryParse(Label('a', 64) + ".example", out _, out string? problem));
		Assert.Contains("63 characters", problem);
	}

	[TestMethod]
	public void A_name_of_253_characters_is_the_longest_that_is_allowed()
	{
		// 63 + 1 + 63 + 1 + 63 + 1 + 61 = 253 characters, which takes 255 bytes with the length of each part and the byte of the root.
		string longest = string.Join('.', Label('a', 63), Label('b', 63), Label('c', 63), Label('d', 61));

		Assert.AreEqual(253, longest.Length);
		Assert.IsTrue(DnsName.TryParse(longest, out DnsName? name, out _));
		Assert.AreEqual(255, name.WireLength);

		string tooLong = string.Join('.', Label('a', 63), Label('b', 63), Label('c', 63), Label('d', 62));

		Assert.IsFalse(DnsName.TryParse(tooLong, out _, out string? problem));
		Assert.Contains("253 characters", problem);
		Assert.IsTrue(DnsName.TryParse(longest + ".", out _, out _), "A dot at the end is not counted.");
		Assert.IsFalse(DnsName.TryParse(tooLong + ".", out _, out _));
	}

	[TestMethod]
	public void An_international_name_that_cannot_be_converted_is_refused_without_an_exception()
	{
		// A surrogate without its pair is not text, and sixty letters of Czech do not fit in a part of 63 characters once they are turned into ASCII.
		foreach (string typed in new[] { "\ud800.example", new string('ü', 60) + ".example" })
		{
			Assert.IsFalse(DnsName.TryParse(typed, out DnsName? name, out string? problem));
			Assert.IsNull(name);
			Assert.Contains("international name", problem);
		}
	}

	[TestMethod]
	[DataRow("b\u00fccher_.example")]
	[DataRow("b\u00fcch er.example")]
	[DataRow("\u00fc*.example")]
	[DataRow("b\u00fccher!.example")]
	public void An_international_part_with_a_character_that_a_host_name_does_not_have_is_refused(string typed)
	{
		Assert.IsFalse(DnsName.TryParse(typed, out DnsName? name, out string? problem));
		Assert.IsNull(name);
		Assert.Contains("international name", problem);
	}

	[TestMethod]
	public void An_empty_part_of_an_international_name_is_refused_as_an_empty_part()
	{
		Assert.IsFalse(DnsName.TryParse("b\u00fccher..example", out _, out string? problem));
		Assert.Contains("empty parts", problem);
	}

	[TestMethod]
	public void Parse_returns_the_name_and_throws_for_a_text_that_is_not_one()
	{
		Assert.AreEqual("example.com.", DnsName.Parse("Example.Com").Text);

		ArgumentException error = Assert.ThrowsExactly<ArgumentException>(() => DnsName.Parse("a..b"));

		Assert.Contains("empty parts", error.Message);
		Assert.AreEqual("text", error.ParamName);
	}

	[TestMethod]
	public void A_problem_is_always_given_when_the_name_is_refused_and_never_when_it_is_taken()
	{
		foreach (string typed in new[] { "example.com", "bad name", "", "a..b", Label('a', 64) })
		{
			bool ok = DnsName.TryParse(typed, out DnsName? name, out string? problem);

			Assert.AreEqual(ok, name is not null);
			Assert.AreEqual(!ok, problem is not null);
		}
	}

	// ---- the bytes of a name --------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public void A_name_is_written_as_labels_after_their_lengths_and_a_zero()
	{
		DnsName name = DnsName.Parse("example.com");
		byte[] bytes = new byte[name.WireLength + 2];

		Assert.AreEqual(13, name.WriteTo(bytes));
		CollectionAssert.AreEqual(
			new byte[] { 7, (byte)'e', (byte)'x', (byte)'a', (byte)'m', (byte)'p', (byte)'l', (byte)'e', 3, (byte)'c', (byte)'o', (byte)'m', 0, 0, 0 },
			bytes);
	}

	[TestMethod]
	[DataRow("a")]
	[DataRow("www.example.com")]
	[DataRow("_sip._tcp.example.com")]
	[DataRow("*.example.com")]
	[DataRow("xn--bcher-kva.example")]
	public void The_wire_length_is_the_number_of_bytes_that_are_written(string typed)
	{
		DnsName name = DnsName.Parse(typed);
		byte[] bytes = new byte[300];
		int written = name.WriteTo(bytes);

		List<string> labels = [];
		int offset = 0;

		while (bytes[offset] is not 0)
		{
			labels.Add(Encoding.ASCII.GetString(bytes, offset + 1, bytes[offset]));
			offset += 1 + bytes[offset];
		}

		Assert.AreEqual(name.WireLength, written);
		Assert.AreEqual(written - 1, offset, "The zero is the last byte that is written.");
		CollectionAssert.AreEqual(name.Labels.ToArray(), labels);
	}

	[TestMethod]
	public void The_longest_name_takes_255_bytes()
	{
		DnsName name = DnsName.Parse(string.Join('.', Label('a', 63), Label('b', 63), Label('c', 63), Label('d', 61)));
		byte[] bytes = new byte[255];

		Assert.AreEqual(255, name.WriteTo(bytes));
		Assert.AreEqual(0, bytes[254]);
	}

	// ---- the name of an address -----------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	[DataRow("192.0.2.10", "10.2.0.192.in-addr.arpa.")]
	[DataRow("1.2.3.4", "4.3.2.1.in-addr.arpa.")]
	[DataRow("127.0.0.1", "1.0.0.127.in-addr.arpa.")]
	[DataRow("0.0.0.0", "0.0.0.0.in-addr.arpa.")]
	[DataRow("255.255.255.255", "255.255.255.255.in-addr.arpa.")]
	public void An_ipv4_address_is_written_backwards_below_in_addr_arpa(string address, string expected)
		=> Assert.AreEqual(expected, DnsName.ForAddress(IPAddress.Parse(address)).Text);

	[TestMethod]
	public void An_ipv6_address_is_written_as_32_digits_backwards_below_ip6_arpa()
	{
		// RFC 3596, section 2.5: 4321:0:1:2:3:4:567:89ab.
		Assert.AreEqual(
			"b.a.9.8.7.6.5.0.4.0.0.0.3.0.0.0.2.0.0.0.1.0.0.0.0.0.0.0.1.2.3.4.ip6.arpa.",
			DnsName.ForAddress(IPAddress.Parse("4321:0:1:2:3:4:567:89ab")).Text);

		Assert.AreEqual(
			"1.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.8.b.d.0.1.0.0.2.ip6.arpa.",
			DnsName.ForAddress(IPAddress.Parse("2001:db8::1")).Text);

		Assert.AreEqual(
			"1.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.ip6.arpa.",
			DnsName.ForAddress(IPAddress.IPv6Loopback).Text);
	}

	[TestMethod]
	public void The_name_of_an_ipv6_address_is_a_name_that_is_read_back_as_itself()
	{
		DnsName name = DnsName.ForAddress(IPAddress.Parse("2001:db8:1234:5678:9abc:def0:1234:5678"));

		Assert.AreEqual(32 + 2, name.Labels.Count);
		Assert.AreEqual((32 * 2) + "ip6.arpa.".Length + 1, name.WireLength);
		Assert.IsTrue(DnsName.TryParse(name.Text, out DnsName? again, out _));
		Assert.AreEqual(name, again);
	}

	[TestMethod]
	public void An_ipv6_address_that_holds_an_ipv4_address_is_asked_about_as_the_ipv6_address_it_is()
	{
		const string Expected = "a.0.2.0.0.0.0.c.f.f.f.f.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.ip6.arpa.";

		Assert.AreEqual(Expected, DnsName.ForAddress(IPAddress.Parse("::ffff:192.0.2.10")).Text);
		Assert.AreEqual(Expected, DnsName.ForAddress(IPAddress.Parse("::ffff:c000:20a")).Text);
		Assert.AreEqual("10.2.0.192.in-addr.arpa.", DnsName.ForAddress(IPAddress.Parse("::ffff:192.0.2.10").MapToIPv4()).Text);
	}

	[TestMethod]
	public void The_zone_of_an_ipv6_address_is_not_part_of_its_name()
	{
		IPAddress scoped = IPAddress.Parse("fe80::1%1");

		Assert.AreEqual(DnsName.ForAddress(IPAddress.Parse("fe80::1")), DnsName.ForAddress(scoped));
	}

	[TestMethod]
	public void An_address_is_required()
		=> Assert.ThrowsExactly<ArgumentNullException>(() => DnsName.ForAddress(null!));

	[TestMethod]
	public void The_question_of_an_address_asks_for_its_pointer_records()
	{
		DnsQuestion question = DnsQuestion.Reverse(IPAddress.Parse("192.0.2.10"));

		Assert.AreEqual("10.2.0.192.in-addr.arpa.", question.Name.Text);
		Assert.AreEqual(DnsRecordType.PTR, question.Type);
		Assert.AreEqual("10.2.0.192.in-addr.arpa. PTR", question.ToString());
	}
}
