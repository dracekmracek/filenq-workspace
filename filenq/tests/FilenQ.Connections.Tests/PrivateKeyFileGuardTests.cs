// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Formats.Asn1;
using System.Globalization;
using System.Text;
using FilenQ.Connections.Keys;
using FilenQ.Connections.Ssh;
using FilenQ.Connections.Tests.Keys;
using FilenQ.TestSupport;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace FilenQ.Connections.Tests;

/// <summary>
/// What a private key file may ask of this computer (<c>docs/KNOWN_LIMITATIONS.md</c>, G14): its size, and the cost of the key derivation that a PuTTY version 3 file and an OpenSSH file
/// name for themselves. The guard is pure, so the tests give it files and the numbers that stand in them, at the limit and one past it, and no server and no key derivation runs.
/// </summary>
[TestClass]
public sealed class PrivateKeyFileGuardTests
{
	private const string Passphrase = "a passphrase for the guard tests";

	[TestMethod]
	public void A_key_file_of_the_largest_size_that_is_allowed_is_read_whole()
	{
		using TempDirectory directory = new("filenq-guard");
		byte[] content = new byte[PrivateKeyFileGuard.MaxFileBytes];
		new Random(7).NextBytes(content);
		string path = Path.Combine(directory.Path, "largest.key");
		File.WriteAllBytes(path, content);

		CollectionAssert.AreEqual(content, PrivateKeyFileGuard.ReadFile(path));
	}

	[TestMethod]
	public void A_file_one_byte_larger_is_refused_as_an_unusable_key_that_names_the_file_and_not_the_folder()
	{
		using TempDirectory directory = new("filenq-guard");
		string path = Path.Combine(directory.Path, "too-large.key");
		File.WriteAllBytes(path, new byte[PrivateKeyFileGuard.MaxFileBytes + 1]);

		SshConnectionFailedException failure = Assert.Throws<SshConnectionFailedException>(() => PrivateKeyFileGuard.ReadFile(path));

		Assert.AreEqual(SshConnectionFailureReason.KeyLoadFailed, failure.Reason);
		Assert.Contains("'too-large.key'", failure.Message);
		Assert.Contains(PrivateKeyFileGuard.MaxFileBytes.ToString(CultureInfo.InvariantCulture), failure.Message);
		Assert.Contains("so it is not a key", failure.Message);
		Assert.DoesNotContain(directory.Path, failure.Message);
	}

	[TestMethod]
	public void An_empty_file_is_read_as_nothing_and_is_left_to_ssh_net_to_refuse()
	{
		using TempDirectory directory = new("filenq-guard");
		string path = Path.Combine(directory.Path, "empty.key");
		File.WriteAllBytes(path, []);

		Assert.IsEmpty(PrivateKeyFileGuard.ReadFile(path));
		Assert.IsNull(PrivateKeyFileGuard.FindExcessiveCost([]));
	}

	[TestMethod]
	public void A_key_file_that_another_reader_holds_open_can_be_read()
	{
		using TempDirectory directory = new("filenq-guard");
		byte[] content = [1, 2, 3, 4, 5];
		string path = Path.Combine(directory.Path, "shared.key");
		File.WriteAllBytes(path, content);

		using FileStream other = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);

		CollectionAssert.AreEqual(content, PrivateKeyFileGuard.ReadFile(path));
	}

	[TestMethod]
	public void A_file_that_is_not_there_is_a_file_not_found()
	{
		using TempDirectory directory = new("filenq-guard");

		_ = Assert.Throws<FileNotFoundException>(() => PrivateKeyFileGuard.ReadFile(Path.Combine(directory.Path, "none.key")));
		_ = Assert.Throws<DirectoryNotFoundException>(() => PrivateKeyFileGuard.ReadFile(Path.Combine(directory.Path, "no-folder", "none.key")));
	}

	// What the test writer writes by default (8 MiB, 13 passes, one lane) and the limits, one on each side.
	[TestMethod]
	[DataRow("8192", "13", "1", null)]
	[DataRow("1048576", "1", "1", null)]
	[DataRow("1048577", "1", "1", "KiB of memory")]
	[DataRow("18446744073709551616", "1", "1", "18446744073709551615 KiB of memory")]
	[DataRow("1048576", "16", "1", null)]
	[DataRow("1048576", "17", "1", "17 passes over 1048576 KiB")]
	[DataRow("1024", "16384", "1", null)]
	[DataRow("1024", "16385", "1", "16385 passes over 1024 KiB")]
	[DataRow("1", "16777216", "1", null)]
	[DataRow("1", "16777217", "1", "16777217 passes over 1 KiB")]
	[DataRow("8192", "18446744073709551615", "1", "18446744073709551615 passes over 8192 KiB")]
	[DataRow("8192", "18446744073709551616", "1", "18446744073709551615 passes over 8192 KiB")]
	[DataRow("8192", "2251799813685248", "1", "passes over 8192 KiB")]
	[DataRow("1024", "18014398509481984", "1", "passes over 1024 KiB")]
	[DataRow("8192", "13", "64", null)]
	[DataRow("8192", "13", "65", "65 lanes")]
	[DataRow("8192", "13", "99999999999999999999999", "18446744073709551615 lanes")]
	[DataRow("0", "99999999999", "1", null)]
	public void The_cost_that_a_putty_file_names_is_refused_when_it_is_past_the_limits(string memory, string passes, string lanes, string? refusal)
	{
		string? found = PrivateKeyFileGuard.FindExcessiveCost(PuttyFile(memory, passes, lanes));

		if (refusal is null)
			Assert.IsNull(found);
		else
			Assert.Contains(refusal, found ?? string.Empty);
	}

	[TestMethod]
	public void Windows_line_breaks_in_a_putty_file_make_no_difference()
	{
		Assert.IsNull(PrivateKeyFileGuard.FindExcessiveCost(PuttyFile("8192", "13", "1", "\r\n")));
		Assert.Contains("KiB of memory", PrivateKeyFileGuard.FindExcessiveCost(PuttyFile("2097152", "13", "1", "\r\n")) ?? string.Empty);
	}

	[TestMethod]
	public void A_putty_file_of_version_2_has_no_derivation_to_ask_for_anything()
	{
		Assert.IsNull(PrivateKeyFileGuard.FindExcessiveCost(PuttyFile("99999999999", "99999999999", "99999999999", version: "2")));
	}

	[TestMethod]
	[DataRow("Argon2-Memory: 99999999999")]
	[DataRow("Argon2-Passes: 99999999999")]
	[DataRow("Argon2-Parallelism: 99999999999")]
	public void The_largest_number_counts_wherever_it_stands_so_that_a_file_cannot_show_two_sets(string line)
	{
		// In a comment, in front of the real lines: SSH.NET may read the one that this guard does not.
		string commented = Encoding.UTF8.GetString(PuttyFile("8192", "13", "1")).Replace("Comment: guard", $"Comment: {line}", StringComparison.Ordinal);

		Assert.IsNotNull(PrivateKeyFileGuard.FindExcessiveCost(Encoding.UTF8.GetBytes(commented)));

		// And the other way round: the real line asks for too much and an earlier one for little.
		string doubled = Encoding.UTF8.GetString(PuttyFile("99999999999", "13", "1")).Replace("Comment: guard", "Comment: Argon2-Memory: 1", StringComparison.Ordinal);

		Assert.IsNotNull(PrivateKeyFileGuard.FindExcessiveCost(Encoding.UTF8.GetBytes(doubled)));
	}

	[TestMethod]
	[DataRow("abc")]
	[DataRow("")]
	[DataRow("-5")]
	[DataRow(".5")]
	[DataRow("0x2000")]
	[DataRow("\u0663\u0664")]
	public void Numbers_that_are_no_numbers_are_left_to_ssh_net_to_refuse(string value)
	{
		Assert.IsNull(PrivateKeyFileGuard.FindExcessiveCost(PuttyFile(value, value, value)));
	}

	[TestMethod]
	public void A_number_is_read_up_to_the_first_character_that_is_not_a_digit_as_ssh_net_reads_it()
	{
		Assert.IsNull(PrivateKeyFileGuard.FindExcessiveCost(PuttyFile("8192.5", "13", "1")));
		Assert.IsNotNull(PrivateKeyFileGuard.FindExcessiveCost(PuttyFile("2097152.5", "13", "1")));
	}

	[TestMethod]
	public void A_label_without_a_number_does_not_end_the_search_and_does_not_fail_at_the_end_of_the_text()
	{
		string earlier = Encoding.UTF8.GetString(PuttyFile("99999999999", "13", "1")).Replace("Comment: guard", "Comment: Argon2-Memory: none", StringComparison.Ordinal);

		Assert.IsNotNull(PrivateKeyFileGuard.FindExcessiveCost(Encoding.UTF8.GetBytes(earlier)));
		Assert.IsNull(PrivateKeyFileGuard.FindExcessiveCost([.. PuttyFile("8192", "13", "1"), .. "Argon2-Memory:"u8, .. "Argon2-Passes: "u8]));
	}

	[TestMethod]
	public void A_text_that_is_no_key_asks_for_nothing()
	{
		Assert.IsNull(PrivateKeyFileGuard.FindExcessiveCost("just some text, Argon2-Memory: 99999999999"u8));
		Assert.IsNull(PrivateKeyFileGuard.FindExcessiveCost(new byte[] { 0, 1, 2, 255, 254 }));
		Assert.IsNull(PrivateKeyFileGuard.FindExcessiveCost(Encoding.Unicode.GetBytes("-----BEGIN OPENSSH PRIVATE KEY-----\nAAAA\n-----END OPENSSH PRIVATE KEY-----\n")));
		Assert.IsNull(PrivateKeyFileGuard.FindExcessiveCost("-----BEGIN RSA PRIVATE KEY-----\nProc-Type: 4,ENCRYPTED\n-----END RSA PRIVATE KEY-----\n"u8));
	}

	// The key is made once and its rounds are written into the container again: the section is not encrypted again, which the guard does not read.
	[TestMethod]
	[DataRow(0u, null)]
	[DataRow(1u, null)]
	[DataRow(16u, null)]
	[DataRow(1000u, null)]
	[DataRow(1001u, "1001 rounds of bcrypt")]
	[DataRow(2147483648u, "2147483648 rounds of bcrypt")]
	[DataRow(4294967295u, "4294967295 rounds of bcrypt")]
	public void The_rounds_of_bcrypt_that_an_openssh_file_names_are_refused_when_they_are_past_the_limit(uint rounds, string? refusal)
	{
		byte[] file = OpenSshKeyEdit.WithBcryptRounds(EncryptedOpenSshKey(), rounds);

		string? found = PrivateKeyFileGuard.FindExcessiveCost(file);

		if (refusal is null)
			Assert.IsNull(found);
		else
			Assert.Contains(refusal, found ?? string.Empty);
	}

	[TestMethod]
	public void An_openssh_file_without_a_derivation_asks_for_nothing()
	{
		Assert.IsNull(PrivateKeyFileGuard.FindExcessiveCost(SshKeyGeneratorTests.SharedKey(SshKeyKind.Ed25519).ExportPrivateKey()));
	}

	[TestMethod]
	public void A_hostile_key_behind_a_harmless_one_is_found_in_either_order()
	{
		byte[] harmless = OpenSshKeyEdit.WithBcryptRounds(EncryptedOpenSshKey(), 16);
		byte[] hostile = OpenSshKeyEdit.WithBcryptRounds(EncryptedOpenSshKey(), 4294967295);

		Assert.IsNotNull(PrivateKeyFileGuard.FindExcessiveCost([.. harmless, .. hostile]));
		Assert.IsNotNull(PrivateKeyFileGuard.FindExcessiveCost([.. hostile, .. harmless]));
		Assert.IsNull(PrivateKeyFileGuard.FindExcessiveCost([.. harmless, .. harmless]));
	}

	[TestMethod]
	public void An_openssh_file_with_another_derivation_than_bcrypt_asks_for_no_rounds()
	{
		Assert.IsNull(PrivateKeyFileGuard.FindExcessiveCost(OpenSshKeyEdit.WithBcryptRounds(EncryptedOpenSshKey(), 4294967295, kdfName: "argon2")));
		Assert.IsNotNull(PrivateKeyFileGuard.FindExcessiveCost(OpenSshKeyEdit.WithBcryptRounds(EncryptedOpenSshKey(), 4294967295, kdfName: "bcrypt")));
	}

	[TestMethod]
	public void An_openssh_file_that_cannot_be_read_as_one_is_left_to_ssh_net_to_refuse()
	{
		string armored = Encoding.UTF8.GetString(OpenSshKeyEdit.WithBcryptRounds(EncryptedOpenSshKey(), 4294967295));
		string[] lines = armored.TrimEnd('\n').Split('\n');

		// A character that is not base 64 in the body.
		lines[1] = "!" + lines[1][1..];
		Assert.IsNull(PrivateKeyFileGuard.FindExcessiveCost(Encoding.UTF8.GetBytes(string.Join('\n', lines))));

		// A body that stops before the derivation is named, with and without a footer.
		byte[] container = Convert.FromBase64String(string.Concat(armored.TrimEnd('\n').Split('\n')[1..^1]));
		Assert.IsNull(PrivateKeyFileGuard.FindExcessiveCost(OpenSshKeyEdit.Armor(container[..30])));
		Assert.IsNull(PrivateKeyFileGuard.FindExcessiveCost(Encoding.UTF8.GetBytes("-----BEGIN OPENSSH PRIVATE KEY-----\n" + Convert.ToBase64String(container[..30]))));

		// A container with another magic.
		byte[] other = (byte[])container.Clone();
		other[0] = (byte)'x';
		Assert.IsNull(PrivateKeyFileGuard.FindExcessiveCost(OpenSshKeyEdit.Armor(other)));
	}

	[TestMethod]
	public void An_openssh_file_without_a_footer_is_read_to_its_end()
	{
		string armored = Encoding.UTF8.GetString(OpenSshKeyEdit.WithBcryptRounds(EncryptedOpenSshKey(), 4294967295));
		string withoutFooter = armored[..armored.IndexOf("-----END", StringComparison.Ordinal)];

		Assert.IsNotNull(PrivateKeyFileGuard.FindExcessiveCost(Encoding.UTF8.GetBytes(withoutFooter)));
	}

	// SSH.NET reads the salt and the rounds from the container after the length of the options, and reads them when that length, as a signed number, is above zero: it does not cut the
	// options out by their length. The guard reads the same fields in the same places.
	[TestMethod]
	[DataRow(1u, true)]
	[DataRow(24u, true)]
	[DataRow(2147483647u, true)]
	[DataRow(0u, false)]
	[DataRow(2147483648u, false)]
	[DataRow(4294967295u, false)]
	public void The_options_of_the_derivation_are_read_where_ssh_net_reads_them(uint declaredLength, bool refused)
	{
		byte[] file = OpenSshKeyEdit.Armor(OpenSshKeyEdit.ContainerWithBcryptRounds(EncryptedOpenSshKey(), 4294967295, declaredOptionsLength: declaredLength));

		string? found = PrivateKeyFileGuard.FindExcessiveCost(file);

		if (refused)
			Assert.Contains("4294967295 rounds of bcrypt", found ?? string.Empty);
		else
			Assert.IsNull(found);
	}

	// The other half of the proof that the guard may say nothing for those lengths: SSH.NET takes what follows for other fields and stops at the first of them that is wrong, without a derivation.
	[TestMethod]
	[DataRow(0u)]
	[DataRow(2147483648u)]
	[DataRow(4294967295u)]
	public void SSH_NET_reads_no_options_when_their_length_is_not_above_zero_and_refuses_the_key_at_once(uint declaredLength)
	{
		byte[] file = OpenSshKeyEdit.Armor(OpenSshKeyEdit.ContainerWithBcryptRounds(EncryptedOpenSshKey(), 2, declaredOptionsLength: declaredLength));
		using MemoryStream stream = new(file, writable: false);

		_ = Assert.Throws<SshException>(() => new PrivateKeyFile(stream, Passphrase));
	}

	// Text that uses all 64 characters of base 64 and every kind of padding, so that a container is read to its end whatever its characters are. The cipher name is of the length that puts the salt on
	// a boundary of three bytes, so that the salt of the test is the base 64 text "++++////".
	[TestMethod]
	[DataRow(0, 0)]
	[DataRow(1, 2)]
	[DataRow(2, 1)]
	public void A_container_that_uses_every_kind_of_character_of_base_64_is_read_to_its_end(int extraBytes, int padding)
	{
		byte[] container = new SshWireWriter()
			.WriteRaw("openssh-key-v1\0"u8)
			.WriteString("aes256-ctr!")
			.WriteString("bcrypt")
			.WriteString(new SshWireWriter().WriteString([0xFB, 0xEF, 0xBE, 0xFF, 0xFF, 0xFF]).WriteUInt32(4294967295).ToArray())
			.WriteUInt32(1)
			.WriteString(new byte[extraBytes])
			.ToArray();
		string base64 = Convert.ToBase64String(container);

		Assert.Contains("++++////", base64);
		Assert.AreEqual(padding, base64.Count(static character => character == '='), "the padding of the data of this test");
		Assert.Contains("4294967295 rounds of bcrypt", PrivateKeyFileGuard.FindExcessiveCost(OpenSshKeyEdit.Armor(container)) ?? string.Empty);
	}

	[TestMethod]
	public void A_container_that_ends_right_after_the_rounds_is_read_as_far_as_the_rounds()
	{
		byte[] container = new SshWireWriter()
			.WriteRaw("openssh-key-v1\0"u8)
			.WriteString("aes256-ctr")
			.WriteString("bcrypt")
			.WriteString(new SshWireWriter().WriteString(new byte[16]).WriteUInt32(4294967295).ToArray())
			.ToArray();

		Assert.Contains("4294967295 rounds of bcrypt", PrivateKeyFileGuard.FindExcessiveCost(OpenSshKeyEdit.Armor(container)) ?? string.Empty);
		Assert.IsNull(PrivateKeyFileGuard.FindExcessiveCost(OpenSshKeyEdit.Armor(container[..^1])), "one byte short of the rounds");
	}

	[TestMethod]
	public void A_text_that_is_the_start_of_a_container_only_when_the_case_is_ignored_is_not_one()
	{
		byte[] container = OpenSshKeyEdit.ContainerWithBcryptRounds(EncryptedOpenSshKey(), 4000000000);
		byte[] lookalike = Convert.FromBase64String("B3BLBNNZAC1RZXKTDJEA");
		Assert.HasCount(15, lookalike);
		lookalike.CopyTo(container, 0);

		Assert.IsNull(PrivateKeyFileGuard.FindExcessiveCost(OpenSshKeyEdit.Armor(container)), "SSH.NET refuses this file for its magic, and the guard has nothing to look at");
	}

	// The bound catches a reading that does not end. It does not tell a reading that looks at every character once from one that looks again from the next start (which costs about half a second
	// for this file on the Mac of the tests), because a bound that separates the two would fail on a slow runner as well.
	[TestMethod]
	public void A_file_that_is_nothing_but_starts_of_containers_is_read_to_its_end_and_holds_nothing_to_refuse()
	{
		byte[] file = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("b3BlbnNzaC1rZXktdjEA", 12000)));
		Assert.IsLessThan(PrivateKeyFileGuard.MaxFileBytes, file.Length, "the file is within what a key file may be");

		long started = Stopwatch.GetTimestamp();
		string? excess = PrivateKeyFileGuard.FindExcessiveCost(file);
		TimeSpan elapsed = Stopwatch.GetElapsedTime(started);

		Assert.IsNull(excess);
		Assert.IsLessThan(TimeSpan.FromSeconds(5), elapsed, "the reading ends");
	}

	private static IEnumerable<object[]> PassphraseCauseCases
	{
		get
		{
			string pkcs8 = "-----BEGIN ENCRYPTED PRIVATE KEY-----\nMIIFHDBOBgkqhkiG9w0BBQ0wQTApBgkqhkiG9w0BBQwwHAQI\n-----END ENCRYPTED PRIVATE KEY-----\n";
			string pkcs8Plain = "-----BEGIN PRIVATE KEY-----\nMIIFHDBOBgkqhkiG9w0BBQ0wQTApBgkqhkiG9w0BBQwwHAQI\n-----END PRIVATE KEY-----\n";
			string openssh = Encoding.ASCII.GetString(OpenSshKeyEdit.Armor(OpenSshKeyEdit.ContainerWithBcryptRounds(EncryptedOpenSshKey(), 16)));
			string putty = "PuTTY-User-Key-File-3: ssh-ed25519\nEncryption: aes256-cbc\nComment: x\n";

			yield return new object[] { "encrypted PKCS#8, an exception of a parser of garbage", pkcs8, typeof(ArgumentException), true };
			yield return new object[] { "encrypted PKCS#8, an exception of any other kind", pkcs8, typeof(InvalidOperationException), true };
			yield return new object[] { "encrypted PKCS#8, what SSH.NET says of a key that is not RSA", pkcs8, typeof(AsnContentException), false };
			yield return new object[] { "encrypted PEM of an RSA key, garbage read as DER", PemText("RSA PRIVATE KEY", encrypted: true), typeof(AsnContentException), true };
			yield return new object[] { "encrypted PEM of an RSA key, any other exception", PemText("RSA PRIVATE KEY", encrypted: true), typeof(ArgumentException), true };
			yield return new object[] { "encrypted PEM of a DSA key, garbage read as DER", PemText("DSA PRIVATE KEY", encrypted: true), typeof(AsnContentException), true };
			yield return new object[] { "encrypted PEM of an EC key, what SSH.NET says of an ECDSA key", PemText("EC PRIVATE KEY", encrypted: true), typeof(AsnContentException), false };
			yield return new object[] { "encrypted PEM of an EC key, any other exception", PemText("EC PRIVATE KEY", encrypted: true), typeof(ArgumentException), true };
			yield return new object[] { "encrypted PEM of a key that is named EC PRIVATE KEY in another case, which SSH.NET does not read as one", PemText("ec private key", encrypted: true), typeof(AsnContentException), true };
			yield return new object[] { "PEM that is not encrypted", PemText("RSA PRIVATE KEY", encrypted: false), typeof(ArgumentException), false };
			yield return new object[] { "PEM that is not encrypted, garbage read as DER", PemText("RSA PRIVATE KEY", encrypted: false), typeof(AsnContentException), false };
			yield return new object[] { "PKCS#8 that is not encrypted", pkcs8Plain, typeof(ArgumentException), false };
			yield return new object[] { "OpenSSH, which tells a wrong passphrase itself", openssh, typeof(ArgumentException), false };
			yield return new object[] { "PuTTY, which tells a wrong passphrase itself", putty, typeof(ArgumentException), false };
			yield return new object[] { "the marker of PKCS#8 in another case, which SSH.NET does not read as one", pkcs8.ToLowerInvariant(), typeof(ArgumentException), false };
			yield return new object[] { "the marker of PEM in another case, which SSH.NET does not read as one", PemText("RSA PRIVATE KEY", encrypted: true).ToLowerInvariant(), typeof(ArgumentException), false };
			yield return new object[] { "text that is no key", "this is not a key", typeof(ArgumentException), false };
			yield return new object[] { "nothing", string.Empty, typeof(ArgumentException), false };
		}
	}

	[TestMethod]
	[DynamicData(nameof(PassphraseCauseCases))]
	public void A_failure_may_be_about_the_passphrase_when_the_text_says_that_the_file_is_one_whose_wrong_passphrase_ssh_net_cannot_tell_from_damage(string description, string text, Type failureType, bool expected)
	{
		Exception failure = (Exception)Activator.CreateInstance(failureType)!;

		Assert.AreEqual(expected, PrivateKeyFileGuard.PassphraseMayBeTheCause(Encoding.UTF8.GetBytes(text), failure), description);
	}

	[TestMethod]
	public void The_text_for_the_passphrase_is_read_as_ssh_net_reads_it_and_a_null_failure_is_refused()
	{
		string pkcs8 = "-----BEGIN ENCRYPTED PRIVATE KEY-----\nMIIFHDBOBgkqhkiG9w0BBQ0wQTApBgkqhkiG9w0BBQwwHAQI\n-----END ENCRYPTED PRIVATE KEY-----\n";

		foreach (Encoding encoding in new Encoding[] { new UTF8Encoding(true), Encoding.Unicode, Encoding.BigEndianUnicode, Encoding.UTF32 })
		{
			byte[] file = [.. encoding.GetPreamble(), .. encoding.GetBytes(pkcs8)];

			Assert.IsTrue(PrivateKeyFileGuard.PassphraseMayBeTheCause(file, new ArgumentException()), encoding.WebName);
		}

		_ = Assert.ThrowsExactly<ArgumentNullException>(() => PrivateKeyFileGuard.PassphraseMayBeTheCause([], null!));
	}

	private static string PemText(string name, bool encrypted)
		=> $"-----BEGIN {name}-----\n" + (encrypted ? "Proc-Type: 4,ENCRYPTED\nDEK-Info: AES-128-CBC,0123456789ABCDEF0123456789ABCDEF\n\n" : string.Empty) + $"AAAAAAAAAAAAAAAAAAAAAAAA\n-----END {name}-----\n";

	private static byte[] EncryptedOpenSshKey()
		=> SshKeyGeneratorTests.SharedKey(SshKeyKind.Ed25519).ExportPrivateKey(Passphrase, kdfRounds: 2);

	/// <summary>The text of a version 3 file (or of a file that claims another version) with the three numbers of its derivation, which are strings so that they can be anything.</summary>
	private static byte[] PuttyFile(string memory, string passes, string lanes, string lineBreak = "\n", string version = "3")
		=> Encoding.UTF8.GetBytes(string.Join(
			lineBreak,
			$"PuTTY-User-Key-File-{version}: ssh-ed25519",
			"Encryption: aes256-cbc",
			"Comment: guard",
			"Public-Lines: 1",
			"AAAAC3NzaC1lZDI1NTE5AAAAIA==",
			"Key-Derivation: Argon2id",
			$"Argon2-Memory: {memory}",
			$"Argon2-Passes: {passes}",
			$"Argon2-Parallelism: {lanes}",
			"Argon2-Salt: 00112233445566778899aabbccddeeff",
			"Private-Lines: 1",
			"AAAA",
			"Private-MAC: 00")
			+ lineBreak);
}
