// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

[TestClass]
public sealed class TileLimitsTests
{
	[TestMethod]
	public void The_limits_are_the_numbers_that_the_documents_state_because_a_saved_layout_must_fit_the_next_build_too()
	{
		// Compared as one list, so that the test also compiles against a build whose limits are other numbers, and fails there.
		int[] actual =
		[
			TileLimits.MaxTiles,
			TileLimits.MaxDepth,
			TileLimits.ShareScale,
			TileLimits.MinShare,
			TileLimits.MaxShare,
			TileLimits.DefaultShare,
			TileLimits.MaxLocationLength,
			TileLimits.MaxJsonLength,
		];

		int[] expected = [16, 8, 1000, 50, 950, 500, 4096, 1_048_576];

		CollectionAssert.AreEqual(expected, actual, "Tiles, depth, share scale, least share, largest share, usual share, place, text: " + string.Join(", ", actual));
	}

	[TestMethod]
	public void A_place_of_4096_characters_is_held_and_one_of_4097_is_not()
	{
		Assert.IsNull(L.Files(new string('a', 4096)).FindProblem());
		StringAssert.Contains(L.Files(new string('a', 4097)).FindProblem(), "longer than 4096");
	}

	[TestMethod]
	public void A_text_of_a_mebibyte_is_read_and_one_character_more_is_refused_for_its_length()
	{
		string text = TileLayoutJson.Write(L.Squares());
		string atTheLimit = text + new string(' ', 1_048_576 - text.Length);
		string past = atTheLimit + " ";

		Assert.AreEqual(LayoutReadStatus.Ok, TileLayoutJson.Read(atTheLimit).Status);

		LayoutReadResult refused = TileLayoutJson.Read(past);

		Assert.AreEqual(LayoutReadStatus.Unreadable, refused.Status);
		StringAssert.Contains(refused.Problem, "longer than a layout can be");
	}
}
