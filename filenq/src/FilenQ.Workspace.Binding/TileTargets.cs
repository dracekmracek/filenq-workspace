// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Binding;

/// <summary>
/// Works out what each tile of a layout works on. A tile that is <see cref="HostBindingMode.Linked"/> follows the host that the workspace is on, a tile that is <see cref="HostBindingMode.Pinned"/> stays on
/// its own, and a tile that has none works on this computer or, for a tool that cannot, waits for a host. The result changes with nothing but its three inputs, and a tile is never given a host that it
/// did not ask for: a host that is gone, or has nothing that the tool can use, is a state of its own and is never replaced by this computer or by another host.
/// </summary>
public static class TileTargets
{
	/// <summary>The targets of all the tiles of <paramref name="layout"/>, in reading order.</summary>
	/// <param name="layout">The layout. It must be valid, as every layout that a preset, an edit or the reader gives is.</param>
	/// <param name="linkedHost">The identity of the profile of the host that the workspace is on, or <see cref="Guid.Empty"/> when it is on none.</param>
	/// <param name="hosts">The profiles that exist.</param>
	/// <exception cref="ArgumentNullException">An argument is null.</exception>
	/// <exception cref="ArgumentException">The layout is not valid.</exception>
	public static ImmutableArray<TileTarget> Resolve(TileLayout layout, Guid linkedHost, HostDirectory hosts)
	{
		ArgumentNullException.ThrowIfNull(layout);
		ArgumentNullException.ThrowIfNull(hosts);

		if (TileLayoutValidator.Validate(layout) is { IsEmpty: false } problems)
			throw new ArgumentException("The layout is not valid: " + problems[0].Message, nameof(layout));

		IReadOnlyList<TileNode> tiles = layout.Tiles;
		ImmutableArray<TileTarget>.Builder targets = ImmutableArray.CreateBuilder<TileTarget>(tiles.Count);

		foreach (TileNode tile in tiles)
			targets.Add(ResolveTile(tile, linkedHost, hosts));

		return targets.MoveToImmutable();
	}

	/// <summary>The target of one tile.</summary>
	/// <exception cref="ArgumentNullException">An argument is null.</exception>
	/// <exception cref="ArgumentException">The content of the tile is not one that a layout can hold.</exception>
	public static TileTarget Resolve(TileNode tile, Guid linkedHost, HostDirectory hosts)
	{
		ArgumentNullException.ThrowIfNull(tile);
		ArgumentNullException.ThrowIfNull(hosts);

		if (tile.Content.FindProblem() is { } problem)
			throw new ArgumentException("The content of the tile is not valid: " + problem, nameof(tile));

		return ResolveTile(tile, linkedHost, hosts);
	}

	private static TileTarget ResolveTile(TileNode tile, Guid linkedHost, HostDirectory hosts)
	{
		TileKind kind = tile.Content.Kind;
		HostBinding binding = tile.Content.Host;
		HostUse use = TileKinds.Of(kind).Host;

		if (use == HostUse.Never)
			return new TileTarget(tile.Id, kind, TargetState.NoHost, Guid.Empty, Guid.Empty, string.Empty, HostEnvironment.Unspecified, 0);

		Guid profileId = binding.Mode switch
		{
			HostBindingMode.Pinned => binding.Profile,
			HostBindingMode.Linked => linkedHost,
			_ => Guid.Empty,
		};

		if (profileId == Guid.Empty)
		{
			TargetState without = use == HostUse.Optional ? TargetState.Local : TargetState.NeedsHost;

			return new TileTarget(tile.Id, kind, without, Guid.Empty, Guid.Empty, string.Empty, HostEnvironment.Unspecified, 0);
		}

		if (!hosts.TryGet(profileId, out HostProfile? host))
			return new TileTarget(tile.Id, kind, TargetState.HostMissing, profileId, Guid.Empty, string.Empty, HostEnvironment.Unspecified, 0);

		ImmutableArray<string> kinds = TileEndpointKinds.For(kind);
		int candidates = 0;
		ProfileEndpoint? named = null;

		// Only a pinned binding holds an endpoint: the content of a tile is checked (TileContent.FindProblem) before it gets here.
		Guid wanted = binding.Endpoint;

		foreach (ProfileEndpoint endpoint in host.Endpoints)
		{
			if (kinds.Contains(endpoint.Kind, StringComparer.Ordinal))
				candidates++;

			if (endpoint.Id == wanted)
				named ??= endpoint;
		}

		if (wanted != Guid.Empty)
		{
			if (named is null)
				return new TileTarget(tile.Id, kind, TargetState.EndpointMissing, profileId, wanted, string.Empty, host.Environment, candidates);

			TargetState state = kinds.Contains(named.Kind, StringComparer.Ordinal) ? TargetState.Ready : TargetState.EndpointMissing;

			return new TileTarget(tile.Id, kind, state, profileId, wanted, named.Kind, host.Environment, candidates);
		}

		ProfileEndpoint? first = FirstOfKinds(host, kinds);

		return first is null
			? new TileTarget(tile.Id, kind, TargetState.NoEndpoint, profileId, Guid.Empty, string.Empty, host.Environment, candidates)
			: new TileTarget(tile.Id, kind, TargetState.Ready, profileId, first.Id, first.Kind, host.Environment, candidates);
	}

	/// <summary>The first endpoint of the first kind in <paramref name="kinds"/> that the host has at all: the order of the kinds is the preference, the order of the host's endpoints decides within a kind.</summary>
	private static ProfileEndpoint? FirstOfKinds(HostProfile host, ImmutableArray<string> kinds)
	{
		foreach (string kind in kinds)
		{
			foreach (ProfileEndpoint endpoint in host.Endpoints)
			{
				if (string.Equals(endpoint.Kind, kind, StringComparison.Ordinal))
					return endpoint;
			}
		}

		return null;
	}
}
