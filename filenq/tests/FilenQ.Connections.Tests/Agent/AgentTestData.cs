// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.Agent;
using FilenQ.Connections.Keys;

namespace FilenQ.Connections.Tests.Agent;

/// <summary>Well-formed key blobs and agent answers, built by hand with the wire writer, for the tests of the agent protocol. The keys are synthetic; no private key belongs to them.</summary>
internal static class AgentTestData
{
	public static byte[] Ed25519Blob(byte seed = 1, int keyLength = 32)
		=> new SshWireWriter().WriteString("ssh-ed25519").WriteString(Pattern(keyLength, seed)).ToArray();

	public static byte[] EcdsaBlob(string curve = "nistp256", byte seed = 1)
	{
		int coordinateBytes = curve switch { "nistp256" => 32, "nistp384" => 48, "nistp521" => 66, _ => throw new ArgumentOutOfRangeException(nameof(curve), curve, null) };
		byte[] point = Pattern(1 + (2 * coordinateBytes), seed);
		point[0] = 0x04;

		return new SshWireWriter().WriteString("ecdsa-sha2-" + curve).WriteString(curve).WriteString(point).ToArray();
	}

	public static byte[] RsaBlob(int bits = 2048, byte seed = 1)
	{
		byte[] modulus = Pattern(bits / 8, seed);
		modulus[0] |= 0x80;

		return new SshWireWriter().WriteString("ssh-rsa").WriteMpint([0x01, 0x00, 0x01]).WriteMpint(modulus).ToArray();
	}

	public static byte[] SecurityKeyBlob(byte seed = 1)
		=> new SshWireWriter().WriteString("sk-ssh-ed25519@openssh.com").WriteString(Pattern(32, seed)).WriteString("ssh:").ToArray();

	/// <summary>The blob of a certificate: the agent lists these beside plain keys, and they are not keys this library offers.</summary>
	public static byte[] CertificateBlob(byte seed = 1)
		=> new SshWireWriter().WriteString("ssh-ed25519-cert-v01@openssh.com").WriteString(Pattern(32, seed)).WriteString(Pattern(32, seed)).ToArray();

	public static SshPublicKey Key(byte[] blob, string comment = "")
	{
		Assert.IsTrue(SshPublicKey.TryFromBlob(blob, System.Text.Encoding.UTF8.GetBytes(comment), out SshPublicKey? key), "the test blob is a key");

		return key;
	}

	/// <summary>The answer of an agent that lists these entries; <paramref name="count"/> is what the answer says when it is not the number of entries.</summary>
	// The types of the answers are the numbers of the protocol (draft-miller-ssh-agent), written out here: a test that took them from the constants of the code would follow a change of them.
	public static byte[] IdentitiesAnswer(IEnumerable<(byte[] Blob, string Comment)> entries, uint? count = null, byte type = 12)
	{
		(byte[] Blob, string Comment)[] list = [.. entries];
		SshWireWriter writer = new();
		writer.WriteByte(type).WriteUInt32(count ?? (uint)list.Length);

		foreach ((byte[] blob, string comment) in list)
			writer.WriteString(blob).WriteString(comment);

		return writer.ToArray();
	}

	public static byte[] SignAnswer(string algorithm, byte[] signature, byte type = 14)
	{
		byte[] inner = new SshWireWriter().WriteString(algorithm).WriteString(signature).ToArray();

		return new SshWireWriter().WriteByte(type).WriteString(inner).ToArray();
	}

	public static byte[] Pattern(int length, byte seed)
	{
		byte[] bytes = new byte[length];

		for (int i = 0; i < length; i++)
			bytes[i] = unchecked((byte)(seed + (i * 7) + 1));

		return bytes;
	}
}
