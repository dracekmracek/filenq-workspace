// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Workspace.Tiles;

/// <summary>Which host a tile works on.</summary>
public enum HostBindingMode
{
	/// <summary>No host: the tile works on this computer, or has not been given a host yet.</summary>
	None = 0,

	/// <summary>The tile follows the host that the workspace is on: when that host changes, so does the tile.</summary>
	Linked = 1,

	/// <summary>The tile stays on one host, whatever host the workspace is on.</summary>
	Pinned = 2,
}

/// <summary>
/// The host a tile works on. A host is named by the identity of its profile, never by an address or a secret, so that a layout that is saved, copied
/// or sent to a support person says nothing that is private.
/// </summary>
/// <param name="Mode">How the tile gets its host.</param>
/// <param name="Profile">The identity of the host's profile when <paramref name="Mode"/> is <see cref="HostBindingMode.Pinned"/>, otherwise <see cref="Guid.Empty"/>.</param>
public readonly record struct HostBinding(HostBindingMode Mode, Guid Profile)
{
	/// <summary>No host.</summary>
	public static HostBinding None
		=> default;

	/// <summary>Follows the host of the workspace.</summary>
	public static HostBinding Linked
		=> new(HostBindingMode.Linked, Guid.Empty);

	/// <summary>Stays on the host whose profile has the identity <paramref name="profile"/>.</summary>
	public static HostBinding Pinned(Guid profile)
		=> new(HostBindingMode.Pinned, profile);
}
