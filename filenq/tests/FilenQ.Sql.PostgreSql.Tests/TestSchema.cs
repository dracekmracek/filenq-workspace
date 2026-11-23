// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.TestSupport;

namespace FilenQ.Sql.PostgreSql.Tests;

/// <summary>A schema of the test's own in the shared database, dropped with everything in it when the test ends, so that tests do not see each other's objects.</summary>
internal sealed class TestSchema : IAsyncDisposable
{
	private readonly PostgreSqlFixture _pg;

	private TestSchema(PostgreSqlFixture pg, string name)
	{
		_pg = pg;
		Name = name;
	}

	public string Name { get; }

	public static async Task<TestSchema> CreateAsync(PostgreSqlFixture pg, string? name = null)
	{
		name ??= PgTest.UniqueName("tp");
		_ = await App(pg, $"create schema {PostgreSqlIdentifier.Quote(name)}");
		return new TestSchema(pg, name);
	}

	/// <summary>The name of a relation of the schema, for use in SQL.</summary>
	public string Q(string relation)
		=> PostgreSqlIdentifier.Qualify(Name, relation);

	/// <summary>Runs SQL as the user of the sessions under test.</summary>
	public Task<string> RunAsync(string sql)
		=> App(_pg, sql);

	/// <summary>Runs SQL as the administrator of the server.</summary>
	public Task<string> RunAsAdminAsync(string sql)
		=> _pg.RunPsqlAsync(sql, database: PostgreSqlFixture.DatabaseName);

	public async ValueTask DisposeAsync()
		=> _ = await _pg.RunPsqlAsync($"drop schema if exists {PostgreSqlIdentifier.Quote(Name)} cascade", database: PostgreSqlFixture.DatabaseName);

	private static Task<string> App(PostgreSqlFixture pg, string sql)
		=> pg.RunPsqlAsync(sql, user: PostgreSqlFixture.AppUser, database: PostgreSqlFixture.DatabaseName);
}
