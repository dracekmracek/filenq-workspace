// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Connections.Keys;

/// <summary>
/// The state of Blowfish with the two ways of mixing a key into it that the OpenBSD bcrypt functions use (<c>Blowfish_expandstate</c> with data and
/// <c>Blowfish_expand0state</c> without). It is only what <see cref="BcryptPbkdf"/> needs: there is no cipher mode, no padding and no way to decrypt, and it is
/// not a general purpose cipher.
/// </summary>
internal sealed class BlowfishState
{
	private const int Rounds = 16;
	private const int BoxSize = 256;

	private readonly uint[] _p = new uint[Rounds + 2];
	private readonly uint[] _s = new uint[4 * BoxSize];

	public BlowfishState()
	{
		BlowfishTables.P.CopyTo(_p, 0);
		BlowfishTables.S.CopyTo(_s, 0);
	}

	/// <summary>The next four bytes of <paramref name="data"/> as a big-endian word, wrapping around at the end; <paramref name="position"/> moves on.</summary>
	public static uint StreamToWord(ReadOnlySpan<byte> data, ref int position)
	{
		uint word = 0;

		for (int i = 0; i < 4; i++)
		{
			if (position >= data.Length)
				position = 0;

			word = (word << 8) | data[position++];
		}

		return word;
	}

	/// <summary>Mixes <paramref name="key"/> into the P array, then <paramref name="data"/> and the state into all tables (<c>Blowfish_expandstate</c>).</summary>
	public void ExpandState(ReadOnlySpan<byte> data, ReadOnlySpan<byte> key)
	{
		int position = 0;

		for (int i = 0; i < _p.Length; i++)
			_p[i] ^= StreamToWord(key, ref position);

		position = 0;
		uint left = 0;
		uint right = 0;

		for (int i = 0; i < _p.Length; i += 2)
		{
			left ^= StreamToWord(data, ref position);
			right ^= StreamToWord(data, ref position);
			Encipher(ref left, ref right);
			_p[i] = left;
			_p[i + 1] = right;
		}

		for (int i = 0; i < _s.Length; i += 2)
		{
			left ^= StreamToWord(data, ref position);
			right ^= StreamToWord(data, ref position);
			Encipher(ref left, ref right);
			_s[i] = left;
			_s[i + 1] = right;
		}
	}

	/// <summary>Mixes <paramref name="key"/> into the P array and rewrites all tables from the state alone (<c>Blowfish_expand0state</c>).</summary>
	public void ExpandZeroState(ReadOnlySpan<byte> key)
	{
		int position = 0;

		for (int i = 0; i < _p.Length; i++)
			_p[i] ^= StreamToWord(key, ref position);

		uint left = 0;
		uint right = 0;

		for (int i = 0; i < _p.Length; i += 2)
		{
			Encipher(ref left, ref right);
			_p[i] = left;
			_p[i + 1] = right;
		}

		for (int i = 0; i < _s.Length; i += 2)
		{
			Encipher(ref left, ref right);
			_s[i] = left;
			_s[i + 1] = right;
		}
	}

	/// <summary>Overwrites the state with zeros: it is the key schedule of a password.</summary>
	public void Clear()
	{
		Array.Clear(_p);
		Array.Clear(_s);
	}

	/// <summary>Encrypts each pair of words of <paramref name="words"/> as one block, in place, one block after the other (<c>blf_enc</c>).</summary>
	public void EncryptBlocks(Span<uint> words)
	{
		for (int i = 0; i + 1 < words.Length; i += 2)
			Encipher(ref words[i], ref words[i + 1]);
	}

	private void Encipher(ref uint left, ref uint right)
	{
		uint xl = left ^ _p[0];
		uint xr = right;

		for (int i = 1; i <= Rounds; i += 2)
		{
			xr ^= Round(xl) ^ _p[i];
			xl ^= Round(xr) ^ _p[i + 1];
		}

		left = xr ^ _p[Rounds + 1];
		right = xl;
	}

	private uint Round(uint x)
		=> ((_s[x >> 24] + _s[BoxSize + ((x >> 16) & 0xFF)]) ^ _s[(2 * BoxSize) + ((x >> 8) & 0xFF)]) + _s[(3 * BoxSize) + (x & 0xFF)];
}
