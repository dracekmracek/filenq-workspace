// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using FilenQ.Connections.Keys;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;

namespace FilenQ.Connections.Tests.Keys;

public enum PuttyKeyVersion
{
	Version2 = 2,
	Version3 = 3,
}

/// <summary>The variant of Argon2 that a version 3 file names in its <c>Key-Derivation</c> line.</summary>
public enum PuttyArgon2Type
{
	Argon2id,
	Argon2i,
	Argon2d,
}

/// <summary>The key derivation of a version 3 file. The default is Argon2id, 8 MiB, 13 passes and one lane, which is what the author remembers PuTTYgen to write; that was not checked against a file that PuTTYgen made.</summary>
internal readonly record struct PuttyArgon2Settings(int MemoryKibibytes, int Passes, int Parallelism, PuttyArgon2Type Type = PuttyArgon2Type.Argon2id)
{
	public static PuttyArgon2Settings Default { get; } = new(8192, 13, 1);
}

/// <summary>
/// Writes a PuTTY private key file (<c>.ppk</c>), for tests only, from the format that PuTTY documents (appendix C of its manual, "The PuTTY private key file format") and nothing else:
/// the public blob in the SSH wire format, the private blob of each key type, the padding to the block of the cipher, the key derivation (SHA-1 of the passphrase in version 2, Argon2id in
/// version 3) and the MAC over the key type, the encryption, the comment and both blobs. PuTTY's own tools are not available off Windows, so the files are not made by them. Their reader here is
/// SSH.NET and, through it, a real OpenSSH server; that two implementations written apart agree is the evidence that the file is as the format says.
/// </summary>
#pragma warning disable CA5350 // The format of a version 2 file is SHA-1 and HMAC-SHA1 (and PuTTY pads with SHA-1); the writer reproduces the format for tests and protects nothing with it.
internal static class PuttyKeyFileWriter
{
	private const int CipherBlockLength = 16;
	private const int Argon2OutputLength = 80;

	/// <param name="key">The key to write; it is not changed.</param>
	/// <param name="version">The version of the format.</param>
	/// <param name="passphrase"><see langword="null"/> or empty for a file that is not encrypted.</param>
	/// <param name="comment">The comment, one line of text.</param>
	/// <param name="argon2">The cost of the key derivation of a version 3 file with a passphrase; <see cref="PuttyArgon2Settings.Default"/> when not given.</param>
	/// <param name="salt">The 16 bytes of salt of a version 3 file with a passphrase; random when not given.</param>
	/// <returns>The bytes of the file: UTF-8, Unix line breaks, and a line break after the last line.</returns>
	public static byte[] Write(GeneratedSshKey key, PuttyKeyVersion version, string? passphrase, string comment, PuttyArgon2Settings? argon2 = null, byte[]? salt = null)
	{
		ArgumentNullException.ThrowIfNull(key);
		ArgumentNullException.ThrowIfNull(comment);
		Assert.DoesNotContain("\n", comment, "the comment is one line");

		bool encrypted = !string.IsNullOrEmpty(passphrase);
		string algorithm = key.KeyType;
		string encryption = encrypted ? "aes256-cbc" : "none";
		byte[] passphraseBytes = Encoding.UTF8.GetBytes(passphrase ?? string.Empty);
		byte[] publicBlob = key.PublicBlob.ToArray();
		byte[] privateBlob = PrivateBlob(key);
		byte[] cipherKey = [];
		byte[] cipherIv = [];
		byte[] macKey;
		PuttyArgon2Settings settings = argon2 ?? PuttyArgon2Settings.Default;
		byte[] saltBytes = salt ?? RandomNumberGenerator.GetBytes(16);

		if (encrypted)
			privateBlob = PadToBlock(privateBlob);

		if (version is PuttyKeyVersion.Version2)
		{
			if (encrypted)
			{
				cipherKey = Concatenate(SHA1.HashData(Concatenate([0, 0, 0, 0], passphraseBytes)), SHA1.HashData(Concatenate([0, 0, 0, 1], passphraseBytes)))[..32];
				cipherIv = new byte[CipherBlockLength];
			}

			macKey = SHA1.HashData(Concatenate("putty-private-key-file-mac-key"u8.ToArray(), passphraseBytes));
		}
		else if (encrypted)
		{
			byte[] derived = Argon2(passphraseBytes, saltBytes, settings, Argon2OutputLength);
			cipherKey = derived[..32];
			cipherIv = derived[32..48];
			macKey = derived[48..];
		}
		else
		{
			macKey = [];
		}

		byte[] macInput = Concatenate(WireString(Encoding.UTF8.GetBytes(algorithm)), WireString(Encoding.UTF8.GetBytes(encryption)), WireString(Encoding.UTF8.GetBytes(comment)), WireString(publicBlob), WireString(privateBlob));
		byte[] mac = version is PuttyKeyVersion.Version2 ? HMACSHA1.HashData(macKey, macInput) : HMACSHA256.HashData(macKey, macInput);
		byte[] storedPrivate;

		if (encrypted)
		{
			using Aes aes = Aes.Create();
			aes.Key = cipherKey;
			storedPrivate = aes.EncryptCbc(privateBlob, cipherIv, PaddingMode.None);
		}
		else
		{
			storedPrivate = privateBlob;
		}

		StringBuilder text = new();
		text.Append($"PuTTY-User-Key-File-{(int)version}: {algorithm}\n");
		text.Append($"Encryption: {encryption}\n");
		text.Append($"Comment: {comment}\n");
		AppendLines(text, "Public-Lines", publicBlob);

		if (version is PuttyKeyVersion.Version3 && encrypted)
		{
			text.Append($"Key-Derivation: {settings.Type}\n");
			text.Append($"Argon2-Memory: {settings.MemoryKibibytes}\n");
			text.Append($"Argon2-Passes: {settings.Passes}\n");
			text.Append($"Argon2-Parallelism: {settings.Parallelism}\n");
			text.Append($"Argon2-Salt: {Convert.ToHexStringLower(saltBytes)}\n");
		}

		AppendLines(text, "Private-Lines", storedPrivate);
		text.Append($"Private-MAC: {Convert.ToHexStringLower(mac)}\n");

		return Encoding.UTF8.GetBytes(text.ToString());
	}

	/// <summary>Argon2, version 1.3, as the key derivation of a version 3 file wants it. The reference implementation gives the same bytes (checked in the tests).</summary>
	internal static byte[] Argon2(byte[] password, byte[] salt, PuttyArgon2Settings settings, int length)
	{
		int type = settings.Type switch
		{
			PuttyArgon2Type.Argon2id => Argon2Parameters.Argon2id,
			PuttyArgon2Type.Argon2i => Argon2Parameters.Argon2i,
			PuttyArgon2Type.Argon2d => Argon2Parameters.Argon2d,
			_ => throw new ArgumentOutOfRangeException(nameof(settings), settings.Type, "A variant of Argon2 that the writer does not know."),
		};

		Argon2Parameters parameters = new Argon2Parameters.Builder(type)
			.WithVersion(Argon2Parameters.Version13)
			.WithIterations(settings.Passes)
			.WithMemoryAsKB(settings.MemoryKibibytes)
			.WithParallelism(settings.Parallelism)
			.WithSalt(salt)
			.Build();

		Argon2BytesGenerator generator = new();
		generator.Init(parameters);
		byte[] output = new byte[length];
		generator.GenerateBytes(password, output);

		return output;
	}

	/// <summary>The private blob of the format: what the key type keeps secret, in the order and form that PuTTY writes it.</summary>
	private static byte[] PrivateBlob(GeneratedSshKey key)
	{
		byte[] exported = key.ExportPrivateKey();
		byte[] section = OpenSshKeyContainer.Parse(exported).PrivateSection;
		byte[] blob = [];

		try
		{
			OpenSshKeyContainer.ReadSection(section, 8, key.KeyType, key.Comment, reader =>
			{
				switch (key.Kind)
				{
					case SshKeyKind.Ed25519:
						reader.ReadString();
						blob = WireString(reader.ReadString()[..32]);
						break;

					case SshKeyKind.Rsa3072:
					case SshKeyKind.Rsa4096:
						reader.ReadMpint();
						reader.ReadMpint();
						BigInteger d = reader.ReadMpint();
						BigInteger iqmp = reader.ReadMpint();
						BigInteger p = reader.ReadMpint();
						BigInteger q = reader.ReadMpint();
						blob = Concatenate(Mpint(d), Mpint(p), Mpint(q), Mpint(iqmp));
						break;

					case SshKeyKind.EcdsaP256:
					case SshKeyKind.EcdsaP384:
					case SshKeyKind.EcdsaP521:
						reader.ReadText();
						reader.ReadString();
						blob = Mpint(reader.ReadMpint());
						break;

					default:
						throw new ArgumentOutOfRangeException(nameof(key), key.Kind, "A kind of key that the writer does not know.");
				}
			});
		}
		finally
		{
			CryptographicOperations.ZeroMemory(exported);
		}

		Assert.IsGreaterThan(0, blob.Length);

		return blob;
	}

	/// <summary>Pads to a whole number of cipher blocks with bytes taken from SHA-1 of the blob, as PuTTY does; a reader must ignore what follows the key.</summary>
	private static byte[] PadToBlock(byte[] blob)
	{
		int padding = (CipherBlockLength - (blob.Length % CipherBlockLength)) % CipherBlockLength;

		return padding is 0 ? blob : Concatenate(blob, SHA1.HashData(blob)[..padding]);
	}

	private static void AppendLines(StringBuilder text, string name, byte[] blob)
	{
		string base64 = Convert.ToBase64String(blob);
		int lines = (base64.Length + 63) / 64;
		text.Append($"{name}: {lines}\n");

		for (int offset = 0; offset < base64.Length; offset += 64)
			text.Append(base64.AsSpan(offset, Math.Min(64, base64.Length - offset))).Append('\n');
	}

	private static byte[] WireString(byte[] value)
	{
		byte[] result = new byte[4 + value.Length];
		BinaryPrimitives.WriteUInt32BigEndian(result, (uint)value.Length);
		value.CopyTo(result, 4);

		return result;
	}

	private static byte[] Mpint(BigInteger value)
	{
		Assert.IsFalse(value.Sign < 0, "a negative number is not a part of any key");

		if (value.IsZero)
			return WireString([]);

		byte[] bytes = value.ToByteArray(isUnsigned: true, isBigEndian: true);

		return WireString((bytes[0] & 0x80) is 0 ? bytes : Concatenate([0], bytes));
	}

	private static byte[] Concatenate(params byte[][] parts)
		=> [.. parts.SelectMany(static part => part)];
}
#pragma warning restore CA5350
