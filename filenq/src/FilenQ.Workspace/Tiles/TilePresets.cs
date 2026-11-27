// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Globalization;

namespace FilenQ.Workspace.Tiles;

/// <summary>
/// The layouts that a person starts from. The tiles are numbered from 1 in reading order, then the splits take the next numbers, and the first tile has the focus. Every
/// column has the same width and every row the same height.
/// </summary>
public static class TilePresets
{
	/// <summary>One tile, filling the screen.</summary>
	public static TileLayout OneTile(TileContent content)
		=> Grid(1, 1, [content]);

	/// <summary>Two tiles side by side.</summary>
	public static TileLayout TwoColumns(TileContent left, TileContent right)
		=> Grid(1, 2, [left, right]);

	/// <summary>Two tiles, one above the other.</summary>
	public static TileLayout TwoRows(TileContent top, TileContent bottom)
		=> Grid(2, 1, [top, bottom]);

	/// <summary>Four tiles in a square: two above, two below.</summary>
	public static TileLayout FourSquares(TileContent topLeft, TileContent topRight, TileContent bottomLeft, TileContent bottomRight)
		=> Grid(2, 2, [topLeft, topRight, bottomLeft, bottomRight]);

	/// <summary>
	/// Tiles in <paramref name="rows"/> rows of <paramref name="columns"/> columns. <paramref name="contents"/> are given in reading order; tiles that it has no content for are empty.
	/// </summary>
	/// <exception cref="ArgumentOutOfRangeException">The grid has no row or no column, has more than <see cref="TileLimits.MaxTiles"/> tiles or is deeper than <see cref="TileLimits.MaxDepth"/>, or there are more contents than tiles.</exception>
	/// <exception cref="ArgumentException">A content is not one that a layout can hold.</exception>
	public static TileLayout Grid(int rows, int columns, IReadOnlyList<TileContent> contents)
	{
		ArgumentNullException.ThrowIfNull(contents);
		ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);
		ArgumentOutOfRangeException.ThrowIfLessThan(columns, 1);

		int count = rows * columns;

		if (count > TileLimits.MaxTiles)
			throw new ArgumentOutOfRangeException(nameof(rows), string.Create(CultureInfo.InvariantCulture, $"A grid of {rows} by {columns} has more than {TileLimits.MaxTiles} tiles."));

		if ((rows - 1) + (columns - 1) > TileLimits.MaxDepth)
			throw new ArgumentOutOfRangeException(nameof(rows), string.Create(CultureInfo.InvariantCulture, $"A grid of {rows} by {columns} is deeper than {TileLimits.MaxDepth} splits."));

		if (contents.Count > count)
			throw new ArgumentOutOfRangeException(nameof(contents), "There are more contents than tiles.");

		TileNode[] tiles = new TileNode[count];

		for (int i = 0; i < count; i++)
		{
			TileContent content = i < contents.Count ? contents[i] : TileContent.Empty;

			if (content is null)
				throw new ArgumentException("A content is missing.", nameof(contents));

			if (content.FindProblem() is { } problem)
				throw new ArgumentException(problem, nameof(contents));

			tiles[i] = new TileNode(new TileId(i + 1), content);
		}

		int nextId = count + 1;
		List<LayoutNode> rowNodes = [];

		for (int row = 0; row < rows; row++)
			rowNodes.Add(Chain([.. tiles.Skip(row * columns).Take(columns)], SplitDirection.Columns, ref nextId));

		LayoutNode root = Chain([.. rowNodes], SplitDirection.Rows, ref nextId);

		return new TileLayout { Root = root, Focused = tiles[0].Id, NextId = nextId };
	}

	/// <summary>Joins parts in a line, each part getting the same space: the first against all the rest, then the second against the rest.</summary>
	private static LayoutNode Chain(ImmutableArray<LayoutNode> parts, SplitDirection direction, ref int nextId)
	{
		if (parts.Length == 1)
			return parts[0];

		SplitId id = new(nextId++);
		int share = Math.Clamp((TileLimits.ShareScale + parts.Length / 2) / parts.Length, TileLimits.MinShare, TileLimits.MaxShare);
		LayoutNode rest = Chain(parts.RemoveAt(0), direction, ref nextId);

		return new SplitNode(id, direction, share, parts[0], rest);
	}
}
