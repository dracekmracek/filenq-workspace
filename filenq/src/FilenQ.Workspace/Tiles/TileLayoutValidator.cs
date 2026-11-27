// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Globalization;

namespace FilenQ.Workspace.Tiles;

/// <summary>One thing that makes a layout invalid.</summary>
/// <param name="Path">Where in the layout: <c>root</c>, <c>root.first</c>, <c>root.first.second</c>, or the name of a property of the layout.</param>
/// <param name="Message">What is wrong, in a sentence. It never contains the content of a tile.</param>
public sealed record LayoutProblem(string Path, string Message);

/// <summary>
/// The rules of a layout. Everything that <see cref="TilePresets"/>, the edits and <see cref="TileLayoutJson"/> make satisfies them; a layout that was made any other
/// way, or read from a file that someone edited, is checked here before anything uses it.
/// </summary>
public static class TileLayoutValidator
{
	/// <summary>Lists what is wrong with the layout; an empty list is a valid layout.</summary>
	public static ImmutableArray<LayoutProblem> Validate(TileLayout layout)
	{
		ArgumentNullException.ThrowIfNull(layout);

		Walk walk = new();
		walk.Visit(layout.Root, "root", 0);

		List<LayoutProblem> problems = walk.Problems;

		if (walk.TileIds.Count > TileLimits.MaxTiles)
			problems.Add(new("root", string.Create(CultureInfo.InvariantCulture, $"The layout has {walk.TileIds.Count} tiles; the most is {TileLimits.MaxTiles}.")));

		if (!walk.TileIds.Contains(layout.Focused.Value))
			problems.Add(new("focused", "The focused tile is not a tile of the layout."));

		if (layout.Zoomed is { } zoomed)
		{
			if (zoomed != layout.Focused)
				problems.Add(new("zoomed", "The tile that is shown alone is not the focused one."));

			if (walk.TileIds.Count < 2)
				problems.Add(new("zoomed", "A layout of one tile has nothing to show alone."));
		}

		if (layout.NextId < 1 || layout.NextId <= walk.HighestId)
			problems.Add(new("nextId", "The next identity is not larger than every identity in use."));

		return [.. problems];
	}

	/// <summary>Whether <see cref="Validate"/> finds nothing wrong.</summary>
	public static bool IsValid(TileLayout layout)
		=> Validate(layout).IsEmpty;

	private sealed class Walk
	{
		private readonly HashSet<int> _splitIds = [];

		public List<LayoutProblem> Problems { get; } = [];

		public HashSet<int> TileIds { get; } = [];

		public int HighestId { get; private set; }

		public void Visit(LayoutNode? node, string path, int depth)
		{
			switch (node)
			{
				case TileNode tile:
					VisitTile(tile, path);
					break;

				case SplitNode split:
					VisitSplit(split, path, depth);
					break;

				default:
					Problems.Add(new(path, "A part of the layout is missing."));
					break;
			}
		}

		private void VisitTile(TileNode tile, string path)
		{
			if (!tile.Id.IsValid)
				Problems.Add(new(path, "A tile has an identity that is not positive."));
			else if (!TileIds.Add(tile.Id.Value) || _splitIds.Contains(tile.Id.Value))
				Problems.Add(new(path, "An identity is used twice."));
			else
				HighestId = Math.Max(HighestId, tile.Id.Value);

			if (tile.Content is null)
				Problems.Add(new(path, "A tile has no content."));
			else if (tile.Content.FindProblem() is { } problem)
				Problems.Add(new(path, problem));
		}

		private void VisitSplit(SplitNode split, string path, int depth)
		{
			if (!split.Id.IsValid)
				Problems.Add(new(path, "A split has an identity that is not positive."));
			else if (!_splitIds.Add(split.Id.Value) || TileIds.Contains(split.Id.Value))
				Problems.Add(new(path, "An identity is used twice."));
			else
				HighestId = Math.Max(HighestId, split.Id.Value);

			if (!Enum.IsDefined(split.Direction))
				Problems.Add(new(path, "A split has a direction that is not one of the known directions."));

			if (split.FirstShare < TileLimits.MinShare || split.FirstShare > TileLimits.MaxShare)
				Problems.Add(new(path, string.Create(CultureInfo.InvariantCulture, $"A split gives its first side {split.FirstShare} thousandths; it must be {TileLimits.MinShare} to {TileLimits.MaxShare}.")));

			// A split at the depth of the limit would put its tiles one split too deep. Looking no further keeps the walk shallow however deep the tree is.
			if (depth >= TileLimits.MaxDepth)
			{
				Problems.Add(new(path, string.Create(CultureInfo.InvariantCulture, $"The layout is deeper than {TileLimits.MaxDepth} splits.")));
				return;
			}

			Visit(split.First, path + ".first", depth + 1);
			Visit(split.Second, path + ".second", depth + 1);
		}
	}
}
