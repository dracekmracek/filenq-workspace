// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace FilenQ.TestSupport;

/// <summary>
/// A real PostgreSQL server created with <c>initdb</c> in a private temporary directory and run unprivileged.
/// It listens on one loopback TCP port only (no Unix socket), requires TLS with SCRAM-SHA-256 and rejects plain-text
/// connections in <c>pg_hba.conf</c>. The server certificate comes from a per-run <see cref="TestPki"/> and every
/// password is random and synthetic. Nothing here touches real databases or persists outside the temporary directory.
/// </summary>
/// <remarks>
/// The command-line client <c>psql</c> (libpq, a different TLS stack from .NET) bootstraps the server and is also
/// offered as an independent oracle: when it accepts or rejects a connection, the cause cannot be a bug in the code
/// under test.
/// </remarks>
public sealed class PostgreSqlFixture : IAsyncDisposable
{
	/// <summary>The only DNS name in the server certificate. It does not resolve; clients dial 127.0.0.1 and verify this name.</summary>
	public const string ServerName = "db.filenq.test";

	public const string AdminUser = "filenq_admin";
	public const string AppUser = "filenq_app";
	public const string DatabaseName = "filenq_test";

	private readonly TempDirectory _directory;
	private readonly string _binDirectory;
	private readonly string _dataDirectory;
	private readonly string _logPath;
	private readonly string _rootCertificatePath;
	private ManagedProcess _server;
	private int _disposed;

	private PostgreSqlFixture(
		TempDirectory directory,
		string binDirectory,
		string dataDirectory,
		string logPath,
		string rootCertificatePath,
		ManagedProcess server)
	{
		_directory = directory;
		_binDirectory = binDirectory;
		_dataDirectory = dataDirectory;
		_logPath = logPath;
		_rootCertificatePath = rootCertificatePath;
		_server = server;
	}

	public int Port { get; private init; }

	public string AdminPassword { get; private init; } = string.Empty;

	public string AppPassword { get; private init; } = string.Empty;

	/// <summary>The CA that signed the server certificate. Clients that trust it (and only it) can verify the server.</summary>
	public TestPki Pki { get; private init; } = null!;

	public IPEndPoint Endpoint
		=> new(IPAddress.Loopback, Port);

	public bool IsRunning
		=> !_server.HasExited;

	/// <summary>Everything the server has logged so far.</summary>
	public string Log
		=> ReadLogSince(0);

	/// <summary>A position in the server log. Pass it to <see cref="ReadLogSince"/> to see only what happened afterwards.</summary>
	public long LogMark
		=> File.Exists(_logPath) ? new FileInfo(_logPath).Length : 0;

	public static async Task<PostgreSqlFixture> StartAsync()
	{
		string binDirectory = ToolLocator.PostgreSqlBinDirectory;
		string initdb = Path.Combine(binDirectory, ExecutableName("initdb"));
		string postgres = Path.Combine(binDirectory, ExecutableName("postgres"));
		string psql = Path.Combine(binDirectory, ExecutableName("psql"));

		foreach (string tool in new[] { postgres, psql, Path.Combine(binDirectory, ExecutableName("pg_ctl")) })
		{
			if (!File.Exists(tool))
				throw new IntegrationPrerequisiteMissingException($"'{Path.GetFileName(tool)}' was not found next to initdb in '{binDirectory}'.");
		}

		TempDirectory directory = new("filenq-pg");
		TestPki? pki = null;
		ManagedProcess? server = null;
		try
		{
			string adminPassword = NewSyntheticPassword();
			string appPassword = NewSyntheticPassword();

			pki = TestPki.Create("FilenQ test root CA (synthetic, per run)", ServerName);

			string tlsDirectory = directory.Combine("tls");
			Directory.CreateDirectory(tlsDirectory);
			string serverCertificatePath = Path.Combine(tlsDirectory, "server.crt");
			string serverKeyPath = Path.Combine(tlsDirectory, "server.key");
			string rootCertificatePath = Path.Combine(tlsDirectory, "root.crt");
			await File.WriteAllTextAsync(serverCertificatePath, pki.ServerCertificatePem).ConfigureAwait(false);
			await File.WriteAllTextAsync(rootCertificatePath, pki.RootCertificatePem).ConfigureAwait(false);
			await File.WriteAllTextAsync(serverKeyPath, pki.ServerPrivateKeyPem).ConfigureAwait(false);

			// PostgreSQL refuses a private key that group or others can read.
			if (!OperatingSystem.IsWindows())
				File.SetUnixFileMode(serverKeyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);

			string dataDirectory = directory.Combine("data");
			string logDirectory = directory.Combine("log");
			string logPath = Path.Combine(logDirectory, "postgresql.log");
			Directory.CreateDirectory(logDirectory);

			string passwordFile = directory.Combine("admin.pw");
			await File.WriteAllTextAsync(passwordFile, adminPassword + "\n").ConfigureAwait(false);
			try
			{
				await ManagedProcess.RunAsync(
					initdb,
					[
						"-D", dataDirectory,
						"-U", AdminUser,
						"-E", "UTF8",
						"--no-locale",
						"--no-sync",
						"--auth=scram-sha-256",
						$"--pwfile={passwordFile}",
					],
					TimeSpan.FromSeconds(120)).ConfigureAwait(false);
			}
			finally
			{
				File.Delete(passwordFile);
			}

			// TLS is mandatory: the first rule admits SSL connections with SCRAM, the second rejects every other TCP connection.
			await File.WriteAllTextAsync(
				Path.Combine(dataDirectory, "pg_hba.conf"),
				"hostssl all all 127.0.0.1/32 scram-sha-256\nhost    all all 127.0.0.1/32 reject\n").ConfigureAwait(false);

			int port = 0;
			for (int attempt = 1; ; attempt++)
			{
				port = TestPorts.GetFreeTcpPort();
				server = ManagedProcess.Start(
					postgres,
					[
						"-D", dataDirectory,
						"-p", port.ToString(System.Globalization.CultureInfo.InvariantCulture),
						"-c", "listen_addresses=127.0.0.1",
						"-c", "unix_socket_directories=",
						"-c", "ssl=on",
						"-c", $"ssl_cert_file={serverCertificatePath}",
						"-c", $"ssl_key_file={serverKeyPath}",
						"-c", "ssl_min_protocol_version=TLSv1.2",
						"-c", "password_encryption=scram-sha-256",
						"-c", "fsync=off",
						"-c", "synchronous_commit=off",
						"-c", "full_page_writes=off",
						"-c", "max_connections=40",
						"-c", "shared_buffers=16MB",
						"-c", "logging_collector=on",
						"-c", $"log_directory={logDirectory}",
						"-c", "log_filename=postgresql.log",
						"-c", "log_rotation_age=0",
						"-c", "log_rotation_size=0",
						"-c", "log_connections=on",
						"-c", "log_disconnections=on",
						"-c", "log_min_messages=warning",
						"-c", "log_line_prefix=%m [%p] ",
					]);

				try
				{
					await WaitForReadyAsync(logPath, server, TimeSpan.FromSeconds(60)).ConfigureAwait(false);
					break;
				}
				catch (InvalidOperationException) when (attempt < 5 && StartFailedBecausePortWasTaken(server, logPath))
				{
					// A free port can be taken between reservation and bind; retry with a fresh one.
					await server.DisposeAsync().ConfigureAwait(false);
					server = null;
				}
			}

			PostgreSqlFixture fixture = new(directory, binDirectory, dataDirectory, logPath, rootCertificatePath, server!)
			{
				Port = port,
				AdminPassword = adminPassword,
				AppPassword = appPassword,
				Pki = pki,
			};

			await fixture.BootstrapAsync(psql).ConfigureAwait(false);
			return fixture;
		}
		catch
		{
			if (server is not null)
				await server.DisposeAsync().ConfigureAwait(false);

			pki?.Dispose();
			directory.Dispose();
			throw;
		}
	}

	public string ReadLogSince(long mark)
	{
		if (!File.Exists(_logPath))
			return string.Empty;

		using FileStream stream = new(_logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
		if (mark >= stream.Length)
			return string.Empty;

		stream.Seek(mark, SeekOrigin.Begin);
		using StreamReader reader = new(stream, Encoding.UTF8);
		return reader.ReadToEnd();
	}

	/// <summary>Waits until <paramref name="text"/> appears in the log written after <paramref name="sinceMark"/>.</summary>
	public Task<bool> WaitForLogAsync(string text, long sinceMark, TimeSpan timeout)
		=> TestWait.UntilAsync(() => ReadLogSince(sinceMark).Contains(text, StringComparison.Ordinal), timeout);

	/// <summary>Waits until any of <paramref name="texts"/> appears. Use when the server's wording differs between platforms or TLS libraries.</summary>
	public Task<bool> WaitForAnyLogAsync(IReadOnlyList<string> texts, long sinceMark, TimeSpan timeout)
		=> TestWait.UntilAsync(
			() =>
			{
				string log = ReadLogSince(sinceMark);
				return texts.Any(text => log.Contains(text, StringComparison.Ordinal));
			},
			timeout);

	/// <summary>How many times <paramref name="text"/> occurs in the log written after <paramref name="sinceMark"/>.</summary>
	public int CountInLog(string text, long sinceMark)
	{
		string log = ReadLogSince(sinceMark);
		int count = 0;
		for (int index = log.IndexOf(text, StringComparison.Ordinal); index >= 0; index = log.IndexOf(text, index + text.Length, StringComparison.Ordinal))
			count++;

		return count;
	}

	/// <summary>
	/// Runs one SQL command with <c>psql</c> against the fixture and returns its output. A non-zero exit throws with the
	/// output attached. <paramref name="sslMode"/> is a libpq value; <c>verify-full</c> checks the certificate chain and
	/// the name <see cref="ServerName"/> against <see cref="Pki"/>.
	/// </summary>
	public Task<string> RunPsqlAsync(
		string sql,
		string sslMode = "verify-full",
		string? user = null,
		string? password = null,
		string database = "postgres",
		string? serverName = null,
		string? rootCertificatePath = null)
	{
		user ??= AdminUser;
		password ??= user == AppUser ? AppPassword : AdminPassword;

		string psql = Path.Combine(_binDirectory, ExecutableName("psql"));
		return ManagedProcess.RunAsync(
			psql,
			["-X", "-q", "-t", "-A", "-v", "ON_ERROR_STOP=1", "-d", ConnectionInfo(sslMode, user, database, serverName, rootCertificatePath), "-c", sql],
			TimeSpan.FromSeconds(30),
			environment: new Dictionary<string, string> { ["PGPASSWORD"] = password, ["PGCONNECT_TIMEOUT"] = "10" });
	}

	public async ValueTask DisposeAsync()
	{
		if (Interlocked.Exchange(ref _disposed, 1) is 1)
			return;

		// A graceful shutdown lets the postmaster release its shared memory. Killing it would leave a System V segment
		// behind per run, and the default limit on macOS is small enough to eventually break later runs.
		try
		{
			await ManagedProcess.RunAsync(
				Path.Combine(_binDirectory, ExecutableName("pg_ctl")),
				["stop", "-D", _dataDirectory, "-m", "fast", "-w", "-t", "20"],
				TimeSpan.FromSeconds(30)).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
		{
			// Fall through: the process is killed below.
		}

		await _server.DisposeAsync().ConfigureAwait(false);
		Pki.Dispose();
		_directory.Dispose();
	}

	private async Task BootstrapAsync(string psql)
	{
		string scriptPath = _directory.Combine("bootstrap.sql");
		await File.WriteAllTextAsync(
			scriptPath,
			$"CREATE ROLE {AppUser} LOGIN PASSWORD '{AppPassword}' NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION;\n" +
			$"CREATE DATABASE {DatabaseName} OWNER {AppUser};\n").ConfigureAwait(false);

		try
		{
			await ManagedProcess.RunAsync(
				psql,
				["-X", "-q", "-v", "ON_ERROR_STOP=1", "-d", ConnectionInfo("verify-full", AdminUser, "postgres"), "-f", scriptPath],
				TimeSpan.FromSeconds(60),
				environment: new Dictionary<string, string> { ["PGPASSWORD"] = AdminPassword, ["PGCONNECT_TIMEOUT"] = "10" }).ConfigureAwait(false);
		}
		finally
		{
			File.Delete(scriptPath);
		}
	}

	/// <summary>libpq connection string that dials 127.0.0.1 but verifies the certificate against <see cref="ServerName"/>.</summary>
	private string ConnectionInfo(string sslMode, string user, string database, string? serverName = null, string? rootCertificatePath = null)
		=> $"host={serverName ?? ServerName} hostaddr=127.0.0.1 port={Port.ToString(System.Globalization.CultureInfo.InvariantCulture)} dbname={database} user={user} sslmode={sslMode} sslrootcert='{rootCertificatePath ?? _rootCertificatePath}'";

	private static async Task WaitForReadyAsync(string logPath, ManagedProcess server, TimeSpan timeout)
	{
		using CancellationTokenSource cts = new(timeout);
		while (!cts.IsCancellationRequested)
		{
			if (File.Exists(logPath) && ReadAll(logPath).Contains("database system is ready to accept connections", StringComparison.Ordinal))
				return;

			if (server.HasExited)
				throw new InvalidOperationException($"postgres exited with code {server.ExitCode} before it was ready.{Environment.NewLine}{Describe(server, logPath)}");

			try
			{
				await Task.Delay(50, cts.Token).ConfigureAwait(false);
			}
			catch (OperationCanceledException)
			{
				break;
			}
		}

		throw new InvalidOperationException($"postgres was not ready within {timeout}.{Environment.NewLine}{Describe(server, logPath)}");
	}

	private static bool StartFailedBecausePortWasTaken(ManagedProcess server, string logPath)
		=> Describe(server, logPath).Contains("Address already in use", StringComparison.OrdinalIgnoreCase);

	private static string Describe(ManagedProcess server, string logPath)
		=> server.Output + (File.Exists(logPath) ? Environment.NewLine + ReadAll(logPath) : string.Empty);

	private static string ReadAll(string path)
	{
		using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
		using StreamReader reader = new(stream, Encoding.UTF8);
		return reader.ReadToEnd();
	}

	/// <summary>URL-safe random text without quote characters, so it can sit in a SQL literal. Synthetic, used once, never stored.</summary>
	private static string NewSyntheticPassword()
		=> Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).Replace('+', '-').Replace('/', '_').TrimEnd('=');

	private static string ExecutableName(string name)
		=> OperatingSystem.IsWindows() ? name + ".exe" : name;
}
