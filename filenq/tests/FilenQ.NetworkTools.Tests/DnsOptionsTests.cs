// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using FilenQ.NetworkTools.Dns;

namespace FilenQ.NetworkTools.Tests;

[TestClass]
public sealed class DnsOptionsTests
{
	[TestMethod]
	public void The_defaults_are_the_ones_that_the_documentation_names_and_are_valid()
	{
		DnsQueryOptions options = new();

		Assert.IsNull(options.Server);
		Assert.AreEqual(DnsTransportMode.UdpThenTcp, options.Mode);
		Assert.IsTrue(options.RecursionDesired);
		Assert.IsFalse(options.CheckingDisabled);
		Assert.IsTrue(options.UseEdns);
		Assert.IsFalse(options.DnssecOk);
		Assert.AreEqual(1232, options.UdpPayloadSize);
		Assert.AreEqual(TimeSpan.FromSeconds(3), options.AttemptTimeout);
		Assert.AreEqual(2, options.Attempts);
		Assert.AreEqual(TimeSpan.FromSeconds(5), options.TcpTimeout);
		Assert.AreEqual(TimeSpan.FromSeconds(20), options.TotalTimeout);
		Assert.AreEqual(3, options.MaxServers);

		options.Validate();
	}

	[TestMethod]
	public void The_limits_are_the_ones_that_the_documentation_names()
	{
		Assert.AreEqual(TimeSpan.FromMinutes(5), DnsQueryOptions.MaxTimeout);
		Assert.AreEqual(53, DnsQueryOptions.DefaultPort);
		Assert.AreEqual(8, DnsQueryOptions.MaxServersLimit);
		Assert.AreEqual(5, DnsQueryOptions.MaxAttemptsLimit);
		Assert.AreEqual(512, DnsQueryOptions.MinUdpPayloadSize);
		Assert.AreEqual(4096, DnsQueryOptions.MaxUdpPayloadSize);
	}

	[TestMethod]
	[DataRow(1)]
	[DataRow(2)]
	[DataRow(5)]
	public void A_number_of_attempts_from_one_to_five_is_valid(int attempts)
		=> new DnsQueryOptions { Attempts = attempts }.Validate();

	[TestMethod]
	[DataRow(0)]
	[DataRow(-1)]
	[DataRow(6)]
	[DataRow(int.MaxValue)]
	public void Any_other_number_of_attempts_is_refused(int attempts)
	{
		ArgumentOutOfRangeException error = Assert.ThrowsExactly<ArgumentOutOfRangeException>(new DnsQueryOptions { Attempts = attempts }.Validate);

		Assert.AreEqual("Attempts", error.ParamName);
	}

	[TestMethod]
	[DataRow(1)]
	[DataRow(3)]
	[DataRow(8)]
	public void A_number_of_servers_from_one_to_eight_is_valid(int servers)
		=> new DnsQueryOptions { MaxServers = servers }.Validate();

	[TestMethod]
	[DataRow(0)]
	[DataRow(-1)]
	[DataRow(9)]
	public void Any_other_number_of_servers_is_refused(int servers)
	{
		ArgumentOutOfRangeException error = Assert.ThrowsExactly<ArgumentOutOfRangeException>(new DnsQueryOptions { MaxServers = servers }.Validate);

		Assert.AreEqual("MaxServers", error.ParamName);
	}

	[TestMethod]
	[DataRow(512)]
	[DataRow(1232)]
	[DataRow(4096)]
	public void A_size_of_datagram_from_512_to_4096_is_valid(int size)
		=> new DnsQueryOptions { UdpPayloadSize = size }.Validate();

	[TestMethod]
	[DataRow(0)]
	[DataRow(511)]
	[DataRow(4097)]
	[DataRow(65535)]
	[DataRow(-512)]
	public void Any_other_size_of_datagram_is_refused(int size)
	{
		ArgumentOutOfRangeException error = Assert.ThrowsExactly<ArgumentOutOfRangeException>(new DnsQueryOptions { UdpPayloadSize = size }.Validate);

		Assert.AreEqual("UdpPayloadSize", error.ParamName);
	}

	[TestMethod]
	public void A_time_limit_is_valid_when_it_is_longer_than_nothing_and_at_most_five_minutes()
	{
		foreach (TimeSpan limit in new[] { TimeSpan.FromTicks(1), TimeSpan.FromMilliseconds(1), TimeSpan.FromSeconds(3), TimeSpan.FromMinutes(5) })
		{
			new DnsQueryOptions { AttemptTimeout = limit }.Validate();
			new DnsQueryOptions { TcpTimeout = limit }.Validate();
			new DnsQueryOptions { TotalTimeout = limit }.Validate();
		}
	}

	[TestMethod]
	public void Any_other_time_limit_is_refused_and_the_one_that_is_wrong_is_named()
	{
		foreach (TimeSpan limit in new[] { TimeSpan.Zero, TimeSpan.FromMilliseconds(-1), TimeSpan.FromSeconds(-5), Timeout.InfiniteTimeSpan, TimeSpan.FromMinutes(5) + TimeSpan.FromTicks(1), TimeSpan.FromHours(1), TimeSpan.MaxValue })
		{
			Assert.AreEqual("AttemptTimeout", Assert.ThrowsExactly<ArgumentOutOfRangeException>(new DnsQueryOptions { AttemptTimeout = limit }.Validate).ParamName, limit.ToString());
			Assert.AreEqual("TcpTimeout", Assert.ThrowsExactly<ArgumentOutOfRangeException>(new DnsQueryOptions { TcpTimeout = limit }.Validate).ParamName, limit.ToString());
			Assert.AreEqual("TotalTimeout", Assert.ThrowsExactly<ArgumentOutOfRangeException>(new DnsQueryOptions { TotalTimeout = limit }.Validate).ParamName, limit.ToString());
		}
	}

	[TestMethod]
	public void The_do_bit_needs_the_edns_record_that_carries_it()
	{
		new DnsQueryOptions { DnssecOk = true, UseEdns = true }.Validate();
		new DnsQueryOptions { DnssecOk = false, UseEdns = false }.Validate();

		ArgumentException error = Assert.ThrowsExactly<ArgumentException>(new DnsQueryOptions { DnssecOk = true, UseEdns = false }.Validate);

		Assert.AreEqual("DnssecOk", error.ParamName);
	}

	[TestMethod]
	public void A_mode_that_is_not_one_of_the_modes_is_refused()
	{
		foreach (DnsTransportMode mode in Enum.GetValues<DnsTransportMode>())
			new DnsQueryOptions { Mode = mode }.Validate();

		ArgumentOutOfRangeException error = Assert.ThrowsExactly<ArgumentOutOfRangeException>(new DnsQueryOptions { Mode = (DnsTransportMode)99 }.Validate);

		Assert.AreEqual("Mode", error.ParamName);
	}

	// ---- the server -------------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	[DataRow("127.0.0.1", 53)]
	[DataRow("127.0.0.53", 53)]
	[DataRow("192.0.2.1", 5353)]
	[DataRow("10.0.0.1", 1)]
	[DataRow("8.8.8.8", 65535)]
	[DataRow("223.255.255.255", 53)]
	[DataRow("1.0.0.0", 53)]
	[DataRow("240.0.0.1", 53)]
	[DataRow("::1", 53)]
	[DataRow("2001:db8::53", 53)]
	[DataRow("fe80::1", 53)]
	[DataRow("fd00::1", 53)]
	public void The_address_of_one_host_is_a_server(string address, int port)
		=> new DnsQueryOptions { Server = new IPEndPoint(IPAddress.Parse(address), port) }.Validate();

	[TestMethod]
	[DataRow("0.0.0.0")]
	[DataRow("::")]
	[DataRow("255.255.255.255")]
	[DataRow("224.0.0.1")]
	[DataRow("224.0.0.251")]
	[DataRow("239.255.255.250")]
	[DataRow("224.0.0.0")]
	[DataRow("239.255.255.255")]
	[DataRow("ff00::")]
	[DataRow("ff02::1")]
	[DataRow("ff02::fb")]
	[DataRow("ff0e::1")]
	public void An_address_that_no_host_has_and_the_address_of_a_group_are_refused(string address)
	{
		ArgumentException error = Assert.ThrowsExactly<ArgumentException>(new DnsQueryOptions { Server = new IPEndPoint(IPAddress.Parse(address), 53) }.Validate);

		Assert.AreEqual("server", error.ParamName);
		Assert.Contains("address of one host", error.Message);
	}

	[TestMethod]
	public void Port_zero_is_refused()
	{
		ArgumentException error = Assert.ThrowsExactly<ArgumentException>(new DnsQueryOptions { Server = new IPEndPoint(IPAddress.Loopback, 0) }.Validate);

		Assert.Contains("port", error.Message);
	}

	[TestMethod]
	public void Two_sets_of_options_with_the_same_values_are_equal()
	{
		Assert.AreEqual(new DnsQueryOptions(), new DnsQueryOptions());
		Assert.AreNotEqual(new DnsQueryOptions(), new DnsQueryOptions { Attempts = 3 });
		Assert.AreEqual(new DnsQueryOptions { Server = new IPEndPoint(IPAddress.Loopback, 53) }, new DnsQueryOptions { Server = new IPEndPoint(IPAddress.Loopback, 53) });
	}
}
