// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.Terminal.Bridge;

namespace FilenQ.Terminal.Tests.Bridge;

/// <summary>
/// Output arrives in reads whose ends are wherever the network put them, and a character of up to four bytes can be cut by any of them. The decoder holds
/// the beginning of a character until its end has come, so that the page never gets half a character, and never a character that is not one.
/// </summary>
[TestClass]
public sealed class Utf8StreamDecoderTests
{
	private static string Decode(Utf8StreamDecoder decoder, ReadOnlySpan<byte> bytes)
	{
		char[] chars = new char[Utf8StreamDecoder.MaxChars(bytes.Length)];
		int count = decoder.Decode(bytes, chars);

		return new string(chars, 0, count);
	}

	private static string Finish(Utf8StreamDecoder decoder)
	{
		char[] chars = new char[Utf8StreamDecoder.MaxChars(0)];
		int count = decoder.Finish(chars);

		return new string(chars, 0, count);
	}

	[TestMethod]
	public void Text_that_arrives_whole_is_decoded_whole()
	{
		Utf8StreamDecoder decoder = new();

		Assert.AreEqual("plain \u00e9 \u20ac \U0001F600", Decode(decoder, Encoding.UTF8.GetBytes("plain \u00e9 \u20ac \U0001F600")));
		Assert.AreEqual(string.Empty, Finish(decoder));
	}

	[TestMethod]
	[DataRow("\u00e9")]
	[DataRow("\u20ac")]
	[DataRow("\U0001F600")]
	public void A_character_that_is_cut_by_a_read_is_held_until_its_end_arrives_wherever_the_cut_is(string character)
	{
		byte[] bytes = Encoding.UTF8.GetBytes("a" + character + "b");

		for (int cut = 1; cut < bytes.Length; cut++)
		{
			Utf8StreamDecoder decoder = new();
			string first = Decode(decoder, bytes.AsSpan(0, cut));
			string second = Decode(decoder, bytes.AsSpan(cut));

			Assert.AreEqual("a" + character + "b", first + second, $"cut after byte {cut}");
			Assert.IsFalse(first.Contains('\ufffd', StringComparison.Ordinal) || second.Contains('\ufffd', StringComparison.Ordinal), $"no replacement character when the cut is after byte {cut}");
			Assert.AreEqual(string.Empty, Finish(decoder));
		}
	}

	[TestMethod]
	public void A_character_may_arrive_one_byte_at_a_time_and_a_read_may_hold_nothing_of_it_yet()
	{
		Utf8StreamDecoder decoder = new();
		byte[] bytes = Encoding.UTF8.GetBytes("\U0001F600");
		List<string> pieces = [];

		foreach (byte b in bytes)
		{
			pieces.Add(Decode(decoder, [b]));
		}

		CollectionAssert.AreEqual(new[] { string.Empty, string.Empty, string.Empty, "\U0001F600" }, pieces);
	}

	[TestMethod]
	public void A_character_that_is_cut_off_by_the_end_of_the_output_becomes_one_replacement_character_and_the_decoder_starts_again()
	{
		Utf8StreamDecoder decoder = new();

		Assert.AreEqual("a", Decode(decoder, [0x61, 0xE2, 0x82]));
		Assert.AreEqual("\ufffd", Finish(decoder));
		Assert.AreEqual(string.Empty, Finish(decoder), "nothing is left");
		Assert.AreEqual("\u20ac", Decode(decoder, [0xE2, 0x82, 0xAC]), "the next output is not affected by the cut one");
	}

	[TestMethod]
	[DataRow(0xFF)]
	[DataRow(0xFE)]
	[DataRow(0x80)]
	[DataRow(0xC0)]
	[DataRow(0xF8)]
	public void A_byte_that_is_no_UTF_8_becomes_a_replacement_character_and_what_follows_is_decoded_as_usual(int invalid)
	{
		Utf8StreamDecoder decoder = new();

		Assert.AreEqual("a\ufffdb", Decode(decoder, [0x61, (byte)invalid, 0x62]));
	}

	[TestMethod]
	public void A_lead_byte_followed_by_something_that_does_not_continue_it_is_replaced_and_the_next_character_is_kept()
	{
		Utf8StreamDecoder decoder = new();

		Assert.AreEqual("\ufffd\u00e9", Decode(decoder, [0xE2, 0xC3, 0xA9]));
	}

	[TestMethod]
	public void A_surrogate_that_is_encoded_as_if_it_were_a_character_is_not_passed_on()
	{
		// ED A0 80 is U+D800 written the way that UTF-8 does not allow: it must not come out as a lone surrogate, which a message cannot carry.
		Utf8StreamDecoder decoder = new();
		string text = Decode(decoder, [0xED, 0xA0, 0x80]);

		Assert.IsFalse(text.Any(char.IsSurrogate), "no surrogate in the output");
		Assert.IsFalse(string.IsNullOrEmpty(text));
	}

	[TestMethod]
	public void However_the_bytes_are_cut_the_result_is_what_one_decode_of_the_whole_would_be_and_the_buffer_is_always_large_enough()
	{
		Random random = new(20260523);

		for (int round = 0; round < 2000; round++)
		{
			byte[] bytes = new byte[random.Next(0, 400)];

			for (int i = 0; i < bytes.Length; i++)
			{
				// Mostly valid text, with every kind of byte among it.
				bytes[i] = random.Next(10) is 0 ? (byte)random.Next(256) : "a\u00e9\u20ac\U0001F600\r\n"u8[random.Next("a\u00e9\u20ac\U0001F600\r\n"u8.Length)];
			}

			Utf8StreamDecoder decoder = new();
			StringBuilder result = new();
			int at = 0;

			while (at < bytes.Length)
			{
				int length = Math.Min(bytes.Length - at, random.Next(1, 9));

				_ = result.Append(Decode(decoder, bytes.AsSpan(at, length)));
				at += length;
			}

			_ = result.Append(Finish(decoder));

			Assert.AreEqual(Encoding.UTF8.GetString(bytes), result.ToString(), $"round {round}");
			Assert.IsTrue(IsWellFormed(result.ToString()), "no lone surrogate");
		}
	}

	[TestMethod]
	public void The_room_that_is_asked_for_covers_the_largest_read_after_a_cut_character()
	{
		Utf8StreamDecoder decoder = new();
		byte[] big = new byte[32 * 1024];

		// A read that ends in the middle of a character, then a read of the largest size, whose first bytes finish it.
		Assert.AreEqual(string.Empty, Decode(decoder, [0xF0, 0x9F, 0x99]));

		Array.Fill(big, (byte)'x');

		big[0] = 0x82;

		string text = Decode(decoder, big);

		// The character that was cut is two chars, and the other 32767 bytes are one each: one more than the bytes of the read, which is what the room allows for.
		Assert.AreEqual((32 * 1024) + 1, text.Length);
		Assert.IsTrue(text.StartsWith("\U0001F642", StringComparison.Ordinal));
	}

	private static bool IsWellFormed(string text)
	{
		for (int i = 0; i < text.Length; i++)
		{
			if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
				i++;
			else if (char.IsSurrogate(text[i]))
				return false;
		}

		return true;
	}
}
