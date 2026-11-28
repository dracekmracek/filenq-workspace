// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Workspace.Storage;

namespace FilenQ.Workspace.Tests;

[TestClass]
public sealed class WorkspaceLimitsTests
{
	[TestMethod]
	public void The_limits_are_the_numbers_that_the_documents_state_because_a_saved_file_must_fit_the_next_build_too()
	{
		// Compared as one list, so that the test also compiles against a build whose limits are other numbers, and fails there.
		int[] actual = [WorkspaceLimits.MaxWorkspaces, WorkspaceLimits.MaxNameLength, WorkspaceLimits.MaxFileBytes];

		int[] expected = [32, 64, 16_777_216];

		CollectionAssert.AreEqual(expected, actual, "Workspaces, characters of a name, bytes of the file: " + string.Join(", ", actual));
	}
}
