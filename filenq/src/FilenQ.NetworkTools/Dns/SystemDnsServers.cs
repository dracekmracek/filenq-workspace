// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace FilenQ.NetworkTools.Dns;

/// <summary>
/// The name servers that the system uses: the DNS addresses of the network interfaces that are up, in the order of the interfaces, without the addresses that cannot be a server (the unspecified address,
/// a multicast or reserved address, the site-local addresses that Windows lists for an interface that has no IPv6 server, a link-local address that has no scope and so cannot be reached) and without
/// repeats. A resolver on this computer (127.0.0.53 of systemd-resolved, for one) is kept: it is the server that the system uses.
/// </summary>
internal static class SystemDnsServers
{
	/// <summary>The servers of the system now; empty when they cannot be read.</summary>
	public static IReadOnlyList<IPAddress> Current()
	{
		List<IPAddress> found = [];

		try
		{
			foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
			{
				if (adapter.OperationalStatus is not OperationalStatus.Up)
					continue;

				try
				{
					found.AddRange(adapter.GetIPProperties().DnsAddresses);
				}
				catch (NetworkInformationException)
				{
					// An interface that cannot tell its servers has none to offer; the others still do.
				}
			}
		}
		catch (NetworkInformationException)
		{
			// The system cannot list its interfaces: it has no servers that can be named.
		}

		return Select(found);
	}

	/// <summary>The addresses that can be used, in order and without repeats.</summary>
	internal static IReadOnlyList<IPAddress> Select(IEnumerable<IPAddress> candidates)
	{
		List<IPAddress> chosen = [];

		foreach (IPAddress candidate in candidates)
		{
			IPAddress address = candidate.IsIPv4MappedToIPv6 ? candidate.MapToIPv4() : candidate;

			if (IsUsable(address) && !chosen.Contains(address))
				chosen.Add(address);
		}

		return chosen;
	}

	internal static bool IsUsable(IPAddress address)
	{
		if (address.AddressFamily is AddressFamily.InterNetwork)
			return address.GetAddressBytes()[0] is > 0 and < 224;

		if (address.AddressFamily is not AddressFamily.InterNetworkV6)
			return false;

		return !address.Equals(IPAddress.IPv6Any)
			&& !address.IsIPv6Multicast
			&& !address.IsIPv6SiteLocal
			&& !(address.IsIPv6LinkLocal && address.ScopeId is 0);
	}
}
