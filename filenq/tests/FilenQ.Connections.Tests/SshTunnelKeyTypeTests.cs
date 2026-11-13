// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using FilenQ.TestSupport;

namespace FilenQ.Connections.Tests;

/// <summary>
/// The other tests use ed25519 everywhere. Servers in FIPS mode and older servers have only RSA or ECDSA host keys, and many
/// users hold RSA client keys, so every type has to work for host key verification and for authentication, against a real server.
/// </summary>
[TestClass]
public sealed class SshTunnelKeyTypeTests
{
	public TestContext TestContext { get; set; } = null!;

	// Every host key type and every client key type appears at least once. RSA/RSA is the typical RSA-only server.
	[TestMethod]
	[DataRow(SshKeyType.Ed25519, SshKeyType.Rsa)]
	[DataRow(SshKeyType.Rsa, SshKeyType.Ecdsa)]
	[DataRow(SshKeyType.Ecdsa, SshKeyType.Ed25519)]
	[DataRow(SshKeyType.Rsa, SshKeyType.Rsa)]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Host_keys_and_client_keys_of_every_type_verify_and_authenticate(SshKeyType hostKeyType, SshKeyType clientKeyType)
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions
		{
			PermitOpenPorts = [echo.Port],
			HostKeyType = hostKeyType,
			GenerateRsaAndEcdsaClientKeys = true,
		}));

		Assert.AreEqual(hostKeyType.WireName(), sshd.HostKey.KeyType, "the fixture must really run a host key of the requested type");

		string clientKeyPath = clientKeyType switch
		{
			SshKeyType.Ed25519 => sshd.AuthorizedClientKeyPath,
			SshKeyType.Rsa => sshd.AuthorizedRsaClientKeyPath,
			SshKeyType.Ecdsa => sshd.AuthorizedEcdsaClientKeyPath,
			_ => throw new ArgumentOutOfRangeException(nameof(clientKeyType)),
		};

		// First contact: refused before authentication, and the fingerprint shown to the user is what ssh-keygen computes for the same key.
		InMemoryHostKeyStore store = new();
		SshHostKeyVerificationException refused = await Assert.ThrowsAsync<SshHostKeyVerificationException>(
			() => SshTunnel.StartAsync(TunnelTestHelpers.Options(sshd, store, echo.Port, privateKeyPath: clientKeyPath), TestContext.CancellationToken));

		Assert.AreEqual(HostKeyTrust.UnknownHost, refused.Verdict.Trust);
		Assert.AreEqual(hostKeyType.WireName(), refused.Verdict.Presented.KeyType);
		Assert.AreEqual(sshd.HostKeyFingerprintFromSshKeygen, refused.Verdict.Presented.FingerprintSha256);
		Assert.AreEqual(sshd.HostKey, refused.Verdict.Presented);
		await TunnelTestHelpers.AssertNoAuthenticationAttemptAsync(sshd);

		// The same key, pinned with the fingerprint from ssh-keygen, is accepted and the client key authenticates.
		await using SshTunnel tunnel = await SshTunnel.StartAsync(
			TunnelTestHelpers.Options(sshd, store, echo.Port, privateKeyPath: clientKeyPath, pins: [sshd.HostKeyFingerprintFromSshKeygen]),
			TestContext.CancellationToken);

		await TunnelTestHelpers.AssertEchoAsync(tunnel.LocalEndPoint, 16 * 1024, TestContext.CancellationToken);
		Assert.AreEqual(1, echo.AcceptedConnections);

		// What the server says about the key that authenticated ("... ssh2: RSA SHA256:..."), not what the client says about itself.
		Assert.IsTrue(
			await sshd.WaitForLogAsync("Accepted publickey for " + sshd.UserName, TimeSpan.FromSeconds(10)),
			"the server did not log a successful public key authentication. Log:" + Environment.NewLine + sshd.Log);
		Assert.Contains(clientKeyType.ServerLogLabel(), sshd.Log, $"the server should have authenticated the {clientKeyType} client key. Log:{Environment.NewLine}{sshd.Log}");
	}
}
