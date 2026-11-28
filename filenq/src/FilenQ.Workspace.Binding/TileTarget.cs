// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Binding;

/// <summary>What a tile works on, or why it works on nothing. Only <see cref="Local"/> and <see cref="Ready"/> are states in which a tool can be started.</summary>
public enum TargetState
{
	/// <summary>The tool has nothing to do with a host: the list of hosts, the transfers, a tile that has no tool yet.</summary>
	NoHost = 0,

	/// <summary>The tool works on this computer: the tile has no host, or follows the host of the workspace and the workspace is on none. It is never what a tile falls back to when a host is gone (<see cref="HostMissing"/>).</summary>
	Local = 1,

	/// <summary>The tool works on <see cref="TileTarget.Endpoint"/> of the host <see cref="TileTarget.Profile"/>.</summary>
	Ready = 2,

	/// <summary>The tool shows nothing until it is given a host (a database, a desktop), and the tile has none, or follows the host of the workspace and the workspace is on none.</summary>
	NeedsHost = 3,

	/// <summary>The host that the tile names, or that the workspace is on, is not among the profiles: it was deleted, or the layout came from another computer. The tile is not moved to another host and not to this computer.</summary>
	HostMissing = 4,

	/// <summary>The host has no endpoint that the tool can work on: the host that the tile follows has no database, or no desktop.</summary>
	NoEndpoint = 5,

	/// <summary>The tile names an endpoint that the host does not have any more, or one that the tool cannot work on.</summary>
	EndpointMissing = 6,
}

/// <summary>
/// What one tile works on at the moment. It says where a tool can be started and holds nothing of a session: that a target is <see cref="TargetState.Ready"/> does not mean that anything is
/// connected, and a restored layout never connects by itself.
/// </summary>
/// <param name="Tile">The tile.</param>
/// <param name="Kind">The tool of the tile.</param>
/// <param name="State">What the tile works on, or why it does not work on anything.</param>
/// <param name="Profile">The host: the one that the tile works on, or the one that is missing, or the one that has no usable endpoint; <see cref="Guid.Empty"/> when there is none.</param>
/// <param name="Endpoint">The endpoint of the host that the tile works on, or the one that is missing; <see cref="Guid.Empty"/> when there is none.</param>
/// <param name="EndpointKind">The kind of that endpoint (<c>ssh</c>, <c>ftp</c>, <c>postgresql</c>, <c>rdp</c>), or the empty text.</param>
/// <param name="Environment">What kind of host it is, when the host is known: a production host is shown and guarded as one.</param>
/// <param name="Candidates">How many endpoints of the host the tool could work on: more than one means that the person can choose, and that one was chosen for them when they did not.</param>
public sealed record TileTarget(
	TileId Tile,
	TileKind Kind,
	TargetState State,
	Guid Profile,
	Guid Endpoint,
	string EndpointKind,
	HostEnvironment Environment,
	int Candidates)
{
	/// <summary>Whether a tool can be started: the tile has what it needs, a host or this computer.</summary>
	public bool CanStart
		=> State is TargetState.Local or TargetState.Ready;

	/// <summary>
	/// Whether <paramref name="other"/> is the same place for the same tool: a session that was open on this target is still right for <paramref name="other"/>. The environment and the number of
	/// candidates are not part of it: they change how the tile looks and not what it is connected to.
	/// </summary>
	public bool IsSameTargetAs(TileTarget other)
	{
		ArgumentNullException.ThrowIfNull(other);

		return Tile == other.Tile && Kind == other.Kind && State == other.State && Profile == other.Profile && Endpoint == other.Endpoint;
	}
}
