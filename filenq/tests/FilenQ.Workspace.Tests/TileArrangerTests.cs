// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

[TestClass]
public sealed class TileArrangerTests
{
	private static TileRect BoundsOf(Arrangement arrangement, int tile)
		=> arrangement.Find(L.T(tile))!.Value.Bounds;

	[TestMethod]
	public void One_tile_fills_the_area_and_there_is_no_divider()
	{
		TileLayout one = TilePresets.OneTile(L.Files());

		Arrangement arrangement = TileArranger.Arrange(one, 800, 600);

		Assert.AreEqual(new TileRect(0, 0, 800, 600), arrangement.Bounds);
		Assert.AreEqual(new TilePlacement(L.T(1), new TileRect(0, 0, 800, 600), true), arrangement.Tiles.Single());
		Assert.IsTrue(arrangement.Dividers.IsEmpty);
		Assert.IsNull(arrangement.Zoomed);
		L.AssertCovers(arrangement, one);
	}

	[TestMethod]
	public void Two_columns_share_the_area_with_a_divider_between_them()
	{
		TileLayout layout = TilePresets.TwoColumns(L.Files(), L.Terminal());

		Arrangement arrangement = TileArranger.Arrange(layout, 806, 300);

		Assert.AreEqual(new TileRect(0, 0, 400, 300), BoundsOf(arrangement, 1));
		Assert.AreEqual(new TileRect(406, 0, 400, 300), BoundsOf(arrangement, 2));
		DividerPlacement divider = arrangement.Dividers.Single();
		Assert.AreEqual(L.S(3), divider.Id);
		Assert.AreEqual(SplitDirection.Columns, divider.Direction);
		Assert.AreEqual(new TileRect(400, 0, 6, 300), divider.Bounds);
		Assert.AreEqual(new TileRect(0, 0, 806, 300), divider.Area);
		Assert.AreEqual(500, divider.FirstShare);
		Assert.AreEqual(160, divider.MinFirst);
		Assert.AreEqual(640, divider.MaxFirst);
		L.AssertCovers(arrangement, layout);
	}

	[TestMethod]
	public void Two_rows_share_the_area_with_a_divider_between_them()
	{
		TileLayout layout = TilePresets.TwoRows(L.Files(), L.Terminal());

		Arrangement arrangement = TileArranger.Arrange(layout, 500, 406);

		Assert.AreEqual(new TileRect(0, 0, 500, 200), BoundsOf(arrangement, 1));
		Assert.AreEqual(new TileRect(0, 206, 500, 200), BoundsOf(arrangement, 2));
		DividerPlacement divider = arrangement.Dividers.Single();
		Assert.AreEqual(SplitDirection.Rows, divider.Direction);
		Assert.AreEqual(new TileRect(0, 200, 500, 6), divider.Bounds);
		Assert.AreEqual(100, divider.MinFirst);
		Assert.AreEqual(300, divider.MaxFirst);
		L.AssertCovers(arrangement, layout);
	}

	[TestMethod]
	public void Four_squares_are_four_equal_tiles_with_three_dividers_the_outer_one_first()
	{
		TileLayout squares = L.Squares();

		Arrangement arrangement = TileArranger.Arrange(squares, 806, 606);

		Assert.AreEqual(new TileRect(0, 0, 400, 300), BoundsOf(arrangement, 1));
		Assert.AreEqual(new TileRect(406, 0, 400, 300), BoundsOf(arrangement, 2));
		Assert.AreEqual(new TileRect(0, 306, 400, 300), BoundsOf(arrangement, 3));
		Assert.AreEqual(new TileRect(406, 306, 400, 300), BoundsOf(arrangement, 4));

		CollectionAssert.AreEqual(new[] { L.S(7), L.S(5), L.S(6) }, arrangement.Dividers.Select(d => d.Id).ToArray());
		Assert.AreEqual(new TileRect(0, 300, 806, 6), arrangement.Find(L.S(7))!.Bounds);
		Assert.AreEqual(new TileRect(400, 0, 6, 300), arrangement.Find(L.S(5))!.Bounds);
		Assert.AreEqual(new TileRect(400, 306, 6, 300), arrangement.Find(L.S(6))!.Bounds);
		L.AssertCovers(arrangement, squares);
	}

	[TestMethod]
	public void The_shares_are_kept_in_proportion_as_the_area_grows()
	{
		TileLayout layout = L.Parse("C250(1 2)");

		Arrangement small = TileArranger.Arrange(layout, 1006, 300);
		Arrangement large = TileArranger.Arrange(layout, 2006, 300);

		Assert.AreEqual(250, BoundsOf(small, 1).Width);
		Assert.AreEqual(750, BoundsOf(small, 2).Width);
		Assert.AreEqual(500, BoundsOf(large, 1).Width);
		Assert.AreEqual(1500, BoundsOf(large, 2).Width);
		L.AssertCovers(small, layout);
		L.AssertCovers(large, layout);
	}

	[TestMethod]
	public void A_share_is_rounded_to_the_nearest_pixel_and_a_half_pixel_is_rounded_up()
	{
		// 395 pixels to share: 333 thousandths are 131.535, so 132; a half is 197.5, so 198 and the other tile gets 197.
		TileLayout third = L.Parse("C333(1 2)");
		TileLayout half = L.Parse("C500(1 2)");
		ArrangeOptions options = new() { MinTileWidth = 10 };

		Arrangement a = TileArranger.Arrange(third, 401, 300, options);
		Arrangement b = TileArranger.Arrange(half, 401, 300, options);

		Assert.AreEqual(132, BoundsOf(a, 1).Width);
		Assert.AreEqual(263, BoundsOf(a, 2).Width);
		Assert.AreEqual(198, BoundsOf(b, 1).Width);
		Assert.AreEqual(197, BoundsOf(b, 2).Width);
	}

	[TestMethod]
	public void A_tile_is_not_made_smaller_than_the_least_size_while_there_is_room_for_it()
	{
		TileLayout narrowFirst = L.Parse("C50(1 2)");
		TileLayout narrowSecond = L.Parse("C950(1 2)");
		TileLayout lowFirst = L.Parse("R50(1 2)");
		TileLayout lowSecond = L.Parse("R950(1 2)");

		Arrangement a = TileArranger.Arrange(narrowFirst, 806, 300);
		Arrangement b = TileArranger.Arrange(narrowSecond, 806, 300);
		Arrangement c = TileArranger.Arrange(lowFirst, 300, 606);
		Arrangement d = TileArranger.Arrange(lowSecond, 300, 606);

		Assert.AreEqual(160, BoundsOf(a, 1).Width);
		Assert.AreEqual(640, BoundsOf(a, 2).Width);
		Assert.AreEqual(640, BoundsOf(b, 1).Width);
		Assert.AreEqual(160, BoundsOf(b, 2).Width);
		Assert.AreEqual(100, BoundsOf(c, 1).Height);
		Assert.AreEqual(500, BoundsOf(c, 2).Height);
		Assert.AreEqual(500, BoundsOf(d, 1).Height);
		Assert.AreEqual(100, BoundsOf(d, 2).Height);
	}

	[TestMethod]
	public void The_least_size_of_a_side_is_the_least_size_of_everything_in_it()
	{
		// The first side holds two columns, so it needs two tiles' width and a divider between them.
		TileLayout layout = L.Parse("C50(C500(1 2) 3)");

		Arrangement arrangement = TileArranger.Arrange(layout, 1006, 300);

		DividerPlacement root = arrangement.Find(L.S(4))!;
		Assert.AreEqual(160 + 6 + 160, root.MinFirst);
		Assert.AreEqual(1000 - 160, root.MaxFirst);
		Assert.AreEqual(326, BoundsOf(arrangement, 1).Width + 6 + BoundsOf(arrangement, 2).Width, "The first side is drawn no narrower than its least size.");
		L.AssertCovers(arrangement, layout);
	}

	[TestMethod]
	public void A_side_that_has_rows_needs_only_the_widest_least_size_across_them()
	{
		TileLayout layout = L.Parse("C50(R500(1 2) 3)");

		Arrangement arrangement = TileArranger.Arrange(layout, 806, 400);

		Assert.AreEqual(160, arrangement.Find(L.S(4))!.MinFirst);
		Assert.AreEqual(160, BoundsOf(arrangement, 1).Width);
		Assert.AreEqual(160, BoundsOf(arrangement, 2).Width);
	}

	[TestMethod]
	public void Where_there_is_no_room_for_the_least_sizes_each_side_gets_a_share_of_what_there_is()
	{
		TileLayout two = L.Parse("C500(1 2)");
		TileLayout three = L.Parse("C500(1 C500(2 3))");

		Arrangement a = TileArranger.Arrange(two, 300, 300);
		Arrangement b = TileArranger.Arrange(three, 400, 300);

		Assert.AreEqual(147, BoundsOf(a, 1).Width);
		Assert.AreEqual(147, BoundsOf(a, 2).Width);
		Assert.AreEqual(130, BoundsOf(b, 1).Width, "The first side asks for one tile's width, the second for two and a divider, so it gets the larger part.");
		Assert.AreEqual(129, BoundsOf(b, 2).Width);
		Assert.AreEqual(129, BoundsOf(b, 3).Width);
		L.AssertCovers(a, two);
		L.AssertCovers(b, three);

		DividerPlacement tight = a.Dividers.Single();
		Assert.AreEqual(0, tight.MinFirst);
		Assert.AreEqual(294, tight.MaxFirst);
	}

	[TestMethod]
	public void With_exactly_room_for_the_least_sizes_the_divider_cannot_move()
	{
		TileLayout layout = L.Parse("C500(1 2)");

		Arrangement arrangement = TileArranger.Arrange(layout, 326, 300);

		DividerPlacement divider = arrangement.Dividers.Single();
		Assert.AreEqual(160, divider.MinFirst);
		Assert.AreEqual(160, divider.MaxFirst);
		Assert.AreEqual(160, BoundsOf(arrangement, 1).Width);
		Assert.AreEqual(160, BoundsOf(arrangement, 2).Width);
	}

	[TestMethod]
	public void A_divider_is_never_wider_than_the_space_it_divides()
	{
		TileLayout layout = L.Parse("C500(1 2)");

		Arrangement narrow = TileArranger.Arrange(layout, 4, 50);
		Arrangement nothing = TileArranger.Arrange(layout, 0, 0);

		Assert.AreEqual(new TileRect(0, 0, 4, 50), narrow.Dividers.Single().Bounds);
		Assert.IsTrue(BoundsOf(narrow, 1).IsEmpty);
		Assert.IsTrue(BoundsOf(narrow, 2).IsEmpty);
		Assert.IsTrue(nothing.Dividers.Single().Bounds.IsEmpty);
		L.AssertCovers(narrow, layout);
		L.AssertCovers(nothing, layout);
	}

	[TestMethod]
	public void The_tiles_and_the_dividers_cover_every_area_exactly_whatever_the_size_and_the_layout()
	{
		int[] sizes = [0, 1, 2, 5, 6, 7, 50, 99, 100, 159, 160, 161, 320, 327, 500, 806, 1919, 4000, 100_000];
		TileLayout[] layouts =
		[
			TilePresets.OneTile(L.Files()),
			TilePresets.TwoColumns(L.Files(), L.Files()),
			TilePresets.TwoRows(L.Files(), L.Files()),
			L.Squares(),
			TilePresets.Grid(3, 3, []),
			TilePresets.Grid(4, 4, []),
			L.Chain(9, SplitDirection.Columns),
			L.Chain(9, SplitDirection.Rows),
			L.Parse("C300(R700(1 2) R200(3 C600(4 5)))"),
			L.Parse("C50(R950(1 2) R50(3 C950(4 5)))"),
			L.Parse($"C500({L.Balanced(1, 8, 'C')} {L.Balanced(9, 8, 'R')})"),
		];

		foreach (TileLayout layout in layouts)
		{
			foreach (int width in sizes)
			{
				foreach (int height in sizes)
				{
					Arrangement arrangement = TileArranger.Arrange(layout, width, height);

					L.AssertCovers(arrangement, layout);
				}
			}
		}
	}

	[TestMethod]
	public void The_tiles_cover_the_area_for_other_measures_too()
	{
		ArrangeOptions[] options =
		[
			new ArrangeOptions { DividerThickness = 0 },
			new ArrangeOptions { DividerThickness = 1, MinTileWidth = 0, MinTileHeight = 0 },
			new ArrangeOptions { DividerThickness = 12, MinTileWidth = 300, MinTileHeight = 200 },
			new ArrangeOptions { DividerThickness = 3, MinTileWidth = ArrangeOptions.MaxMeasure, MinTileHeight = ArrangeOptions.MaxMeasure },
			new ArrangeOptions { DividerThickness = ArrangeOptions.MaxMeasure },
		];

		foreach (ArrangeOptions option in options)
		{
			foreach (TileLayout layout in new[] { L.Squares(), TilePresets.Grid(4, 4, []), L.Chain(9, SplitDirection.Columns) })
			{
				foreach (int size in new[] { 0, 1, 10, 333, 1000, 4000 })
					L.AssertCovers(TileArranger.Arrange(layout, size, size + 7, option), layout);
			}
		}
	}

	[TestMethod]
	public void The_measures_change_the_divider_and_the_least_sizes()
	{
		TileLayout layout = L.Parse("C500(1 2)");
		ArrangeOptions options = new() { DividerThickness = 10, MinTileWidth = 50, MinTileHeight = 40 };

		Arrangement arrangement = TileArranger.Arrange(layout, 510, 200, options);

		Assert.AreEqual(new TileRect(0, 0, 250, 200), BoundsOf(arrangement, 1));
		Assert.AreEqual(new TileRect(260, 0, 250, 200), BoundsOf(arrangement, 2));
		Assert.AreEqual(new TileRect(250, 0, 10, 200), arrangement.Dividers.Single().Bounds);
		Assert.AreEqual(50, arrangement.Dividers.Single().MinFirst);
		Assert.AreEqual(450, arrangement.Dividers.Single().MaxFirst);

		Arrangement rows = TileArranger.Arrange(L.Parse("R500(1 2)"), 200, 510, options);
		Assert.AreEqual(40, rows.Dividers.Single().MinFirst);
		Assert.AreEqual(460, rows.Dividers.Single().MaxFirst);
	}

	[TestMethod]
	public void Without_a_divider_the_tiles_touch()
	{
		TileLayout layout = L.Parse("C500(1 2)");

		Arrangement arrangement = TileArranger.Arrange(layout, 800, 100, new ArrangeOptions { DividerThickness = 0 });

		Assert.AreEqual(new TileRect(0, 0, 400, 100), BoundsOf(arrangement, 1));
		Assert.AreEqual(new TileRect(400, 0, 400, 100), BoundsOf(arrangement, 2));
		Assert.IsTrue(arrangement.Dividers.Single().Bounds.IsEmpty);
	}

	[TestMethod]
	public void A_zoomed_tile_fills_the_area_and_the_others_are_not_shown()
	{
		TileLayout zoomed = L.Squares().Zoom(L.T(3)).Layout;

		Arrangement arrangement = TileArranger.Arrange(zoomed, 806, 606);

		Assert.AreEqual(L.T(3), arrangement.Zoomed);
		Assert.IsTrue(arrangement.Dividers.IsEmpty);
		Assert.AreEqual(new TilePlacement(L.T(3), new TileRect(0, 0, 806, 606), true), arrangement.Find(L.T(3)));
		Assert.AreEqual(new TilePlacement(L.T(1), default, false), arrangement.Find(L.T(1)));
		Assert.AreEqual(new TilePlacement(L.T(2), default, false), arrangement.Find(L.T(2)));
		Assert.AreEqual(new TilePlacement(L.T(4), default, false), arrangement.Find(L.T(4)));
		Assert.AreEqual(4, arrangement.Tiles.Length, "A tile that is not shown is still in the arrangement, so that the window can keep it alive.");
		L.AssertCovers(arrangement, zoomed);
	}

	[TestMethod]
	public void A_zoom_on_a_tile_that_is_not_in_the_layout_is_ignored()
	{
		TileLayout layout = L.Squares() with { Zoomed = L.T(99) };

		Arrangement arrangement = TileArranger.Arrange(layout, 806, 606);

		Assert.IsNull(arrangement.Zoomed);
		Assert.AreEqual(3, arrangement.Dividers.Length);
		Assert.IsTrue(arrangement.Tiles.All(t => t.Visible));
	}

	[TestMethod]
	public void A_size_or_a_measure_that_cannot_be_is_a_fault_of_the_caller()
	{
		TileLayout layout = L.Squares();

		Assert.ThrowsExactly<ArgumentNullException>(() => TileArranger.Arrange(null!, 10, 10));
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => TileArranger.Arrange(layout, -1, 10));
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => TileArranger.Arrange(layout, 10, -1));
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => TileArranger.Arrange(layout, ArrangeOptions.MaxMeasure + 1, 10));
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => TileArranger.Arrange(layout, 10, ArrangeOptions.MaxMeasure + 1));
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => TileArranger.Arrange(layout, 10, 10, new ArrangeOptions { DividerThickness = -1 }));
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => TileArranger.Arrange(layout, 10, 10, new ArrangeOptions { MinTileWidth = -1 }));
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => TileArranger.Arrange(layout, 10, 10, new ArrangeOptions { MinTileHeight = -1 }));
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => TileArranger.Arrange(layout, 10, 10, new ArrangeOptions { DividerThickness = ArrangeOptions.MaxMeasure + 1 }));
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => TileArranger.Arrange(layout, 10, 10, new ArrangeOptions { MinTileWidth = ArrangeOptions.MaxMeasure + 1 }));
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => TileArranger.Arrange(layout, 10, 10, new ArrangeOptions { MinTileHeight = ArrangeOptions.MaxMeasure + 1 }));
	}

	[TestMethod]
	public void The_usual_measures_and_the_largest_one_are_the_numbers_that_the_documents_state()
	{
		ArrangeOptions usual = ArrangeOptions.Default;
		int[] actual = [usual.DividerThickness, usual.MinTileWidth, usual.MinTileHeight, ArrangeOptions.MaxMeasure];
		int[] expected = [6, 160, 100, 100_000];

		CollectionAssert.AreEqual(expected, actual, "Divider, least width, least height, largest measure: " + string.Join(", ", actual));
	}

	[TestMethod]
	public void The_largest_size_and_the_largest_measures_are_allowed()
	{
		TileLayout layout = L.Squares();
		ArrangeOptions options = new() { DividerThickness = ArrangeOptions.MaxMeasure, MinTileWidth = ArrangeOptions.MaxMeasure, MinTileHeight = ArrangeOptions.MaxMeasure };

		Arrangement arrangement = TileArranger.Arrange(layout, ArrangeOptions.MaxMeasure, ArrangeOptions.MaxMeasure, options);

		L.AssertCovers(arrangement, layout);
	}

	[TestMethod]
	public void Finding_a_tile_or_a_divider_that_is_not_there_gives_nothing()
	{
		Arrangement arrangement = TileArranger.Arrange(L.Squares(), 806, 606);
		Arrangement zoomed = TileArranger.Arrange(L.Squares().Zoom(L.T(1)).Layout, 806, 606);

		Assert.IsNull(arrangement.Find(L.T(9)));
		Assert.IsNull(arrangement.Find(L.S(9)));
		Assert.IsNull(arrangement.Find(L.S(1)));
		Assert.IsNull(zoomed.Find(L.S(7)), "While a tile is zoomed there is no divider to find.");
	}

	[TestMethod]
	public void The_tile_at_a_pixel_is_the_tile_that_shows_there_and_nothing_at_a_divider_or_outside()
	{
		Arrangement arrangement = TileArranger.Arrange(L.Squares(), 806, 606);

		Assert.AreEqual(L.T(1), arrangement.TileAt(0, 0));
		Assert.AreEqual(L.T(1), arrangement.TileAt(399, 299));
		Assert.IsNull(arrangement.TileAt(400, 100), "The divider between columns.");
		Assert.IsNull(arrangement.TileAt(405, 100));
		Assert.AreEqual(L.T(2), arrangement.TileAt(406, 0));
		Assert.AreEqual(L.T(2), arrangement.TileAt(805, 299));
		Assert.IsNull(arrangement.TileAt(100, 300), "The divider between rows.");
		Assert.IsNull(arrangement.TileAt(100, 305));
		Assert.AreEqual(L.T(3), arrangement.TileAt(0, 306));
		Assert.AreEqual(L.T(4), arrangement.TileAt(805, 605));
		Assert.IsNull(arrangement.TileAt(806, 0));
		Assert.IsNull(arrangement.TileAt(0, 606));
		Assert.IsNull(arrangement.TileAt(-1, 0));
		Assert.IsNull(arrangement.TileAt(0, -1));
	}

	[TestMethod]
	public void While_a_tile_is_zoomed_every_pixel_is_in_it_and_no_other_tile_is_found()
	{
		Arrangement arrangement = TileArranger.Arrange(L.Squares().Zoom(L.T(4)).Layout, 806, 606);

		Assert.AreEqual(L.T(4), arrangement.TileAt(0, 0));
		Assert.AreEqual(L.T(4), arrangement.TileAt(405, 303));
		Assert.AreEqual(L.T(4), arrangement.TileAt(805, 605));
		Assert.IsNull(arrangement.TileAt(806, 605));
	}

	[TestMethod]
	public void The_zone_of_a_tile_is_the_edge_nearest_to_the_pixel_within_the_outer_quarter_and_otherwise_the_middle()
	{
		// The first of the squares is 400 by 300 pixels, from (0, 0).
		Arrangement arrangement = TileArranger.Arrange(L.Squares(), 806, 606);

		Assert.AreEqual(new DropTarget(L.T(1), DropZone.Left), arrangement.DropTargetAt(0, 150));
		Assert.AreEqual(new DropTarget(L.T(1), DropZone.Left), arrangement.DropTargetAt(99, 150));
		Assert.AreEqual(new DropTarget(L.T(1), DropZone.Center), arrangement.DropTargetAt(100, 150));
		Assert.AreEqual(new DropTarget(L.T(1), DropZone.Center), arrangement.DropTargetAt(200, 150));
		Assert.AreEqual(new DropTarget(L.T(1), DropZone.Center), arrangement.DropTargetAt(299, 150));
		Assert.AreEqual(new DropTarget(L.T(1), DropZone.Right), arrangement.DropTargetAt(300, 150));
		Assert.AreEqual(new DropTarget(L.T(1), DropZone.Right), arrangement.DropTargetAt(399, 150));
		Assert.AreEqual(new DropTarget(L.T(1), DropZone.Top), arrangement.DropTargetAt(200, 0));
		Assert.AreEqual(new DropTarget(L.T(1), DropZone.Top), arrangement.DropTargetAt(200, 74));
		Assert.AreEqual(new DropTarget(L.T(1), DropZone.Center), arrangement.DropTargetAt(200, 75));
		Assert.AreEqual(new DropTarget(L.T(1), DropZone.Center), arrangement.DropTargetAt(200, 224));
		Assert.AreEqual(new DropTarget(L.T(1), DropZone.Bottom), arrangement.DropTargetAt(200, 225));
		Assert.AreEqual(new DropTarget(L.T(1), DropZone.Bottom), arrangement.DropTargetAt(200, 299));
	}

	[TestMethod]
	public void A_pixel_in_a_corner_goes_to_the_left_edge_before_the_right_and_to_those_before_the_top_and_the_bottom()
	{
		Arrangement arrangement = TileArranger.Arrange(L.Squares(), 806, 606);

		Assert.AreEqual(DropZone.Left, arrangement.DropTargetAt(0, 0)!.Value.Zone);
		Assert.AreEqual(DropZone.Left, arrangement.DropTargetAt(0, 299)!.Value.Zone);
		Assert.AreEqual(DropZone.Right, arrangement.DropTargetAt(399, 0)!.Value.Zone);
		Assert.AreEqual(DropZone.Right, arrangement.DropTargetAt(399, 299)!.Value.Zone);
	}

	[TestMethod]
	public void The_zone_of_a_tile_is_worked_out_in_its_own_size_so_a_wide_tile_has_a_wide_edge()
	{
		// 806 by 100 pixels: a quarter of the width is 201.5, so the pixels 0 to 201 are in the left zone; a quarter of the height is 25, so the pixels 0 to 24 are in the top zone.
		Arrangement arrangement = TileArranger.Arrange(TilePresets.OneTile(L.Files()), 806, 100);

		Assert.AreEqual(DropZone.Left, arrangement.DropTargetAt(201, 50)!.Value.Zone);
		Assert.AreEqual(DropZone.Center, arrangement.DropTargetAt(202, 50)!.Value.Zone);
		Assert.AreEqual(DropZone.Top, arrangement.DropTargetAt(403, 24)!.Value.Zone);
		Assert.AreEqual(DropZone.Center, arrangement.DropTargetAt(403, 25)!.Value.Zone);
		Assert.AreEqual(DropZone.Bottom, arrangement.DropTargetAt(403, 75)!.Value.Zone);
	}

	[TestMethod]
	public void The_zones_of_a_tile_are_the_same_wherever_the_tile_is()
	{
		Arrangement arrangement = TileArranger.Arrange(L.Squares(), 806, 606);

		foreach (TilePlacement tile in arrangement.Tiles)
		{
			TileRect b = tile.Bounds;
			int middleX = b.X + (b.Width / 2);
			int middleY = b.Y + (b.Height / 2);

			Assert.AreEqual(new DropTarget(tile.Id, DropZone.Left), arrangement.DropTargetAt(b.X + 2, middleY), $"Left of {tile.Id}");
			Assert.AreEqual(new DropTarget(tile.Id, DropZone.Right), arrangement.DropTargetAt(b.Right - 3, middleY), $"Right of {tile.Id}");
			Assert.AreEqual(new DropTarget(tile.Id, DropZone.Top), arrangement.DropTargetAt(middleX, b.Y + 2), $"Top of {tile.Id}");
			Assert.AreEqual(new DropTarget(tile.Id, DropZone.Bottom), arrangement.DropTargetAt(middleX, b.Bottom - 3), $"Bottom of {tile.Id}");
			Assert.AreEqual(new DropTarget(tile.Id, DropZone.Center), arrangement.DropTargetAt(middleX, middleY), $"Middle of {tile.Id}");
		}
	}

	[TestMethod]
	public void A_drop_on_a_divider_or_outside_has_no_target()
	{
		Arrangement arrangement = TileArranger.Arrange(L.Squares(), 806, 606);

		Assert.IsNull(arrangement.DropTargetAt(402, 100));
		Assert.IsNull(arrangement.DropTargetAt(100, 302));
		Assert.IsNull(arrangement.DropTargetAt(-5, -5));
		Assert.IsNull(arrangement.DropTargetAt(900, 100));
	}

	[TestMethod]
	public void The_target_of_a_drop_can_be_dropped_on()
	{
		TileLayout layout = L.Squares();
		Arrangement arrangement = TileArranger.Arrange(layout, 806, 606);

		DropTarget target = arrangement.DropTargetAt(0, 450)!.Value;
		LayoutEdit edit = layout.Drop(L.T(2), target.Tile, target.Zone);

		Assert.AreEqual(new DropTarget(L.T(3), DropZone.Left), target);
		Assert.IsTrue(edit.Succeeded);
		L.AssertValid(edit.Layout);
	}

	[TestMethod]
	public void A_divider_dragged_to_a_position_gives_the_share_that_puts_it_there()
	{
		TileLayout layout = TilePresets.TwoColumns(L.Files(), L.Terminal());
		Arrangement arrangement = TileArranger.Arrange(layout, 806, 300);
		DividerPlacement divider = arrangement.Dividers.Single();

		Assert.AreEqual(500, divider.ShareAt(403), "The pointer in the middle of the divider where it is.");
		Assert.AreEqual(250, divider.ShareAt(203), "A quarter of the 800 pixels is 200, and the divider is centered on the pointer.");
		Assert.AreEqual(1000 * 160 / 800, divider.ShareAt(0), "Past the start it stops where the first tile has its least width.");
		Assert.AreEqual(1000 * 640 / 800, divider.ShareAt(10_000), "Past the end it stops where the second tile has its least width.");
		Assert.AreEqual(200, divider.ShareAt(-500));
		Assert.AreEqual(800, divider.ShareAt(500_000));
	}

	[TestMethod]
	public void A_divider_dragged_to_the_end_stops_at_the_least_share_even_when_tiles_may_be_any_size()
	{
		ArrangeOptions options = new() { MinTileWidth = 0, MinTileHeight = 0 };
		DividerPlacement columns = TileArranger.Arrange(TilePresets.TwoColumns(L.Files(), L.Terminal()), 806, 300, options).Dividers.Single();
		DividerPlacement rows = TileArranger.Arrange(TilePresets.TwoRows(L.Files(), L.Terminal()), 300, 606, options).Dividers.Single();

		Assert.AreEqual(TileLimits.MinShare, columns.ShareAt(0));
		Assert.AreEqual(TileLimits.MaxShare, columns.ShareAt(10_000));
		Assert.AreEqual(TileLimits.MinShare, rows.ShareAt(0));
		Assert.AreEqual(TileLimits.MaxShare, rows.ShareAt(10_000));
	}

	[TestMethod]
	public void A_divider_between_rows_is_dragged_by_the_height()
	{
		TileLayout squares = L.Squares();
		Arrangement arrangement = TileArranger.Arrange(squares, 806, 606);
		DividerPlacement outer = arrangement.Find(L.S(7))!;

		Assert.AreEqual(245, outer.ShareAt(150), "Dragged to 150: the first row is 147 pixels of 600, 245 thousandths.");
		Assert.AreEqual(167, outer.ShareAt(0));
		Assert.AreEqual(833, outer.ShareAt(10_000));
		Assert.AreEqual(500, outer.ShareAt(303));
	}

	[TestMethod]
	public void A_divider_of_an_inner_split_is_dragged_in_the_coordinates_of_the_whole_area()
	{
		TileLayout squares = L.Squares();
		Arrangement arrangement = TileArranger.Arrange(squares, 806, 606);
		DividerPlacement lower = arrangement.Find(L.S(6))!;

		Assert.AreEqual(500, lower.ShareAt(403));
		Assert.AreEqual(250, lower.ShareAt(203));
		Assert.AreEqual(new TileRect(0, 306, 806, 300), lower.Area);
	}

	[TestMethod]
	public void A_divider_that_has_no_room_to_move_stays_where_it_is()
	{
		TileLayout layout = L.Parse("C300(1 2)");
		Arrangement arrangement = TileArranger.Arrange(layout, 6, 100);
		DividerPlacement divider = arrangement.Dividers.Single();

		Assert.AreEqual(300, divider.ShareAt(0));
		Assert.AreEqual(300, divider.ShareAt(500));
	}

	[TestMethod]
	public void A_divider_that_is_dragged_stays_under_the_pointer_at_every_position()
	{
		TileLayout layout = TilePresets.TwoColumns(L.Files(), L.Terminal());
		DividerPlacement divider = TileArranger.Arrange(layout, 806, 300).Dividers.Single();

		for (int position = -10; position < 820; position++)
		{
			int share = divider.ShareAt(position);
			TileLayout moved = layout.Resize(divider.Id, share).Layout;
			TileRect drawn = TileArranger.Arrange(moved, 806, 300).Dividers.Single().Bounds;

			int expectedX = Math.Clamp(position - 3, 160, 640);
			Assert.AreEqual(expectedX, drawn.X, $"Pointer at {position}, share {share}.");
		}
	}

	[TestMethod]
	public void A_divider_that_is_dragged_between_rows_stays_under_the_pointer_at_every_position()
	{
		TileLayout layout = TilePresets.TwoRows(L.Files(), L.Terminal());
		DividerPlacement divider = TileArranger.Arrange(layout, 300, 606).Dividers.Single();

		for (int position = -10; position < 620; position++)
		{
			int share = divider.ShareAt(position);
			TileLayout moved = layout.Resize(divider.Id, share).Layout;
			TileRect drawn = TileArranger.Arrange(moved, 300, 606).Dividers.Single().Bounds;

			int expectedY = Math.Clamp(position - 3, 100, 500);
			Assert.AreEqual(expectedY, drawn.Y, $"Pointer at {position}, share {share}.");
		}
	}

	[TestMethod]
	public void A_divider_of_a_split_that_does_not_start_at_the_edge_is_dragged_from_where_its_own_space_starts()
	{
		// The inner split of the second column has the space from x = 406 to 806: 400 wide, 394 without its divider, and each side at least 160.
		TileLayout columns = L.Parse("C500(1 C500(2 3))");
		DividerPlacement inner = TileArranger.Arrange(columns, 806, 300).Find(L.S(5))!;

		Assert.AreEqual(new TileRect(406, 0, 400, 300), inner.Area);
		Assert.AreEqual(500, inner.ShareAt(606), "The pointer in the middle of the divider where it is.");

		for (int position = -10; position < 820; position++)
		{
			TileLayout moved = columns.Resize(inner.Id, inner.ShareAt(position)).Layout;
			TileRect drawn = TileArranger.Arrange(moved, 806, 300).Find(inner.Id)!.Bounds;

			Assert.AreEqual(Math.Clamp(position - 3, 566, 640), drawn.X, $"Pointer at {position}.");
		}

		// The same between rows: the inner split of the second row has the space from y = 306 to 606, and each side at least 100.
		TileLayout rows = L.Parse("R500(1 R500(2 3))");
		DividerPlacement lower = TileArranger.Arrange(rows, 300, 606).Find(L.S(5))!;

		Assert.AreEqual(new TileRect(0, 306, 300, 300), lower.Area);
		Assert.AreEqual(500, lower.ShareAt(456));

		for (int position = -10; position < 620; position++)
		{
			TileLayout moved = rows.Resize(lower.Id, lower.ShareAt(position)).Layout;
			TileRect drawn = TileArranger.Arrange(moved, 300, 606).Find(lower.Id)!.Bounds;

			Assert.AreEqual(Math.Clamp(position - 3, 406, 500), drawn.Y, $"Pointer at {position}.");
		}
	}

	[TestMethod]
	public void Moving_the_focus_goes_to_the_tile_that_is_next_to_this_one_in_that_direction()
	{
		TileLayout squares = L.Squares();

		Assert.AreEqual(L.T(2), TileArranger.Neighbor(squares, L.T(1), FocusDirection.Right, 806, 606));
		Assert.AreEqual(L.T(3), TileArranger.Neighbor(squares, L.T(1), FocusDirection.Down, 806, 606));
		Assert.AreEqual(L.T(1), TileArranger.Neighbor(squares, L.T(2), FocusDirection.Left, 806, 606));
		Assert.AreEqual(L.T(4), TileArranger.Neighbor(squares, L.T(2), FocusDirection.Down, 806, 606));
		Assert.AreEqual(L.T(1), TileArranger.Neighbor(squares, L.T(3), FocusDirection.Up, 806, 606));
		Assert.AreEqual(L.T(4), TileArranger.Neighbor(squares, L.T(3), FocusDirection.Right, 806, 606));
		Assert.AreEqual(L.T(3), TileArranger.Neighbor(squares, L.T(4), FocusDirection.Left, 806, 606));
		Assert.AreEqual(L.T(2), TileArranger.Neighbor(squares, L.T(4), FocusDirection.Up, 806, 606));
	}

	[TestMethod]
	public void Moving_the_focus_past_the_edge_goes_nowhere_and_does_not_wrap_round()
	{
		TileLayout squares = L.Squares();

		Assert.IsNull(TileArranger.Neighbor(squares, L.T(1), FocusDirection.Left, 806, 606));
		Assert.IsNull(TileArranger.Neighbor(squares, L.T(1), FocusDirection.Up, 806, 606));
		Assert.IsNull(TileArranger.Neighbor(squares, L.T(2), FocusDirection.Right, 806, 606));
		Assert.IsNull(TileArranger.Neighbor(squares, L.T(2), FocusDirection.Up, 806, 606));
		Assert.IsNull(TileArranger.Neighbor(squares, L.T(3), FocusDirection.Left, 806, 606));
		Assert.IsNull(TileArranger.Neighbor(squares, L.T(3), FocusDirection.Down, 806, 606));
		Assert.IsNull(TileArranger.Neighbor(squares, L.T(4), FocusDirection.Right, 806, 606));
		Assert.IsNull(TileArranger.Neighbor(squares, L.T(4), FocusDirection.Down, 806, 606));
		Assert.IsNull(TileArranger.Neighbor(TilePresets.OneTile(L.Files()), L.T(1), FocusDirection.Right, 806, 606));
	}

	[TestMethod]
	public void Of_two_tiles_that_are_equally_near_and_share_as_much_the_first_in_reading_order_is_taken()
	{
		TileLayout layout = L.Parse("C500(1 R500(2 3))");

		Assert.AreEqual(L.T(2), TileArranger.Neighbor(layout, L.T(1), FocusDirection.Right, 806, 606));
		Assert.AreEqual(L.T(1), TileArranger.Neighbor(layout, L.T(2), FocusDirection.Left, 806, 606));
		Assert.AreEqual(L.T(1), TileArranger.Neighbor(layout, L.T(3), FocusDirection.Left, 806, 606));
		Assert.AreEqual(L.T(3), TileArranger.Neighbor(layout, L.T(2), FocusDirection.Down, 806, 606));
		Assert.AreEqual(L.T(2), TileArranger.Neighbor(layout, L.T(3), FocusDirection.Up, 806, 606));
	}

	[TestMethod]
	public void The_nearest_tile_is_taken_even_when_a_farther_one_shares_more_of_the_edge()
	{
		// The tile 1 is as high as the area; to its right are 2 over 3 (each half of it) and then 4, the full height, but farther.
		TileLayout layout = L.Parse("C500(1 C500(R500(2 3) 4))");

		Assert.AreEqual(L.T(2), TileArranger.Neighbor(layout, L.T(1), FocusDirection.Right, 806, 606));
		Assert.AreEqual(L.T(2), TileArranger.Neighbor(layout, L.T(4), FocusDirection.Left, 806, 606), "The tile 4 looks left at 2 and 3, which are next to it, and not at 1, which is as high as it is but farther.");
	}

	[TestMethod]
	public void Of_tiles_that_are_equally_near_the_one_that_shares_more_of_the_edge_is_taken()
	{
		// 4 looks left at 1, which is 300 pixels high, then at 2 and 3 of 147 each, all in the same column.
		TileLayout first = L.Parse("C500(R500(1 R500(2 3)) 4)");

		// The tile 3 looks left at 1 over 2: 1 is 180 high and 2 is 420, so 2 shares more of the edge although 1 comes first.
		TileLayout later = L.Parse("C500(R300(1 2) 3)");

		Assert.AreEqual(L.T(1), TileArranger.Neighbor(first, L.T(4), FocusDirection.Left, 806, 606));
		Assert.AreEqual(L.T(2), TileArranger.Neighbor(later, L.T(3), FocusDirection.Left, 806, 606));
	}

	[TestMethod]
	public void Of_tiles_that_are_equally_near_and_share_the_same_the_one_whose_middle_is_nearer_is_taken()
	{
		// No dividers and a height of 1000. The tile 4 is from 400 to 800 in the right column; in the left column 1 is from 0 to 600 and 2 from 600 to 1000. Both share 200 of the edge, and the
		// middle of 2 (800) is nearer to the middle of 4 (600) than the middle of 1 (300) is, although 1 comes first.
		TileLayout layout = L.Parse("C500(R600(1 2) R400(3 R667(4 5)))");
		ArrangeOptions options = new() { DividerThickness = 0 };

		Arrangement arrangement = TileArranger.Arrange(layout, 806, 1000, options);

		Assert.AreEqual(new TileRect(403, 400, 403, 400), BoundsOf(arrangement, 4));
		Assert.AreEqual(new TileRect(0, 0, 403, 600), BoundsOf(arrangement, 1));
		Assert.AreEqual(new TileRect(0, 600, 403, 400), BoundsOf(arrangement, 2));
		Assert.AreEqual(L.T(2), TileArranger.Neighbor(layout, L.T(4), FocusDirection.Left, 806, 1000, options));
	}

	[TestMethod]
	public void The_same_holds_for_the_other_axis()
	{
		// The same layout turned a quarter: the tile 4 is from 400 to 800 across, in the lower row; in the upper row 1 is from 0 to 600 and 2 from 600 to 1000.
		TileLayout layout = L.Parse("R500(C600(1 2) C400(3 C667(4 5)))");
		ArrangeOptions options = new() { DividerThickness = 0, MinTileWidth = 10, MinTileHeight = 10 };

		Arrangement arrangement = TileArranger.Arrange(layout, 1000, 806, options);

		Assert.AreEqual(new TileRect(400, 403, 400, 403), BoundsOf(arrangement, 4));
		Assert.AreEqual(L.T(2), TileArranger.Neighbor(layout, L.T(4), FocusDirection.Up, 1000, 806, options));
		Assert.AreEqual(L.T(5), TileArranger.Neighbor(layout, L.T(2), FocusDirection.Down, 1000, 806, options), "Looking down from 2 (600 to 1000): 3 (0 to 400) is not under it, and 4 (400 to 800) and 5 (800 to 1000) are each under 200 of it, and the middle of 5 is nearer.");
	}

	[TestMethod]
	public void How_wide_or_how_high_a_tile_is_does_not_make_it_nearer()
	{
		// Looking left from 4: tile 1 is wide, and tiles 2 and 3 share the same height with it and are narrow. Tiles 1 and 3 touch tile 4 along the same length, so the first in
		// reading order is taken, not the narrower. The same looking up from 4 with tiles that are high and low, and in the other two directions.
		TileLayout left = L.Parse("C500(R500(1 C500(2 3)) 4)");
		TileLayout up = L.Parse("R500(C500(1 R500(2 3)) 4)");
		TileLayout right = L.Parse("C500(4 R500(1 C500(2 3)))");
		TileLayout down = L.Parse("R500(4 C500(1 R500(2 3)))");

		Assert.AreEqual(L.T(1), TileArranger.Neighbor(left, L.T(4), FocusDirection.Left, 806, 606));
		Assert.AreEqual(L.T(1), TileArranger.Neighbor(up, L.T(4), FocusDirection.Up, 806, 606));
		Assert.AreEqual(L.T(1), TileArranger.Neighbor(right, L.T(4), FocusDirection.Right, 806, 606));
		Assert.AreEqual(L.T(1), TileArranger.Neighbor(down, L.T(4), FocusDirection.Down, 806, 606));
	}

	[TestMethod]
	public void A_tile_that_has_no_room_is_nobodys_neighbour_and_has_none()
	{
		TileLayout layout = L.Parse("C500(1 2)");

		// At four pixels wide the divider takes all the room and both tiles are empty.
		Assert.IsNull(TileArranger.Neighbor(layout, L.T(1), FocusDirection.Right, 4, 50));
		Assert.IsNull(TileArranger.Neighbor(layout, L.T(2), FocusDirection.Left, 4, 50));
	}

	[TestMethod]
	public void A_tile_that_has_no_room_has_no_neighbour_even_when_a_tile_with_room_lies_beside_it()
	{
		ArrangeOptions options = new() { DividerThickness = 1 };

		// Two pixels wide and one high: the tile 1 has the first pixel, the divider the second, and the tiles 2 and 3 are left with nothing, a point at the edge of the area.
		TileLayout columns = L.Parse("C500(1 R500(2 3))");
		Arrangement wide = TileArranger.Arrange(columns, 2, 1, options);

		Assert.AreEqual(new TileRect(0, 0, 1, 1), BoundsOf(wide, 1));
		Assert.IsTrue(BoundsOf(wide, 2).IsEmpty && BoundsOf(wide, 3).IsEmpty, "The tiles 2 and 3 have no room.");
		Assert.IsNull(TileArranger.Neighbor(columns, L.T(2), FocusDirection.Left, 2, 1, options), "From 2 to the left, where 1 lies with its right edge one pixel away.");
		Assert.IsNull(TileArranger.Neighbor(columns, L.T(3), FocusDirection.Left, 2, 1, options));

		// The same turned a quarter: one pixel wide and two high.
		TileLayout rows = L.Parse("R500(1 C500(2 3))");
		Arrangement high = TileArranger.Arrange(rows, 1, 2, options);

		Assert.AreEqual(new TileRect(0, 0, 1, 1), BoundsOf(high, 1));
		Assert.IsTrue(BoundsOf(high, 2).IsEmpty && BoundsOf(high, 3).IsEmpty, "The tiles 2 and 3 have no room.");
		Assert.IsNull(TileArranger.Neighbor(rows, L.T(2), FocusDirection.Up, 1, 2, options), "From 2 up, where 1 lies with its lower edge one pixel away.");
		Assert.IsNull(TileArranger.Neighbor(rows, L.T(3), FocusDirection.Up, 1, 2, options));
	}

	[TestMethod]
	public void A_tile_has_no_neighbour_in_a_direction_where_the_edge_that_faces_it_has_no_length_in_any_small_area()
	{
		// A tile that is squeezed to nothing across has no edge to share with a tile to its left or right, and one squeezed to nothing down has none to share with a tile above or below.
		string[] shapes = ["C500(1 2)", "C500(1 R500(2 3))", "R500(1 C500(2 3))", "C333(1 C500(2 R500(3 4)))", "R667(C500(1 2) C500(3 R500(4 5)))"];
		int edgesWithoutLength = 0;

		foreach (string shape in shapes)
		{
			TileLayout layout = L.Parse(shape);

			for (int thickness = 0; thickness <= 6; thickness += 2)
			{
				ArrangeOptions options = new() { DividerThickness = thickness };

				for (int width = 0; width <= 12; width++)
				{
					for (int height = 0; height <= 12; height++)
					{
						Arrangement arrangement = TileArranger.Arrange(layout, width, height, options);

						foreach (TilePlacement placement in arrangement.Tiles)
						{
							foreach (FocusDirection direction in Enum.GetValues<FocusDirection>())
							{
								bool horizontal = direction is FocusDirection.Left or FocusDirection.Right;
								int length = horizontal ? placement.Bounds.Height : placement.Bounds.Width;

								if (length > 0)
									continue;

								edgesWithoutLength++;
								Assert.IsNull(TileArranger.Neighbor(layout, placement.Id, direction, width, height, options), $"{shape} at {width}x{height} with dividers of {thickness}: the tile {placement.Id} at {placement.Bounds} looks {direction}.");
							}
						}
					}
				}
			}
		}

		Assert.IsTrue(edgesWithoutLength > 1000, $"Only {edgesWithoutLength} edges without length were met.");
	}

	[TestMethod]
	public void The_zoom_does_not_stop_the_focus_from_finding_the_tile_next_to_it()
	{
		TileLayout zoomed = L.Squares().Zoom(L.T(1)).Layout;

		Assert.AreEqual(L.T(2), TileArranger.Neighbor(zoomed, L.T(1), FocusDirection.Right, 806, 606));
	}

	[TestMethod]
	public void A_tile_that_is_not_there_has_no_neighbour_and_a_direction_that_does_not_exist_is_a_fault()
	{
		TileLayout squares = L.Squares();

		Assert.IsNull(TileArranger.Neighbor(squares, L.T(9), FocusDirection.Right, 806, 606));
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => TileArranger.Neighbor(squares, L.T(1), (FocusDirection)7, 806, 606));
		Assert.ThrowsExactly<ArgumentNullException>(() => TileArranger.Neighbor(null!, L.T(1), FocusDirection.Right, 806, 606));
	}

	[TestMethod]
	public void In_an_area_with_no_size_the_focus_goes_nowhere()
	{
		Assert.IsNull(TileArranger.Neighbor(L.Squares(), L.T(1), FocusDirection.Right, 0, 0));
	}

	[TestMethod]
	public void The_placements_of_an_arrangement_are_the_same_for_the_same_layout_and_size()
	{
		TileLayout layout = L.Squares();

		Arrangement a = TileArranger.Arrange(layout, 1280, 720);
		Arrangement b = TileArranger.Arrange(layout, 1280, 720);

		CollectionAssert.AreEqual(a.Tiles.ToArray(), b.Tiles.ToArray());
		CollectionAssert.AreEqual(a.Dividers.ToArray(), b.Dividers.ToArray());
		Assert.AreEqual(a.Bounds, b.Bounds);
	}
}
