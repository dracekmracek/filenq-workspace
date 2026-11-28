// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;

namespace FilenQ.Workspace.Tiles;

/// <summary>
/// The layouts that ship with the application, which the profile of a host names in its <c>PreferredLayout</c>. A key is a lower case word, of the kind that a profile accepts, and a layout of the
/// person's own is never named by one of these words (it has its own place in the file of workspaces). The words that a person reads for a key belong to the application, which has them in its
/// resources. Every tile that can use a host follows the host that the workspace is on, so that one layout serves every host.
/// </summary>
public static class BuiltInLayouts
{
	/// <summary>One tile with files.</summary>
	public const string SingleKey = "single";

	/// <summary>Files and a terminal, side by side.</summary>
	public const string PairKey = "pair";

	/// <summary>Four squares: files and a terminal above, the list of hosts and a database below.</summary>
	public const string SysadminKey = "sysadmin";

	/// <summary>The keys, in the order that a list shows them.</summary>
	public static ImmutableArray<string> Keys { get; } = [SingleKey, PairKey, SysadminKey];

	/// <summary>Whether <paramref name="key"/> is one of <see cref="Keys"/>. The comparison is exact: <c>Sysadmin</c> is not <c>sysadmin</c>.</summary>
	public static bool IsBuiltIn(string? key)
		=> key is not null && Keys.Contains(key);

	/// <summary>A new layout for <paramref name="key"/>, or null when the key is not one of <see cref="Keys"/>. The first tile has the focus.</summary>
	public static TileLayout? Create(string? key)
		=> key switch
		{
			SingleKey => TilePresets.OneTile(TileContent.Of(TileKind.Files, HostBinding.Linked)),
			PairKey => TilePresets.TwoColumns(TileContent.Of(TileKind.Files, HostBinding.Linked), TileContent.Of(TileKind.Terminal, HostBinding.Linked)),
			SysadminKey => TilePresets.FourSquares(
				TileContent.Of(TileKind.Files, HostBinding.Linked),
				TileContent.Of(TileKind.Terminal, HostBinding.Linked),
				TileContent.Of(TileKind.Hosts),
				TileContent.Of(TileKind.Sql, HostBinding.Linked)),
			_ => null,
		};
}
