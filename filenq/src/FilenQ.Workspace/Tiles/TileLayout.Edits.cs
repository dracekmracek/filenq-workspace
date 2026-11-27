// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Workspace.Tiles;

// The edits of a layout. Each returns a LayoutEdit with the new layout; a layout that is edited is never changed. An edit that cannot be carried out is refused with
// a reason and leaves the layout as it was, so a window can pass on whatever a person did without checking first, and a stale tile identity is a refusal, not a fault.
public sealed partial record TileLayout
{
	/// <summary>
	/// Divides a tile in two: the tile keeps half of its space and a new tile with <paramref name="content"/> gets the other half. The new tile takes the focus.
	/// </summary>
	/// <param name="target">The tile to divide.</param>
	/// <param name="direction">Whether the new tile is beside the target (<see cref="SplitDirection.Columns"/>) or above or below it (<see cref="SplitDirection.Rows"/>).</param>
	/// <param name="content">What the new tile shows.</param>
	/// <param name="newTileFirst">The new tile is left of, or above, the target instead of right of, or below, it.</param>
	public LayoutEdit Split(TileId target, SplitDirection direction, TileContent content, bool newTileFirst = false)
	{
		ArgumentNullException.ThrowIfNull(content);
		RequireDefined(direction);

		if (Find(target) is null)
			return LayoutEdit.Refused(this, LayoutRefusal.UnknownTile);

		if (content.FindProblem() is not null)
			return LayoutEdit.Refused(this, LayoutRefusal.InvalidContent);

		if (TileCount >= TileLimits.MaxTiles)
			return LayoutEdit.Refused(this, LayoutRefusal.TileLimit);

		if (TreeOps.DepthOf(Root, target) + 1 > TileLimits.MaxDepth)
			return LayoutEdit.Refused(this, LayoutRefusal.DepthLimit);

		TileId newTile = new(NextId);
		SplitId newSplit = new(NextId + 1);
		TileNode created = new(newTile, content);

		LayoutNode root = TreeOps.ReplaceTile(
			Root,
			target,
			existing => new SplitNode(newSplit, direction, TileLimits.DefaultShare, newTileFirst ? created : existing, newTileFirst ? existing : created));

		return LayoutEdit.Done(this with { Root = root, Focused = newTile, Zoomed = null, NextId = NextId + 2 }, newTile);
	}

	/// <summary>
	/// Takes a tile away: the other side of its split takes the whole space. When the tile had the focus, the tile that is next to its place takes it. The last tile is not closed.
	/// </summary>
	public LayoutEdit Close(TileId tile)
	{
		if (Find(tile) is null)
			return LayoutEdit.Refused(this, LayoutRefusal.UnknownTile);

		if (TileCount == 1)
			return LayoutEdit.Refused(this, LayoutRefusal.OnlyOneTile);

		if (!TreeOps.TryRemove(Root, tile, out LayoutNode root, out TileNode nearest))
			return LayoutEdit.Refused(this, LayoutRefusal.UnknownTile);

		TileId focus = Focused == tile ? nearest.Id : Focused;
		return LayoutEdit.Done(this with { Root = root, Focused = focus, Zoomed = null }, focus);
	}

	/// <summary>Puts two tiles in each other's place. Each keeps its identity, its content and its view; the focus stays with the tile that had it.</summary>
	public LayoutEdit Swap(TileId first, TileId second)
	{
		TileNode? a = Find(first);
		TileNode? b = Find(second);

		if (a is null || b is null)
			return LayoutEdit.Refused(this, LayoutRefusal.UnknownTile);

		if (first == second)
			return LayoutEdit.Refused(this, LayoutRefusal.SameTile);

		LayoutNode root = TreeOps.MapTiles(Root, tile => tile.Id == first ? b : tile.Id == second ? a : tile);
		return LayoutEdit.Done(this with { Root = root, Zoomed = null }, first);
	}

	/// <summary>
	/// Drops one tile on another, as a person does by dragging its header. On the middle the two change places; on an edge the dropped tile leaves its place, its neighbour takes the space,
	/// and it goes beside the target on that edge, which gives up half its space. The dropped tile keeps its identity and its content, and takes the focus.
	/// </summary>
	public LayoutEdit Drop(TileId moving, TileId target, DropZone zone)
	{
		if (!Enum.IsDefined(zone))
			throw new ArgumentOutOfRangeException(nameof(zone), zone, "Not a zone of a tile.");

		if (zone == DropZone.Center)
			return Swap(moving, target);

		TileNode? movingNode = Find(moving);

		if (movingNode is null || Find(target) is null)
			return LayoutEdit.Refused(this, LayoutRefusal.UnknownTile);

		if (moving == target)
			return LayoutEdit.Refused(this, LayoutRefusal.SameTile);

		if (!TreeOps.TryRemove(Root, moving, out LayoutNode rest, out _))
			return LayoutEdit.Refused(this, LayoutRefusal.UnknownTile);

		SplitDirection direction = zone is DropZone.Left or DropZone.Right ? SplitDirection.Columns : SplitDirection.Rows;
		bool movingFirst = zone is DropZone.Left or DropZone.Top;
		SplitId newSplit = new(NextId);

		LayoutNode root = TreeOps.ReplaceTile(
			rest,
			target,
			existing => new SplitNode(newSplit, direction, TileLimits.DefaultShare, movingFirst ? movingNode : existing, movingFirst ? existing : movingNode));

		if (TreeOps.Depth(root) > TileLimits.MaxDepth)
			return LayoutEdit.Refused(this, LayoutRefusal.DepthLimit);

		return LayoutEdit.Done(this with { Root = root, Focused = moving, Zoomed = null, NextId = NextId + 1 }, moving);
	}

	/// <summary>
	/// Moves a divider: the first side of the split gets <paramref name="share"/> thousandths of the space. A share outside <see cref="TileLimits.MinShare"/> to
	/// <see cref="TileLimits.MaxShare"/> is brought into it, so that dragging a divider past the end puts it at the end.
	/// </summary>
	public LayoutEdit Resize(SplitId split, int share)
	{
		SplitNode? node = Find(split);

		if (node is null)
			return LayoutEdit.Refused(this, LayoutRefusal.UnknownSplit);

		int clamped = Math.Clamp(share, TileLimits.MinShare, TileLimits.MaxShare);

		if (clamped == node.FirstShare)
			return LayoutEdit.Unchanged(this);

		LayoutNode root = TreeOps.ReplaceSplit(Root, split, existing => existing with { FirstShare = clamped });
		return LayoutEdit.Done(this with { Root = root }, null);
	}

	/// <summary>
	/// Gives every column the same width and every row the same height: each divider is set so that the two sides get space in proportion to the columns, or the rows,
	/// that they span. Tiles that are alone in a row or a column are not stretched to match the others.
	/// </summary>
	public LayoutEdit Equalize()
	{
		LayoutNode root = TreeOps.MapSplits(
			Root,
			split =>
			{
				int first = TreeOps.AxisCount(split.First, split.Direction);
				int second = TreeOps.AxisCount(split.Second, split.Direction);
				int share = Math.Clamp((int)(((long)TileLimits.ShareScale * first + (first + second) / 2) / (first + second)), TileLimits.MinShare, TileLimits.MaxShare);

				return split with { FirstShare = share };
			});

		if (root.Equals(Root))
			return LayoutEdit.Unchanged(this);

		return LayoutEdit.Done(this with { Root = root, Zoomed = null }, null);
	}

	/// <summary>Gives a tile another content: another tool, another host, another place.</summary>
	public LayoutEdit SetContent(TileId tile, TileContent content)
	{
		ArgumentNullException.ThrowIfNull(content);

		TileNode? node = Find(tile);

		if (node is null)
			return LayoutEdit.Refused(this, LayoutRefusal.UnknownTile);

		if (content.FindProblem() is not null)
			return LayoutEdit.Refused(this, LayoutRefusal.InvalidContent);

		if (node.Content == content)
			return LayoutEdit.Unchanged(this, tile);

		LayoutNode root = TreeOps.ReplaceTile(Root, tile, existing => existing with { Content = content });
		return LayoutEdit.Done(this with { Root = root }, tile);
	}

	/// <summary>Gives a tile another tool (<see cref="TileContent.WithKind"/>): its host stays when the tool can use one, its place does not. The same tool changes nothing.</summary>
	public LayoutEdit ChangeKind(TileId tile, TileKind kind)
	{
		TileNode? node = Find(tile);

		if (node is null)
			return LayoutEdit.Refused(this, LayoutRefusal.UnknownTile);

		if (node.Content.Kind == kind)
			return LayoutEdit.Unchanged(this, tile);

		return SetContent(tile, node.Content.WithKind(kind));
	}

	/// <summary>Moves the focus to a tile. While a tile is zoomed, the zoom goes with the focus.</summary>
	public LayoutEdit Focus(TileId tile)
	{
		if (Find(tile) is null)
			return LayoutEdit.Refused(this, LayoutRefusal.UnknownTile);

		if (Focused == tile)
			return LayoutEdit.Unchanged(this, tile);

		return LayoutEdit.Done(this with { Focused = tile, Zoomed = Zoomed is null ? null : tile }, tile);
	}

	/// <summary>Moves the focus to the next tile in reading order, and from the last to the first.</summary>
	public LayoutEdit FocusNext()
		=> FocusBy(1);

	/// <summary>Moves the focus to the previous tile in reading order, and from the first to the last.</summary>
	public LayoutEdit FocusPrevious()
		=> FocusBy(-1);

	/// <summary>Shows a tile alone, filling the screen, and gives it the focus. A layout of one tile has nothing to zoom.</summary>
	public LayoutEdit Zoom(TileId tile)
	{
		if (Find(tile) is null)
			return LayoutEdit.Refused(this, LayoutRefusal.UnknownTile);

		if (TileCount == 1)
			return LayoutEdit.Refused(this, LayoutRefusal.OnlyOneTile);

		if (Zoomed == tile && Focused == tile)
			return LayoutEdit.Unchanged(this, tile);

		return LayoutEdit.Done(this with { Focused = tile, Zoomed = tile }, tile);
	}

	/// <summary>Shows all the tiles again.</summary>
	public LayoutEdit Unzoom()
		=> Zoomed is null ? LayoutEdit.Unchanged(this, Focused) : LayoutEdit.Done(this with { Zoomed = null }, Focused);

	/// <summary>Zooms the focused tile, or shows all the tiles again when one is zoomed.</summary>
	public LayoutEdit ToggleZoom()
		=> Zoomed is null ? Zoom(Focused) : Unzoom();

	private LayoutEdit FocusBy(int step)
	{
		IReadOnlyList<TileNode> tiles = Tiles;
		int index = 0;

		for (int i = 0; i < tiles.Count; i++)
		{
			if (tiles[i].Id == Focused)
			{
				index = i;
				break;
			}
		}

		return Focus(tiles[(index + step + tiles.Count) % tiles.Count].Id);
	}

	private static void RequireDefined(SplitDirection direction)
	{
		if (!Enum.IsDefined(direction))
			throw new ArgumentOutOfRangeException(nameof(direction), direction, "Not a direction of a split.");
	}
}
