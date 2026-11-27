// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;

namespace FilenQ.Workspace.Tiles;

/// <summary>
/// The identity of a tile within its layout. It stays with the tile when the tile is moved, resized or given another tool, so that a window can keep
/// the view that belongs to it. Identities start at 1; they are never reused within a layout.
/// </summary>
public readonly record struct TileId(int Value)
{
	/// <summary>The identity is one that a layout can hold.</summary>
	public bool IsValid
		=> Value > 0;

	/// <inheritdoc/>
	public override string ToString()
		=> Value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>The identity of a split within its layout. It comes from the same counter as <see cref="TileId"/>, so a tile and a split never share a number.</summary>
public readonly record struct SplitId(int Value)
{
	/// <summary>The identity is one that a layout can hold.</summary>
	public bool IsValid
		=> Value > 0;

	/// <inheritdoc/>
	public override string ToString()
		=> Value.ToString(CultureInfo.InvariantCulture);
}
