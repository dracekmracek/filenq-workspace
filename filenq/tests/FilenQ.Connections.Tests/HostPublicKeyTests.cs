// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers.Binary;
using System.Security.Cryptography;
using FilenQ.Connections.HostKeys;

namespace FilenQ.Connections.Tests;

[TestClass]
public sealed class HostPublicKeyTests
{
	[TestMethod]
	public void Key_type_is_read_from_the_blob()
	{
		Assert.AreEqual("ssh-ed25519", TestKeys.Key(keyType: "ssh-ed25519").KeyType);
		Assert.AreEqual("ssh-rsa", TestKeys.Key(keyType: "ssh-rsa").KeyType);
		Assert.AreEqual("ecdsa-sha2-nistp256", TestKeys.Key(keyType: "ecdsa-sha2-nistp256").KeyType);
	}

	[TestMethod]
	public void Fingerprint_uses_openssh_format()
	{
		HostPublicKey key = TestKeys.Key(7);

		Assert.StartsWith("SHA256:", key.FingerprintSha256, StringComparison.Ordinal);
		Assert.DoesNotContain('=', key.FingerprintSha256);
		Assert.AreEqual("SHA256:".Length + 43, key.FingerprintSha256.Length);
		Assert.IsTrue(HostKeyPolicy.IsValidFingerprint(key.FingerprintSha256));

		string expected = "SHA256:" + Convert.ToBase64String(SHA256.HashData(key.AsSpan())).TrimEnd('=');
		Assert.AreEqual(expected, key.FingerprintSha256);
	}

	[TestMethod]
	public void Equality_is_by_exact_key_bytes()
	{
		Assert.AreEqual(TestKeys.Key(1), TestKeys.Key(1));
		Assert.AreEqual(TestKeys.Key(1).GetHashCode(), TestKeys.Key(1).GetHashCode());
		Assert.AreNotEqual(TestKeys.Key(1), TestKeys.Key(2));
		Assert.AreNotEqual(TestKeys.Key(1, "ssh-ed25519"), TestKeys.Key(1, "ssh-rsa"));
	}

	[TestMethod]
	public void Blob_is_copied_so_later_changes_to_the_source_do_not_alter_the_key()
	{
		byte[] source = TestKeys.Blob();
		HostPublicKey key = new(source);
		string before = key.FingerprintSha256;

		source[^1] ^= 0xFF;

		Assert.AreEqual(before, key.FingerprintSha256);
		Assert.AreEqual(new HostPublicKey(TestKeys.Blob()), key);
	}

	[TestMethod]
	public void Malformed_blobs_are_rejected()
	{
		byte[] oversizedName = new byte[8];
		BinaryPrimitives.WriteUInt32BigEndian(oversizedName, 4096);

		byte[] zeroLengthName = new byte[8];

		byte[] controlCharacter = TestKeys.Blob("ssh-ed25519");
		controlCharacter[4] = 0x07;

		byte[] spaceInName = TestKeys.Blob("ssh ed25519");

		byte[] truncated = TestKeys.Blob()[..6];

		foreach (byte[] blob in new[] { [], [1, 2], truncated, oversizedName, zeroLengthName, controlCharacter, spaceInName })
			Assert.Throws<ArgumentException>(() => new HostPublicKey(blob));

		Assert.Throws<ArgumentException>(() => new HostPublicKey(new byte[16 * 1024 + 1]));
	}

	[TestMethod]
	public void Open_ssh_public_key_line_round_trips()
	{
		HostPublicKey original = TestKeys.Key(9);

		HostPublicKey parsed = HostPublicKey.ParseOpenSshPublicKey(TestKeys.OpenSshLine(original, "user@example"));

		Assert.AreEqual(original, parsed);
		Assert.AreEqual(original.FingerprintSha256, parsed.FingerprintSha256);
	}

	[TestMethod]
	public void Open_ssh_public_key_line_with_wrong_declared_type_is_rejected()
	{
		HostPublicKey key = TestKeys.Key(3, "ssh-ed25519");
		string tampered = $"ssh-rsa {Convert.ToBase64String(key.AsSpan())}";

		Assert.Throws<FormatException>(() => HostPublicKey.ParseOpenSshPublicKey(tampered));
	}

	[TestMethod]
	public void Invalid_open_ssh_public_key_lines_are_rejected()
	{
		foreach (string line in new[] { "", "ssh-ed25519", "ssh-ed25519 !!!notbase64!!!", "ssh-ed25519 AAAA" })
			Assert.Throws<FormatException>(() => HostPublicKey.ParseOpenSshPublicKey(line));
	}
}
