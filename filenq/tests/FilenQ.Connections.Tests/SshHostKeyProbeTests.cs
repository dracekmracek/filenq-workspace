// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using FilenQ.TestSupport;

namespace FilenQ.Connections.Tests;

/// <summary>
/// Reading a server's host key without logging in: it must return exactly the key the server has, for every key type and for servers that need an
/// old algorithm, and it must never get as far as a login: the server may not see a user name or a credential.
/// </summary>
[TestClass]
public sealed class SshHostKeyProbeTests
{
	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[DataRow(SshKeyType.Ed25519)]
	[DataRow(SshKeyType.Rsa)]
	[DataRow(SshKeyType.Ecdsa)]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_key_the_server_has_is_returned_and_no_login_is_attempted(SshKeyType type)
	{
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { HostKeyType = type }));

		HostPublicKey key = await SshHostKeyProbe.FetchAsync(new HostEndpoint("127.0.0.1", sshd.Port), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(sshd.HostKey, key);
		Assert.AreEqual(type.WireName(), key.KeyType);
		Assert.AreEqual(sshd.HostKeyFingerprintFromSshKeygen, key.FingerprintSha256, "the fingerprint that ssh-keygen prints for the same key");
		await AssertNothingWasSentAsync(sshd);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_key_can_be_read_again_and_again()
	{
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync());
		HostEndpoint endpoint = new("127.0.0.1", sshd.Port);

		for (int i = 0; i < 3; i++)
			Assert.AreEqual(sshd.HostKey, await SshHostKeyProbe.FetchAsync(endpoint, cancellationToken: TestContext.CancellationToken));

		await AssertNothingWasSentAsync(sshd);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_key_that_is_read_is_logged_with_its_fingerprint_and_nothing_else_about_the_server()
	{
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync());
		CapturingLogger logger = new();

		HostEndpoint endpoint = new("127.0.0.1", sshd.Port);

		HostPublicKey key = await SshHostKeyProbe.FetchAsync(endpoint, logger: logger, cancellationToken: TestContext.CancellationToken);

		string text = string.Join('\n', logger.Messages);
		Assert.Contains(key.FingerprintSha256, text, StringComparison.Ordinal);
		Assert.Contains(endpoint.ToString(), text, StringComparison.Ordinal);
		Assert.Contains("Reading the host key", text, StringComparison.Ordinal, "the start of a probe is logged as well");
		Assert.DoesNotContain(Convert.ToBase64String(key.AsSpan()), text, StringComparison.Ordinal, "the fingerprint is logged, not the key");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_needs_an_old_algorithm_is_probed_only_with_the_matching_opt_in()
	{
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { Ciphers = "aes128-cbc" }));
		HostEndpoint endpoint = new("127.0.0.1", sshd.Port);

		SshConnectionFailedException refused = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => SshHostKeyProbe.FetchAsync(endpoint, cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.NoCommonAlgorithm, refused.Reason);

		foreach (SshLegacyAlgorithms other in new[] { SshLegacyAlgorithms.DiffieHellmanSha1, SshLegacyAlgorithms.HmacSha1, SshLegacyAlgorithms.TripleDesCbc })
		{
			SshConnectionFailedException stillRefused = await Assert.ThrowsAsync<SshConnectionFailedException>(
				() => SshHostKeyProbe.FetchAsync(endpoint, other, cancellationToken: TestContext.CancellationToken));

			Assert.AreEqual(SshConnectionFailureReason.NoCommonAlgorithm, stillRefused.Reason, $"{other}");
		}

		Assert.AreEqual(sshd.HostKey, await SshHostKeyProbe.FetchAsync(endpoint, SshLegacyAlgorithms.CbcCiphers, cancellationToken: TestContext.CancellationToken));
		await AssertNothingWasSentAsync(sshd);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_port_that_nobody_listens_on_is_a_connection_failure()
	{
		int closed;
		using (TcpListener probe = new(IPAddress.Loopback, 0))
		{
			probe.Start();
			closed = ((IPEndPoint)probe.LocalEndpoint).Port;
		}

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => SshHostKeyProbe.FetchAsync(new HostEndpoint("127.0.0.1", closed), cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.ConnectionFailed, failure.Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_never_answers_is_a_timeout_after_the_time_that_was_given()
	{
		await using SilentTcpServer silent = new();
		Stopwatch watch = Stopwatch.StartNew();

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => SshHostKeyProbe.FetchAsync(new HostEndpoint("127.0.0.1", silent.Port), timeout: TimeSpan.FromMilliseconds(700), cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.ConnectTimeout, failure.Reason);
		Assert.IsGreaterThanOrEqualTo(500, watch.ElapsedMilliseconds, "it waited for the time it was given");
		Assert.IsLessThan(10_000, watch.ElapsedMilliseconds, "and not much longer");
		Assert.IsTrue(await silent.AllClientsClosedAsync(TimeSpan.FromSeconds(10)), "the connection was closed");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_never_answers_is_a_timeout_after_the_default_time_when_none_was_given()
	{
		await using SilentTcpServer silent = new();
		long defaultMilliseconds = (long)SshHostKeyProbe.DefaultTimeout.TotalMilliseconds;
		Stopwatch watch = Stopwatch.StartNew();

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => SshHostKeyProbe.FetchAsync(new HostEndpoint("127.0.0.1", silent.Port), timeout: null, cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.ConnectTimeout, failure.Reason);
		Assert.IsGreaterThanOrEqualTo(defaultMilliseconds - 1_000, watch.ElapsedMilliseconds, "it waited for the default time");
		Assert.IsLessThan(defaultMilliseconds * 2, watch.ElapsedMilliseconds, "and not much longer");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_speaks_something_else_is_a_connection_failure_and_not_a_key()
	{
		using TcpListener listener = new(IPAddress.Loopback, 0);
		listener.Start();
		int port = ((IPEndPoint)listener.LocalEndpoint).Port;

		Task serve = Task.Run(
			async () =>
			{
				using TcpClient client = await listener.AcceptTcpClientAsync(TestContext.CancellationToken);
				await using NetworkStream stream = client.GetStream();
				await stream.WriteAsync("HTTP/1.1 400 Bad Request\r\n\r\n"u8.ToArray(), TestContext.CancellationToken);
				await Task.Delay(300, TestContext.CancellationToken);
			},
			TestContext.CancellationToken);

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => SshHostKeyProbe.FetchAsync(new HostEndpoint("127.0.0.1", port), cancellationToken: TestContext.CancellationToken));

		Assert.AreNotEqual(SshConnectionFailureReason.AuthenticationFailed, failure.Reason);
		await serve;
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_canceled_token_does_nothing_at_all()
	{
		await using SilentTcpServer silent = new();
		CapturingLogger logger = new();
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(
			() => SshHostKeyProbe.FetchAsync(new HostEndpoint("127.0.0.1", silent.Port), logger: logger, cancellationToken: canceled.Token));

		await Task.Delay(200, TestContext.CancellationToken);
		Assert.AreEqual(0, silent.AcceptedConnections, "no connection may be opened");
		Assert.IsEmpty(logger.Messages, "a probe that never started does not say that it did");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Canceling_while_the_server_is_silent_ends_the_call_at_once_and_closes_the_connection()
	{
		await using SilentTcpServer silent = new();
		using CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		Stopwatch watch = Stopwatch.StartNew();

		Task<HostPublicKey> probe = SshHostKeyProbe.FetchAsync(new HostEndpoint("127.0.0.1", silent.Port), timeout: TimeSpan.FromSeconds(60), cancellationToken: source.Token);

		Assert.IsTrue(await silent.WaitForAcceptedAsync(1, TimeSpan.FromSeconds(10)), "the probe connected");
		await source.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(() => probe);

		Assert.IsLessThan(10_000, watch.ElapsedMilliseconds);
		Assert.IsTrue(await silent.AllClientsClosedAsync(TimeSpan.FromSeconds(10)), "nothing is left open");
	}

	[TestMethod]
	public async Task Arguments_are_checked()
	{
		await Assert.ThrowsAsync<ArgumentNullException>(() => SshHostKeyProbe.FetchAsync(null!));

		HostEndpoint endpoint = new("127.0.0.1", 22);

		await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => SshHostKeyProbe.FetchAsync(endpoint, timeout: TimeSpan.Zero));
		await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => SshHostKeyProbe.FetchAsync(endpoint, timeout: TimeSpan.FromSeconds(-1)));
	}

	/// <summary>Waits until the server has logged the end of a connection, so that "nothing was sent" means something, and checks that it saw no login attempt and no user name.</summary>
	private static async Task AssertNothingWasSentAsync(SshdFixture sshd)
	{
		Assert.IsTrue(
			await sshd.WaitForLogAsync("[preauth]", TimeSpan.FromSeconds(10)),
			"the server never logged the end of the pre-authentication connection. Log:" + Environment.NewLine + sshd.Log);

		foreach (string marker in new[] { "Accepted publickey", "Failed publickey", "Postponed publickey", "Accepted password", "Failed password", "Invalid user", "filenq-probe" })
			Assert.DoesNotContain(marker, sshd.Log, StringComparison.Ordinal, "the server saw a login attempt or a user name from a probe that must stop at the host key");
	}
}
