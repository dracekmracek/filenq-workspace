// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Reflection;
using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using FilenQ.TestSupport;
using Renci.SshNet;

namespace FilenQ.Connections.Tests;

/// <summary>
/// Switches, firewalls and appliances often speak only old SSH algorithms, and PuTTY and WinSCP connect to them. Here a real OpenSSH server is
/// restricted to exactly one old algorithm and the client connects with and without the matching opt-in: by default the connection must fail
/// with a precise reason before any credential is sent, with the opt-in it must work, and the host key must still be verified.
/// </summary>
[TestClass]
public sealed class SshLegacyServerTests
{
	public TestContext TestContext { get; set; } = null!;

	public static IEnumerable<object[]> OneLegacyAlgorithmEach
	{
		get
		{
			// A cipher test also pins the MAC to the modern ones and the reverse: an authenticated cipher (AES-GCM) would make the MAC irrelevant.
			yield return ["kex group14-sha1", SshLegacyAlgorithms.DiffieHellmanSha1, new SshdFixtureOptions { KexAlgorithms = "diffie-hellman-group14-sha1" }, "diffie-hellman-group14-sha1"];
			yield return ["kex group-exchange-sha1", SshLegacyAlgorithms.DiffieHellmanSha1, new SshdFixtureOptions { KexAlgorithms = "diffie-hellman-group-exchange-sha1" }, "diffie-hellman-group-exchange-sha1"];
			yield return ["aes128-cbc", SshLegacyAlgorithms.CbcCiphers, new SshdFixtureOptions { Ciphers = "aes128-cbc" }, "aes128-cbc"];
			yield return ["aes256-cbc", SshLegacyAlgorithms.CbcCiphers, new SshdFixtureOptions { Ciphers = "aes256-cbc" }, "aes256-cbc"];
			yield return ["3des-cbc", SshLegacyAlgorithms.TripleDesCbc, new SshdFixtureOptions { Ciphers = "3des-cbc" }, "3des-cbc"];
			yield return ["hmac-sha1", SshLegacyAlgorithms.HmacSha1, new SshdFixtureOptions { Ciphers = "aes256-ctr", Macs = "hmac-sha1" }, "hmac-sha1"];
			yield return ["hmac-sha1-etm", SshLegacyAlgorithms.HmacSha1, new SshdFixtureOptions { Ciphers = "aes256-ctr", Macs = "hmac-sha1-etm@openssh.com" }, "hmac-sha1-etm@openssh.com"];
		}
	}

	public static string DisplayName(MethodInfo method, object[] data)
		=> $"{method.Name} ({data[0]})";

	[TestMethod]
	[DynamicData(nameof(OneLegacyAlgorithmEach), DynamicDataDisplayName = nameof(DisplayName))]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_needs_one_old_algorithm_is_reachable_only_with_that_opt_in(string description, SshLegacyAlgorithms needed, SshdFixtureOptions server, string expectedAlgorithm)
	{
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(server));
		InMemoryHostKeyStore store = new();
		await TunnelTestHelpers.TrustAsync(store, sshd, TestContext.CancellationToken);

		// Without the opt-in, and with every other opt-in: the algorithm is missing, and nothing was sent that could be a credential.
		foreach (SshLegacyAlgorithms offered in new[] { SshLegacyAlgorithms.None, SshAlgorithmPolicy.AllFlags & ~needed })
		{
			SshConnectionFailedException refused = await Assert.ThrowsAsync<SshConnectionFailedException>(
				() => ConnectAsync(Options(sshd, store, offered), TestContext.CancellationToken));

			Assert.AreEqual(SshConnectionFailureReason.NoCommonAlgorithm, refused.Reason, $"{description} with {offered}: {refused}");
			Assert.IsNotInstanceOfType<SshHostKeyVerificationException>(refused);
		}

		await TunnelTestHelpers.AssertNoAuthenticationAttemptAsync(sshd);

		// With exactly the matching opt-in the connection is established, with the old algorithm, and the client says so.
		using SshConnection<SshClient> connection = await ConnectAsync(Options(sshd, store, needed), TestContext.CancellationToken);

		Assert.IsTrue(connection.Client.IsConnected);
		Assert.Contains(expectedAlgorithm, new[]
		{
			connection.Negotiated.KeyExchange,
			connection.Negotiated.HostKey,
			connection.Negotiated.ClientCipher,
			connection.Negotiated.ServerCipher,
			connection.Negotiated.ClientMac,
			connection.Negotiated.ServerMac,
		}, $"{description}: negotiated {connection.Negotiated}");
		Assert.AreEqual(needed, connection.Negotiated.LegacyFlagsInUse, "only the opt-in that the server forced may be reported as used");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_with_an_sha1_rsa_host_key_needs_the_rsa_sha1_opt_in()
	{
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions
		{
			HostKeyType = SshKeyType.Rsa,
			HostKeyAlgorithms = "ssh-rsa",
		}));

		InMemoryHostKeyStore store = new();
		await TunnelTestHelpers.TrustAsync(store, sshd, TestContext.CancellationToken);

		foreach (SshLegacyAlgorithms offered in new[] { SshLegacyAlgorithms.None, SshAlgorithmPolicy.AllFlags & ~SshLegacyAlgorithms.RsaSha1HostKey })
		{
			SshConnectionFailedException refused = await Assert.ThrowsAsync<SshConnectionFailedException>(
				() => ConnectAsync(Options(sshd, store, offered), TestContext.CancellationToken));

			Assert.AreEqual(SshConnectionFailureReason.NoCommonAlgorithm, refused.Reason, $"with {offered}: {refused}");
		}

		await TunnelTestHelpers.AssertNoAuthenticationAttemptAsync(sshd);

		using SshConnection<SshClient> connection = await ConnectAsync(Options(sshd, store, SshLegacyAlgorithms.RsaSha1HostKey), TestContext.CancellationToken);

		Assert.AreEqual("ssh-rsa", connection.Negotiated.HostKey);
		Assert.AreEqual(SshLegacyAlgorithms.RsaSha1HostKey, connection.Negotiated.LegacyFlagsInUse);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_appliance_that_is_old_in_every_respect_needs_every_opt_in_and_each_one_matters()
	{
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions
		{
			HostKeyType = SshKeyType.Rsa,
			KexAlgorithms = "diffie-hellman-group14-sha1",
			HostKeyAlgorithms = "ssh-rsa",
			Ciphers = "aes128-cbc",
			Macs = "hmac-sha1",
		}));

		InMemoryHostKeyStore store = new();
		await TunnelTestHelpers.TrustAsync(store, sshd, TestContext.CancellationToken);

		SshLegacyAlgorithms all = SshLegacyAlgorithms.DiffieHellmanSha1 | SshLegacyAlgorithms.RsaSha1HostKey | SshLegacyAlgorithms.CbcCiphers | SshLegacyAlgorithms.HmacSha1;

		foreach (SshLegacyAlgorithms missing in new[] { SshLegacyAlgorithms.DiffieHellmanSha1, SshLegacyAlgorithms.RsaSha1HostKey, SshLegacyAlgorithms.CbcCiphers, SshLegacyAlgorithms.HmacSha1 })
		{
			SshConnectionFailedException refused = await Assert.ThrowsAsync<SshConnectionFailedException>(
				() => ConnectAsync(Options(sshd, store, all & ~missing), TestContext.CancellationToken));

			Assert.AreEqual(SshConnectionFailureReason.NoCommonAlgorithm, refused.Reason, $"without {missing}: {refused}");
		}

		using SshConnection<SshClient> connection = await ConnectAsync(Options(sshd, store, all), TestContext.CancellationToken);

		Assert.AreEqual(all, connection.Negotiated.LegacyFlagsInUse);
	}

	// Observed behavior of SSH.NET, pinned so that an upgrade of the library cannot change it unnoticed: after a server declines the SHA-2 RSA
	// signatures the library signs with SHA-1 on its own. No opt-in switches this off (docs/SECURITY_MODEL.md, docs/KNOWN_LIMITATIONS.md).
	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_rsa_key_still_authenticates_to_a_server_that_accepts_only_sha1_rsa_signatures()
	{
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions
		{
			GenerateRsaAndEcdsaClientKeys = true,
			PubkeyAcceptedAlgorithms = "ssh-rsa",
		}));

		InMemoryHostKeyStore store = new();
		await TunnelTestHelpers.TrustAsync(store, sshd, TestContext.CancellationToken);

		SshConnectionOptions options = Options(sshd, store, SshLegacyAlgorithms.None, keyPath: sshd.AuthorizedRsaClientKeyPath);

		using SshConnection<SshClient> connection = await ConnectAsync(options, TestContext.CancellationToken);

		Assert.IsTrue(connection.Client.IsConnected);
		Assert.IsTrue(
			await sshd.WaitForLogAsync("Accepted publickey for " + sshd.UserName, TimeSpan.FromSeconds(10)),
			"the server did not accept the RSA key. Log:" + Environment.NewLine + sshd.Log);
		Assert.Contains(SshKeyType.Rsa.ServerLogLabel(), sshd.Log, "the RSA key must be the one that authenticated");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_legacy_opt_in_does_not_loosen_host_key_verification()
	{
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { Ciphers = "aes128-cbc" }));
		InMemoryHostKeyStore store = new();

		// Unknown host: refused before any credential is sent, although the algorithm negotiation itself succeeds.
		SshHostKeyVerificationException unknown = await Assert.ThrowsAsync<SshHostKeyVerificationException>(
			() => ConnectAsync(Options(sshd, store, SshLegacyAlgorithms.CbcCiphers), TestContext.CancellationToken));
		Assert.AreEqual(HostKeyTrust.UnknownHost, unknown.Verdict.Trust);
		await TunnelTestHelpers.AssertNoAuthenticationAttemptAsync(sshd);

		// A pin of another key is refused as well.
		SshHostKeyVerificationException wrongPin = await Assert.ThrowsAsync<SshHostKeyVerificationException>(
			() => ConnectAsync(Options(sshd, store, SshLegacyAlgorithms.CbcCiphers, pins: [TestKeys.Key(1).FingerprintSha256]), TestContext.CancellationToken));
		Assert.AreEqual(HostKeyTrust.PinMismatch, wrongPin.Verdict.Trust);

		// The right pin is enough.
		using SshConnection<SshClient> connection = await ConnectAsync(
			Options(sshd, store, SshLegacyAlgorithms.CbcCiphers, pins: [sshd.HostKeyFingerprintFromSshKeygen]),
			TestContext.CancellationToken);
		Assert.IsTrue(connection.Client.IsConnected);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_modern_server_is_still_reached_with_modern_algorithms_when_every_opt_in_is_set()
	{
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync());
		InMemoryHostKeyStore store = new();
		await TunnelTestHelpers.TrustAsync(store, sshd, TestContext.CancellationToken);

		using SshConnection<SshClient> connection = await ConnectAsync(Options(sshd, store, SshAlgorithmPolicy.AllFlags), TestContext.CancellationToken);

		Assert.AreEqual(SshLegacyAlgorithms.None, connection.Negotiated.LegacyFlagsInUse, $"the client prefers modern algorithms: {connection.Negotiated}");
		Assert.IsEmpty(connection.Negotiated.LegacyInUse);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_log_says_which_old_algorithms_were_really_used_and_nothing_secret()
	{
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { Ciphers = "aes256-cbc" }));
		InMemoryHostKeyStore store = new();
		await TunnelTestHelpers.TrustAsync(store, sshd, TestContext.CancellationToken);
		CapturingLogger logger = new();

		using (await ConnectAsync(Options(sshd, store, SshLegacyAlgorithms.CbcCiphers, logger: logger), TestContext.CancellationToken))
		{
		}

		string everything = string.Join('\n', logger.Messages);

		Assert.Contains("aes256-cbc", everything);
		Assert.Contains("enabled as legacy", everything, "a connection that needed an old algorithm must say so, at warning level");
		Assert.DoesNotContain(sshd.AuthorizedClientKeyPath, everything, StringComparison.Ordinal);
	}

	[TestMethod]
	public void An_undefined_opt_in_flag_is_rejected_before_any_connection_is_attempted()
	{
		SshConnectionOptions options = new()
		{
			Host = "ssh.example.test",
			UserName = "admin",
			Authentication = new PrivateKeyAuthentication(Path.Combine(Path.GetTempPath(), "filenq-missing-key")),
			HostKeys = new InMemoryHostKeyStore(),
			LegacyAlgorithms = (SshLegacyAlgorithms)(1 << 20),
		};

		Assert.ThrowsExactly<ArgumentOutOfRangeException>(options.Validate);
	}

	private static SshConnectionOptions Options(
		SshdFixture sshd,
		IHostKeyStore store,
		SshLegacyAlgorithms legacy,
		IReadOnlyCollection<string>? pins = null,
		Microsoft.Extensions.Logging.ILogger? logger = null,
		string? keyPath = null)
	{
		return new SshConnectionOptions
		{
			Host = "127.0.0.1",
			Port = sshd.Port,
			UserName = sshd.UserName,
			Authentication = new PrivateKeyAuthentication(keyPath ?? sshd.AuthorizedClientKeyPath),
			HostKeys = store,
			PinnedHostKeyFingerprints = pins,
			LegacyAlgorithms = legacy,
			ConnectTimeout = TimeSpan.FromSeconds(10),
			Logger = logger,
		};
	}

	private static Task<SshConnection<SshClient>> ConnectAsync(SshConnectionOptions options, CancellationToken cancellationToken)
	{
		options.Validate();
		return SshConnector.ConnectAsync(options, static info => new SshClient(info), static _ => { }, cancellationToken);
	}
}
