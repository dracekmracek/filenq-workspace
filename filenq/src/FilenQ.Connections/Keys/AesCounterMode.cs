// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Security.Cryptography;

namespace FilenQ.Connections.Keys;

/// <summary>
/// AES in counter mode (<c>aes256-ctr</c> of the SSH cipher names): the keystream is the encryption of a 128-bit big-endian counter that starts at the initialization vector,
/// XORed over the data, so one call encrypts and decrypts. .NET has no counter mode of its own; this one uses the platform's AES for each block of the keystream.
/// </summary>
internal static class AesCounterMode
{
	private const int BlockLength = 16;

	/// <param name="key">The AES key: 16, 24 or 32 bytes.</param>
	/// <param name="counter">The initial value of the counter, which is the initialization vector: 16 bytes.</param>
	/// <param name="data">What to encrypt or decrypt, in place.</param>
	public static void Transform(ReadOnlySpan<byte> key, ReadOnlySpan<byte> counter, Span<byte> data)
	{
		if (counter.Length != BlockLength)
			throw new ArgumentException("The counter must have 16 bytes.", nameof(counter));

		using Aes aes = Aes.Create();
		aes.Key = key.ToArray();

		Span<byte> current = stackalloc byte[BlockLength];
		Span<byte> keystream = stackalloc byte[BlockLength];
		counter.CopyTo(current);

		try
		{
			for (int offset = 0; offset < data.Length; offset += BlockLength)
			{
				aes.EncryptEcb(current, keystream, PaddingMode.None);

				int count = Math.Min(BlockLength, data.Length - offset);

				for (int i = 0; i < count; i++)
					data[offset + i] ^= keystream[i];

				Increment(current);
			}
		}
		finally
		{
			CryptographicOperations.ZeroMemory(keystream);
		}
	}

	private static void Increment(Span<byte> counter)
	{
		for (int i = counter.Length - 1; i >= 0; i--)
		{
			if (++counter[i] != 0)
				return;
		}
	}
}
