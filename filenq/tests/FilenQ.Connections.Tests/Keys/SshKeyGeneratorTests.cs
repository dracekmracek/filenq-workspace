// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using FilenQ.Connections.Keys;
using Org.BouncyCastle.Asn1.X9;
using Org.BouncyCastle.Crypto.Parameters;

namespace FilenQ.Connections.Tests.Keys;

/// <summary>
/// The keys that the generator makes, taken apart by test code that does not use the code under test: the public blob, the fingerprint and every field of the private
/// section, including the arithmetic that ties them together. That OpenSSH and SSH.NET read the files is checked in <see cref="SshKeyGeneratorToolTests"/>.
/// </summary>
[TestClass]
public sealed class SshKeyGeneratorTests
{
	private const string SharedComment = "shared@test";

	private static readonly Dictionary<SshKeyKind, Lazy<GeneratedSshKey>> Shared = Enum.GetValues<SshKeyKind>()
		.ToDictionary(static kind => kind, static kind => new Lazy<GeneratedSshKey>(() => SshKeyGenerator.Generate(kind, SharedComment)));

	public TestContext TestContext { get; set; } = null!;

	/// <summary>One key of each kind for the tests that only read it: making an RSA key takes a moment, and these tests ask for the same ones again and again.</summary>
	internal static GeneratedSshKey SharedKey(SshKeyKind kind)
		=> Shared[kind].Value;

	[TestMethod]
	public void The_key_of_the_first_test_vector_of_RFC_8032_has_the_public_key_of_the_RFC_and_the_seed_is_wiped()
	{
		byte[] seed = Convert.FromHexString("9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60");
		byte[] expectedPublic = Convert.FromHexString("d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a");

		using GeneratedSshKey key = SshKeyGenerator.FromEd25519Seed(seed, "rfc8032");

		SshWireReader blob = new(key.PublicBlob.ToArray());
		Assert.AreEqual("ssh-ed25519", blob.ReadText());
		CollectionAssert.AreEqual(expectedPublic, blob.ReadString());
		Assert.IsTrue(blob.AtEnd);
		Assert.AreEqual("ssh-ed25519 " + Convert.ToBase64String(key.PublicBlob) + " rfc8032", key.PublicKeyLine);
		CollectionAssert.AreEqual(new byte[32], seed, "the seed is the private key and is overwritten once the key holds it");

		OpenSshKeyContainer.ReadSection(OpenSshKeyContainer.Parse(key.ExportPrivateKey()).PrivateSection, 8, "ssh-ed25519", "rfc8032", reader =>
		{
			CollectionAssert.AreEqual(expectedPublic, reader.ReadString());
			byte[] expanded = reader.ReadString();
			CollectionAssert.AreEqual(Convert.FromHexString("9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60"), expanded[..32], "the seed");
			CollectionAssert.AreEqual(expectedPublic, expanded[32..], "and the public key after it");
		});
	}

	[TestMethod]
	[DataRow(SshKeyKind.Ed25519, "ssh-ed25519", 256)]
	[DataRow(SshKeyKind.Rsa3072, "ssh-rsa", 3072)]
	[DataRow(SshKeyKind.Rsa4096, "ssh-rsa", 4096)]
	[DataRow(SshKeyKind.EcdsaP256, "ecdsa-sha2-nistp256", 256)]
	[DataRow(SshKeyKind.EcdsaP384, "ecdsa-sha2-nistp384", 384)]
	[DataRow(SshKeyKind.EcdsaP521, "ecdsa-sha2-nistp521", 521)]
	public void A_key_says_what_it_is_and_its_public_line_and_fingerprint_follow_from_its_blob(SshKeyKind kind, string keyType, int bits)
	{
		GeneratedSshKey key = SharedKey(kind);

		Assert.AreEqual(kind, key.Kind);
		Assert.AreEqual(keyType, key.KeyType);
		Assert.AreEqual(bits, key.Bits);
		Assert.AreEqual(SharedComment, key.Comment);

		string[] parts = key.PublicKeyLine.Split(' ');
		Assert.HasCount(3, parts);
		Assert.AreEqual(keyType, parts[0]);
		Assert.AreEqual(SharedComment, parts[2]);
		Assert.DoesNotContain("\n", key.PublicKeyLine, "a line has no line break; the file adds one");

		byte[] blob = Convert.FromBase64String(parts[1]);
		CollectionAssert.AreEqual(blob, key.PublicBlob.ToArray());
		Assert.AreEqual(keyType, new SshWireReader(blob).ReadText(), "the blob starts with the type, as the line does");

		// The fingerprint as OpenSSH writes it: SHA-256 of the blob, base64 without padding.
		Assert.AreEqual("SHA256:" + Convert.ToBase64String(SHA256.HashData(blob)).TrimEnd('='), key.FingerprintSha256);
	}

	[TestMethod]
	public void A_key_without_comment_has_a_public_line_of_two_parts_and_no_trailing_space()
	{
		using GeneratedSshKey key = SshKeyGenerator.Generate(SshKeyKind.Ed25519);

		Assert.AreEqual(string.Empty, key.Comment);
		Assert.HasCount(2, key.PublicKeyLine.Split(' '));
		Assert.IsFalse(key.PublicKeyLine.EndsWith(' '));
	}

	[TestMethod]
	public void An_ed25519_public_blob_is_the_type_and_32_bytes()
	{
		SshWireReader blob = new(SharedKey(SshKeyKind.Ed25519).PublicBlob.ToArray());

		Assert.AreEqual("ssh-ed25519", blob.ReadText());
		Assert.HasCount(32, blob.ReadString());
		Assert.IsTrue(blob.AtEnd);
	}

	[TestMethod]
	[DataRow(SshKeyKind.Rsa3072, 3072)]
	[DataRow(SshKeyKind.Rsa4096, 4096)]
	public void An_rsa_public_blob_is_the_exponent_65537_and_a_modulus_of_exactly_the_requested_size(SshKeyKind kind, int bits)
	{
		SshWireReader blob = new(SharedKey(kind).PublicBlob.ToArray());

		Assert.AreEqual("ssh-rsa", blob.ReadText());
		Assert.AreEqual(new BigInteger(65537), blob.ReadMpint(), "the exponent comes first");
		Assert.AreEqual(bits, (int)blob.ReadMpint().GetBitLength(), "then the modulus");
		Assert.IsTrue(blob.AtEnd);
	}

	[TestMethod]
	[DataRow(SshKeyKind.EcdsaP256, "ecdsa-sha2-nistp256", "nistp256", 32)]
	[DataRow(SshKeyKind.EcdsaP384, "ecdsa-sha2-nistp384", "nistp384", 48)]
	[DataRow(SshKeyKind.EcdsaP521, "ecdsa-sha2-nistp521", "nistp521", 66)]
	public void An_ecdsa_public_blob_is_the_type_the_curve_and_the_uncompressed_point(SshKeyKind kind, string keyType, string curve, int coordinateLength)
	{
		SshWireReader blob = new(SharedKey(kind).PublicBlob.ToArray());

		Assert.AreEqual(keyType, blob.ReadText());
		Assert.AreEqual(curve, blob.ReadText());

		byte[] point = blob.ReadString();
		Assert.AreEqual(1 + (2 * coordinateLength), point.Length, "0x04 and two coordinates");
		Assert.AreEqual(0x04, point[0], "the uncompressed form of SEC 1");
		Assert.IsTrue(blob.AtEnd);
	}

	[TestMethod]
	[DataRow(SshKeyKind.Ed25519)]
	[DataRow(SshKeyKind.Rsa3072)]
	[DataRow(SshKeyKind.EcdsaP256)]
	[DataRow(SshKeyKind.EcdsaP384)]
	[DataRow(SshKeyKind.EcdsaP521)]
	public void Two_keys_of_one_kind_are_two_keys(SshKeyKind kind)
	{
		using GeneratedSshKey other = SshKeyGenerator.Generate(kind, SharedComment);

		Assert.AreNotEqual(SharedKey(kind).FingerprintSha256, other.FingerprintSha256);
	}

	[TestMethod]
	[DataRow(SshKeyKind.Ed25519)]
	[DataRow(SshKeyKind.Rsa3072)]
	[DataRow(SshKeyKind.Rsa4096)]
	[DataRow(SshKeyKind.EcdsaP256)]
	[DataRow(SshKeyKind.EcdsaP384)]
	[DataRow(SshKeyKind.EcdsaP521)]
	public void The_unencrypted_private_key_file_holds_the_public_blob_and_fields_that_agree_with_it(SshKeyKind kind)
	{
		GeneratedSshKey key = SharedKey(kind);

		OpenSshKeyContainer file = OpenSshKeyContainer.Parse(key.ExportPrivateKey());

		Assert.AreEqual("none", file.CipherName);
		Assert.AreEqual("none", file.KdfName);
		Assert.IsEmpty(file.KdfOptions, "no derivation, so no options");
		CollectionAssert.AreEqual(key.PublicBlob.ToArray(), file.PublicBlob);

		OpenSshKeyContainer.ReadSection(file.PrivateSection, 8, key.KeyType, SharedComment, reader => CheckPrivateFields(key, reader));
	}

	[TestMethod]
	public void The_encrypted_private_key_file_names_its_cipher_and_derivation_and_opens_only_with_its_passphrase()
	{
		GeneratedSshKey key = SharedKey(SshKeyKind.Ed25519);

		OpenSshKeyContainer file = OpenSshKeyContainer.Parse(key.ExportPrivateKey("correct horse", kdfRounds: 4));

		Assert.AreEqual("aes256-ctr", file.CipherName);
		Assert.AreEqual("bcrypt", file.KdfName);
		CollectionAssert.AreEqual(key.PublicBlob.ToArray(), file.PublicBlob, "the public key is in the clear");

		SshWireReader options = new(file.KdfOptions);
		Assert.HasCount(16, options.ReadString(), "the salt");
		Assert.AreEqual(4u, options.ReadUInt32(), "the number of rounds that was asked for");
		Assert.IsTrue(options.AtEnd);

		OpenSshKeyContainer.ReadSection(file.DecryptSection("correct horse"), 16, key.KeyType, SharedComment, reader => CheckPrivateFields(key, reader));

		// With another passphrase the section is noise, and the two check numbers that tell the difference do not agree.
		byte[] wrong = file.DecryptSection("correct hors3");
		Assert.AreNotEqual(BinaryPrimitives.ReadUInt32BigEndian(wrong), BinaryPrimitives.ReadUInt32BigEndian(wrong.AsSpan(4)));
	}

	[TestMethod]
	public void The_default_number_of_rounds_is_the_one_of_ssh_keygen()
	{
		OpenSshKeyContainer file = OpenSshKeyContainer.Parse(SharedKey(SshKeyKind.Ed25519).ExportPrivateKey("passphrase"));

		SshWireReader options = new(file.KdfOptions);
		_ = options.ReadString();

		Assert.AreEqual(16u, options.ReadUInt32());
		Assert.AreEqual(16, GeneratedSshKey.DefaultKdfRounds);
	}

	[TestMethod]
	public void Every_export_is_new_with_a_fresh_check_number_and_a_fresh_salt_and_the_same_key()
	{
		GeneratedSshKey key = SharedKey(SshKeyKind.Ed25519);

		byte[] firstPlain = key.ExportPrivateKey();
		byte[] secondPlain = key.ExportPrivateKey();
		CollectionAssert.AreNotEqual(firstPlain, secondPlain, "the check number is random");

		OpenSshKeyContainer first = OpenSshKeyContainer.Parse(key.ExportPrivateKey("passphrase", 1));
		OpenSshKeyContainer second = OpenSshKeyContainer.Parse(key.ExportPrivateKey("passphrase", 1));
		CollectionAssert.AreNotEqual(first.KdfOptions, second.KdfOptions, "the salt is random");
		CollectionAssert.AreNotEqual(first.PrivateSection, second.PrivateSection);
		CollectionAssert.AreEqual(first.PublicBlob, second.PublicBlob);
	}

	[TestMethod]
	public void The_padding_is_right_for_every_length_of_comment_with_and_without_a_passphrase()
	{
		// An Ed25519 section has a fixed size apart from the comment, so thirty-odd lengths of comment walk through every possible amount of padding of both block sizes.
		for (int length = 0; length <= 40; length++)
		{
			string comment = new('c', length);
			using GeneratedSshKey key = SshKeyGenerator.FromEd25519Seed(RandomNumberGenerator.GetBytes(32), comment);

			foreach (string? passphrase in new string?[] { null, "passphrase" })
			{
				OpenSshKeyContainer file = OpenSshKeyContainer.Parse(key.ExportPrivateKey(passphrase, kdfRounds: 1));

				OpenSshKeyContainer.ReadSection(file.DecryptSection(passphrase), passphrase is null ? 8 : 16, "ssh-ed25519", comment, reader => CheckPrivateFields(key, reader));
			}
		}
	}

	[TestMethod]
	public void A_comment_with_characters_beyond_ascii_is_kept_as_utf8()
	{
		using GeneratedSshKey key = SshKeyGenerator.Generate(SshKeyKind.Ed25519, "lukáš@počítač");

		Assert.EndsWith(" lukáš@počítač", key.PublicKeyLine, StringComparison.Ordinal);
		OpenSshKeyContainer.ReadSection(OpenSshKeyContainer.Parse(key.ExportPrivateKey()).PrivateSection, 8, "ssh-ed25519", "lukáš@počítač", reader => CheckPrivateFields(key, reader));
	}

	[TestMethod]
	public void The_limits_are_the_ones_that_the_documentation_names()
	{
		// The tests of the limits are written relative to the constants; this one pins the constants themselves.
		Assert.AreEqual(255, SshKeyGenerator.MaxCommentLength);
		Assert.AreEqual(5, GeneratedSshKey.MinimumPassphraseLength);
		Assert.AreEqual(16, GeneratedSshKey.DefaultKdfRounds);
		Assert.AreEqual(1000, GeneratedSshKey.MaxKdfRounds);
	}

	[TestMethod]
	public void The_edges_of_what_an_export_accepts_are_exactly_the_limits()
	{
		// The arguments are checked before the key is touched, so a key that is gone shows which arguments were accepted: those fail later, with ObjectDisposedException,
		// and the refused ones fail at once, and cost nothing (1000 rounds of the derivation take seconds).
		GeneratedSshKey gone = SshKeyGenerator.Generate(SshKeyKind.Ed25519);
		gone.Dispose();

		_ = Assert.ThrowsExactly<ObjectDisposedException>(() => gone.ExportPrivateKey("12345", 1), "one round is the least");
		_ = Assert.ThrowsExactly<ObjectDisposedException>(() => gone.ExportPrivateKey("12345", 1000), "a thousand rounds are the most");
		_ = Assert.ThrowsExactly<ObjectDisposedException>(() => gone.ExportPrivateKey("12345"), "five characters are the least");
		_ = Assert.ThrowsExactly<ObjectDisposedException>(() => gone.ExportPrivateKey(null, 1000), "no passphrase, the most rounds");

		_ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => gone.ExportPrivateKey("12345", 0));
		_ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => gone.ExportPrivateKey("12345", 1001));
		_ = Assert.ThrowsExactly<ArgumentException>(() => gone.ExportPrivateKey("1234"));
	}

	[TestMethod]
	public void A_comment_that_does_not_belong_in_a_line_is_refused()
	{
		Assert.ThrowsExactly<ArgumentNullException>(() => SshKeyGenerator.Generate(SshKeyKind.Ed25519, null!));
		Assert.ThrowsExactly<ArgumentException>(() => SshKeyGenerator.Generate(SshKeyKind.Ed25519, "two\nlines"), "a line break");
		Assert.ThrowsExactly<ArgumentException>(() => SshKeyGenerator.Generate(SshKeyKind.Ed25519, "carriage\rreturn"), "a carriage return");
		Assert.ThrowsExactly<ArgumentException>(() => SshKeyGenerator.Generate(SshKeyKind.Ed25519, "nul\0character"), "a control character");
		Assert.ThrowsExactly<ArgumentException>(() => SshKeyGenerator.Generate(SshKeyKind.Ed25519, new string('c', SshKeyGenerator.MaxCommentLength + 1)), "too long");

		using GeneratedSshKey longest = SshKeyGenerator.Generate(SshKeyKind.Ed25519, new string('c', SshKeyGenerator.MaxCommentLength));
		Assert.AreEqual(SshKeyGenerator.MaxCommentLength, longest.Comment.Length);
	}

	[TestMethod]
	public void A_passphrase_that_is_too_short_or_rounds_out_of_range_are_refused_and_no_passphrase_is_allowed()
	{
		GeneratedSshKey key = SharedKey(SshKeyKind.Ed25519);

		Assert.ThrowsExactly<ArgumentException>(() => key.ExportPrivateKey("1234"), "four characters are too few");
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => key.ExportPrivateKey("12345", 0));
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => key.ExportPrivateKey("12345", GeneratedSshKey.MaxKdfRounds + 1));
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => key.ExportPrivateKey(null, 0), "the range is checked whether or not a passphrase is given");

		Assert.AreEqual("aes256-ctr", OpenSshKeyContainer.Parse(key.ExportPrivateKey("12345", 1)).CipherName, "five characters are enough");
		Assert.AreEqual("none", OpenSshKeyContainer.Parse(key.ExportPrivateKey(null)).CipherName);
		Assert.AreEqual("none", OpenSshKeyContainer.Parse(key.ExportPrivateKey(string.Empty)).CipherName, "an empty passphrase is no passphrase");
	}

	[TestMethod]
	public void A_passphrase_with_characters_beyond_ascii_is_used_as_utf8()
	{
		GeneratedSshKey key = SharedKey(SshKeyKind.Ed25519);
		const string Passphrase = "příliš žluťoučký kůň";

		OpenSshKeyContainer file = OpenSshKeyContainer.Parse(key.ExportPrivateKey(Passphrase, 1));

		OpenSshKeyContainer.ReadSection(file.DecryptSection(Passphrase), 16, key.KeyType, SharedComment, reader => CheckPrivateFields(key, reader));
	}

	[TestMethod]
	public void A_disposed_key_cannot_be_exported_but_still_shows_its_public_half()
	{
		GeneratedSshKey key = SshKeyGenerator.Generate(SshKeyKind.Ed25519, "gone");
		string line = key.PublicKeyLine;

		key.Dispose();
		key.Dispose();

		Assert.ThrowsExactly<ObjectDisposedException>(() => key.ExportPrivateKey());
		Assert.ThrowsExactly<ObjectDisposedException>(() => key.ExportPrivateKey("passphrase"));
		Assert.AreEqual(line, key.PublicKeyLine);
	}

	[TestMethod]
	[DataRow(SshKeyKind.Ed25519, "id_ed25519")]
	[DataRow(SshKeyKind.Rsa3072, "id_rsa")]
	[DataRow(SshKeyKind.Rsa4096, "id_rsa")]
	[DataRow(SshKeyKind.EcdsaP256, "id_ecdsa")]
	[DataRow(SshKeyKind.EcdsaP384, "id_ecdsa")]
	[DataRow(SshKeyKind.EcdsaP521, "id_ecdsa")]
	public void The_proposed_file_name_is_the_one_of_ssh_keygen(SshKeyKind kind, string expected)
		=> Assert.AreEqual(expected, SshKeyGenerator.DefaultFileName(kind));

	[TestMethod]
	public async Task A_kind_that_does_not_exist_is_refused_by_both_ways_to_generate()
	{
		SshKeyKind unknown = (SshKeyKind)99;

		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => SshKeyGenerator.Generate(unknown));
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => SshKeyGenerator.DefaultFileName(unknown));
		await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => SshKeyGenerator.GenerateAsync(unknown, cancellationToken: TestContext.CancellationToken));
		await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => SshKeyGenerator.GenerateAsync((SshKeyKind)(-1), cancellationToken: TestContext.CancellationToken));
	}

	[TestMethod]
	public async Task Generating_on_a_pool_thread_gives_a_key_like_the_direct_call_does_and_checks_the_comment_first()
	{
		using GeneratedSshKey key = await SshKeyGenerator.GenerateAsync(SshKeyKind.EcdsaP256, "async", TestContext.CancellationToken);

		Assert.AreEqual(SshKeyKind.EcdsaP256, key.Kind);
		Assert.AreEqual("async", key.Comment);
		Assert.AreEqual("ecdsa-sha2-nistp256", key.KeyType);

		await Assert.ThrowsExactlyAsync<ArgumentException>(() => SshKeyGenerator.GenerateAsync(SshKeyKind.Ed25519, "two\nlines", TestContext.CancellationToken));
	}

	[TestMethod]
	public async Task A_token_that_is_canceled_before_the_call_stops_it_at_once()
	{
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => SshKeyGenerator.GenerateAsync(SshKeyKind.Ed25519, string.Empty, canceled.Token));
	}

	[TestMethod]
	public async Task The_arguments_are_checked_before_the_token_is_looked_at()
	{
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		// A call that cannot be made is told so whatever the token says: that is the answer that helps the caller.
		await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => SshKeyGenerator.GenerateAsync((SshKeyKind)99, string.Empty, canceled.Token));
		await Assert.ThrowsExactlyAsync<ArgumentException>(() => SshKeyGenerator.GenerateAsync(SshKeyKind.Ed25519, "two\nlines", canceled.Token));
	}

	[TestMethod]
	public async Task A_token_that_is_canceled_while_the_key_is_made_ends_the_call_with_the_cancellation()
	{
		// RSA of 4096 bits takes far longer than the millisecond after which the token is canceled; the work cannot be stopped, but its result is not handed out.
		using CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		source.CancelAfter(1);

		await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => SshKeyGenerator.GenerateAsync(SshKeyKind.Rsa4096, string.Empty, source.Token));
	}

	/// <summary>Reads the fields of the private section that lie between the key type and the comment, and checks them against the key's public half and, as far as arithmetic can, against each other.</summary>
	private static void CheckPrivateFields(GeneratedSshKey key, SshWireReader reader)
	{
		SshWireReader blob = new(key.PublicBlob.ToArray());
		_ = blob.ReadText();

		switch (key.Kind)
		{
			case SshKeyKind.Ed25519:
				{
					byte[] publicKey = reader.ReadString();
					byte[] expanded = reader.ReadString();

					CollectionAssert.AreEqual(blob.ReadString(), publicKey, "the public key is in the section as well");
					Assert.HasCount(64, expanded);
					CollectionAssert.AreEqual(publicKey, expanded[32..], "the public key follows the seed");
					CollectionAssert.AreEqual(publicKey, new Ed25519PrivateKeyParameters(expanded[..32]).GeneratePublicKey().GetEncoded(), "the seed makes the public key");
					break;
				}

			case SshKeyKind.Rsa3072:
			case SshKeyKind.Rsa4096:
				{
					BigInteger n = reader.ReadMpint();
					BigInteger e = reader.ReadMpint();
					BigInteger d = reader.ReadMpint();
					BigInteger inverseQ = reader.ReadMpint();
					BigInteger p = reader.ReadMpint();
					BigInteger q = reader.ReadMpint();

					Assert.AreEqual(blob.ReadMpint(), e, "the exponent of the public key");
					Assert.AreEqual(blob.ReadMpint(), n, "the modulus of the public key");
					Assert.AreEqual(n, p * q, "the modulus is the product of the two primes");
					Assert.AreEqual(BigInteger.One, (d * e) % (p - 1), "d inverts e modulo p - 1");
					Assert.AreEqual(BigInteger.One, (d * e) % (q - 1), "d inverts e modulo q - 1");
					Assert.AreEqual(BigInteger.One, (inverseQ * q) % p, "the coefficient is the inverse of q modulo p");
					break;
				}

			default:
				{
					string curve = reader.ReadText();
					byte[] point = reader.ReadString();
					BigInteger d = reader.ReadMpint();

					Assert.AreEqual(blob.ReadText(), curve, "the curve of the public key");
					CollectionAssert.AreEqual(blob.ReadString(), point, "the point of the public key");

					string bouncyCastleCurve = curve switch
					{
						"nistp256" => "secp256r1",
						"nistp384" => "secp384r1",
						_ => "secp521r1",
					};
					X9ECParameters parameters = ECNamedCurveTable.GetByName(bouncyCastleCurve);
					byte[] scalar = d.ToByteArray(isUnsigned: true, isBigEndian: true);
					byte[] expected = parameters.G.Multiply(new Org.BouncyCastle.Math.BigInteger(1, scalar)).Normalize().GetEncoded(compressed: false);

					CollectionAssert.AreEqual(expected, point, "the secret number times the generator is the public point");
					break;
				}
		}
	}
}
