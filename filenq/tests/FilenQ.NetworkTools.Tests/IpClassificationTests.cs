// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using FilenQ.NetworkTools.Http;

namespace FilenQ.NetworkTools.Tests;

/// <summary>Which addresses a redirect from the internet may lead to: every range that a router would keep inside a network is one that it may not.</summary>
[TestClass]
public sealed class IpClassificationTests
{
	// ---- IPv4: the edges of every range that is not public ------------------------------------------------------------------------------------------------------

	[TestMethod]
	[DataRow("0.0.0.0")]
	[DataRow("0.1.2.3")]
	[DataRow("0.255.255.255")]
	[DataRow("10.0.0.0")]
	[DataRow("10.0.0.1")]
	[DataRow("10.255.255.255")]
	[DataRow("127.0.0.0")]
	[DataRow("127.0.0.1")]
	[DataRow("127.255.255.255")]
	[DataRow("100.64.0.0")]
	[DataRow("100.64.0.1")]
	[DataRow("100.100.100.100")]
	[DataRow("100.127.255.255")]
	[DataRow("169.254.0.0")]
	[DataRow("169.254.169.254")]
	[DataRow("169.254.255.255")]
	[DataRow("172.16.0.0")]
	[DataRow("172.20.1.1")]
	[DataRow("172.31.255.255")]
	[DataRow("192.168.0.0")]
	[DataRow("192.168.1.1")]
	[DataRow("192.168.255.255")]
	[DataRow("192.0.0.0")]
	[DataRow("192.0.0.255")]
	[DataRow("192.0.2.0")]
	[DataRow("192.0.2.255")]
	[DataRow("198.18.0.0")]
	[DataRow("198.18.255.255")]
	[DataRow("198.19.0.0")]
	[DataRow("198.19.255.255")]
	[DataRow("198.51.100.0")]
	[DataRow("198.51.100.255")]
	[DataRow("203.0.113.0")]
	[DataRow("203.0.113.255")]
	[DataRow("224.0.0.0")]
	[DataRow("224.0.0.1")]
	[DataRow("239.255.255.255")]
	[DataRow("240.0.0.0")]
	[DataRow("255.255.255.254")]
	[DataRow("255.255.255.255")]
	public void An_ipv4_address_of_a_local_or_reserved_range_is_not_public(string text)
	{
		Assert.IsFalse(IpClassification.IsPublic(IPAddress.Parse(text)), text);
	}

	[TestMethod]
	[DataRow("1.0.0.0")]
	[DataRow("1.1.1.1")]
	[DataRow("8.8.8.8")]
	[DataRow("9.255.255.255")]
	[DataRow("11.0.0.0")]
	[DataRow("100.63.255.255")]
	[DataRow("100.128.0.0")]
	[DataRow("126.255.255.255")]
	[DataRow("128.0.0.0")]
	[DataRow("169.253.255.255")]
	[DataRow("169.255.0.0")]
	[DataRow("172.15.255.255")]
	[DataRow("172.32.0.0")]
	[DataRow("192.167.255.255")]
	[DataRow("192.169.0.0")]
	[DataRow("192.0.1.0")]
	[DataRow("192.0.3.0")]
	[DataRow("192.1.0.0")]
	[DataRow("193.0.0.0")]
	[DataRow("198.17.255.255")]
	[DataRow("198.20.0.0")]
	[DataRow("198.51.99.255")]
	[DataRow("198.51.101.0")]
	[DataRow("198.50.100.1")]
	[DataRow("199.51.100.1")]
	[DataRow("203.0.112.255")]
	[DataRow("203.0.114.0")]
	[DataRow("203.1.113.1")]
	[DataRow("204.0.113.1")]
	[DataRow("223.255.255.255")]
	public void An_ipv4_address_next_to_those_ranges_is_public(string text)
	{
		Assert.IsTrue(IpClassification.IsPublic(IPAddress.Parse(text)), text);
	}

	// ---- IPv6 ---------------------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	[DataRow("::")]
	[DataRow("::1")]
	[DataRow("::2")]
	[DataRow("fe80::1")]
	[DataRow("fe80::")]
	[DataRow("fe80:1:2:3:4:5:6:7")]
	[DataRow("febf:ffff:ffff:ffff:ffff:ffff:ffff:ffff")]
	[DataRow("fec0::1")]
	[DataRow("feff::1")]
	[DataRow("fc00::")]
	[DataRow("fc00::1")]
	[DataRow("fd12:3456:789a::1")]
	[DataRow("fdff:ffff:ffff:ffff:ffff:ffff:ffff:ffff")]
	[DataRow("ff00::")]
	[DataRow("ff02::1")]
	[DataRow("ff05::2")]
	[DataRow("ffff::1")]
	[DataRow("2001:db8::")]
	[DataRow("2001:db8::1")]
	[DataRow("2001:db8:ffff:ffff:ffff:ffff:ffff:ffff")]
	[DataRow("3fff::")]
	[DataRow("3fff:fff:ffff::1")]
	[DataRow("100::")]
	[DataRow("100::1")]
	[DataRow("100:0:0:0:ffff:ffff:ffff:ffff")]
	[DataRow("64:ff9b:1::")]
	[DataRow("64:ff9b:1:ffff::1")]
	public void An_ipv6_address_of_a_local_or_reserved_range_is_not_public(string text)
	{
		Assert.IsFalse(IpClassification.IsPublic(IPAddress.Parse(text)), text);
	}

	[TestMethod]
	[DataRow("2001:4860:4860::8888")]
	[DataRow("2606:4700:4700::1111")]
	[DataRow("2a00:1450:4001:81b::200e")]
	[DataRow("2000::1")]
	[DataRow("2001::1")]
	[DataRow("2001:db7:ffff:ffff:ffff:ffff:ffff:ffff")]
	[DataRow("2001:db9::1")]
	[DataRow("3ffe::1")]
	[DataRow("4000::1")]
	[DataRow("3fff:1000::1")]
	[DataRow("fbff:ffff:ffff:ffff:ffff:ffff:ffff:ffff")]
	[DataRow("fe7f::1")]
	[DataRow("fe00::1")]
	[DataRow("101::1")]
	[DataRow("100:0:0:1::1")]
	[DataRow("64:ff9b:2::1")]
	[DataRow("64:ff9a::1")]
	[DataRow("1::1")]
	[DataRow("0:1::1")]
	public void An_ipv6_address_next_to_those_ranges_is_public(string text)
	{
		Assert.IsTrue(IpClassification.IsPublic(IPAddress.Parse(text)), text);
	}

	// ---- IPv6 forms that carry an IPv4 address: it is the IPv4 address that counts ----------------------------------------------------------------------------

	[TestMethod]
	[DataRow("::ffff:127.0.0.1", false)]
	[DataRow("::ffff:10.1.2.3", false)]
	[DataRow("::ffff:192.168.1.1", false)]
	[DataRow("::ffff:169.254.169.254", false)]
	[DataRow("::ffff:0.0.0.0", false)]
	[DataRow("::ffff:8.8.8.8", true)]
	[DataRow("::ffff:1.1.1.1", true)]
	[DataRow("::7f00:1", false)]
	[DataRow("::a00:1", false)]
	[DataRow("::808:808", true)]
	[DataRow("0:0:0:0:ffff:0:7f00:1", false)]
	[DataRow("0:0:0:0:ffff:0:a00:1", false)]
	[DataRow("0:0:0:0:ffff:0:808:808", true)]
	[DataRow("64:ff9b::7f00:1", false)]
	[DataRow("64:ff9b::a00:1", false)]
	[DataRow("64:ff9b::c0a8:101", false)]
	[DataRow("64:ff9b::a9fe:a9fe", false)]
	[DataRow("64:ff9b::808:808", true)]
	[DataRow("2002:7f00:1::", false)]
	[DataRow("2002:7f00:1::1", false)]
	[DataRow("2002:a00:1::", false)]
	[DataRow("2002:c0a8:101::", false)]
	[DataRow("2002:a9fe:a9fe::", false)]
	[DataRow("2002:808:808::", true)]
	[DataRow("2002:808:808:1:2:3:4:5", true)]
	// A byte that is not what the form has (and a private address after it): not that form, so not judged by the address after it.
	[DataRow("::1:ffff:7f00:1", true)]
	[DataRow("::1:0:7f00:1", true)]
	[DataRow("::ff00:7f00:1", true)]
	[DataRow("::ff:7f00:1", true)]
	[DataRow("164:ff9b::7f00:1", true)]
	[DataRow("65:ff9b::7f00:1", true)]
	[DataRow("64:fe9b::7f00:1", true)]
	[DataRow("64:ff9b::1:7f00:1", true)]
	[DataRow("::1ff:0:7f00:1", true)]
	[DataRow("::ff00:0:7f00:1", true)]
	[DataRow("::ffff:100:7f00:1", true)]
	[DataRow("::ffff:1:7f00:1", true)]
	[DataRow("0:0:0:1:ffff:0:7f00:1", true)]
	public void An_ipv6_form_that_carries_an_ipv4_address_is_as_public_as_that_address(string text, bool expected)
	{
		Assert.AreEqual(expected, IpClassification.IsPublic(IPAddress.Parse(text)), text);
	}

	[TestMethod]
	public void An_ipv4_mapped_address_is_judged_by_the_address_inside_it_for_every_part_of_that_address()
	{
		// Every first byte that makes an IPv4 address not public does so when the address is mapped into IPv6 as well.
		for (int first = 0; first < 256; first++)
		{
			IPAddress plain = new([(byte)first, 1, 1, 1]);
			IPAddress mapped = plain.MapToIPv6();

			Assert.AreEqual(IpClassification.IsPublic(plain), IpClassification.IsPublic(mapped), $"{plain} / {mapped}");
		}
	}

	[TestMethod]
	public void A_null_address_is_an_error()
	{
		_ = Assert.Throws<ArgumentNullException>(() => IpClassification.IsPublic(null!));
	}
}
