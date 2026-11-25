// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.Connections.Keys;
using FilenQ.Connections.Ssh;
using FilenQ.TestSupport;
using Renci.SshNet;
using Renci.SshNet.Security;

namespace FilenQ.Connections.Tests.Keys;

/// <summary>
/// PuTTY private key files (<c>.ppk</c>) through the code that opens a key for a login, without a server: files that test code writes from the format that PuTTY documents (version 2 with
/// the SHA-1 derivation, version 3 with Argon2id; with and without a passphrase; every kind of key that the generator makes) open, hold the key they were made from, and the failures
/// of a wrong passphrase, a wrong MAC and a damaged file end as the failure of an unusable key. That a real server accepts a login with them is <see cref="PuttyKeyLoginTests"/>. The
/// files are not made by PuTTY's own tools, which do not run off Windows (<c>docs/KNOWN_LIMITATIONS.md</c>, G6).
/// </summary>
[TestClass]
public sealed class PuttyKeyFileTests
{
	private const string Passphrase = "a passphrase for the putty key 2026";
	private const string WrongPassphrase = "definitely-not-the-passphrase-7d41";

	public TestContext TestContext { get; set; } = null!;

	// The bytes that the reference implementation of Argon2 (phc-winner-argon2, the `argon2` program: `argon2 <salt> -id|-i|-d -t <passes> -m <log2 of the memory in KiB> -p <lanes> -l 80 -r -v 13`,
	// the passphrase on standard input) gives for these inputs. They anchor the derivation of the test writer, so that a file that SSH.NET opens proves the writer and not two copies of one mistake.
	[TestMethod]
	[DataRow("passphrase one", "abcdefghijklmnop", 13, 8192, 1, PuttyArgon2Type.Argon2id, "9362ada22b78c4540f97381d78a2e45a5f3f9616865f0c5c2efec9854990e0e4db75f0fa08767d5930568c0064d029fd4a3e3b7ac43d689f14ed42ed2bdc05228cf8caa2581649d9cbe65749512edf33")]
	[DataRow("P\u0159\u00edli\u0161 \u017elu\u0165ou\u010dk\u00fd k\u016f\u0148", "qrstuvwxyz012345", 13, 8192, 1, PuttyArgon2Type.Argon2id, "2474030f00cf4fec4fe883e29a2c30b0d13659349935896e98ab10bf8185b645c799b85f7a9efb0323fdd0d799bb140e3963aae8da966d3e871f41d1d95622d918ad4215118a7891c22a2f8eb08585f9")]
	[DataRow("x", "ABCDEFGHIJKLMNOP", 13, 8192, 1, PuttyArgon2Type.Argon2id, "9a5f28ca1a84d99efecf0785f18d7416919b0987e9aa60013f7b4f3f04aee25a56b59b4c153e34c2989b206271abab67cfe6992bef42ce22cdfaf5b37be2e3075ad179c41aca3166eeb0ce226ac4876d")]
	[DataRow("a longer passphrase for the second set of parameters", "0123456789abcdef", 3, 4096, 2, PuttyArgon2Type.Argon2id, "673d7ba6f90f1df68ef98bd457fea6642288c35155e187253024d44ffa034f2a2807e3e179ac55570f1d73db388a77b005d334a58ef1f871db12628af683c9e26ba16632b4f6a1b81830f3761e70965f")]
	[DataRow("passphrase one", "abcdefghijklmnop", 4, 4096, 2, PuttyArgon2Type.Argon2d, "404a487796975fe4b628f626a00e7439c954d9f32e9859594ee7346c846bc106b696c7ad44687671cc2d9e9fadcc81da78ee8e6bb3dc580d8d306d9b9dbe24467436fd2b7e142603aae07049df94bea3")]
	[DataRow("passphrase one", "abcdefghijklmnop", 4, 4096, 2, PuttyArgon2Type.Argon2i, "30ada2772be025b9501be0db53c863ed0ba00c79f5b652edcaebe3133e7f27394dbd0d348e4b844470835652a3c99947bed1adcad48801b2d9dbf0077651110147bfa38ffa9cecf0a6283bb9cb1cbf34")]
	public void The_argon2_of_the_test_writer_gives_the_bytes_of_the_reference_implementation(string passphrase, string salt, int passes, int memoryKibibytes, int lanes, PuttyArgon2Type type, string expected)
	{
		byte[] derived = PuttyKeyFileWriter.Argon2(Encoding.UTF8.GetBytes(passphrase), Encoding.UTF8.GetBytes(salt), new PuttyArgon2Settings(memoryKibibytes, passes, lanes, type), 80);

		Assert.AreEqual(expected, Convert.ToHexStringLower(derived));
	}

	[TestMethod]
	[DataRow(SshKeyKind.Ed25519, PuttyKeyVersion.Version2, false)]
	[DataRow(SshKeyKind.Ed25519, PuttyKeyVersion.Version2, true)]
	[DataRow(SshKeyKind.Ed25519, PuttyKeyVersion.Version3, false)]
	[DataRow(SshKeyKind.Ed25519, PuttyKeyVersion.Version3, true)]
	[DataRow(SshKeyKind.Rsa3072, PuttyKeyVersion.Version2, false)]
	[DataRow(SshKeyKind.Rsa3072, PuttyKeyVersion.Version2, true)]
	[DataRow(SshKeyKind.Rsa3072, PuttyKeyVersion.Version3, false)]
	[DataRow(SshKeyKind.Rsa3072, PuttyKeyVersion.Version3, true)]
	[DataRow(SshKeyKind.EcdsaP256, PuttyKeyVersion.Version2, false)]
	[DataRow(SshKeyKind.EcdsaP256, PuttyKeyVersion.Version2, true)]
	[DataRow(SshKeyKind.EcdsaP256, PuttyKeyVersion.Version3, false)]
	[DataRow(SshKeyKind.EcdsaP256, PuttyKeyVersion.Version3, true)]
	[DataRow(SshKeyKind.EcdsaP384, PuttyKeyVersion.Version2, false)]
	[DataRow(SshKeyKind.EcdsaP384, PuttyKeyVersion.Version3, true)]
	[DataRow(SshKeyKind.EcdsaP521, PuttyKeyVersion.Version2, true)]
	[DataRow(SshKeyKind.EcdsaP521, PuttyKeyVersion.Version3, false)]
	public async Task A_key_file_of_either_version_opens_and_holds_the_key_it_was_made_from(SshKeyKind kind, PuttyKeyVersion version, bool withPassphrase)
	{
		using TempDirectory directory = new("filenq-ppk");
		GeneratedSshKey key = SshKeyGeneratorTests.SharedKey(kind);
		string path = await WriteAsync(directory, key, version, withPassphrase ? Passphrase : null);

		// The way a login opens it: with the passphrase from the provider when there is one.
		PrivateKeyAuthentication authentication = new(path, withPassphrase ? _ => ValueTask.FromResult<string?>(Passphrase) : null);
		using PreparedAuthentication prepared = await authentication.PrepareAsync("user", TestContext.CancellationToken);
		Assert.IsNotNull(prepared.Method);

		// And the key that it opens is the one that the file was made from: the public half in the SSH wire format is the one of the generated key.
		using PrivateKeyFile file = withPassphrase ? new PrivateKeyFile(path, Passphrase) : new PrivateKeyFile(path);
		Assert.IsNotEmpty(file.HostKeyAlgorithms);

		foreach (HostAlgorithm algorithm in file.HostKeyAlgorithms)
			CollectionAssert.AreEqual(key.PublicBlob.ToArray(), algorithm.Data, $"the public key of the algorithm {algorithm.Name}");
	}

	[TestMethod]
	public async Task A_comment_with_letters_outside_ascii_is_kept_in_the_file_as_utf8_and_does_not_stop_the_key_from_opening()
	{
		using TempDirectory directory = new("filenq-ppk");
		GeneratedSshKey key = SshKeyGeneratorTests.SharedKey(SshKeyKind.Ed25519);
		string path = Path.Combine(directory.Path, "comment.ppk");
		await File.WriteAllBytesAsync(path, PuttyKeyFileWriter.Write(key, PuttyKeyVersion.Version3, Passphrase, "kl\u00ed\u010d \u00fa\u010dtu \u2014 \u65e5\u672c"), TestContext.CancellationToken);

		Assert.Contains("Comment: kl\u00ed\u010d \u00fa\u010dtu \u2014 \u65e5\u672c\n", Encoding.UTF8.GetString(await File.ReadAllBytesAsync(path, TestContext.CancellationToken)));

		using PrivateKeyFile file = new(path, Passphrase);
		CollectionAssert.AreEqual(key.PublicBlob.ToArray(), file.HostKeyAlgorithms.First().Data);
	}

	[TestMethod]
	[DataRow(PuttyKeyVersion.Version2)]
	[DataRow(PuttyKeyVersion.Version3)]
	public async Task A_passphrase_that_is_not_known_is_asked_for_and_a_wrong_answer_is_asked_again_with_the_note_that_it_was_refused(PuttyKeyVersion version)
	{
		using TempDirectory directory = new("filenq-ppk");
		string path = await WriteAsync(directory, SshKeyGeneratorTests.SharedKey(SshKeyKind.Ed25519), version, Passphrase);
		List<bool> asked = [];
		string[] answers = [WrongPassphrase, Passphrase];

		PrivateKeyAuthentication authentication = new(
			path,
			passphraseRequester: (refused, _) =>
			{
				asked.Add(refused);
				return ValueTask.FromResult<string?>(answers[asked.Count - 1]);
			});

		using PreparedAuthentication prepared = await authentication.PrepareAsync("user", TestContext.CancellationToken);

		Assert.IsNotNull(prepared.Method);
		CollectionAssert.AreEqual(new[] { false, true }, asked, "asked for the passphrase, and again with the note that the last answer was refused");
	}

	[TestMethod]
	[DataRow(PuttyKeyVersion.Version2)]
	[DataRow(PuttyKeyVersion.Version3)]
	public async Task A_wrong_passphrase_ends_as_an_unusable_key_after_three_questions_and_the_failure_holds_neither_passphrase(PuttyKeyVersion version)
	{
		using TempDirectory directory = new("filenq-ppk");
		string path = await WriteAsync(directory, SshKeyGeneratorTests.SharedKey(SshKeyKind.Ed25519), version, Passphrase);
		int asked = 0;

		PrivateKeyAuthentication authentication = new(
			path,
			_ => ValueTask.FromResult<string?>(WrongPassphrase),
			(_, _) =>
			{
				asked++;
				return ValueTask.FromResult<string?>(WrongPassphrase);
			});

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(async () => await authentication.PrepareAsync("user", TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.KeyLoadFailed, failure.Reason);
		Assert.AreEqual(PrivateKeyAuthentication.MaxPassphraseRequests, asked);
		Assert.DoesNotContain(WrongPassphrase, failure.ToString(), StringComparison.Ordinal);
		Assert.DoesNotContain(Passphrase, failure.ToString(), StringComparison.Ordinal);
	}

	[TestMethod]
	[DataRow(PuttyKeyVersion.Version2, false)]
	[DataRow(PuttyKeyVersion.Version2, true)]
	[DataRow(PuttyKeyVersion.Version3, false)]
	[DataRow(PuttyKeyVersion.Version3, true)]
	public async Task A_file_whose_mac_was_changed_is_not_taken_for_a_key(PuttyKeyVersion version, bool withPassphrase)
	{
		using TempDirectory directory = new("filenq-ppk");
		GeneratedSshKey key = SshKeyGeneratorTests.SharedKey(SshKeyKind.Ed25519);
		string text = Encoding.UTF8.GetString(PuttyKeyFileWriter.Write(key, version, withPassphrase ? Passphrase : null, "mac@test"));
		int start = text.LastIndexOf("Private-MAC: ", StringComparison.Ordinal) + "Private-MAC: ".Length;
		char first = text[start];
		string changed = string.Concat(text.AsSpan(0, start), first is '0' ? "1" : "0", text.AsSpan(start + 1));
		string path = Path.Combine(directory.Path, "mac.ppk");
		await File.WriteAllTextAsync(path, changed, TestContext.CancellationToken);

		PrivateKeyAuthentication authentication = new(path, withPassphrase ? _ => ValueTask.FromResult<string?>(Passphrase) : null);
		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(async () => await authentication.PrepareAsync("user", TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.KeyLoadFailed, failure.Reason);
	}

	[TestMethod]
	[DataRow(PuttyKeyVersion.Version2, false, 0.5)]
	[DataRow(PuttyKeyVersion.Version3, true, 0.5)]
	[DataRow(PuttyKeyVersion.Version3, false, 0.9)]
	public async Task A_file_that_is_cut_short_is_not_taken_for_a_key(PuttyKeyVersion version, bool withPassphrase, double kept)
	{
		using TempDirectory directory = new("filenq-ppk");
		byte[] whole = PuttyKeyFileWriter.Write(SshKeyGeneratorTests.SharedKey(SshKeyKind.Rsa3072), version, withPassphrase ? Passphrase : null, "short@test");
		string path = Path.Combine(directory.Path, "short.ppk");
		await File.WriteAllBytesAsync(path, whole[..(int)(whole.Length * kept)], TestContext.CancellationToken);

		PrivateKeyAuthentication authentication = new(path, withPassphrase ? _ => ValueTask.FromResult<string?>(Passphrase) : null);
		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(async () => await authentication.PrepareAsync("user", TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.KeyLoadFailed, failure.Reason);
	}

	[TestMethod]
	[DataRow("PuTTY-User-Key-File-1")]
	[DataRow("PuTTY-User-Key-File-4")]
	public async Task A_file_of_a_version_that_does_not_exist_is_not_taken_for_a_key(string header)
	{
		using TempDirectory directory = new("filenq-ppk");
		string text = Encoding.UTF8.GetString(PuttyKeyFileWriter.Write(SshKeyGeneratorTests.SharedKey(SshKeyKind.Ed25519), PuttyKeyVersion.Version3, null, "version@test"));
		string path = Path.Combine(directory.Path, "version.ppk");
		await File.WriteAllTextAsync(path, string.Concat(header, text.AsSpan("PuTTY-User-Key-File-3".Length)), TestContext.CancellationToken);

		PrivateKeyAuthentication authentication = new(path);
		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(async () => await authentication.PrepareAsync("user", TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.KeyLoadFailed, failure.Reason);
	}

	// PuTTYgen on Windows writes Windows line breaks, and a person may save the file with an editor that adds them; the MAC is over the data and not over the text.
	[TestMethod]
	[DataRow(PuttyKeyVersion.Version2, false)]
	[DataRow(PuttyKeyVersion.Version2, true)]
	[DataRow(PuttyKeyVersion.Version3, false)]
	[DataRow(PuttyKeyVersion.Version3, true)]
	public async Task A_file_with_windows_line_breaks_opens_like_one_with_unix_line_breaks(PuttyKeyVersion version, bool withPassphrase)
	{
		using TempDirectory directory = new("filenq-ppk");
		GeneratedSshKey key = SshKeyGeneratorTests.SharedKey(SshKeyKind.Rsa3072);
		string text = Encoding.UTF8.GetString(PuttyKeyFileWriter.Write(key, version, withPassphrase ? Passphrase : null, "crlf@test"));
		string path = Path.Combine(directory.Path, "crlf.ppk");
		await File.WriteAllTextAsync(path, text.Replace("\n", "\r\n", StringComparison.Ordinal), TestContext.CancellationToken);

		PrivateKeyAuthentication authentication = new(path, withPassphrase ? _ => ValueTask.FromResult<string?>(Passphrase) : null);
		using PreparedAuthentication prepared = await authentication.PrepareAsync("user", TestContext.CancellationToken);
		Assert.IsNotNull(prepared.Method);

		using PrivateKeyFile file = withPassphrase ? new PrivateKeyFile(path, Passphrase) : new PrivateKeyFile(path);
		CollectionAssert.AreEqual(key.PublicBlob.ToArray(), file.HostKeyAlgorithms.First().Data);
	}

	[TestMethod]
	[DataRow(PuttyKeyVersion.Version2, false)]
	[DataRow(PuttyKeyVersion.Version3, true)]
	public async Task A_key_without_a_comment_opens(PuttyKeyVersion version, bool withPassphrase)
	{
		using TempDirectory directory = new("filenq-ppk");
		GeneratedSshKey key = SshKeyGeneratorTests.SharedKey(SshKeyKind.EcdsaP256);
		string path = Path.Combine(directory.Path, "nocomment.ppk");
		byte[] file = PuttyKeyFileWriter.Write(key, version, withPassphrase ? Passphrase : null, string.Empty);
		await File.WriteAllBytesAsync(path, file, TestContext.CancellationToken);

		Assert.Contains("\nComment: \nPublic-Lines: ", Encoding.UTF8.GetString(file));

		using PrivateKeyFile opened = withPassphrase ? new PrivateKeyFile(path, Passphrase) : new PrivateKeyFile(path);
		CollectionAssert.AreEqual(key.PublicBlob.ToArray(), opened.HostKeyAlgorithms.First().Data);
	}

	// PuTTYgen lets a person pick the variant and the cost of the derivation, and the defaults of newer versions differ from the ones of older versions.
	[TestMethod]
	[DataRow(PuttyArgon2Type.Argon2id, 8192, 13, 1)]
	[DataRow(PuttyArgon2Type.Argon2i, 8192, 13, 1)]
	[DataRow(PuttyArgon2Type.Argon2d, 8192, 13, 1)]
	[DataRow(PuttyArgon2Type.Argon2id, 32768, 6, 4)]
	[DataRow(PuttyArgon2Type.Argon2id, 1024, 1, 1)]
	public async Task A_version_3_file_opens_whatever_variant_and_cost_of_the_derivation_it_names(PuttyArgon2Type type, int memoryKibibytes, int passes, int lanes)
	{
		using TempDirectory directory = new("filenq-ppk");
		GeneratedSshKey key = SshKeyGeneratorTests.SharedKey(SshKeyKind.Ed25519);
		string path = Path.Combine(directory.Path, "argon.ppk");
		byte[] file = PuttyKeyFileWriter.Write(key, PuttyKeyVersion.Version3, Passphrase, "argon@test", new PuttyArgon2Settings(memoryKibibytes, passes, lanes, type));
		await File.WriteAllBytesAsync(path, file, TestContext.CancellationToken);

		Assert.Contains($"Key-Derivation: {type}\nArgon2-Memory: {memoryKibibytes}\nArgon2-Passes: {passes}\nArgon2-Parallelism: {lanes}\nArgon2-Salt: ", Encoding.UTF8.GetString(file));

		using PrivateKeyFile opened = new(path, Passphrase);
		CollectionAssert.AreEqual(key.PublicBlob.ToArray(), opened.HostKeyAlgorithms.First().Data);
	}

	private async Task<string> WriteAsync(TempDirectory directory, GeneratedSshKey key, PuttyKeyVersion version, string? passphrase)
	{
		string path = Path.Combine(directory.Path, "key.ppk");
		await File.WriteAllBytesAsync(path, PuttyKeyFileWriter.Write(key, version, passphrase, "ppk@test"), TestContext.CancellationToken);

		return path;
	}
}
