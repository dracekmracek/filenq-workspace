// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.Keys;
using FilenQ.TestSupport;
using Renci.SshNet;
using Renci.SshNet.Security;

namespace FilenQ.Connections.Tests.Keys;

/// <summary>
/// The key files that the code under test writes, read by two implementations that it does not share anything with: the real <c>ssh-keygen</c> of OpenSSH and SSH.NET. If
/// either of them reads a file differently from how the test parser of <see cref="SshKeyGeneratorTests"/> reads it, the format is wrong, whatever the test parser says.
/// Only temporary folders are used, never the real <c>~/.ssh</c>.
/// </summary>
[TestClass]
public sealed class SshKeyGeneratorToolTests
{
	private const string Passphrase = "correct horse battery staple";

	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[DataRow(SshKeyKind.Ed25519, false)]
	[DataRow(SshKeyKind.Ed25519, true)]
	[DataRow(SshKeyKind.Rsa3072, false)]
	[DataRow(SshKeyKind.Rsa3072, true)]
	[DataRow(SshKeyKind.Rsa4096, false)]
	[DataRow(SshKeyKind.Rsa4096, true)]
	[DataRow(SshKeyKind.EcdsaP256, false)]
	[DataRow(SshKeyKind.EcdsaP256, true)]
	[DataRow(SshKeyKind.EcdsaP384, false)]
	[DataRow(SshKeyKind.EcdsaP384, true)]
	[DataRow(SshKeyKind.EcdsaP521, false)]
	[DataRow(SshKeyKind.EcdsaP521, true)]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task OpenSSH_reads_the_saved_key_and_agrees_on_the_public_key_the_size_and_the_fingerprint(SshKeyKind kind, bool withPassphrase)
	{
		string keygen = Integration.Require(() => ToolLocator.SshKeygen);
		using TempDirectory directory = new("filenq-keygen");
		GeneratedSshKey key = SshKeyGeneratorTests.SharedKey(kind);
		SavedSshKey saved = await SshKeyFiles.SaveAsync(key, directory.Path, "id_test", withPassphrase ? Passphrase : null, cancellationToken: TestContext.CancellationToken);

		// -y makes ssh-keygen read the private key (with -P so that it never asks anybody) and print the public key that it finds in it.
		string derived = await RunAsync(keygen, "-y", "-P", withPassphrase ? Passphrase : string.Empty, "-f", saved.PrivateKeyPath);
		string[] derivedParts = derived.Split(' ', 3);
		Assert.AreEqual(key.KeyType, derivedParts[0]);
		Assert.AreEqual(Convert.ToBase64String(key.PublicBlob), derivedParts[1], "OpenSSH finds the public key that the generator showed");

		// -l reads the public file and says its size, fingerprint, comment and type.
		string listing = await RunAsync(keygen, "-l", "-E", "sha256", "-f", saved.PublicKeyPath);
		string[] fields = listing.Split(' ');
		Assert.AreEqual(key.Bits.ToString(System.Globalization.CultureInfo.InvariantCulture), fields[0], "the size");
		Assert.AreEqual(key.FingerprintSha256, fields[1], "the fingerprint that the generator shows is the one that OpenSSH computes");
		Assert.AreEqual(key.Comment, fields[2], "the comment");
		Assert.AreEqual(TypeLabel(kind), fields[^1], "the type");
	}

	[TestMethod]
	[DataRow(SshKeyKind.Ed25519)]
	[DataRow(SshKeyKind.Rsa3072)]
	[DataRow(SshKeyKind.EcdsaP256)]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task OpenSSH_keeps_the_comment_that_the_private_file_carries(SshKeyKind kind)
	{
		string keygen = Integration.Require(() => ToolLocator.SshKeygen);
		using TempDirectory directory = new("filenq-keygen");
		GeneratedSshKey key = SshKeyGeneratorTests.SharedKey(kind);
		SavedSshKey saved = await SshKeyFiles.SaveAsync(key, directory.Path, "id_test", Passphrase, cancellationToken: TestContext.CancellationToken);

		// The public file is deleted: the comment can only come out of the private one, from inside the encrypted section.
		File.Delete(saved.PublicKeyPath);
		string derived = await RunAsync(keygen, "-y", "-P", Passphrase, "-f", saved.PrivateKeyPath);

		Assert.AreEqual(key.PublicKeyLine, derived);
	}

	[TestMethod]
	[DataRow(SshKeyKind.Ed25519)]
	[DataRow(SshKeyKind.Rsa3072)]
	[DataRow(SshKeyKind.EcdsaP256)]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_wrong_or_missing_passphrase_is_refused_by_OpenSSH_without_showing_the_key(SshKeyKind kind)
	{
		string keygen = Integration.Require(() => ToolLocator.SshKeygen);
		using TempDirectory directory = new("filenq-keygen");
		GeneratedSshKey key = SshKeyGeneratorTests.SharedKey(kind);
		SavedSshKey saved = await SshKeyFiles.SaveAsync(key, directory.Path, "id_test", Passphrase, cancellationToken: TestContext.CancellationToken);

		foreach (string wrong in new[] { "wrong horse battery staple", string.Empty, Passphrase + "x", Passphrase[..^1] })
		{
			InvalidOperationException refused = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
				() => RunAsync(keygen, "-y", "-P", wrong, "-f", saved.PrivateKeyPath));

			Assert.DoesNotContain(Convert.ToBase64String(key.PublicBlob), refused.Message, StringComparison.Ordinal, "no key came out");
		}
	}

	[TestMethod]
	[DataRow(SshKeyKind.Ed25519)]
	[DataRow(SshKeyKind.Rsa3072)]
	[DataRow(SshKeyKind.Rsa4096)]
	[DataRow(SshKeyKind.EcdsaP256)]
	[DataRow(SshKeyKind.EcdsaP384)]
	[DataRow(SshKeyKind.EcdsaP521)]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task OpenSSH_signs_with_the_saved_key_and_the_signature_verifies_against_the_public_line_of_the_generator(SshKeyKind kind)
	{
		string keygen = Integration.Require(() => ToolLocator.SshKeygen);
		using TempDirectory directory = new("filenq-keygen");
		GeneratedSshKey key = SshKeyGeneratorTests.SharedKey(kind);
		SavedSshKey saved = await SshKeyFiles.SaveAsync(key, directory.Path, "id_test", passphrase: null, cancellationToken: TestContext.CancellationToken);

		string message = directory.Combine("message.txt");
		await File.WriteAllTextAsync(message, "A message that is signed with a key that FilenQ made " + Guid.NewGuid(), TestContext.CancellationToken);

		// Signs with the private numbers of the file; -Y sign writes message.txt.sig.
		_ = await RunAsync(keygen, "-Y", "sign", "-f", saved.PrivateKeyPath, "-n", "filenq-test", message);
		Assert.IsTrue(File.Exists(message + ".sig"));

		// Verifies against a file that holds only the public line that the generator gave, which is all that a server would have.
		string allowedSigners = directory.Combine("allowed_signers");
		await File.WriteAllTextAsync(allowedSigners, $"filenq@test namespaces=\"filenq-test\" {key.PublicKeyLine}\n", TestContext.CancellationToken);
		string verdict = await RunWithInputAsync(keygen, message, "-Y", "verify", "-f", allowedSigners, "-I", "filenq@test", "-n", "filenq-test", "-s", message + ".sig");

		Assert.Contains("Good \"filenq-test\" signature for filenq@test", verdict);
		Assert.Contains(key.FingerprintSha256, verdict, "with the key that the generator shows");

		// A changed message does not verify: the check above was not a formality.
		await File.WriteAllTextAsync(message, "another message", TestContext.CancellationToken);
		_ = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
			() => RunWithInputAsync(keygen, message, "-Y", "verify", "-f", allowedSigners, "-I", "filenq@test", "-n", "filenq-test", "-s", message + ".sig"));
	}

	[TestMethod]
	[DataRow(SshKeyKind.Ed25519, false)]
	[DataRow(SshKeyKind.Ed25519, true)]
	[DataRow(SshKeyKind.Rsa3072, false)]
	[DataRow(SshKeyKind.Rsa3072, true)]
	[DataRow(SshKeyKind.Rsa4096, true)]
	[DataRow(SshKeyKind.EcdsaP256, false)]
	[DataRow(SshKeyKind.EcdsaP256, true)]
	[DataRow(SshKeyKind.EcdsaP384, false)]
	[DataRow(SshKeyKind.EcdsaP521, true)]
	public async Task SSH_NET_opens_the_saved_key_and_finds_the_same_public_key(SshKeyKind kind, bool withPassphrase)
	{
		using TempDirectory directory = new("filenq-sshnet");
		GeneratedSshKey key = SshKeyGeneratorTests.SharedKey(kind);
		SavedSshKey saved = await SshKeyFiles.SaveAsync(key, directory.Path, "id_test", withPassphrase ? Passphrase : null, cancellationToken: TestContext.CancellationToken);

		using PrivateKeyFile file = withPassphrase ? new PrivateKeyFile(saved.PrivateKeyPath, Passphrase) : new PrivateKeyFile(saved.PrivateKeyPath);

		Assert.IsNotEmpty(file.HostKeyAlgorithms);

		foreach (HostAlgorithm algorithm in file.HostKeyAlgorithms)
			CollectionAssert.AreEqual(key.PublicBlob.ToArray(), algorithm.Data, $"the public key that SSH.NET reads from the file, for {algorithm.Name}");
	}

	[TestMethod]
	public async Task SSH_NET_refuses_the_encrypted_key_with_another_passphrase()
	{
		using TempDirectory directory = new("filenq-sshnet");
		GeneratedSshKey key = SshKeyGeneratorTests.SharedKey(SshKeyKind.Ed25519);
		SavedSshKey saved = await SshKeyFiles.SaveAsync(key, directory.Path, "id_test", Passphrase, cancellationToken: TestContext.CancellationToken);

		_ = Assert.Throws<Exception>(() => new PrivateKeyFile(saved.PrivateKeyPath, "wrong horse battery staple").Dispose());
	}

	private static string TypeLabel(SshKeyKind kind)
		=> kind switch
		{
			SshKeyKind.Ed25519 => "(ED25519)",
			SshKeyKind.Rsa3072 or SshKeyKind.Rsa4096 => "(RSA)",
			_ => "(ECDSA)",
		};

	private static async Task<string> RunAsync(string tool, params string[] arguments)
		=> (await ManagedProcess.RunAsync(tool, arguments, TimeSpan.FromSeconds(60)).ConfigureAwait(false)).Trim();

	/// <summary>Runs the tool with the content of a file on its standard input, which a signature check reads the signed message from. Unix only, like the fixtures.</summary>
	private static async Task<string> RunWithInputAsync(string tool, string inputFile, params string[] arguments)
		=> (await ManagedProcess.RunAsync(
			"/bin/sh",
			["-c", "exec \"$0\" \"$@\" < \"$FILENQ_INPUT\"", tool, .. arguments],
			TimeSpan.FromSeconds(60),
			environment: new Dictionary<string, string> { ["FILENQ_INPUT"] = inputFile }).ConfigureAwait(false)).Trim();
}
