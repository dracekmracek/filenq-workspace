// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

[TestClass]
public sealed class TileLayoutPropertyEditTests
{
	[TestMethod]
	public void Moving_a_divider_sets_the_share_of_its_first_side_and_changes_nothing_else()
	{
		TileLayout layout = L.Parse("R500(C500(1 2) C500(3 4))", focused: 3);

		LayoutEdit edit = layout.Resize(L.S(6), 300);

		Assert.IsTrue(edit.Succeeded);
		Assert.IsTrue(edit.Changed);
		Assert.IsNull(edit.Tile);
		Assert.AreEqual("R500(C300(1 2) C500(3 4))", L.Shape(edit.Layout));
		Assert.AreEqual(layout.Focused, edit.Layout.Focused);
		Assert.AreEqual(layout.NextId, edit.Layout.NextId);
		L.AssertValid(edit.Layout);
	}

	[TestMethod]
	public void Every_divider_of_a_large_layout_is_found_and_moved_and_no_other_moves()
	{
		TileLayout layout = L.Parse(L.Balanced(1, 16, 'C'));

		Assert.AreEqual(15, layout.Splits.Count);

		foreach (SplitNode split in layout.Splits)
		{
			Assert.AreEqual(split, layout.Find(split.Id), $"The split {split.Id} is found.");

			LayoutEdit edit = layout.Resize(split.Id, 300);

			Assert.IsTrue(edit.Succeeded, $"The split {split.Id} is moved.");
			Assert.IsTrue(edit.Changed);
			Assert.AreEqual(300, edit.Layout.Find(split.Id)!.FirstShare);
			Assert.AreEqual(14, edit.Layout.Splits.Count(s => s.FirstShare == 500), $"Only the split {split.Id} moved.");
		}
	}

	[TestMethod]
	public void A_divider_in_the_second_side_is_moved_as_well_as_one_in_the_first()
	{
		TileLayout layout = L.Parse("R500(C500(1 2) C500(3 4))");

		Assert.AreEqual("R500(C500(1 2) C300(3 4))", L.Shape(layout.Resize(L.S(7), 300).Layout));
		Assert.AreEqual("R500(C300(1 2) C500(3 4))", L.Shape(layout.Resize(L.S(6), 300).Layout));
		Assert.AreEqual("R300(C500(1 2) C500(3 4))", L.Shape(layout.Resize(L.S(5), 300).Layout));
	}

	[TestMethod]
	[DataRow(10, 50)]
	[DataRow(0, 50)]
	[DataRow(-400, 50)]
	[DataRow(int.MinValue, 50)]
	[DataRow(49, 50)]
	[DataRow(50, 50)]
	[DataRow(51, 51)]
	[DataRow(949, 949)]
	[DataRow(950, 950)]
	[DataRow(951, 950)]
	[DataRow(1000, 950)]
	[DataRow(int.MaxValue, 950)]
	public void A_divider_dragged_past_the_end_stops_at_the_end(int share, int expected)
	{
		LayoutEdit edit = L.Parse("C500(1 2)").Resize(L.S(3), share);

		Assert.IsTrue(edit.Succeeded);
		Assert.AreEqual("C" + expected.ToString(CultureInfo.InvariantCulture) + "(1 2)", L.Shape(edit.Layout));
		L.AssertValid(edit.Layout);
	}

	[TestMethod]
	public void A_divider_put_where_it_is_changes_nothing()
	{
		TileLayout layout = L.Parse("C500(1 2)");
		TileLayout atTheEnd = L.Parse("C50(1 2)");

		LayoutEdit same = layout.Resize(L.S(3), 500);
		LayoutEdit clampedToSame = atTheEnd.Resize(L.S(3), 10);

		Assert.IsTrue(same.Succeeded);
		Assert.IsFalse(same.Changed);
		Assert.AreSame(layout, same.Layout);
		Assert.IsTrue(clampedToSame.Succeeded);
		Assert.IsFalse(clampedToSame.Changed);
		Assert.AreSame(atTheEnd, clampedToSame.Layout);
	}

	[TestMethod]
	public void Moving_a_divider_that_is_not_there_is_refused_and_a_tile_is_not_a_divider()
	{
		TileLayout layout = L.Parse("C500(1 2)");

		LayoutEdit missing = layout.Resize(L.S(9), 300);
		LayoutEdit aTile = layout.Resize(L.S(1), 300);

		Assert.AreEqual(LayoutRefusal.UnknownSplit, missing.Refusal);
		Assert.AreEqual(LayoutRefusal.UnknownSplit, aTile.Refusal);
		Assert.AreSame(layout, missing.Layout);
		Assert.AreSame(layout, aTile.Layout);
		Assert.IsFalse(missing.Changed);
	}

	[TestMethod]
	public void Moving_a_divider_leaves_a_zoomed_tile_zoomed()
	{
		TileLayout zoomed = L.Squares().Zoom(L.T(2)).Layout;

		LayoutEdit edit = zoomed.Resize(L.S(7), 300);

		Assert.AreEqual(L.T(2), edit.Layout.Zoomed);
		Assert.AreEqual(L.T(2), edit.Layout.Focused);
	}

	[TestMethod]
	[DataRow("C100(1 2)", "C500(1 2)")]
	[DataRow("R950(1 2)", "R500(1 2)")]
	[DataRow("C900(1 C100(2 3))", "C333(1 C500(2 3))")]
	[DataRow("C500(C500(1 2) 3)", "C667(C500(1 2) 3)")]
	[DataRow("R100(C900(1 2) 3)", "R500(C500(1 2) 3)")]
	[DataRow("C500(1 C500(2 C500(3 4)))", "C250(1 C333(2 C500(3 4)))")]
	[DataRow("C500(C500(C500(1 2) 3) 4)", "C750(C667(C500(1 2) 3) 4)")]
	[DataRow("R700(C300(1 2) C800(3 R200(4 5)))", "R333(C500(1 2) C500(3 R500(4 5)))")]
	[DataRow("R500(C500(1 2) C500(3 R500(4 5)))", "R333(C500(1 2) C500(3 R500(4 5)))")]
	public void Equalizing_gives_every_column_and_every_row_the_same_size(string shape, string expected)
	{
		TileLayout layout = L.Parse(shape);

		LayoutEdit edit = layout.Equalize();

		Assert.IsTrue(edit.Succeeded);
		Assert.IsTrue(edit.Changed);
		Assert.IsNull(edit.Tile);
		Assert.AreEqual(expected, L.Shape(edit.Layout));
		Assert.AreEqual(layout.Focused, edit.Layout.Focused);
		L.AssertValid(edit.Layout);
	}

	[TestMethod]
	public void Equalizing_a_layout_that_is_equal_already_changes_nothing()
	{
		TileLayout[] layouts =
		[
			TilePresets.OneTile(L.Files()),
			TilePresets.TwoColumns(L.Files(), L.Terminal()),
			TilePresets.TwoRows(L.Files(), L.Terminal()),
			L.Squares(),
			TilePresets.Grid(1, 4, []),
			TilePresets.Grid(2, 3, []),
			TilePresets.Grid(3, 2, []),
			TilePresets.Grid(4, 4, []),
			TilePresets.Grid(1, 9, []),
		];

		foreach (TileLayout layout in layouts)
		{
			LayoutEdit edit = layout.Equalize();

			Assert.IsTrue(edit.Succeeded);
			Assert.IsFalse(edit.Changed, L.ShapeWithSplitIds(layout));
			Assert.AreSame(layout, edit.Layout);
		}
	}

	[TestMethod]
	public void Equalizing_twice_changes_nothing_the_second_time()
	{
		TileLayout once = L.Parse("R700(C300(1 2) C800(3 R200(4 5)))").Equalize().Layout;

		LayoutEdit twice = once.Equalize();

		Assert.IsFalse(twice.Changed);
		Assert.AreSame(once, twice.Layout);
	}

	[TestMethod]
	public void The_most_uneven_layout_that_a_layout_can_be_gets_shares_inside_the_bounds()
	{
		// One tile against fifteen in a line of columns: 1 of 16 is 62.5 thousandths, rounded to 63, and 15 of 16 is 937.5, rounded to 938.
		TileLayout oneAgainstFifteen = L.Parse($"C500(1 {L.Balanced(2, 15, 'C')})");
		TileLayout fifteenAgainstOne = L.Parse($"C500({L.Balanced(1, 15, 'C')} 16)");

		TileLayout first = oneAgainstFifteen.Equalize().Layout;
		TileLayout second = fifteenAgainstOne.Equalize().Layout;

		Assert.AreEqual(63, ((SplitNode)first.Root).FirstShare);
		Assert.AreEqual(938, ((SplitNode)second.Root).FirstShare);
		L.AssertValid(first);
		L.AssertValid(second);
	}

	[TestMethod]
	public void Equalizing_ends_the_zoom_when_it_changes_something_and_leaves_it_when_it_does_not()
	{
		TileLayout uneven = L.Parse("C100(1 2)").Zoom(L.T(1)).Layout;
		TileLayout even = L.Squares().Zoom(L.T(1)).Layout;

		Assert.IsNull(uneven.Equalize().Layout.Zoomed);
		Assert.AreEqual(L.T(1), even.Equalize().Layout.Zoomed);
	}

	[TestMethod]
	public void Giving_a_tile_another_content_changes_that_tile_only()
	{
		TileLayout layout = L.Squares();
		TileContent content = L.Terminal(HostBinding.Pinned(L.HostA), "/var/log");

		LayoutEdit edit = layout.SetContent(L.T(3), content);

		Assert.IsTrue(edit.Succeeded);
		Assert.IsTrue(edit.Changed);
		Assert.AreEqual(L.T(3), edit.Tile);
		Assert.AreEqual(content, edit.Layout.Find(L.T(3))!.Content);
		Assert.AreEqual(L.Files(), edit.Layout.Find(L.T(1))!.Content);
		Assert.AreEqual(L.Hosts(), edit.Layout.Find(L.T(2))!.Content);
		Assert.AreEqual(layout.Focused, edit.Layout.Focused, "Changing a tile does not move the focus.");
		Assert.AreEqual(L.Shape(layout), L.Shape(edit.Layout));
		L.AssertValid(edit.Layout);
	}

	[TestMethod]
	public void Giving_a_tile_the_content_that_it_has_changes_nothing()
	{
		TileLayout layout = L.Squares();

		LayoutEdit edit = layout.SetContent(L.T(2), L.Hosts());

		Assert.IsTrue(edit.Succeeded);
		Assert.IsFalse(edit.Changed);
		Assert.AreEqual(L.T(2), edit.Tile);
		Assert.AreSame(layout, edit.Layout);
	}

	[TestMethod]
	public void A_tile_can_be_emptied()
	{
		LayoutEdit edit = L.Squares().SetContent(L.T(1), TileContent.Empty);

		Assert.AreEqual(TileContent.Empty, edit.Layout.Find(L.T(1))!.Content);
	}

	[TestMethod]
	public void Changing_a_tile_leaves_the_zoom()
	{
		TileLayout zoomed = L.Squares().Zoom(L.T(2)).Layout;

		LayoutEdit edit = zoomed.SetContent(L.T(2), L.Files());

		Assert.AreEqual(L.T(2), edit.Layout.Zoomed);
	}

	[TestMethod]
	public void A_tile_that_is_not_there_is_refused_before_the_content_is_looked_at()
	{
		TileLayout layout = L.Squares();

		LayoutEdit edit = layout.SetContent(L.T(9), TileContent.Of(TileKind.Hosts, HostBinding.Linked));

		Assert.AreEqual(LayoutRefusal.UnknownTile, edit.Refusal);
		Assert.AreSame(layout, edit.Layout);
	}

	[TestMethod]
	public void A_content_that_a_layout_cannot_hold_is_refused_by_setting_it()
	{
		TileLayout layout = L.Squares();
		TileContent[] bad =
		[
			TileContent.Of(TileKind.Hosts, HostBinding.Linked),
			TileContent.Of(TileKind.Files, HostBinding.Pinned(Guid.Empty)),
			TileContent.Of(TileKind.Files, HostBinding.None, string.Empty),
			TileContent.Of(TileKind.Files, HostBinding.None, "a\nb"),
			TileContent.Of(TileKind.Files, HostBinding.None, "ftp://deploy:hunter2@host/srv"),
			TileContent.Of(TileKind.Files, HostBinding.None, new string('x', TileLimits.MaxLocationLength + 1)),
			TileContent.Of(TileKind.Hosts, HostBinding.None, "/x"),
			TileContent.Of((TileKind)99),
		];

		foreach (TileContent content in bad)
		{
			LayoutEdit edit = layout.SetContent(L.T(1), content);

			Assert.AreEqual(LayoutRefusal.InvalidContent, edit.Refusal, content.ToString());
			Assert.AreSame(layout, edit.Layout);
			Assert.IsFalse(edit.Changed);
		}
	}

	[TestMethod]
	public void A_content_without_a_value_is_a_fault_of_the_caller()
		=> Assert.ThrowsExactly<ArgumentNullException>(() => L.Squares().SetContent(L.T(1), null!));

	[TestMethod]
	public void Changing_the_tool_of_a_tile_keeps_its_host_when_the_new_tool_can_use_one_and_never_its_place()
	{
		TileLayout layout = TilePresets.TwoColumns(L.Terminal(HostBinding.Pinned(L.HostA), "/var/log"), L.Files());

		LayoutEdit toSql = layout.ChangeKind(L.T(1), TileKind.Sql);
		LayoutEdit toRemote = layout.ChangeKind(L.T(1), TileKind.RemoteDesktop);
		LayoutEdit toHosts = layout.ChangeKind(L.T(1), TileKind.Hosts);
		LayoutEdit toEmpty = layout.ChangeKind(L.T(1), TileKind.Empty);
		LayoutEdit toFiles = layout.ChangeKind(L.T(1), TileKind.Files);

		Assert.AreEqual(L.Sql(HostBinding.Pinned(L.HostA)), toSql.Layout.Find(L.T(1))!.Content);
		Assert.AreEqual(TileContent.Of(TileKind.RemoteDesktop, HostBinding.Pinned(L.HostA)), toRemote.Layout.Find(L.T(1))!.Content);
		Assert.AreEqual(L.Hosts(), toHosts.Layout.Find(L.T(1))!.Content);
		Assert.AreEqual(TileContent.Empty, toEmpty.Layout.Find(L.T(1))!.Content);
		Assert.AreEqual(TileContent.Of(TileKind.Files, HostBinding.Pinned(L.HostA)), toFiles.Layout.Find(L.T(1))!.Content);

		foreach (LayoutEdit edit in new[] { toSql, toRemote, toHosts, toEmpty, toFiles })
		{
			Assert.IsTrue(edit.Succeeded);
			Assert.IsTrue(edit.Changed);
			Assert.AreEqual(L.T(1), edit.Tile);
			L.AssertValid(edit.Layout);
		}
	}

	[TestMethod]
	public void Changing_the_tool_to_the_tool_that_a_tile_has_changes_nothing_and_keeps_the_place()
	{
		TileLayout layout = TilePresets.TwoColumns(L.Terminal(HostBinding.Linked, "/var/log"), L.Files());

		LayoutEdit edit = layout.ChangeKind(L.T(1), TileKind.Terminal);

		Assert.IsTrue(edit.Succeeded);
		Assert.IsFalse(edit.Changed);
		Assert.AreEqual(L.T(1), edit.Tile);
		Assert.AreSame(layout, edit.Layout);
	}

	[TestMethod]
	public void Changing_the_tool_of_a_tile_that_is_not_there_or_to_a_tool_that_does_not_exist_is_refused()
	{
		TileLayout layout = L.Squares();

		LayoutEdit unknown = layout.ChangeKind(L.T(9), TileKind.Files);
		LayoutEdit noSuchTool = layout.ChangeKind(L.T(1), (TileKind)99);

		Assert.AreEqual(LayoutRefusal.UnknownTile, unknown.Refusal);
		Assert.AreEqual(LayoutRefusal.InvalidContent, noSuchTool.Refusal);
		Assert.AreSame(layout, unknown.Layout);
		Assert.AreSame(layout, noSuchTool.Layout);
	}
}
