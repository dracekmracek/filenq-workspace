// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Workspace.Binding;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

/// <summary>
/// Random hosts, random layouts and a random host of the workspace, and the rules of binding stated as properties that every result must have, so that no case that
/// somebody thought of in a test is the only one that is looked at. A failure names the seed.
/// </summary>
[TestClass]
public sealed class TileTargetsRandomTests
{
	private const int Runs = 1500;
	private static readonly Guid None = Guid.Empty;
	internal static readonly Guid MissingHost = H.G(9000);
	internal static readonly Guid MissingEndpoint = H.G(9001);

	internal static HostProfile RandomHost(Random random, int number)
	{
		HostEnvironment[] environments = [HostEnvironment.Unspecified, HostEnvironment.Development, HostEnvironment.Test, HostEnvironment.Production];
		bool full = random.Next(5) < 2;
		int count = full ? 8 : random.Next(0, 7);
		List<ProfileEndpoint> endpoints = [];

		for (int index = 0; index < count; index++)
		{
			int id = (number * 100) + index + 1;

			// A full host has one of each kind and a second login of two of them, in a random order, so that a tool has something to choose from.
			endpoints.Add((full ? index : random.Next(6)) switch
			{
				0 => H.Ssh(id),
				1 => H.Ftp(id),
				2 => H.Postgres(id, "db" + index),
				3 => H.SqlServer(id),
				4 => H.Rdp(id),
				5 => H.Tunnel(id, id),
				6 => H.Ssh(id),
				_ => H.Postgres(id, "db" + index),
			});
		}

		if (full)
			Shuffle(random, endpoints);

		return H.Host(number, environments[random.Next(environments.Length)], [.. endpoints]);
	}

	private static void Shuffle(Random random, List<ProfileEndpoint> endpoints)
	{
		for (int index = endpoints.Count - 1; index > 0; index--)
		{
			int other = random.Next(index + 1);

			(endpoints[index], endpoints[other]) = (endpoints[other], endpoints[index]);
		}
	}

	internal static TileContent RandomContent(Random random, IReadOnlyList<HostProfile> hosts)
	{
		TileKind kind = (TileKind)random.Next(7);

		if (TileKinds.Of(kind).Host == HostUse.Never)
			return TileContent.Of(kind);

		switch (random.Next(7))
		{
			case 0:
				return TileContent.Of(kind);

			case 1:
			case 2:
				return TileContent.Of(kind, HostBinding.Linked);

			case 3:
				return TileContent.Of(kind, HostBinding.Pinned(MissingHost));

			case 4:
				return TileContent.Of(kind, HostBinding.Pinned(hosts[random.Next(hosts.Count)].Id));

			case 5:
				HostProfile host = hosts[random.Next(hosts.Count)];
				Guid endpoint = host.Endpoints.Length == 0 ? MissingEndpoint : host.Endpoints[random.Next(host.Endpoints.Length)].Id;

				return TileContent.Of(kind, HostBinding.Pinned(host.Id, endpoint));

			default:
				// An endpoint of another host, or one that nobody has.
				HostProfile other = hosts[random.Next(hosts.Count)];
				Guid stranger = random.Next(2) == 0 || hosts.Count < 2 ? MissingEndpoint : hosts.First(candidate => candidate.Id != other.Id).Endpoints.FirstOrDefault()?.Id ?? MissingEndpoint;

				return TileContent.Of(kind, HostBinding.Pinned(other.Id, stranger));
		}
	}

	internal static TileLayout RandomLayout(Random random, IReadOnlyList<HostProfile> hosts)
	{
		int rows = random.Next(1, 4);
		int columns = random.Next(1, 4);
		List<TileContent> contents = [];

		for (int index = 0; index < rows * columns; index++)
			contents.Add(RandomContent(random, hosts));

		return TilePresets.Grid(rows, columns, contents);
	}

	internal static Guid RandomLinked(Random random, List<HostProfile> hosts)
		=> random.Next(5) switch
		{
			0 => None,
			1 => MissingHost,
			_ => hosts[random.Next(hosts.Count)].Id,
		};

	[TestMethod]
	public void Every_target_of_random_layouts_and_hosts_obeys_the_rules_of_binding()
	{
		int ready = 0;
		int local = 0;
		int needsHost = 0;
		int hostMissing = 0;
		int noEndpoint = 0;
		int endpointMissing = 0;

		for (int run = 0; run < Runs; run++)
		{
			int seed = 5000 + run;
			Random random = new(seed);
			List<HostProfile> profiles = [.. Enumerable.Range(1, random.Next(1, 5)).Select(number => RandomHost(random, number))];
			HostDirectory directory = new(profiles);
			TileLayout layout = RandomLayout(random, profiles);
			Guid linked = RandomLinked(random, profiles);

			ImmutableArray<TileTarget> targets = TileTargets.Resolve(layout, linked, directory);
			IReadOnlyList<TileNode> tiles = layout.Tiles;

			Assert.AreEqual(tiles.Count, targets.Length, "seed " + seed);

			for (int index = 0; index < tiles.Count; index++)
			{
				CheckRules(tiles[index], targets[index], linked, profiles, "seed " + seed + " tile " + tiles[index].Id);

				switch (targets[index].State)
				{
					case TargetState.Ready: ready++; break;
					case TargetState.Local: local++; break;
					case TargetState.NeedsHost: needsHost++; break;
					case TargetState.HostMissing: hostMissing++; break;
					case TargetState.NoEndpoint: noEndpoint++; break;
					case TargetState.EndpointMissing: endpointMissing++; break;
				}
			}

			CollectionAssert.AreEqual(targets.ToArray(), TileTargets.Resolve(layout, linked, new HostDirectory(profiles)).ToArray(), "seed " + seed + ": the same inputs give the same targets");
			Assert.IsTrue(TileRetarget.Compare(targets, targets).IsEmpty, "seed " + seed);
		}

		// The seeds are fixed, so the counts are too (786, 325, 387, 733, 354 and 881); the floors say that every state was met often.
		Assert.IsTrue(ready > 500 && local > 200 && needsHost > 250 && hostMissing > 500 && noEndpoint > 250 && endpointMissing > 500, $"The cases are too few: {ready} {local} {needsHost} {hostMissing} {noEndpoint} {endpointMissing}.");
	}

	private static void CheckRules(TileNode tile, TileTarget target, Guid linked, IReadOnlyList<HostProfile> profiles, string because)
	{
		TileKind kind = tile.Content.Kind;
		HostBinding binding = tile.Content.Host;
		HostUse use = TileKinds.Of(kind).Host;

		Assert.AreEqual(tile.Id, target.Tile, because);
		Assert.AreEqual(kind, target.Kind, because);
		Assert.AreEqual(target.State is TargetState.Local or TargetState.Ready, target.CanStart, because);

		// The host that the tile asks for: its own, or the one of the workspace, or none.
		Guid asked = binding.Mode switch
		{
			HostBindingMode.Pinned => binding.Profile,
			HostBindingMode.Linked => linked,
			_ => None,
		};
		HostProfile? host = profiles.FirstOrDefault(profile => profile.Id == asked);

		if (use == HostUse.Never)
		{
			Assert.AreEqual(new TileTarget(tile.Id, kind, TargetState.NoHost, None, None, string.Empty, HostEnvironment.Unspecified, 0), target, because);
			return;
		}

		Assert.AreNotEqual(TargetState.NoHost, target.State, because);

		if (asked == None)
		{
			Assert.AreEqual(use == HostUse.Optional ? TargetState.Local : TargetState.NeedsHost, target.State, because);
			Assert.AreEqual(new TileTarget(tile.Id, kind, target.State, None, None, string.Empty, HostEnvironment.Unspecified, 0), target, because);
			return;
		}

		Assert.AreNotEqual(TargetState.Local, target.State, because + ": a tile that asked for a host is never moved to this computer");
		Assert.AreNotEqual(TargetState.NeedsHost, target.State, because);

		if (host is null)
		{
			Assert.AreEqual(new TileTarget(tile.Id, kind, TargetState.HostMissing, asked, None, string.Empty, HostEnvironment.Unspecified, 0), target, because);
			return;
		}

		Assert.AreNotEqual(TargetState.HostMissing, target.State, because);
		Assert.AreEqual(asked, target.Profile, because + ": a tile is never given a host that it did not ask for");
		Assert.AreEqual(host.Environment, target.Environment, because);

		ProfileEndpoint[] served = [.. host.Endpoints.Where(endpoint => TileEndpointKinds.Serves(kind, endpoint))];

		Assert.AreEqual(served.Length, target.Candidates, because);

		Guid wanted = binding.Mode == HostBindingMode.Pinned ? binding.Endpoint : None;

		if (wanted == None)
		{
			if (served.Length == 0)
			{
				Assert.AreEqual(TargetState.NoEndpoint, target.State, because);
				Assert.AreEqual(None, target.Endpoint, because);
				return;
			}

			// The first of the preferred kind that the host has; within a kind, the first in the order of the host.
			string preferred = TileEndpointKinds.For(kind).First(name => served.Any(endpoint => endpoint.Kind == name));
			ProfileEndpoint expected = served.First(endpoint => endpoint.Kind == preferred);

			Assert.AreEqual(TargetState.Ready, target.State, because);
			Assert.AreEqual(expected.Id, target.Endpoint, because);
			Assert.AreEqual(expected.Kind, target.EndpointKind, because);
			return;
		}

		ProfileEndpoint? named = host.Endpoints.FirstOrDefault(endpoint => endpoint.Id == wanted);

		Assert.AreEqual(wanted, target.Endpoint, because + ": the endpoint that was named is the one that is reported");

		if (named is null)
		{
			Assert.AreEqual(TargetState.EndpointMissing, target.State, because);
			Assert.AreEqual(string.Empty, target.EndpointKind, because);
		}
		else
		{
			Assert.AreEqual(TileEndpointKinds.Serves(kind, named) ? TargetState.Ready : TargetState.EndpointMissing, target.State, because);
			Assert.AreEqual(named.Kind, target.EndpointKind, because);
		}
	}

	[TestMethod]
	public void A_change_of_host_touches_the_tiles_that_follow_it_and_only_them()
	{
		int tilesChanged = 0;
		int sessionsEnded = 0;

		for (int run = 0; run < Runs; run++)
		{
			int seed = 8000 + run;
			Random random = new(seed);
			List<HostProfile> profiles = [.. Enumerable.Range(1, random.Next(1, 5)).Select(number => RandomHost(random, number))];
			HostDirectory directory = new(profiles);
			TileLayout layout = RandomLayout(random, profiles);
			Guid from = RandomLinked(random, profiles);
			Guid to = RandomLinked(random, profiles);

			ImmutableArray<TargetChange> changes = TileRetarget.OnLinkedHostChange(layout, from, to, directory);
			ImmutableArray<TileTarget> before = TileTargets.Resolve(layout, from, directory);
			ImmutableArray<TileTarget> after = TileTargets.Resolve(layout, to, directory);

			Assert.AreEqual(changes.Length, changes.Select(change => change.Tile).Distinct().Count(), "seed " + seed);

			foreach (TargetChange change in changes)
			{
				TileNode tile = layout.Tiles.Single(candidate => candidate.Id == change.Tile);

				Assert.AreEqual(HostBindingMode.Linked, tile.Content.Host.Mode, $"seed {seed} tile {change.Tile}: only a tile that follows the host of the workspace is touched by a change of it");
				Assert.AreNotEqual(change.Before, change.After, "seed " + seed);
				Assert.AreEqual(before.Single(target => target.Tile == change.Tile), change.Before, "seed " + seed);
				Assert.AreEqual(after.Single(target => target.Tile == change.Tile), change.After, "seed " + seed);

				if (change.EndsSession)
					Assert.IsTrue(change.Before!.CanStart, "seed " + seed);

				tilesChanged++;
				sessionsEnded += change.EndsSession ? 1 : 0;
			}

			// Every tile that is not in the changes has the target that it had.
			foreach (TileTarget target in after)
			{
				if (!changes.Any(change => change.Tile == target.Tile))
					Assert.AreEqual(before.Single(candidate => candidate.Tile == target.Tile), target, "seed " + seed);
			}

			if (from == to)
				Assert.IsTrue(changes.IsEmpty, "seed " + seed);
		}

		// Fixed seeds: 721 changes, 352 of which end a session.
		Assert.IsTrue(tilesChanged > 450 && sessionsEnded > 220, $"The cases are too few: {tilesChanged} {sessionsEnded}.");
	}
}
