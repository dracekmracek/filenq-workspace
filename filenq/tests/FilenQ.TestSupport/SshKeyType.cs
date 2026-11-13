// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.TestSupport;

/// <summary>
/// Key types the SSH test server can use. Real servers differ: current OpenSSH defaults to ed25519, but FIPS-mode and
/// older servers often have only RSA or ECDSA host keys, and a lot of users still hold RSA client keys.
/// </summary>
public enum SshKeyType
{
	Ed25519,
	Rsa,
	Ecdsa,
}

public static class SshKeyTypeExtensions
{
	/// <summary>The <c>ssh-keygen</c> arguments that select this type (and a strength no weaker than current recommendations).</summary>
	public static string[] KeygenArguments(this SshKeyType type)
		=> type switch
		{
			SshKeyType.Ed25519 => ["-t", "ed25519"],
			SshKeyType.Rsa => ["-t", "rsa", "-b", "3072"],
			SshKeyType.Ecdsa => ["-t", "ecdsa", "-b", "256"],
			_ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
		};

	/// <summary>How OpenSSH labels a key of this type in its log, for example <c>RSA SHA256:</c> in "Accepted publickey for ... ssh2: RSA SHA256:...".</summary>
	public static string ServerLogLabel(this SshKeyType type)
		=> type switch
		{
			SshKeyType.Ed25519 => "ED25519 SHA256:",
			SshKeyType.Rsa => "RSA SHA256:",
			SshKeyType.Ecdsa => "ECDSA SHA256:",
			_ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
		};

	/// <summary>The key type name that appears in an OpenSSH public key and in the SSH wire format.</summary>
	public static string WireName(this SshKeyType type)
		=> type switch
		{
			SshKeyType.Ed25519 => "ssh-ed25519",
			SshKeyType.Rsa => "ssh-rsa",
			SshKeyType.Ecdsa => "ecdsa-sha2-nistp256",
			_ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
		};
}
