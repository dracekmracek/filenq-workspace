// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.TestSupport;

namespace FilenQ.Sql.PostgreSql.Tests;

internal static class Integration
{
	/// <summary>Upper bound for any integration test (milliseconds). A hung network test must fail, never block CI until the job timeout.</summary>
	public const int TimeoutMilliseconds = 120_000;

	/// <summary>
	/// Starts an integration fixture. A missing external tool is inconclusive locally but a hard failure when
	/// FILENQ_REQUIRE_INTEGRATION is set (CI), so skipped coverage can never pass silently.
	/// </summary>
	public static async Task<T> RequireAsync<T>(Func<Task<T>> start)
	{
		try
		{
			return await start().ConfigureAwait(false);
		}
		catch (IntegrationPrerequisiteMissingException ex)
		{
			if (ToolLocator.RequireIntegration)
				Assert.Fail($"A required integration prerequisite is missing: {ex.Message}");

			Assert.Inconclusive(ex.Message);
			throw;
		}
	}

	/// <summary>Finds an external tool the same way: a missing one is inconclusive locally and a hard failure when FILENQ_REQUIRE_INTEGRATION is set.</summary>
	public static T Require<T>(Func<T> find)
	{
		try
		{
			return find();
		}
		catch (IntegrationPrerequisiteMissingException ex)
		{
			if (ToolLocator.RequireIntegration)
				Assert.Fail($"A required integration prerequisite is missing: {ex.Message}");

			Assert.Inconclusive(ex.Message);
			throw;
		}
	}
}

/// <summary>
/// One PostgreSQL server for the whole test run: starting a server costs seconds, and every test isolates itself with
/// uniquely named tables and by reading only the log written after its own mark.
/// </summary>
internal static class SharedPostgreSql
{
	private static readonly Lazy<Task<PostgreSqlFixture>> s_server = new(() => Integration.RequireAsync(PostgreSqlFixture.StartAsync));

	public static Task<PostgreSqlFixture> GetAsync()
		=> s_server.Value;

	public static async Task DisposeAsync()
	{
		if (!s_server.IsValueCreated)
			return;

		try
		{
			PostgreSqlFixture fixture = await s_server.Value.ConfigureAwait(false);
			await fixture.DisposeAsync().ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is AssertInconclusiveException or AssertFailedException)
		{
			// The server never started; nothing to dispose.
		}
	}
}

[TestClass]
public static class AssemblyLifetime
{
	[AssemblyCleanup]
	public static Task CleanupAsync()
		=> SharedPostgreSql.DisposeAsync();
}
