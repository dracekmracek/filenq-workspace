// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Sockets;
using System.Text;
using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.TestSupport;

namespace FilenQ.Remote.Tests;

/// <summary>
/// A forward opened through the connector, against a real OpenSSH server and a small echo server behind it: the questions are the ones of every other
/// connection (the key of the server first, nothing sent before it is trusted), and what a person sends to the port of the forward arrives at the
/// destination. The server cannot check a password (see docs/KNOWN_LIMITATIONS.md), so the logins here are by key.
/// </summary>
[TestClass]
public sealed class RemoteConnectorTunnelTests
{
	private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_new_server_is_asked_about_once_a_yes_trusts_it_and_the_forward_that_opens_reaches_the_destination()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		Harness harness = new();
		harness.Interaction.OnHostKey = _ => true;
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd);

		await using SshTunnel tunnel = await harness.Connector.ConnectTunnelAsync(profile, endpoint, "127.0.0.1", echo.Port, Token);

		Assert.HasCount(1, harness.Interaction.HostKeyPrompts);
		Assert.AreEqual(sshd.HostKey, harness.Interaction.HostKeyPrompts[0].Key);
		Assert.AreEqual(1, harness.Interaction.Questions, "nothing else is asked: the key needs no password");
		Assert.AreEqual(SshTunnelState.Running, tunnel.State);
		Assert.IsTrue(IPAddress.IsLoopback(tunnel.LocalEndPoint.Address), "the forward is for this computer alone");
		Assert.AreNotEqual(0, tunnel.LocalEndPoint.Port);

		Assert.AreEqual("sent through the forward", await EchoAsync(tunnel, "sent through the forward", Token));
		Assert.HasCount(1, await harness.HostKeys.GetKeysAsync(TestProfiles.EndpointOf(sshd), Token), "the answer was kept");

		await using SshTunnel second = await harness.Connector.ConnectTunnelAsync(profile, endpoint, "127.0.0.1", echo.Port, Token);

		Assert.AreEqual(1, harness.Interaction.Questions, "the next forward through the same server asks nothing");
		Assert.AreNotEqual(tunnel.LocalEndPoint.Port, second.LocalEndPoint.Port, "each forward has a port of its own");
		Assert.AreEqual("and through the second", await EchoAsync(second, "and through the second", Token));

		Assert.AreEqual(2, harness.Logger.Messages.Count(message => message.Contains($"for a forward to 127.0.0.1:{echo.Port}", StringComparison.Ordinal)), "each forward says what it connects for");
		Assert.IsFalse(harness.Logger.All.Contains("over SFTP", StringComparison.Ordinal), "and none says that it is files");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_forward_that_was_disposed_listens_no_more()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd);

		SshTunnel tunnel = await harness.Connector.ConnectTunnelAsync(profile, endpoint, "127.0.0.1", echo.Port, Token);
		IPEndPoint address = tunnel.LocalEndPoint;

		Assert.AreEqual("alive", await EchoAsync(tunnel, "alive", Token));

		await tunnel.DisposeAsync();

		Assert.AreEqual(SshTunnelState.Stopped, tunnel.State);

		using Socket socket = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
		await Assert.ThrowsAsync<SocketException>(async () => await socket.ConnectAsync(address, Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_no_to_the_key_question_opens_no_forward_and_sends_nothing()
	{
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync());
		Harness harness = new();
		harness.Interaction.OnHostKey = _ => false;
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectTunnelAsync(profile, endpoint, "127.0.0.1", 5432, Token));

		Assert.AreEqual(RemoteConnectionFailure.HostKeyDeclined, failure.Reason);
		Assert.AreEqual(TestProfiles.EndpointOf(sshd), failure.Endpoint);
		Assert.AreEqual(1, harness.Interaction.Questions);
		await ServerAssert.NothingWasSentAsync(sshd);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_key_that_has_changed_is_refused_for_a_forward_without_a_question()
	{
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync());
		Harness harness = new();
		await harness.HostKeys.AddAsync(new TrustedHostKey(TestProfiles.EndpointOf(sshd), TestKeys.Key(7), Harness.Now), Token);
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectTunnelAsync(profile, endpoint, "127.0.0.1", 5432, Token));

		Assert.AreEqual(RemoteConnectionFailure.HostKeyChanged, failure.Reason);
		Assert.AreEqual(0, harness.Interaction.Questions, "a changed key is never a question that a yes settles");
		await ServerAssert.NothingWasSentAsync(sshd);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_canceled_token_stops_the_forward_before_a_question_is_asked_or_a_connection_is_made()
	{
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync());
		Harness harness = new();
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd);
		int baseline = await ServerAssert.BaselineAsync(sshd);

		using CancellationTokenSource canceled = new();

		await canceled.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(() => harness.Connector.ConnectTunnelAsync(profile, endpoint, "127.0.0.1", 5432, canceled.Token));

		Assert.AreEqual(0, harness.Interaction.Questions);
		await ServerAssert.NoConnectionAsync(sshd, baseline);
	}

	[TestMethod]
	public async Task What_is_asked_for_is_checked_before_anything_else_happens()
	{
		Harness harness = new();
		(HostProfile profile, SshEndpoint endpoint) = Offline();

		await Assert.ThrowsAsync<ArgumentNullException>(() => harness.Connector.ConnectTunnelAsync(null!, endpoint, "db.example.test", 5432, Token));
		await Assert.ThrowsAsync<ArgumentNullException>(() => harness.Connector.ConnectTunnelAsync(profile, null!, "db.example.test", 5432, Token));
		await Assert.ThrowsAsync<ArgumentNullException>(() => harness.Connector.ConnectTunnelAsync(profile, endpoint, null!, 5432, Token));
		await Assert.ThrowsAsync<ArgumentException>(() => harness.Connector.ConnectTunnelAsync(profile, endpoint, "  ", 5432, Token));
		await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => harness.Connector.ConnectTunnelAsync(profile, endpoint, "db.example.test", 0, Token));
		await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => harness.Connector.ConnectTunnelAsync(profile, endpoint, "db.example.test", 65536, Token));
		await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => harness.Connector.ConnectTunnelAsync(profile, endpoint, "db.example.test", 5432, -1, Token));
		await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => harness.Connector.ConnectTunnelAsync(profile, endpoint, "db.example.test", 5432, 65536, Token));

		// An endpoint of another profile is not a way to reach this one.
		(_, SshEndpoint stranger) = Offline();
		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectTunnelAsync(profile, stranger, "db.example.test", 5432, Token));

		Assert.AreEqual(RemoteConnectionFailure.InvalidProfile, failure.Reason);
		Assert.AreEqual(0, harness.Interaction.Questions, "nothing was asked and nothing was connected");
	}

	[TestMethod]
	public async Task The_forward_is_asked_for_with_what_the_endpoint_says()
	{
		Harness harness = new();
		(HostProfile profile, SshEndpoint endpoint) = Offline(customize: static endpoint => endpoint with
		{
			Host = "jump.example.test",
			Port = 2222,
			UserName = "operator",
			LegacyAlgorithms = LegacySshAlgorithms.DiffieHellmanSha1 | LegacySshAlgorithms.CbcCiphers,
			HostKeyPin = TestKeys.Key(3).FingerprintSha256,
		});
		SshTunnelOptions? seen = null;

		harness.Connector.StartTunnelAsync = (options, _) =>
		{
			seen = options;

			throw new SshTunnelException(SshTunnelFailureReason.ForwardingFailed, "stop here");
		};

		await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectTunnelAsync(profile, endpoint, "db.internal.example.test", 6543, Token));

		Assert.IsNotNull(seen);
		Assert.AreEqual("jump.example.test", seen.Host);
		Assert.AreEqual(2222, seen.Port);
		Assert.AreEqual("operator", seen.UserName);
		Assert.AreEqual("db.internal.example.test", seen.RemoteHost);
		Assert.AreEqual(6543, seen.RemotePort);
		Assert.AreEqual(SshLegacyAlgorithms.DiffieHellmanSha1 | SshLegacyAlgorithms.CbcCiphers, seen.LegacyAlgorithms);
		CollectionAssert.AreEqual(new[] { TestKeys.Key(3).FingerprintSha256 }, seen.PinnedHostKeyFingerprints?.ToArray(), "the pin of the endpoint decides, as for every connection");
		Assert.AreSame(harness.HostKeys, seen.HostKeys);
		Assert.IsInstanceOfType<PrivateKeyAuthentication>(seen.Authentication);
		Assert.IsTrue(IPAddress.IsLoopback(seen.LocalAddress));
		Assert.AreEqual(0, seen.LocalPort, "a free port");
		Assert.AreEqual(0, harness.Interaction.Questions, "a pinned key needs no question");
	}

	[TestMethod]
	[DataRow(0)]
	[DataRow(1)]
	[DataRow(13389)]
	[DataRow(65535)]
	public async Task The_port_of_this_computer_that_was_asked_for_is_the_port_that_the_forward_is_started_on(int port)
	{
		Harness harness = new();
		(HostProfile profile, SshEndpoint endpoint) = Offline(customize: static endpoint => endpoint with { HostKeyPin = TestKeys.Key(3).FingerprintSha256 });
		SshTunnelOptions? seen = null;

		harness.Connector.StartTunnelAsync = (options, _) =>
		{
			seen = options;

			throw new SshTunnelException(SshTunnelFailureReason.ForwardingFailed, "stop here");
		};

		await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectTunnelAsync(profile, endpoint, "db.example.test", 5432, port, Token));

		Assert.IsNotNull(seen);
		Assert.AreEqual(port, seen.LocalPort);
		Assert.IsTrue(IPAddress.IsLoopback(seen.LocalAddress), "and it is still for this computer alone");
	}

	[TestMethod]
	public async Task A_local_port_that_cannot_be_opened_is_a_failure_of_its_own_with_the_cause_kept_and_the_reason_logged()
	{
		Harness harness = new();
		(HostProfile profile, SshEndpoint endpoint) = Offline(customize: static endpoint => endpoint with { HostKeyPin = TestKeys.Key(3).FingerprintSha256 });
		SshTunnelException cause = new(SshTunnelFailureReason.ForwardingFailed, "The local listener could not be started.");

		harness.Connector.StartTunnelAsync = (_, _) => throw cause;

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectTunnelAsync(profile, endpoint, "db.example.test", 5432, Token));

		Assert.AreEqual(RemoteConnectionFailure.TunnelFailed, failure.Reason);
		Assert.AreEqual(new HostEndpoint("ssh.example.test", 22), failure.Endpoint);
		Assert.AreSame(cause, failure.InnerException);
		StringAssert.Contains(failure.Message, "ssh.example.test", "the message says which server it was");
		Assert.IsTrue(harness.Logger.All.Contains("failed: TunnelFailed", StringComparison.Ordinal), "the failure is logged with its reason");

		RemoteFailureDescription described = RemoteFailureDescription.Describe(failure);

		Assert.AreEqual("The connection through the server could not be set up", described.Title);
		Assert.IsFalse(string.IsNullOrWhiteSpace(described.Message));
	}

	private static async Task<string> EchoAsync(SshTunnel tunnel, string text, CancellationToken cancellationToken)
	{
		using TcpClient client = new();
		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

		timeout.CancelAfter(Patience);
		await client.ConnectAsync(tunnel.LocalEndPoint, timeout.Token);

		NetworkStream stream = client.GetStream();
		byte[] sent = Encoding.UTF8.GetBytes(text);
		byte[] received = new byte[sent.Length];

		await stream.WriteAsync(sent, timeout.Token);
		await stream.ReadExactlyAsync(received, timeout.Token);

		return Encoding.UTF8.GetString(received);
	}

	/// <summary>A profile with one SSH endpoint that names a server which does not exist and that is never connected to: the tests that use it stop before the network.</summary>
	private static (HostProfile Profile, SshEndpoint Endpoint) Offline(Func<SshEndpoint, SshEndpoint>? customize = null)
	{
		SshEndpoint endpoint = new()
		{
			Id = Guid.NewGuid(),
			Host = "ssh.example.test",
			UserName = "admin",
			Authentication = SshAuthMethod.PrivateKey,
			PrivateKeyPath = Path.Combine(Path.GetTempPath(), "filenq-tunnel-test-missing-key"),
		};

		endpoint = customize?.Invoke(endpoint) ?? endpoint;

		HostProfile profile = new()
		{
			Id = Guid.NewGuid(),
			Name = "offline",
			Address = "ssh.example.test",
			Endpoints = [endpoint],
		};

		return (profile, endpoint);
	}
}
