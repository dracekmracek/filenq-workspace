// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Workspace.Tiles;

/// <summary>The measures that go into turning a layout into pixels.</summary>
public sealed record ArrangeOptions
{
	/// <summary>The most that a measure may be; far beyond any screen, so that sums of measures never overflow.</summary>
	public const int MaxMeasure = 100_000;

	/// <summary>The measures that a window starts with.</summary>
	public static ArrangeOptions Default { get; } = new();

	/// <summary>The width of the divider between the two sides of a split, in pixels. A divider is never wider than the space it divides.</summary>
	public int DividerThickness { get; init; } = 6;

	/// <summary>The narrowest that a tile is made while there is room for that. Where there is not, every tile gets a share of what there is.</summary>
	public int MinTileWidth { get; init; } = 160;

	/// <summary>The lowest that a tile is made while there is room for that.</summary>
	public int MinTileHeight { get; init; } = 100;

	internal void Validate()
	{
		ArgumentOutOfRangeException.ThrowIfNegative(DividerThickness);
		ArgumentOutOfRangeException.ThrowIfNegative(MinTileWidth);
		ArgumentOutOfRangeException.ThrowIfNegative(MinTileHeight);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(DividerThickness, MaxMeasure);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(MinTileWidth, MaxMeasure);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(MinTileHeight, MaxMeasure);
	}
}
