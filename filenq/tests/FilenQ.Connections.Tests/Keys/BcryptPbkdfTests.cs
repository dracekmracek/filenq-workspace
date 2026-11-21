// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Security.Cryptography;
using System.Text;
using FilenQ.Connections.Keys;

namespace FilenQ.Connections.Tests.Keys;

/// <summary>
/// <c>bcrypt_pbkdf</c> against vectors that an independent implementation made (the <c>bcrypt</c> package of Python 5.0.0, which is written in Rust; its first six
/// vectors are the ones that OpenBSD publishes with the function). The key files that <c>ssh-keygen</c> and SSH.NET open with the same passphrase are the other check
/// (see <see cref="SshKeyGeneratorToolTests"/>).
/// </summary>
[TestClass]
public sealed class BcryptPbkdfTests
{
	[TestMethod]
	[DataRow("known-password-salt", "70617373776f7264", "73616c74", 16, 4, "5bbf0cc293587f1c3635555c27796598")]
	[DataRow("nul-in-salt", "70617373776f7264", "00", 16, 4, "c12b566235eee04c212598970a579a67")]
	[DataRow("nul-password", "00", "73616c74", 16, 4, "6051be18c2f4f82cbf0efee5471b4bb9")]
	[DataRow("trailing-nuls", "70617373776f726400", "73616c7400", 16, 4, "7410e44cf4fa07bfaac8a928b1727fac")]
	[DataRow("embedded-nul-a", "7061737300776f72", "7361006c", 16, 4, "c2bffd9db38f6569efef4372f4de83c0")]
	[DataRow("embedded-nul-b", "7061737300776f7264", "7361006c74", 16, 4, "4ba4ac3925c0e8d7f0cdb6bb1684a56f")]
	[DataRow("openssh-shape", "70617373776f7264", "73616c74", 48, 16, "c339d704ec235f27690d3f12167c05a55bf86d572f270adbf9fe04c379da5f8c7942a939245dbb39ebe26fc2bd19b88b")]
	[DataRow("utf8-password", "6865736c6f2d50c599c3ad6c69c5a120c5be6c75c5a56f75c48d6bc3bd206bc5afc588", "000102030405060708090a0b0c0d0e0f", 48, 16, "fd9952fba4d45a21bc74b7f678e193b64db6587462158428cbec70c6e99172b880fd040ed60e9ba7c20ebe74429c3723")]
	[DataRow("one-byte-key", "70", "73", 1, 1, "ca")]
	[DataRow("odd-length-33", "70617373776f7264", "73616c74", 33, 2, "7578cf09f03644188b58dd336812168396e59d5dc35b5af7c6c3c90f520caf33da")]
	[DataRow("odd-length-100", "70617373776f7264", "73616c74", 100, 3, "cc1d220db52f6b0008dc05290209715c75ff32803593a632a9dd1fbf62875808f5d3829791ed0755d43a575aa72509a1eeb6a30aa0d538bc8f112883e1c6aa5b5ea190a0e01269e9b691bc41805006f0449475b5b1598585a7c8d105b2c50dd409c4e9a1")]
	[DataRow("one-round-64", "70617373776f7264", "73616c74", 64, 1, "7aecf4a3148069a4e52b28a060c4da05492ede72bf0caa4f6a2a4e5f1252a24ccb8a85077baa90b67b3a2bd1b2bb0d1c29350204a9f9cc8fd44224c8ad77b179")]
	public void The_output_equals_the_vector_of_the_independent_implementation(string name, string passwordHex, string saltHex, int length, int rounds, string expectedHex)
	{
		byte[] key = BcryptPbkdf.Derive(Convert.FromHexString(passwordHex), Convert.FromHexString(saltHex), length, rounds);

		Assert.AreEqual(expectedHex, Convert.ToHexStringLower(key), name);
	}

	[TestMethod]
	public void A_password_and_a_salt_longer_than_a_hash_block_equal_the_vectors()
	{
		// The password goes through SHA-512 first, so its length does not matter to the function; the salt is hashed with the block counter.
		Assert.AreEqual("9dcc45ef868b39d03035f1e85bc899ce6109167a175bf7cfdf52e0c16a868942193478d52553106b4b50a0352f40fe8e", Convert.ToHexStringLower(BcryptPbkdf.Derive(Encoding.ASCII.GetBytes(new string('x', 200)), "salt"u8, 48, rounds: 4)), "200 bytes of password");
		Assert.AreEqual("f03fcc991fbff0feb34b8ceeaa6537af2d8dc3a714ca22edc2831c85fa8512262b6b673174faa24a87f9958586bb11a7", Convert.ToHexStringLower(BcryptPbkdf.Derive("password"u8, Encoding.ASCII.GetBytes(new string('s', 100)), 48, rounds: 4)), "100 bytes of salt");
	}

	[TestMethod]
	public void The_longest_key_equals_the_vector_of_the_independent_implementation()
	{
		// 512 bytes: sixteen blocks of output, each spread over the key with a stride of 16. Only a digest of the key is kept in the source.
		byte[] key = BcryptPbkdf.Derive("password"u8, "salt"u8, BcryptPbkdf.MaxKeyLength, rounds: 1);

		Assert.AreEqual(512, key.Length);
		Assert.AreEqual("e9d4c4e8923cc2e5c961682f9ae49afac70e990cff117bac2ab88ea635d67710", Convert.ToHexStringLower(SHA256.HashData(key)));
	}

	[TestMethod]
	public void The_arguments_are_not_changed_and_the_result_does_not_depend_on_earlier_calls()
	{
		byte[] password = "password"u8.ToArray();
		byte[] salt = "salt"u8.ToArray();

		byte[] first = BcryptPbkdf.Derive(password, salt, 48, rounds: 2);
		_ = BcryptPbkdf.Derive("other"u8, "other"u8, 48, rounds: 3);
		byte[] second = BcryptPbkdf.Derive(password, salt, 48, rounds: 2);

		CollectionAssert.AreEqual(first, second);
		CollectionAssert.AreEqual("password"u8.ToArray(), password);
		CollectionAssert.AreEqual("salt"u8.ToArray(), salt);
	}

	[TestMethod]
	public void Every_input_changes_the_output()
	{
		byte[] baseline = BcryptPbkdf.Derive("password"u8, "salt"u8, 48, rounds: 2);

		CollectionAssert.AreNotEqual(baseline, BcryptPbkdf.Derive("passwore"u8, "salt"u8, 48, rounds: 2), "the password");
		CollectionAssert.AreNotEqual(baseline, BcryptPbkdf.Derive("password"u8, "salu"u8, 48, rounds: 2), "the salt");
		CollectionAssert.AreNotEqual(baseline, BcryptPbkdf.Derive("password"u8, "salt"u8, 48, rounds: 3), "the number of rounds");
	}

	[TestMethod]
	public void Arguments_outside_the_definition_are_refused()
	{
		Assert.ThrowsExactly<ArgumentException>(() => BcryptPbkdf.Derive([], "salt"u8, 48, 1), "an empty password");
		Assert.ThrowsExactly<ArgumentException>(() => BcryptPbkdf.Derive("password"u8, [], 48, 1), "an empty salt");
		Assert.ThrowsExactly<ArgumentException>(() => BcryptPbkdf.Derive("password"u8, new byte[(1 << 20) + 1], 48, 1), "a salt of more than 1 MiB");
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => BcryptPbkdf.Derive("password"u8, "salt"u8, 0, 1), "no key at all");
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => BcryptPbkdf.Derive("password"u8, "salt"u8, BcryptPbkdf.MaxKeyLength + 1, 1), "more key than is offered");
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => BcryptPbkdf.Derive("password"u8, "salt"u8, 48, 0), "no round");
	}

	[TestMethod]
	public void The_longest_salt_and_the_shortest_input_are_accepted()
	{
		Assert.HasCount(1, BcryptPbkdf.Derive("p"u8, "s"u8, 1, 1));
		Assert.HasCount(16, BcryptPbkdf.Derive("password"u8, new byte[1 << 20], 16, 1));
	}
}
