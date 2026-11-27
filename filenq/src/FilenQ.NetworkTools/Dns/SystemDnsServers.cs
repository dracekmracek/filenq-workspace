// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace FilenQ.NetworkTools.Dns;

/// <summary>An interface of the computer as far as its name servers go: whether it is up, and the servers that it lists (asked for only when it is up, and which the system may fail to tell).</summary>
/// <param name="Status">The operational state of the interface.</param>
/// <param name="Servers">Reads the DNS addresses of the interface.</param>
internal readonly record struct SystemAdapter(OperationalStatus Status, Func<IEnumerable<IPAddress>> Servers);

/// <summary>
/// The name servers that the system uses: the DNS addresses of the network interfaces that are up, in the order of the interfaces, without the addresses that cannot be a server (the unspecified address,
/// a multicast or reserved address, the site-local addresses that Windows lists for an interface that has no IPv6 server, a link-local address that has no scope and so cannot be reached) and without
/// repeats. A resolver on this computer (127.0.0.53 of systemd-resolved, for one) is kept: it is the server that the system uses.
/// </summary>
internal static class SystemDnsServers
{
	/// <summary>The servers of the system now; empty when they cannot be read.</summary>
	public static IReadOnlyList<IPAddress> Current()
		=> From(ListAdapters);

	/// <summary>The servers of the interfaces that <paramref name="adapters"/> lists: only those that are up, an interface that cannot tell its servers is left out, and nothing is left when the interfaces cannot be listed.</summary>
	internal static IReadOnlyList<IPAddress> From(Func<IEnumerable<SystemAdapter>> adapters)
	{
		List<IPAddress> found = [];

		try
		{
			foreach (SystemAdapter adapter in adapters())
			{
				if (adapter.Status is not OperationalStatus.Up)
					continue;

				try
				{
					found.AddRange(adapter.Servers());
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

	private static IEnumerable<SystemAdapter> ListAdapters()
		=> NetworkInterface.GetAllNetworkInterfaces().Select(static adapter => new SystemAdapter(adapter.OperationalStatus, () => adapter.GetIPProperties().DnsAddresses));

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
