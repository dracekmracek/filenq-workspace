// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Profiles;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Binding;

/// <summary>
/// What became of one tile between two resolutions of a layout: it has another target, it has one that it did not have, or it is gone. A tile whose target did not change has no entry.
/// </summary>
/// <param name="Tile">The tile.</param>
/// <param name="Before">What the tile worked on before, or null when the tile is new.</param>
/// <param name="After">What the tile works on now, or null when the tile is gone.</param>
public sealed record TargetChange(TileId Tile, TileTarget? Before, TileTarget? After)
{
	/// <summary>
	/// Whether a session that the tile had must end: the tile worked on something that a tool could run on, and now works on something else, on nothing, or does not exist. A tile that kept a
	/// session on a host that it no longer follows would show one host and talk to another. Nothing is said about starting a new session: that is for a person to do.
	/// </summary>
	public bool EndsSession
		=> Before is { CanStart: true } before && (After is null || !before.IsSameTargetAs(After));

	/// <summary>Whether the tile now works on a production host that it did not work on before. A person is told once, before anything is started on it.</summary>
	public bool EntersProduction
		=> After is { State: TargetState.Ready, Environment: HostEnvironment.Production } after
			&& !(Before is { State: TargetState.Ready } before && before.Profile == after.Profile);
}

/// <summary>Compares what the tiles worked on before a change with what they work on after it.</summary>
public static class TileRetarget
{
	/// <summary>
	/// The tiles whose target is not the same in both lists, in the reading order of <paramref name="after"/>, then the tiles that are gone in the order of <paramref name="before"/>. Targets that
	/// differ only in how the tile looks (the kind of host, the number of candidates) are changes as well, and do not end a session.
	/// </summary>
	/// <exception cref="ArgumentNullException">An argument is null, or an entry is.</exception>
	/// <exception cref="ArgumentException">A tile is in a list twice.</exception>
	public static ImmutableArray<TargetChange> Compare(IReadOnlyList<TileTarget> before, IReadOnlyList<TileTarget> after)
	{
		ArgumentNullException.ThrowIfNull(before);
		ArgumentNullException.ThrowIfNull(after);

		Dictionary<TileId, TileTarget> earlier = [];

		foreach (TileTarget target in before)
		{
			ArgumentNullException.ThrowIfNull(target, nameof(before));

			if (!earlier.TryAdd(target.Tile, target))
				throw new ArgumentException("A tile is in the list twice.", nameof(before));
		}

		ImmutableArray<TargetChange>.Builder changes = ImmutableArray.CreateBuilder<TargetChange>();
		HashSet<TileId> seen = [];

		foreach (TileTarget target in after)
		{
			ArgumentNullException.ThrowIfNull(target, nameof(after));

			if (!seen.Add(target.Tile))
				throw new ArgumentException("A tile is in the list twice.", nameof(after));

			if (!earlier.TryGetValue(target.Tile, out TileTarget? was))
				changes.Add(new TargetChange(target.Tile, null, target));
			else if (was != target)
				changes.Add(new TargetChange(target.Tile, was, target));
		}

		foreach (TileTarget target in before)
		{
			if (!seen.Contains(target.Tile))
				changes.Add(new TargetChange(target.Tile, target, null));
		}

		return changes.ToImmutable();
	}

	/// <summary>What a change of the host that the workspace is on does to the tiles of <paramref name="layout"/>: only the tiles that follow the host, or wait for one, are in the result.</summary>
	/// <param name="layout">The layout.</param>
	/// <param name="from">The host that the workspace was on, or <see cref="Guid.Empty"/>.</param>
	/// <param name="to">The host that it is on now, or <see cref="Guid.Empty"/>.</param>
	/// <param name="hosts">The profiles that exist.</param>
	public static ImmutableArray<TargetChange> OnLinkedHostChange(TileLayout layout, Guid from, Guid to, HostDirectory hosts)
		=> Compare(TileTargets.Resolve(layout, from, hosts), TileTargets.Resolve(layout, to, hosts));
}
