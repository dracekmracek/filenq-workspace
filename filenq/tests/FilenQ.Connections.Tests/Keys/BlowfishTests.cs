// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers.Binary;
using System.Numerics;
using FilenQ.Connections.Keys;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Parameters;

namespace FilenQ.Connections.Tests.Keys;

/// <summary>
/// The tables of Blowfish are the digits of pi, so they are checked against pi computed here from nothing; the cipher is checked against the published vectors of Eric Young
/// and against the Blowfish of BouncyCastle for keys of every length it accepts. What <c>bcrypt_pbkdf</c> adds to it is checked by <see cref="BcryptPbkdfTests"/>.
/// </summary>
[TestClass]
public sealed class BlowfishTests
{
	[TestMethod]
	public void The_tables_have_the_sizes_of_the_cipher_and_start_and_end_with_the_known_words()
	{
		Assert.HasCount(18, BlowfishTables.P);
		Assert.HasCount(1024, BlowfishTables.S);

		// The first words of pi after the point: 3.243F6A88 85A308D3, then the first S-box starting 0xD1310BA6; the last word of the last S-box is 0x3AC372E6.
		Assert.AreEqual(0x243F6A88u, BlowfishTables.P[0]);
		Assert.AreEqual(0x85A308D3u, BlowfishTables.P[1]);
		Assert.AreEqual(0xD1310BA6u, BlowfishTables.S[0]);
		Assert.AreEqual(0x3AC372E6u, BlowfishTables.S[^1]);
	}

	[TestMethod]
	public void Every_word_of_the_tables_is_a_digit_of_pi_computed_here_from_scratch()
	{
		uint[] pi = FractionalWordsOfPi(BlowfishTables.P.Length + BlowfishTables.S.Length);

		CollectionAssert.AreEqual(pi[..BlowfishTables.P.Length], BlowfishTables.P, "the P array");
		CollectionAssert.AreEqual(pi[BlowfishTables.P.Length..], BlowfishTables.S, "the four S-boxes");
	}

	// Eric Young's vectors for the standard key schedule: the key, the block and the encrypted block, as hexadecimal.
	[TestMethod]
	[DataRow("0000000000000000", "0000000000000000", "4EF997456198DD78")]
	[DataRow("FFFFFFFFFFFFFFFF", "FFFFFFFFFFFFFFFF", "51866FD5B85ECB8A")]
	[DataRow("3000000000000000", "1000000000000001", "7D856F9A613063F2")]
	public void A_block_is_encrypted_as_the_published_vectors_say(string keyHex, string plainHex, string cipherHex)
	{
		// Without data, the key schedule that bcrypt uses is the key schedule of Blowfish.
		BlowfishState state = new();
		state.ExpandZeroState(Convert.FromHexString(keyHex));

		Assert.AreEqual(cipherHex, Convert.ToHexString(Encrypt(state, Convert.FromHexString(plainHex))));
	}

	[TestMethod]
	public void Blocks_are_encrypted_as_BouncyCastle_does_for_keys_of_every_length()
	{
		Random random = new(20261121);

		for (int length = 4; length <= 56; length++)
		{
			byte[] key = new byte[length];
			byte[] block = new byte[8];
			random.NextBytes(key);
			random.NextBytes(block);

			BlowfishState state = new();
			state.ExpandZeroState(key);

			BlowfishEngine reference = new();
			reference.Init(forEncryption: true, new KeyParameter(key));
			byte[] expected = new byte[8];
			reference.ProcessBlock(block, 0, expected, 0);

			CollectionAssert.AreEqual(expected, Encrypt(state, block), $"a key of {length} bytes");
		}
	}

	[TestMethod]
	public void Several_blocks_are_encrypted_one_after_the_other_each_on_its_own()
	{
		byte[] key = [1, 2, 3, 4, 5, 6, 7, 8];
		byte[] plain = new byte[32];
		new Random(7).NextBytes(plain);

		BlowfishState state = new();
		state.ExpandZeroState(key);
		uint[] words = new uint[8];

		for (int i = 0; i < words.Length; i++)
			words[i] = BinaryPrimitives.ReadUInt32BigEndian(plain.AsSpan(i * 4));

		state.EncryptBlocks(words);

		BlowfishEngine reference = new();
		reference.Init(forEncryption: true, new KeyParameter(key));

		for (int block = 0; block < 4; block++)
		{
			byte[] expected = new byte[8];
			reference.ProcessBlock(plain, block * 8, expected, 0);

			Assert.AreEqual(BinaryPrimitives.ReadUInt32BigEndian(expected), words[block * 2], $"left half of block {block}");
			Assert.AreEqual(BinaryPrimitives.ReadUInt32BigEndian(expected.AsSpan(4)), words[(block * 2) + 1], $"right half of block {block}");
		}
	}

	[TestMethod]
	public void A_word_without_a_partner_at_the_end_is_left_alone()
	{
		BlowfishState state = new();
		state.ExpandZeroState([1, 2, 3, 4]);
		uint[] words = [11, 22, 33];

		state.EncryptBlocks(words);

		Assert.AreEqual(33u, words[2], "only whole blocks are encrypted");
		Assert.AreNotEqual(11u, words[0]);
		Assert.AreNotEqual(22u, words[1]);

		state.EncryptBlocks([]);
		state.EncryptBlocks(new uint[1]);
	}

	[TestMethod]
	public void A_stream_of_bytes_is_read_as_big_endian_words_and_wraps_around_at_its_end()
	{
		byte[] data = [0x01, 0x02, 0x03, 0x04, 0x05, 0x06];
		int position = 0;

		Assert.AreEqual(0x01020304u, BlowfishState.StreamToWord(data, ref position));
		Assert.AreEqual(4, position);

		// Two bytes are left; the word is completed from the beginning.
		Assert.AreEqual(0x05060102u, BlowfishState.StreamToWord(data, ref position));
		Assert.AreEqual(2, position);

		Assert.AreEqual(0x03040506u, BlowfishState.StreamToWord(data, ref position));
		Assert.AreEqual(6, position);

		// Exactly at the end: the next word starts again at the first byte.
		Assert.AreEqual(0x01020304u, BlowfishState.StreamToWord(data, ref position));
		Assert.AreEqual(4, position);
	}

	[TestMethod]
	public void A_cleared_state_is_all_zeros_and_only_swaps_the_halves_of_a_block()
	{
		byte[] block = [1, 2, 3, 4, 5, 6, 7, 8];
		BlowfishState state = new();
		state.ExpandZeroState([9, 9, 9, 9]);
		byte[] before = Encrypt(state, block);

		state.Clear();

		// With every table zero no round changes anything, and the last step of the cipher exchanges the two halves.
		CollectionAssert.AreEqual(new byte[] { 5, 6, 7, 8, 1, 2, 3, 4 }, Encrypt(state, block));
		CollectionAssert.AreNotEqual(before, Encrypt(state, block));
	}

	private static byte[] Encrypt(BlowfishState state, byte[] block)
	{
		Span<uint> words =
		[
			BinaryPrimitives.ReadUInt32BigEndian(block.AsSpan(0, 4)),
			BinaryPrimitives.ReadUInt32BigEndian(block.AsSpan(4, 4)),
		];
		state.EncryptBlocks(words);

		byte[] result = new byte[8];
		BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(0, 4), words[0]);
		BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(4, 4), words[1]);

		return result;
	}

	/// <summary>The first <paramref name="words"/> words of the binary fraction of pi, by Machin's formula in fixed point arithmetic on big integers.</summary>
	private static uint[] FractionalWordsOfPi(int words)
	{
		// 64 guard bits absorb the rounding of the thousands of divisions of the two series.
		const int GuardBits = 64;
		int bits = (words * 32) + GuardBits;
		BigInteger one = BigInteger.One << bits;

		BigInteger pi = (16 * ArctanOfInverse(5, one)) - (4 * ArctanOfInverse(239, one));
		BigInteger fraction = (pi - (3 * one)) >> GuardBits;
		uint[] result = new uint[words];

		for (int i = 0; i < words; i++)
			result[i] = (uint)((fraction >> ((words - 1 - i) * 32)) & uint.MaxValue);

		return result;
	}

	/// <summary>arctan(1/x) = 1/x - 1/(3x^3) + 1/(5x^5) - ..., in units of <paramref name="one"/>.</summary>
	private static BigInteger ArctanOfInverse(int x, BigInteger one)
	{
		BigInteger square = x * x;
		BigInteger power = one / x;
		BigInteger sum = power;

		for (int n = 3; !power.IsZero; n += 2)
		{
			power /= square;
			BigInteger term = power / n;
			sum += ((n / 2) % 2 == 1) ? -term : term;
		}

		return sum;
	}
}
