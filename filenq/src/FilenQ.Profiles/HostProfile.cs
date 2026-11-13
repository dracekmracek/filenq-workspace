// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Profiles.Endpoints;

namespace FilenQ.Profiles;

/// <summary>How careful the user interface must be with a host. A production host is visibly distinguished and guarded.</summary>
public enum HostEnvironment
{
	Unspecified = 0,
	Development = 1,
	Test = 2,
	Production = 3,
}

/// <summary>
/// One server as the user thinks of it: a name, an address, labels, and the ways to reach it (<see cref="Endpoints"/>). The profile ties
/// the file location, the shell, the desktop and the databases of that server together. It holds references to secrets and never the
/// secrets themselves, and it does not hold the connection state, which exists only while a session is open.
/// </summary>
/// <remarks>
/// Profiles are immutable and are changed through <see cref="ProfileStore"/>. Equality of two profiles does not look inside
/// <see cref="Labels"/> or <see cref="Endpoints"/> (they are arrays); compare the JSON text, as the tests do.
/// </remarks>
public sealed record HostProfile
{
	public required Guid Id { get; init; }

	/// <summary>The name that tabs and lists show. Unique among the profiles of a store, ignoring case.</summary>
	public required string Name { get; init; }

	/// <summary>DNS name or IP literal in canonical form (<see cref="HostAddress"/>). No port, no scheme.</summary>
	public required string Address { get; init; }

	public HostEnvironment Environment { get; init; }

	public ImmutableArray<string> Labels { get; init; } = [];

	public string? Notes { get; init; }

	/// <summary>The folder that the local file view opens when the profile is used.</summary>
	public string? DefaultLocalFolder { get; init; }

	/// <summary>Key of the workspace layout that opens with this profile (a built-in preset such as <c>sysadmin</c>, or a user layout).</summary>
	public string? PreferredLayout { get; init; }

	public ImmutableArray<ProfileEndpoint> Endpoints { get; init; } = [];

	/// <summary>Set by the store: 1 for a new profile, plus one for every update. An update must carry the version it was based on.</summary>
	public int Version { get; init; } = 1;

	public DateTimeOffset CreatedUtc { get; init; }

	public DateTimeOffset ModifiedUtc { get; init; }

	/// <summary>A fresh identity for a profile or for an endpoint. Version 7 identifiers sort by creation time, which keeps a file written in creation order.</summary>
	public static Guid NewId()
		=> Guid.CreateVersion7();
}
