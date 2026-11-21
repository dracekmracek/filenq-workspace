// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Security.Cryptography;
using FilenQ.Connections.HostKeys;

namespace FilenQ.Connections.Keys;

/// <summary>
/// A new SSH key pair, as made by <see cref="SshKeyGenerator"/>. The public half is text and can be shown and copied freely; the private half stays inside until
/// <see cref="ExportPrivateKey"/> writes it in the OpenSSH format, and is overwritten with zeros when the key is disposed.
/// </summary>
public sealed class GeneratedSshKey : IDisposable
{
	/// <summary>The shortest passphrase for a private key. <c>ssh-keygen</c> refuses a shorter one as well; no passphrase at all is a different, explicit choice.</summary>
	public const int MinimumPassphraseLength = 5;

	/// <summary>The number of rounds of the key derivation function that <c>ssh-keygen</c> uses for a private key by default (<c>-a 16</c>).</summary>
	public const int DefaultKdfRounds = 16;

	/// <summary>The most rounds that <see cref="ExportPrivateKey"/> accepts. Every round makes opening the key as slow as it makes it for an attacker.</summary>
	public const int MaxKdfRounds = 1000;

	private readonly byte[] _publicBlob;
	private byte[]? _privateFields;

	internal GeneratedSshKey(SshKeyKind kind, string keyType, int bits, byte[] publicBlob, byte[] privateFields, string comment)
	{
		Kind = kind;
		KeyType = keyType;
		Bits = bits;
		Comment = comment;
		_publicBlob = publicBlob;
		_privateFields = privateFields;

		FingerprintSha256 = new HostPublicKey(publicBlob).FingerprintSha256;
		PublicKeyLine = comment.Length is 0
			? $"{keyType} {Convert.ToBase64String(publicBlob)}"
			: $"{keyType} {Convert.ToBase64String(publicBlob)} {comment}";
	}

	public SshKeyKind Kind { get; }

	/// <summary>The type name of the key in the SSH wire format, for example <c>ssh-ed25519</c>.</summary>
	public string KeyType { get; }

	/// <summary>The size of the key in bits: 256 for Ed25519, the size of the modulus for RSA, the size of the curve for ECDSA.</summary>
	public int Bits { get; }

	/// <summary>The comment that is stored in the public key line and in the private key file; <c>ssh-keygen</c> calls it the comment too.</summary>
	public string Comment { get; }

	/// <summary>The line for an <c>authorized_keys</c> file or a <c>.pub</c> file, without a line break: the key type, the key in base64 and the comment.</summary>
	public string PublicKeyLine { get; }

	/// <summary>The fingerprint as OpenSSH shows it: <c>SHA256:</c> and the unpadded base64 of the SHA-256 digest of the public key.</summary>
	public string FingerprintSha256 { get; }

	internal ReadOnlySpan<byte> PublicBlob
		=> _publicBlob;

	internal ReadOnlySpan<byte> PrivateFields
		=> _privateFields ?? throw new ObjectDisposedException(nameof(GeneratedSshKey));

	/// <summary>
	/// The private key in the OpenSSH format (<c>-----BEGIN OPENSSH PRIVATE KEY-----</c>), as UTF-8 text with Unix line breaks, ready to be written to a file. With a passphrase the
	/// key is encrypted with AES-256 in counter mode under a key that <c>bcrypt_pbkdf</c> derives from it, as <c>ssh-keygen</c> does; without one it is not encrypted at all.
	/// </summary>
	/// <param name="passphrase"><see langword="null"/> or empty for a key that is not encrypted; otherwise at least <see cref="MinimumPassphraseLength"/> characters.</param>
	/// <param name="kdfRounds">The rounds of the key derivation function, from 1 to <see cref="MaxKdfRounds"/>; only used with a passphrase.</param>
	/// <returns>The bytes of the file. They are the private key: the caller should overwrite them (<see cref="CryptographicOperations.ZeroMemory"/>) when they are written.</returns>
	/// <exception cref="ArgumentException">The passphrase is shorter than <see cref="MinimumPassphraseLength"/>.</exception>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="kdfRounds"/> is outside its range.</exception>
	/// <exception cref="ObjectDisposedException">The key was disposed.</exception>
	public byte[] ExportPrivateKey(string? passphrase = null, int kdfRounds = DefaultKdfRounds)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(kdfRounds, 1);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(kdfRounds, MaxKdfRounds);

		if (!string.IsNullOrEmpty(passphrase) && passphrase.Length < MinimumPassphraseLength)
			throw new ArgumentException($"A passphrase must have at least {MinimumPassphraseLength} characters.", nameof(passphrase));

		return OpenSshPrivateKeyWriter.Write(this, passphrase, kdfRounds);
	}

	public void Dispose()
	{
		byte[]? fields = Interlocked.Exchange(ref _privateFields, null);

		if (fields is not null)
			CryptographicOperations.ZeroMemory(fields);
	}
}
