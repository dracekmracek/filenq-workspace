// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography.X509Certificates;
using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Keys;
using FilenQ.Connections.Ssh;
using FilenQ.Sql.PostgreSql;

namespace FilenQ.NativeAot.Probe;

/// <summary>
/// Runs the SSH tunnel and the PostgreSQL session against real servers and reports what happened, one line per fact.
/// Exits with 0 only when every expectation held. Arguments are <c>--name value</c> pairs; secrets (the database password in
/// <c>FILENQ_PROBE_PG_PASSWORD</c>, an optional private key passphrase in <c>FILENQ_PROBE_SSH_PASSPHRASE</c>) come from the
/// environment so that they never appear in a process listing. <c>--scenario quick</c> stops after the first query; it is
/// meant for running the same probe with many key types. <c>--scenario keys --keys-directory &lt;folder&gt;</c> needs no server at all (see <see cref="RunKeysAsync"/>).
/// </summary>
internal static class Program
{
	private static async Task<int> Main(string[] args)
	{
		try
		{
			Dictionary<string, string> options = Parse(args);

			if (options.GetValueOrDefault("scenario") is "keys")
				await RunKeysAsync(options).ConfigureAwait(false);
			else
				await RunAsync(options).ConfigureAwait(false);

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
}
