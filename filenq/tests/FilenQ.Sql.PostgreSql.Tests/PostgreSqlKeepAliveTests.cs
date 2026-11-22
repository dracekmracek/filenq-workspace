// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Npgsql;

namespace FilenQ.Sql.PostgreSql.Tests;

/// <summary>
/// How often the operating system probes a connection that says nothing. A firewall or a NAT drops a flow that is silent for long, and the connection of a person's session sits idle
/// between two statements; no test can wait for a network to do that, so the settings of the connection are what is checked, as the data source reports them.
/// </summary>
[TestClass]
public sealed class PostgreSqlKeepAliveTests
{
	[TestMethod]
	public void A_connection_that_a_session_keeps_for_a_person_is_probed_after_a_minute_of_silence_and_every_fifteen_seconds_after_that()
	{
		NpgsqlConnectionStringBuilder settings = SettingsOf(dedicated: true);

		Assert.IsTrue(settings.TcpKeepAlive);
		Assert.AreEqual(60, settings.TcpKeepAliveTime);
		Assert.AreEqual(15, settings.TcpKeepAliveInterval);
	}

	[TestMethod]
	public void A_pooled_connection_is_probed_on_the_timing_of_the_operating_system()
	{
		NpgsqlConnectionStringBuilder settings = SettingsOf(dedicated: false);

		Assert.IsTrue(settings.TcpKeepAlive);
		Assert.AreEqual(0, settings.TcpKeepAliveTime, "zero is the timing of the operating system");
		Assert.AreEqual(0, settings.TcpKeepAliveInterval);
	}

	private static NpgsqlConnectionStringBuilder SettingsOf(bool dedicated)
	{
		PostgreSqlConnectionOptions options = new()
		{
			Host = "db.example.test",
			Database = "app",
			UserName = "app",
			PasswordProvider = static _ => ValueTask.FromResult("not-a-real-password"),
			DedicatedConnection = dedicated,
		};

		using NpgsqlDataSource dataSource = PostgreSqlSession.BuildDataSource(options);

		return new NpgsqlConnectionStringBuilder(dataSource.ConnectionString);
	}
}
