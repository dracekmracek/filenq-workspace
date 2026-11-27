// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using FilenQ.NetworkTools.Dns;

namespace FilenQ.NetworkTools.Tests;

[TestClass]
public sealed class SystemDnsServersTests
{
	private static string[] Select(params string[] addresses)
		=> [.. SystemDnsServers.Select(addresses.Select(IPAddress.Parse)).Select(static address => address.ToString())];

	[TestMethod]
	public void Addresses_of_hosts_are_kept_in_their_order()
		=> CollectionAssert.AreEqual(new[] { "192.0.2.53", "2001:db8::53", "10.0.0.1", "8.8.8.8" }, Select("192.0.2.53", "2001:db8::53", "10.0.0.1", "8.8.8.8"));

	[TestMethod]
	public void A_resolver_on_this_computer_is_a_server_like_any_other()
		=> CollectionAssert.AreEqual(new[] { "127.0.0.53", "127.0.0.1", "::1" }, Select("127.0.0.53", "127.0.0.1", "::1"));

	[TestMethod]
	public void An_address_is_kept_once()
		=> CollectionAssert.AreEqual(new[] { "192.0.2.1", "192.0.2.2", "2001:db8::1" }, Select("192.0.2.1", "192.0.2.2", "192.0.2.1", "2001:db8::1", "2001:0db8:0:0:0:0:0:1", "192.0.2.2"));

	[TestMethod]
	[DataRow("0.0.0.0")]
	[DataRow("0.1.2.3")]
	[DataRow("224.0.0.1")]
	[DataRow("239.255.255.250")]
	[DataRow("240.0.0.1")]
	[DataRow("255.255.255.255")]
	[DataRow("::")]
	[DataRow("ff02::1")]
	[DataRow("ff02::fb")]
	[DataRow("fec0:0:0:ffff::1")]
	[DataRow("fec0:0:0:ffff::2")]
	[DataRow("fec0:0:0:ffff::3")]
	[DataRow("feff::1")]
	[DataRow("fe80::1")]
	[DataRow("fe80::ffff:1234")]
	public void An_address_that_cannot_be_a_server_is_left_out(string address)
		=> Assert.IsEmpty(Select(address, address));

	[TestMethod]
	public void A_link_local_address_is_kept_only_when_it_has_a_zone()
	{
		IPAddress[] input = [IPAddress.Parse("fe80::1"), IPAddress.Parse("fe80::1%5"), IPAddress.Parse("fe80::2%5"), IPAddress.Parse("fe80::2%6")];

		CollectionAssert.AreEqual(new[] { "fe80::1%5", "fe80::2%5", "fe80::2%6" }, SystemDnsServers.Select(input).Select(static address => address.ToString()).ToArray());
	}

	[TestMethod]
	public void An_ipv4_address_in_an_ipv6_form_is_taken_as_the_ipv4_address()
		=> CollectionAssert.AreEqual(new[] { "192.0.2.1", "192.0.2.2" }, Select("::ffff:192.0.2.1", "192.0.2.1", "::ffff:192.0.2.2"));

	[TestMethod]
	public void An_ipv4_address_in_an_ipv6_form_that_cannot_be_a_server_is_left_out()
		=> Assert.IsEmpty(Select("::ffff:0.0.0.0", "::ffff:224.0.0.1"));

	[TestMethod]
	public void Nothing_in_gives_nothing_out()
		=> Assert.IsEmpty(SystemDnsServers.Select([]));

	[TestMethod]
	public void The_edges_of_the_range_of_addresses_that_can_be_servers_are_where_the_rules_put_them()
	{
		Assert.IsTrue(SystemDnsServers.IsUsable(IPAddress.Parse("1.0.0.0")));
		Assert.IsTrue(SystemDnsServers.IsUsable(IPAddress.Parse("223.255.255.255")));
		Assert.IsFalse(SystemDnsServers.IsUsable(IPAddress.Parse("0.255.255.255")));
		Assert.IsFalse(SystemDnsServers.IsUsable(IPAddress.Parse("224.0.0.0")));
		Assert.IsTrue(SystemDnsServers.IsUsable(IPAddress.Parse("fe7f::1")), "Below the link-local range.");
		Assert.IsFalse(SystemDnsServers.IsUsable(IPAddress.Parse("fec0::1")), "The start of the site-local range.");
		Assert.IsTrue(SystemDnsServers.IsUsable(IPAddress.Parse("fd00::1")), "A unique local address is a server.");
	}

	[TestMethod]
	public void What_the_system_lists_now_holds_only_servers_that_can_be_used_and_each_once()
	{
		// The list depends on the computer; what must hold on every computer is what the rules promise, and that reading it does not throw.
		IReadOnlyList<IPAddress> servers = SystemDnsServers.Current();

		Assert.IsTrue(servers.All(SystemDnsServers.IsUsable));
		Assert.HasCount(servers.Distinct().Count(), servers);
		CollectionAssert.AreEqual(servers.ToArray(), SystemDnsServers.Select(servers).ToArray(), "A list that was cleaned is not changed by cleaning it again.");
	}
}
