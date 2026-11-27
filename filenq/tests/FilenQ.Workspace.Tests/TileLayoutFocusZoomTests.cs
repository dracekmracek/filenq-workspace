// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

[TestClass]
public sealed class TileLayoutFocusZoomTests
{
	[TestMethod]
	public void Focusing_a_tile_moves_the_focus_to_it()
	{
		TileLayout layout = L.Squares();

		LayoutEdit edit = layout.Focus(L.T(3));

		Assert.IsTrue(edit.Succeeded);
		Assert.IsTrue(edit.Changed);
		Assert.AreEqual(L.T(3), edit.Tile);
		Assert.AreEqual(L.T(3), edit.Layout.Focused);
		Assert.IsNull(edit.Layout.Zoomed);
		Assert.AreEqual(L.Shape(layout), L.Shape(edit.Layout));
		Assert.AreEqual(layout.NextId, edit.Layout.NextId);
		L.AssertValid(edit.Layout);
	}

	[TestMethod]
	public void Focusing_the_tile_that_has_the_focus_changes_nothing()
	{
		TileLayout layout = L.Squares();

		LayoutEdit edit = layout.Focus(L.T(1));

		Assert.IsTrue(edit.Succeeded);
		Assert.IsFalse(edit.Changed);
		Assert.AreEqual(L.T(1), edit.Tile);
		Assert.AreSame(layout, edit.Layout);
	}

	[TestMethod]
	public void Focusing_a_tile_that_is_not_there_is_refused()
	{
		TileLayout layout = L.Squares();

		LayoutEdit edit = layout.Focus(L.T(9));

		Assert.AreEqual(LayoutRefusal.UnknownTile, edit.Refusal);
		Assert.AreSame(layout, edit.Layout);
		Assert.IsNull(edit.Tile);
	}

	[TestMethod]
	public void The_zoom_goes_with_the_focus()
	{
		TileLayout zoomed = L.Squares().Zoom(L.T(1)).Layout;

		LayoutEdit edit = zoomed.Focus(L.T(3));

		Assert.AreEqual(L.T(3), edit.Layout.Focused);
		Assert.AreEqual(L.T(3), edit.Layout.Zoomed);
		L.AssertValid(edit.Layout);
	}

	[TestMethod]
	public void The_focus_moves_through_the_tiles_in_reading_order_and_round_again()
	{
		TileLayout layout = L.Squares();
		List<int> forward = [];
		List<int> backward = [];

		for (int i = 0; i < 5; i++)
		{
			layout = layout.FocusNext().Layout;
			forward.Add(layout.Focused.Value);
		}

		for (int i = 0; i < 5; i++)
		{
			layout = layout.FocusPrevious().Layout;
			backward.Add(layout.Focused.Value);
		}

		CollectionAssert.AreEqual(new[] { 2, 3, 4, 1, 2 }, forward);
		CollectionAssert.AreEqual(new[] { 1, 4, 3, 2, 1 }, backward);
	}

	[TestMethod]
	public void Reading_order_is_not_the_order_of_the_numbers()
	{
		TileLayout layout = L.Parse("C500(3 R500(1 2))", focused: 3);

		TileLayout next = layout.FocusNext().Layout;
		TileLayout nextAgain = next.FocusNext().Layout;
		TileLayout last = nextAgain.FocusNext().Layout;
		TileLayout previous = layout.FocusPrevious().Layout;

		Assert.AreEqual(L.T(1), next.Focused);
		Assert.AreEqual(L.T(2), nextAgain.Focused);
		Assert.AreEqual(L.T(3), last.Focused);
		Assert.AreEqual(L.T(2), previous.Focused);
	}

	[TestMethod]
	public void A_layout_of_one_tile_has_nowhere_to_move_the_focus_to()
	{
		TileLayout one = TilePresets.OneTile(L.Files());

		LayoutEdit next = one.FocusNext();
		LayoutEdit previous = one.FocusPrevious();

		Assert.IsTrue(next.Succeeded);
		Assert.IsFalse(next.Changed);
		Assert.AreSame(one, next.Layout);
		Assert.IsTrue(previous.Succeeded);
		Assert.IsFalse(previous.Changed);
		Assert.AreSame(one, previous.Layout);
	}

	[TestMethod]
	public void Moving_the_focus_on_moves_the_zoom_with_it()
	{
		TileLayout zoomed = L.Squares().Zoom(L.T(4)).Layout;

		TileLayout next = zoomed.FocusNext().Layout;
		TileLayout previous = zoomed.FocusPrevious().Layout;

		Assert.AreEqual(L.T(1), next.Zoomed);
		Assert.AreEqual(L.T(3), previous.Zoomed);
	}

	[TestMethod]
	public void Zooming_a_tile_shows_it_alone_and_gives_it_the_focus()
	{
		TileLayout layout = L.Squares();

		LayoutEdit edit = layout.Zoom(L.T(2));

		Assert.IsTrue(edit.Succeeded);
		Assert.IsTrue(edit.Changed);
		Assert.AreEqual(L.T(2), edit.Tile);
		Assert.AreEqual(L.T(2), edit.Layout.Focused);
		Assert.AreEqual(L.T(2), edit.Layout.Zoomed);
		Assert.AreEqual(L.Shape(layout), L.Shape(edit.Layout), "A zoom does not change the arrangement that comes back.");
		L.AssertValid(edit.Layout);
	}

	[TestMethod]
	public void Zooming_another_tile_while_one_is_zoomed_moves_the_zoom_and_zooming_the_same_one_changes_nothing()
	{
		TileLayout zoomed = L.Squares().Zoom(L.T(2)).Layout;

		LayoutEdit moved = zoomed.Zoom(L.T(4));
		LayoutEdit same = zoomed.Zoom(L.T(2));

		Assert.AreEqual(L.T(4), moved.Layout.Zoomed);
		Assert.AreEqual(L.T(4), moved.Layout.Focused);
		Assert.IsTrue(same.Succeeded);
		Assert.IsFalse(same.Changed);
		Assert.AreSame(zoomed, same.Layout);
	}

	[TestMethod]
	public void Zooming_a_focused_tile_that_is_not_zoomed_zooms_it()
	{
		TileLayout layout = L.Squares();

		LayoutEdit edit = layout.Zoom(layout.Focused);

		Assert.IsTrue(edit.Changed);
		Assert.AreEqual(layout.Focused, edit.Layout.Zoomed);
	}

	[TestMethod]
	public void Zooming_the_only_tile_or_a_tile_that_is_not_there_is_refused()
	{
		TileLayout one = TilePresets.OneTile(L.Files());
		TileLayout layout = L.Squares();

		Assert.AreEqual(LayoutRefusal.OnlyOneTile, one.Zoom(L.T(1)).Refusal);
		Assert.AreEqual(LayoutRefusal.UnknownTile, one.Zoom(L.T(2)).Refusal);
		Assert.AreEqual(LayoutRefusal.UnknownTile, layout.Zoom(L.T(9)).Refusal);
		Assert.AreSame(one, one.Zoom(L.T(1)).Layout);
		Assert.AreSame(layout, layout.Zoom(L.T(9)).Layout);
	}

	[TestMethod]
	public void Showing_all_the_tiles_again_ends_the_zoom_and_changes_nothing_when_none_is_zoomed()
	{
		TileLayout layout = L.Squares();
		TileLayout zoomed = layout.Zoom(L.T(3)).Layout;

		LayoutEdit unzoomed = zoomed.Unzoom();
		LayoutEdit notZoomed = layout.Unzoom();

		Assert.IsTrue(unzoomed.Changed);
		Assert.IsNull(unzoomed.Layout.Zoomed);
		Assert.AreEqual(L.T(3), unzoomed.Layout.Focused);
		Assert.AreEqual(L.T(3), unzoomed.Tile);
		Assert.IsTrue(notZoomed.Succeeded);
		Assert.IsFalse(notZoomed.Changed);
		Assert.AreEqual(layout.Focused, notZoomed.Tile);
		Assert.AreSame(layout, notZoomed.Layout);
	}

	[TestMethod]
	public void Toggling_zooms_the_focused_tile_and_toggling_again_gives_the_layout_back()
	{
		TileLayout layout = L.Squares().Focus(L.T(3)).Layout;

		LayoutEdit zoomed = layout.ToggleZoom();
		LayoutEdit back = zoomed.Layout.ToggleZoom();

		Assert.AreEqual(L.T(3), zoomed.Layout.Zoomed);
		Assert.AreEqual(layout, back.Layout);
	}

	[TestMethod]
	public void Toggling_the_zoom_of_the_only_tile_is_refused()
	{
		TileLayout one = TilePresets.OneTile(L.Files());

		Assert.AreEqual(LayoutRefusal.OnlyOneTile, one.ToggleZoom().Refusal);
	}
}
