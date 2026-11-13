// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Renci.SshNet;

namespace FilenQ.Connections.Ssh;

/// <summary>
/// Decides which SSH algorithms a connection offers. SSH.NET offers old algorithms by default (SHA-1 key exchange and MAC, CBC ciphers,
/// SHA-1 RSA host keys); this policy removes every algorithm that is neither listed as modern here nor opted into with
/// <see cref="SshLegacyAlgorithms"/>. An allow-list rather than a deny-list, so that an algorithm that a future SSH.NET version starts to offer
/// stays out until somebody has classified it. The order SSH.NET chose (modern first) is kept: when a server supports both, the modern
/// algorithm wins.
/// </summary>
internal static class SshAlgorithmPolicy
{
	// Every algorithm that SSH.NET offers is classified below. A test compares the library's default offer with these lists and fails on
	// an unclassified name, so upgrading the library cannot add an algorithm without a decision.
	private static readonly string[] ModernKeyExchange =
	[
		"mlkem768x25519-sha256",
		"sntrup761x25519-sha512",
		"sntrup761x25519-sha512@openssh.com",
		"curve25519-sha256",
		"curve25519-sha256@libssh.org",
		"ecdh-sha2-nistp256",
		"ecdh-sha2-nistp384",
		"ecdh-sha2-nistp521",
		"diffie-hellman-group-exchange-sha256",
		"diffie-hellman-group16-sha512",
		"diffie-hellman-group18-sha512",
		"diffie-hellman-group14-sha256",
	];

	private static readonly (SshLegacyAlgorithms Flag, string Name)[] LegacyKeyExchange =
	[
		(SshLegacyAlgorithms.DiffieHellmanSha1, "diffie-hellman-group-exchange-sha1"),
		(SshLegacyAlgorithms.DiffieHellmanSha1, "diffie-hellman-group14-sha1"),
		(SshLegacyAlgorithms.DiffieHellmanSha1, "diffie-hellman-group1-sha1"),
	];

	private static readonly string[] ModernCiphers =
	[
		"aes128-ctr",
		"aes192-ctr",
		"aes256-ctr",
		"aes128-gcm@openssh.com",
		"aes256-gcm@openssh.com",
		"chacha20-poly1305@openssh.com",
	];

	private static readonly (SshLegacyAlgorithms Flag, string Name)[] LegacyCiphers =
	[
		(SshLegacyAlgorithms.CbcCiphers, "aes128-cbc"),
		(SshLegacyAlgorithms.CbcCiphers, "aes192-cbc"),
		(SshLegacyAlgorithms.CbcCiphers, "aes256-cbc"),
		(SshLegacyAlgorithms.TripleDesCbc, "3des-cbc"),
	];

	private static readonly string[] ModernMacs =
	[
		"hmac-sha2-256",
		"hmac-sha2-512",
		"hmac-sha2-256-etm@openssh.com",
		"hmac-sha2-512-etm@openssh.com",
	];

	private static readonly (SshLegacyAlgorithms Flag, string Name)[] LegacyMacs =
	[
		(SshLegacyAlgorithms.HmacSha1, "hmac-sha1"),
		(SshLegacyAlgorithms.HmacSha1, "hmac-sha1-etm@openssh.com"),
	];

	private static readonly string[] ModernHostKeys =
	[
		"ssh-ed25519-cert-v01@openssh.com",
		"ecdsa-sha2-nistp256-cert-v01@openssh.com",
		"ecdsa-sha2-nistp384-cert-v01@openssh.com",
		"ecdsa-sha2-nistp521-cert-v01@openssh.com",
		"rsa-sha2-512-cert-v01@openssh.com",
		"rsa-sha2-256-cert-v01@openssh.com",
		"ssh-ed25519",
		"ecdsa-sha2-nistp256",
		"ecdsa-sha2-nistp384",
		"ecdsa-sha2-nistp521",
		"rsa-sha2-512",
		"rsa-sha2-256",
	];

	private static readonly (SshLegacyAlgorithms Flag, string Name)[] LegacyHostKeys =
	[
		(SshLegacyAlgorithms.RsaSha1HostKey, "ssh-rsa"),
		(SshLegacyAlgorithms.RsaSha1HostKey, "ssh-rsa-cert-v01@openssh.com"),
	];

	// Compression is negotiated after authentication and is not a weakness of the algorithms above.
	private static readonly string[] Compression = ["none", "zlib@openssh.com"];

	/// <summary>Every flag that has an effect; a value with any other bit set is rejected by option validation.</summary>
	internal const SshLegacyAlgorithms AllFlags =
		SshLegacyAlgorithms.DiffieHellmanSha1 |
		SshLegacyAlgorithms.CbcCiphers |
		SshLegacyAlgorithms.TripleDesCbc |
		SshLegacyAlgorithms.HmacSha1 |
		SshLegacyAlgorithms.RsaSha1HostKey;

	/// <summary>Removes from <paramref name="info"/> every algorithm that is not modern and not allowed by <paramref name="allowed"/>.</summary>
	internal static void Apply(ConnectionInfo info, SshLegacyAlgorithms allowed)
	{
		ArgumentNullException.ThrowIfNull(info);

		Restrict(info.KeyExchangeAlgorithms, ModernKeyExchange, LegacyKeyExchange, allowed);
		Restrict(info.Encryptions, ModernCiphers, LegacyCiphers, allowed);
		Restrict(info.HmacAlgorithms, ModernMacs, LegacyMacs, allowed);
		Restrict(info.HostKeyAlgorithms, ModernHostKeys, LegacyHostKeys, allowed);
		Restrict(info.CompressionAlgorithms, Compression, [], allowed);
	}

	/// <summary>The algorithm names that <paramref name="flags"/> switches on, for the screen that asks the user to opt in.</summary>
	internal static IReadOnlyList<string> NamesOf(SshLegacyAlgorithms flags)
	{
		List<string> names = [];

		foreach ((SshLegacyAlgorithms flag, string name) in LegacyKeyExchange.Concat(LegacyCiphers).Concat(LegacyMacs).Concat(LegacyHostKeys))
		{
			if ((flags & flag) is not SshLegacyAlgorithms.None && !names.Contains(name))
				names.Add(name);
		}

		return names;
	}

	/// <summary>Which flag, if any, makes <paramref name="algorithm"/> acceptable. <see cref="SshLegacyAlgorithms.None"/> for a modern or unknown name.</summary>
	internal static SshLegacyAlgorithms FlagFor(string algorithm)
	{
		foreach ((SshLegacyAlgorithms flag, string name) in LegacyKeyExchange.Concat(LegacyCiphers).Concat(LegacyMacs).Concat(LegacyHostKeys))
		{
			if (string.Equals(name, algorithm, StringComparison.Ordinal))
				return flag;
		}

		return SshLegacyAlgorithms.None;
	}

	/// <summary>True when <paramref name="algorithm"/> is classified, as modern or legacy, in any of the lists.</summary>
	internal static bool IsClassified(string algorithm)
	{
		return Array.IndexOf(ModernKeyExchange, algorithm) >= 0 ||
			Array.IndexOf(ModernCiphers, algorithm) >= 0 ||
			Array.IndexOf(ModernMacs, algorithm) >= 0 ||
			Array.IndexOf(ModernHostKeys, algorithm) >= 0 ||
			Array.IndexOf(Compression, algorithm) >= 0 ||
			FlagFor(algorithm) is not SshLegacyAlgorithms.None;
	}

	private static void Restrict<TValue>(
		IDictionary<string, TValue> offered,
		string[] modern,
		(SshLegacyAlgorithms Flag, string Name)[] legacy,
		SshLegacyAlgorithms allowed)
	{
		HashSet<string> permitted = new(modern, StringComparer.Ordinal);

		foreach ((SshLegacyAlgorithms flag, string name) in legacy)
		{
			if ((allowed & flag) is not SshLegacyAlgorithms.None)
				permitted.Add(name);
		}

		foreach (string name in offered.Keys.ToArray())
		{
			if (!permitted.Contains(name))
				offered.Remove(name);
		}

		// SSH.NET does not put every old algorithm last (it lists hmac-sha1 before the modern -etm MACs, and the SHA-1 RSA certificate before
		// ssh-ed25519). The client's order decides which algorithm a server that supports several one gets, so an opted-in old algorithm
		// is moved behind every modern one: it is a fallback, never a preference.
		foreach ((SshLegacyAlgorithms _, string name) in legacy)
		{
			if (permitted.Contains(name) && offered.TryGetValue(name, out TValue? value) && value is not null)
			{
				offered.Remove(name);
				offered.Add(name, value);
			}
		}
	}
}
