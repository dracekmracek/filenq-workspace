// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using Microsoft.Extensions.Logging.Abstractions;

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

	[TestMethod]
	public void Options_that_describe_a_connection_become_the_options_of_a_tunnel_with_every_setting_kept()
	{
		InMemoryHostKeyStore hostKeys = new();
		PasswordAuthentication authentication = new(static _ => ValueTask.FromResult<string?>("not used"));
		string[] pins = [TestKeys.Key(2).FingerprintSha256];
		NullLogger logger = NullLogger.Instance;

		SshConnectionOptions connection = new()
		{
			Host = "jump.example.test",
			Port = 2222,
			UserName = "operator",
			Authentication = authentication,
			HostKeys = hostKeys,
			PinnedHostKeyFingerprints = pins,
			LegacyAlgorithms = SshLegacyAlgorithms.CbcCiphers | SshLegacyAlgorithms.HmacSha1,
			ConnectTimeout = TimeSpan.FromSeconds(7),
			LoginTimeout = TimeSpan.FromSeconds(90),
			KeepAliveInterval = TimeSpan.FromSeconds(11),
			Logger = logger,
		};

		SshTunnelOptions tunnel = SshTunnelOptions.From(connection, "db.internal.example.test", 6543);

		Assert.AreEqual("jump.example.test", tunnel.Host);
		Assert.AreEqual(2222, tunnel.Port);
		Assert.AreEqual("operator", tunnel.UserName);
		Assert.AreSame(authentication, tunnel.Authentication);
		Assert.AreSame(hostKeys, tunnel.HostKeys);
		Assert.AreSame(pins, tunnel.PinnedHostKeyFingerprints);
		Assert.AreEqual(SshLegacyAlgorithms.CbcCiphers | SshLegacyAlgorithms.HmacSha1, tunnel.LegacyAlgorithms);
		Assert.AreEqual(TimeSpan.FromSeconds(7), tunnel.ConnectTimeout);
		Assert.AreEqual(TimeSpan.FromSeconds(90), tunnel.LoginTimeout, "a login that a person answers must have the time that it was given when it is the login of a tunnel");
		Assert.AreEqual(TimeSpan.FromSeconds(11), tunnel.KeepAliveInterval);
		Assert.AreSame(logger, tunnel.Logger);
		Assert.AreEqual("db.internal.example.test", tunnel.RemoteHost);
		Assert.AreEqual(6543, tunnel.RemotePort);
		Assert.AreEqual(IPAddress.Loopback, tunnel.LocalAddress, "the listener is the default one");
		Assert.AreEqual(0, tunnel.LocalPort, "a free port");
		Assert.IsFalse(tunnel.AllowNonLoopbackLocalAddress);

		// A setting that is added to the connection must be carried over by From, and this test must be taught about it.
		string[] settings = [.. typeof(SshConnectionOptions).GetProperties().Select(static property => property.Name).Order(StringComparer.Ordinal)];

		CollectionAssert.AreEqual(
			new[] { "Authentication", "ConnectTimeout", "Host", "HostKeys", "JumpRoute", "KeepAliveInterval", "LegacyAlgorithms", "Logger", "LoginTimeout", "PinnedHostKeyFingerprints", "Port", "UserName" },
			settings,
			"a setting of SshConnectionOptions was added or removed: SshTunnelOptions.From and this test must follow");
	}

	[TestMethod]
	public void Options_of_a_tunnel_cannot_be_made_from_nothing_and_keep_the_defaults_of_the_connection()
	{
		Assert.Throws<ArgumentNullException>(() => SshTunnelOptions.From(null!, "db.example.test", 5432));

		SshConnectionOptions connection = new()
		{
			Host = "jump.example.test",
			UserName = "operator",
			Authentication = new PasswordAuthentication(static _ => ValueTask.FromResult<string?>("not used")),
			HostKeys = new InMemoryHostKeyStore(),
		};

		Assert.AreEqual(5432, SshTunnelOptions.From(connection, "db.example.test", 5432).RemotePort);
		Assert.AreEqual(22, SshTunnelOptions.From(connection, "db.example.test", 5432).Port, "the default port of the connection stays the default");
		Assert.IsNull(SshTunnelOptions.From(connection, "db.example.test", 5432).LoginTimeout, "a connection without a login timeout makes a tunnel without one");
	}

	[TestMethod]
	public async Task A_tunnel_made_from_a_connection_listens_on_the_port_that_was_asked_for_and_only_on_the_loopback_address()
	{
		SshConnectionOptions connection = new()
		{
			Host = "jump.example.test",
			UserName = "operator",
			Authentication = new PrivateKeyAuthentication(Path.Combine(Path.GetTempPath(), "filenq-options-test-missing-key")),
			HostKeys = new InMemoryHostKeyStore(),
		};

		SshTunnelOptions fixedPort = SshTunnelOptions.From(connection, "db.example.test", 5432, 15432);

		Assert.AreEqual(15432, fixedPort.LocalPort);
		Assert.AreEqual(IPAddress.Loopback, fixedPort.LocalAddress);
		Assert.IsFalse(fixedPort.AllowNonLoopbackLocalAddress);
		Assert.AreEqual(0, SshTunnelOptions.From(connection, "db.example.test", 5432).LocalPort, "without a port, a free one");
		Assert.AreEqual(65535, SshTunnelOptions.From(connection, "db.example.test", 5432, 65535).LocalPort);

		// The port is checked where every setting of a tunnel is, before anything is sent.
		await AssertInvalidAsync(SshTunnelOptions.From(connection, "db.example.test", 5432, 65536));
		await AssertInvalidAsync(SshTunnelOptions.From(connection, "db.example.test", 5432, -1));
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
