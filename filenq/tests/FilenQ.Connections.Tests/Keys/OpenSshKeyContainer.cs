// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using FilenQ.Connections.Keys;

namespace FilenQ.Connections.Tests.Keys;

/// <summary>Reads the data types of RFC 4251 section 5. A test reader, strict about everything: a short buffer or a number that is not in its shortest form fails the test.</summary>
internal sealed class SshWireReader(byte[] data)
{
	private int _position;

	public bool AtEnd
		=> _position == data.Length;

	public int Remaining
		=> data.Length - _position;

	public uint ReadUInt32()
	{
		Assert.IsGreaterThanOrEqualTo(4, Remaining, "a uint32 was expected");
		uint value = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(_position));
		_position += 4;

		return value;
	}

	public byte ReadByte()
	{
		Assert.IsGreaterThanOrEqualTo(1, Remaining, "a byte was expected");

		return data[_position++];
	}

	public byte[] ReadRaw(int count)
	{
		Assert.IsGreaterThanOrEqualTo(count, Remaining, "more bytes were expected");
		byte[] result = data.AsSpan(_position, count).ToArray();
		_position += count;

		return result;
	}

	public byte[] ReadString()
	{
		uint length = ReadUInt32();
		Assert.IsLessThanOrEqualTo((uint)Remaining, length, "a string is longer than what is left");

		return ReadRaw((int)length);
	}

	public string ReadText()
		=> Encoding.UTF8.GetString(ReadString());

	/// <summary>An mpint as a non-negative number: a leading zero byte is only valid in front of a set top bit, and a negative number is refused.</summary>
	public BigInteger ReadMpint()
	{
		byte[] bytes = ReadString();

		if (bytes.Length is 0)
			return BigInteger.Zero;

		Assert.AreEqual(0, bytes[0] & 0x80, "the mpint is negative");

		if (bytes[0] == 0)
		{
			Assert.IsGreaterThanOrEqualTo(2, bytes.Length, "a zero byte alone is not the shortest form of zero");
			Assert.AreNotEqual(0, bytes[1] & 0x80, "the mpint has a leading zero byte that it does not need");
		}

		return new BigInteger(bytes, isUnsigned: true, isBigEndian: true);
	}
}

/// <summary>An OpenSSH private key file taken apart by test code: the container, and the private section once it is readable.</summary>
internal sealed class OpenSshKeyContainer
{
	private const string Header = "-----BEGIN OPENSSH PRIVATE KEY-----";
	private const string Footer = "-----END OPENSSH PRIVATE KEY-----";

	public required string CipherName { get; init; }

	public required string KdfName { get; init; }

	public required byte[] KdfOptions { get; init; }

	public required byte[] PublicBlob { get; init; }

	/// <summary>The private section as stored: encrypted when <see cref="CipherName"/> is not <c>none</c>.</summary>
	public required byte[] PrivateSection { get; init; }

	/// <summary>Takes the text of a key file apart and checks the armor: header, lines of 70 characters, footer, Unix line breaks and nothing else.</summary>
	public static OpenSshKeyContainer Parse(byte[] file)
	{
		string text = Encoding.UTF8.GetString(file);

		Assert.DoesNotContain("\r", text, "the file must have Unix line breaks");
		Assert.IsTrue(text.EndsWith('\n'), "the file must end with a line break");

		string[] lines = text[..^1].Split('\n');
		Assert.IsGreaterThanOrEqualTo(3, lines.Length);
		Assert.AreEqual(Header, lines[0]);
		Assert.AreEqual(Footer, lines[^1]);

		string[] body = lines[1..^1];

		for (int i = 0; i < body.Length - 1; i++)
			Assert.AreEqual(70, body[i].Length, $"line {i + 2} must have exactly 70 characters");

		Assert.IsInRange(1, 70, body[^1].Length, "the last line has between 1 and 70 characters");

		byte[] container = Convert.FromBase64String(string.Concat(body));
		SshWireReader reader = new(container);

		CollectionAssert.AreEqual("openssh-key-v1\0"u8.ToArray(), reader.ReadRaw(15), "the magic");

		string cipher = reader.ReadText();
		string kdf = reader.ReadText();
		byte[] options = reader.ReadString();
		Assert.AreEqual(1u, reader.ReadUInt32(), "a file holds one key");
		byte[] publicBlob = reader.ReadString();
		byte[] section = reader.ReadString();
		Assert.IsTrue(reader.AtEnd, "nothing may follow the private section");

		return new OpenSshKeyContainer
		{
			CipherName = cipher,
			KdfName = kdf,
			KdfOptions = options,
			PublicBlob = publicBlob,
			PrivateSection = section,
		};
	}

	/// <summary>
	/// The private section in the clear, decrypted with <paramref name="passphrase"/> when the file is encrypted. The derivation and the cipher are the code under test, which
	/// other tests check against other implementations.
	/// </summary>
	public byte[] DecryptSection(string? passphrase)
	{
		if (CipherName == "none")
			return PrivateSection;

		Assert.AreEqual("aes256-ctr", CipherName);
		Assert.AreEqual("bcrypt", KdfName);
		Assert.IsNotNull(passphrase, "the file is encrypted");

		SshWireReader options = new(KdfOptions);
		byte[] salt = options.ReadString();
		uint rounds = options.ReadUInt32();
		Assert.IsTrue(options.AtEnd);
		Assert.AreEqual(16, salt.Length, "the salt of OpenSSH has 16 bytes");

		byte[] derived = BcryptPbkdf.Derive(Encoding.UTF8.GetBytes(passphrase), salt, 48, (int)rounds);
		byte[] section = (byte[])PrivateSection.Clone();
		AesCounterMode.Transform(derived.AsSpan(0, 32), derived.AsSpan(32, 16), section);

		return section;
	}

	/// <summary>
	/// Reads the private section and checks what the format requires of it: the block size, two equal check numbers, the key type, the comment, and padding that counts
	/// 1, 2, 3 and is shorter than a block. <paramref name="fields"/> reads and checks what lies between the key type and the comment.
	/// </summary>
	public static void ReadSection(byte[] section, int blockLength, string expectedKeyType, string expectedComment, Action<SshWireReader> fields)
	{
		Assert.AreEqual(0, section.Length % blockLength, $"the section must be a multiple of {blockLength} bytes");

		SshWireReader reader = new(section);
		uint first = reader.ReadUInt32();
		uint second = reader.ReadUInt32();
		Assert.AreEqual(first, second, "the two check numbers differ: the passphrase was wrong or the section is damaged");
		Assert.AreEqual(expectedKeyType, reader.ReadText());

		fields(reader);

		Assert.AreEqual(expectedComment, reader.ReadText());
		Assert.IsLessThan(blockLength, reader.Remaining, "the padding is shorter than a block");

		for (byte expectedPad = 1; !reader.AtEnd; expectedPad++)
			Assert.AreEqual(expectedPad, reader.ReadByte(), "the padding counts 1, 2, 3, ...");
	}
}
