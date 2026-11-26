// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;

namespace FilenQ.NetworkTools.Tests;

[TestClass]
public sealed class NetworkTargetTests
{
	[TestMethod]
	[DataRow("example.com", "example.com")]
	[DataRow("EXAMPLE.Com", "example.com")]
	[DataRow("example.com.", "example.com")]
	[DataRow("  example.com  ", "example.com")]
	[DataRow("localhost", "localhost")]
	[DataRow("nas", "nas")]
	[DataRow("a-b.c_d.example", "a-b.c_d.example")]
	[DataRow("_sip._tcp.example.com", "_sip._tcp.example.com")]
	[DataRow("1host.example", "1host.example")]
	[DataRow("xn--bcher-kva.example", "xn--bcher-kva.example")]
	[DataRow("0x7f.example", "0x7f.example")]
	[DataRow("127.example", "127.example")]
	public void A_name_is_kept_in_one_plain_form(string text, string expected)
	{
		NetworkTarget target = new(text, 443);

		Assert.AreEqual(expected, target.Host);
		Assert.IsNull(target.Address);
	}

	[TestMethod]
	public void An_international_name_is_written_in_its_ascii_form()
	{
		NetworkTarget target = new("b\u00FCcher.example", 443);

		Assert.AreEqual("xn--bcher-kva.example", target.Host);
	}

	[TestMethod]
	[DataRow("1.2.3.4", "1.2.3.4")]
	[DataRow("127.0.0.1", "127.0.0.1")]
	[DataRow("0.0.0.0", "0.0.0.0")]
	[DataRow("255.255.255.255", "255.255.255.255")]
	[DataRow("::1", "::1")]
	[DataRow("[::1]", "::1")]
	[DataRow("2001:DB8:0:0:0:0:0:1", "2001:db8::1")]
	[DataRow("[2001:db8::1]", "2001:db8::1")]
	[DataRow("::ffff:1.2.3.4", "::ffff:1.2.3.4")]
	public void An_address_is_kept_in_the_form_the_system_writes_it(string text, string expected)
	{
		NetworkTarget target = new(text, 22);

		Assert.AreEqual(expected, target.Host);
		Assert.IsNotNull(target.Address);
		Assert.AreEqual(IPAddress.Parse(expected), target.Address);
	}

	[TestMethod]
	[DataRow("")]
	[DataRow("   ")]
	[DataRow("a b")]
	[DataRow("a..b")]
	[DataRow(".a")]
	[DataRow("..")]
	[DataRow("-a.example")]
	[DataRow("a-.example")]
	[DataRow("a.-b.example")]
	[DataRow("exa!mple.com")]
	[DataRow("exa/mple.com")]
	[DataRow("user@example.com")]
	[DataRow("example.com/path")]
	[DataRow("exa\nmple.com")]
	[DataRow("exa\u0000mple.com")]
	[DataRow("example.123")]
	[DataRow("[example.com]")]
	[DataRow("[1.2.3.4]")]
	[DataRow("[::1")]
	[DataRow("::1]")]
	[DataRow("b\u00FCcher_x.example")]
	public void A_host_that_is_not_a_name_or_an_address_is_refused(string text)
		=> Assert.Throws<ArgumentException>(() => new NetworkTarget(text, 443));

	[TestMethod]
	[DataRow("127.1")]
	[DataRow("0x7f.1")]
	[DataRow("0x7f000001")]
	[DataRow("0x7f.0x1")]
	[DataRow("0X7F.0X1")]
	[DataRow("1.0xA")]
	[DataRow("0x")]
	[DataRow("host.0x7f000001")]
	[DataRow("2130706433")]
	[DataRow("010.1.1.1")]
	[DataRow("01.2.3.4")]
	[DataRow("1.2.3")]
	[DataRow("1.2.3.4.5")]
	[DataRow("256.1.1.1")]
	[DataRow("999.999.999.999")]
	[DataRow("1.2.3.")]
	[DataRow("1..3.4")]
	[DataRow(".1.2.3")]
	public void The_shorthand_forms_that_the_system_would_still_read_as_an_address_are_refused(string text)
		=> Assert.Throws<ArgumentException>(() => new NetworkTarget(text, 80));

	[TestMethod]
	[DataRow("fe80::1%en0")]
	[DataRow("fe80::1%1")]
	[DataRow("[fe80::1%en0]")]
	[DataRow(":::")]
	[DataRow("1:2:3")]
	[DataRow("::g")]
	[DataRow("1.2.3.4:80")]
	public void An_ipv6_address_has_no_zone_and_a_host_has_no_port(string text)
		=> Assert.Throws<ArgumentException>(() => new NetworkTarget(text, 80));

	[TestMethod]
	public void A_name_may_be_as_long_as_dns_allows_and_no_longer()
	{
		string label = new('a', NetworkTarget.MaxLabelLength);
		string longest = $"{label}.{label}.{label}.{new string('b', 61)}";

		Assert.AreEqual(NetworkTarget.MaxHostLength, longest.Length);
		Assert.AreEqual(longest, new NetworkTarget(longest, 1).Host);

		Assert.Throws<ArgumentException>(() => new NetworkTarget(longest + "c", 1));
		Assert.Throws<ArgumentException>(() => new NetworkTarget(new string('a', NetworkTarget.MaxLabelLength + 1) + ".example", 1));
		Assert.AreEqual(label + ".example", new NetworkTarget(label + ".example", 1).Host);
	}

	[TestMethod]
	public void A_null_host_is_an_argument_error()
		=> Assert.Throws<ArgumentNullException>(() => new NetworkTarget(null!, 80));

	[TestMethod]
	[DataRow(1)]
	[DataRow(22)]
	[DataRow(443)]
	[DataRow(65535)]
	public void A_port_from_one_to_65535_is_accepted(int port)
		=> Assert.AreEqual(port, new NetworkTarget("example.com", port).Port);

	[TestMethod]
	[DataRow(0)]
	[DataRow(-1)]
	[DataRow(65536)]
	[DataRow(int.MaxValue)]
	[DataRow(int.MinValue)]
	public void A_port_outside_that_range_is_refused(int port)
		=> Assert.Throws<ArgumentOutOfRangeException>(() => new NetworkTarget("example.com", port));

	[TestMethod]
	[DataRow("example.com", 443, "example.com", 443)]
	[DataRow("example.com:8443", 443, "example.com", 8443)]
	[DataRow("  example.com:8443  ", 443, "example.com", 8443)]
	[DataRow("Example.COM.:22", 443, "example.com", 22)]
	[DataRow("1.2.3.4", 22, "1.2.3.4", 22)]
	[DataRow("1.2.3.4:2222", 22, "1.2.3.4", 2222)]
	[DataRow("[::1]", 22, "::1", 22)]
	[DataRow("[::1]:2222", 22, "::1", 2222)]
	[DataRow("::1", 22, "::1", 22)]
	[DataRow("2001:db8::1", 22, "2001:db8::1", 22)]
	[DataRow("example.com:1", 443, "example.com", 1)]
	[DataRow("example.com:65535", 443, "example.com", 65535)]
	[DataRow("example.com:00080", 443, "example.com", 80)]
	public void What_a_person_typed_is_read_as_a_host_and_a_port(string text, int defaultPort, string host, int port)
	{
		Assert.IsTrue(NetworkTarget.TryParse(text, defaultPort, out NetworkTarget? target));
		Assert.AreEqual(host, target.Host);
		Assert.AreEqual(port, target.Port);
	}

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow("   ")]
	[DataRow("example.com:")]
	[DataRow("example.com:0")]
	[DataRow("example.com:65536")]
	[DataRow("example.com:-1")]
	[DataRow("example.com:+1")]
	[DataRow("example.com:0x50")]
	[DataRow("example.com:80a")]
	[DataRow("example.com:123456")]
	[DataRow("example.com:000080")]
	[DataRow("example.com:\u0668\u0660")]
	[DataRow(":80")]
	[DataRow("[::1")]
	[DataRow("[::1]:")]
	[DataRow("[::1]x")]
	[DataRow("[::1]x80")]
	[DataRow("[::1]80")]
	[DataRow("[::1]:0")]
	[DataRow("[::1]:80:90")]
	[DataRow("[]")]
	[DataRow("[]:80")]
	[DataRow("a:b:c")]
	[DataRow("http://example.com")]
	[DataRow("example.com:80:90")]
	[DataRow("127.1:80")]
	public void Text_that_is_not_a_target_is_not_guessed_at(string? text)
		=> Assert.IsFalse(NetworkTarget.TryParse(text, 443, out NetworkTarget? target) || target is not null);

	[TestMethod]
	public void Without_a_port_in_the_text_the_default_must_be_a_port_too()
		=> Assert.IsFalse(NetworkTarget.TryParse("example.com", 0, out _));

	[TestMethod]
	[DataRow("example.com", 443, "example.com:443")]
	[DataRow("1.2.3.4", 22, "1.2.3.4:22")]
	[DataRow("::1", 22, "[::1]:22")]
	[DataRow("2001:DB8::1", 8443, "[2001:db8::1]:8443")]
	public void A_target_is_written_the_way_a_person_writes_it(string host, int port, string expected)
		=> Assert.AreEqual(expected, new NetworkTarget(host, port).ToString());

	[TestMethod]
	public void What_is_written_can_be_read_again()
	{
		foreach (string host in new[] { "example.com", "1.2.3.4", "::1", "2001:db8::1", "xn--bcher-kva.example" })
		{
			NetworkTarget target = new(host, 8443);

			Assert.IsTrue(NetworkTarget.TryParse(target.ToString(), 1, out NetworkTarget? again), host);
			Assert.AreEqual(target, again);
		}
	}

	[TestMethod]
	public void Two_spellings_of_one_target_are_equal()
	{
		Assert.AreEqual(new NetworkTarget("EXAMPLE.com.", 443), new NetworkTarget("example.com", 443));
		Assert.AreEqual(new NetworkTarget("[2001:DB8::1]", 443), new NetworkTarget("2001:db8:0:0:0:0:0:1", 443));
		Assert.AreNotEqual(new NetworkTarget("example.com", 443), new NetworkTarget("example.com", 444));
	}
}
