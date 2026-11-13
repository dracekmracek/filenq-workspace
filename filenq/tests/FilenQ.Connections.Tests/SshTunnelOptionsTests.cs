// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;

namespace FilenQ.Connections.Tests;

/// <summary>
/// Option validation happens before any I/O. A valid configuration is recognized by getting past validation and
/// failing later, on the (deliberately missing) private key file, without touching the network.
/// </summary>
[TestClass]
public sealed class SshTunnelOptionsTests
{
	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	public async Task A_valid_configuration_passes_validation_and_fails_only_on_the_missing_key()
	{
		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(() => SshTunnel.StartAsync(Make(), TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.KeyLoadFailed, failure.Reason);
	}

	[TestMethod]
	public async Task Out_of_range_ports_are_rejected()
	{
		await AssertInvalidAsync(Make(port: 0));
		await AssertInvalidAsync(Make(port: 65536));
		await AssertInvalidAsync(Make(remotePort: 0));
		await AssertInvalidAsync(Make(remotePort: 70000));
		await AssertInvalidAsync(Make(localPort: -1));
		await AssertInvalidAsync(Make(localPort: 65536));
	}

	[TestMethod]
	public async Task Blank_names_are_rejected()
	{
		await AssertInvalidAsync(Make(host: " "));
		await AssertInvalidAsync(Make(userName: ""));
		await AssertInvalidAsync(Make(remoteHost: " "));
	}

	[TestMethod]
	public async Task Timeouts_must_be_sane()
	{
		await AssertInvalidAsync(Make(connectTimeout: TimeSpan.Zero));
		await AssertInvalidAsync(Make(connectTimeout: TimeSpan.FromSeconds(-1)));
		await AssertInvalidAsync(Make(connectTimeout: TimeSpan.FromMinutes(6)));
		await AssertInvalidAsync(Make(keepAlive: TimeSpan.FromSeconds(-1)));
		await AssertInvalidAsync(Make(keepAlive: TimeSpan.FromMilliseconds(100)));

		// Zero disables keep-alives and is valid.
		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(() => SshTunnel.StartAsync(Make(keepAlive: TimeSpan.Zero), TestContext.CancellationToken));
		Assert.AreEqual(SshConnectionFailureReason.KeyLoadFailed, failure.Reason);
	}

	[TestMethod]
	public async Task Exposing_the_forwarded_port_beyond_loopback_needs_an_explicit_opt_in()
	{
		await AssertInvalidAsync(Make(localAddress: IPAddress.Any));
		await AssertInvalidAsync(Make(localAddress: IPAddress.Parse("192.0.2.10")));

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => SshTunnel.StartAsync(Make(localAddress: IPAddress.Any, allowNonLoopback: true), TestContext.CancellationToken));
		Assert.AreEqual(SshConnectionFailureReason.KeyLoadFailed, failure.Reason, "with the opt-in, validation passes");

		Assert.AreEqual(SshConnectionFailureReason.KeyLoadFailed, (await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => SshTunnel.StartAsync(Make(localAddress: IPAddress.IPv6Loopback), TestContext.CancellationToken))).Reason, "IPv6 loopback is loopback");
	}

	[TestMethod]
	public async Task Pinned_fingerprints_must_be_well_formed_sha256()
	{
		await AssertInvalidAsync(Make(pins: ["SHA256:short"]));
		await AssertInvalidAsync(Make(pins: ["MD5:aa:bb:cc:dd:ee:ff:00:11:22:33:44:55:66:77:88:99"]));
		await AssertInvalidAsync(Make(pins: [TestKeys.Key(1).FingerprintSha256, "not a fingerprint"]));

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => SshTunnel.StartAsync(Make(pins: [TestKeys.Key(1).FingerprintSha256]), TestContext.CancellationToken));
		Assert.AreEqual(SshConnectionFailureReason.KeyLoadFailed, failure.Reason);
	}

	private async Task AssertInvalidAsync(SshTunnelOptions options)
		=> await Assert.ThrowsAsync<ArgumentException>(() => SshTunnel.StartAsync(options, TestContext.CancellationToken));

	private static SshTunnelOptions Make(
		string host = "ssh.example.test",
		int port = 22,
		string userName = "admin",
		string remoteHost = "db.internal.example.test",
		int remotePort = 5432,
		int localPort = 0,
		IPAddress? localAddress = null,
		bool allowNonLoopback = false,
		TimeSpan? connectTimeout = null,
		TimeSpan? keepAlive = null,
		IReadOnlyCollection<string>? pins = null)
	{
		return new SshTunnelOptions
		{
			Host = host,
			Port = port,
			UserName = userName,
			Authentication = new PrivateKeyAuthentication(Path.Combine(Path.GetTempPath(), "filenq-options-test-missing-key")),
			HostKeys = new InMemoryHostKeyStore(),
			RemoteHost = remoteHost,
			RemotePort = remotePort,
			LocalPort = localPort,
			LocalAddress = localAddress ?? IPAddress.Loopback,
			AllowNonLoopbackLocalAddress = allowNonLoopback,
			ConnectTimeout = connectTimeout ?? TimeSpan.FromSeconds(5),
			KeepAliveInterval = keepAlive ?? TimeSpan.FromSeconds(30),
			PinnedHostKeyFingerprints = pins,
		};
	}
}
