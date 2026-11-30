// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.TestSupport;

namespace FilenQ.Connections.Tests;

internal static class Integration
{
	/// <summary>Upper bound for any integration test (milliseconds). A hung network test must fail, never block CI until the job timeout.</summary>
	public const int TimeoutMilliseconds = 90_000;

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

	/// <summary>A key made with ssh-keygen. A test that makes its key before it starts a server needs it: a machine without ssh-keygen (or a Windows run) is not told by a failure.</summary>
	public static Task<AgentTestKey> GenerateKeyAsync(string folder, string name, string type, int bits = 0)
		=> RequireAsync(() => AgentKeys.GenerateAsync(folder, name, type, bits));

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
