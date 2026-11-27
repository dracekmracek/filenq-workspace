// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;

namespace FilenQ.Workspace.Tiles;

/// <summary>
/// Turns a layout into pixels. The result covers the area exactly: every pixel belongs to one tile or one divider. The shares of the layout are kept in proportion as the area grows
/// and shrinks; a tile is never made smaller than the least size while the area has room for that, and where it has not, every tile gets a share of what there is, so that nothing
/// overlaps and no size is negative however small the window is made.
/// </summary>
public static class TileArranger
{
	/// <summary>Arranges the layout in an area of <paramref name="width"/> by <paramref name="height"/> pixels.</summary>
	/// <exception cref="ArgumentOutOfRangeException">A size or a measure of <paramref name="options"/> is negative or larger than a screen can be.</exception>
	public static Arrangement Arrange(TileLayout layout, int width, int height, ArrangeOptions? options = null)
	{
		ArgumentNullException.ThrowIfNull(layout);
		ArgumentOutOfRangeException.ThrowIfNegative(width);
		ArgumentOutOfRangeException.ThrowIfNegative(height);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(width, ArrangeOptions.MaxMeasure);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(height, ArrangeOptions.MaxMeasure);

		options ??= ArrangeOptions.Default;
		options.Validate();

		TileRect bounds = new(0, 0, width, height);

		if (layout.Zoomed is { } zoomed && layout.Contains(zoomed))
		{
			ImmutableArray<TilePlacement>.Builder shown = ImmutableArray.CreateBuilder<TilePlacement>();

			foreach (TileNode tile in layout.Tiles)
				shown.Add(tile.Id == zoomed ? new TilePlacement(tile.Id, bounds, true) : new TilePlacement(tile.Id, default, false));

			return new Arrangement(bounds, shown.ToImmutable(), [], zoomed);
		}

		Placer placer = new(options);
		placer.Place(layout.Root, bounds);

		return new Arrangement(bounds, placer.Tiles.ToImmutable(), placer.Dividers.ToImmutable(), null);
	}

	/// <summary>
	/// The tile that the focus goes to from <paramref name="from"/> in a direction, or null when there is none that way. The layout is taken as if nothing were zoomed. Of the tiles that lie
	/// wholly on that side and share some of the edge, the nearest is taken, then the one that shares most of the edge, then the one whose middle is nearest to the middle of this one, then the
	/// first in reading order. The focus does not wrap round.
	/// </summary>
	public static TileId? Neighbor(TileLayout layout, TileId from, FocusDirection direction, int width, int height, ArrangeOptions? options = null)
	{
		ArgumentNullException.ThrowIfNull(layout);

		if (!Enum.IsDefined(direction))
			throw new ArgumentOutOfRangeException(nameof(direction), direction, "Not a direction.");

		Arrangement arrangement = Arrange(layout with { Zoomed = null }, width, height, options);

		if (arrangement.Find(from) is not { } origin)
			return null;

		bool horizontal = direction is FocusDirection.Left or FocusDirection.Right;
		TileRect o = origin.Bounds;
		TileId? best = null;
		long bestGap = 0;
		long bestOverlap = 0;
		long bestOffset = 0;

		foreach (TilePlacement candidate in arrangement.Tiles)
		{
			if (candidate.Id == from || candidate.Bounds.IsEmpty)
				continue;

			TileRect c = candidate.Bounds;

			long gap = direction switch
			{
				FocusDirection.Left => (long)o.X - c.Right,
				FocusDirection.Right => (long)c.X - o.Right,
				FocusDirection.Up => (long)o.Y - c.Bottom,
				_ => (long)c.Y - o.Bottom,
			};

			if (gap < 0)
				continue;

			// How much of the edge is shared: along the axis at right angles to the direction.
			long overlap = horizontal
				? Math.Min((long)c.Bottom, o.Bottom) - Math.Max(c.Y, o.Y)
				: Math.Min((long)c.Right, o.Right) - Math.Max(c.X, o.X);

			if (overlap <= 0)
				continue;

			// Twice the distance between the two middles along the shared edge, to stay in whole numbers.
			long offset = horizontal
				? Math.Abs(((long)c.Y * 2 + c.Height) - ((long)o.Y * 2 + o.Height))
				: Math.Abs(((long)c.X * 2 + c.Width) - ((long)o.X * 2 + o.Width));

			bool better = best is null
				|| gap < bestGap
				|| (gap == bestGap && overlap > bestOverlap)
				|| (gap == bestGap && overlap == bestOverlap && offset < bestOffset);

			if (better)
			{
				best = candidate.Id;
				bestGap = gap;
				bestOverlap = overlap;
				bestOffset = offset;
			}
		}

		return best;
	}

	private sealed class Placer(ArrangeOptions options)
	{
		public ImmutableArray<TilePlacement>.Builder Tiles { get; } = ImmutableArray.CreateBuilder<TilePlacement>();

		public ImmutableArray<DividerPlacement>.Builder Dividers { get; } = ImmutableArray.CreateBuilder<DividerPlacement>();

		public void Place(LayoutNode node, TileRect area)
		{
			switch (node)
			{
				case TileNode tile:
					Tiles.Add(new TilePlacement(tile.Id, area, true));
					break;

				case SplitNode split:
					PlaceSplit(split, area);
					break;
			}
		}

		private void PlaceSplit(SplitNode split, TileRect area)
		{
			bool columns = split.Direction == SplitDirection.Columns;
			int length = columns ? area.Width : area.Height;
			int thickness = Math.Min(options.DividerThickness, length);
			int available = length - thickness;

			long firstMin = MinSize(split.First, split.Direction);
			long secondMin = MinSize(split.Second, split.Direction);
			long desired = ((long)available * Math.Clamp(split.FirstShare, 0, TileLimits.ShareScale) + TileLimits.ShareScale / 2) / TileLimits.ShareScale;

			int first;
			int minFirst;
			int maxFirst;

			if (available >= firstMin + secondMin)
			{
				minFirst = (int)firstMin;
				maxFirst = (int)(available - secondMin);
				first = (int)Math.Clamp(desired, minFirst, maxFirst);
			}
			else
			{
				// Not enough room for the least sizes: each side gets the space in proportion to what it asks for.
				minFirst = 0;
				maxFirst = available;
				long total = firstMin + secondMin;
				first = (int)(((long)available * firstMin + total / 2) / total);
			}

			int second = available - first;

			TileRect firstArea;
			TileRect divider;
			TileRect secondArea;

			if (columns)
			{
				firstArea = new TileRect(area.X, area.Y, first, area.Height);
				divider = new TileRect(area.X + first, area.Y, thickness, area.Height);
				secondArea = new TileRect(area.X + first + thickness, area.Y, second, area.Height);
			}
			else
			{
				firstArea = new TileRect(area.X, area.Y, area.Width, first);
				divider = new TileRect(area.X, area.Y + first, area.Width, thickness);
				secondArea = new TileRect(area.X, area.Y + first + thickness, area.Width, second);
			}

			Dividers.Add(new DividerPlacement(split.Id, split.Direction, divider, area, split.FirstShare, minFirst, maxFirst));
			Place(split.First, firstArea);
			Place(split.Second, secondArea);
		}

		/// <summary>The least that the node needs along the axis: a tile its least width or height, two sides of a split along its axis both of them and the divider, across it the larger of the two.</summary>
		private long MinSize(LayoutNode node, SplitDirection axis)
		{
			if (node is not SplitNode split)
				return axis == SplitDirection.Columns ? options.MinTileWidth : options.MinTileHeight;

			long first = MinSize(split.First, axis);
			long second = MinSize(split.Second, axis);

			return split.Direction == axis ? first + options.DividerThickness + second : Math.Max(first, second);
		}
	}
}
