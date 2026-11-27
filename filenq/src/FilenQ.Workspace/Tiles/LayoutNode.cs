// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Workspace.Tiles;

/// <summary>How a split places its two sides.</summary>
public enum SplitDirection
{
	/// <summary>Side by side: the first side is on the left, the second on the right, and the divider between them is vertical.</summary>
	Columns = 0,

	/// <summary>One above the other: the first side is on top, the second below, and the divider between them is horizontal.</summary>
	Rows = 1,
}

/// <summary>A part of a layout: a tile, or a split of two parts. The tree of a layout is made of nothing else.</summary>
public abstract record LayoutNode
{
	private protected LayoutNode()
	{
	}
}

/// <summary>A tile: one tool in one place of the layout.</summary>
/// <param name="Id">The identity of the tile within its layout.</param>
/// <param name="Content">What the tile shows.</param>
public sealed record TileNode(TileId Id, TileContent Content) : LayoutNode;

/// <summary>A split: the space is divided between two parts.</summary>
/// <param name="Id">The identity of the split within its layout.</param>
/// <param name="Direction">How the two sides are placed.</param>
/// <param name="FirstShare">How much of the space (without the divider) the first side gets, in thousandths: <see cref="TileLimits.MinShare"/> to <see cref="TileLimits.MaxShare"/>.</param>
/// <param name="First">The left side of <see cref="SplitDirection.Columns"/>, or the upper side of <see cref="SplitDirection.Rows"/>.</param>
/// <param name="Second">The right side, or the lower side.</param>
public sealed record SplitNode(SplitId Id, SplitDirection Direction, int FirstShare, LayoutNode First, LayoutNode Second) : LayoutNode;
