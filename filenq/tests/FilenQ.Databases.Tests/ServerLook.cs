// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Globalization;
using FilenQ.TestSupport;

namespace FilenQ.Databases.Tests;

/// <summary>
/// Looks at a PostgreSQL server from the outside, with <c>psql</c> as its administrator, so that a test never takes the word of the code under test about a transaction that was
/// committed, a session that is still there or a statement that is still running.
/// </summary>
internal static class ServerLook
{
	private static readonly TimeSpan s_patience = TimeSpan.FromSeconds(20);

	/// <summary>The rows of a table as the administrator sees them: what is committed.</summary>
	public static async Task<string> CountRowsAsync(PostgreSqlFixture pg, string table)
		=> (await pg.RunPsqlAsync($"select count(*) from {table}", database: PostgreSqlFixture.DatabaseName)).Trim();

	/// <summary>How many sessions of the server have this application name, and (when given) are in this state: <c>idle</c>, <c>active</c>, <c>idle in transaction</c>.</summary>
	public static async Task<int> CountSessionsAsync(PostgreSqlFixture pg, string applicationName, string? state = null)
	{
		string stateFilter = state is null ? string.Empty : $" and state = '{Quote(state)}'";
		string output = await pg.RunPsqlAsync($"select count(*) from pg_stat_activity where application_name = '{Quote(applicationName)}'{stateFilter}");

		return int.Parse(output.Trim(), CultureInfo.InvariantCulture);
	}

	/// <summary>Waits until the number of such sessions is what is expected, which a server takes a moment to reach after a connection ends.</summary>
	public static async Task<bool> WaitForSessionsAsync(PostgreSqlFixture pg, string applicationName, string? state, int expected, CancellationToken cancellationToken)
	{
		Stopwatch stopwatch = Stopwatch.StartNew();

		while (true)
		{
			if (await CountSessionsAsync(pg, applicationName, state) == expected)
				return true;

			if (stopwatch.Elapsed > s_patience)
				return false;

			await Task.Delay(100, cancellationToken);
		}
	}

	/// <summary>Ends the server's side of the connections with this application name, as an administrator or a restart does.</summary>
	public static async Task TerminateSessionsAsync(PostgreSqlFixture pg, string applicationName)
		=> _ = await pg.RunPsqlAsync($"select pg_terminate_backend(pid) from pg_stat_activity where application_name = '{Quote(applicationName)}'");

	/// <summary>Waits until a statement with this text is (or is no longer) running on the server.</summary>
	public static async Task<bool> WaitForActivityAsync(PostgreSqlFixture pg, string fragment, bool active, CancellationToken cancellationToken)
	{
		Stopwatch stopwatch = Stopwatch.StartNew();

		while (true)
		{
			string output = await pg.RunPsqlAsync($"select count(*) from pg_stat_activity where state = 'active' and pid <> pg_backend_pid() and query like '%{Quote(fragment)}%'");
			bool isActive = int.Parse(output.Trim(), CultureInfo.InvariantCulture) > 0;

			if (isActive == active)
				return true;

			if (stopwatch.Elapsed > s_patience)
				return false;

			await Task.Delay(100, cancellationToken);
		}
	}

	private static string Quote(string text)
		=> text.Replace("'", "''", StringComparison.Ordinal);
}
