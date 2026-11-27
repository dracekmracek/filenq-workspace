// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using FilenQ.Connections.Keys;
using FilenQ.TestSupport;

namespace FilenQ.Sql.PostgreSql.Tests;

/// <summary>
/// Runs the published NativeAOT probe (<c>spikes/FilenQ.NativeAot.Probe</c>) against a real <c>sshd</c> and a real PostgreSQL.
/// Upstream Files.App is AOT-compatible by annotation but published as ReadyToRun composite; only its server process is
/// NativeAOT. The point here is that FilenQ's libraries must not lower that bar and may run in a NativeAOT helper process:
/// SSH.NET, BouncyCastle and Npgsql have to work AOT-compiled, not only under the JIT.
/// <para>
/// The solution does not publish the probe (that needs the ILCompiler pack), so these tests run only when
/// <c>FILENQ_AOT_PROBE_EXE</c> names a published binary. <c>FILENQ_REQUIRE_AOT_PROBE=1</c> turns "not provided" into a failure.
/// The probe's own output is not trusted on its own: what the servers logged is checked as well.
/// </para>
/// </summary>
[TestClass]
public sealed class NativeAotProbeTests
{
	public enum ProbeClientKey
	{
		Ed25519,
		Rsa,
		Ecdsa,
		PassphraseProtectedEd25519,
	}

	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public Task The_full_scenario_tunnels_verifies_TLS_queries_and_cancels_with_ed25519_keys()
		=> RunProbeAsync(SshKeyType.Ed25519, ProbeClientKey.Ed25519, full: true);

	// Other key types go through different crypto code (platform RSA/ECDSA, BouncyCastle ed25519, passphrase decryption).
	[TestMethod]
	[DataRow(SshKeyType.Rsa, ProbeClientKey.Rsa)]
	[DataRow(SshKeyType.Ecdsa, ProbeClientKey.Ecdsa)]
	[DataRow(SshKeyType.Ed25519, ProbeClientKey.PassphraseProtectedEd25519)]
	[Timeout(Integration.TimeoutMilliseconds)]
	public Task Other_host_key_and_client_key_types_work(SshKeyType hostKeyType, ProbeClientKey clientKey)
		=> RunProbeAsync(hostKeyType, clientKey, full: false);

	// The key code needs no server: the published probe makes keys of every kind, saves, reads and installs them in a text, and the real ssh-keygen is asked about what it left.
	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_keys_scenario_makes_saves_reads_and_lists_keys_that_the_real_ssh_keygen_accepts()
	{
		string probe = RequireProbe();
		string keygen = Integration.Require(() => ToolLocator.SshKeygen);
		using TempDirectory temp = new("filenq-aot-keys");
		string directory = temp.Combine("keys");
		const string passphrase = "a probe passphrase";

		string output = await ManagedProcess.RunAsync(
			probe,
			["--scenario", "keys", "--keys-directory", directory],
			TimeSpan.FromSeconds(100),
			environment: new Dictionary<string, string> { ["FILENQ_PROBE_SSH_PASSPHRASE"] = passphrase });

		Assert.Contains("keys=ok", output, StringComparison.Ordinal, "the probe did not report its result. Output:" + Environment.NewLine + output);
		Assert.Contains("PROBE-OK", output, StringComparison.Ordinal);
		Assert.DoesNotContain(passphrase, output, StringComparison.Ordinal);

		string[] lines = output.Split('\n', StringSplitOptions.TrimEntries);
		SshKeyKind[] kinds = Enum.GetValues<SshKeyKind>();

		foreach (SshKeyKind kind in kinds)
		{
			string name = "probe_" + ((int)kind).ToString(CultureInfo.InvariantCulture);
			string line = lines.Single(l => l.StartsWith($"key={name} ", StringComparison.Ordinal));
			bool protectedKey = kind is SshKeyKind.Ed25519 or SshKeyKind.EcdsaP256;
			string publicFile = Path.Combine(directory, name + ".pub");

			Assert.Contains($"protected={protectedKey}", line, StringComparison.Ordinal, line);

			// What the AOT-compiled code wrote is read by OpenSSH: the same fingerprint, and the private file (with its passphrase when it has one) gives the same public key.
			string listing = (await ManagedProcess.RunAsync(keygen, ["-l", "-E", "sha256", "-f", publicFile], TimeSpan.FromSeconds(60))).Trim();
			string fingerprint = line[(line.IndexOf("fingerprint=", StringComparison.Ordinal) + "fingerprint=".Length)..];
			Assert.Contains(fingerprint, listing, StringComparison.Ordinal, line);

			string derived = (await ManagedProcess.RunAsync(keygen, ["-y", "-P", protectedKey ? passphrase : string.Empty, "-f", Path.Combine(directory, name)], TimeSpan.FromSeconds(60))).Trim();
			string[] written = (await File.ReadAllTextAsync(publicFile, TestContext.CancellationToken)).Trim().Split(' ');
			Assert.AreEqual(written[1], derived.Split(' ')[1], "the private key file of " + name + " must hold the key of the public one");
		}

		// Every line of the file that the probe built is read by OpenSSH as a key, in the order they were added.
		string all = (await ManagedProcess.RunAsync(keygen, ["-l", "-E", "sha256", "-f", Path.Combine(directory, "authorized_keys")], TimeSpan.FromSeconds(60))).Trim();
		string[] listed = all.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

		Assert.HasCount(kinds.Length, listed, all);
		Assert.AreEqual(kinds.Length, new HashSet<string>(listed, StringComparer.Ordinal).Count, "every key is a different one");
	}

	// The network tools need no server of anyone else: the published probe runs the TCP check, the TLS inspector, the HTTP probe and the DNS client against servers that it makes itself, and the real openssl is asked about the
	// certificate that it left behind, which is the check that the digest that the AOT-compiled tool computed is the one that the standard tool computes.
	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_network_scenario_checks_a_port_inspects_a_certificate_probes_http_asks_dns_and_the_real_openssl_confirms_the_fingerprint()
	{
		string probe = RequireProbe();
		string openssl = Integration.Require(() => ToolLocator.OpenSsl);
		using TempDirectory temp = new("filenq-aot-network");
		string directory = temp.Combine("network");

		_ = Directory.CreateDirectory(directory);

		string output = await ManagedProcess.RunAsync(probe, ["--scenario", "network", "--network-directory", directory], TimeSpan.FromSeconds(100));

		foreach (string expected in new[] { "tcp-banner=ok banner=SSH-2.0-ProbeServer_1.0", "tcp-refused=ok", "tls-inspect=ok", "tls-unvouched=rejected", "tls-pinned=accepted", "tls-name=mismatch", "tls-sent-nothing=ok", "http-redirect=ok", "http-log-redacted=ok", "http-tls-refused=ok", "dns-udp=ok", "dns-tcp=ok", "dns-log-redacted=ok", "network=ok", "PROBE-OK" })
			Assert.Contains(expected, output, StringComparison.Ordinal, "the probe did not report its result. Output:" + Environment.NewLine + output);

		string[] lines = output.Split('\n', StringSplitOptions.TrimEntries);
		string pin = lines.Single(static l => l.StartsWith("fingerprint=", StringComparison.Ordinal))["fingerprint=".Length..];
		string hex = lines.Single(static l => l.StartsWith("fingerprint-hex=", StringComparison.Ordinal))["fingerprint-hex=".Length..];

		string printed = await ManagedProcess.RunAsync(openssl, ["x509", "-in", Path.Combine(directory, "server.pem"), "-noout", "-fingerprint", "-sha256"], TimeSpan.FromSeconds(60));
		string expectedHex = printed.Trim()[(printed.Trim().IndexOf('=', StringComparison.Ordinal) + 1)..].Trim();

		Assert.AreEqual(expectedHex, hex, "the digest that the probe shows differs from the one that openssl computes for the certificate it left.");
		Assert.AreEqual(expectedHex.Replace(":", string.Empty, StringComparison.Ordinal), Convert.ToHexString(Convert.FromBase64String(pin["SHA256:".Length..] + "=")), "the pin is not the same digest in base64.");
	}

	// The logins that a person takes part in need servers that check a password and ask questions: the three throwaway SSH servers of the tests. The word of the probe is not taken alone: what each server
	// saw is read from its log, and that no secret is in what the probe printed is checked too.
	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_logins_scenario_logs_in_with_a_password_with_questions_and_with_both_and_the_servers_saw_the_same()
	{
		const string Password = "aot-probe-password-9c1";
		const string Code = "246810";
		string probe = RequireProbe();

		static SshOracleRound Question(string text, bool echo, string answer)
			=> new(string.Empty, string.Empty, [new SshOraclePrompt(text, echo, answer)]);

		await using SshOracleFixture passwordServer = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(new SshOracleOptions { Steps = [["password"]], Password = Password }));
		await using SshOracleFixture questionsServer = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(new SshOracleOptions
		{
			Steps = [["keyboard-interactive"]],
			KeyboardInteractive = [Question("Password: ", false, Password), Question("Verification code: ", true, Code)],
		}));
		await using SshOracleFixture combinedServer = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(new SshOracleOptions
		{
			Steps = [["password"], ["keyboard-interactive"]],
			Password = Password,
			KeyboardInteractive = [Question("Verification code: ", true, Code)],
		}));

		string output = await ManagedProcess.RunAsync(
			probe,
			[
				"--scenario", "logins",
				"--ssh-user", SshOracleFixture.UserName,
				"--password-port", passwordServer.Port.ToString(CultureInfo.InvariantCulture),
				"--password-fingerprint", passwordServer.HostKeyFingerprint,
				"--questions-port", questionsServer.Port.ToString(CultureInfo.InvariantCulture),
				"--questions-fingerprint", questionsServer.HostKeyFingerprint,
				"--combined-port", combinedServer.Port.ToString(CultureInfo.InvariantCulture),
				"--combined-fingerprint", combinedServer.HostKeyFingerprint,
			],
			TimeSpan.FromSeconds(100),
			environment: new Dictionary<string, string> { ["FILENQ_PROBE_SSH_PASSWORD"] = Password, ["FILENQ_PROBE_SSH_CODE"] = Code });

		foreach (string expected in new[] { "password-wrong=refused", "password=ok", "questions=ok rounds=2", "questions-declined=stopped", "combined=ok", "PROBE-OK" })
			Assert.Contains(expected, output, StringComparison.Ordinal, "the probe did not report its result. Output:" + Environment.NewLine + output);

		Assert.DoesNotContain(Password, output, StringComparison.Ordinal, "the probe printed a password");
		Assert.DoesNotContain(Code, output, StringComparison.Ordinal, "the probe printed a code");

		// The password server saw a wrong password (the right one and six characters more, so that its length shows that the bytes arrived) and then the right one.
		(string? Method, bool? Accepted, int? Length)[] passwords = [.. passwordServer.ReadAttempts().Where(static a => a.Method is "password").Select(static a => (a.Method, a.Accepted, a.Length))];

		CollectionAssert.AreEqual(new (string?, bool?, int?)[] { ("password", false, Password.Length + "-wrong".Length), ("password", true, Password.Length) }, passwords);

		// The server that asks questions heard the answers of the first login (two rounds, both right) and nothing of the login that nobody answered (only its first question was asked). The rounds of its log count from 0.
		CollectionAssert.AreEqual(new (int?, bool?)[] { (0, true), (1, true) }, questionsServer.ReadEvents().Where(static e => e.Event is "answer").Select(static e => (e.Round, e.Accepted)).ToArray());
		CollectionAssert.AreEqual(new int?[] { 0, 1, 0 }, questionsServer.ReadEvents().Where(static e => e.Event is "query").Select(static e => e.Round).ToArray());

		// The server that wants both saw the password accepted as the first step, and then the code.
		CollectionAssert.AreEqual(new (string?, bool?)[] { ("password", true), ("keyboard-interactive", true) }, combinedServer.ReadAttempts().Where(static a => a.Method is not "none").Select(static a => (a.Method, a.Accepted)).ToArray());
	}

	private static string RequireProbe()
	{
		string? probe = Environment.GetEnvironmentVariable("FILENQ_AOT_PROBE_EXE");
		if (string.IsNullOrWhiteSpace(probe))
		{
			if (Environment.GetEnvironmentVariable("FILENQ_REQUIRE_AOT_PROBE") is "1" or "true")
				Assert.Fail("FILENQ_REQUIRE_AOT_PROBE is set but FILENQ_AOT_PROBE_EXE is not.");

			Assert.Inconclusive("Publish spikes/FilenQ.NativeAot.Probe with -p:ProbeRuntimeIdentifier=<rid> and set FILENQ_AOT_PROBE_EXE to the binary (see the README next to the probe).");
		}

		Assert.IsTrue(File.Exists(probe), $"FILENQ_AOT_PROBE_EXE does not point at a file: {probe}");

		return probe;
	}

	private async Task RunProbeAsync(SshKeyType hostKeyType, ProbeClientKey clientKey, bool full)
	{
		string probe = RequireProbe();

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions
		{
			PermitOpenPorts = [pg.Port],
			HostKeyType = hostKeyType,
			GenerateRsaAndEcdsaClientKeys = true,
		}));
		using TempDirectory temp = new("filenq-aot-probe");

		(string keyPath, string? passphrase, SshKeyType keyType) = clientKey switch
		{
			ProbeClientKey.Ed25519 => (sshd.AuthorizedClientKeyPath, null, SshKeyType.Ed25519),
			ProbeClientKey.Rsa => (sshd.AuthorizedRsaClientKeyPath, null, SshKeyType.Rsa),
			ProbeClientKey.Ecdsa => (sshd.AuthorizedEcdsaClientKeyPath, null, SshKeyType.Ecdsa),
			ProbeClientKey.PassphraseProtectedEd25519 => (sshd.PassphraseProtectedClientKeyPath, sshd.Passphrase, SshKeyType.Ed25519),
			_ => throw new ArgumentOutOfRangeException(nameof(clientKey)),
		};

		Assert.AreEqual(hostKeyType.WireName(), sshd.HostKey.KeyType, "the fixture must really run a host key of the requested type");

		string rootPath = temp.Combine("root.crt");
		await File.WriteAllTextAsync(rootPath, pg.Pki.RootCertificatePem, TestContext.CancellationToken);

		Dictionary<string, string> environment = new() { ["FILENQ_PROBE_PG_PASSWORD"] = pg.AppPassword };
		if (passphrase is not null)
			environment["FILENQ_PROBE_SSH_PASSPHRASE"] = passphrase;

		long mark = pg.LogMark;
		string output = await ManagedProcess.RunAsync(
			probe,
			[
				"--scenario", full ? "full" : "quick",
				"--ssh-host", "127.0.0.1",
				"--ssh-port", sshd.Port.ToString(CultureInfo.InvariantCulture),
				"--ssh-user", sshd.UserName,
				"--ssh-key", keyPath,
				"--host-fingerprint", sshd.HostKeyFingerprintFromSshKeygen,
				"--pg-host", PostgreSqlFixture.ServerName,
				"--pg-port", pg.Port.ToString(CultureInfo.InvariantCulture),
				"--pg-database", PostgreSqlFixture.DatabaseName,
				"--pg-user", PostgreSqlFixture.AppUser,
				"--pg-root-cert", rootPath,
			],
			TimeSpan.FromSeconds(100),
			environment: environment);

		List<string> expectedMarkers = ["hostkey-mismatch=rejected", "tunnel=running", "answer=42", "wrong-server-name=rejected", "PROBE-OK"];
		if (full)
			expectedMarkers.AddRange(["text-rendering=ok", "bounded-rows=ok", "cancel=ok"]);

		foreach (string expected in expectedMarkers)
			Assert.Contains(expected, output, StringComparison.Ordinal, "the probe did not report its result. Output:" + Environment.NewLine + output);

		// The secrets given through the environment must not show up in what the probe prints.
		Assert.DoesNotContain(pg.AppPassword, output, StringComparison.Ordinal);
		if (passphrase is not null)
			Assert.DoesNotContain(passphrase, output, StringComparison.Ordinal);

		// What the servers saw, independent of what the probe says about itself.
		Assert.IsTrue(
			await pg.WaitForLogAsync("database=filenq_test application_name=FilenQ SSL enabled", mark, TimeSpan.FromSeconds(10)),
			"PostgreSQL did not log an authorized TLS session from the probe. Log:" + Environment.NewLine + pg.ReadLogSince(mark));

		Assert.IsTrue(
			await sshd.WaitForLogAsync("[preauth]", TimeSpan.FromSeconds(10)),
			"sshd never logged a connection that ended before authentication, so the pin mismatch was not observed. Log:" + Environment.NewLine + sshd.Log);

		Assert.AreEqual(1, Count(sshd.Log, "Accepted publickey"), "exactly one tunnel (the one with the right pin) may have authenticated. Log:" + Environment.NewLine + sshd.Log);
		Assert.DoesNotContain("Failed publickey", sshd.Log, StringComparison.Ordinal, "the mismatching-pin attempt must not have reached authentication");
		Assert.Contains(keyType.ServerLogLabel(), sshd.Log, StringComparison.Ordinal, $"the server should have authenticated a {keyType} client key. Log:{Environment.NewLine}{sshd.Log}");
	}

	private static int Count(string text, string value)
	{
		int count = 0;
		for (int index = text.IndexOf(value, StringComparison.Ordinal); index >= 0; index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
			count++;

		return count;
	}
}
