// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace FilenQ.Connections.HostKeys;

/// <summary>
/// An SSH server public key in SSH wire format (RFC 4253 section 6.6): <c>string key-type, key-specific data</c>.
/// Identity is the exact key blob, never the negotiated signature algorithm name, so an RSA key keeps the
/// same identity whether the server signs with <c>ssh-rsa</c>, <c>rsa-sha2-256</c> or <c>rsa-sha2-512</c>.
/// </summary>
public sealed class HostPublicKey : IEquatable<HostPublicKey>
{
	private const int MaxBlobLength = 16 * 1024;

	private readonly byte[] _blob;

	/// <param name="publicKeyBlob">The raw key blob. The bytes are copied.</param>
	/// <exception cref="ArgumentException">The blob is not a well-formed SSH public key blob.</exception>
	public HostPublicKey(ReadOnlySpan<byte> publicKeyBlob)
	{
		if (publicKeyBlob.Length is 0 || publicKeyBlob.Length > MaxBlobLength)
			throw new ArgumentException("The SSH public key blob has an invalid length.", nameof(publicKeyBlob));

		if (!TryReadKeyType(publicKeyBlob, out string? keyType))
			throw new ArgumentException("The SSH public key blob is malformed.", nameof(publicKeyBlob));

		_blob = publicKeyBlob.ToArray();
		KeyType = keyType;
		FingerprintSha256 = ComputeFingerprint(_blob);
	}

	/// <summary>Key type embedded in the blob, for example <c>ssh-ed25519</c> or <c>ssh-rsa</c>.</summary>
	public string KeyType { get; }

	/// <summary>OpenSSH-style fingerprint: <c>SHA256:</c> followed by unpadded base64 of the SHA-256 digest.</summary>
	public string FingerprintSha256 { get; }

	public ReadOnlySpan<byte> AsSpan()
		=> _blob;

	/// <summary>Parses the first two fields of an OpenSSH public key line (<c>type base64 [comment]</c>), as written by <c>ssh-keygen</c> into <c>*.pub</c> files.</summary>
	/// <exception cref="FormatException">The line is not a valid OpenSSH public key line.</exception>
	public static HostPublicKey ParseOpenSshPublicKey(string line)
	{
		ArgumentNullException.ThrowIfNull(line);

		string[] parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
		if (parts.Length < 2)
			throw new FormatException("An OpenSSH public key line must contain a key type and base64 key data.");

		byte[] blob;
		try
		{
			blob = Convert.FromBase64String(parts[1]);
		}
		catch (FormatException ex)
		{
			throw new FormatException("The OpenSSH public key data is not valid base64.", ex);
		}

		HostPublicKey key;
		try
		{
			key = new HostPublicKey(blob);
		}
		catch (ArgumentException ex)
		{
			throw new FormatException("The OpenSSH public key data is malformed.", ex);
		}

		// A mismatch between the declared type and the blob content indicates a corrupted or tampered line.
		if (!string.Equals(parts[0], key.KeyType, StringComparison.Ordinal))
			throw new FormatException("The OpenSSH public key type does not match the key data.");

		return key;
	}

	public bool Equals(HostPublicKey? other)
		=> other is not null && _blob.AsSpan().SequenceEqual(other._blob);

	public override bool Equals(object? obj)
		=> Equals(obj as HostPublicKey);

	public override int GetHashCode()
	{
		HashCode hash = new();
		hash.AddBytes(_blob);
		return hash.ToHashCode();
	}

	public override string ToString()
		=> $"{KeyType} {FingerprintSha256}";

	private static string ComputeFingerprint(ReadOnlySpan<byte> blob)
	{
		Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
		SHA256.HashData(blob, digest);

		return "SHA256:" + Convert.ToBase64String(digest).TrimEnd('=');
	}

	private static bool TryReadKeyType(ReadOnlySpan<byte> blob, out string keyType)
	{
		keyType = string.Empty;

		if (blob.Length < sizeof(uint))
			return false;

		uint length = BinaryPrimitives.ReadUInt32BigEndian(blob);
		if (length is 0 or > 64 || length > blob.Length - sizeof(uint))
			return false;

		ReadOnlySpan<byte> name = blob.Slice(sizeof(uint), (int)length);
		foreach (byte b in name)
		{
			// Key type names are printable ASCII without spaces (RFC 4251 algorithm names).
			if (b is <= 0x20 or >= 0x7F)
				return false;
		}

		keyType = Encoding.ASCII.GetString(name);
		return true;
	}
}
