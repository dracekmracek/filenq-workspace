// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

[TestClass]
public sealed class TilePresetsTests
{
	[TestMethod]
	public void One_tile_is_a_tile_with_the_first_identity_and_the_focus()
	{
		TileLayout layout = TilePresets.OneTile(L.Terminal());

		Assert.IsInstanceOfType<TileNode>(layout.Root);
		Assert.AreEqual("1", L.Shape(layout));
		Assert.AreEqual(new TileId(1), layout.Focused);
		Assert.IsNull(layout.Zoomed);
		Assert.AreEqual(2, layout.NextId);
		Assert.AreEqual(L.Terminal(), layout.Find(new TileId(1))!.Content);
		L.AssertValid(layout);
	}

	[TestMethod]
	public void Two_columns_are_two_tiles_side_by_side_in_half_each()
	{
		TileLayout layout = TilePresets.TwoColumns(L.Files(), L.Terminal());

		Assert.AreEqual("C#3:500(1 2)", L.ShapeWithSplitIds(layout));
		Assert.AreEqual(4, layout.NextId);
		Assert.AreEqual(new TileId(1), layout.Focused);
		Assert.AreEqual(TileKind.Files, layout.Find(new TileId(1))!.Content.Kind);
		Assert.AreEqual(TileKind.Terminal, layout.Find(new TileId(2))!.Content.Kind);
		L.AssertValid(layout);
	}

	[TestMethod]
	public void Two_rows_are_two_tiles_one_above_the_other()
	{
		TileLayout layout = TilePresets.TwoRows(L.Files(), L.Terminal());

		Assert.AreEqual("R#3:500(1 2)", L.ShapeWithSplitIds(layout));
		Assert.AreEqual(TileKind.Files, layout.Find(new TileId(1))!.Content.Kind);
		Assert.AreEqual(TileKind.Terminal, layout.Find(new TileId(2))!.Content.Kind);
		L.AssertValid(layout);
	}

	[TestMethod]
	public void Four_squares_are_two_rows_of_two_with_the_tiles_in_reading_order()
	{
		TileLayout layout = TilePresets.FourSquares(L.Files(), L.Hosts(), L.Terminal(), L.Sql());

		Assert.AreEqual("R#7:500(C#5:500(1 2) C#6:500(3 4))", L.ShapeWithSplitIds(layout));
		Assert.AreEqual(8, layout.NextId);
		Assert.AreEqual(new TileId(1), layout.Focused);
		CollectionAssert.AreEqual(
			new[] { TileKind.Files, TileKind.Hosts, TileKind.Terminal, TileKind.Sql },
			layout.Tiles.Select(tile => tile.Content.Kind).ToArray());
		CollectionAssert.AreEqual(new[] { 1, 2, 3, 4 }, layout.Tiles.Select(tile => tile.Id.Value).ToArray());
		L.AssertValid(layout);
	}

	[TestMethod]
	[DataRow(1, 3, "C#4:333(1 C#5:500(2 3))")]
	[DataRow(1, 4, "C#5:250(1 C#6:333(2 C#7:500(3 4)))")]
	[DataRow(3, 1, "R#4:333(1 R#5:500(2 3))")]
	[DataRow(2, 3, "R#11:500(C#7:333(1 C#8:500(2 3)) C#9:333(4 C#10:500(5 6)))")]
	[DataRow(3, 2, "R#10:333(C#7:500(1 2) R#11:500(C#8:500(3 4) C#9:500(5 6)))")]
	public void A_grid_gives_every_column_the_same_width_and_every_row_the_same_height(int rows, int columns, string expected)
	{
		TileLayout layout = TilePresets.Grid(rows, columns, []);

		Assert.AreEqual(expected, L.ShapeWithSplitIds(layout));
		Assert.AreEqual(rows * columns, layout.TileCount);
		L.AssertValid(layout);
	}

	[TestMethod]
	public void A_grid_that_is_given_fewer_contents_than_tiles_leaves_the_rest_empty()
	{
		TileLayout layout = TilePresets.Grid(2, 2, [L.Files(), L.Terminal(HostBinding.Linked)]);

		CollectionAssert.AreEqual(
			new[] { TileKind.Files, TileKind.Terminal, TileKind.Empty, TileKind.Empty },
			layout.Tiles.Select(tile => tile.Content.Kind).ToArray());
		Assert.AreEqual(HostBinding.Linked, layout.Find(new TileId(2))!.Content.Host);
		L.AssertValid(layout);
	}

	[TestMethod]
	public void A_grid_of_the_most_tiles_and_a_chain_of_the_most_depth_are_valid()
	{
		TileLayout sixteen = TilePresets.Grid(4, 4, []);
		TileLayout chain = TilePresets.Grid(1, 9, []);

		Assert.AreEqual(TileLimits.MaxTiles, sixteen.TileCount);
		Assert.AreEqual(6, sixteen.Depth);
		Assert.AreEqual(9, chain.TileCount);
		Assert.AreEqual(TileLimits.MaxDepth, chain.Depth);
		L.AssertValid(sixteen);
		L.AssertValid(chain);
	}

	[TestMethod]
	[DataRow(0, 1)]
	[DataRow(1, 0)]
	[DataRow(-1, 2)]
	[DataRow(5, 4)]
	[DataRow(17, 1)]
	[DataRow(1, 10)]
	[DataRow(10, 1)]
	[DataRow(100000, 100000)]
	public void A_grid_that_has_no_row_or_no_column_or_too_many_tiles_or_too_much_depth_is_refused(int rows, int columns)
		=> Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => TilePresets.Grid(rows, columns, []));

	[TestMethod]
	public void A_grid_is_refused_for_its_size_when_it_has_too_many_tiles_even_if_it_is_also_too_deep_and_for_its_depth_otherwise()
	{
		ArgumentOutOfRangeException inARow = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => TilePresets.Grid(1, 17, []));
		ArgumentOutOfRangeException inAColumn = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => TilePresets.Grid(17, 1, []));
		ArgumentOutOfRangeException shallowButLarge = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => TilePresets.Grid(5, 4, []));
		ArgumentOutOfRangeException deepButSmall = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => TilePresets.Grid(1, 10, []));

		StringAssert.Contains(inARow.Message, "more than 16 tiles");
		StringAssert.Contains(inAColumn.Message, "more than 16 tiles");
		StringAssert.Contains(shallowButLarge.Message, "more than 16 tiles");
		StringAssert.Contains(deepButSmall.Message, "deeper than 8 splits");
	}

	[TestMethod]
	public void More_contents_than_tiles_are_refused()
		=> Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => TilePresets.Grid(1, 2, [L.Files(), L.Files(), L.Files()]));

	[TestMethod]
	public void A_content_that_a_layout_cannot_hold_is_refused()
	{
		ArgumentException error = Assert.ThrowsExactly<ArgumentException>(() => TilePresets.TwoColumns(L.Files(), TileContent.Of(TileKind.Hosts, HostBinding.Linked)));

		StringAssert.Contains(error.Message, "does not work on a host");
	}

	[TestMethod]
	public void A_missing_content_is_refused()
	{
		Assert.ThrowsExactly<ArgumentException>(() => TilePresets.Grid(1, 2, [L.Files(), null!]));
		Assert.ThrowsExactly<ArgumentNullException>(() => TilePresets.Grid(1, 1, null!));
	}

	[TestMethod]
	public void A_preset_is_a_value_that_a_second_call_makes_again_equal_to_the_first()
		=> Assert.AreEqual(L.Squares(), L.Squares());
}
