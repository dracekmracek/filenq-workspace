// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Workspace.Tiles;

/// <summary>Why an edit of a layout was refused. A refused edit leaves the layout as it was.</summary>
public enum LayoutRefusal
{
	/// <summary>The edit was not refused.</summary>
	None = 0,

	/// <summary>There is no tile with that identity (it may have been closed since the person last saw the layout).</summary>
	UnknownTile = 1,

	/// <summary>There is no split with that identity.</summary>
	UnknownSplit = 2,

	/// <summary>The layout has only one tile, and the edit needs two: a layout is never left without a tile.</summary>
	OnlyOneTile = 3,

	/// <summary>The layout already has <see cref="TileLimits.MaxTiles"/> tiles.</summary>
	TileLimit = 4,

	/// <summary>The edit would put a tile more than <see cref="TileLimits.MaxDepth"/> splits deep.</summary>
	DepthLimit = 5,

	/// <summary>The edit needs two tiles, and it was given the same one twice.</summary>
	SameTile = 6,

	/// <summary>The content is not one that a layout can hold (<see cref="TileContent.FindProblem"/> says why).</summary>
	InvalidContent = 7,
}

/// <summary>
/// The result of an edit of a layout. A layout is never changed: an edit gives the new one. A caller that wants to know whether anything changed asks
/// <see cref="Changed"/>; a caller that wants to tell the person why nothing happened reads <see cref="Refusal"/>.
/// </summary>
/// <param name="Layout">The layout after the edit; the layout that was edited when the edit was refused or changed nothing.</param>
/// <param name="Tile">The tile that the edit made, moved or focused, when there is one.</param>
/// <param name="Refusal">Why the edit was refused, or <see cref="LayoutRefusal.None"/>.</param>
/// <param name="Changed">The layout differs from the one that was edited.</param>
public readonly record struct LayoutEdit(TileLayout Layout, TileId? Tile, LayoutRefusal Refusal, bool Changed)
{
	/// <summary>The edit was carried out (it may have found nothing to change).</summary>
	public bool Succeeded
		=> Refusal == LayoutRefusal.None;

	internal static LayoutEdit Done(TileLayout layout, TileId? tile)
		=> new(layout, tile, LayoutRefusal.None, true);

	internal static LayoutEdit Unchanged(TileLayout layout, TileId? tile = null)
		=> new(layout, tile, LayoutRefusal.None, false);

	internal static LayoutEdit Refused(TileLayout layout, LayoutRefusal refusal)
		=> new(layout, null, refusal, false);
}
