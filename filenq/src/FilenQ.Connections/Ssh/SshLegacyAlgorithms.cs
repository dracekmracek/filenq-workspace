// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Connections.Ssh;

/// <summary>
/// Old SSH algorithms that a server may still require (switches, firewalls and appliances often do; PuTTY and WinSCP connect to them).
/// The default is <see cref="None"/>: a connection offers modern algorithms only. Each flag is a deliberate, per-host decision that weakens
/// the connection, and a client always prefers the modern algorithms when a server supports both. The values are persisted by
/// <c>FilenQ.Profiles</c> (<c>LegacySshAlgorithms</c>) under the same names and numbers; a test keeps the two in step.
/// </summary>
[Flags]
public enum SshLegacyAlgorithms
{
	None = 0,

	/// <summary>Diffie-Hellman key exchange with SHA-1 (<c>diffie-hellman-group1-sha1</c>, <c>-group14-sha1</c>, <c>-group-exchange-sha1</c>).</summary>
	DiffieHellmanSha1 = 1,

	/// <summary>The CBC ciphers <c>aes128-cbc</c>, <c>aes192-cbc</c> and <c>aes256-cbc</c>.</summary>
	CbcCiphers = 2,

	/// <summary>The cipher <c>3des-cbc</c>.</summary>
	TripleDesCbc = 4,

	/// <summary>The MAC <c>hmac-sha1</c> (also its <c>-etm</c> variant).</summary>
	HmacSha1 = 8,

	/// <summary>Host keys of type <c>ssh-rsa</c>, which are signed with SHA-1 (also the certificate form).</summary>
	RsaSha1HostKey = 16,
}
