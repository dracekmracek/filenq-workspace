// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Workspace.Tiles;

/// <summary>A rectangle of whole pixels, from the top left corner of the area that is arranged. The right and bottom edges are not part of it.</summary>
public readonly record struct TileRect(int X, int Y, int Width, int Height)
{
	/// <summary>The first column of pixels to the right of the rectangle.</summary>
	public int Right
		=> X + Width;

	/// <summary>The first row of pixels below the rectangle.</summary>
	public int Bottom
		=> Y + Height;

	/// <summary>The rectangle holds no pixel.</summary>
	public bool IsEmpty
		=> Width <= 0 || Height <= 0;

	/// <summary>The number of pixels in the rectangle.</summary>
	public long Area
		=> IsEmpty ? 0 : (long)Width * Height;

	/// <summary>Whether the pixel is in the rectangle.</summary>
	public bool Contains(int x, int y)
		=> x >= X && x < Right && y >= Y && y < Bottom;
}

/// <summary>Where one tile is.</summary>
/// <param name="Id">The tile.</param>
/// <param name="Bounds">Where it is drawn; empty when it is not <paramref name="Visible"/>.</param>
/// <param name="Visible">The tile is shown. Every tile is except while another one is zoomed; a tile that is not shown stays alive and is hidden by the window.</param>
public readonly record struct TilePlacement(TileId Id, TileRect Bounds, bool Visible);

/// <summary>A tile that something is dropped on, and where on it.</summary>
public readonly record struct DropTarget(TileId Tile, DropZone Zone);

/// <summary>A direction in which the focus moves from one tile to the next.</summary>
public enum FocusDirection
{
	/// <summary>To the tile on the left.</summary>
	Left = 0,

	/// <summary>To the tile on the right.</summary>
	Right = 1,

	/// <summary>To the tile above.</summary>
	Up = 2,

	/// <summary>To the tile below.</summary>
	Down = 3,
}
