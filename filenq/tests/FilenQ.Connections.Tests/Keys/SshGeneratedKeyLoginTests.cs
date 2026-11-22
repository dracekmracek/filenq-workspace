// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Keys;
using FilenQ.Connections.Ssh;
using FilenQ.TestSupport;

namespace FilenQ.Connections.Tests.Keys;

/// <summary>
/// The end of the road for a generated key: a real OpenSSH server that was told the public line the generator showed accepts a login with the private file that the generator
/// saved. The server checks a signature that the private key made, so this fails unless every number in the private file is right.
/// </summary>
[TestClass]
public sealed class SshGeneratedKeyLoginTests
{
	private const string Passphrase = "an honest passphrase 2026";

	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[DataRow(SshKeyKind.Ed25519, false)]
	[DataRow(SshKeyKind.Ed25519, true)]
	[DataRow(SshKeyKind.Rsa3072, false)]
	[DataRow(SshKeyKind.Rsa4096, true)]
	[DataRow(SshKeyKind.EcdsaP256, true)]
	[DataRow(SshKeyKind.EcdsaP384, false)]
	[DataRow(SshKeyKind.EcdsaP521, false)]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_knows_the_public_line_accepts_the_saved_private_key(SshKeyKind kind, bool withPassphrase)
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		using TempDirectory directory = new("filenq-genlogin");
		GeneratedSshKey key = SshKeyGeneratorTests.SharedKey(kind);
		SavedSshKey saved = await SshKeyFiles.SaveAsync(key, directory.Path, "id_test", withPassphrase ? Passphrase : null, cancellationToken: TestContext.CancellationToken);

		SshTunnelOptions beforeAuthorizing = TunnelTestHelpers.Options(
			sshd,
			new InMemoryHostKeyStore(),
			echo.Port,
			privateKeyPath: saved.PrivateKeyPath,
			passphraseProvider: withPassphrase ? _ => ValueTask.FromResult<string?>(Passphrase) : null,
			pins: [sshd.HostKeyFingerprintFromSshKeygen]);

		// Nobody has told the server about the key yet, so it must refuse it: the login below proves something.
		SshConnectionFailedException refused = await Assert.ThrowsAsync<SshConnectionFailedException>(() => SshTunnel.StartAsync(beforeAuthorizing, TestContext.CancellationToken));

		// An RSA key is offered with one signature algorithm after the other, and a server that limits the attempts hangs up before the client is through; whether the refusal
		// or the hang-up (TooManyAttempts) is seen first depends on the timing. Either way the server must not have accepted anything.
		Assert.IsTrue(
			refused.Reason is SshConnectionFailureReason.AuthenticationFailed or SshConnectionFailureReason.TooManyAttempts or SshConnectionFailureReason.ConnectionFailed,
			$"The key was refused for the wrong reason: {refused.Reason}.");
		Assert.IsTrue(await sshd.WaitForLogAsync("[preauth]", TimeSpan.FromSeconds(10)), "the server never logged the end of the connection. Log:" + Environment.NewLine + sshd.Log);
		Assert.DoesNotContain("Accepted publickey", sshd.Log, StringComparison.Ordinal);

		await sshd.AuthorizeAsync(key.PublicKeyLine);

		await using SshTunnel tunnel = await SshTunnel.StartAsync(beforeAuthorizing, TestContext.CancellationToken);
		await TunnelTestHelpers.AssertEchoAsync(tunnel.LocalEndPoint, 8 * 1024, TestContext.CancellationToken);

		Assert.IsTrue(
			await sshd.WaitForLogAsync("Accepted publickey for " + sshd.UserName, TimeSpan.FromSeconds(10)),
			"the server did not log a public key login. Log:" + Environment.NewLine + sshd.Log);
		Assert.Contains(key.FingerprintSha256, sshd.Log, $"the server must have named the generated key, as the generator shows its fingerprint. Log:{Environment.NewLine}{sshd.Log}");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_wrong_passphrase_of_a_saved_key_never_reaches_the_server_as_a_login()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		using TempDirectory directory = new("filenq-genlogin");
		GeneratedSshKey key = SshKeyGeneratorTests.SharedKey(SshKeyKind.Ed25519);
		SavedSshKey saved = await SshKeyFiles.SaveAsync(key, directory.Path, "id_test", Passphrase, cancellationToken: TestContext.CancellationToken);
		await sshd.AuthorizeAsync(key.PublicKeyLine);

		SshTunnelOptions wrong = TunnelTestHelpers.Options(
			sshd,
			new InMemoryHostKeyStore(),
			echo.Port,
			privateKeyPath: saved.PrivateKeyPath,
			passphraseProvider: _ => ValueTask.FromResult<string?>("not the passphrase at all"),
			pins: [sshd.HostKeyFingerprintFromSshKeygen]);

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(() => SshTunnel.StartAsync(wrong, TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.KeyLoadFailed, failure.Reason, "the key could not even be opened, so no signature was offered to the server");
		Assert.DoesNotContain("not the passphrase at all", failure.ToString(), StringComparison.Ordinal);
		Assert.DoesNotContain("Accepted publickey", sshd.Log, StringComparison.Ordinal);
	}
}
