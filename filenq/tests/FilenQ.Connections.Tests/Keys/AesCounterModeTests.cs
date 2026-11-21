// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.Keys;

namespace FilenQ.Connections.Tests.Keys;

/// <summary>
/// AES-256 in counter mode against the vectors of NIST SP 800-38A (F.5.5) and against vectors that <c>openssl enc -aes-256-ctr</c> (OpenSSL 4.1.0) made for the
/// places where a counter is easy to get wrong: a carry out of the last byte, out of several bytes, and a wrap of the whole 128 bits.
/// </summary>
[TestClass]
public sealed class AesCounterModeTests
{
	private const string Key = "603deb1015ca71be2b73aef0857d77811f352c073b6108d72d9810a30914dff4";

	[TestMethod]
	public void The_four_blocks_of_the_NIST_example_are_encrypted_and_decrypted()
	{
		byte[] plain = Convert.FromHexString("6bc1bee22e409f96e93d7e117393172aae2d8a571e03ac9c9eb76fac45af8e5130c81c46a35ce411e5fbc1191a0a52eff69f2445df4f9b17ad2b417be66c3710");
		byte[] cipher = Convert.FromHexString("601ec313775789a5b7a7f504bbf3d228f443e3ca4d62b59aca84e990cacaf5c52b0930daa23de94ce87017ba2d84988ddfc9c58db67aada613c2dd08457941a6");
		byte[] counter = Convert.FromHexString("f0f1f2f3f4f5f6f7f8f9fafbfcfdfeff");

		byte[] data = (byte[])plain.Clone();
		AesCounterMode.Transform(Convert.FromHexString(Key), counter, data);
		CollectionAssert.AreEqual(cipher, data, "encryption");

		AesCounterMode.Transform(Convert.FromHexString(Key), counter, data);
		CollectionAssert.AreEqual(plain, data, "the same call decrypts");
	}

	// Data is 0, 1, 2, ... in every case; the vectors are the output of OpenSSL.
	[TestMethod]
	[DataRow("ffffffffffffffffffffffffffffffff", 48, "3b3d2b22cc5f22d992cf0cc561106ec3f579e49280da60c10f5456db5f0db64bb1343c7e2f5f393ce8fe86fb82137fcb")]
	[DataRow("000000000000000000000000000000ff", 48, "2eae08dc6edaff7df79ab6ab88a7dc22135ce7911814dee868e271f1c8b657e9f5ea3d07f70effd9dac28c4c8fac306a")]
	[DataRow("00000000000000000000000000ffffff", 37, "0a7252e9f64bba1d2db5c0babe858b19f29cf3fa43518378ca1666d83f27ddf817274596c9")]
	public void The_counter_carries_over_and_wraps_around_as_OpenSSL_does(string counterHex, int length, string expectedHex)
	{
		byte[] data = new byte[length];

		for (int i = 0; i < data.Length; i++)
			data[i] = (byte)i;

		AesCounterMode.Transform(Convert.FromHexString(Key), Convert.FromHexString(counterHex), data);

		Assert.AreEqual(expectedHex, Convert.ToHexStringLower(data));
	}

	[TestMethod]
	public void Nothing_to_encrypt_stays_nothing_and_the_counter_is_not_changed()
	{
		byte[] counter = Convert.FromHexString("f0f1f2f3f4f5f6f7f8f9fafbfcfdfeff");
		byte[] empty = [];

		AesCounterMode.Transform(Convert.FromHexString(Key), counter, empty);

		Assert.IsEmpty(empty);
		Assert.AreEqual("f0f1f2f3f4f5f6f7f8f9fafbfcfdfeff", Convert.ToHexStringLower(counter));
	}

	[TestMethod]
	public void A_counter_that_is_not_one_block_long_is_refused()
	{
		byte[] key = Convert.FromHexString(Key);

		foreach (int length in new[] { 0, 1, 15, 17, 32 })
		{
			ArgumentException refused = Assert.ThrowsExactly<ArgumentException>(() => AesCounterMode.Transform(key, new byte[length], new byte[16]));

			// The refusal is the check of the counter, not a failure further in (copying a long counter into one block also throws, with another parameter).
			Assert.AreEqual("counter", refused.ParamName, $"{length} bytes");
		}
	}
}
