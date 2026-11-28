// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Plans;

/// <summary>The tools that a person can put in a tile, and what a tile holds when one is put in it.</summary>
public static class TileTools
{
	/// <summary>
	/// The tools that a person can put in a tile, in the order that the menus list them. A tile that has no tool is not among them: it is what a tile is before one is chosen, and what emptying a tile
	/// makes it.
	/// </summary>
	public static ImmutableArray<TileKind> Offered { get; } = [TileKind.Files, TileKind.Terminal, TileKind.Hosts, TileKind.Sql, TileKind.Transfers, TileKind.RemoteDesktop];

	/// <summary>
	/// What a tile holds when the person puts a tool in it. A tool that can work on a host follows the host of the workspace, so that the person picks the host once for the whole workspace; a tool that
	/// has nothing to do with a host holds none.
	/// </summary>
	/// <param name="kind">The tool.</param>
	public static TileContent ContentOf(TileKind kind)
		=> TileContent.Of(kind, TileKinds.Of(kind).Host == HostUse.Never ? HostBinding.None : HostBinding.Linked);
}
