// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers;
using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace FilenQ.Connections.Keys;

/// <summary>
/// Writes a private key in the file format of OpenSSH (<c>openssh-key-v1</c>, the one <c>ssh-keygen</c> writes since OpenSSH 6.5 and writes for every key since 7.8): a container
/// with the public key in the clear and the private part either as it is (cipher <c>none</c>) or encrypted with AES-256 in counter mode under a key and an initialization vector
/// that <see cref="BcryptPbkdf"/> derives from the passphrase. Every reader of the format (OpenSSH, SSH.NET, PuTTYgen, WinSCP) opens the result.
/// </summary>
internal static class OpenSshPrivateKeyWriter
{
	private const int LineLength = 70;
	private const int SaltLength = 16;
	private const int CipherKeyLength = 32;
	private const int CipherBlockLength = 16;
	private const int UnencryptedBlockLength = 8;

	private static ReadOnlySpan<byte> Magic => "openssh-key-v1\0"u8;

	private static ReadOnlySpan<byte> HeaderLine => "-----BEGIN OPENSSH PRIVATE KEY-----\n"u8;

	private static ReadOnlySpan<byte> FooterLine => "-----END OPENSSH PRIVATE KEY-----\n"u8;

	public static byte[] Write(GeneratedSshKey key, string? passphrase, int kdfRounds)
	{
		SshWireWriter container = new();

		try
		{
			container.WriteRaw(Magic);

			if (string.IsNullOrEmpty(passphrase))
				WriteUnencrypted(container, key);
			else
				WriteEncrypted(container, key, passphrase, kdfRounds);

			return Armor(container.AsSpan());
		}
		finally
		{
			container.Clear();
		}
	}

	private static void WriteUnencrypted(SshWireWriter container, GeneratedSshKey key)
	{
		SshWireWriter section = new();

		try
		{
			WritePrivateSection(section, key, UnencryptedBlockLength);

			container.WriteString("none").WriteString("none").WriteString(ReadOnlySpan<byte>.Empty).WriteUInt32(1).WriteString(key.PublicBlob).WriteString(section.AsSpan());
		}
		finally
		{
			section.Clear();
		}
	}

	private static void WriteEncrypted(SshWireWriter container, GeneratedSshKey key, string passphrase, int kdfRounds)
	{
		SshWireWriter section = new();
		byte[] salt = RandomNumberGenerator.GetBytes(SaltLength);
		byte[] passphraseBytes = Encoding.UTF8.GetBytes(passphrase);
		byte[] derived = [];
		byte[] encrypted = [];

		try
		{
			WritePrivateSection(section, key, CipherBlockLength);

			// The key for the cipher and its initialization vector come out of one derivation, one after the other.
			derived = BcryptPbkdf.Derive(passphraseBytes, salt, CipherKeyLength + CipherBlockLength, kdfRounds);
			encrypted = section.ToArray();
			AesCounterMode.Transform(derived.AsSpan(0, CipherKeyLength), derived.AsSpan(CipherKeyLength, CipherBlockLength), encrypted);

			SshWireWriter options = new(SaltLength + 16);
			options.WriteString(salt).WriteUInt32((uint)kdfRounds);

			container.WriteString("aes256-ctr").WriteString("bcrypt").WriteString(options.AsSpan()).WriteUInt32(1).WriteString(key.PublicBlob).WriteString(encrypted);
		}
		finally
		{
			section.Clear();
			CryptographicOperations.ZeroMemory(passphraseBytes);
			CryptographicOperations.ZeroMemory(derived);
			CryptographicOperations.ZeroMemory(encrypted);
		}
	}

	/// <summary>
	/// The part that is encrypted: two equal random numbers that tell a reader whether the passphrase was right, the key type, the key-specific fields, the comment and padding of
	/// 1, 2, 3 and so on up to the block size of the cipher.
	/// </summary>
	private static void WritePrivateSection(SshWireWriter section, GeneratedSshKey key, int blockLength)
	{
		uint check = BinaryPrimitives.ReadUInt32BigEndian(RandomNumberGenerator.GetBytes(sizeof(uint)));

		section.WriteUInt32(check).WriteUInt32(check).WriteString(key.KeyType).WriteRaw(key.PrivateFields).WriteString(key.Comment);

		for (byte pad = 1; section.Length % blockLength != 0; pad++)
			section.WriteByte(pad);
	}

	/// <summary>The container in base64 in lines of 70 characters between the header and the footer, as bytes: no string ever holds the key.</summary>
	private static byte[] Armor(ReadOnlySpan<byte> container)
	{
		byte[] base64 = new byte[Base64.GetMaxEncodedToUtf8Length(container.Length)];

		try
		{
			if (Base64.EncodeToUtf8(container, base64, out _, out int length) != OperationStatus.Done)
				throw new InvalidOperationException("The private key could not be encoded.");

			int lines = (length + LineLength - 1) / LineLength;
			byte[] result = new byte[HeaderLine.Length + FooterLine.Length + length + lines];
			int written = 0;

			HeaderLine.CopyTo(result);
			written += HeaderLine.Length;

			for (int offset = 0; offset < length; offset += LineLength)
			{
				int count = Math.Min(LineLength, length - offset);
				base64.AsSpan(offset, count).CopyTo(result.AsSpan(written));
				written += count;
				result[written++] = (byte)'\n';
			}

			FooterLine.CopyTo(result.AsSpan(written));

			return result;
		}
		finally
		{
			CryptographicOperations.ZeroMemory(base64);
		}
	}
}
