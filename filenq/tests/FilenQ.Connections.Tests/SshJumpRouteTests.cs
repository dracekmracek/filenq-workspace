// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using FilenQ.TestSupport;
using Microsoft.Extensions.Logging;

namespace FilenQ.Connections.Tests;

/// <summary>
/// Reaching a server through jump hosts, against real OpenSSH servers on the loopback address: one acts as the jump host (it permits forwarding to the
/// next server only), another as the server behind it, and a TCP echo server behind that proves that bytes arrive. The decisive property in every test is
/// the one of a direct connection: nothing is sent to a server whose host key is not trusted, and every server is judged by its own key, its own
/// pin and its own credentials.
/// </summary>
[TestClass]
public sealed class SshJumpRouteTests
{
	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Every_server_on_the_way_is_judged_by_its_own_key_before_a_credential_is_sent_to_it()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture target = await StartAsync(echo.Port);
		await using SshdFixture jump = await StartAsync(target.Port);
		InMemoryHostKeyStore store = new();

		// The jump host comes first and is refused: nothing was sent to it, and nothing could have reached the server behind it.
		SshHostKeyVerificationException jumpRefused = await Assert.ThrowsAsync<SshHostKeyVerificationException>(() => SshJumpRoute.OpenAsync(Hop(jump, store), TestContext.CancellationToken));

		Assert.AreEqual(HostKeyTrust.UnknownHost, jumpRefused.Verdict.Trust);
		Assert.AreEqual(EndpointOf(jump), jumpRefused.Endpoint);
		Assert.AreEqual(EndpointOf(jump), jumpRefused.Server);
		Assert.AreEqual(jump.HostKey, jumpRefused.Verdict.Presented);
		await TunnelTestHelpers.AssertNoAuthenticationAttemptAsync(jump);
		Assert.AreEqual(0, await target.CountConnectionsAsync(), "the server behind the jump host was not contacted");
		Assert.IsEmpty(await store.GetKeysAsync(EndpointOf(jump), TestContext.CancellationToken), "a route never trusts a key on its own");

		await Trust(store, jump);

		await using SshJumpRoute route = await SshJumpRoute.OpenAsync(Hop(jump, store), TestContext.CancellationToken);

		Assert.AreEqual(EndpointOf(jump), route.Endpoint);
		Assert.AreEqual(1, route.Depth);
		Assert.IsTrue(route.IsConnected);
		Assert.Contains("Accepted publickey", jump.Log, "positive control: the jump host does log authentication, so the earlier absence meant something");

		// The server behind it is refused in the same way, and the key that is shown is its own, not the jump host's.
		SshTunnelOptions tunnelOptions = SshTunnelOptions.From(Hop(target, store, route), "127.0.0.1", echo.Port);
		Assert.AreSame(route, tunnelOptions.JumpRoute, "the tunnel is made through the same route");

		SshHostKeyVerificationException refused = await Assert.ThrowsAsync<SshHostKeyVerificationException>(() => SshTunnel.StartAsync(tunnelOptions, TestContext.CancellationToken));

		Assert.AreEqual(HostKeyTrust.UnknownHost, refused.Verdict.Trust);
		Assert.AreEqual(EndpointOf(target), refused.Endpoint, "the server is asked about at its own address, not at the port of the forward");
		Assert.AreEqual(EndpointOf(target), refused.Server);
		Assert.AreEqual(target.HostKey, refused.Verdict.Presented);
		Assert.AreNotEqual(jump.HostKey, refused.Verdict.Presented);
		await TunnelTestHelpers.AssertNoAuthenticationAttemptAsync(target);
		Assert.AreEqual(0, echo.AcceptedConnections);
		Assert.IsEmpty(await store.GetKeysAsync(EndpointOf(target), TestContext.CancellationToken));

		// Trusted under the server's own address, the connection works; the jump host's key was never what vouched for it.
		await Trust(store, target);

		await using SshTunnel tunnel = await SshTunnel.StartAsync(tunnelOptions, TestContext.CancellationToken);

		await TunnelTestHelpers.AssertEchoAsync(tunnel.LocalEndPoint, 64 * 1024, TestContext.CancellationToken);
		Assert.AreEqual(1, echo.AcceptedConnections);
		Assert.Contains("Accepted publickey", target.Log);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_changed_key_of_the_server_behind_a_jump_host_is_refused_naming_that_server()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture target = await StartAsync(echo.Port);
		await using SshdFixture jump = await StartAsync(target.Port);
		InMemoryHostKeyStore store = new();
		await Trust(store, jump);

		// Another key is trusted for the server: what it presents now is a change.
		HostPublicKey other = TestKeys.Key(9);
		await store.AddAsync(new TrustedHostKey(EndpointOf(target), other, DateTimeOffset.UtcNow), TestContext.CancellationToken);

		await using SshJumpRoute route = await SshJumpRoute.OpenAsync(Hop(jump, store), TestContext.CancellationToken);

		SshHostKeyVerificationException refused = await Assert.ThrowsAsync<SshHostKeyVerificationException>(
			() => SshTunnel.StartAsync(SshTunnelOptions.From(Hop(target, store, route), "127.0.0.1", echo.Port), TestContext.CancellationToken));

		Assert.AreEqual(HostKeyTrust.KeyChanged, refused.Verdict.Trust);
		Assert.AreEqual(EndpointOf(target), refused.Server);
		CollectionAssert.AreEqual(new[] { other }, refused.Verdict.Expected.ToArray());
		Assert.AreEqual(target.HostKey, refused.Verdict.Presented);
		await TunnelTestHelpers.AssertNoAuthenticationAttemptAsync(target);
		Assert.AreEqual(0, echo.AcceptedConnections);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Each_server_has_its_own_pin_and_a_wrong_pin_stops_the_connection_even_when_the_store_trusts_the_key()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture target = await StartAsync(echo.Port);
		await using SshdFixture jump = await StartAsync(target.Port);
		InMemoryHostKeyStore store = new();

		// The jump host is reached by its pin alone; the store knows nothing about it.
		await using SshJumpRoute route = await SshJumpRoute.OpenAsync(Hop(jump, store, pins: [jump.HostKeyFingerprintFromSshKeygen]), TestContext.CancellationToken);

		Assert.IsEmpty(await store.GetKeysAsync(EndpointOf(jump), TestContext.CancellationToken), "a pin does not touch the store");

		// The key of the server is in the store, but the pin says another: the pin decides.
		await Trust(store, target);

		SshHostKeyVerificationException refused = await Assert.ThrowsAsync<SshHostKeyVerificationException>(
			() => SshTunnel.StartAsync(SshTunnelOptions.From(Hop(target, store, route, pins: [TestKeys.Key(4).FingerprintSha256]), "127.0.0.1", echo.Port), TestContext.CancellationToken));

		Assert.AreEqual(HostKeyTrust.PinMismatch, refused.Verdict.Trust);
		Assert.AreEqual(EndpointOf(target), refused.Server);
		await TunnelTestHelpers.AssertNoAuthenticationAttemptAsync(target);

		// The pin of the jump host does not stand for the server: with its own right pin the server works.
		await using SshTunnel tunnel = await SshTunnel.StartAsync(
			SshTunnelOptions.From(Hop(target, store, route, pins: [target.HostKeyFingerprintFromSshKeygen]), "127.0.0.1", echo.Port),
			TestContext.CancellationToken);

		await TunnelTestHelpers.AssertEchoAsync(tunnel.LocalEndPoint, 1024, TestContext.CancellationToken);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_refuses_the_credentials_is_named_whether_it_is_the_jump_host_or_the_one_behind_it()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture target = await StartAsync(echo.Port);
		await using SshdFixture jump = await StartAsync(target.Port);
		InMemoryHostKeyStore store = new();
		await Trust(store, jump);
		await Trust(store, target);

		SshConnectionFailedException jumpFailure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => SshJumpRoute.OpenAsync(Hop(jump, store, keyPath: jump.UnauthorizedClientKeyPath), TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.AuthenticationFailed, jumpFailure.Reason);
		Assert.AreEqual(EndpointOf(jump), jumpFailure.Server);
		Assert.AreEqual(0, await target.CountConnectionsAsync(), "nothing was sent on to the server behind it");

		await using SshJumpRoute route = await SshJumpRoute.OpenAsync(Hop(jump, store), TestContext.CancellationToken);

		SshConnectionFailedException targetFailure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => SshTunnel.StartAsync(SshTunnelOptions.From(Hop(target, store, route, keyPath: target.UnauthorizedClientKeyPath), "127.0.0.1", echo.Port), TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.AuthenticationFailed, targetFailure.Reason);
		Assert.AreEqual(EndpointOf(target), targetFailure.Server);
		Assert.IsTrue(route.IsConnected, "the jump host is fine: it is the server behind it that refused");
		Assert.AreEqual(0, echo.AcceptedConnections);

		// A key that cannot be loaded names the server it was for, too.
		string missing = Path.Combine(Path.GetTempPath(), "filenq-no-such-dir", "id_missing");
		SshConnectionFailedException keyFailure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => SshJumpRoute.OpenAsync(Hop(jump, store, keyPath: missing), TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.KeyLoadFailed, keyFailure.Reason);
		Assert.AreEqual(EndpointOf(jump), keyFailure.Server);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_chain_of_two_jump_hosts_carries_the_connection_and_everything_ends_with_it()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture target = await StartAsync(echo.Port);
		await using SshdFixture second = await StartAsync(target.Port);
		await using SshdFixture first = await StartAsync(second.Port);
		InMemoryHostKeyStore store = new();
		await Trust(store, first);
		await Trust(store, second);
		await Trust(store, target);

		SshJumpRoute firstRoute = await SshJumpRoute.OpenAsync(Hop(first, store), TestContext.CancellationToken);
		SshJumpRoute secondRoute = await SshJumpRoute.OpenAsync(Hop(second, store, firstRoute), TestContext.CancellationToken);

		Assert.AreEqual(1, firstRoute.Depth);
		Assert.AreEqual(2, secondRoute.Depth);
		Assert.AreEqual(EndpointOf(second), secondRoute.Endpoint);

		SshTunnel tunnel = await SshTunnel.StartAsync(SshTunnelOptions.From(Hop(target, store, secondRoute), "127.0.0.1", echo.Port), TestContext.CancellationToken);

		await TunnelTestHelpers.AssertEchoAsync(tunnel.LocalEndPoint, 256 * 1024, TestContext.CancellationToken);
		Assert.AreEqual(1, echo.AcceptedConnections);

		// The handles of the caller are not what keeps the chain open: the connection that was made holds on to it.
		await firstRoute.DisposeAsync();
		await secondRoute.DisposeAsync();

		Assert.IsTrue(secondRoute.IsConnected, "a route that still carries a connection stays up");
		await TunnelTestHelpers.AssertEchoAsync(tunnel.LocalEndPoint, 4096, TestContext.CancellationToken);

		await tunnel.DisposeAsync();

		// Ended together: no server is left serving a connection.
		foreach (SshdFixture server in new[] { first, second, target })
			Assert.IsTrue(await NoConnectionsAsync(server), "a server still serves a connection after the tunnel and the routes were disposed. Log:" + Environment.NewLine + server.Log);

		// A route that nothing holds any longer cannot carry a new connection.
		await Assert.ThrowsAsync<ObjectDisposedException>(
			() => SshTunnel.StartAsync(SshTunnelOptions.From(Hop(target, store, secondRoute), "127.0.0.1", echo.Port), TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_chain_is_limited_to_five_jump_hosts()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture hop = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenItself = true }));
		InMemoryHostKeyStore store = new();
		await Trust(store, hop);

		// One server plays every jump host: each hop reaches it again through the one before.
		List<SshJumpRoute> routes = [];

		try
		{
			SshJumpRoute? previous = null;

			for (int depth = 1; depth <= SshConnectionOptions.MaxJumpHosts; depth++)
			{
				previous = await SshJumpRoute.OpenAsync(Hop(hop, store, previous), TestContext.CancellationToken);
				routes.Add(previous);

				Assert.AreEqual(depth, previous.Depth);
			}

			ArgumentException tooLong = await Assert.ThrowsAsync<ArgumentException>(() => SshJumpRoute.OpenAsync(Hop(hop, store, previous), TestContext.CancellationToken));
			Assert.Contains("at most 5", tooLong.Message);
		}
		finally
		{
			foreach (SshJumpRoute route in routes.AsEnumerable().Reverse())
				await route.DisposeAsync();
		}

		Assert.IsTrue(await NoConnectionsAsync(hop), "every hop ended with its route");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_jump_host_that_does_not_permit_the_destination_ends_the_connection_and_the_route_stays_usable()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture target = await StartAsync(echo.Port);
		await using SshdFixture jump = await StartAsync(echo.Port);
		InMemoryHostKeyStore store = new();
		await Trust(store, jump);
		await Trust(store, target);

		await using SshJumpRoute route = await SshJumpRoute.OpenAsync(Hop(jump, store), TestContext.CancellationToken);

		// The jump host permits the echo server only, not the server of the connection.
		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => SshTunnel.StartAsync(SshTunnelOptions.From(Hop(target, store, route), "127.0.0.1", echo.Port), TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.ForwardFailed, failure.Reason, failure.ToString());
		Assert.AreEqual(EndpointOf(target), failure.Server, "the failure is about the server that could not be reached, not about the jump host");
		Assert.Contains($"jump host {EndpointOf(jump)}", failure.Message);
		Assert.IsNotInstanceOfType<SshHostKeyVerificationException>(failure);
		Assert.IsTrue(
			await jump.WaitForLogAsync("but the request was denied", TimeSpan.FromSeconds(10)),
			"the jump host must have refused the channel. Log:" + Environment.NewLine + jump.Log);
		Assert.AreEqual(0, await target.CountConnectionsAsync(), "the server behind it never saw the connection");
		Assert.IsTrue(route.IsConnected, "a refused destination is not a fault of the jump host");

		// Reading the key of that server over the route fails the same way.
		SshConnectionFailedException probeFailure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => SshHostKeyProbe.FetchAsync(EndpointOf(target), route, cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.ForwardFailed, probeFailure.Reason);
		Assert.AreEqual(EndpointOf(target), probeFailure.Server);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Several_connections_share_one_route_and_each_ends_on_its_own()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture target = await StartAsync(echo.Port);
		await using SshdFixture jump = await StartAsync(target.Port);
		InMemoryHostKeyStore store = new();
		await Trust(store, jump);
		await Trust(store, target);

		SshJumpRoute route = await SshJumpRoute.OpenAsync(Hop(jump, store), TestContext.CancellationToken);

		SshTunnel first = await SshTunnel.StartAsync(SshTunnelOptions.From(Hop(target, store, route), "127.0.0.1", echo.Port), TestContext.CancellationToken);
		SshTunnel second = await SshTunnel.StartAsync(SshTunnelOptions.From(Hop(target, store, route), "127.0.0.1", echo.Port), TestContext.CancellationToken);

		await route.DisposeAsync();

		await TunnelTestHelpers.AssertEchoAsync(first.LocalEndPoint, 8192, TestContext.CancellationToken);
		await TunnelTestHelpers.AssertEchoAsync(second.LocalEndPoint, 8192, TestContext.CancellationToken);

		await first.DisposeAsync();

		await TunnelTestHelpers.AssertEchoAsync(second.LocalEndPoint, 8192, TestContext.CancellationToken);
		Assert.IsTrue(route.IsConnected, "the other connection still holds the route");

		await second.DisposeAsync();

		Assert.IsTrue(await NoConnectionsAsync(jump), "the jump host is let go with the last connection. Log:" + Environment.NewLine + jump.Log);
		Assert.IsTrue(await NoConnectionsAsync(target));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Cancellation_while_the_server_behind_the_jump_host_does_not_answer_is_prompt_and_leaves_nothing_behind()
	{
		await using SilentTcpServer silent = new();
		await using SshdFixture keys = await Integration.RequireAsync(() => SshdFixture.StartAsync());
		await using SshdFixture jump = await StartAsync(silent.Port);
		InMemoryHostKeyStore store = new();
		await Trust(store, jump);

		SshJumpRoute route = await SshJumpRoute.OpenAsync(Hop(jump, store), TestContext.CancellationToken);

		SshConnectionOptions toSilent = new()
		{
			Host = "127.0.0.1",
			Port = silent.Port,
			UserName = keys.UserName,
			Authentication = new PrivateKeyAuthentication(keys.AuthorizedClientKeyPath),
			HostKeys = store,
			JumpRoute = route,
			ConnectTimeout = TimeSpan.FromSeconds(60),
		};

		using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		cts.CancelAfter(TimeSpan.FromMilliseconds(500));

		Stopwatch stopwatch = Stopwatch.StartNew();
		await Assert.ThrowsAsync<OperationCanceledException>(() => SshTunnel.StartAsync(SshTunnelOptions.From(toSilent, "127.0.0.1", 1), cts.Token));
		stopwatch.Stop();

		Assert.IsLessThan(TimeSpan.FromSeconds(5), stopwatch.Elapsed, "cancellation must not wait for the connect timeout");
		Assert.IsTrue(await silent.WaitForAcceptedAsync(1, TimeSpan.FromSeconds(5)), "the attempt did get through the jump host, so the assertions below mean something");
		Assert.IsTrue(await silent.AllClientsClosedAsync(TimeSpan.FromSeconds(10)), "a canceled attempt must not leave its connection open on the way");

		// Nothing holds the route but the caller: it ends with the caller's handle.
		await route.DisposeAsync();
		Assert.IsTrue(await NoConnectionsAsync(jump), "a canceled attempt left a handle on the route, so the jump host is still connected. Log:" + Environment.NewLine + jump.Log);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_behind_the_jump_host_that_never_answers_times_out_by_the_timeout_of_its_own_options()
	{
		await using SilentTcpServer silent = new();
		await using SshdFixture keys = await Integration.RequireAsync(() => SshdFixture.StartAsync());
		await using SshdFixture jump = await StartAsync(silent.Port);
		InMemoryHostKeyStore store = new();
		await Trust(store, jump);

		await using SshJumpRoute route = await SshJumpRoute.OpenAsync(Hop(jump, store), TestContext.CancellationToken);

		SshConnectionOptions toSilent = new()
		{
			Host = "127.0.0.1",
			Port = silent.Port,
			UserName = keys.UserName,
			Authentication = new PrivateKeyAuthentication(keys.AuthorizedClientKeyPath),
			HostKeys = store,
			JumpRoute = route,
			ConnectTimeout = TimeSpan.FromSeconds(1),
		};

		Stopwatch stopwatch = Stopwatch.StartNew();
		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(() => SshTunnel.StartAsync(SshTunnelOptions.From(toSilent, "127.0.0.1", 1), TestContext.CancellationToken));
		stopwatch.Stop();

		Assert.AreEqual(SshConnectionFailureReason.ConnectTimeout, failure.Reason, failure.ToString());
		Assert.AreEqual(new HostEndpoint("127.0.0.1", silent.Port), failure.Server);
		Assert.IsLessThan(TimeSpan.FromSeconds(8), stopwatch.Elapsed);
		Assert.IsTrue(route.IsConnected, "the jump host is fine: the server behind it was silent");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_jump_host_that_is_lost_ends_the_connections_through_it_and_refuses_new_ones_naming_itself()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture target = await StartAsync(echo.Port);
		await using SshdFixture jump = await StartAsync(target.Port);
		InMemoryHostKeyStore store = new();
		await Trust(store, jump);
		await Trust(store, target);

		SshJumpRoute route = await SshJumpRoute.OpenAsync(Hop(jump, store, keepAlive: TimeSpan.FromSeconds(1)), TestContext.CancellationToken);

		await using SshTunnel tunnel = await SshTunnel.StartAsync(
			SshTunnelOptions.From(Hop(target, store, route, keepAlive: TimeSpan.FromSeconds(1)), "127.0.0.1", echo.Port),
			TestContext.CancellationToken);

		TaskCompletionSource<SshTunnelFaultedEventArgs> faulted = new(TaskCreationOptions.RunContinuationsAsynchronously);
		tunnel.Faulted += (_, e) => faulted.TrySetResult(e);

		await TunnelTestHelpers.AssertEchoAsync(tunnel.LocalEndPoint, 1024, TestContext.CancellationToken);

		await jump.KillServerAsync();

		SshTunnelFaultedEventArgs fault = await faulted.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.CancellationToken);

		Assert.AreEqual(SshTunnelFailureReason.ConnectionLost, fault.Exception.Reason);
		Assert.IsTrue(await TestWait.UntilAsync(() => !route.IsConnected, TimeSpan.FromSeconds(30), TestContext.CancellationToken), "the route notices that the jump host is gone");

		SshConnectionFailedException refused = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => SshTunnel.StartAsync(SshTunnelOptions.From(Hop(target, store, route), "127.0.0.1", echo.Port), TestContext.CancellationToken));

		Assert.AreEqual(EndpointOf(jump), refused.Server, "the failure is the jump host's, not the server's");
		Assert.AreEqual(SshConnectionFailureReason.ConnectionFailed, refused.Reason);
		Assert.Contains("was lost", refused.Message, "the person is told what happened: the connection to the jump host was lost");

		await route.DisposeAsync();
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_host_key_of_a_server_behind_a_jump_host_can_be_read_over_the_route_without_a_credential()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture target = await StartAsync(echo.Port);
		await using SshdFixture jump = await StartAsync(target.Port);
		InMemoryHostKeyStore store = new();
		await Trust(store, jump);

		await using SshJumpRoute route = await SshJumpRoute.OpenAsync(Hop(jump, store), TestContext.CancellationToken);

		HostPublicKey key = await SshHostKeyProbe.FetchAsync(EndpointOf(target), route, cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(target.HostKey, key);
		Assert.AreEqual(target.HostKeyFingerprintFromSshKeygen, key.FingerprintSha256);
		await TunnelTestHelpers.AssertNoAuthenticationAttemptAsync(target);
		Assert.IsEmpty(await store.GetKeysAsync(EndpointOf(target), TestContext.CancellationToken), "reading a key trusts nothing");

		// The probe let go of what it held on the route.
		await route.DisposeAsync();
		Assert.IsTrue(await NoConnectionsAsync(jump), "the probe left a handle on the route. Log:" + Environment.NewLine + jump.Log);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_log_names_the_servers_and_never_a_key_file()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture target = await StartAsync(echo.Port);
		await using SshdFixture jump = await StartAsync(target.Port);
		InMemoryHostKeyStore store = new();
		await Trust(store, jump);
		await Trust(store, target);
		CapturingLogger logger = new();

		await using SshJumpRoute route = await SshJumpRoute.OpenAsync(Hop(jump, store, logger: logger), TestContext.CancellationToken);

		await using SshTunnel tunnel = await SshTunnel.StartAsync(SshTunnelOptions.From(Hop(target, store, route, logger: logger), "127.0.0.1", echo.Port), TestContext.CancellationToken);

		string text = string.Join('\n', logger.Messages);

		Assert.Contains($"through the jump host {EndpointOf(jump)}", text);
		Assert.Contains($"Connected to SSH server {EndpointOf(jump)}", text);
		Assert.Contains($"Connected to SSH server {EndpointOf(target)}", text);
		Assert.DoesNotContain(target.AuthorizedClientKeyPath, text, StringComparison.Ordinal);
		Assert.DoesNotContain(jump.AuthorizedClientKeyPath, text, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_connection_through_a_route_is_reached_over_the_loopback_address_and_over_no_other()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture target = await StartAsync(echo.Port);
		await using SshdFixture jump = await StartAsync(target.Port);
		InMemoryHostKeyStore store = new();
		await Trust(store, jump);

		await using SshJumpRoute route = await SshJumpRoute.OpenAsync(Hop(jump, store), TestContext.CancellationToken);
		using SshRouteForward forward = route.OpenForward(EndpointOf(target));

		Assert.AreEqual(System.Net.IPAddress.Loopback.ToString(), forward.Host, "a listener that any computer of the network could reach would hand them a way into the network behind the jump host");
		Assert.IsGreaterThan(0, forward.Port, "the operating system chose a port");

		using System.Net.Sockets.TcpClient client = new();
		await client.ConnectAsync(System.Net.IPAddress.Loopback, forward.Port, TestContext.CancellationToken);

		Assert.IsTrue(client.Connected, "and it is a listener that works");
	}

	[TestMethod]
	public async Task A_route_cannot_be_made_from_nothing()
		=> await Assert.ThrowsAsync<ArgumentNullException>(() => SshJumpRoute.OpenAsync(null!, TestContext.CancellationToken));

	private static Task<SshdFixture> StartAsync(int permittedPort)
		=> Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [permittedPort] }));

	private static HostEndpoint EndpointOf(SshdFixture sshd)
		=> TunnelTestHelpers.EndpointOf(sshd);

	private ValueTask Trust(IHostKeyStore store, SshdFixture sshd)
		=> TunnelTestHelpers.TrustAsync(store, sshd, TestContext.CancellationToken);

	/// <summary>A connection to <paramref name="sshd"/>, directly or through <paramref name="via"/>, with the key that the server authorizes unless another is given.</summary>
	private static SshConnectionOptions Hop(
		SshdFixture sshd,
		IHostKeyStore store,
		SshJumpRoute? via = null,
		string? keyPath = null,
		IReadOnlyCollection<string>? pins = null,
		ILogger? logger = null,
		TimeSpan? keepAlive = null)
	{
		return new SshConnectionOptions
		{
			Host = "127.0.0.1",
			Port = sshd.Port,
			UserName = sshd.UserName,
			Authentication = new PrivateKeyAuthentication(keyPath ?? sshd.AuthorizedClientKeyPath),
			HostKeys = store,
			PinnedHostKeyFingerprints = pins,
			JumpRoute = via,
			ConnectTimeout = TimeSpan.FromSeconds(10),
			KeepAliveInterval = keepAlive ?? TimeSpan.FromSeconds(30),
			Logger = logger,
		};
	}

	/// <summary>Waits until no process of the server serves a connection: a server needs a moment to see that its client has gone.</summary>
	private async Task<bool> NoConnectionsAsync(SshdFixture sshd)
	{
		Stopwatch stopwatch = Stopwatch.StartNew();

		while (stopwatch.Elapsed < TimeSpan.FromSeconds(20))
		{
			if (await sshd.CountConnectionsAsync() is 0)
				return true;

			await Task.Delay(200, TestContext.CancellationToken);
		}

		return false;
	}
}
