// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;
using FilenQ.Workspace.Binding;
using FilenQ.Workspace.Plans;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

[TestClass]
public sealed class TilePlaceTests
{
	private static readonly HostDirectory Hosts = H.Directory(H.Host(1), H.Host(2));

	private static TileTarget Target(TargetState state, Guid profile = default)
		=> new(new TileId(1), TileKind.Terminal, state, profile, Guid.Empty, string.Empty, HostEnvironment.Unspecified, 0);

	[TestMethod]
	public void A_tile_that_the_controller_does_not_know_is_nowhere()
	{
		Assert.AreEqual(TilePlace.None, TilePlans.Place(null, Hosts));
	}

	[TestMethod]
	public void A_tool_on_this_computer_is_on_this_computer_whatever_host_is_named()
	{
		Assert.AreEqual(TilePlace.ThisComputer, TilePlans.Place(Target(TargetState.Local), Hosts));
		Assert.AreEqual(TilePlace.ThisComputer, TilePlans.Place(Target(TargetState.Local, H.G(2)), Hosts));
	}

	[TestMethod]
	[DataRow(TargetState.Ready)]
	[DataRow(TargetState.NoEndpoint)]
	[DataRow(TargetState.EndpointMissing)]
	public void A_tile_on_a_host_that_exists_is_on_it_by_the_name_that_it_has_now(TargetState state)
	{
		TilePlace place = TilePlans.Place(Target(state, H.G(2)), Hosts);

		Assert.AreEqual(TilePlaceKind.Host, place.Kind);
		Assert.AreEqual("host-2", place.Name);
		Assert.AreEqual(TilePlace.OnHost("host-2"), place);
	}

	[TestMethod]
	[DataRow(TargetState.Ready)]
	[DataRow(TargetState.NoEndpoint)]
	[DataRow(TargetState.EndpointMissing)]
	[DataRow(TargetState.HostMissing)]
	public void A_tile_on_a_host_that_is_not_among_the_hosts_is_on_a_host_that_is_gone(TargetState state)
	{
		Assert.AreEqual(TilePlace.MissingHost, TilePlans.Place(Target(state, H.G(9)), Hosts));
		Assert.AreEqual(TilePlace.MissingHost, TilePlans.Place(Target(state), Hosts));
	}

	[TestMethod]
	public void A_host_that_exists_is_named_even_when_the_tile_is_told_it_is_missing()
	{
		Assert.AreEqual(TilePlace.MissingHost, TilePlans.Place(Target(TargetState.HostMissing, H.G(1)), Hosts), "The controller says that the host is gone, and the title bar says what the controller says.");
	}

	[TestMethod]
	public void A_tile_that_waits_for_a_host_says_that_none_is_chosen_yet()
	{
		Assert.AreEqual(TilePlace.NoHostYet, TilePlans.Place(Target(TargetState.NeedsHost), Hosts));
		Assert.AreEqual(TilePlace.NoHostYet, TilePlans.Place(Target(TargetState.NeedsHost, H.G(1)), Hosts));
	}

	[TestMethod]
	public void A_tool_that_has_no_host_is_nowhere_whatever_host_is_named()
	{
		Assert.AreEqual(TilePlace.None, TilePlans.Place(Target(TargetState.NoHost), Hosts));
		Assert.AreEqual(TilePlace.None, TilePlans.Place(Target(TargetState.NoHost, H.G(1)), Hosts));
	}

	[TestMethod]
	public void A_place_holds_a_name_only_when_it_is_on_a_host()
	{
		Assert.AreEqual(string.Empty, TilePlace.None.Name);
		Assert.AreEqual(string.Empty, TilePlace.ThisComputer.Name);
		Assert.AreEqual(string.Empty, TilePlace.MissingHost.Name);
		Assert.AreEqual(string.Empty, TilePlace.NoHostYet.Name);
		Assert.AreEqual(TilePlaceKind.None, TilePlace.None.Kind);
		Assert.AreEqual(TilePlaceKind.ThisComputer, TilePlace.ThisComputer.Kind);
		Assert.AreEqual(TilePlaceKind.MissingHost, TilePlace.MissingHost.Kind);
		Assert.AreEqual(TilePlaceKind.NoHostYet, TilePlace.NoHostYet.Kind);
		Assert.AreEqual(new TilePlace(TilePlaceKind.Host, "x"), TilePlace.OnHost("x"));
	}
}
