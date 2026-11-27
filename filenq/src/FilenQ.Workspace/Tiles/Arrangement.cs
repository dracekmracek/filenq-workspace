// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;

namespace FilenQ.Workspace.Tiles;

/// <summary>Where the divider of one split is, and what a person can do with it.</summary>
/// <param name="Id">The split.</param>
/// <param name="Direction">How the split places its sides: a divider between columns is vertical.</param>
/// <param name="Bounds">The divider itself.</param>
/// <param name="Area">All the space of the split: both sides and the divider.</param>
/// <param name="FirstShare">The share of the first side that the layout holds, in thousandths. The first side may be drawn larger or smaller than this to keep its tiles at their least size.</param>
/// <param name="MinFirst">The least that the first side can be given, in pixels along the axis of the split.</param>
/// <param name="MaxFirst">The most that the first side can be given, in pixels along the axis.</param>
public sealed record DividerPlacement(SplitId Id, SplitDirection Direction, TileRect Bounds, TileRect Area, int FirstShare, int MinFirst, int MaxFirst)
{
	/// <summary>
	/// The share to give the first side so that the divider is drawn at <paramref name="position"/>, as a person drags it: the x of the pointer for a divider between columns, the y for one
	/// between rows, in the coordinates of the arranged area. The divider is centered on the pointer, kept where both sides are at least their least size, and the share is within
	/// <see cref="TileLimits.MinShare"/> to <see cref="TileLimits.MaxShare"/>. Pass it to <see cref="TileLayout.Resize"/>.
	/// </summary>
	public int ShareAt(int position)
	{
		bool columns = Direction == SplitDirection.Columns;
		int thickness = columns ? Bounds.Width : Bounds.Height;
		int start = columns ? Area.X : Area.Y;
		int available = (columns ? Area.Width : Area.Height) - thickness;

		if (available <= 0)
			return FirstShare;

		int first = Math.Clamp(position - start - thickness / 2, MinFirst, MaxFirst);
		int share = (int)(((long)first * TileLimits.ShareScale + available / 2) / available);

		return Math.Clamp(share, TileLimits.MinShare, TileLimits.MaxShare);
	}
}

/// <summary>
/// A layout in pixels for one size of window: where every tile and every divider is. The tiles and the dividers together cover the area exactly, with no gap and no overlap. It is made by
/// <see cref="TileArranger"/>; the window draws it and asks it what is under a pointer.
/// </summary>
/// <param name="Bounds">The area that was arranged, from (0, 0).</param>
/// <param name="Tiles">Every tile of the layout in reading order, shown or not.</param>
/// <param name="Dividers">The dividers, each before the dividers inside its two sides; none while a tile is zoomed.</param>
/// <param name="Zoomed">The tile that fills the area, or null.</param>
public sealed record Arrangement(TileRect Bounds, ImmutableArray<TilePlacement> Tiles, ImmutableArray<DividerPlacement> Dividers, TileId? Zoomed)
{
	/// <summary>Where the tile is, or null when the layout has no such tile.</summary>
	public TilePlacement? Find(TileId id)
	{
		foreach (TilePlacement tile in Tiles)
		{
			if (tile.Id == id)
				return tile;
		}

		return null;
	}

	/// <summary>Where the divider of the split is, or null when there is none (no such split, or a tile is zoomed).</summary>
	public DividerPlacement? Find(SplitId id)
	{
		foreach (DividerPlacement divider in Dividers)
		{
			if (divider.Id == id)
				return divider;
		}

		return null;
	}

	/// <summary>The tile that is shown at the pixel, or null for a divider or a place outside the area.</summary>
	public TileId? TileAt(int x, int y)
	{
		foreach (TilePlacement tile in Tiles)
		{
			if (tile.Visible && tile.Bounds.Contains(x, y))
				return tile.Id;
		}

		return null;
	}

	/// <summary>
	/// The tile at the pixel and the zone of it: within the outer quarter of the tile along an edge, the zone of the nearest edge; anywhere else the middle. Null for a divider or a place
	/// outside the area. A pixel that is as near to two edges as it is to the other is given to the left edge, then the right, then the upper.
	/// </summary>
	public DropTarget? DropTargetAt(int x, int y)
	{
		foreach (TilePlacement tile in Tiles)
		{
			if (tile.Visible && tile.Bounds.Contains(x, y))
				return new DropTarget(tile.Id, ZoneAt(tile.Bounds, x, y));
		}

		return null;
	}

	private static DropZone ZoneAt(TileRect rect, int x, int y)
	{
		// How far the pixel is from each edge, against the length of that edge's axis: the nearest edge is the smallest ratio, compared without division.
		long distance = (long)x - rect.X;
		long size = rect.Width;
		DropZone zone = DropZone.Left;

		Consider((long)rect.Right - 1 - x, rect.Width, DropZone.Right);
		Consider((long)y - rect.Y, rect.Height, DropZone.Top);
		Consider((long)rect.Bottom - 1 - y, rect.Height, DropZone.Bottom);

		return distance * 4 < size ? zone : DropZone.Center;

		void Consider(long otherDistance, long otherSize, DropZone otherZone)
		{
			if (otherDistance * size < distance * otherSize)
			{
				distance = otherDistance;
				size = otherSize;
				zone = otherZone;
			}
		}
	}
}
