// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Profiles;
using FilenQ.Terminal;
using FilenQ.Workspace.Binding;
using FilenQ.Workspace.Plans;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

/// <summary>
/// What a tile shows, stated as properties that hold for random layouts, random hosts and a random host of the workspace: a plan is made of one thing, it agrees with what the binding says the tile
/// works on, a new name changes nothing about which session it is, and a session is kept or ended by the window exactly when the controller says it is. A failure names the seed.
/// </summary>
[TestClass]
public sealed class TilePlansRandomTests
{
	private const int Runs = 5000;

	private static readonly ImmutableArray<LocalShell> Shells = [new("pwsh", "PowerShell 7", @"C:\Program Files\PowerShell\7\pwsh.exe")];

	private static (List<HostProfile> Profiles, HostDirectory Hosts, TileLayout Layout, Guid Linked) Make(Random random)
	{
		List<HostProfile> profiles = [.. Enumerable.Range(1, random.Next(1, 5)).Select(number => TileTargetsRandomTests.RandomHost(random, number))];

		return (profiles, new HostDirectory(profiles), TileTargetsRandomTests.RandomLayout(random, profiles), TileTargetsRandomTests.RandomLinked(random, profiles));
	}

	private static HostDirectory Renamed(IReadOnlyList<HostProfile> profiles)
		=> new(profiles.Select(profile => profile with
		{
			Name = profile.Name + " (renamed)",
			Endpoints = [.. profile.Endpoints.Select(endpoint => endpoint with { Name = (endpoint.Name ?? "login") + " (renamed)" })],
		}));

	private static void AssertWellFormed(TilePlan plan, string because)
	{
		Assert.IsFalse(string.IsNullOrEmpty(plan.Key), because);

		if (plan.IsChooser)
		{
			Assert.AreEqual("chooser", plan.Key, because);
			Assert.AreEqual(TilePage.None, plan.Page, because);
			Assert.AreEqual(TileCard.None, plan.Card, because);
			Assert.AreEqual(TileCardAction.None, plan.Action, because);
			Assert.IsNull(plan.Parameter, because);

			return;
		}

		if (plan.Page != TilePage.None)
		{
			Assert.AreEqual(TileCard.None, plan.Card, because);
			Assert.AreEqual(TileCardAction.None, plan.Action, because);

			switch (plan.Page)
			{
				case TilePage.Hosts:
					Assert.AreEqual("hosts", plan.Key, because);
					Assert.IsNull(plan.Parameter, because);
					break;

				case TilePage.Transfers:
					Assert.AreEqual("transfers", plan.Key, because);
					Assert.IsNull(plan.Parameter, because);
					break;

				case TilePage.Terminal:
					Assert.StartsWith("terminal|", plan.Key, because);
					Assert.IsTrue(TerminalTarget.TryParse(plan.Parameter, out _) || LocalTerminalTarget.TryParse(plan.Parameter, out _), because + ": the page is given a target that it can read");
					break;

				default:
					Assert.AreEqual(TilePage.Sql, plan.Page, because);
					Assert.StartsWith("sql|", plan.Key, because);
					Assert.IsNotNull(plan.Parameter, because);
					break;
			}

			return;
		}

		Assert.AreNotEqual(TileCard.None, plan.Card, because + ": a plan that is no page and no chooser is a card");
		Assert.AreEqual("card|" + plan.Card, plan.Key, because);
		Assert.IsNull(plan.Parameter, because);

		switch (plan.Action)
		{
			case TileCardAction.None:
				break;

			case TileCardAction.ChooseHost:
				Assert.IsTrue(plan.Card is TileCard.NeedsHost or TileCard.HostMissing, because);
				break;

			case TileCardAction.ShowHosts:
				Assert.IsTrue(plan.Card is TileCard.EndpointMissing or TileCard.NoLogin or TileCard.NoDatabase or TileCard.NoDesktop, because);
				break;

			default:
				Assert.AreEqual(TileCardAction.OpenExplorerTab, plan.Action, because);
				Assert.AreEqual(TileCard.FilesInTab, plan.Card, because);
				break;
		}
	}

	[TestMethod]
	public void Every_plan_of_random_layouts_and_hosts_is_well_formed_and_agrees_with_what_the_binding_says()
	{
		int pages = 0;
		int cards = 0;
		int local = 0;
		int notBuilt = 0;
		int stale = 0;

		for (int run = 0; run < Runs; run++)
		{
			int seed = 7000 + run;
			Random random = new(seed);
			(List<HostProfile> profiles, HostDirectory hosts, TileLayout layout, Guid linked) = Make(random);
			ImmutableArray<TileTarget> targets = TileTargets.Resolve(layout, linked, hosts);

			for (int index = 0; index < layout.Tiles.Count; index++)
			{
				TileNode tile = layout.Tiles[index];
				TileTarget target = targets[index];
				string because = "seed " + seed + " tile " + tile.Id + " " + tile.Content.Kind + " " + target.State;
				TilePlan plan = TilePlans.For(tile.Content, target, hosts, Shells);

				AssertWellFormed(plan, because);
				Assert.AreEqual(plan, TilePlans.For(tile.Content, target, new HostDirectory(profiles), Shells), because + ": the same inputs give the same plan");

				switch (tile.Content.Kind)
				{
					case TileKind.Empty:
						Assert.IsTrue(plan.IsChooser, because);
						break;

					case TileKind.Hosts:
						Assert.AreEqual(TilePage.Hosts, plan.Page, because);
						break;

					case TileKind.Transfers:
						Assert.AreEqual(TilePage.Transfers, plan.Page, because);
						break;

					case TileKind.Files:
						Assert.AreEqual(TileCard.FilesInTab, plan.Card, because);
						break;

					case TileKind.Terminal:
						Assert.AreEqual(target.CanStart, plan.Page == TilePage.Terminal, because + ": a terminal is a page when the tile can start one, and a card when it cannot");

						if (target.State == TargetState.Local)
							Assert.AreEqual("terminal|local|pwsh", plan.Key, because);

						break;

					case TileKind.Sql:
						Assert.AreEqual(target.State == TargetState.Ready, plan.Page == TilePage.Sql, because + ": a database is a page when the tile can start one, and a card when it cannot");
						break;

					default:
						Assert.AreEqual(TileKind.RemoteDesktop, tile.Content.Kind, because);
						Assert.AreEqual(TilePage.None, plan.Page, because + ": nothing shows a remote desktop yet");
						Assert.AreEqual(target.State == TargetState.Ready, plan.Card == TileCard.RemoteDesktopNotBuilt, because);
						break;
				}

				if (plan.Page != TilePage.None)
					pages++;
				else if (plan.Card != TileCard.None)
					cards++;

				if (plan.Key == "terminal|local|pwsh")
					local++;

				if (plan.Card == TileCard.RemoteDesktopNotBuilt)
					notBuilt++;

				if (plan.Card == TileCard.EndpointMissing)
					stale++;
			}
		}

		// The seeds are fixed, so the counts are too; the floors say that every kind of plan was met often.
		Assert.IsTrue(pages > 2000 && cards > 2000 && local > 300 && notBuilt > 300 && stale > 500, $"The cases are too few: {pages} {cards} {local} {notBuilt} {stale}");
	}

	[TestMethod]
	public void A_new_name_for_a_host_or_a_login_never_changes_which_session_a_tile_shows()
	{
		int sessions = 0;

		for (int run = 0; run < Runs; run++)
		{
			int seed = 9000 + run;
			Random random = new(seed);
			(List<HostProfile> profiles, HostDirectory hosts, TileLayout layout, Guid linked) = Make(random);
			HostDirectory renamed = Renamed(profiles);
			ImmutableArray<TileTarget> targets = TileTargets.Resolve(layout, linked, hosts);
			ImmutableArray<TileTarget> renamedTargets = TileTargets.Resolve(layout, linked, renamed);

			CollectionAssert.AreEqual(targets.ToArray(), renamedTargets.ToArray(), "seed " + seed + ": a name is not what a tile works on");

			for (int index = 0; index < layout.Tiles.Count; index++)
			{
				TilePlan plan = TilePlans.For(layout.Tiles[index].Content, targets[index], hosts, Shells);
				TilePlan after = TilePlans.For(layout.Tiles[index].Content, renamedTargets[index], renamed, Shells);

				Assert.AreEqual(plan.Key, after.Key, "seed " + seed + " tile " + layout.Tiles[index].Id);
				Assert.AreEqual(plan.Page, after.Page, "seed " + seed);
				Assert.AreEqual(plan.Action, after.Action, "seed " + seed);

				if (plan.Page is TilePage.Terminal or TilePage.Sql && plan.Key != "terminal|local|pwsh")
				{
					sessions++;
					Assert.AreNotEqual(plan.Parameter, after.Parameter, "seed " + seed + ": the title that the tab carries follows the new name");
				}
			}
		}

		Assert.IsTrue(sessions > 1000, $"The cases are too few: {sessions}");
	}

	[TestMethod]
	public void A_session_is_kept_by_the_window_exactly_when_the_controller_says_that_it_is_kept()
	{
		int kept = 0;
		int ended = 0;

		for (int run = 0; run < Runs; run++)
		{
			int seed = 11000 + run;
			Random random = new(seed);
			(List<HostProfile> profiles, HostDirectory hosts, TileLayout layout, Guid linked) = Make(random);
			Guid other = TileTargetsRandomTests.RandomLinked(random, profiles);
			ImmutableArray<TileTarget> before = TileTargets.Resolve(layout, linked, hosts);
			ImmutableArray<TileTarget> after = TileTargets.Resolve(layout, other, hosts);

			for (int index = 0; index < layout.Tiles.Count; index++)
			{
				TileNode tile = layout.Tiles[index];

				if (tile.Content.Kind is not (TileKind.Terminal or TileKind.Sql))
					continue;

				TilePlan planBefore = TilePlans.For(tile.Content, before[index], hosts, Shells);

				if (planBefore.Page == TilePage.None)
					continue;

				TilePlan planAfter = TilePlans.For(tile.Content, after[index], hosts, Shells);
				bool controllerKeeps = !new TargetChange(tile.Id, before[index], after[index]).EndsSession;
				string because = "seed " + seed + " tile " + tile.Id + " " + tile.Content.Kind + ": " + before[index].State + " to " + after[index].State;

				Assert.AreEqual(before[index].IsSameTargetAs(after[index]), controllerKeeps, because);
				Assert.AreEqual(controllerKeeps, planBefore.Key == planAfter.Key, because + ": the window keeps the page when the key is the same");

				if (controllerKeeps)
					kept++;
				else
					ended++;
			}
		}

		Assert.IsTrue(kept > 500 && ended > 500, $"The cases are too few: {kept} {ended}");
	}
}
