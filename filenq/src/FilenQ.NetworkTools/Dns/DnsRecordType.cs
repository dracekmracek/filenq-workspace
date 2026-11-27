// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace FilenQ.NetworkTools.Dns;

/// <summary>
/// The type of a record. The numbers are the ones of the registry of IANA; a number that has no name here is still a valid type (<c>(DnsRecordType)65280</c>) and is written as <c>TYPE65280</c>,
/// as RFC 3597 says. Only the types that are read into fields say so below (<see cref="DnsRecordData"/>); the data of every other type is kept as the bytes that the server sent.
/// </summary>
public enum DnsRecordType : ushort
{
	/// <summary>An IPv4 address.</summary>
	A = 1,

	/// <summary>The name of a name server of a zone.</summary>
	NS = 2,

	/// <summary>The name that this name is an alias of.</summary>
	CNAME = 5,

	/// <summary>The start of authority of a zone.</summary>
	SOA = 6,

	/// <summary>A name, in the zone that is written backwards from an address (a reverse lookup).</summary>
#pragma warning disable CA1720 // PTR is the registered name of the type (RFC 1035) and is what a person types.
	PTR = 12,
#pragma warning restore CA1720

	/// <summary>A mail exchanger and its preference.</summary>
	MX = 15,

	/// <summary>Text.</summary>
	TXT = 16,

	/// <summary>An IPv6 address.</summary>
	AAAA = 28,

	/// <summary>The host and the port of a service.</summary>
	SRV = 33,

	/// <summary>The pointer to a delegation signer of a child zone (kept as bytes).</summary>
	DS = 43,

	/// <summary>The fingerprint of an SSH host key.</summary>
	SSHFP = 44,

	/// <summary>A signature over a set of records (kept as bytes).</summary>
	RRSIG = 46,

	/// <summary>The proof that a name does not exist (kept as bytes).</summary>
	NSEC = 47,

	/// <summary>A public key of a zone (kept as bytes).</summary>
	DNSKEY = 48,

	/// <summary>The certificate association of a TLS server (kept as bytes).</summary>
	TLSA = 52,

	/// <summary>The service binding of a name (kept as bytes).</summary>
	SVCB = 64,

	/// <summary>The service binding for HTTPS (kept as bytes).</summary>
	HTTPS = 65,

	/// <summary>Every type that the server is willing to say; many servers answer a part of it or none.</summary>
	ANY = 255,

	/// <summary>The certification authorities that may issue certificates for a name.</summary>
	CAA = 257,
}

/// <summary>The names of the types of records and the types that a question may not ask for.</summary>
public static class DnsRecordTypes
{
	/// <summary>The type that carries the options of EDNS; it is never a question and never a record of an answer.</summary>
	internal const ushort Opt = 41;

	/// <summary>The name of a type as it is written in a zone file: a known name, or <c>TYPE</c> and the number.</summary>
	public static string Name(DnsRecordType type)
		=> Enum.IsDefined(type) ? type.ToString() : "TYPE" + ((ushort)type).ToString(CultureInfo.InvariantCulture);

	/// <summary>
	/// Reads the name of a type, in any case: a known name, or <c>TYPE</c> and a number from 1 to 65535. A plain number is not read, so that a typo is not taken for a type that nobody meant.
	/// </summary>
	public static bool TryParse(string? text, out DnsRecordType type)
	{
		type = default;

		if (string.IsNullOrWhiteSpace(text))
			return false;

		string value = text.Trim();

		if (value.StartsWith("TYPE", StringComparison.OrdinalIgnoreCase))
		{
			ReadOnlySpan<char> digits = value.AsSpan(4);

			if (digits.Length is 0 or > 5 || digits.ContainsAnyExceptInRange('0', '9') || !ushort.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out ushort number) || number is 0)
				return false;

			type = (DnsRecordType)number;

			return true;
		}

		foreach (DnsRecordType known in Enum.GetValues<DnsRecordType>())
		{
			if (string.Equals(known.ToString(), value, StringComparison.OrdinalIgnoreCase))
			{
				type = known;

				return true;
			}
		}

		return false;
	}

	/// <summary>
	/// Whether a question may ask for the type. A zone transfer (<c>AXFR</c>, <c>IXFR</c>) is not a lookup: it is an answer of many messages that copies a whole zone, and a tool that looks names
	/// up does not ask for it. The other types that are refused are not types of data at all: the pseudo-record of EDNS, the keys and signatures of transactions, and the two reserved numbers.
	/// </summary>
	public static bool CanBeAsked(DnsRecordType type, [NotNullWhen(false)] out string? reason)
	{
		reason = (ushort)type switch
		{
			0 or 65535 => "This number is reserved and is not a type of record.",
			251 or 252 => "A zone transfer copies a whole zone and is not a lookup; it is not supported.",
			Opt => "OPT carries the options of EDNS and is not a type of record that can be asked for.",
			249 or 250 => "TKEY and TSIG are for the keys of transactions and are not types of record that can be asked for.",
			_ => null,
		};

		return reason is null;
	}
}
