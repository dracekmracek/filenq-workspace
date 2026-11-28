// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

/// <summary>
/// Long runs of random edits, some of them stale or wrong on purpose, against what must hold after every edit whatever came before: the layout is valid, a refused edit changed nothing, a
/// number is never used twice, the tiles and the dividers cover the area, the text of the layout reads back as the layout, and each kind of edit did what it says and nothing else.
/// The runs are the same every time (a fixed seed for each), and a failure names the seed and the step.
/// </summary>
[TestClass]
public sealed class TileLayoutRandomTests
{
	private const int Runs = 150;
	private const int StepsPerRun = 100;

	private static readonly TileContent[] Contents =
	[
		TileContent.Empty,
		L.Files(),
		L.Files("/srv/www"),
		L.Hosts(),
		L.Terminal(),
		L.Terminal(HostBinding.Linked, "/home"),
		L.Terminal(HostBinding.Pinned(L.HostA)),
		L.Sql(HostBinding.Linked),
		L.Sql(HostBinding.Pinned(L.HostB, L.EndpointA), "orders"),
		TileContent.Of(TileKind.Transfers),
		TileContent.Of(TileKind.RemoteDesktop, HostBinding.Linked),
	];

	private static readonly TileContent[] BadContents =
	[
		TileContent.Of(TileKind.Hosts, HostBinding.Linked),
		TileContent.Of(TileKind.Files, HostBinding.Pinned(Guid.Empty)),
		TileContent.Of(TileKind.Files, HostBinding.None, string.Empty),
		TileContent.Of((TileKind)99),
		L.Terminal(new HostBinding(HostBindingMode.Linked, Guid.Empty, L.EndpointB)),
	];

	private static readonly int[] Sizes = [0, 1, 7, 50, 333, 806, 1920];

	private static TileLayout StartLayout(Random random)
		=> random.Next(5) switch
		{
			0 => TilePresets.OneTile(L.Files()),
			1 => TilePresets.TwoColumns(L.Files(), L.Terminal()),
			2 => L.Squares(),
			3 => TilePresets.Grid(2, 3, [L.Files(), L.Hosts()]),
			_ => TilePresets.TwoRows(L.Hosts(), L.Sql(HostBinding.Linked)),
		};

	private static TileId PickTile(Random random, TileLayout layout)
	{
		int roll = random.Next(100);

		if (roll < 5)
			return new TileId(layout.NextId + random.Next(1, 50));

		if (roll < 8 && layout.Splits.Count > 0)
			return new TileId(layout.Splits[random.Next(layout.Splits.Count)].Id.Value);

		if (roll < 10)
			return new TileId(-random.Next(0, 3));

		return layout.Tiles[random.Next(layout.Tiles.Count)].Id;
	}

	private static SplitId PickSplit(Random random, TileLayout layout)
	{
		int roll = random.Next(100);

		if (roll < 8 || layout.Splits.Count == 0)
			return new SplitId(layout.NextId + random.Next(1, 50));

		if (roll < 12)
			return new SplitId(layout.Tiles[random.Next(layout.Tiles.Count)].Id.Value);

		return layout.Splits[random.Next(layout.Splits.Count)].Id;
	}

	private static TileContent PickContent(Random random)
		=> random.Next(100) < 6 ? BadContents[random.Next(BadContents.Length)] : Contents[random.Next(Contents.Length)];

	private static Dictionary<int, TileContent> Snapshot(TileLayout layout)
		=> layout.Tiles.ToDictionary(t => t.Id.Value, t => t.Content);

	private static string Describe(TileLayout layout)
		=> L.ShapeWithSplitIds(layout) + " focus " + layout.Focused.ToString() + (layout.Zoomed is { } z ? " zoom " + z.ToString() : string.Empty);

	private static void AssertSameContents(TileLayout before, TileLayout after, string context, params int[] except)
	{
		Dictionary<int, TileContent> a = Snapshot(before);
		Dictionary<int, TileContent> b = Snapshot(after);

		foreach (KeyValuePair<int, TileContent> pair in a)
		{
			if (except.Contains(pair.Key) || !b.TryGetValue(pair.Key, out TileContent? content))
				continue;

			Assert.AreEqual(pair.Value, content, $"{context}: the content of tile {pair.Key} changed.");
		}
	}

	[TestMethod]
	public void Whatever_edits_are_made_the_layout_stays_valid_and_each_edit_does_what_it_says_and_nothing_else()
	{
		Dictionary<string, int> done = [];
		Dictionary<string, int> refused = [];
		Dictionary<string, int> unchanged = [];

		for (int run = 0; run < Runs; run++)
		{
			int seed = 7000 + run;
			Random random = new(seed);
			TileLayout layout = StartLayout(random);
			HashSet<int> used = [.. layout.Tiles.Select(t => t.Id.Value), .. layout.Splits.Select(s => s.Id.Value)];

			for (int step = 0; step < StepsPerRun; step++)
			{
				string name = string.Empty;
				TileLayout before = layout;
				LayoutEdit edit = Apply(random, before, ref name);
				string context = $"seed {seed} step {step}: {name} on {Describe(before)}";

				CheckGeneral(before, edit, used, context);
				CheckArrangement(random, edit.Layout, context);

				string key = name[..name.IndexOf('(', StringComparison.Ordinal)];
				Dictionary<string, int> bucket = !edit.Succeeded ? refused : edit.Changed ? done : unchanged;
				bucket[key] = bucket.GetValueOrDefault(key) + 1;

				layout = edit.Layout;
			}
		}

		// The runs are no use if they never reach most of the edits that succeed, or the refusals.
		foreach (string kind in new[] { "Split", "Close", "Swap", "Drop", "Resize", "Equalize", "SetContent", "ChangeKind", "Focus", "FocusNext", "FocusPrevious", "Zoom", "Unzoom", "ToggleZoom" })
			Assert.IsTrue(done.GetValueOrDefault(kind) > 20, $"{kind} was done {done.GetValueOrDefault(kind)} times.");

		foreach (string kind in new[] { "Split", "Close", "Swap", "Drop", "Resize", "SetContent", "ChangeKind", "Focus", "Zoom" })
			Assert.IsTrue(refused.GetValueOrDefault(kind) > 5, $"{kind} was refused {refused.GetValueOrDefault(kind)} times.");

		foreach (string kind in new[] { "Resize", "Equalize", "SetContent", "Focus", "Zoom", "Unzoom" })
			Assert.IsTrue(unchanged.GetValueOrDefault(kind) > 0, $"{kind} found nothing to change {unchanged.GetValueOrDefault(kind)} times.");
	}

	private static LayoutEdit Apply(Random random, TileLayout before, ref string name)
	{
		int roll = random.Next(100);

		if (roll < 15)
		{
			TileId target = PickTile(random, before);
			SplitDirection direction = random.Next(2) == 0 ? SplitDirection.Columns : SplitDirection.Rows;
			TileContent content = PickContent(random);
			bool first = random.Next(2) == 0;
			name = $"Split({target}, {direction}, {content.Kind}, first {first})";
			LayoutEdit edit = before.Split(target, direction, content, first);
			Assert.AreEqual(ExpectedSplit(before, target, content), edit.Refusal, name);

			if (edit.Changed)
				CheckSplit(before, edit, target, direction, content, first, name);

			return edit;
		}

		if (roll < 28)
		{
			TileId target = PickTile(random, before);
			name = $"Close({target})";
			LayoutEdit edit = before.Close(target);
			Assert.AreEqual(ExpectedClose(before, target), edit.Refusal, name);

			if (edit.Changed)
				CheckClose(before, edit, target, name);

			return edit;
		}

		if (roll < 36)
		{
			TileId a = PickTile(random, before);
			TileId b = PickTile(random, before);
			name = $"Swap({a}, {b})";
			LayoutEdit edit = before.Swap(a, b);
			Assert.AreEqual(ExpectedSwap(before, a, b), edit.Refusal, name);

			if (edit.Changed)
				CheckSwap(before, edit, a, b, name);

			return edit;
		}

		if (roll < 48)
		{
			TileId moving = PickTile(random, before);
			TileId target = PickTile(random, before);
			DropZone zone = Enum.GetValues<DropZone>()[random.Next(Enum.GetValues<DropZone>().Length)];
			name = $"Drop({moving}, {target}, {zone})";
			LayoutEdit edit = before.Drop(moving, target, zone);
			Assert.AreEqual(ExpectedDrop(before, moving, target, zone), edit.Refusal, name);

			if (edit.Changed && zone != DropZone.Center)
				CheckDrop(before, edit, moving, name);

			return edit;
		}

		if (roll < 56)
		{
			SplitId split = PickSplit(random, before);
			int share = random.Next(-100, 1100);
			name = $"Resize({split}, {share})";
			LayoutEdit edit = before.Resize(split, share);
			Assert.AreEqual(before.Find(split) is null ? LayoutRefusal.UnknownSplit : LayoutRefusal.None, edit.Refusal, name);

			if (edit.Changed)
				CheckResize(before, edit, split, share, name);

			return edit;
		}

		if (roll < 60)
		{
			name = "Equalize()";
			LayoutEdit edit = before.Equalize();
			Assert.AreEqual(LayoutRefusal.None, edit.Refusal, name);
			Assert.IsFalse(edit.Layout.Equalize().Changed, $"{name}: equalizing is not idempotent.");
			Assert.AreEqual(before.Focused, edit.Layout.Focused);
			AssertSameContents(before, edit.Layout, name);
			return edit;
		}

		if (roll < 68)
		{
			TileId target = PickTile(random, before);
			TileContent content = PickContent(random);
			name = $"SetContent({target}, {content.Kind})";
			LayoutEdit edit = before.SetContent(target, content);
			Assert.AreEqual(ExpectedSetContent(before, target, content), edit.Refusal, name);

			if (edit.Changed)
			{
				Assert.AreEqual(content, edit.Layout.Find(target)!.Content, name);
				Assert.AreEqual(before.Root.GetType(), edit.Layout.Root.GetType());
				AssertSameContents(before, edit.Layout, name, target.Value);
				Assert.AreEqual(L.ShapeWithSplitIds(before), L.ShapeWithSplitIds(edit.Layout), name);
			}

			return edit;
		}

		if (roll < 74)
		{
			TileId target = PickTile(random, before);
			TileKind kind = (TileKind)random.Next(0, 8);
			name = $"ChangeKind({target}, {(int)kind})";
			LayoutEdit edit = before.ChangeKind(target, kind);
			Assert.AreEqual(ExpectedChangeKind(before, target, kind), edit.Refusal, name);

			if (edit.Changed)
			{
				Assert.AreEqual(before.Find(target)!.Content.WithKind(kind), edit.Layout.Find(target)!.Content, name);
				AssertSameContents(before, edit.Layout, name, target.Value);
			}

			return edit;
		}

		if (roll < 80)
		{
			TileId target = PickTile(random, before);
			name = $"Focus({target})";
			LayoutEdit edit = before.Focus(target);
			Assert.AreEqual(before.Contains(target) ? LayoutRefusal.None : LayoutRefusal.UnknownTile, edit.Refusal, name);
			CheckOnlyFocusAndZoom(before, edit, name);
			return edit;
		}

		if (roll < 84)
		{
			name = "FocusNext()";
			LayoutEdit edit = before.FocusNext();
			Assert.AreEqual(LayoutRefusal.None, edit.Refusal, name);
			CheckOnlyFocusAndZoom(before, edit, name);
			return edit;
		}

		if (roll < 88)
		{
			name = "FocusPrevious()";
			LayoutEdit edit = before.FocusPrevious();
			Assert.AreEqual(LayoutRefusal.None, edit.Refusal, name);
			CheckOnlyFocusAndZoom(before, edit, name);
			return edit;
		}

		if (roll < 92)
		{
			TileId target = PickTile(random, before);
			name = $"Zoom({target})";
			LayoutEdit edit = before.Zoom(target);
			Assert.AreEqual(ExpectedZoom(before, target), edit.Refusal, name);
			CheckOnlyFocusAndZoom(before, edit, name);
			return edit;
		}

		if (roll < 94)
		{
			name = "Unzoom()";
			LayoutEdit edit = before.Unzoom();
			Assert.AreEqual(LayoutRefusal.None, edit.Refusal, name);
			CheckOnlyFocusAndZoom(before, edit, name);
			return edit;
		}

		name = "ToggleZoom()";
		LayoutEdit toggled = before.ToggleZoom();
		Assert.AreEqual(before.Zoomed is null && before.TileCount == 1 ? LayoutRefusal.OnlyOneTile : LayoutRefusal.None, toggled.Refusal, name);
		CheckOnlyFocusAndZoom(before, toggled, name);
		return toggled;
	}

	// What each edit must answer, worked out from the rules that the documents give and not from the code that carries the edits out: an edit that is refused although it could be carried
	// out, or carried out although a rule forbids it, or refused for another reason than the first rule that it breaks, fails the run.
	private static int SplitsAbove(LayoutNode node, TileId id, int depth = 0)
		=> node switch
		{
			TileNode tile => tile.Id == id ? depth : -1,
			SplitNode split => Math.Max(SplitsAbove(split.First, id, depth + 1), SplitsAbove(split.Second, id, depth + 1)),
			_ => -1,
		};

	private static LayoutRefusal ExpectedSplit(TileLayout before, TileId target, TileContent content)
	{
		int above = SplitsAbove(before.Root, target);

		if (above < 0)
			return LayoutRefusal.UnknownTile;

		if (content.FindProblem() is not null)
			return LayoutRefusal.InvalidContent;

		if (before.TileCount >= TileLimits.MaxTiles)
			return LayoutRefusal.TileLimit;

		return above + 1 > TileLimits.MaxDepth ? LayoutRefusal.DepthLimit : LayoutRefusal.None;
	}

	private static LayoutRefusal ExpectedClose(TileLayout before, TileId target)
		=> !before.Contains(target) ? LayoutRefusal.UnknownTile : before.TileCount == 1 ? LayoutRefusal.OnlyOneTile : LayoutRefusal.None;

	private static LayoutRefusal ExpectedSwap(TileLayout before, TileId a, TileId b)
		=> !before.Contains(a) || !before.Contains(b) ? LayoutRefusal.UnknownTile : a == b ? LayoutRefusal.SameTile : LayoutRefusal.None;

	private static LayoutRefusal ExpectedDrop(TileLayout before, TileId moving, TileId target, DropZone zone)
	{
		if (zone == DropZone.Center)
			return ExpectedSwap(before, moving, target);

		if (!before.Contains(moving) || !before.Contains(target))
			return LayoutRefusal.UnknownTile;

		if (moving == target)
			return LayoutRefusal.SameTile;

		// The dropped tile goes beside the target in the layout that is left when it has been taken away from its place, one split deeper than the target is there.
		int above = SplitsAbove(before.Close(moving).Layout.Root, target);

		return above + 1 > TileLimits.MaxDepth ? LayoutRefusal.DepthLimit : LayoutRefusal.None;
	}

	private static LayoutRefusal ExpectedSetContent(TileLayout before, TileId target, TileContent content)
		=> !before.Contains(target) ? LayoutRefusal.UnknownTile : content.FindProblem() is not null ? LayoutRefusal.InvalidContent : LayoutRefusal.None;

	private static LayoutRefusal ExpectedChangeKind(TileLayout before, TileId target, TileKind kind)
	{
		if (before.Find(target) is not { } node)
			return LayoutRefusal.UnknownTile;

		if (node.Content.Kind == kind)
			return LayoutRefusal.None;

		return node.Content.WithKind(kind).FindProblem() is not null ? LayoutRefusal.InvalidContent : LayoutRefusal.None;
	}

	private static LayoutRefusal ExpectedZoom(TileLayout before, TileId target)
		=> !before.Contains(target) ? LayoutRefusal.UnknownTile : before.TileCount == 1 ? LayoutRefusal.OnlyOneTile : LayoutRefusal.None;

	private static void CheckSplit(TileLayout before, LayoutEdit edit, TileId target, SplitDirection direction, TileContent content, bool newFirst, string name)
	{
		TileLayout after = edit.Layout;
		TileId created = new(before.NextId);

		Assert.AreEqual(before.TileCount + 1, after.TileCount, name);
		Assert.AreEqual(created, edit.Tile, name);
		Assert.AreEqual(created, after.Focused, name);
		Assert.AreEqual(content, after.Find(created)!.Content, name);
		Assert.AreEqual(before.NextId + 2, after.NextId, name);
		Assert.IsNull(after.Zoomed, name);
		AssertSameContents(before, after, name);

		SplitNode split = after.Splits.Single(s => before.Splits.All(b => b.Id != s.Id) && (HoldsTile(s.First, created) || HoldsTile(s.Second, created)));
		Assert.AreEqual(direction, split.Direction, name);
		Assert.AreEqual(500, split.FirstShare, name);
		Assert.AreEqual(newFirst ? created : target, ((TileNode)split.First).Id, name);
		Assert.AreEqual(newFirst ? target : created, ((TileNode)split.Second).Id, name);

		Assert.AreEqual(before.Root, after.Close(created).Layout.Root, $"{name}: closing the new tile does not give the tree back.");
	}

	private static bool HoldsTile(LayoutNode node, TileId id)
		=> node is TileNode tile && tile.Id == id;

	private static void CheckClose(TileLayout before, LayoutEdit edit, TileId target, string name)
	{
		TileLayout after = edit.Layout;

		Assert.AreEqual(before.TileCount - 1, after.TileCount, name);
		Assert.IsFalse(after.Contains(target), name);
		Assert.AreEqual(before.NextId, after.NextId, name);
		Assert.IsNull(after.Zoomed, name);
		Assert.IsTrue(after.Contains(after.Focused), name);
		Assert.AreEqual(after.Focused, edit.Tile, name);
		AssertSameContents(before, after, name, target.Value);

		if (before.Focused != target)
			Assert.AreEqual(before.Focused, after.Focused, name);

		Assert.AreEqual(before.Splits.Count - 1, after.Splits.Count, name);
	}

	private static void CheckSwap(TileLayout before, LayoutEdit edit, TileId a, TileId b, string name)
	{
		TileLayout after = edit.Layout;

		CollectionAssert.AreEquivalent(before.Tiles.Select(t => t.Id).ToArray(), after.Tiles.Select(t => t.Id).ToArray(), name);
		AssertSameContents(before, after, name);
		Assert.AreEqual(before.Focused, after.Focused, name);
		Assert.AreEqual(before.NextId, after.NextId, name);
		Assert.AreEqual(before.Splits.Count, after.Splits.Count, name);
		Assert.AreEqual(before with { Zoomed = null }, after.Swap(a, b).Layout, $"{name}: swapping again does not give the layout back.");

		for (int i = 0; i < before.Splits.Count; i++)
		{
			Assert.AreEqual(before.Splits[i].Id, after.Splits[i].Id, name);
			Assert.AreEqual(before.Splits[i].FirstShare, after.Splits[i].FirstShare, name);
			Assert.AreEqual(before.Splits[i].Direction, after.Splits[i].Direction, name);
		}
	}

	private static void CheckDrop(TileLayout before, LayoutEdit edit, TileId moving, string name)
	{
		TileLayout after = edit.Layout;

		CollectionAssert.AreEquivalent(before.Tiles.Select(t => t.Id).ToArray(), after.Tiles.Select(t => t.Id).ToArray(), name);
		AssertSameContents(before, after, name);
		Assert.AreEqual(moving, after.Focused, name);
		Assert.AreEqual(moving, edit.Tile, name);
		Assert.AreEqual(before.NextId + 1, after.NextId, name);
		Assert.IsNull(after.Zoomed, name);
		Assert.AreEqual(before.Splits.Count, after.Splits.Count, name);
	}

	private static void CheckResize(TileLayout before, LayoutEdit edit, SplitId split, int share, string name)
	{
		TileLayout after = edit.Layout;
		int expected = Math.Clamp(share, TileLimits.MinShare, TileLimits.MaxShare);

		Assert.AreEqual(expected, after.Find(split)!.FirstShare, name);
		Assert.AreEqual(before.Splits.Count, after.Splits.Count, name);

		for (int i = 0; i < before.Splits.Count; i++)
		{
			Assert.AreEqual(before.Splits[i].Id, after.Splits[i].Id, name);

			if (before.Splits[i].Id != split)
				Assert.AreEqual(before.Splits[i].FirstShare, after.Splits[i].FirstShare, name);
		}

		CollectionAssert.AreEqual(before.Tiles.Select(t => t.Id).ToArray(), after.Tiles.Select(t => t.Id).ToArray(), name);
		Assert.AreEqual(before.Zoomed, after.Zoomed, name);
		Assert.AreEqual(before.Focused, after.Focused, name);
	}

	private static void CheckOnlyFocusAndZoom(TileLayout before, LayoutEdit edit, string name)
	{
		if (!edit.Succeeded)
			return;

		Assert.AreEqual(before.Root, edit.Layout.Root, name);
		Assert.AreEqual(before.NextId, edit.Layout.NextId, name);

		if (edit.Layout.Zoomed is { } zoomed)
			Assert.AreEqual(edit.Layout.Focused, zoomed, name);
	}

	private static void CheckGeneral(TileLayout before, LayoutEdit edit, HashSet<int> used, string context)
	{
		TileLayout after = edit.Layout;

		if (!edit.Succeeded)
		{
			Assert.AreSame(before, after, context);
			Assert.IsFalse(edit.Changed, context);
			Assert.IsNull(edit.Tile, context);
			Assert.AreNotEqual(LayoutRefusal.None, edit.Refusal, context);
			return;
		}

		if (!edit.Changed)
			Assert.AreSame(before, after, context);
		else
			Assert.AreNotEqual(before, after, context);

		L.AssertValid(after, context);
		Assert.IsTrue(after.NextId >= before.NextId, context);
		Assert.IsTrue(after.TileCount >= 1 && after.TileCount <= TileLimits.MaxTiles, context);
		Assert.IsTrue(after.Depth <= TileLimits.MaxDepth, context);

		HashSet<int> beforeTiles = [.. before.Tiles.Select(t => t.Id.Value)];
		HashSet<int> beforeSplits = [.. before.Splits.Select(s => s.Id.Value)];

		foreach (int id in after.Tiles.Select(t => t.Id.Value).Where(id => !beforeTiles.Contains(id)).Concat(after.Splits.Select(s => s.Id.Value).Where(id => !beforeSplits.Contains(id))))
		{
			Assert.IsTrue(id >= before.NextId, $"{context}: the number {id} is new but is below {before.NextId}.");
			Assert.IsTrue(used.Add(id), $"{context}: the number {id} was used before.");
		}

		if (edit.Changed)
		{
			LayoutReadResult read = TileLayoutJson.Read(TileLayoutJson.Write(after));
			Assert.AreEqual(LayoutReadStatus.Ok, read.Status, context);
			Assert.AreEqual(after, read.Layout, context);
		}
	}

	private static void CheckArrangement(Random random, TileLayout layout, string context)
	{
		int width = Sizes[random.Next(Sizes.Length)];
		int height = Sizes[random.Next(Sizes.Length)];

		Arrangement arrangement = TileArranger.Arrange(layout, width, height);
		L.AssertCovers(arrangement, layout);
		Assert.AreEqual(layout.Zoomed, arrangement.Zoomed, context);

		for (int i = 0; i < 12 && width > 0 && height > 0; i++)
		{
			int x = random.Next(-2, width + 2);
			int y = random.Next(-2, height + 2);
			TileId? tile = arrangement.TileAt(x, y);
			DropTarget? target = arrangement.DropTargetAt(x, y);

			Assert.AreEqual(tile, target?.Tile, $"{context}: the tile and the drop target at ({x}, {y}) differ.");

			if (tile is { } id)
			{
				Assert.IsTrue(arrangement.Find(id)!.Value.Bounds.Contains(x, y), context);
				Assert.IsTrue(arrangement.Find(id)!.Value.Visible, context);
			}
			else
			{
				bool inside = x >= 0 && y >= 0 && x < width && y < height;
				bool inDivider = arrangement.Dividers.Any(d => d.Bounds.Contains(x, y));
				Assert.AreEqual(inside, inDivider, $"{context}: ({x}, {y}) is {(inside ? "inside" : "outside")} the area, with no tile there, and {(inDivider ? "in" : "not in")} a divider.");
			}
		}
	}

	[TestMethod]
	public void The_arrow_keys_reach_every_tile_from_every_tile_in_the_layouts_that_the_edits_make()
	{
		const int Width = 1600;
		const int Height = 1000;
		int checkedLayouts = 0;

		for (int run = 0; run < Runs; run++)
		{
			Random random = new(9000 + run);
			TileLayout layout = StartLayout(random);

			for (int step = 0; step < StepsPerRun; step++)
			{
				string name = string.Empty;
				layout = Apply(random, layout, ref name).Layout with { Zoomed = null };

				if (step % 4 != 0)
					continue;

				checkedLayouts++;
				CheckNeighbours(layout, Width, Height);
			}
		}

		Assert.IsTrue(checkedLayouts > 1000);
	}

	private static void CheckNeighbours(TileLayout layout, int width, int height)
	{
		Arrangement arrangement = TileArranger.Arrange(layout, width, height);
		Dictionary<int, HashSet<int>> reach = layout.Tiles.ToDictionary(t => t.Id.Value, _ => new HashSet<int>());

		foreach (TileNode tile in layout.Tiles)
		{
			foreach (FocusDirection direction in Enum.GetValues<FocusDirection>())
			{
				TileId? neighbour = TileArranger.Neighbor(layout, tile.Id, direction, width, height);

				if (neighbour is not { } other)
					continue;

				Assert.AreNotEqual(tile.Id, other, "A tile is not its own neighbour.");

				TileRect from = arrangement.Find(tile.Id)!.Value.Bounds;
				TileRect to = arrangement.Find(other)!.Value.Bounds;
				bool sideOk = direction switch
				{
					FocusDirection.Left => to.Right <= from.X,
					FocusDirection.Right => to.X >= from.Right,
					FocusDirection.Up => to.Bottom <= from.Y,
					_ => to.Y >= from.Bottom,
				};
				bool overlaps = direction is FocusDirection.Left or FocusDirection.Right
					? Math.Min(to.Bottom, from.Bottom) > Math.Max(to.Y, from.Y)
					: Math.Min(to.Right, from.Right) > Math.Max(to.X, from.X);

				Assert.IsTrue(sideOk && overlaps, $"{direction} from {tile.Id} gave {other}, which is not on that side and next to it, in {L.ShapeWithSplitIds(layout)}.");
				reach[tile.Id.Value].Add(other.Value);
			}
		}

		foreach (TileNode start in layout.Tiles)
		{
			HashSet<int> seen = [start.Id.Value];
			Queue<int> queue = new([start.Id.Value]);

			while (queue.TryDequeue(out int current))
			{
				foreach (int next in reach[current])
				{
					if (seen.Add(next))
						queue.Enqueue(next);
				}
			}

			Assert.AreEqual(layout.TileCount, seen.Count, $"The arrow keys reach {seen.Count} of {layout.TileCount} tiles from {start.Id}, in {L.ShapeWithSplitIds(layout)}.");
		}
	}
}
