// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Sockets;

namespace FilenQ.NetworkTools.Http;

/// <summary>
/// Tells the addresses of the internet from the addresses of a local network: loopback, private, link-local, shared, documentation, multicast and reserved ranges, and the IPv6 forms that carry an
/// IPv4 address. The probe uses it so that a server on the internet cannot send it to a service on this computer or in this network by a redirect.
/// </summary>
internal static class IpClassification
{
	/// <summary>True for an address that belongs to the internet at large; false for every address that a router would not send out of a local network.</summary>
	public static bool IsPublic(IPAddress address)
	{
		ArgumentNullException.ThrowIfNull(address);

		byte[] bytes = address.GetAddressBytes();

		return address.AddressFamily switch
		{
			AddressFamily.InterNetwork => IsPublicV4(bytes),
			AddressFamily.InterNetworkV6 => IsPublicV6(bytes),
			_ => false,
		};
	}

	private static bool IsPublicV4(ReadOnlySpan<byte> a)
		=> !(
			a[0] is 0 or 10 or 127
			|| a[0] >= 224
			|| (a[0] is 100 && (a[1] & 0xC0) is 64)
			|| (a[0] is 169 && a[1] is 254)
			|| (a[0] is 172 && (a[1] & 0xF0) is 16)
			|| (a[0] is 192 && a[1] is 168)
			|| (a[0] is 192 && a[1] is 0 && a[2] is 0 or 2)
			|| (a[0] is 198 && (a[1] & 0xFE) is 18)
			|| (a[0] is 198 && a[1] is 51 && a[2] is 100)
			|| (a[0] is 203 && a[1] is 0 && a[2] is 113));

	private static bool IsPublicV6(ReadOnlySpan<byte> a)
	{
		// ::ffff:a.b.c.d (mapped), ::a.b.c.d (compatible, which also is :: and ::1), ::ffff:0:a.b.c.d (translated), 64:ff9b::a.b.c.d (NAT64) and 2002:a.b.c.d:: (6to4) carry an IPv4 address,
		// and it is that address that counts.
		if (IsZero(a[..10]) && ((a[10] is 0xFF && a[11] is 0xFF) || (a[10] is 0 && a[11] is 0)))
			return IsPublicV4(a[12..]);

		if (IsZero(a[..8]) && a[8] is 0xFF && a[9] is 0xFF && a[10] is 0 && a[11] is 0)
			return IsPublicV4(a[12..]);

		if (a[0] is 0x00 && a[1] is 0x64 && a[2] is 0xFF && a[3] is 0x9B && IsZero(a[4..12]))
			return IsPublicV4(a[12..]);

		if (a[0] is 0x20 && a[1] is 0x02)
			return IsPublicV4(a.Slice(2, 4));

		return !(
			a[0] is 0xFF
			|| (a[0] & 0xFE) is 0xFC
			|| (a[0] is 0xFE && (a[1] & 0xC0) is 0x80 or 0xC0)
			|| (a[0] is 0x20 && a[1] is 0x01 && a[2] is 0x0D && a[3] is 0xB8)
			|| (a[0] is 0x3F && a[1] is 0xFF && (a[2] & 0xF0) is 0)
			|| (a[0] is 0x01 && a[1] is 0x00 && IsZero(a[2..8]))
			|| (a[0] is 0x00 && a[1] is 0x64 && a[2] is 0xFF && a[3] is 0x9B && a[4] is 0x00 && a[5] is 0x01));
	}

	private static bool IsZero(ReadOnlySpan<byte> bytes)
	{
		foreach (byte b in bytes)
		{
			if (b is not 0)
				return false;
		}

		return true;
	}
}
