// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using FilenQ.TestSupport;

namespace FilenQ.Connections.Tests;

/// <summary>
/// Host key verification against a real OpenSSH server. The decisive property in every test: when the key is not
/// trusted, the connection ends before authentication, so no credential is ever offered to an unverified server.
/// </summary>
[TestClass]
public sealed class SshTunnelHostKeyTests
{
	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Unknown_host_is_refused_before_authentication_and_works_after_the_user_trusts_the_key()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		InMemoryHostKeyStore store = new();
		SshTunnelOptions options = TunnelTestHelpers.Options(sshd, store, echo.Port);

		// First contact: refused, and the exception carries what a UI needs to ask the user.
		SshHostKeyVerificationException refused = await Assert.ThrowsAsync<SshHostKeyVerificationException>(
			() => SshTunnel.StartAsync(options, TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.HostKeyRejected, refused.Reason);
		Assert.AreEqual(HostKeyTrust.UnknownHost, refused.Verdict.Trust);
		Assert.AreEqual(TunnelTestHelpers.EndpointOf(sshd), refused.Endpoint);

		// The fingerprint we show the user must equal what OpenSSH itself computes for the same key.
		Assert.AreEqual(sshd.HostKeyFingerprintFromSshKeygen, refused.Verdict.Presented.FingerprintSha256);
		Assert.AreEqual(sshd.HostKey, refused.Verdict.Presented);
		Assert.AreEqual("ssh-ed25519", refused.Verdict.Presented.KeyType);

		await TunnelTestHelpers.AssertNoAuthenticationAttemptAsync(sshd);
		Assert.AreEqual(0, echo.AcceptedConnections, "nothing may reach the destination through an unverified server");
		Assert.IsEmpty(await store.GetKeysAsync(TunnelTestHelpers.EndpointOf(sshd), TestContext.CancellationToken), "the tunnel must never trust a key on its own");

		// The user approves the displayed fingerprint; the application stores it and retries.
		await store.AddAsync(new TrustedHostKey(refused.Endpoint, refused.Verdict.Presented, DateTimeOffset.UtcNow), TestContext.CancellationToken);

		await using SshTunnel tunnel = await SshTunnel.StartAsync(options, TestContext.CancellationToken);

		Assert.AreEqual(SshTunnelState.Running, tunnel.State);
		Assert.IsTrue(IPAddressIsLoopback(tunnel.LocalEndPoint), "the local listener must be loopback-only by default");
		Assert.IsGreaterThan(0, tunnel.LocalEndPoint.Port);

		await TunnelTestHelpers.AssertEchoAsync(tunnel.LocalEndPoint, 64 * 1024, TestContext.CancellationToken);
		Assert.AreEqual(1, echo.AcceptedConnections);
		Assert.Contains("Accepted publickey", sshd.Log, "positive control: the server does log authentication, so the earlier absence was meaningful");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_pinned_fingerprint_authorizes_a_host_without_touching_the_store()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		InMemoryHostKeyStore store = new();

		// The pin comes from ssh-keygen, an implementation independent of ours.
		SshTunnelOptions options = TunnelTestHelpers.Options(sshd, store, echo.Port, pins: [sshd.HostKeyFingerprintFromSshKeygen]);

		await using SshTunnel tunnel = await SshTunnel.StartAsync(options, TestContext.CancellationToken);

		await TunnelTestHelpers.AssertEchoAsync(tunnel.LocalEndPoint, 1024, TestContext.CancellationToken);
		Assert.IsEmpty(await store.GetKeysAsync(TunnelTestHelpers.EndpointOf(sshd), TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_wrong_pin_is_refused_even_if_the_key_is_stored_and_before_authentication()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		InMemoryHostKeyStore store = new();
		await TunnelTestHelpers.TrustAsync(store, sshd, TestContext.CancellationToken);

		SshTunnelOptions options = TunnelTestHelpers.Options(sshd, store, echo.Port, pins: [TestKeys.Key(1).FingerprintSha256]);

		SshHostKeyVerificationException refused = await Assert.ThrowsAsync<SshHostKeyVerificationException>(
			() => SshTunnel.StartAsync(options, TestContext.CancellationToken));

		Assert.AreEqual(HostKeyTrust.PinMismatch, refused.Verdict.Trust);
		await TunnelTestHelpers.AssertNoAuthenticationAttemptAsync(sshd);
		Assert.AreEqual(0, echo.AcceptedConnections);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_changed_host_key_is_refused_cannot_be_approved_through_and_needs_an_explicit_forget()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture original = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		await using SshdFixture impostor = await SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] });
		Assert.AreNotEqual(original.HostKey, impostor.HostKey, "the two servers must have different host keys for this scenario");

		// The user previously trusted the original server's key for the address now served by a different key.
		InMemoryHostKeyStore store = new();
		HostEndpoint address = TunnelTestHelpers.EndpointOf(impostor);
		await store.AddAsync(new TrustedHostKey(address, original.HostKey, DateTimeOffset.UtcNow), TestContext.CancellationToken);

		SshTunnelOptions options = TunnelTestHelpers.Options(impostor, store, echo.Port);

		SshHostKeyVerificationException refused = await Assert.ThrowsAsync<SshHostKeyVerificationException>(
			() => SshTunnel.StartAsync(options, TestContext.CancellationToken));

		Assert.AreEqual(HostKeyTrust.KeyChanged, refused.Verdict.Trust);
		Assert.AreEqual(impostor.HostKey, refused.Verdict.Presented);
		CollectionAssert.AreEqual(new[] { original.HostKey }, refused.Verdict.Expected.ToArray());
		Assert.Contains("CHANGED", refused.Message);
		await TunnelTestHelpers.AssertNoAuthenticationAttemptAsync(impostor);
		Assert.AreEqual(0, echo.AcceptedConnections);

		// A UI that naively "approves" the new key cannot replace the trusted one.
		await Assert.ThrowsAsync<HostKeyConflictException>(
			async () => await store.AddAsync(new TrustedHostKey(address, refused.Verdict.Presented, DateTimeOffset.UtcNow), TestContext.CancellationToken));

		// Still refused, because the store is unchanged.
		await Assert.ThrowsAsync<SshHostKeyVerificationException>(() => SshTunnel.StartAsync(options, TestContext.CancellationToken));

		// Only a deliberate "forget host key" reopens the question, and it comes back as an unknown host to be confirmed again.
		await store.RemoveHostAsync(address, TestContext.CancellationToken);
		SshHostKeyVerificationException unknownAgain = await Assert.ThrowsAsync<SshHostKeyVerificationException>(
			() => SshTunnel.StartAsync(options, TestContext.CancellationToken));
		Assert.AreEqual(HostKeyTrust.UnknownHost, unknownAgain.Verdict.Trust);

		await store.AddAsync(new TrustedHostKey(address, unknownAgain.Verdict.Presented, DateTimeOffset.UtcNow), TestContext.CancellationToken);
		await using SshTunnel tunnel = await SshTunnel.StartAsync(options, TestContext.CancellationToken);
		await TunnelTestHelpers.AssertEchoAsync(tunnel.LocalEndPoint, 2048, TestContext.CancellationToken);
	}

	private static bool IPAddressIsLoopback(System.Net.IPEndPoint endpoint)
		=> System.Net.IPAddress.IsLoopback(endpoint.Address);
}
