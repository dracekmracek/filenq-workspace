// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using FilenQ.TestSupport;
using Microsoft.Extensions.Logging;

namespace FilenQ.Sql.PostgreSql.Tests;

internal static class PgTest
{
	public static PostgreSqlTlsTrust TrustOf(TestPki pki)
	{
		using X509Certificate2 root = pki.CreateRootCertificate();
		return PostgreSqlTlsTrust.CustomRoots([root]);
	}

	/// <summary>
	/// Options that dial the fixture's loopback address but verify the certificate against the logical name
	/// <see cref="PostgreSqlFixture.ServerName"/>, exactly like a connection through an SSH tunnel. With <paramref name="connectHost"/> the
	/// driver dials that host name or address itself instead, and no endpoint is given.
	/// </summary>
	public static PostgreSqlConnectionOptions Options(
		PostgreSqlFixture pg,
		bool allowWrites = false,
		IPEndPoint? connectEndpoint = null,
		string? host = null,
		PostgreSqlTlsTrust? trust = null,
		string? password = null,
		ILogger? logger = null,
		Action? onPasswordRequested = null,
		int? maxConnections = null,
		string? connectHost = null,
		bool dedicated = false,
		string? applicationName = null)
	{
		return new PostgreSqlConnectionOptions
		{
			Host = host ?? PostgreSqlFixture.ServerName,
			Port = pg.Port,
			ConnectEndpoint = connectHost is null ? connectEndpoint ?? pg.Endpoint : null,
			ConnectHost = connectHost,
			Database = PostgreSqlFixture.DatabaseName,
			UserName = PostgreSqlFixture.AppUser,
			PasswordProvider = _ =>
			{
				onPasswordRequested?.Invoke();
				return ValueTask.FromResult(password ?? pg.AppPassword);
			},
			TlsTrust = trust ?? TrustOf(pg.Pki),
			AllowWrites = allowWrites,
			ConnectTimeout = TimeSpan.FromSeconds(10),
			Logger = logger,
			MaxConnections = maxConnections ?? PostgreSqlConnectionOptions.DefaultMaxConnections,
			DedicatedConnection = dedicated,
			ApplicationName = applicationName ?? "FilenQ",
		};
	}

	public static string UniqueName(string prefix)
		=> $"{prefix}_{Guid.NewGuid():N}";

	public static string Only(QueryExecutionResult result)
	{
		Assert.HasCount(1, result.ResultSets);
		Assert.HasCount(1, result.ResultSets[0].Rows);
		Assert.HasCount(1, result.ResultSets[0].Rows[0]);
		return result.ResultSets[0].Rows[0][0].Text ?? "<NULL>";
	}
}

/// <summary>
/// Looks at the server from the outside with <c>psql</c> (superuser), so a test never has to take the word of the code under
/// test about whether a query is still running.
/// </summary>
internal static class ServerActivity
{
	public static async Task<int> CountActiveAsync(PostgreSqlFixture pg, string queryFragment)
	{
		string escaped = queryFragment.Replace("'", "''", StringComparison.Ordinal);
		string output = await pg.RunPsqlAsync(
			$"select count(*) from pg_stat_activity where state = 'active' and pid <> pg_backend_pid() and query like '%{escaped}%'");
		return int.Parse(output.Trim(), CultureInfo.InvariantCulture);
	}

	/// <summary>How many connections of the server carry this application name: the connections of one session, since each test gives its own session a name of its own.</summary>
	public static async Task<int> CountBackendsAsync(PostgreSqlFixture pg, string applicationName)
	{
		string output = await pg.RunPsqlAsync($"select count(*) from pg_stat_activity where backend_type = 'client backend' and application_name = '{applicationName}'");
		return int.Parse(output.Trim(), CultureInfo.InvariantCulture);
	}

	/// <summary>Ends a connection of the server, as an administrator does.</summary>
	public static async Task TerminateAsync(PostgreSqlFixture pg, int backendPid)
	{
		string output = await pg.RunPsqlAsync($"select pg_terminate_backend({backendPid.ToString(CultureInfo.InvariantCulture)})");
		Assert.AreEqual("t", output.Trim(), "the server accepted the termination");
	}

	/// <summary>How many connections carrying this application name wait for a lock of another session.</summary>
	public static async Task<int> CountWaitingForLockAsync(PostgreSqlFixture pg, string applicationName)
	{
		string output = await pg.RunPsqlAsync($"select count(*) from pg_stat_activity where application_name = '{applicationName}' and wait_event_type = 'Lock'");
		return int.Parse(output.Trim(), CultureInfo.InvariantCulture);
	}

	public static Task<bool> BecomesWaitingForLockAsync(PostgreSqlFixture pg, string applicationName, TimeSpan timeout)
		=> PollAsync(async () => await CountWaitingForLockAsync(pg, applicationName) > 0, timeout);

	public static Task<bool> StopsWaitingForLockAsync(PostgreSqlFixture pg, string applicationName, TimeSpan timeout)
		=> PollAsync(async () => await CountWaitingForLockAsync(pg, applicationName) is 0, timeout);

	public static Task<bool> BecomesActiveAsync(PostgreSqlFixture pg, string queryFragment, TimeSpan timeout)
		=> PollAsync(async () => await CountActiveAsync(pg, queryFragment) > 0, timeout);

	public static Task<bool> BecomesIdleAsync(PostgreSqlFixture pg, string queryFragment, TimeSpan timeout)
		=> PollAsync(async () => await CountActiveAsync(pg, queryFragment) is 0, timeout);

	private static async Task<bool> PollAsync(Func<Task<bool>> condition, TimeSpan timeout)
	{
		Stopwatch stopwatch = Stopwatch.StartNew();
		while (true)
		{
			if (await condition())
				return true;

			if (stopwatch.Elapsed > timeout)
				return false;

			await Task.Delay(100);
		}
	}
}

/// <summary>A real sshd, a trusted host key and a running <see cref="SshTunnel"/> to the fixture's PostgreSQL port.</summary>
internal sealed class TunneledPostgres : IAsyncDisposable
{
	private TunneledPostgres(SshdFixture sshd, SshTunnel tunnel)
	{
		Sshd = sshd;
		Tunnel = tunnel;
	}

	public SshdFixture Sshd { get; }

	public SshTunnel Tunnel { get; }

	/// <param name="permitOpenPorts">Destinations the SSH server allows. Leave out the PostgreSQL port to make the server refuse it.</param>
	public static async Task<TunneledPostgres> StartAsync(PostgreSqlFixture pg, IReadOnlyList<int> permitOpenPorts, CancellationToken cancellationToken)
	{
		SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = permitOpenPorts }));
		try
		{
			InMemoryHostKeyStore store = new();
			await store.AddAsync(new TrustedHostKey(new HostEndpoint("127.0.0.1", sshd.Port), sshd.HostKey, DateTimeOffset.UtcNow), cancellationToken);

			SshTunnel tunnel = await SshTunnel.StartAsync(
				new SshTunnelOptions
				{
					Host = "127.0.0.1",
					Port = sshd.Port,
					UserName = sshd.UserName,
					Authentication = new PrivateKeyAuthentication(sshd.AuthorizedClientKeyPath, passphraseProvider: null),
					HostKeys = store,
					RemoteHost = "127.0.0.1",
					RemotePort = pg.Port,
					ConnectTimeout = TimeSpan.FromSeconds(10),
				},
				cancellationToken);

			return new TunneledPostgres(sshd, tunnel);
		}
		catch
		{
			await sshd.DisposeAsync();
			throw;
		}
	}

	public async ValueTask DisposeAsync()
	{
		await Tunnel.DisposeAsync();
		await Sshd.DisposeAsync();
	}
}
