// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.TestSupport;

/// <summary>
/// A tool required by an integration test (sshd, PostgreSQL, ...) is not installed. Test code turns this into an
/// inconclusive result locally, and into a hard failure when <see cref="ToolLocator.RequireIntegration"/> is set (CI),
/// so a missing prerequisite can never be mistaken for a passing test.
/// </summary>
public sealed class IntegrationPrerequisiteMissingException(string message) : Exception(message)
{
}
