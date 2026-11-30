// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using FilenQ.Connections.Keys;
using FilenQ.TestSupport;

namespace FilenQ.Connections.Tests.Keys;

/// <summary>
/// Reading public keys: the keys of the generator and of the real <c>ssh-keygen</c> are read back with their own numbers, <c>ssh-keygen -l</c> describes every one of them in the
/// words of <see cref="SshPublicKey.Description"/>, and text that is no single, well-built public key is refused with a reason that never repeats the text. The blobs of the refused
/// keys are built here, by test code, field by field.
/// </summary>
[TestClass]
public sealed class SshPublicKeyTests
{
	private const string Marker = "MARKER-THAT-MUST-NOT-COME-BACK";

	public TestContext TestContext { get; set; } = null!;

	// ---------------------------------------------------------------------------------------------------- keys of the generator

	[TestMethod]
	[DataRow(SshKeyKind.Ed25519, "ED25519")]
	[DataRow(SshKeyKind.Rsa3072, "RSA")]
	[DataRow(SshKeyKind.Rsa4096, "RSA")]
	[DataRow(SshKeyKind.EcdsaP256, "ECDSA")]
	[DataRow(SshKeyKind.EcdsaP384, "ECDSA")]
	[DataRow(SshKeyKind.EcdsaP521, "ECDSA")]
	public void Every_key_that_the_generator_makes_is_read_back_with_its_own_numbers(SshKeyKind kind, string label)
	{
		GeneratedSshKey generated = SshKeyGeneratorTests.SharedKey(kind);

		SshPublicKey key = SshPublicKey.Parse(generated.PublicKeyLine);

		Assert.AreEqual(generated.KeyType, key.Algorithm);
		Assert.AreEqual(generated.Bits, key.Bits);
		Assert.AreEqual(label, key.TypeLabel);
		Assert.AreEqual(generated.Comment, key.Comment);
		Assert.AreEqual(generated.FingerprintSha256, key.FingerprintSha256);
		Assert.AreEqual(generated.PublicKeyLine, key.PublicKeyLine);
		CollectionAssert.AreEqual(generated.PublicBlob.ToArray(), key.AsSpan().ToArray());
	}

	[TestMethod]
	public void The_line_is_made_again_from_the_parts_so_that_blanks_around_it_and_tabs_between_its_fields_do_not_survive()
	{
		string canonical = Ed25519Line("laptop of mine");

		string[] spellings =
		[
			"  " + canonical + "  ",
			canonical + "\n",
			canonical + "\r\n",
			"\t" + canonical.Replace(' ', '\t') + "\t",
			"\n\n" + canonical + "\n\n",
		];

		foreach (string spelling in spellings)
		{
			SshPublicKey key = SshPublicKey.Parse(spelling);

			// The tabs also split the comment, which is then one string with the blanks between its words as they were: tabs became spaces.
			Assert.AreEqual(canonical, key.PublicKeyLine, "for " + spelling.Replace("\t", "<tab>", StringComparison.Ordinal).Replace("\r", "<cr>", StringComparison.Ordinal).Replace("\n", "<lf>", StringComparison.Ordinal));
		}
	}

	[TestMethod]
	public void Only_the_blanks_and_the_line_breaks_of_ASCII_are_cut_off_around_a_line()
	{
		string data = Convert.ToBase64String(Ed25519Blob());

		// A no-break space in front makes the first word something that is no key type; behind a key without a comment it makes the key text something that is no base64.
		Assert.Contains("not supported", Problem($"\u00A0ssh-ed25519 {data}"), StringComparison.Ordinal);
		Assert.Contains("not valid base64", Problem($"ssh-ed25519 {data}\u00A0"), StringComparison.Ordinal);
		Assert.Contains("not valid base64", Problem($"ssh-ed25519 {data}\u3000"), StringComparison.Ordinal);
		Assert.Contains("not valid base64", Problem($"ssh-ed25519 {data}\v"), StringComparison.Ordinal);
		Assert.Contains("not valid base64", Problem($"ssh-ed25519 {data}\f"), StringComparison.Ordinal);
	}

	[TestMethod]
	public void The_comment_keeps_its_words_and_its_letters_and_loses_control_characters_and_the_blanks_at_its_ends()
	{
		string data = Convert.ToBase64String(Ed25519Blob());

		Assert.AreEqual("two  words", SshPublicKey.Parse($"ssh-ed25519 {data} two  words").Comment);
		Assert.AreEqual("ýžčř 日本語", SshPublicKey.Parse($"ssh-ed25519 {data} ýžčř 日本語").Comment);
		Assert.AreEqual("a b c", SshPublicKey.Parse($"ssh-ed25519 {data} a\tb\0c").Comment, "control characters become blanks");
		Assert.AreEqual("a b", SshPublicKey.Parse($"ssh-ed25519 {data} \t a\u0001b\u007f ").Comment, "and the blanks at its ends go");
		Assert.AreEqual(string.Empty, SshPublicKey.Parse($"ssh-ed25519 {data}").Comment);
		Assert.AreEqual(string.Empty, SshPublicKey.Parse($"ssh-ed25519 {data}   \t ").Comment);
		Assert.AreEqual(string.Empty, SshPublicKey.Parse($"ssh-ed25519 {data} \t\u0001\u0002 ").Comment, "a comment that is nothing but control characters is no comment");
		Assert.AreEqual("\u00A0padded\u3000", SshPublicKey.Parse($"ssh-ed25519 {data} \u00A0padded\u3000").Comment, "only the blanks of ASCII are cut off");
		Assert.AreEqual($"ssh-ed25519 {data}", SshPublicKey.Parse($"ssh-ed25519 {data} \t").PublicKeyLine);
	}

	[TestMethod]
	public void A_quote_or_a_key_type_in_the_comment_is_a_comment()
	{
		string data = Convert.ToBase64String(Ed25519Blob());
		string comment = $"say \"hi\" ssh-rsa {data}";

		SshPublicKey key = SshPublicKey.Parse($"ssh-ed25519 {data} {comment}");

		Assert.AreEqual(comment, key.Comment);
		Assert.AreEqual($"ssh-ed25519 {data} {comment}", key.PublicKeyLine);
	}

	[TestMethod]
	public void Keys_with_the_same_key_data_are_equal_whatever_their_comments_and_others_are_not()
	{
		string data = Convert.ToBase64String(Ed25519Blob());
		SshPublicKey one = SshPublicKey.Parse($"ssh-ed25519 {data} first");
		SshPublicKey same = SshPublicKey.Parse($"ssh-ed25519 {data} second");
		SshPublicKey other = SshPublicKey.Parse(SshKeyGeneratorTests.SharedKey(SshKeyKind.EcdsaP256).PublicKeyLine);

		Assert.AreEqual(one, same);
		Assert.AreEqual(one.GetHashCode(), same.GetHashCode());
		Assert.AreNotEqual(one.GetHashCode(), other.GetHashCode());
		Assert.IsTrue(one.Equals((object)same));
		Assert.AreNotEqual(one, other);
		Assert.IsFalse(one.Equals(null));
		Assert.IsFalse(one.Equals((object?)null));
		Assert.IsFalse(one.Equals("ssh-ed25519"));
		Assert.AreEqual($"ssh-ed25519 {one.FingerprintSha256}", one.ToString());
	}

	[TestMethod]
	public void Parse_throws_with_the_reason_that_TryParse_gives()
	{
		Assert.ThrowsExactly<ArgumentNullException>(() => SshPublicKey.Parse(null!));

		FormatException refused = Assert.ThrowsExactly<FormatException>(() => SshPublicKey.Parse("ssh-ed25519"));

		Assert.AreEqual(Problem("ssh-ed25519"), refused.Message);
		Assert.AreEqual("There is no key.", Problem(null));
	}

	// ---------------------------------------------------------------------------------------------------- what OpenSSH says

	[TestMethod]
	[DataRow(SshKeyKind.Ed25519)]
	[DataRow(SshKeyKind.Rsa3072)]
	[DataRow(SshKeyKind.Rsa4096)]
	[DataRow(SshKeyKind.EcdsaP256)]
	[DataRow(SshKeyKind.EcdsaP384)]
	[DataRow(SshKeyKind.EcdsaP521)]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task OpenSSH_describes_a_key_of_the_generator_in_the_words_of_the_description(SshKeyKind kind)
	{
		string keygen = Integration.Require(() => ToolLocator.SshKeygen);
		using TempDirectory directory = new("filenq-pubkey");
		SshPublicKey key = SshPublicKey.Parse(SshKeyGeneratorTests.SharedKey(kind).PublicKeyLine);
		string file = directory.Combine("key.pub");
		await File.WriteAllTextAsync(file, key.PublicKeyLine + "\n", TestContext.CancellationToken);

		Assert.AreEqual(await ListAsync(keygen, file), key.Description);
	}

	[TestMethod]
	[DataRow("ed25519", 256, "two words")]
	[DataRow("ed25519", 256, "")]
	[DataRow("rsa", 1024, "the shortest that OpenSSH takes")]
	[DataRow("rsa", 2048, "user@host")]
	[DataRow("rsa", 2049, "an odd size")]
	[DataRow("ecdsa", 256, "p256")]
	[DataRow("ecdsa", 384, "p384")]
	[DataRow("ecdsa", 521, "p521 ýžčř")]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Keys_that_OpenSSH_makes_are_read_and_described_the_way_OpenSSH_describes_them(string type, int bits, string comment)
	{
		string keygen = Integration.Require(() => ToolLocator.SshKeygen);
		using TempDirectory directory = new("filenq-pubkey");
		string path = directory.Combine("made");

		// -b is the size of the modulus for RSA and the curve for ECDSA; Ed25519 has one size.
		List<string> arguments = ["-q", "-t", type, "-N", string.Empty, "-C", comment, "-f", path];

		if (type is not "ed25519")
			arguments.AddRange(["-b", bits.ToString(CultureInfo.InvariantCulture)]);

		_ = await ManagedProcess.RunAsync(keygen, arguments, TimeSpan.FromSeconds(60));

		SshPublicKey key = SshPublicKey.Parse(await File.ReadAllTextAsync(path + ".pub", TestContext.CancellationToken));
		string listing = await ListAsync(keygen, path + ".pub");

		// The size that OpenSSH made is the first word of what it prints about the key. An odd size is made as asked on macOS and one bit short by the OpenSSL of Ubuntu (2048 for 2049).
		int made = int.Parse(listing.Split(' ')[0], CultureInfo.InvariantCulture);

		Assert.AreEqual(made, key.Bits);
		Assert.IsLessThanOrEqualTo(1, Math.Abs(made - bits), listing);
		Assert.AreEqual(comment, key.Comment);
		Assert.AreEqual(listing, key.Description);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_key_without_a_comment_is_described_as_having_none_the_way_OpenSSH_says_it()
	{
		string keygen = Integration.Require(() => ToolLocator.SshKeygen);
		using TempDirectory directory = new("filenq-pubkey");
		string path = directory.Combine("made");

		_ = await ManagedProcess.RunAsync(keygen, ["-q", "-t", "ed25519", "-N", string.Empty, "-C", string.Empty, "-f", path], TimeSpan.FromSeconds(60));

		// -y prints the public key of a private file, with the comment that the file carries: none here.
		string derived = (await ManagedProcess.RunAsync(keygen, ["-y", "-P", string.Empty, "-f", path], TimeSpan.FromSeconds(60))).Trim();
		SshPublicKey key = SshPublicKey.Parse(derived);
		await File.WriteAllTextAsync(directory.Combine("derived.pub"), derived + "\n", TestContext.CancellationToken);

		Assert.AreEqual(string.Empty, key.Comment);
		Assert.AreEqual(derived, key.PublicKeyLine);
		Assert.EndsWith(" no comment (ED25519)", key.Description);
		Assert.AreEqual(await ListAsync(keygen, directory.Combine("derived.pub")), key.Description);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Security_keys_of_both_kinds_are_described_the_way_OpenSSH_describes_them()
	{
		string keygen = Integration.Require(() => ToolLocator.SshKeygen);
		using TempDirectory directory = new("filenq-pubkey");

		// ssh-keygen reads the line of a security key without any device. The point of the ECDSA key must be a real one of the curve, which OpenSSH checks.
		byte[] point = PointOf(SshKeyGeneratorTests.SharedKey(SshKeyKind.EcdsaP256));
		(string Name, byte[] Blob, string Label)[] cases =
		[
			("sk-ssh-ed25519@openssh.com", Cat(Str("sk-ssh-ed25519@openssh.com"), Str(RandomNumberGenerator.GetBytes(32)), Str("ssh:")), "ED25519-SK"),
			("sk-ecdsa-sha2-nistp256@openssh.com", Cat(Str("sk-ecdsa-sha2-nistp256@openssh.com"), Str("nistp256"), Str(point), Str("ssh:demo")), "ECDSA-SK"),
		];

		foreach ((string name, byte[] blob, string label) in cases)
		{
			string line = $"{name} {Convert.ToBase64String(blob)} token@desk";
			string file = directory.Combine(label + ".pub");
			await File.WriteAllTextAsync(file, line + "\n", TestContext.CancellationToken);

			SshPublicKey key = SshPublicKey.Parse(line);

			Assert.AreEqual(label, key.TypeLabel, name);
			Assert.AreEqual(256, key.Bits, name);
			Assert.AreEqual(line, key.PublicKeyLine, name);
			Assert.AreEqual(await ListAsync(keygen, file), key.Description, name);
		}
	}

	// ---------------------------------------------------------------------------------------------------- what is no key

	[TestMethod]
	public void Every_name_of_a_kind_of_key_that_a_file_can_hold_is_known_and_nothing_else_is()
	{
		string[] known =
		[
			"ssh-rsa", "ssh-dss", "ssh-ed25519", "ecdsa-sha2-nistp256", "ecdsa-sha2-nistp384", "ecdsa-sha2-nistp521", "sk-ssh-ed25519@openssh.com", "sk-ecdsa-sha2-nistp256@openssh.com",
			"ssh-rsa-cert-v01@openssh.com", "ssh-ed25519-cert-v01@openssh.com", "ecdsa-sha2-nistp256-cert-v01@openssh.com", "ssh-rsa-cert-v00@openssh.com", "ssh-dss-cert-v00@openssh.com",
		];

		foreach (string name in known)
			Assert.IsTrue(SshPublicKey.IsKeyTypeName(Encoding.ASCII.GetBytes(name)), name);

		string[] unknown =
		[
			string.Empty, "ssh-", "ssh-rsa2", "SSH-RSA", "ssh-rs", "ssh-ed25519 ", "ecdsa-sha2-nistp", "ecdsa-sha2-nistp512", "ecdsa-sha2-nistp256x", "no-pty", "restrict", "command=\"x\"", "sk-ssh-ed25519",
			"sk-ecdsa-sha2-nistp256", "cert-v01@openssh.com", "ssh-rsa-cert-v02@openssh.com", "ssh-rsa-cert-v01@openssh.comx", "AAAAB3NzaC1yc2E=",
		];

		foreach (string name in unknown)
			Assert.IsFalse(SshPublicKey.IsKeyTypeName(Encoding.ASCII.GetBytes(name)), name);
	}

	[TestMethod]
	[DataRow(null, "There is no key.")]
	[DataRow("", "There is no key.")]
	[DataRow("   \t \r\n ", "There is no key.")]
	[DataRow("ssh-ed25519", "key type and the key")]
	[DataRow("ssh-ed25519   ", "key type and the key")]
	[DataRow("ssh-ed25519 not*base64!", "not valid base64")]
	[DataRow("ssh-ed25519 AAAA===", "not valid base64")]
	[DataRow("ssh-ed25519 AAA", "not valid base64")]
	[DataRow("ssh-foo AAAAC3NzaC1lZDI1NTE5AAAAIA==", "kind of key is not supported")]
	[DataRow("ssh-dss AAAAB3NzaC1kc3M=", "DSA keys")]
	[DataRow("ssh-ed25519-cert-v01@openssh.com AAAAIHNzaC1lZDI1NTE5LWNlcnQtdjAxQG9wZW5zc2guY29t", "certificate")]
	[DataRow("ssh-rsa-cert-v00@openssh.com AAAA", "certificate")]
	[DataRow("no-pty ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIA==", "starts with options")]
	[DataRow("from=\"10.0.0.1\",no-pty ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIA==", "starts with options")]
	[DataRow("command=\"echo hi\" ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIA==", "starts with options")]
	[DataRow("restrict ssh-rsa AAAAB3NzaC1yc2E=", "starts with options")]
	[DataRow("command=x AAAAC3NzaC1lZDI1NTE5AAAAIA==", "starts with options")]
	[DataRow("\"quoted AAAAC3NzaC1lZDI1NTE5AAAAIA==", "starts with options")]
	[DataRow("a,b AAAAC3NzaC1lZDI1NTE5AAAAIA==", "starts with options")]
	[DataRow("-----BEGIN OPENSSH PRIVATE KEY-----\nb3BlbnNzaC1rZXktdjE=\n-----END OPENSSH PRIVATE KEY-----\n", "private key")]
	[DataRow("-----BEGIN RSA PRIVATE KEY-----\nMIIE\n-----END RSA PRIVATE KEY-----", "private key")]
	[DataRow("-----BEGIN PUBLIC KEY-----\nMFkw\n-----END PUBLIC KEY-----", "PEM form")]
	[DataRow("---- BEGIN SSH2 PUBLIC KEY ----\nComment: \"x\"\nAAAA\n---- END SSH2 PUBLIC KEY ----", "RFC 4716")]
	public void Text_that_is_no_public_key_line_is_refused_with_a_reason_and_without_a_word_of_it_in_the_reason(string? text, string reason)
	{
		Assert.Contains(reason, Problem(text), StringComparison.Ordinal);

		// The same text with a marker in it: the reason is a sentence of its own and is not made of the text.
		if (text is not null && !text.Contains("BEGIN", StringComparison.Ordinal))
		{
			string marked = text.Replace("ssh-", "ssh-" + Marker, StringComparison.Ordinal) + " " + Marker;

			Assert.DoesNotContain(Marker, Problem(marked), StringComparison.Ordinal);
		}

		if (text is not null && text.Contains("BEGIN", StringComparison.Ordinal))
			Assert.DoesNotContain("AAAA", Problem(text), StringComparison.Ordinal);
	}

	[TestMethod]
	public void A_private_key_is_never_taken_for_a_public_one_and_never_quoted()
	{
		string pem = "-----BEGIN OPENSSH PRIVATE KEY-----\n" + Marker + "\n-----END OPENSSH PRIVATE KEY-----\n";

		string problem = Problem(pem);

		Assert.Contains("private key", problem, StringComparison.Ordinal);
		Assert.DoesNotContain(Marker, problem, StringComparison.Ordinal);

		// Also when it comes with blanks in front, as a paste does.
		Assert.Contains("private key", Problem("  \n" + pem), StringComparison.Ordinal);
	}

	[TestMethod]
	public void More_than_one_line_is_refused_also_when_each_line_is_a_good_key()
	{
		string one = Ed25519Line("one");
		string two = SshKeyGeneratorTests.SharedKey(SshKeyKind.EcdsaP256).PublicKeyLine;

		foreach (string text in new[] { one + "\n" + two, one + "\r\n" + two + "\r\n", one + "\n\n" + two, one + "\r" + two })
		{
			Assert.Contains("more than one line", Problem(text), StringComparison.Ordinal);
		}

		// A line break at the end of the text is what a file has, and nothing more than that.
		_ = Parsed(one + "\n");
	}

	[TestMethod]
	public void A_text_that_is_longer_than_a_public_key_can_be_is_refused_before_it_is_looked_at()
	{
		// OpenSSH reads public keys of at most 16 KiB; the numbers are written out here so that a change of the limit is seen.
		string prefix = $"ssh-ed25519 {Convert.ToBase64String(Ed25519Blob())} ";
		string atLimit = prefix + new string('c', (16 * 1024) - prefix.Length);

		Assert.AreEqual(16 * 1024, atLimit.Length);
		Assert.AreEqual((16 * 1024) - prefix.Length, Parsed(atLimit).Comment.Length, "at the limit itself the text is read");
		Assert.Contains("too long", Problem(atLimit + "c"), StringComparison.Ordinal);
		Assert.Contains("too long", Problem(prefix + new string('c', SshPublicKey.MaxTextLength)), StringComparison.Ordinal);
		Assert.Contains("too long", Problem(new string('x', (16 * 1024) + 1)), StringComparison.Ordinal);
		Assert.Contains("There is no key.", Problem(new string(' ', (16 * 1024) + 1)), StringComparison.Ordinal);
	}

	[TestMethod]
	public void A_key_must_be_the_type_its_line_says_and_built_the_way_the_type_says()
	{
		byte[] ed = Ed25519Blob();
		byte[] ecdsa = Cat(Str("ecdsa-sha2-nistp256"), Str("nistp256"), Str(Point(32)));

		(string Name, string Line)[] refused =
		[
			("the key of another type", Line("ssh-rsa", ed)),
			("an Ed25519 key that is cut short", Line("ssh-ed25519", ed[..^1])),
			("an Ed25519 key with a byte too many", Line("ssh-ed25519", [.. ed, 0])),
			("an Ed25519 key of 31 bytes", Line("ssh-ed25519", Cat(Str("ssh-ed25519"), Str(new byte[31])))),
			("an Ed25519 key of 33 bytes", Line("ssh-ed25519", Cat(Str("ssh-ed25519"), Str(new byte[33])))),
			("nothing after the type", Line("ssh-ed25519", Str("ssh-ed25519"))),
			("a length that reaches beyond the data", Line("ssh-ed25519", Cat(Str("ssh-ed25519"), [0, 0, 0, 40], new byte[32]))),
			("a length of four gigabytes", Line("ssh-ed25519", Cat(Str("ssh-ed25519"), [0xFF, 0xFF, 0xFF, 0xFF], new byte[32]))),
			("a type name that is cut short", Line("ssh-ed25519", [0, 0, 0, 11, 0x73])),
			("a blob of three bytes", Line("ssh-ed25519", [1, 2, 3])),
			("a blob that names another type than its line", Line("ssh-ed25519", Cat(Str("ssh-ed25518"), Str(new byte[32])))),
			("a blob that names a longer type than its line", Line("ssh-ed25519", Cat(Str("ssh-ed25519x"), Str(new byte[32])))),
			("a blob that names a shorter type than its line", Line("ssh-ed25519", Cat(Str("ssh-ed2551"), Str(new byte[32])))),
			("an ECDSA blob that names another type than its line", Line("ecdsa-sha2-nistp256", Cat(Str("ecdsa-sha2-nistp257"), Str("nistp256"), Str(Point(32))))),
			("an ECDSA point that is compressed", Line("ecdsa-sha2-nistp256", Cat(Str("ecdsa-sha2-nistp256"), Str("nistp256"), Str(Point(32, 0x02).AsSpan(0, 33))))),
			("an ECDSA point of the wrong length", Line("ecdsa-sha2-nistp256", Cat(Str("ecdsa-sha2-nistp256"), Str("nistp256"), Str(Point(31))))),
			("an ECDSA point that does not start with 04", Line("ecdsa-sha2-nistp256", Cat(Str("ecdsa-sha2-nistp256"), Str("nistp256"), Str(Point(32, 0x05))))),
			("a curve that is not the one of the type", Line("ecdsa-sha2-nistp256", Cat(Str("ecdsa-sha2-nistp256"), Str("nistp384"), Str(Point(48))))),
			("a point of P-384 on a P-256 key", Line("ecdsa-sha2-nistp256", Cat(Str("ecdsa-sha2-nistp256"), Str("nistp256"), Str(Point(48))))),
			("an ECDSA key with something after the point", Line("ecdsa-sha2-nistp256", [.. ecdsa, 7])),
			("a P-521 key with the point of P-384", Line("ecdsa-sha2-nistp521", Cat(Str("ecdsa-sha2-nistp521"), Str("nistp521"), Str(Point(48))))),
			("a P-384 key with the point of P-256", Line("ecdsa-sha2-nistp384", Cat(Str("ecdsa-sha2-nistp384"), Str("nistp384"), Str(Point(32))))),
			("a P-384 key on the curve of P-521", Line("ecdsa-sha2-nistp384", Cat(Str("ecdsa-sha2-nistp384"), Str("nistp521"), Str(Point(48))))),
			("a P-521 key on the curve of P-384", Line("ecdsa-sha2-nistp521", Cat(Str("ecdsa-sha2-nistp521"), Str("nistp384"), Str(Point(66))))),
			("a P-384 key with something after the point", Line("ecdsa-sha2-nistp384", [.. Cat(Str("ecdsa-sha2-nistp384"), Str("nistp384"), Str(Point(48))), 7])),
			("a P-521 key with something after the point", Line("ecdsa-sha2-nistp521", [.. Cat(Str("ecdsa-sha2-nistp521"), Str("nistp521"), Str(Point(66))), 7])),
			("a P-384 key with a point that is compressed", Line("ecdsa-sha2-nistp384", Cat(Str("ecdsa-sha2-nistp384"), Str("nistp384"), Str(Point(48, 0x03).AsSpan(0, 49))))),
			("a P-521 key with a point that does not start with 04", Line("ecdsa-sha2-nistp521", Cat(Str("ecdsa-sha2-nistp521"), Str("nistp521"), Str(Point(66, 0x05))))),
			("a security key without an application", Line("sk-ssh-ed25519@openssh.com", Cat(Str("sk-ssh-ed25519@openssh.com"), Str(new byte[32])))),
			("a security key with an empty application", Line("sk-ssh-ed25519@openssh.com", Cat(Str("sk-ssh-ed25519@openssh.com"), Str(new byte[32]), Str(string.Empty)))),
			("an ECDSA security key with something after the application", Line("sk-ecdsa-sha2-nistp256@openssh.com", Cat(Str("sk-ecdsa-sha2-nistp256@openssh.com"), Str("nistp256"), Str(Point(32)), Str("ssh:"), [1]))),
			("an ECDSA security key with an empty application", Line("sk-ecdsa-sha2-nistp256@openssh.com", Cat(Str("sk-ecdsa-sha2-nistp256@openssh.com"), Str("nistp256"), Str(Point(32)), Str(string.Empty)))),
			("an ECDSA security key with an application of more than 1024 bytes", Line("sk-ecdsa-sha2-nistp256@openssh.com", Cat(Str("sk-ecdsa-sha2-nistp256@openssh.com"), Str("nistp256"), Str(Point(32)), Str(new string('a', 1025))))),
			("a security key with something after the application", Line("sk-ssh-ed25519@openssh.com", Cat(Str("sk-ssh-ed25519@openssh.com"), Str(new byte[32]), Str("ssh:"), [1]))),
			("a security key of 16 bytes", Line("sk-ssh-ed25519@openssh.com", Cat(Str("sk-ssh-ed25519@openssh.com"), Str(new byte[16]), Str("ssh:")))),
			("an ECDSA security key on P-384", Line("sk-ecdsa-sha2-nistp256@openssh.com", Cat(Str("sk-ecdsa-sha2-nistp256@openssh.com"), Str("nistp384"), Str(Point(48)), Str("ssh:")))),
			("an ECDSA security key without an application", Line("sk-ecdsa-sha2-nistp256@openssh.com", Cat(Str("sk-ecdsa-sha2-nistp256@openssh.com"), Str("nistp256"), Str(Point(32))))),
			("an application of more than 1024 bytes", Line("sk-ssh-ed25519@openssh.com", Cat(Str("sk-ssh-ed25519@openssh.com"), Str(new byte[32]), Str(new string('a', 1025))))),
		];

		foreach ((string name, string line) in refused)
			Assert.Contains("damaged", Problem(line), StringComparison.Ordinal, name);

		// What is built the same way and is right is read: the cases above are refused for what is wrong in them.
		_ = Parsed(Line("ecdsa-sha2-nistp256", ecdsa));
		_ = Parsed(Line("sk-ssh-ed25519@openssh.com", Cat(Str("sk-ssh-ed25519@openssh.com"), Str(new byte[32]), Str(new string('a', 1024)))));
		Assert.AreEqual(521, Parsed(Line("ecdsa-sha2-nistp521", Cat(Str("ecdsa-sha2-nistp521"), Str("nistp521"), Str(Point(66))))).Bits);
	}

	[TestMethod]
	[DataRow(1024)]
	[DataRow(1025)]
	[DataRow(1031)]
	[DataRow(1032)]
	[DataRow(1033)]
	[DataRow(2047)]
	[DataRow(2048)]
	[DataRow(3071)]
	[DataRow(4096)]
	[DataRow(8192)]
	[DataRow(16384)]
	public void An_RSA_key_has_the_size_of_its_modulus_between_1024_and_16384_bits(int bits)
	{
		SshPublicKey key = SshPublicKey.Parse(Line("ssh-rsa", RsaBlob(65537, Modulus(bits))));

		Assert.AreEqual(bits, key.Bits);
		Assert.AreEqual("RSA", key.TypeLabel);
	}

	[TestMethod]
	[DataRow(1)]
	[DataRow(8)]
	[DataRow(512)]
	[DataRow(1023)]
	[DataRow(16385)]
	[DataRow(20000)]
	public void An_RSA_key_outside_the_sizes_that_OpenSSH_takes_is_refused_and_the_size_is_in_the_reason(int bits)
	{
		Assert.Contains("between 1024 and 16384 bits", Problem(Line("ssh-rsa", RsaBlob(65537, Modulus(bits)))), StringComparison.Ordinal);
	}

	[TestMethod]
	public void An_RSA_key_with_a_number_that_is_not_written_the_way_the_protocol_writes_it_is_refused()
	{
		byte[] e = Mpint(65537);
		byte[] n = Mpint(Modulus(2048));
		byte[] type = Str("ssh-rsa");

		(string Name, byte[] Blob)[] refused =
		[
			("a negative modulus (the high bit is set, and no zero is in front)", Cat(type, Str(e), Str(n.AsSpan(1)))),
			("a modulus with a zero in front that it needs no zero for", Cat(type, Str(e), Str([0x00, 0x7F, .. n.AsSpan(2)]))),
			("a modulus of nothing", Cat(type, Str(e), Str([]))),
			("a modulus of zero", Cat(type, Str(e), Str([0]))),
			("an exponent of nothing", Cat(type, Str([]), Str(n))),
			("an exponent of zero", Cat(type, Str([0]), Str(n))),
			("a negative exponent", Cat(type, Str([0x80, 1]), Str(n))),
			("an exponent of more than 512 bytes", Cat(type, Str([.. new byte[1], .. Enumerable.Repeat((byte)0xFF, 512)]), Str(n))),
			("a key without a modulus", Cat(type, Str(e))),
			("something after the modulus", Cat(type, Str(e), Str(n), [9])),
			("a blob that names another type than its line", Cat(Str("ssh-rsb"), Str(e), Str(n))),
		];

		foreach ((string name, byte[] blob) in refused)
			Assert.Contains("damaged", Problem(Line("ssh-rsa", blob)), StringComparison.Ordinal, name);

		// The exponent of 512 bytes is the longest that is read.
		byte[] longest = [0x01, .. new byte[511]];
		_ = Parsed(Line("ssh-rsa", Cat(type, Str(longest), Str(n))));
	}

	[TestMethod]
	public void Base64_that_decodes_to_the_key_in_more_than_one_way_is_read_only_in_its_one_canonical_way()
	{
		// An ECDSA P-256 blob is 104 bytes: the base64 text ends in a padded group whose last letter has two bits that must be zero. Another letter with the same first
		// four bits decodes to the same bytes in .NET, but it is not the text of this key, and OpenSSH does not read it.
		SshPublicKey key = SshPublicKey.Parse(SshKeyGeneratorTests.SharedKey(SshKeyKind.EcdsaP256).PublicKeyLine);
		string data = Convert.ToBase64String(key.AsSpan());
		Assert.EndsWith("=", data);

		const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
		int last = alphabet.IndexOf(data[^2]);
		string spoiled = data[..^2] + alphabet[last + 1] + "=";

		Assert.IsTrue(Convert.TryFromBase64String(spoiled, new byte[200], out _), "the premise: this text decodes in .NET");
		Assert.Contains("not valid base64", Problem($"ecdsa-sha2-nistp256 {spoiled}"), StringComparison.Ordinal);
		_ = Parsed($"ecdsa-sha2-nistp256 {data}");
	}

	[TestMethod]
	public void Blanks_inside_the_base64_cut_the_key_off_and_leave_the_rest_for_the_comment()
	{
		string data = Convert.ToBase64String(Ed25519Blob());
		string cut = $"ssh-ed25519 {data[..21]} {data[21..]} comment";

		Assert.Contains("not valid base64", Problem(cut), StringComparison.Ordinal);
	}

	// ---------------------------------------------------------------------------------------------------- helpers

	/// <summary>The reason that the text is refused with; fails when the text is read after all.</summary>
	private static string Problem(string? text)
	{
		Assert.IsFalse(SshPublicKey.TryParse(text, out SshPublicKey? key, out string? problem), "the text must be refused");
		Assert.IsNull(key);
		Assert.IsNotNull(problem);

		return problem;
	}

	/// <summary>The key of the text; fails when the text is refused.</summary>
	private static SshPublicKey Parsed(string text)
	{
		Assert.IsTrue(SshPublicKey.TryParse(text, out SshPublicKey? key, out string? problem), problem);
		Assert.IsNotNull(key);

		return key;
	}

	private static string Ed25519Line(string comment)
		=> $"ssh-ed25519 {Convert.ToBase64String(Ed25519Blob())} {comment}";

	private static byte[] Ed25519Blob()
		=> Cat(Str("ssh-ed25519"), Str(Enumerable.Range(1, 32).Select(static i => (byte)i).ToArray()));

	private static string Line(string algorithm, byte[] blob)
		=> $"{algorithm} {Convert.ToBase64String(blob)}";

	private static byte[] RsaBlob(BigInteger exponent, BigInteger modulus)
		=> Cat(Str("ssh-rsa"), Str(Mpint(exponent)), Str(Mpint(modulus)));

	/// <summary>A number of exactly <paramref name="bits"/> bits, so that the size of the modulus is known without making a real key.</summary>
	private static BigInteger Modulus(int bits)
		=> (BigInteger.One << (bits - 1)) | 1;

	/// <summary>The number as a protocol writes an <c>mpint</c>: big-endian, the fewest bytes, a zero in front when the high bit would else say negative.</summary>
	private static byte[] Mpint(BigInteger value)
		=> value.ToByteArray(isUnsigned: false, isBigEndian: true);

	/// <summary>An uncompressed point of the size of a curve whose coordinates are <paramref name="coordinateBytes"/> long. The numbers are not on any curve: only the shape is.</summary>
	private static byte[] Point(int coordinateBytes, byte first = 0x04)
		=> [first, .. Enumerable.Repeat((byte)0x11, 2 * coordinateBytes)];

	/// <summary>The point of a generated ECDSA key, taken out of its blob by reading its three strings.</summary>
	private static byte[] PointOf(GeneratedSshKey key)
	{
		byte[] blob = key.PublicBlob.ToArray();
		int position = 0;

		// The type and the name of the curve come first.
		for (int i = 0; i < 2; i++)
			position += 4 + (int)BinaryPrimitives.ReadUInt32BigEndian(blob.AsSpan(position));

		int pointLength = (int)BinaryPrimitives.ReadUInt32BigEndian(blob.AsSpan(position));

		return blob[(position + 4)..(position + 4 + pointLength)];
	}

	private static byte[] Str(string text)
		=> Str(Encoding.ASCII.GetBytes(text));

	private static byte[] Str(ReadOnlySpan<byte> value)
	{
		byte[] result = new byte[4 + value.Length];
		BinaryPrimitives.WriteUInt32BigEndian(result, (uint)value.Length);
		value.CopyTo(result.AsSpan(4));

		return result;
	}

	private static byte[] Cat(params byte[][] parts)
		=> [.. parts.SelectMany(static part => part)];

	private static async Task<string> ListAsync(string keygen, string file)
		=> (await ManagedProcess.RunAsync(keygen, ["-l", "-E", "sha256", "-f", file], TimeSpan.FromSeconds(60)).ConfigureAwait(false)).Trim();
}
