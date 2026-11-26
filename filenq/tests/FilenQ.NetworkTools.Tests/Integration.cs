// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.TestSupport;

namespace FilenQ.NetworkTools.Tests;

internal static class Integration
{
	/// <summary>Finds an external tool: a missing one is inconclusive locally and a hard failure when FILENQ_REQUIRE_INTEGRATION is set (CI), so skipped coverage can never pass silently.</summary>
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

	/// <summary>Starts an integration fixture, with the same rule for a missing prerequisite as <see cref="Require{T}"/>.</summary>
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
}
