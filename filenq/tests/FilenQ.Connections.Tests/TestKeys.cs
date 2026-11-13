// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers.Binary;
using System.Text;
using FilenQ.Connections.HostKeys;

namespace FilenQ.Connections.Tests;

/// <summary>Synthetic, well-formed SSH public key blobs for pure logic tests. They are not keys of any real server.</summary>
internal static class TestKeys
{
	public static byte[] Blob(string keyType = "ssh-ed25519", int payloadLength = 32, byte seed = 1)
	{
		byte[] type = Encoding.ASCII.GetBytes(keyType);
		byte[] blob = new byte[4 + type.Length + 4 + payloadLength];

		BinaryPrimitives.WriteUInt32BigEndian(blob, (uint)type.Length);
		type.CopyTo(blob, 4);
		BinaryPrimitives.WriteUInt32BigEndian(blob.AsSpan(4 + type.Length), (uint)payloadLength);

		for (int i = 0; i < payloadLength; i++)
			blob[4 + type.Length + 4 + i] = unchecked((byte)(seed + i));

		return blob;
	}

	public static HostPublicKey Key(byte seed = 1, string keyType = "ssh-ed25519")
		=> new(Blob(keyType, 32, seed));

	public static string OpenSshLine(HostPublicKey key, string comment = "test")
		=> $"{key.KeyType} {Convert.ToBase64String(key.AsSpan())} {comment}";
}
