// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

[TestClass]
public sealed class TileLayoutMoveTests
{
	[TestMethod]
	public void Swapping_two_tiles_puts_each_in_the_place_of_the_other_and_keeps_what_belongs_to_it()
	{
		TileLayout layout = L.Parse("C500(1 2)", content: n => n == 1 ? L.Files("/a") : L.Terminal(HostBinding.Linked));

		LayoutEdit edit = layout.Swap(L.T(1), L.T(2));

		Assert.IsTrue(edit.Succeeded);
		Assert.IsTrue(edit.Changed);
		Assert.AreEqual("C500(2 1)", L.Shape(edit.Layout));
		Assert.AreEqual(L.T(1), edit.Tile);
		Assert.AreEqual(L.Files("/a"), edit.Layout.Find(L.T(1))!.Content);
		Assert.AreEqual(L.Terminal(HostBinding.Linked), edit.Layout.Find(L.T(2))!.Content);
		Assert.AreEqual(layout.Focused, edit.Layout.Focused, "The focus stays with the tile that had it.");
		Assert.AreEqual(layout.NextId, edit.Layout.NextId);
		L.AssertValid(edit.Layout);
	}

	[TestMethod]
	public void Swapping_tiles_of_different_rows_leaves_the_splits_as_they_were()
	{
		LayoutEdit edit = L.Parse("R300(C400(1 2) C600(3 4))").Swap(L.T(1), L.T(4));

		Assert.AreEqual("R300(C400(4 2) C600(3 1))", L.Shape(edit.Layout));
		L.AssertValid(edit.Layout);
	}

	[TestMethod]
	public void Swapping_twice_gives_the_layout_back()
	{
		TileLayout layout = L.Squares();

		TileLayout twice = layout.Swap(L.T(1), L.T(4)).Layout.Swap(L.T(1), L.T(4)).Layout;

		Assert.AreEqual(layout, twice);
	}

	[TestMethod]
	public void Swapping_ends_the_zoom_and_leaves_the_focus_where_it_was()
	{
		TileLayout zoomed = L.Squares().Zoom(L.T(2)).Layout;

		LayoutEdit edit = zoomed.Swap(L.T(2), L.T(3));

		Assert.IsNull(edit.Layout.Zoomed);
		Assert.AreEqual(L.T(2), edit.Layout.Focused);
		L.AssertValid(edit.Layout);
	}

	[TestMethod]
	public void Swapping_a_tile_with_itself_or_with_one_that_is_not_there_is_refused()
	{
		TileLayout layout = L.Squares();

		LayoutEdit same = layout.Swap(L.T(2), L.T(2));
		LayoutEdit unknownSecond = layout.Swap(L.T(2), L.T(9));
		LayoutEdit unknownFirst = layout.Swap(L.T(9), L.T(2));
		LayoutEdit neither = layout.Swap(L.T(9), L.T(9));

		Assert.AreEqual(LayoutRefusal.SameTile, same.Refusal);
		Assert.AreEqual(LayoutRefusal.UnknownTile, unknownSecond.Refusal);
		Assert.AreEqual(LayoutRefusal.UnknownTile, unknownFirst.Refusal);
		Assert.AreEqual(LayoutRefusal.UnknownTile, neither.Refusal);

		foreach (LayoutEdit edit in new[] { same, unknownFirst, unknownSecond, neither })
		{
			Assert.IsFalse(edit.Succeeded);
			Assert.IsFalse(edit.Changed);
			Assert.AreSame(layout, edit.Layout);
			Assert.IsNull(edit.Tile);
		}
	}

	[TestMethod]
	public void Dropping_on_the_middle_of_a_tile_swaps_the_two()
	{
		TileLayout layout = L.Squares();

		Assert.AreEqual(layout.Swap(L.T(1), L.T(4)), layout.Drop(L.T(1), L.T(4), DropZone.Center));
		Assert.AreEqual(LayoutRefusal.SameTile, layout.Drop(L.T(1), L.T(1), DropZone.Center).Refusal);
	}

	[TestMethod]
	[DataRow(DropZone.Left, "C#4:500(1 2)")]
	[DataRow(DropZone.Right, "C#4:500(2 1)")]
	[DataRow(DropZone.Top, "R#4:500(1 2)")]
	[DataRow(DropZone.Bottom, "R#4:500(2 1)")]
	public void Dropping_on_an_edge_puts_the_tile_beside_the_target_on_that_edge(DropZone zone, string expected)
	{
		TileLayout layout = L.Parse("C500(1 2)");

		LayoutEdit edit = layout.Drop(L.T(1), L.T(2), zone);

		Assert.IsTrue(edit.Succeeded);
		Assert.AreEqual(expected, L.ShapeWithSplitIds(edit.Layout));
		Assert.AreEqual(L.T(1), edit.Tile);
		Assert.AreEqual(L.T(1), edit.Layout.Focused, "The tile that was dropped takes the focus.");
		Assert.AreEqual(5, edit.Layout.NextId);
		L.AssertValid(edit.Layout);
	}

	[TestMethod]
	public void A_tile_that_is_dropped_leaves_its_place_to_its_neighbour_and_takes_half_of_the_target()
	{
		TileLayout layout = L.Squares();

		LayoutEdit edit = layout.Drop(L.T(4), L.T(1), DropZone.Top);

		Assert.AreEqual("R#7:500(C#5:500(R#8:500(4 1) 2) 3)", L.ShapeWithSplitIds(edit.Layout));
		Assert.AreEqual(9, edit.Layout.NextId);
		Assert.AreEqual(4, edit.Layout.TileCount);
		Assert.AreEqual(L.Sql(HostBinding.Linked), edit.Layout.Find(L.T(4))!.Content, "The tile keeps its content.");
		L.AssertValid(edit.Layout);
	}

	[TestMethod]
	public void A_drop_keeps_the_shares_of_the_splits_that_stay()
	{
		LayoutEdit edit = L.Parse("C300(1 C700(2 3))").Drop(L.T(3), L.T(1), DropZone.Right);

		Assert.AreEqual("C300(C500(1 3) 2)", L.Shape(edit.Layout));
	}

	[TestMethod]
	public void A_tile_dropped_out_of_a_nested_split_leaves_the_other_part_of_that_split_in_its_place()
	{
		LayoutEdit edit = L.Parse("C500(1 R500(2 3))").Drop(L.T(2), L.T(1), DropZone.Left);

		Assert.AreEqual("C#4:500(C#6:500(2 1) 3)", L.ShapeWithSplitIds(edit.Layout));
		L.AssertValid(edit.Layout);
	}

	[TestMethod]
	public void A_drop_ends_the_zoom()
	{
		TileLayout zoomed = L.Squares().Zoom(L.T(1)).Layout;

		LayoutEdit edit = zoomed.Drop(L.T(1), L.T(4), DropZone.Left);

		Assert.IsNull(edit.Layout.Zoomed);
		L.AssertValid(edit.Layout);
	}

	[TestMethod]
	public void A_tile_cannot_be_dropped_on_itself_on_an_edge_or_on_a_tile_that_is_not_there()
	{
		TileLayout layout = L.Squares();

		LayoutEdit onItself = layout.Drop(L.T(2), L.T(2), DropZone.Left);
		LayoutEdit onNothing = layout.Drop(L.T(2), L.T(9), DropZone.Left);
		LayoutEdit nothing = layout.Drop(L.T(9), L.T(2), DropZone.Left);

		Assert.AreEqual(LayoutRefusal.SameTile, onItself.Refusal);
		Assert.AreEqual(LayoutRefusal.UnknownTile, onNothing.Refusal);
		Assert.AreEqual(LayoutRefusal.UnknownTile, nothing.Refusal);

		foreach (LayoutEdit edit in new[] { onItself, onNothing, nothing })
		{
			Assert.AreSame(layout, edit.Layout);
			Assert.IsFalse(edit.Changed);
		}
	}

	[TestMethod]
	public void A_zone_that_does_not_exist_is_a_fault_of_the_caller()
		=> Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => L.Squares().Drop(L.T(1), L.T(2), (DropZone)9));

	[TestMethod]
	public void A_drop_that_would_put_a_tile_too_deep_is_refused_and_one_that_would_not_is_not()
	{
		// The tile 10 is at the limit of depth (8) and stays there when 1 leaves its place, so a tile put beside it would be one split too deep.
		TileLayout layout = L.Parse("C500(R500(1 2) C500(3 C500(4 C500(5 C500(6 C500(7 C500(8 C500(9 10))))))))");

		L.AssertValid(layout);
		Assert.AreEqual(TileLimits.MaxDepth, layout.Depth);

		LayoutEdit tooDeep = layout.Drop(L.T(1), L.T(10), DropZone.Right);
		LayoutEdit alsoTooDeep = layout.Drop(L.T(1), L.T(9), DropZone.Top);
		LayoutEdit fine = layout.Drop(L.T(1), L.T(3), DropZone.Right);

		Assert.AreEqual(LayoutRefusal.DepthLimit, tooDeep.Refusal);
		Assert.AreSame(layout, tooDeep.Layout);
		Assert.AreEqual(LayoutRefusal.DepthLimit, alsoTooDeep.Refusal);
		Assert.IsTrue(fine.Succeeded);
		L.AssertValid(fine.Layout);
	}

	[TestMethod]
	public void A_drop_never_changes_the_layout_that_it_was_given()
	{
		TileLayout before = L.Squares();
		TileLayout copy = before with { };

		_ = before.Drop(L.T(1), L.T(4), DropZone.Left);
		_ = before.Drop(L.T(1), L.T(4), DropZone.Center);

		Assert.AreEqual(copy, before);
	}

	[TestMethod]
	public void A_tile_can_be_dropped_on_every_edge_of_every_other_tile_and_the_result_is_always_valid()
	{
		TileLayout squares = L.Squares();

		foreach (TileNode moving in squares.Tiles)
		{
			foreach (TileNode target in squares.Tiles)
			{
				foreach (DropZone zone in Enum.GetValues<DropZone>())
				{
					LayoutEdit edit = squares.Drop(moving.Id, target.Id, zone);

					if (moving.Id == target.Id)
					{
						Assert.IsFalse(edit.Succeeded);
						continue;
					}

					Assert.IsTrue(edit.Succeeded, $"{moving.Id} on {target.Id} {zone}");
					Assert.AreEqual(4, edit.Layout.TileCount);
					CollectionAssert.AreEquivalent(
						squares.Tiles.Select(t => t.Content).ToArray(),
						edit.Layout.Tiles.Select(t => t.Content).ToArray(),
						"No tile is lost or made.");
					L.AssertValid(edit.Layout, $"{moving.Id} on {target.Id} {zone}");
				}
			}
		}
	}
}
