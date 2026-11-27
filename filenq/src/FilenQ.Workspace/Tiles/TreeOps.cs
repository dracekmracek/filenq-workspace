// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Workspace.Tiles;

/// <summary>Walks and rebuilds the tree of a layout. A layout is bounded (<see cref="TileLimits"/>), so the recursion is shallow; the validator is what checks that before it recurs.</summary>
internal static class TreeOps
{
	/// <summary>The tiles in the order that they are read: the first side of a split before the second.</summary>
	public static IEnumerable<TileNode> Tiles(LayoutNode node)
	{
		switch (node)
		{
			case TileNode tile:
				yield return tile;
				break;

			case SplitNode split:
				foreach (TileNode tile in Tiles(split.First))
					yield return tile;

				foreach (TileNode tile in Tiles(split.Second))
					yield return tile;

				break;
		}
	}

	/// <summary>The splits, each before the splits inside it.</summary>
	public static IEnumerable<SplitNode> Splits(LayoutNode node)
	{
		if (node is not SplitNode split)
			yield break;

		yield return split;

		foreach (SplitNode inner in Splits(split.First))
			yield return inner;

		foreach (SplitNode inner in Splits(split.Second))
			yield return inner;
	}

	public static int CountTiles(LayoutNode node)
		=> node is SplitNode split ? CountTiles(split.First) + CountTiles(split.Second) : 1;

	/// <summary>The most splits between the node and a tile under it.</summary>
	public static int Depth(LayoutNode node)
		=> node is SplitNode split ? 1 + Math.Max(Depth(split.First), Depth(split.Second)) : 0;

	public static TileNode? FindTile(LayoutNode node, TileId id)
	{
		switch (node)
		{
			case TileNode tile:
				return tile.Id == id ? tile : null;

			case SplitNode split:
				return FindTile(split.First, id) ?? FindTile(split.Second, id);

			default:
				return null;
		}
	}

	public static SplitNode? FindSplit(LayoutNode node, SplitId id)
	{
		if (node is not SplitNode split)
			return null;

		return split.Id == id ? split : FindSplit(split.First, id) ?? FindSplit(split.Second, id);
	}

	/// <summary>The number of splits above the tile, or -1 when there is no such tile.</summary>
	public static int DepthOf(LayoutNode node, TileId id)
	{
		switch (node)
		{
			case TileNode tile:
				return tile.Id == id ? 0 : -1;

			case SplitNode split:
				int inFirst = DepthOf(split.First, id);
				if (inFirst >= 0)
					return inFirst + 1;

				int inSecond = DepthOf(split.Second, id);
				return inSecond >= 0 ? inSecond + 1 : -1;

			default:
				return -1;
		}
	}

	/// <summary>Replaces the tile that has the identity. The result is the node itself when there is no such tile.</summary>
	public static LayoutNode ReplaceTile(LayoutNode node, TileId id, Func<TileNode, LayoutNode> replacement)
	{
		switch (node)
		{
			case TileNode tile:
				return tile.Id == id ? replacement(tile) : node;

			case SplitNode split:
				LayoutNode first = ReplaceTile(split.First, id, replacement);
				LayoutNode second = ReplaceTile(split.Second, id, replacement);
				return ReferenceEquals(first, split.First) && ReferenceEquals(second, split.Second) ? split : split with { First = first, Second = second };

			default:
				return node;
		}
	}

	/// <summary>Replaces the split that has the identity. The result is the node itself when there is no such split.</summary>
	public static LayoutNode ReplaceSplit(LayoutNode node, SplitId id, Func<SplitNode, SplitNode> replacement)
	{
		if (node is not SplitNode split)
			return node;

		if (split.Id == id)
			return replacement(split);

		LayoutNode first = ReplaceSplit(split.First, id, replacement);
		LayoutNode second = ReplaceSplit(split.Second, id, replacement);
		return ReferenceEquals(first, split.First) && ReferenceEquals(second, split.Second) ? split : split with { First = first, Second = second };
	}

	/// <summary>Rebuilds every tile; the splits stay as they are.</summary>
	public static LayoutNode MapTiles(LayoutNode node, Func<TileNode, TileNode> map)
	{
		switch (node)
		{
			case TileNode tile:
				return map(tile);

			case SplitNode split:
				return split with { First = MapTiles(split.First, map), Second = MapTiles(split.Second, map) };

			default:
				return node;
		}
	}

	/// <summary>Rebuilds every split, the splits inside it before it; the tiles stay as they are.</summary>
	public static LayoutNode MapSplits(LayoutNode node, Func<SplitNode, SplitNode> map)
	{
		if (node is not SplitNode split)
			return node;

		SplitNode inner = split with { First = MapSplits(split.First, map), Second = MapSplits(split.Second, map) };
		return map(inner);
	}

	/// <summary>
	/// Takes the tile out of the tree: the other side of its split takes the place of the split. <paramref name="nearest"/> is the tile that is next to the place
	/// where the tile was, the one that a person's eyes go to.
	/// </summary>
	/// <returns>False when there is no such tile, or when the tile is the whole tree (a tree is never left empty).</returns>
	public static bool TryRemove(LayoutNode node, TileId id, out LayoutNode result, out TileNode nearest)
	{
		result = node;
		nearest = null!;

		if (node is not SplitNode split)
			return false;

		if (split.First is TileNode firstTile && firstTile.Id == id)
		{
			result = split.Second;
			nearest = NearLeaf(split.Second, split.Direction, fromStart: true);
			return true;
		}

		if (split.Second is TileNode secondTile && secondTile.Id == id)
		{
			result = split.First;
			nearest = NearLeaf(split.First, split.Direction, fromStart: false);
			return true;
		}

		if (TryRemove(split.First, id, out LayoutNode newFirst, out TileNode nearestInFirst))
		{
			result = split with { First = newFirst };
			nearest = nearestInFirst;
			return true;
		}

		if (TryRemove(split.Second, id, out LayoutNode newSecond, out TileNode nearestInSecond))
		{
			result = split with { Second = newSecond };
			nearest = nearestInSecond;
			return true;
		}

		return false;
	}

	/// <summary>The tile at the edge of the node that faces along the axis: its start (left or top) or its end. Across a split of the other axis the first side is taken.</summary>
	private static TileNode NearLeaf(LayoutNode node, SplitDirection axis, bool fromStart)
	{
		while (node is SplitNode split)
			node = split.Direction == axis && !fromStart ? split.Second : split.First;

		return (TileNode)node;
	}

	/// <summary>How many tiles the node holds along the axis: the columns that it spans for <see cref="SplitDirection.Columns"/>, the rows for <see cref="SplitDirection.Rows"/>.</summary>
	public static int AxisCount(LayoutNode node, SplitDirection axis)
	{
		if (node is not SplitNode split)
			return 1;

		return split.Direction == axis
			? AxisCount(split.First, axis) + AxisCount(split.Second, axis)
			: Math.Max(AxisCount(split.First, axis), AxisCount(split.Second, axis));
	}
}
