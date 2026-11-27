// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Workspace.Tiles;

/// <summary>
/// The bounds of a layout. An edit that would go past one is refused, and a file that is past one is unreadable: a layout is a screen of tools that are
/// alive (a terminal, a connection, a session), so it is small, and what reads it is not trusted to be.
/// </summary>
public static class TileLimits
{
	/// <summary>The most tiles in one layout. Each is a live tool, and a screen shows no more than this in a size that can be read.</summary>
	public const int MaxTiles = 16;

	/// <summary>The most splits between the root of a layout and one of its tiles.</summary>
	public const int MaxDepth = 8;

	/// <summary>The scale of a share: the part of the space that the first of the two sides of a split gets, in thousandths.</summary>
	public const int ShareScale = 1000;

	/// <summary>The smallest share of a side: 5 %. A side is never made smaller than this, so that a divider cannot be dragged onto the edge.</summary>
	public const int MinShare = 50;

	/// <summary>The largest share of a side: 95 %.</summary>
	public const int MaxShare = 950;

	/// <summary>The share of a new split: half and half.</summary>
	public const int DefaultShare = 500;

	/// <summary>The longest <see cref="TileContent.Location"/>, in UTF-16 characters.</summary>
	public const int MaxLocationLength = 4096;

	/// <summary>The longest text that is read as a layout, in characters. A full layout with the longest locations, every character escaped, is smaller than this.</summary>
	public const int MaxJsonLength = 1024 * 1024;
}
