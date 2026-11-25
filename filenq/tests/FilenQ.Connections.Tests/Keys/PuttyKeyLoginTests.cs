// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Keys;
using FilenQ.Connections.Ssh;
using FilenQ.TestSupport;

namespace FilenQ.Connections.Tests.Keys;

/// <summary>
/// The end of the road for a PuTTY key file: a real OpenSSH server that was told the public line of the key accepts a login with the <c>.ppk</c> file that test code wrote from PuTTY's format
/// (<see cref="PuttyKeyFileWriter"/>). The server checks a signature that the private half made, so this fails unless every number in the file was read right, for every kind of key and in both
/// versions, with and without a passphrase. The files are not made by PuTTY's own tools (<c>docs/KNOWN_LIMITATIONS.md</c>, G6).
/// </summary>
[TestClass]
public sealed class PuttyKeyLoginTests
{
	private const string Passphrase = "a passphrase for the putty login 2026";

	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[DataRow(SshKeyKind.Ed25519, PuttyKeyVersion.Version2, false)]
	[DataRow(SshKeyKind.Ed25519, PuttyKeyVersion.Version2, true)]
	[DataRow(SshKeyKind.Ed25519, PuttyKeyVersion.Version3, false)]
	[DataRow(SshKeyKind.Ed25519, PuttyKeyVersion.Version3, true)]
	[DataRow(SshKeyKind.Rsa3072, PuttyKeyVersion.Version2, false)]
	[DataRow(SshKeyKind.Rsa3072, PuttyKeyVersion.Version2, true)]
	[DataRow(SshKeyKind.Rsa3072, PuttyKeyVersion.Version3, false)]
	[DataRow(SshKeyKind.Rsa3072, PuttyKeyVersion.Version3, true)]
	[DataRow(SshKeyKind.Rsa4096, PuttyKeyVersion.Version3, true)]
	[DataRow(SshKeyKind.EcdsaP256, PuttyKeyVersion.Version2, false)]
	[DataRow(SshKeyKind.EcdsaP256, PuttyKeyVersion.Version3, true)]
	[DataRow(SshKeyKind.EcdsaP384, PuttyKeyVersion.Version2, true)]
	[DataRow(SshKeyKind.EcdsaP384, PuttyKeyVersion.Version3, false)]
	[DataRow(SshKeyKind.EcdsaP521, PuttyKeyVersion.Version2, false)]
	[DataRow(SshKeyKind.EcdsaP521, PuttyKeyVersion.Version3, true)]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_knows_the_public_line_accepts_the_ppk_file_of_the_key(SshKeyKind kind, PuttyKeyVersion version, bool withPassphrase)
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		using TempDirectory directory = new("filenq-ppklogin");
		GeneratedSshKey key = SshKeyGeneratorTests.SharedKey(kind);
		string path = Path.Combine(directory.Path, "id_putty.ppk");
		await File.WriteAllBytesAsync(path, PuttyKeyFileWriter.Write(key, version, withPassphrase ? Passphrase : null, "login@test"), TestContext.CancellationToken);

		SshTunnelOptions options = TunnelTestHelpers.Options(
			sshd,
			new InMemoryHostKeyStore(),
			echo.Port,
			privateKeyPath: path,
			passphraseProvider: withPassphrase ? _ => ValueTask.FromResult<string?>(Passphrase) : null,
			pins: [sshd.HostKeyFingerprintFromSshKeygen]);

		// Nobody has told the server about the key yet, so it must refuse it: the login below proves something.
		SshConnectionFailedException refused = await Assert.ThrowsAsync<SshConnectionFailedException>(() => SshTunnel.StartAsync(options, TestContext.CancellationToken));

		// An RSA key is offered with one signature algorithm after the other, and a server that limits the attempts hangs up before the client is through; either way nothing was accepted.
		Assert.IsTrue(
			refused.Reason is SshConnectionFailureReason.AuthenticationFailed or SshConnectionFailureReason.TooManyAttempts or SshConnectionFailureReason.ConnectionFailed,
			$"The key was refused for the wrong reason: {refused.Reason}.");
		Assert.IsTrue(await sshd.WaitForLogAsync("[preauth]", TimeSpan.FromSeconds(10)), "the server never logged the end of the connection. Log:" + Environment.NewLine + sshd.Log);
		Assert.DoesNotContain("Accepted publickey", sshd.Log, StringComparison.Ordinal);

		await sshd.AuthorizeAsync(key.PublicKeyLine);

		await using SshTunnel tunnel = await SshTunnel.StartAsync(options, TestContext.CancellationToken);
		await TunnelTestHelpers.AssertEchoAsync(tunnel.LocalEndPoint, 8 * 1024, TestContext.CancellationToken);

		Assert.IsTrue(
			await sshd.WaitForLogAsync("Accepted publickey for " + sshd.UserName, TimeSpan.FromSeconds(10)),
			"the server did not log a public key login. Log:" + Environment.NewLine + sshd.Log);
		Assert.Contains(key.FingerprintSha256, sshd.Log, $"the server must have named the key that the file holds. Log:{Environment.NewLine}{sshd.Log}");
	}

	[TestMethod]
	[DataRow(PuttyKeyVersion.Version2)]
	[DataRow(PuttyKeyVersion.Version3)]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_wrong_passphrase_of_a_ppk_file_never_reaches_the_server_as_a_login(PuttyKeyVersion version)
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		using TempDirectory directory = new("filenq-ppklogin");
		GeneratedSshKey key = SshKeyGeneratorTests.SharedKey(SshKeyKind.Ed25519);
		string path = Path.Combine(directory.Path, "id_putty.ppk");
		await File.WriteAllBytesAsync(path, PuttyKeyFileWriter.Write(key, version, Passphrase, "login@test"), TestContext.CancellationToken);
		await sshd.AuthorizeAsync(key.PublicKeyLine);

		SshTunnelOptions wrong = TunnelTestHelpers.Options(
			sshd,
			new InMemoryHostKeyStore(),
			echo.Port,
			privateKeyPath: path,
			passphraseProvider: _ => ValueTask.FromResult<string?>("not the passphrase at all"),
			pins: [sshd.HostKeyFingerprintFromSshKeygen]);

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(() => SshTunnel.StartAsync(wrong, TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.KeyLoadFailed, failure.Reason, "the key could not even be opened, so no signature was offered to the server");
		Assert.DoesNotContain("not the passphrase at all", failure.ToString(), StringComparison.Ordinal);
		Assert.DoesNotContain("Accepted publickey", sshd.Log, StringComparison.Ordinal);
	}
}
