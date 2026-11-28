// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;

namespace FilenQ.Workspace.Tiles;

/// <summary>The tool that a tile shows.</summary>
public enum TileKind
{
	/// <summary>Nothing yet: the tile offers the tools to put in it.</summary>
	Empty = 0,

	/// <summary>A file explorer: the files of this computer, or the files of a host.</summary>
	Files = 1,

	/// <summary>The list of hosts and their connections.</summary>
	Hosts = 2,

	/// <summary>A terminal: a shell of this computer, or a shell on a host.</summary>
	Terminal = 3,

	/// <summary>A SQL window on a database of a host.</summary>
	Sql = 4,

	/// <summary>The file transfers and their queue.</summary>
	Transfers = 5,

	/// <summary>The desktop of a Windows host.</summary>
	RemoteDesktop = 6,
}

/// <summary>Whether a tool works on a host.</summary>
public enum HostUse
{
	/// <summary>The tool has nothing to do with a host, so a tile of it holds no host.</summary>
	Never = 0,

	/// <summary>The tool works on this computer, or on a host when it is given one.</summary>
	Optional = 1,

	/// <summary>The tool shows nothing until it is given a host.</summary>
	Required = 2,
}

/// <summary>What the layout knows about a kind of tile.</summary>
/// <param name="Kind">The kind.</param>
/// <param name="Name">How the kind is named in a file. It does not change with the language or with the name of the enumeration member.</param>
/// <param name="Host">Whether a tile of this kind works on a host.</param>
/// <param name="UsesLocation">Whether a tile of this kind has a <see cref="TileContent.Location"/>: a folder, a start folder, a schema or table.</param>
public sealed record TileKindInfo(TileKind Kind, string Name, HostUse Host, bool UsesLocation);

/// <summary>The kinds of tile and the rules that go with each.</summary>
public static class TileKinds
{
	private static readonly ImmutableArray<TileKindInfo> Infos =
	[
		new(TileKind.Empty, "empty", HostUse.Never, false),
		new(TileKind.Files, "files", HostUse.Optional, true),
		new(TileKind.Hosts, "hosts", HostUse.Never, false),
		new(TileKind.Terminal, "terminal", HostUse.Optional, true),
		new(TileKind.Sql, "sql", HostUse.Required, true),
		new(TileKind.Transfers, "transfers", HostUse.Never, false),
		new(TileKind.RemoteDesktop, "remoteDesktop", HostUse.Required, false),
	];

	/// <summary>Every kind, in the order of the enumeration.</summary>
	public static ImmutableArray<TileKindInfo> All
		=> Infos;

	/// <summary>Whether <paramref name="kind"/> is one of the kinds.</summary>
	public static bool IsDefined(TileKind kind)
		=> (int)kind >= 0 && (int)kind < Infos.Length;

	/// <summary>The rules of <paramref name="kind"/>.</summary>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> is not one of the kinds.</exception>
	public static TileKindInfo Of(TileKind kind)
	{
		if (!IsDefined(kind))
			throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a kind of tile.");

		return Infos[(int)kind];
	}

	/// <summary>Finds the kind that a file names. The name must be exactly as <see cref="TileKindInfo.Name"/> spells it.</summary>
	public static bool TryParse(string? name, out TileKind kind)
	{
		foreach (TileKindInfo info in Infos)
		{
			if (string.Equals(info.Name, name, StringComparison.Ordinal))
			{
				kind = info.Kind;
				return true;
			}
		}

		kind = default;
		return false;
	}
}
