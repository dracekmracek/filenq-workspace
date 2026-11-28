// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Profiles.Endpoints;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Binding;

/// <summary>
/// Which endpoints of a host a tool can work on. A host has any number of endpoints, each with an account of its own: the SSH login serves the terminal and the files (SFTP), an FTP login
/// the files only, a database login the SQL window, a Remote Desktop login the desktop. The table says what the tools can open today, not what the profile can describe: a kind of endpoint that no
/// tool opens yet is in <see cref="Unused"/>, and a test makes sure that every kind that a profile can hold is in one list or the other.
/// </summary>
public static class TileEndpointKinds
{
	private static readonly ImmutableArray<string> None = [];
	private static readonly ImmutableArray<string> Files = ["ssh", "ftp"];
	private static readonly ImmutableArray<string> Terminal = ["ssh"];
	private static readonly ImmutableArray<string> Sql = ["postgresql"];
	private static readonly ImmutableArray<string> RemoteDesktop = ["rdp"];

	/// <summary>The kinds of endpoint (<see cref="ProfileEndpoint.Kind"/>) that no tool works on yet: a SQL Server database, which has no SQL window, and a tunnel, which is a thing to start and not a place to work.</summary>
	public static ImmutableArray<string> Unused { get; } = ["sqlserver", "tunnel"];

	/// <summary>
	/// The kinds of endpoint that a tile of <paramref name="kind"/> can work on, the preferred first: when a host has endpoints of several of them and the person named none, the first kind that
	/// the host has is the one that is used.
	/// </summary>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> is not one of the kinds of tile.</exception>
	public static ImmutableArray<string> For(TileKind kind)
	{
		if (!TileKinds.IsDefined(kind))
			throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a kind of tile.");

		return kind switch
		{
			TileKind.Files => Files,
			TileKind.Terminal => Terminal,
			TileKind.Sql => Sql,
			TileKind.RemoteDesktop => RemoteDesktop,
			_ => None,
		};
	}

	/// <summary>Whether a tile of <paramref name="kind"/> can work on <paramref name="endpoint"/>.</summary>
	/// <exception cref="ArgumentNullException"><paramref name="endpoint"/> is null.</exception>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> is not one of the kinds of tile.</exception>
	public static bool Serves(TileKind kind, ProfileEndpoint endpoint)
	{
		ArgumentNullException.ThrowIfNull(endpoint);

		return For(kind).Contains(endpoint.Kind, StringComparer.Ordinal);
	}
}
