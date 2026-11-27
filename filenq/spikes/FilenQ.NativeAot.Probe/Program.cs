// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Keys;
using FilenQ.Connections.Ssh;
using FilenQ.NetworkTools;
using FilenQ.NetworkTools.Dns;
using FilenQ.NetworkTools.Http;
using FilenQ.NetworkTools.Tls;
using FilenQ.Sql.PostgreSql;

namespace FilenQ.NativeAot.Probe;

/// <summary>
/// Runs the SSH tunnel and the PostgreSQL session against real servers and reports what happened, one line per fact.
/// Exits with 0 only when every expectation held. Arguments are <c>--name value</c> pairs; secrets (the database password in
/// <c>FILENQ_PROBE_PG_PASSWORD</c>, an optional private key passphrase in <c>FILENQ_PROBE_SSH_PASSPHRASE</c>) come from the
/// environment so that they never appear in a process listing. <c>--scenario quick</c> stops after the first query; it is
/// meant for running the same probe with many key types. <c>--scenario keys --keys-directory &lt;folder&gt;</c> and <c>--scenario network --network-directory &lt;folder&gt;</c> need no
/// server at all (see <see cref="RunKeysAsync"/> and <see cref="RunNetworkAsync"/>). <c>--scenario logins</c> needs the three throwaway SSH servers of the tests that check passwords and ask
/// questions (see <see cref="RunLoginsAsync"/>).
/// </summary>
internal static class Program
{
	private static async Task<int> Main(string[] args)
	{
		try
		{
			Dictionary<string, string> options = Parse(args);

			switch (options.GetValueOrDefault("scenario"))
			{
				case "keys":
					await RunKeysAsync(options).ConfigureAwait(false);
					break;

				case "network":
					await RunNetworkAsync(options).ConfigureAwait(false);
					break;

				case "logins":
					await RunLoginsAsync(options).ConfigureAwait(false);
					break;

				default:
					await RunAsync(options).ConfigureAwait(false);
					break;
			}

			Console.WriteLine("PROBE-OK");
			return 0;
		}
		catch (Exception ex)
		{
			Console.WriteLine($"PROBE-FAILED {ex.GetType().FullName}: {ex.Message}");
			Console.WriteLine(ex.StackTrace);
			return 1;
		}
	}

	private static async Task RunAsync(Dictionary<string, string> options)
	{
		string sshHost = Required(options, "ssh-host");
		int sshPort = int.Parse(Required(options, "ssh-port"), CultureInfo.InvariantCulture);
		string sshUser = Required(options, "ssh-user");
		string sshKey = Required(options, "ssh-key");
		string fingerprint = Required(options, "host-fingerprint");
		string pgHost = Required(options, "pg-host");
		int pgPort = int.Parse(Required(options, "pg-port"), CultureInfo.InvariantCulture);
		string pgDatabase = Required(options, "pg-database");
		string pgUser = Required(options, "pg-user");
		string rootPath = Required(options, "pg-root-cert");
		string password = Environment.GetEnvironmentVariable("FILENQ_PROBE_PG_PASSWORD")
			?? throw new InvalidOperationException("FILENQ_PROBE_PG_PASSWORD is not set.");

		bool quick = options.GetValueOrDefault("scenario", "full") switch
		{
			"quick" => true,
			"full" => false,
			string other => throw new ArgumentException($"Unknown --scenario '{other}'."),
		};

		string? passphrase = Environment.GetEnvironmentVariable("FILENQ_PROBE_SSH_PASSPHRASE");
		Func<CancellationToken, ValueTask<string?>>? passphraseProvider = string.IsNullOrEmpty(passphrase)
			? null
			: _ => ValueTask.FromResult<string?>(passphrase);

		using X509Certificate2 root = X509Certificate2.CreateFromPem(await File.ReadAllTextAsync(rootPath).ConfigureAwait(false));
		using CancellationTokenSource overall = new(TimeSpan.FromSeconds(90));

		SshTunnelOptions TunnelOptions(string pinnedFingerprint) => new()
		{
			Host = sshHost,
			Port = sshPort,
			UserName = sshUser,
			Authentication = new PrivateKeyAuthentication(sshKey, passphraseProvider),
			HostKeys = new InMemoryHostKeyStore(),
			PinnedHostKeyFingerprints = [pinnedFingerprint],
			RemoteHost = "127.0.0.1",
			RemotePort = pgPort,
			ConnectTimeout = TimeSpan.FromSeconds(15),
		};

		// 1. A pin that does not match the server's host key must stop the tunnel before anything is authenticated.
		string wrongPin = "SHA256:" + Convert.ToBase64String(new byte[32]).TrimEnd('=');
		SshConnectionFailedException rejected = await ExpectThrowsAsync<SshConnectionFailedException>(async () =>
		{
			await using SshTunnel unexpected = await SshTunnel.StartAsync(TunnelOptions(wrongPin), overall.Token).ConfigureAwait(false);
		}).ConfigureAwait(false);
		Expect(rejected.Reason is SshConnectionFailureReason.HostKeyRejected, $"a wrong pin must be rejected as HostKeyRejected, got {rejected.Reason}");
		Console.WriteLine("hostkey-mismatch=rejected");

		// 2. The right pin opens the tunnel.
		await using SshTunnel tunnel = await SshTunnel.StartAsync(TunnelOptions(fingerprint), overall.Token).ConfigureAwait(false);
		Expect(tunnel.State is SshTunnelState.Running, "the tunnel is not running");
		Console.WriteLine($"tunnel=running local={tunnel.LocalEndPoint}");

		PostgreSqlConnectionOptions Pg(PostgreSqlTlsTrust trust) => new()
		{
			Host = pgHost,
			Port = pgPort,
			ConnectEndpoint = tunnel.LocalEndPoint,
			Database = pgDatabase,
			UserName = pgUser,
			PasswordProvider = _ => ValueTask.FromResult(password),
			TlsTrust = trust,
			ConnectTimeout = TimeSpan.FromSeconds(10),
		};

		// 3. TLS verified end to end through the tunnel, and ordinary queries.
		await using (PostgreSqlSession session = PostgreSqlSession.Create(Pg(PostgreSqlTlsTrust.CustomRoots([root]))))
		{
			PostgreSqlServerInfo info = await session.ConnectAsync(overall.Token).ConfigureAwait(false);
			Expect(info.TlsProtocol is { Length: > 0 }, "the server did not report TLS for the session");
			Console.WriteLine($"tls={info.TlsProtocol} server={info.ServerVersion}");

			QueryExecutionResult answer = await session.ExecuteAsync("select 6 * 7", cancellationToken: overall.Token).ConfigureAwait(false);
			Expect(answer.ResultSets[0].Rows[0][0].Text is "42", "select 6 * 7 did not return 42");
			Console.WriteLine("answer=42");

			if (!quick)
				await RunExtendedChecksAsync(session, overall.Token).ConfigureAwait(false);
		}

		// 4. The certificate chain is trusted but the logical server name is not in it: verification must fail, and the
		// password must not be requested before the server has been verified.
		int passwordRequests = 0;
		PostgreSqlConnectionOptions wrongName = new()
		{
			Host = "other.example",
			Port = pgPort,
			ConnectEndpoint = tunnel.LocalEndPoint,
			Database = pgDatabase,
			UserName = pgUser,
			PasswordProvider = _ =>
			{
				passwordRequests++;
				return ValueTask.FromResult(password);
			},
			TlsTrust = PostgreSqlTlsTrust.CustomRoots([root]),
			ConnectTimeout = TimeSpan.FromSeconds(10),
		};

		await using (PostgreSqlSession session = PostgreSqlSession.Create(wrongName))
		{
			PostgreSqlException failure = await ExpectThrowsAsync<PostgreSqlException>(() => session.ConnectAsync(overall.Token)).ConfigureAwait(false);
			Expect(failure.Reason is PostgreSqlFailureReason.TlsVerificationFailed, $"a wrong server name must fail verification, got {failure.Reason}");
			Expect(passwordRequests is 0, "the password was requested before the server was verified");
			Console.WriteLine("wrong-server-name=rejected");
		}
	}

	/// <summary>
	/// The scenario that needs no server: a key of every kind is made, saved, read back as a public key line and put into the text of an <c>authorized_keys</c> file. The files stay in
	/// <c>--keys-directory</c> so that the caller can check them with the real <c>ssh-keygen</c>. When <c>FILENQ_PROBE_SSH_PASSPHRASE</c> is set, the Ed25519 key and the P-256 key are saved
	/// with it, which reaches the code of the encrypted format (<c>bcrypt_pbkdf</c> and AES-CTR).
	/// </summary>
	private static async Task RunKeysAsync(Dictionary<string, string> options)
	{
		string directory = Required(options, "keys-directory");
		string? passphrase = Environment.GetEnvironmentVariable("FILENQ_PROBE_SSH_PASSPHRASE");
		using CancellationTokenSource overall = new(TimeSpan.FromSeconds(90));
		byte[] authorizedKeys = [];

		foreach (SshKeyKind kind in Enum.GetValues<SshKeyKind>())
		{
			string name = "probe_" + ((int)kind).ToString(CultureInfo.InvariantCulture);
			string? protection = kind is SshKeyKind.Ed25519 or SshKeyKind.EcdsaP256 && !string.IsNullOrEmpty(passphrase) ? passphrase : null;

			using GeneratedSshKey key = await SshKeyGenerator.GenerateAsync(kind, "probe@" + name, overall.Token).ConfigureAwait(false);
			SavedSshKey saved = await SshKeyFiles.SaveAsync(key, directory, name, protection, GeneratedSshKey.DefaultKdfRounds, overall.Token).ConfigureAwait(false);
			SshPublicKeyFileContent content = await SshPublicKeyFile.ReadAsync(saved.PublicKeyPath, overall.Token).ConfigureAwait(false);
			SshPublicKey read = content.Key ?? throw new InvalidOperationException($"the public key file of {name} was not read as a key: {content.Problem}");

			Expect(read.Algorithm == key.KeyType && read.Bits == key.Bits && read.FingerprintSha256 == key.FingerprintSha256, $"the public key file of {name} does not hold the key that was made");
			Expect(AuthorizedKeys.Find(authorizedKeys, read) is AuthorizedKeyState.NotPresent, $"{name} was found in a file that does not have it");

			authorizedKeys = AuthorizedKeys.Append(authorizedKeys, read);
			Expect(AuthorizedKeys.Find(authorizedKeys, read) is AuthorizedKeyState.Present, $"{name} was not found in the file that it was added to");

			Console.WriteLine($"key={name} type={key.KeyType} bits={key.Bits.ToString(CultureInfo.InvariantCulture)} protected={protection is not null} fingerprint={read.FingerprintSha256}");
		}

		await File.WriteAllBytesAsync(Path.Combine(directory, "authorized_keys"), authorizedKeys, overall.Token).ConfigureAwait(false);
		Console.WriteLine("keys=ok");
	}

	/// <summary>
	/// The scenario that needs no server of anyone else: the probe makes a TCP server that greets like SSH and a TLS server with a certificate made here, and runs the TCP check and the TLS inspector
	/// of <c>FilenQ.NetworkTools</c> against them (and against a port that nothing listens on), which reaches the code of both tools AOT-compiled; the HTTP probe and the DNS client are run in the same way. The certificate stays in <c>--network-directory</c> so that
	/// the caller can ask the real <c>openssl</c> about it and compare the fingerprint that the tools computed.
	/// </summary>
	private static async Task RunNetworkAsync(Dictionary<string, string> options)
	{
		string directory = Required(options, "network-directory");
		using CancellationTokenSource overall = new(TimeSpan.FromSeconds(60));

		// 1. The TCP check: a port that answers (and what it says first), and a port that refuses.
		await using (BannerServer banner = new("SSH-2.0-ProbeServer_1.0\r\n"))
		{
			TcpCheckResult reached = await new TcpChecker().CheckAsync(new NetworkTarget("127.0.0.1", banner.Port), new TcpCheckOptions { ReadBanner = true }, overall.Token).ConfigureAwait(false);

			Expect(reached.Reachable, "the TCP check did not reach the listener");
			Expect(reached.Banner.Outcome is TcpBannerOutcome.Received && reached.Banner.Lines.Count is 1 && reached.Banner.Lines[0] is "SSH-2.0-ProbeServer_1.0", "the banner was not read as it was sent");
			Console.WriteLine($"tcp-banner=ok banner={reached.Banner.Lines[0]}");
		}

		TcpCheckResult refused = await new TcpChecker().CheckAsync(new NetworkTarget("127.0.0.1", FreePort()), cancellationToken: overall.Token).ConfigureAwait(false);

		Expect(!refused.Reachable && refused.Attempts is [{ Outcome: TcpAttemptOutcome.Refused }], "a port that nothing listens on was not reported as refused");
		Console.WriteLine("tcp-refused=ok");

		// 2. The TLS inspector against a server with a certificate that nobody vouches for.
		DateTimeOffset now = DateTimeOffset.UtcNow;

		using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		CertificateRequest request = new("CN=probe.test.local", key, HashAlgorithmName.SHA256);
		SubjectAlternativeNameBuilder names = new();
		names.AddDnsName("probe.test.local");
		request.CertificateExtensions.Add(names.Build());
		request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], critical: false));

		using X509Certificate2 made = request.CreateSelfSigned(now.AddDays(-1), now.AddDays(30));
		using X509Certificate2 certificate = X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);

		await File.WriteAllTextAsync(Path.Combine(directory, "server.pem"), made.ExportCertificatePem(), overall.Token).ConfigureAwait(false);

		string fingerprint = TlsCertificateFingerprint.Compute(made.RawData);

		await using TlsServer server = new(certificate);

		TlsInspection plain = await new TlsInspector().InspectAsync(new NetworkTarget("127.0.0.1", server.Port), new TlsInspectionOptions { ServerName = "probe.test.local" }, overall.Token).ConfigureAwait(false);

		Expect(plain.Outcome is TlsInspectionOutcome.Completed, $"the inspection did not complete: {plain.Outcome} {plain.FailureDetail}");
		Expect(plain.Chain.Count > 0 && plain.Chain[0].FingerprintSha256 == fingerprint, "the inspector described another certificate than the one that the server presents");
		Expect(plain.Chain[0].FingerprintSha256Hex.Length is 95 && plain.Chain[0].Names is ["probe.test.local"], "the certificate was not described");
		Expect(plain.Protocol is TlsProtocolVersion.Tls12 or TlsProtocolVersion.Tls13 && !string.IsNullOrEmpty(plain.CipherSuite), "no protocol or cipher was reported");
		Expect(!plain.Accepted && plain.Problems is TlsCertificateProblems.UnknownAuthority, $"a certificate that nobody vouches for was judged as {plain.Problems}");
		Console.WriteLine($"tls-inspect=ok protocol={plain.Protocol} cipher={plain.CipherSuite}");
		Console.WriteLine($"fingerprint={fingerprint}");
		Console.WriteLine($"fingerprint-hex={plain.Chain[0].FingerprintSha256Hex}");
		Console.WriteLine("tls-unvouched=rejected");

		TlsInspection pinned = await new TlsInspector().InspectAsync(new NetworkTarget("127.0.0.1", server.Port), new TlsInspectionOptions { ServerName = "probe.test.local", PinnedFingerprints = [fingerprint] }, overall.Token).ConfigureAwait(false);

		Expect(pinned.Accepted && pinned.Problems is TlsCertificateProblems.None, $"a pinned certificate was judged as {pinned.Problems}");
		Console.WriteLine("tls-pinned=accepted");

		TlsInspection wrongName = await new TlsInspector().InspectAsync(new NetworkTarget("127.0.0.1", server.Port), new TlsInspectionOptions { ServerName = "other.test.local" }, overall.Token).ConfigureAwait(false);

		Expect(!wrongName.Accepted && wrongName.Problems.HasFlag(TlsCertificateProblems.NameMismatch), $"a name that the certificate does not list was judged as {wrongName.Problems}");
		Console.WriteLine("tls-name=mismatch");

		// 3. What the server saw: three handshakes, no application data, and the connections closed by the client.
		Expect(await WaitAsync(() => server.ClosedByClient >= 3, TimeSpan.FromSeconds(15)).ConfigureAwait(false), "the inspections did not close their connections");
		Expect(server.Handshakes is 3 && server.ApplicationBytes is 0, $"the server saw {server.Handshakes} handshakes and {server.ApplicationBytes} bytes of application data");
		Console.WriteLine("tls-sent-nothing=ok");

		// 4. The HTTP probe: a redirect that is followed, the line that is kept about it (written by source-generated JSON, which is what an AOT build needs) and an https server that nobody vouches for.
		await using (WebServer web = new())
		{
			HttpProbeRequest webRequest = HttpProbeRequest.Create($"http://127.0.0.1:{web.Port}/start?api_key=probe-secret", headers: [new HttpHeader("Authorization", "Bearer probe-secret")]);
			HttpProbeResult probed = await new HttpProbe().ProbeAsync(webRequest, cancellationToken: overall.Token).ConfigureAwait(false);

			Expect(
				probed.Outcome is HttpProbeOutcome.Completed && probed.Hops is [{ Redirect.Decision: HttpRedirectDecision.Followed }, { Response: { StatusCode: 200, Body.Text: "probe answer" } }],
				$"the redirect was not followed to the answer: {probed.Outcome} after {probed.Hops.Count} requests");
			Expect(web.Requests is 2 && web.Authorized is 2, $"the server saw {web.Requests} requests, {web.Authorized} of them with the header that was set");
			Console.WriteLine("http-redirect=ok");

			string line = HttpProbeLogEntry.From(webRequest, probed, DateTimeOffset.UtcNow).ToJsonLine();

			Expect(!line.Contains("probe-secret", StringComparison.Ordinal) && line.Contains("api_key=***", StringComparison.Ordinal) && line.Contains("\"status\":200", StringComparison.Ordinal), $"the line that is kept is not what it should be: {line}");
			Console.WriteLine("http-log-redacted=ok");
		}

		await using (TlsServer secure = new(certificate))
		{
			HttpProbeResult unvouched = await new HttpProbe().ProbeAsync(HttpProbeRequest.Create($"https://127.0.0.1:{secure.Port}/"), new HttpProbeOptions { ServerName = "probe.test.local" }, overall.Token).ConfigureAwait(false);

			Expect(
				unvouched.Outcome is HttpProbeOutcome.TlsFailed && unvouched.Final.Tls is { Accepted: false, Problems: TlsCertificateProblems.UnknownAuthority, Chain: [{ } first, ..] } && first.FingerprintSha256 == fingerprint,
				$"an https server that nobody vouches for was not refused with its certificate shown: {unvouched.Outcome}");
			Console.WriteLine("http-tls-refused=ok");
		}

		// 5. The DNS client: a question that is answered over UDP, an answer that is cut short and is asked for again over TCP, and the line that is kept about a query (source-generated JSON again, with the
		// name of the question that looks like a secret hidden).
		await using (DnsServer dns = DnsServer.Start())
		{
			DnsClient client = new();
			DnsQueryOptions dnsOptions = new() { Server = dns.Endpoint, AttemptTimeout = TimeSpan.FromSeconds(10), TcpTimeout = TimeSpan.FromSeconds(10) };

			DnsQueryResult answered = await client.QueryAsync(new DnsQuestion(DnsName.Parse("probe.example.test"), DnsRecordType.A), dnsOptions, overall.Token).ConfigureAwait(false);

			Expect(
				answered is { Outcome: DnsOutcome.Answered, Transport: DnsTransportKind.Udp, Response.Answers: [{ Data: DnsAddressData { Address: { } address } }] } && address.Equals(IPAddress.Parse("192.0.2.1")),
				$"the question was not answered over UDP with the address that was sent: {answered.Outcome}");
			Console.WriteLine("dns-udp=ok");

			DnsQueryResult cut = await client.QueryAsync(new DnsQuestion(DnsName.Parse("big.example.test"), DnsRecordType.A), dnsOptions, overall.Token).ConfigureAwait(false);

			Expect(
				cut is { Outcome: DnsOutcome.Answered, Transport: DnsTransportKind.Tcp, Response.Answers.Count: 2 } && dns.UdpQuestions is 2 && dns.TcpQuestions is 1,
				$"the answer that was cut short was not asked for again over TCP: {cut.Outcome}, {dns.UdpQuestions} questions over UDP and {dns.TcpQuestions} over TCP");
			Console.WriteLine("dns-tcp=ok");

			DnsQueryResult secret = await client.QueryAsync(new DnsQuestion(DnsName.Parse("0123456789abcdef0123.example.test"), DnsRecordType.A), dnsOptions, overall.Token).ConfigureAwait(false);
			string dnsLine = DnsQueryLogEntry.From(secret, DateTimeOffset.UtcNow).ToJsonLine();

			Expect(
				!dnsLine.Contains("0123456789abcdef0123", StringComparison.Ordinal) && dnsLine.Contains("\"name\":\"***.example.test.\"", StringComparison.Ordinal) && !dnsLine.Contains("192.0.2.1", StringComparison.Ordinal),
				$"the line that is kept is not what it should be: {dnsLine}");
			Console.WriteLine("dns-log-redacted=ok");
		}

		Console.WriteLine("network=ok");
	}

	private static int FreePort()
	{
		TcpListener listener = new(IPAddress.Loopback, 0);

		try
		{
			listener.Start();

			return ((IPEndPoint)listener.LocalEndpoint).Port;
		}
		finally
		{
			listener.Stop();
		}
	}

	private static async Task<bool> WaitAsync(Func<bool> condition, TimeSpan timeout)
	{
		Stopwatch watch = Stopwatch.StartNew();

		while (!condition())
		{
			if (watch.Elapsed > timeout)
				return false;

			await Task.Delay(10).ConfigureAwait(false);
		}

		return true;
	}

	/// <summary>Behaviors that matter for the product beyond "it connects": server-rendered text, bounded results, cancellation.</summary>
	private static async Task RunExtendedChecksAsync(PostgreSqlSession session, CancellationToken cancellationToken)
	{
		// Values that a typed reader cannot show, rendered by the server.
		QueryExecutionResult text = await session.ExecuteAsync(
			"select '1 year 2 months'::interval as i, array[null, 1]::int4[] as a, '0001-01-01 BC'::date as d, 'NaN'::numeric as n",
			cancellationToken: cancellationToken).ConfigureAwait(false);
		IReadOnlyList<QueryCell> row = text.ResultSets[0].Rows[0];
		Expect(row[0].Text is "1 year 2 mons" && row[1].Text is "{NULL,1}" && row[2].Text is "0001-01-01 BC" && row[3].Text is "NaN", "server text rendering differs");
		Console.WriteLine("text-rendering=ok");

		// Rows are bounded and the rest of the statement is canceled on the server.
		Stopwatch bounded = Stopwatch.StartNew();
		QueryExecutionResult limited = await session.ExecuteAsync(
			"select generate_series(1::bigint, 10000000000::bigint)",
			new QueryLimits { MaxRows = 25 },
			cancellationToken).ConfigureAwait(false);
		Expect(limited.CanceledAfterLimit && limited.ResultSets[0].Rows.Count is 25, "the row limit did not truncate");
		Expect(bounded.ElapsedMilliseconds < 20_000, "truncating took too long; the statement was probably drained");
		Console.WriteLine($"bounded-rows=ok ms={bounded.ElapsedMilliseconds}");

		// Cancellation through the tunnel.
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		Stopwatch canceling = Stopwatch.StartNew();
		Task<QueryExecutionResult> sleeping = session.ExecuteAsync("select pg_sleep(60)", cancellationToken: cancel.Token);
		await Task.Delay(500, cancellationToken).ConfigureAwait(false);
		await cancel.CancelAsync().ConfigureAwait(false);
		await ExpectThrowsAsync<OperationCanceledException>(() => sleeping).ConfigureAwait(false);
		Expect(canceling.ElapsedMilliseconds < 20_000, "canceling took too long");
		Console.WriteLine($"cancel=ok ms={canceling.ElapsedMilliseconds}");
	}

	/// <summary>
	/// The scenario for the logins that a person takes part in, against the three throwaway SSH servers of the tests (<c>--password-port</c> checks a password, <c>--questions-port</c> asks for a password
	/// and then for a code, <c>--combined-port</c> wants the password and then the code; each with the pin of its host key, <c>--ssh-user</c> and the secrets in <c>FILENQ_PROBE_SSH_PASSWORD</c> and
	/// <c>FILENQ_PROBE_SSH_CODE</c>). A login is shown by a tunnel that is up, and nothing is sent through it: the servers do not forward, and the caller asks them what they saw.
	/// </summary>
	private static async Task RunLoginsAsync(Dictionary<string, string> options)
	{
		string user = Required(options, "ssh-user");
		string password = Environment.GetEnvironmentVariable("FILENQ_PROBE_SSH_PASSWORD")
			?? throw new InvalidOperationException("FILENQ_PROBE_SSH_PASSWORD is not set.");
		string code = Environment.GetEnvironmentVariable("FILENQ_PROBE_SSH_CODE")
			?? throw new InvalidOperationException("FILENQ_PROBE_SSH_CODE is not set.");
		using CancellationTokenSource overall = new(TimeSpan.FromSeconds(60));

		SshTunnelOptions Tunnel(string server, SshAuthentication authentication) => new()
		{
			Host = "127.0.0.1",
			Port = int.Parse(Required(options, server + "-port"), CultureInfo.InvariantCulture),
			UserName = user,
			Authentication = authentication,
			HostKeys = new InMemoryHostKeyStore(),
			PinnedHostKeyFingerprints = [Required(options, server + "-fingerprint")],
			RemoteHost = "127.0.0.1",
			RemotePort = 9,
			ConnectTimeout = TimeSpan.FromSeconds(15),
		};

		static PasswordAuthentication Password(string value)
			=> new(_ => ValueTask.FromResult<string?>(value));

		static KeyboardInteractiveAuthentication Answers(string[] answers, Action<KeyboardInteractiveRequest> seen)
			=> new((request, _) =>
			{
				seen(request);

				return ValueTask.FromResult<IReadOnlyList<string>?>(request.Round <= answers.Length ? [answers[request.Round - 1]] : []);
			});

		// 1. A password that the server checks: a wrong one is refused, the right one logs in.
		SshConnectionFailedException refused = await ExpectThrowsAsync<SshConnectionFailedException>(async () =>
		{
			await using SshTunnel unexpected = await SshTunnel.StartAsync(Tunnel("password", Password(password + "-wrong")), overall.Token).ConfigureAwait(false);
		}).ConfigureAwait(false);
		Expect(refused.Reason is SshConnectionFailureReason.AuthenticationFailed, $"a wrong password must be refused as AuthenticationFailed, got {refused.Reason}");
		Console.WriteLine("password-wrong=refused");

		await using (SshTunnel byPassword = await SshTunnel.StartAsync(Tunnel("password", Password(password)), overall.Token).ConfigureAwait(false))
		{
			Expect(byPassword.State is SshTunnelState.Running, "the tunnel of a login with a password is not running");
			Console.WriteLine("password=ok");
		}

		// 2. A server that asks questions: a password and then a code, in two rounds.
		List<string> shown = [];
		await using (SshTunnel byQuestions = await SshTunnel.StartAsync(Tunnel("questions", Answers([password, code], request => shown.Add($"{request.Round}:{request.Prompts[0].Text}:{request.Prompts[0].Echo}"))), overall.Token).ConfigureAwait(false))
		{
			Expect(byQuestions.State is SshTunnelState.Running, "the tunnel of a login with questions is not running");
			Expect(shown.Count is 2 && shown[0] is "1:Password: :False" && shown[1] is "2:Verification code: :True", $"the questions were not as the server asked them: {string.Join(" | ", shown)}");
			Console.WriteLine("questions=ok rounds=2");
		}

		// 3. Nobody answers: the login ends and the server hears nothing of it.
		SshConnectionFailedException declined = await ExpectThrowsAsync<SshConnectionFailedException>(async () =>
		{
			await using SshTunnel unexpected = await SshTunnel.StartAsync(Tunnel("questions", new KeyboardInteractiveAuthentication((_, _) => ValueTask.FromResult<IReadOnlyList<string>?>(null))), overall.Token).ConfigureAwait(false);
		}).ConfigureAwait(false);
		Expect(declined.Reason is SshConnectionFailureReason.AuthenticationFailed, $"a login that nobody answers must end as AuthenticationFailed, got {declined.Reason}");
		Console.WriteLine("questions-declined=stopped");

		// 4. A server that wants both, one after the other.
		List<string> asked = [];
		await using (SshTunnel byBoth = await SshTunnel.StartAsync(Tunnel("combined", new CombinedAuthentication(Password(password), Answers([code], request => asked.Add(request.Prompts[0].Text)))), overall.Token).ConfigureAwait(false))
		{
			Expect(byBoth.State is SshTunnelState.Running, "the tunnel of a combined login is not running");
			Expect(asked.Count is 1, $"the code must be asked for once, was asked {asked.Count} times");
			Console.WriteLine("combined=ok");
		}
	}

	private static Dictionary<string, string> Parse(string[] args)
	{
		Dictionary<string, string> options = new(StringComparer.Ordinal);
		for (int i = 0; i + 1 < args.Length; i += 2)
		{
			if (!args[i].StartsWith("--", StringComparison.Ordinal))
				throw new ArgumentException($"Unexpected argument '{args[i]}'.");

			options[args[i][2..]] = args[i + 1];
		}

		return options;
	}

	private static string Required(Dictionary<string, string> options, string name)
		=> options.TryGetValue(name, out string? value) ? value : throw new ArgumentException($"Missing --{name}.");

	private static void Expect(bool condition, string message)
	{
		if (!condition)
			throw new InvalidOperationException("Expectation failed: " + message);
	}

	private static async Task<T> ExpectThrowsAsync<T>(Func<Task> action)
		where T : Exception
	{
		try
		{
			await action().ConfigureAwait(false);
		}
		catch (T expected)
		{
			return expected;
		}

		throw new InvalidOperationException($"Expected {typeof(T).Name}, but nothing was thrown.");
	}

	/// <summary>A TCP server that says one line to whoever connects and then waits until the client goes away.</summary>
	private sealed class BannerServer : IAsyncDisposable
	{
		private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
		private readonly CancellationTokenSource _stop = new();
		private readonly byte[] _greeting;
		private readonly Task _accepting;

		public BannerServer(string greeting)
		{
			_greeting = System.Text.Encoding.ASCII.GetBytes(greeting);
			_listener.Start();
			Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
			_accepting = AcceptAsync();
		}

		public int Port { get; }

		public async ValueTask DisposeAsync()
		{
			await _stop.CancelAsync().ConfigureAwait(false);
			_listener.Stop();
			await _accepting.ConfigureAwait(false);
			_stop.Dispose();
		}

		private async Task AcceptAsync()
		{
			List<Task> handlers = [];

			try
			{
				while (!_stop.IsCancellationRequested)
					handlers.Add(HandleAsync(await _listener.AcceptSocketAsync(_stop.Token).ConfigureAwait(false)));
			}
			catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
			{
			}

			await Task.WhenAll(handlers).ConfigureAwait(false);
		}

		private async Task HandleAsync(Socket socket)
		{
			using (socket)
			{
				try
				{
					await socket.SendAsync(_greeting, _stop.Token).ConfigureAwait(false);

					byte[] buffer = new byte[16];

					while (await socket.ReceiveAsync(buffer, _stop.Token).ConfigureAwait(false) > 0)
					{
					}
				}
				catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
				{
				}
			}
		}
	}

	/// <summary>An HTTP server that redirects <c>/start</c> to <c>/next</c> and answers every other address with a short text; it reads the head of a request and closes the connection after its answer.</summary>
	private sealed class WebServer : IAsyncDisposable
	{
		private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
		private readonly CancellationTokenSource _stop = new();
		private readonly Task _accepting;
		private int _requests;
		private int _authorized;

		public WebServer()
		{
			_listener.Start();
			Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
			_accepting = AcceptAsync();
		}

		public int Port { get; }

		public int Requests => Volatile.Read(ref _requests);

		/// <summary>How many requests carried the header that the probe was asked to send.</summary>
		public int Authorized => Volatile.Read(ref _authorized);

		public async ValueTask DisposeAsync()
		{
			await _stop.CancelAsync().ConfigureAwait(false);
			_listener.Stop();
			await _accepting.ConfigureAwait(false);
			_stop.Dispose();
		}

		private async Task AcceptAsync()
		{
			List<Task> handlers = [];

			try
			{
				while (!_stop.IsCancellationRequested)
					handlers.Add(HandleAsync(await _listener.AcceptSocketAsync(_stop.Token).ConfigureAwait(false)));
			}
			catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
			{
			}

			await Task.WhenAll(handlers).ConfigureAwait(false);
		}

		private async Task HandleAsync(Socket socket)
		{
			using (socket)
			{
				try
				{
					await using NetworkStream network = new(socket, ownsSocket: false);

					byte[] buffer = new byte[8192];
					int length = 0;

					while (length < buffer.Length && !System.Text.Encoding.ASCII.GetString(buffer, 0, length).Contains("\r\n\r\n", StringComparison.Ordinal))
					{
						int read = await network.ReadAsync(buffer.AsMemory(length), _stop.Token).ConfigureAwait(false);

						if (read is 0)
							return;

						length += read;
					}

					string head = System.Text.Encoding.ASCII.GetString(buffer, 0, length);

					_ = Interlocked.Increment(ref _requests);

					if (head.Contains("Authorization: Bearer probe-secret", StringComparison.OrdinalIgnoreCase))
						_ = Interlocked.Increment(ref _authorized);

					string answer = head.StartsWith("GET /start", StringComparison.Ordinal)
						? "HTTP/1.1 302 Found\r\nLocation: /next?code=probe-secret\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
						: "HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: 12\r\nConnection: close\r\n\r\nprobe answer";

					await network.WriteAsync(System.Text.Encoding.ASCII.GetBytes(answer), _stop.Token).ConfigureAwait(false);
				}
				catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
				{
				}
			}
		}
	}

	/// <summary>
	/// A name server on the loopback address for UDP and TCP at once: it answers every question with <c>192.0.2.1</c>, except those of names that start with <c>big</c>, whose answer over UDP is cut short (the
	/// bit of truncation) and whose answer over TCP has two addresses.
	/// </summary>
	private sealed class DnsServer : IAsyncDisposable
	{
		private readonly Socket _udp;
		private readonly TcpListener _tcp;
		private readonly CancellationTokenSource _stop = new();
		private readonly List<Task> _tasks = [];
		private readonly Lock _gate = new();
		private int _udpQuestions;
		private int _tcpQuestions;

		private DnsServer(Socket udp, TcpListener tcp)
		{
			_udp = udp;
			_tcp = tcp;
			Endpoint = (IPEndPoint)udp.LocalEndPoint!;
			Track(ServeUdpAsync());
			Track(ServeTcpAsync());
		}

		public IPEndPoint Endpoint { get; }

		public int UdpQuestions => Volatile.Read(ref _udpQuestions);

		public int TcpQuestions => Volatile.Read(ref _tcpQuestions);

		/// <summary>The same port is wanted for UDP and TCP, and a port that is free for one is not always free for the other.</summary>
		public static DnsServer Start()
		{
			for (int attempt = 0; attempt < 50; attempt++)
			{
				Socket udp = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);

				udp.Bind(new IPEndPoint(IPAddress.Loopback, 0));

				TcpListener tcp = new(IPAddress.Loopback, ((IPEndPoint)udp.LocalEndPoint!).Port);

				try
				{
					tcp.Start();
				}
				catch (SocketException)
				{
					udp.Dispose();

					continue;
				}

				return new DnsServer(udp, tcp);
			}

			throw new InvalidOperationException("No port was free for both UDP and TCP.");
		}

		public async ValueTask DisposeAsync()
		{
			await _stop.CancelAsync().ConfigureAwait(false);
			_udp.Dispose();
			_tcp.Stop();

			Task[] tasks;

			lock (_gate)
				tasks = [.. _tasks];

			foreach (Task task in tasks)
			{
				try
				{
					await task.ConfigureAwait(false);
				}
				catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException or IOException)
				{
				}
			}

			_stop.Dispose();
		}

		private static byte[] Reply(byte[] query, bool cut, int answers)
		{
			// The question is copied as it came: the name, its zero byte, the type and the class.
			int end = 12;

			while (query[end] is not 0)
				end += query[end] + 1;

			end += 5;

			List<byte> message = [query[0], query[1], (byte)(cut ? 0x83 : 0x81), 0x80, 0, 1, 0, (byte)(cut ? 0 : answers), 0, 0, 0, 0];

			message.AddRange(query.AsSpan(12, end - 12).ToArray());

			for (int i = 0; !cut && i < answers; i++)
				message.AddRange([0xC0, 0x0C, 0, 1, 0, 1, 0, 0, 1, 0x2C, 0, 4, 192, 0, 2, (byte)(1 + i)]);

			return [.. message];
		}

		private static bool IsBig(byte[] query)
			=> query[12] is 3 && query[13] is (byte)'b' && query[14] is (byte)'i' && query[15] is (byte)'g';

		private void Track(Task task)
		{
			lock (_gate)
				_tasks.Add(task);
		}

		private async Task ServeUdpAsync()
		{
			byte[] buffer = new byte[512];
			EndPoint any = new IPEndPoint(IPAddress.Any, 0);

			try
			{
				while (!_stop.IsCancellationRequested)
				{
					SocketReceiveFromResult received = await _udp.ReceiveFromAsync(buffer, SocketFlags.None, any, _stop.Token).ConfigureAwait(false);
					byte[] query = buffer.AsSpan(0, received.ReceivedBytes).ToArray();

					_ = Interlocked.Increment(ref _udpQuestions);
					_ = await _udp.SendToAsync(Reply(query, IsBig(query), 1), SocketFlags.None, received.RemoteEndPoint, _stop.Token).ConfigureAwait(false);
				}
			}
			catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
			{
			}
		}

		private async Task ServeTcpAsync()
		{
			try
			{
				while (!_stop.IsCancellationRequested)
					Track(ServeConnectionAsync(await _tcp.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false)));
			}
			catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
			{
			}
		}

		private async Task ServeConnectionAsync(TcpClient client)
		{
			using (client)
			{
				try
				{
					NetworkStream stream = client.GetStream();
					byte[] prefix = new byte[2];

					while (await stream.ReadAtLeastAsync(prefix, 2, throwOnEndOfStream: false, _stop.Token).ConfigureAwait(false) is 2)
					{
						byte[] query = new byte[(prefix[0] << 8) | prefix[1]];

						await stream.ReadExactlyAsync(query, _stop.Token).ConfigureAwait(false);
						_ = Interlocked.Increment(ref _tcpQuestions);

						byte[] reply = Reply(query, cut: false, IsBig(query) ? 2 : 1);
						byte[] framed = [(byte)(reply.Length >> 8), (byte)reply.Length, .. reply];

						await stream.WriteAsync(framed, _stop.Token).ConfigureAwait(false);
					}
				}
				catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
				{
				}
			}
		}
	}

	/// <summary>A TLS server that completes the handshake with the certificate it is given and counts what the clients send after it.</summary>
	private sealed class TlsServer : IAsyncDisposable
	{
		private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
		private readonly CancellationTokenSource _stop = new();
		private readonly SslServerAuthenticationOptions _options;
		private readonly Task _accepting;
		private int _handshakes;
		private int _closedByClient;
		private long _applicationBytes;

		public TlsServer(X509Certificate2 certificate)
		{
			_options = new SslServerAuthenticationOptions { ServerCertificateContext = SslStreamCertificateContext.Create(certificate, null, offline: true), ClientCertificateRequired = false };
			_listener.Start();
			Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
			_accepting = AcceptAsync();
		}

		public int Port { get; }

		public int Handshakes => Volatile.Read(ref _handshakes);

		public int ClosedByClient => Volatile.Read(ref _closedByClient);

		public long ApplicationBytes => Interlocked.Read(ref _applicationBytes);

		public async ValueTask DisposeAsync()
		{
			await _stop.CancelAsync().ConfigureAwait(false);
			_listener.Stop();
			await _accepting.ConfigureAwait(false);
			_stop.Dispose();
		}

		private async Task AcceptAsync()
		{
			List<Task> handlers = [];

			try
			{
				while (!_stop.IsCancellationRequested)
					handlers.Add(HandleAsync(await _listener.AcceptSocketAsync(_stop.Token).ConfigureAwait(false)));
			}
			catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
			{
			}

			await Task.WhenAll(handlers).ConfigureAwait(false);
		}

		private async Task HandleAsync(Socket socket)
		{
			using (socket)
			{
				try
				{
					await using NetworkStream network = new(socket, ownsSocket: false);
					await using SslStream tls = new(network, leaveInnerStreamOpen: true);

					await tls.AuthenticateAsServerAsync(_options, _stop.Token).ConfigureAwait(false);
					_ = Interlocked.Increment(ref _handshakes);

					byte[] buffer = new byte[1024];
					int read;

					while ((read = await tls.ReadAsync(buffer, _stop.Token).ConfigureAwait(false)) > 0)
						_ = Interlocked.Add(ref _applicationBytes, read);

					_ = Interlocked.Increment(ref _closedByClient);
				}
				catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException or ObjectDisposedException or System.Security.Authentication.AuthenticationException)
				{
				}
			}
		}
	}
}
