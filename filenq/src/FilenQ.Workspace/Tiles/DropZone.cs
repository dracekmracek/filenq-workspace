// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Workspace.Tiles;

/// <summary>Where on a tile another tile is dropped.</summary>
public enum DropZone
{
	/// <summary>On the middle of the tile: the two tiles change places.</summary>
	Center = 0,

	/// <summary>On the left edge: the dropped tile goes to the left of the tile, which makes room for it.</summary>
	Left = 1,

	/// <summary>On the right edge.</summary>
	Right = 2,

	/// <summary>On the upper edge.</summary>
	Top = 3,

	/// <summary>On the lower edge.</summary>
	Bottom = 4,
}
