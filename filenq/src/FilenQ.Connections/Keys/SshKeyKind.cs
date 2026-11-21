// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Connections.Keys;

/// <summary>The kinds of SSH key that <see cref="SshKeyGenerator"/> makes. RSA below 3072 bits and DSA are left out on purpose.</summary>
public enum SshKeyKind
{
	/// <summary>Ed25519: the choice of current OpenSSH, small and fast. Servers older than OpenSSH 6.5 do not know it.</summary>
	Ed25519,

	/// <summary>RSA with a 3072-bit modulus.</summary>
	Rsa3072,

	/// <summary>RSA with a 4096-bit modulus: for servers and appliances that do not know the other kinds. Making it takes a few seconds.</summary>
	Rsa4096,

	/// <summary>ECDSA on the NIST curve P-256.</summary>
	EcdsaP256,

	/// <summary>ECDSA on the NIST curve P-384.</summary>
	EcdsaP384,

	/// <summary>ECDSA on the NIST curve P-521.</summary>
	EcdsaP521,
}
