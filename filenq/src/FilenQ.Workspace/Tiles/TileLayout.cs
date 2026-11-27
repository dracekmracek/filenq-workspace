// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Workspace.Tiles;

/// <summary>
/// How tools share one screen: a tree in which every part is a tile or a split of two parts, which tile has the focus, and whether one is shown alone. It is
/// immutable and always valid when it is made by <see cref="TilePresets"/>, by an edit, or by <see cref="TileLayoutJson"/>; a layout made any other way is checked by
/// <see cref="TileLayoutValidator"/>. It says where the tiles are in proportion; <see cref="TileArranger"/> turns that into pixels for a given size.
/// </summary>
public sealed partial record TileLayout
{
	/// <summary>The whole tree: a tile when the layout has one, otherwise a split.</summary>
	public required LayoutNode Root { get; init; }

	/// <summary>The tile that has the focus: the one that keys and commands go to. Always a tile of the layout.</summary>
	public required TileId Focused { get; init; }

	/// <summary>
	/// The tile that is shown alone, filling the screen, or null when all are shown. It is always the focused tile, so that what is on screen is what has the focus; moving the
	/// focus moves it. Splitting, closing, swapping, dropping and equalizing end it; moving a divider or changing what a tile shows does not.
	/// </summary>
	public TileId? Zoomed { get; init; }

	/// <summary>The identity that the next tile or split gets. Larger than every identity in use.</summary>
	public required int NextId { get; init; }

	/// <summary>How many tiles there are.</summary>
	public int TileCount
		=> TreeOps.CountTiles(Root);

	/// <summary>The most splits between the root and a tile.</summary>
	public int Depth
		=> TreeOps.Depth(Root);

	/// <summary>The tiles in reading order: left to right within a row, top to bottom within a column.</summary>
	public IReadOnlyList<TileNode> Tiles
		=> [.. TreeOps.Tiles(Root)];

	/// <summary>The splits, each before the splits inside it.</summary>
	public IReadOnlyList<SplitNode> Splits
		=> [.. TreeOps.Splits(Root)];

	/// <summary>The tile with the identity, or null.</summary>
	public TileNode? Find(TileId id)
		=> TreeOps.FindTile(Root, id);

	/// <summary>The split with the identity, or null.</summary>
	public SplitNode? Find(SplitId id)
		=> TreeOps.FindSplit(Root, id);

	/// <summary>Whether the layout has the tile.</summary>
	public bool Contains(TileId id)
		=> TreeOps.FindTile(Root, id) is not null;
}
