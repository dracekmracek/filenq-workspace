// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using FilenQ.TestSupport;

namespace FilenQ.Connections.Tests;

/// <summary>Authentication, forwarding, timeout, cancellation, disposal and fault behavior against a real OpenSSH server.</summary>
[TestClass]
public sealed class SshTunnelBehaviorTests
{
	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_key_the_server_does_not_know_fails_authentication_without_leaking_the_key_path()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		InMemoryHostKeyStore store = new();
		await TunnelTestHelpers.TrustAsync(store, sshd, TestContext.CancellationToken);

		SshTunnelOptions options = TunnelTestHelpers.Options(sshd, store, echo.Port, privateKeyPath: sshd.UnauthorizedClientKeyPath);

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(() => SshTunnel.StartAsync(options, TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.AuthenticationFailed, failure.Reason);
		Assert.IsNotInstanceOfType<SshHostKeyVerificationException>(failure);
		Assert.DoesNotContain(sshd.UnauthorizedClientKeyPath, failure.Message, StringComparison.Ordinal);
		Assert.AreEqual(0, echo.AcceptedConnections);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_passphrase_protected_key_authenticates_through_the_provider()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		InMemoryHostKeyStore store = new();
		await TunnelTestHelpers.TrustAsync(store, sshd, TestContext.CancellationToken);

		int providerCalls = 0;
		SshTunnelOptions options = TunnelTestHelpers.Options(
			sshd,
			store,
			echo.Port,
			privateKeyPath: sshd.PassphraseProtectedClientKeyPath,
			passphraseProvider: _ =>
			{
				Interlocked.Increment(ref providerCalls);
				return ValueTask.FromResult<string?>(sshd.Passphrase);
			});

		await using SshTunnel tunnel = await SshTunnel.StartAsync(options, TestContext.CancellationToken);

		await TunnelTestHelpers.AssertEchoAsync(tunnel.LocalEndPoint, 4096, TestContext.CancellationToken);
		Assert.AreEqual(1, providerCalls, "the passphrase is fetched once, when the key is loaded");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_wrong_or_missing_passphrase_is_a_key_load_failure_that_never_echoes_the_secret()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		InMemoryHostKeyStore store = new();
		await TunnelTestHelpers.TrustAsync(store, sshd, TestContext.CancellationToken);

		const string wrong = "definitely-not-the-passphrase";

		SshTunnelOptions wrongPassphrase = TunnelTestHelpers.Options(
			sshd,
			store,
			echo.Port,
			privateKeyPath: sshd.PassphraseProtectedClientKeyPath,
			passphraseProvider: _ => ValueTask.FromResult<string?>(wrong));

		SshTunnelOptions noPassphrase = TunnelTestHelpers.Options(sshd, store, echo.Port, privateKeyPath: sshd.PassphraseProtectedClientKeyPath);

		foreach (SshTunnelOptions options in new[] { wrongPassphrase, noPassphrase })
		{
			SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(() => SshTunnel.StartAsync(options, TestContext.CancellationToken));

			Assert.AreEqual(SshConnectionFailureReason.KeyLoadFailed, failure.Reason);
			Assert.DoesNotContain(wrong, failure.ToString(), StringComparison.Ordinal);
			Assert.DoesNotContain(sshd.Passphrase, failure.ToString(), StringComparison.Ordinal);
		}

		Assert.AreEqual(0, echo.AcceptedConnections);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_missing_key_file_is_a_key_load_failure_that_names_only_the_file()
	{
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync());
		InMemoryHostKeyStore store = new();
		await TunnelTestHelpers.TrustAsync(store, sshd, TestContext.CancellationToken);

		string missing = Path.Combine(Path.GetTempPath(), "filenq-no-such-dir", "id_missing");
		SshTunnelOptions options = TunnelTestHelpers.Options(sshd, store, remotePort: 1, privateKeyPath: missing);

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(() => SshTunnel.StartAsync(options, TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.KeyLoadFailed, failure.Reason);
		Assert.Contains("id_missing", failure.Message);
		Assert.DoesNotContain("filenq-no-such-dir", failure.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_server_can_refuse_a_destination_without_breaking_the_tunnel()
	{
		await using TcpEchoServer allowed = new();
		await using TcpEchoServer forbidden = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [allowed.Port] }));
		InMemoryHostKeyStore store = new();
		await TunnelTestHelpers.TrustAsync(store, sshd, TestContext.CancellationToken);

		await using SshTunnel tunnel = await SshTunnel.StartAsync(TunnelTestHelpers.Options(sshd, store, forbidden.Port), TestContext.CancellationToken);

		using TcpClient client = new();
		await client.ConnectAsync(tunnel.LocalEndPoint, TestContext.CancellationToken);
		NetworkStream stream = client.GetStream();
		await stream.WriteAsync(new byte[] { 1, 2, 3 }, TestContext.CancellationToken);

		// The server refuses the channel (PermitOpen), so the local connection is closed instead of forwarded.
		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(10));
		byte[] buffer = new byte[16];
		int read = await ReadOrZeroOnResetAsync(stream, buffer, timeout.Token);

		Assert.AreEqual(0, read, "no data may come back from a destination the server refused");
		Assert.AreEqual(0, forbidden.AcceptedConnections, "the forbidden destination must never be contacted");
		Assert.IsTrue(
			await sshd.WaitForLogAsync("but the request was denied", TimeSpan.FromSeconds(10)),
			"the server must have refused the channel (PermitOpen). Server log:" + Environment.NewLine + sshd.Log);
		Assert.AreEqual(SshTunnelState.Running, tunnel.State, "one refused destination is not a tunnel fault");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Many_concurrent_connections_share_one_tunnel()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		InMemoryHostKeyStore store = new();
		await TunnelTestHelpers.TrustAsync(store, sshd, TestContext.CancellationToken);

		await using SshTunnel tunnel = await SshTunnel.StartAsync(TunnelTestHelpers.Options(sshd, store, echo.Port), TestContext.CancellationToken);

		// Six simultaneous connections is deliberate: this test is about correct multiplexing (every connection gets its own bytes back),
		// not about capacity. SSH.NET's local listener has a backlog of five and serves each open connection on a thread-pool thread, so a
		// larger burst can outrun the pool and overflow the backlog. Twenty connections failed once (connection reset) in a series of 77
		// executions of this test, and bursts of 40 and 80 failed in 2 of 5 and 4 of 5 rounds in a measurement. See docs/KNOWN_LIMITATIONS.md, D5.
		const int Connections = 6;

		await Task.WhenAll(Enumerable.Range(0, Connections).Select(_ => TunnelTestHelpers.AssertEchoAsync(tunnel.LocalEndPoint, 16 * 1024, TestContext.CancellationToken)));

		Assert.AreEqual(Connections, echo.AcceptedConnections);
		Assert.AreEqual(SshTunnelState.Running, tunnel.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_never_answers_times_out_with_a_connect_timeout()
	{
		await using SshdFixture keys = await Integration.RequireAsync(() => SshdFixture.StartAsync());
		await using SilentTcpServer silent = new();

		SshTunnelOptions options = SilentServerOptions(keys, silent.Port, connectTimeout: TimeSpan.FromSeconds(1));

		Stopwatch stopwatch = Stopwatch.StartNew();
		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(() => SshTunnel.StartAsync(options, TestContext.CancellationToken));
		stopwatch.Stop();

		Assert.AreEqual(SshConnectionFailureReason.ConnectTimeout, failure.Reason, failure.ToString());
		Assert.IsLessThan(TimeSpan.FromSeconds(8), stopwatch.Elapsed, "the configured timeout must bound the attempt");
		Assert.IsTrue(await silent.AllClientsClosedAsync(TimeSpan.FromSeconds(5)), "the timed-out attempt must close its socket");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Cancellation_aborts_a_stalled_handshake_promptly_and_releases_the_socket()
	{
		await using SshdFixture keys = await Integration.RequireAsync(() => SshdFixture.StartAsync());
		await using SilentTcpServer silent = new();

		// A long connect timeout proves that it is the token, not the timeout, that ends the attempt.
		SshTunnelOptions options = SilentServerOptions(keys, silent.Port, connectTimeout: TimeSpan.FromSeconds(60));
		using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		cts.CancelAfter(TimeSpan.FromMilliseconds(300));

		Stopwatch stopwatch = Stopwatch.StartNew();
		await Assert.ThrowsAsync<OperationCanceledException>(() => SshTunnel.StartAsync(options, cts.Token));
		stopwatch.Stop();

		Assert.IsLessThan(TimeSpan.FromSeconds(3), stopwatch.Elapsed, "cancellation must not wait for the connect timeout");
		Assert.IsTrue(await silent.WaitForAcceptedAsync(1, TimeSpan.FromSeconds(5)), "the attempt did reach the server, so the next assertion is meaningful");
		Assert.IsTrue(await silent.AllClientsClosedAsync(TimeSpan.FromSeconds(5)), "a canceled attempt must not leak its socket");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_already_canceled_token_causes_no_network_activity()
	{
		await using SshdFixture keys = await Integration.RequireAsync(() => SshdFixture.StartAsync());
		await using SilentTcpServer silent = new();
		SshTunnelOptions options = SilentServerOptions(keys, silent.Port, connectTimeout: TimeSpan.FromSeconds(10));

		await Assert.ThrowsAsync<OperationCanceledException>(() => SshTunnel.StartAsync(options, new CancellationToken(canceled: true)));

		await Task.Delay(200, TestContext.CancellationToken);
		Assert.AreEqual(0, silent.AcceptedConnections);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Disposing_closes_active_connections_and_the_local_port_and_is_idempotent()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		InMemoryHostKeyStore store = new();
		await TunnelTestHelpers.TrustAsync(store, sshd, TestContext.CancellationToken);

		SshTunnel tunnel = await SshTunnel.StartAsync(TunnelTestHelpers.Options(sshd, store, echo.Port), TestContext.CancellationToken);
		IPEndPoint local = tunnel.LocalEndPoint;

		using TcpClient active = new();
		await active.ConnectAsync(local, TestContext.CancellationToken);
		NetworkStream stream = active.GetStream();
		await stream.WriteAsync(new byte[] { 42 }, TestContext.CancellationToken);
		Assert.AreEqual(42, await ReadOneByteAsync(stream, TestContext.CancellationToken));

		// Concurrent and repeated disposal must be safe.
		await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => tunnel.DisposeAsync().AsTask()));
		await tunnel.DisposeAsync();

		Assert.AreEqual(SshTunnelState.Stopped, tunnel.State);

		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(10));
		Assert.AreEqual(0, await ReadOrZeroOnResetAsync(stream, new byte[8], timeout.Token), "the active connection must be closed by disposal");

		using TcpClient late = new();
		await Assert.ThrowsAsync<SocketException>(async () => await late.ConnectAsync(local, TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Losing_the_server_faults_the_tunnel_once_and_closes_the_local_port()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		InMemoryHostKeyStore store = new();
		await TunnelTestHelpers.TrustAsync(store, sshd, TestContext.CancellationToken);

		SshTunnelOptions options = TunnelTestHelpers.Options(sshd, store, echo.Port, keepAlive: TimeSpan.FromSeconds(1));
		SshTunnel tunnel = await SshTunnel.StartAsync(options, TestContext.CancellationToken);
		IPEndPoint local = tunnel.LocalEndPoint;

		int faultCount = 0;
		TaskCompletionSource<SshTunnelFaultedEventArgs> faulted = new(TaskCreationOptions.RunContinuationsAsynchronously);
		tunnel.Faulted += (_, e) =>
		{
			Interlocked.Increment(ref faultCount);
			faulted.TrySetResult(e);
		};

		await TunnelTestHelpers.AssertEchoAsync(local, 1024, TestContext.CancellationToken);

		await sshd.KillServerAsync();

		SshTunnelFaultedEventArgs fault = await faulted.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.CancellationToken);
		Assert.AreEqual(SshTunnelFailureReason.ConnectionLost, fault.Exception.Reason);
		Assert.AreEqual(SshTunnelState.Faulted, tunnel.State);

		// The listener must close so clients fail fast instead of hanging on a dead tunnel.
		await WaitUntilRefusedAsync(local, TimeSpan.FromSeconds(10), TestContext.CancellationToken);

		await Task.Delay(500, TestContext.CancellationToken);
		Assert.AreEqual(1, faultCount, "a fault is reported exactly once");

		await tunnel.DisposeAsync();
		Assert.AreEqual(SshTunnelState.Stopped, tunnel.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_busy_local_port_is_a_forwarding_failure_and_releases_the_ssh_session()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		InMemoryHostKeyStore store = new();
		await TunnelTestHelpers.TrustAsync(store, sshd, TestContext.CancellationToken);

		using TcpListener occupier = new(IPAddress.Loopback, 0);
		occupier.Start();
		int busyPort = ((IPEndPoint)occupier.LocalEndpoint).Port;

		SshTunnelOptions options = TunnelTestHelpers.Options(sshd, store, echo.Port, localPort: busyPort);

		SshTunnelException failure = await Assert.ThrowsAsync<SshTunnelException>(() => SshTunnel.StartAsync(options, TestContext.CancellationToken));

		Assert.AreEqual(SshTunnelFailureReason.ForwardingFailed, failure.Reason);
		Assert.IsTrue(
			await sshd.WaitForLogAsync("Disconnected from user", TimeSpan.FromSeconds(10)),
			"the failed tunnel must close its SSH session. Server log:" + Environment.NewLine + sshd.Log);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Logs_never_contain_secrets_or_key_material()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		InMemoryHostKeyStore store = new();
		CapturingLogger logger = new();

		SshTunnelOptions unknownHost = TunnelTestHelpers.Options(sshd, store, echo.Port, privateKeyPath: sshd.PassphraseProtectedClientKeyPath, passphraseProvider: _ => ValueTask.FromResult<string?>(sshd.Passphrase), logger: logger);
		await Assert.ThrowsAsync<SshHostKeyVerificationException>(() => SshTunnel.StartAsync(unknownHost, TestContext.CancellationToken));

		await TunnelTestHelpers.TrustAsync(store, sshd, TestContext.CancellationToken);
		await using (SshTunnel tunnel = await SshTunnel.StartAsync(unknownHost, TestContext.CancellationToken))
			await TunnelTestHelpers.AssertEchoAsync(tunnel.LocalEndPoint, 512, TestContext.CancellationToken);

		SshTunnelOptions unauthorized = TunnelTestHelpers.Options(sshd, store, echo.Port, privateKeyPath: sshd.UnauthorizedClientKeyPath, logger: logger);
		await Assert.ThrowsAsync<SshConnectionFailedException>(() => SshTunnel.StartAsync(unauthorized, TestContext.CancellationToken));

		IReadOnlyList<string> messages = logger.Messages;
		Assert.IsGreaterThanOrEqualTo(4, messages.Count, "the tunnel must actually log its lifecycle, or this test proves nothing");
		string everything = string.Join('\n', messages);

		Assert.Contains(sshd.HostKey.FingerprintSha256, everything, "public host key fingerprints are expected in the log");
		Assert.DoesNotContain(sshd.Passphrase, everything, StringComparison.Ordinal);

		foreach (string keyPath in new[] { sshd.PassphraseProtectedClientKeyPath, sshd.UnauthorizedClientKeyPath, sshd.AuthorizedClientKeyPath })
		{
			Assert.DoesNotContain(keyPath, everything, StringComparison.Ordinal);

			string body = string.Concat((await File.ReadAllLinesAsync(keyPath, TestContext.CancellationToken)).Where(static l => !l.StartsWith("-----", StringComparison.Ordinal)));
			Assert.DoesNotContain(body[..32], everything, StringComparison.Ordinal, "private key material must never be logged");
		}
	}

	private static SshTunnelOptions SilentServerOptions(SshdFixture keys, int silentPort, TimeSpan connectTimeout)
	{
		return new SshTunnelOptions
		{
			Host = "127.0.0.1",
			Port = silentPort,
			UserName = keys.UserName,
			Authentication = new PrivateKeyAuthentication(keys.AuthorizedClientKeyPath),
			HostKeys = new InMemoryHostKeyStore(),
			RemoteHost = "127.0.0.1",
			RemotePort = 1,
			ConnectTimeout = connectTimeout,
		};
	}

	private static async Task<int> ReadOneByteAsync(NetworkStream stream, CancellationToken cancellationToken)
	{
		byte[] one = new byte[1];
		await stream.ReadExactlyAsync(one, cancellationToken);
		return one[0];
	}

	/// <summary>Reads once; a connection reset by the peer counts as end of stream.</summary>
	private static async Task<int> ReadOrZeroOnResetAsync(NetworkStream stream, byte[] buffer, CancellationToken cancellationToken)
	{
		try
		{
			return await stream.ReadAsync(buffer, cancellationToken);
		}
		catch (IOException)
		{
			return 0;
		}
	}

	private static async Task WaitUntilRefusedAsync(IPEndPoint endpoint, TimeSpan timeout, CancellationToken cancellationToken)
	{
		using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		cts.CancelAfter(timeout);

		while (true)
		{
			using TcpClient probe = new();
			try
			{
				await probe.ConnectAsync(endpoint, cts.Token);
			}
			catch (SocketException)
			{
				return;
			}

			await Task.Delay(100, cts.Token);
		}
	}
}
