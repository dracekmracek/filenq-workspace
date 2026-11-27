// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

[TestClass]
public sealed class TileLayoutSplitCloseTests
{
	private static void AssertRefused(TileLayout before, LayoutEdit edit, LayoutRefusal expected)
	{
		Assert.IsFalse(edit.Succeeded);
		Assert.AreEqual(expected, edit.Refusal);
		Assert.IsFalse(edit.Changed);
		Assert.IsNull(edit.Tile);
		Assert.AreSame(before, edit.Layout, "A refused edit hands back the layout that it was given.");
	}

	[TestMethod]
	public void Splitting_a_tile_in_columns_puts_the_new_tile_on_the_right_in_half_the_space_and_gives_it_the_focus()
	{
		TileLayout one = TilePresets.OneTile(L.Files());

		LayoutEdit edit = one.Split(L.T(1), SplitDirection.Columns, L.Terminal());

		Assert.IsTrue(edit.Succeeded);
		Assert.IsTrue(edit.Changed);
		Assert.AreEqual(LayoutRefusal.None, edit.Refusal);
		Assert.AreEqual("C#3:500(1 2)", L.ShapeWithSplitIds(edit.Layout));
		Assert.AreEqual(L.T(2), edit.Tile);
		Assert.AreEqual(L.T(2), edit.Layout.Focused);
		Assert.AreEqual(4, edit.Layout.NextId);
		Assert.AreEqual(L.Terminal(), edit.Layout.Find(L.T(2))!.Content);
		Assert.AreEqual(L.Files(), edit.Layout.Find(L.T(1))!.Content, "The tile that was divided keeps what it showed.");
		L.AssertValid(edit.Layout);
	}

	[TestMethod]
	public void Splitting_in_rows_puts_the_new_tile_below()
	{
		LayoutEdit edit = TilePresets.OneTile(L.Files()).Split(L.T(1), SplitDirection.Rows, L.Terminal());

		Assert.AreEqual("R#3:500(1 2)", L.ShapeWithSplitIds(edit.Layout));
		L.AssertValid(edit.Layout);
	}

	[TestMethod]
	[DataRow(SplitDirection.Columns, "C#3:500(2 1)")]
	[DataRow(SplitDirection.Rows, "R#3:500(2 1)")]
	public void A_new_tile_can_be_put_first_instead_of_last(SplitDirection direction, string expected)
	{
		LayoutEdit edit = TilePresets.OneTile(L.Files()).Split(L.T(1), direction, L.Terminal(), newTileFirst: true);

		Assert.AreEqual(expected, L.ShapeWithSplitIds(edit.Layout));
		Assert.AreEqual(L.T(2), edit.Layout.Focused);
		L.AssertValid(edit.Layout);
	}

	[TestMethod]
	public void Splitting_a_tile_inside_a_layout_changes_nothing_else()
	{
		TileLayout squares = L.Squares();

		LayoutEdit edit = squares.Split(L.T(4), SplitDirection.Rows, L.Files("/srv"));

		Assert.AreEqual("R#7:500(C#5:500(1 2) C#6:500(3 R#9:500(4 8)))", L.ShapeWithSplitIds(edit.Layout));
		Assert.AreEqual(10, edit.Layout.NextId);
		Assert.AreEqual(L.T(8), edit.Layout.Focused);
		Assert.AreEqual(L.Files("/srv"), edit.Layout.Find(L.T(8))!.Content);
		Assert.AreEqual(L.Sql(HostBinding.Linked), edit.Layout.Find(L.T(4))!.Content);
		L.AssertValid(edit.Layout);
	}

	[TestMethod]
	public void A_split_keeps_the_shares_of_the_other_splits()
	{
		TileLayout layout = L.Parse("C300(1 R700(2 3))");

		LayoutEdit edit = layout.Split(L.T(1), SplitDirection.Rows, TileContent.Empty);

		Assert.AreEqual("C300(R500(1 6) R700(2 3))", L.Shape(edit.Layout));
	}

	[TestMethod]
	public void A_split_never_changes_the_layout_that_it_was_given()
	{
		TileLayout before = L.Squares();
		TileLayout copy = before with { };

		_ = before.Split(L.T(2), SplitDirection.Columns, L.Terminal());
		_ = before.Split(L.T(2), SplitDirection.Columns, L.Terminal(), newTileFirst: true);

		Assert.AreEqual(copy, before);
		Assert.AreEqual(4, before.TileCount);
	}

	[TestMethod]
	public void A_split_ends_the_zoom()
	{
		TileLayout zoomed = L.Squares().Zoom(L.T(3)).Layout;

		LayoutEdit edit = zoomed.Split(L.T(3), SplitDirection.Columns, L.Terminal());

		Assert.IsNull(edit.Layout.Zoomed);
		Assert.AreEqual(L.T(8), edit.Layout.Focused, "The new tile takes the next number, which the squares leave at 8.");
		L.AssertValid(edit.Layout);
	}

	[TestMethod]
	public void Splitting_a_tile_that_is_not_there_is_refused()
	{
		TileLayout layout = L.Squares();

		AssertRefused(layout, layout.Split(L.T(9), SplitDirection.Columns, L.Files()), LayoutRefusal.UnknownTile);
		AssertRefused(layout, layout.Split(L.T(7), SplitDirection.Columns, L.Files()), LayoutRefusal.UnknownTile);
		AssertRefused(layout, layout.Split(L.T(0), SplitDirection.Columns, L.Files()), LayoutRefusal.UnknownTile);
	}

	[TestMethod]
	public void A_content_that_a_layout_cannot_hold_is_refused_by_a_split()
	{
		TileLayout layout = L.Squares();

		AssertRefused(layout, layout.Split(L.T(1), SplitDirection.Columns, TileContent.Of(TileKind.Hosts, HostBinding.Linked)), LayoutRefusal.InvalidContent);
		AssertRefused(layout, layout.Split(L.T(1), SplitDirection.Columns, L.Files(string.Empty)), LayoutRefusal.InvalidContent);
		AssertRefused(layout, layout.Split(L.T(1), SplitDirection.Columns, L.Files("sftp://deploy:hunter2@host/srv")), LayoutRefusal.InvalidContent);
	}

	[TestMethod]
	public void A_layout_of_the_most_tiles_cannot_be_split_again()
	{
		TileLayout full = TilePresets.Grid(4, 4, []);

		AssertRefused(full, full.Split(L.T(1), SplitDirection.Columns, L.Files()), LayoutRefusal.TileLimit);
		Assert.AreEqual(TileLimits.MaxTiles, full.TileCount);
	}

	[TestMethod]
	public void A_layout_of_one_tile_less_than_the_most_can_be_split_once()
	{
		TileLayout almost = TilePresets.Grid(4, 4, []).Close(L.T(16)).Layout;

		LayoutEdit edit = almost.Split(L.T(1), SplitDirection.Columns, L.Files());

		Assert.IsTrue(edit.Succeeded);
		Assert.AreEqual(TileLimits.MaxTiles, edit.Layout.TileCount);
		L.AssertValid(edit.Layout);
	}

	[TestMethod]
	public void A_tile_cannot_be_put_deeper_than_the_limit_but_can_be_put_at_it()
	{
		TileLayout chain = L.Chain(9, SplitDirection.Columns);

		Assert.AreEqual(TileLimits.MaxDepth, chain.Depth);
		AssertRefused(chain, chain.Split(L.T(8), SplitDirection.Rows, L.Files()), LayoutRefusal.DepthLimit);
		AssertRefused(chain, chain.Split(L.T(9), SplitDirection.Columns, L.Files()), LayoutRefusal.DepthLimit);

		LayoutEdit atTheLimit = chain.Split(L.T(7), SplitDirection.Rows, L.Files());

		Assert.IsTrue(atTheLimit.Succeeded);
		Assert.AreEqual(TileLimits.MaxDepth, atTheLimit.Layout.Depth);
		L.AssertValid(atTheLimit.Layout);
	}

	[TestMethod]
	public void A_split_is_given_a_content_and_a_direction_that_exist()
	{
		TileLayout layout = L.Squares();

		Assert.ThrowsExactly<ArgumentNullException>(() => layout.Split(L.T(1), SplitDirection.Columns, null!));
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => layout.Split(L.T(1), (SplitDirection)2, L.Files()));
	}

	[TestMethod]
	[DataRow("C500(1 2)", 1, 1, "2", 2)]
	[DataRow("C500(1 2)", 2, 1, "2", 2)]
	[DataRow("C500(1 2)", 1, 2, "1", 1)]
	[DataRow("C500(1 2)", 2, 2, "1", 1)]
	[DataRow("R500(C500(1 2) C500(3 4))", 4, 4, "R500(C500(1 2) 3)", 3)]
	[DataRow("R500(C500(1 2) C500(3 4))", 2, 2, "R500(1 C500(3 4))", 1)]
	[DataRow("R500(C500(1 2) C500(3 4))", 1, 1, "R500(2 C500(3 4))", 2)]
	[DataRow("R500(C500(1 2) C500(3 4))", 3, 3, "R500(C500(1 2) 4)", 4)]
	[DataRow("R500(C500(1 2) C500(3 4))", 1, 4, "R500(C500(1 2) 3)", 1)]
	[DataRow("R500(C500(1 2) C500(3 4))", 4, 1, "R500(2 C500(3 4))", 4)]
	[DataRow("C500(1 R500(2 3))", 1, 1, "R500(2 3)", 2)]
	[DataRow("C500(R500(1 2) 3)", 3, 3, "R500(1 2)", 1)]
	[DataRow("C500(C500(1 2) 3)", 3, 3, "C500(1 2)", 2)]
	[DataRow("C500(1 C500(2 3))", 1, 1, "C500(2 3)", 2)]
	[DataRow("R500(1 R500(2 3))", 2, 2, "R500(1 3)", 3)]
	[DataRow("R500(1 R500(2 3))", 3, 3, "R500(1 2)", 2)]
	[DataRow("C300(1 C700(2 3))", 3, 3, "C300(1 2)", 2)]
	[DataRow("C300(1 C700(2 3))", 1, 1, "C700(2 3)", 2)]
	public void Closing_a_tile_gives_its_space_to_the_other_side_and_the_focus_to_the_tile_next_to_it(string shape, int focused, int close, string expectedShape, int expectedFocus)
	{
		TileLayout layout = L.Parse(shape, focused);

		LayoutEdit edit = layout.Close(L.T(close));

		Assert.IsTrue(edit.Succeeded);
		Assert.IsTrue(edit.Changed);
		Assert.AreEqual(expectedShape, L.Shape(edit.Layout));
		Assert.AreEqual(L.T(expectedFocus), edit.Layout.Focused);
		Assert.AreEqual(L.T(expectedFocus), edit.Tile);
		Assert.AreEqual(layout.NextId, edit.Layout.NextId, "A closed tile's number is not given again.");
		Assert.IsFalse(edit.Layout.Contains(L.T(close)));
		L.AssertValid(edit.Layout);
	}

	[TestMethod]
	public void Closing_the_only_tile_is_refused()
	{
		TileLayout one = TilePresets.OneTile(L.Files());

		AssertRefused(one, one.Close(L.T(1)), LayoutRefusal.OnlyOneTile);
	}

	[TestMethod]
	public void Closing_a_tile_that_is_not_there_is_refused()
	{
		TileLayout layout = L.Squares();

		AssertRefused(layout, layout.Close(L.T(9)), LayoutRefusal.UnknownTile);
		AssertRefused(layout, layout.Close(L.T(5)), LayoutRefusal.UnknownTile);
	}

	[TestMethod]
	public void Closing_a_tile_that_is_not_there_is_refused_as_unknown_even_in_a_layout_of_one_tile()
	{
		TileLayout one = TilePresets.OneTile(L.Files());

		AssertRefused(one, one.Close(L.T(5)), LayoutRefusal.UnknownTile);
	}

	[TestMethod]
	public void Closing_the_last_tile_of_two_leaves_a_layout_of_one_that_is_valid()
	{
		LayoutEdit edit = L.Parse("C500(1 2)").Close(L.T(2));

		Assert.IsInstanceOfType<TileNode>(edit.Layout.Root);
		Assert.AreEqual(1, edit.Layout.TileCount);
		L.AssertValid(edit.Layout);
	}

	[TestMethod]
	public void Closing_a_tile_ends_the_zoom_even_when_another_tile_was_zoomed()
	{
		TileLayout zoomed = L.Squares().Zoom(L.T(2)).Layout;

		LayoutEdit closeOther = zoomed.Close(L.T(4));
		LayoutEdit closeZoomed = zoomed.Close(L.T(2));

		Assert.IsNull(closeOther.Layout.Zoomed);
		Assert.AreEqual(L.T(2), closeOther.Layout.Focused);
		Assert.IsNull(closeZoomed.Layout.Zoomed);
		Assert.AreEqual(L.T(1), closeZoomed.Layout.Focused);
		L.AssertValid(closeOther.Layout);
		L.AssertValid(closeZoomed.Layout);
	}

	[TestMethod]
	public void A_close_never_changes_the_layout_that_it_was_given()
	{
		TileLayout before = L.Squares();
		TileLayout copy = before with { };

		_ = before.Close(L.T(2));

		Assert.AreEqual(copy, before);
	}

	[TestMethod]
	public void Tiles_can_be_closed_one_by_one_until_one_is_left_and_each_step_is_a_valid_layout()
	{
		TileLayout layout = TilePresets.Grid(4, 4, []);

		for (int number = 16; number >= 2; number--)
		{
			LayoutEdit edit = layout.Close(L.T(number));

			Assert.IsTrue(edit.Succeeded, number.ToString(System.Globalization.CultureInfo.InvariantCulture));
			layout = edit.Layout;
			L.AssertValid(layout, "after closing " + number);
			Assert.AreEqual(number - 1, layout.TileCount);
		}

		Assert.AreEqual("1", L.Shape(layout));
	}
}
