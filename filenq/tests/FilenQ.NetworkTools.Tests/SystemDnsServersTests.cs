// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.NetworkInformation;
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

	private static SystemAdapter Adapter(OperationalStatus status, params string[] servers)
		=> new(status, () => servers.Select(IPAddress.Parse));

	[TestMethod]
	public void Only_the_interfaces_that_are_up_are_asked_for_their_servers()
	{
		List<OperationalStatus> asked = [];
		SystemAdapter Counted(OperationalStatus status, string server)
			=> new(status, () =>
			{
				asked.Add(status);

				return [IPAddress.Parse(server)];
			});

		IReadOnlyList<IPAddress> servers = SystemDnsServers.From(() =>
		[
			Counted(OperationalStatus.Down, "192.0.2.1"),
			Counted(OperationalStatus.Up, "192.0.2.2"),
			Counted(OperationalStatus.Dormant, "192.0.2.3"),
			Counted(OperationalStatus.NotPresent, "192.0.2.4"),
			Counted(OperationalStatus.LowerLayerDown, "192.0.2.5"),
			Counted(OperationalStatus.Testing, "192.0.2.6"),
			Counted(OperationalStatus.Unknown, "192.0.2.7"),
			Counted(OperationalStatus.Up, "192.0.2.8"),
		]);

		CollectionAssert.AreEqual(new[] { IPAddress.Parse("192.0.2.2"), IPAddress.Parse("192.0.2.8") }, servers.ToArray());
		CollectionAssert.AreEqual(new[] { OperationalStatus.Up, OperationalStatus.Up }, asked, "An interface that is not up is not even asked.");
	}

	[TestMethod]
	public void The_servers_of_the_interfaces_come_in_the_order_of_the_interfaces_and_each_once()
	{
		IReadOnlyList<IPAddress> servers = SystemDnsServers.From(() =>
		[
			Adapter(OperationalStatus.Up, "192.0.2.1", "2001:db8::1"),
			Adapter(OperationalStatus.Up, "192.0.2.1", "0.0.0.0", "192.0.2.2"),
			Adapter(OperationalStatus.Up),
		]);

		CollectionAssert.AreEqual(new[] { "192.0.2.1", "2001:db8::1", "192.0.2.2" }, servers.Select(static address => address.ToString()).ToArray());
	}

	[TestMethod]
	public void An_interface_that_cannot_tell_its_servers_is_left_out_and_the_others_still_count()
	{
		IReadOnlyList<IPAddress> servers = SystemDnsServers.From(() =>
		[
			new SystemAdapter(OperationalStatus.Up, static () => throw new NetworkInformationException()),
			Adapter(OperationalStatus.Up, "192.0.2.9"),
		]);

		CollectionAssert.AreEqual(new[] { IPAddress.Parse("192.0.2.9") }, servers.ToArray());
	}

	[TestMethod]
	public void A_system_that_cannot_list_its_interfaces_has_no_servers()
		=> Assert.IsEmpty(SystemDnsServers.From(static () => throw new NetworkInformationException()));

	[TestMethod]
	public void Only_the_failure_of_the_system_to_tell_is_taken_as_no_servers()
	{
		_ = Assert.ThrowsExactly<InvalidOperationException>(() => SystemDnsServers.From(static () => [new SystemAdapter(OperationalStatus.Up, static () => throw new InvalidOperationException("a defect"))]));
		_ = Assert.ThrowsExactly<InvalidOperationException>(static () => SystemDnsServers.From(static () => throw new InvalidOperationException("a defect")));
	}

	[TestMethod]
	public void The_servers_of_the_system_are_those_of_the_interfaces_that_are_up()
	{
		// The oracle is the list of the system itself, read here the plain way: Current takes the interfaces that are up and the servers that they list, and nothing else.
		List<IPAddress> expected = [];

		try
		{
			foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
			{
				if (adapter.OperationalStatus is OperationalStatus.Up)
					expected.AddRange(adapter.GetIPProperties().DnsAddresses);
			}
		}
		catch (NetworkInformationException ex)
		{
			Assert.Inconclusive($"The system cannot list its interfaces ({ex.Message}).");
		}

		CollectionAssert.AreEqual(SystemDnsServers.Select(expected).ToArray(), SystemDnsServers.Current().ToArray());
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
