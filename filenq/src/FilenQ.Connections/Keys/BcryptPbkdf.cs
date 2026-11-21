// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers.Binary;
using System.Security.Cryptography;

namespace FilenQ.Connections.Keys;

/// <summary>
/// The password-based key derivation function of OpenBSD (<c>bcrypt_pbkdf</c>) that OpenSSH uses to turn the passphrase of a private key into the key and the
/// initialization vector of its cipher. It is not the bcrypt password hash: it runs the Blowfish key schedule of that hash over the SHA-512 digests of the password
/// and of the salt, and spreads the output over the key non-linearly.
/// </summary>
/// <remarks>
/// Written from the algorithm of <c>bcrypt_pbkdf.c</c> of OpenBSD. Its only use is to write a private key file that <c>ssh-keygen</c>, SSH.NET and every other reader of
/// the OpenSSH format open with the same passphrase; the tests check it against the vectors of an independent implementation and against those readers.
/// </remarks>
internal static class BcryptPbkdf
{
	private const int HashSize = 32;
	private const int MaxSaltLength = 1 << 20;
	private const int Words = HashSize / sizeof(uint);
	private const int ExpansionRounds = 64;

	/// <summary>
	/// The most key material that one call makes. OpenBSD allows twice as much (every output block of 32 bytes gives one byte to up to 32 positions), but 512 bytes is the end of the
	/// range that the independent implementation of the tests reaches, and OpenSSH needs 48; nothing beyond what has been compared is offered.
	/// </summary>
	internal const int MaxKeyLength = 512;

	/// <param name="password">The password; it must not be empty.</param>
	/// <param name="salt">The salt; it must not be empty.</param>
	/// <param name="keyLength">How many bytes of key material to make, from 1 to <see cref="MaxKeyLength"/>.</param>
	/// <param name="rounds">The number of rounds, at least 1 (OpenSSH uses 16 for a key file by default).</param>
	/// <exception cref="ArgumentException">An argument is outside what the function defines.</exception>
	public static byte[] Derive(ReadOnlySpan<byte> password, ReadOnlySpan<byte> salt, int keyLength, int rounds)
	{
		if (password.IsEmpty)
			throw new ArgumentException("The password must not be empty.", nameof(password));

		if (salt.IsEmpty || salt.Length > MaxSaltLength)
			throw new ArgumentException("The salt must be between 1 byte and 1 MiB.", nameof(salt));

		ArgumentOutOfRangeException.ThrowIfLessThan(keyLength, 1);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(keyLength, MaxKeyLength);
		ArgumentOutOfRangeException.ThrowIfLessThan(rounds, 1);

		byte[] key = new byte[keyLength];
		byte[] sha2Password = SHA512.HashData(password);
		byte[] countSalt = new byte[salt.Length + sizeof(uint)];
		salt.CopyTo(countSalt);

		Span<byte> sha2Salt = stackalloc byte[SHA512.HashSizeInBytes];
		Span<byte> output = stackalloc byte[HashSize];
		Span<byte> block = stackalloc byte[HashSize];

		int stride = (keyLength + HashSize - 1) / HashSize;
		int amount = (keyLength + stride - 1) / stride;
		int remaining = keyLength;

		try
		{
			for (uint count = 1; remaining > 0; count++)
			{
				BinaryPrimitives.WriteUInt32BigEndian(countSalt.AsSpan(salt.Length), count);

				// The first round has the salt and the counter as input, every later one the output of the one before.
				SHA512.HashData(countSalt, sha2Salt);
				Hash(sha2Password, sha2Salt, block);
				block.CopyTo(output);

				for (int round = 1; round < rounds; round++)
				{
					SHA512.HashData(block, sha2Salt);
					Hash(sha2Password, sha2Salt, block);

					for (int i = 0; i < HashSize; i++)
						output[i] ^= block[i];
				}

				// The deviation from PBKDF2: the output of one block is spread over the key, one byte every stride.
				amount = Math.Min(amount, remaining);
				int written = 0;

				for (; written < amount; written++)
				{
					int destination = (written * stride) + (int)(count - 1);

					if (destination >= keyLength)
						break;

					key[destination] = output[written];
				}

				remaining -= written;
			}

			return key;
		}
		finally
		{
			CryptographicOperations.ZeroMemory(sha2Password);
			CryptographicOperations.ZeroMemory(countSalt);
			CryptographicOperations.ZeroMemory(sha2Salt);
			CryptographicOperations.ZeroMemory(output);
			CryptographicOperations.ZeroMemory(block);
		}
	}

	private static void Hash(ReadOnlySpan<byte> sha2Password, ReadOnlySpan<byte> sha2Salt, Span<byte> output)
	{
		BlowfishState state = new();
		Span<uint> words = stackalloc uint[Words];

		try
		{
			state.ExpandState(sha2Salt, sha2Password);

			for (int i = 0; i < ExpansionRounds; i++)
			{
				state.ExpandZeroState(sha2Salt);
				state.ExpandZeroState(sha2Password);
			}

			ReadOnlySpan<byte> magic = "OxychromaticBlowfishSwatDynamite"u8;
			int position = 0;

			for (int i = 0; i < Words; i++)
				words[i] = BlowfishState.StreamToWord(magic, ref position);

			for (int i = 0; i < ExpansionRounds; i++)
				state.EncryptBlocks(words);

			for (int i = 0; i < Words; i++)
				BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(i * sizeof(uint)), words[i]);
		}
		finally
		{
			// The tables are a function of the password; they do not stay behind.
			state.Clear();
			words.Clear();
		}
	}
}
