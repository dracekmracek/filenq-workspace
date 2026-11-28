// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Globalization;
using FilenQ.Workspace.Storage;
using FilenQ.Workspace.Tiles;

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

	[TestMethod]
	public void The_most_workspaces_with_the_largest_layouts_that_the_limits_of_a_layout_allow_fit_in_the_file_that_the_store_may_write()
	{
		// The largest place is as long as a place may be, in as many tiles as a layout may have. The character is one that the writer spells with six bytes, which is the most that it needs for one.
		foreach (char worst in new[] { '<', '\u010D' })
		{
			TileContent[] contents = [.. Enumerable.Range(0, TileLimits.MaxTiles).Select(_ => TileContent.Of(TileKind.Files, HostBinding.None, new string(worst, TileLimits.MaxLocationLength)))];
			TileLayout largest = TilePresets.Grid(4, 4, contents);
			ImmutableArray<WorkspaceDocument> workspaces = [.. Enumerable.Range(1, WorkspaceLimits.MaxWorkspaces).Select(number => new WorkspaceDocument(H.G(number), new string(worst, WorkspaceLimits.MaxNameLength), largest))];

			string layoutText = TileLayoutJson.Write(largest);
			byte[] file = WorkspaceFile.Serialize(1, workspaces);
			string what = string.Create(CultureInfo.InvariantCulture, $"character U+{(int)worst:X4}: a layout of {layoutText.Length} characters, a file of {file.Length} bytes");

			Assert.IsEmpty(TileLayoutValidator.Validate(largest), what);
			Assert.IsLessThan(TileLimits.MaxJsonLength, layoutText.Length, what);
			Assert.IsLessThan(WorkspaceLimits.MaxFileBytes, file.Length, what);
			Assert.IsGreaterThan(WorkspaceLimits.MaxWorkspaces * TileLimits.MaxTiles * TileLimits.MaxLocationLength * 5, file.Length, "The test means to measure the worst case: " + what);
			Assert.AreEqual(WorkspaceStoreStatus.Ok, WorkspaceFile.Parse(file).Status, what);
		}
	}
}
