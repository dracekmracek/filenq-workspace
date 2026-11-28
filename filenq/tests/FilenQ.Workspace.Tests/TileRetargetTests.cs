// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Profiles;
using FilenQ.Workspace.Binding;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

[TestClass]
public sealed class TileRetargetTests
{
	private static readonly Guid None = Guid.Empty;

	private static TileTarget Target(int tile, TargetState state, int profile = 0, int endpoint = 0, HostEnvironment environment = HostEnvironment.Unspecified, TileKind kind = TileKind.Terminal, int candidates = 0)
		=> new(new TileId(tile), kind, state, profile == 0 ? None : H.G(profile), endpoint == 0 ? None : H.G(endpoint), endpoint == 0 ? string.Empty : "ssh", environment, candidates);

	private static TileLayout Squares()
		=> TilePresets.FourSquares(
			L.Files(),
			L.Terminal(HostBinding.Linked),
			L.Sql(HostBinding.Pinned(H.G(1), H.G(12))),
			TileContent.Of(TileKind.RemoteDesktop, HostBinding.Linked));

	private static HostDirectory TwoHosts()
		=> H.Directory(
			H.Host(1, HostEnvironment.Test, H.Ssh(11), H.Postgres(12)),
			H.Host(2, HostEnvironment.Production, H.Ssh(21), H.Rdp(23)));

	[TestMethod]
	public void Nothing_is_a_change_when_nothing_is_different()
	{
		ImmutableArray<TileTarget> targets = TileTargets.Resolve(Squares(), H.G(1), TwoHosts());

		Assert.IsTrue(TileRetarget.Compare(targets, targets).IsEmpty);
		Assert.IsTrue(TileRetarget.Compare(targets, TileTargets.Resolve(Squares(), H.G(1), TwoHosts())).IsEmpty);
		Assert.IsTrue(TileRetarget.Compare([], []).IsEmpty);
		Assert.IsTrue(TileRetarget.OnLinkedHostChange(Squares(), H.G(1), H.G(1), TwoHosts()).IsEmpty);
		Assert.IsTrue(TileRetarget.OnLinkedHostChange(Squares(), None, None, TwoHosts()).IsEmpty);
	}

	[TestMethod]
	public void A_change_of_host_changes_the_tiles_that_follow_it_and_no_other()
	{
		ImmutableArray<TargetChange> changes = TileRetarget.OnLinkedHostChange(Squares(), H.G(1), H.G(2), TwoHosts());

		Assert.AreEqual(2, changes.Length, "The files tile has no host and the SQL tile stays on its own.");

		Assert.AreEqual(new TileId(2), changes[0].Tile);
		Assert.AreEqual(Target(2, TargetState.Ready, 1, 11, HostEnvironment.Test, candidates: 1), changes[0].Before);
		Assert.AreEqual(Target(2, TargetState.Ready, 2, 21, HostEnvironment.Production, candidates: 1), changes[0].After);
		Assert.IsTrue(changes[0].EndsSession, "The shell on the old host must not stay in a tile that now says another host.");
		Assert.IsTrue(changes[0].EntersProduction);

		Assert.AreEqual(new TileId(4), changes[1].Tile);
		Assert.AreEqual(TargetState.NoEndpoint, changes[1].Before!.State);
		Assert.AreEqual(TargetState.Ready, changes[1].After!.State);
		Assert.IsFalse(changes[1].EndsSession, "There was nothing to end: the first host has no desktop.");
		Assert.IsTrue(changes[1].EntersProduction);
	}

	[TestMethod]
	public void A_tile_that_worked_on_this_computer_ends_that_session_when_it_starts_to_follow_a_host()
	{
		TileLayout layout = TilePresets.TwoColumns(L.Terminal(HostBinding.Linked), L.Sql(HostBinding.Linked));

		ImmutableArray<TargetChange> changes = TileRetarget.OnLinkedHostChange(layout, None, H.G(1), TwoHosts());

		Assert.AreEqual(2, changes.Length);
		Assert.AreEqual(TargetState.Local, changes[0].Before!.State);
		Assert.IsTrue(changes[0].EndsSession, "The local shell does not become a shell on the host.");
		Assert.IsFalse(changes[0].EntersProduction);
		Assert.AreEqual(TargetState.NeedsHost, changes[1].Before!.State);
		Assert.IsFalse(changes[1].EndsSession, "A tile that waited for a host had no session.");
	}

	[TestMethod]
	public void A_tile_that_stops_following_a_host_ends_its_session_and_goes_back_to_this_computer()
	{
		TileLayout layout = TilePresets.TwoColumns(L.Terminal(HostBinding.Linked), L.Sql(HostBinding.Linked));

		ImmutableArray<TargetChange> changes = TileRetarget.OnLinkedHostChange(layout, H.G(1), None, TwoHosts());

		Assert.AreEqual(TargetState.Local, changes[0].After!.State);
		Assert.IsTrue(changes[0].EndsSession);
		Assert.AreEqual(TargetState.NeedsHost, changes[1].After!.State);
		Assert.IsTrue(changes[1].EndsSession, "The database session of the old host is over, and no other host takes its place.");
	}

	[TestMethod]
	public void A_deleted_host_ends_the_sessions_that_were_on_it_and_a_host_that_comes_back_starts_none()
	{
		TileLayout layout = Squares();
		HostDirectory with = TwoHosts();
		HostDirectory without = H.Directory(H.Host(2, HostEnvironment.Production, H.Ssh(21), H.Rdp(23)));

		ImmutableArray<TargetChange> deleted = TileRetarget.Compare(TileTargets.Resolve(layout, H.G(1), with), TileTargets.Resolve(layout, H.G(1), without));
		ImmutableArray<TargetChange> restored = TileRetarget.Compare(TileTargets.Resolve(layout, H.G(1), without), TileTargets.Resolve(layout, H.G(1), with));

		CollectionAssert.AreEqual(new[] { new TileId(2), new TileId(3), new TileId(4) }, deleted.Select(change => change.Tile).ToArray(), "The terminal follows it, the SQL tile is pinned to it and the desktop waits on it.");
		Assert.IsTrue(deleted.All(change => change.After!.State == TargetState.HostMissing));
		CollectionAssert.AreEqual(new[] { true, true, false }, deleted.Select(change => change.EndsSession).ToArray(), "The desktop tile had no host to end.");
		Assert.IsTrue(restored.All(change => !change.EndsSession), "A host that is back is a place to start a session, not a reason to start one.");
		Assert.IsTrue(restored.All(change => change.After!.State == TargetState.Ready || change.After.State == TargetState.NoEndpoint));
	}

	[TestMethod]
	public void A_host_that_is_edited_to_have_no_endpoint_for_the_tool_ends_the_session()
	{
		TileLayout layout = TilePresets.OneTile(L.Terminal(HostBinding.Linked));
		HostDirectory before = H.Directory(H.Host(1, HostEnvironment.Test, H.Ssh(11)));
		HostDirectory after = H.Directory(H.Host(1, HostEnvironment.Test, H.Ftp(11)));

		TargetChange change = TileRetarget.Compare(TileTargets.Resolve(layout, H.G(1), before), TileTargets.Resolve(layout, H.G(1), after)).Single();

		Assert.AreEqual(TargetState.NoEndpoint, change.After!.State);
		Assert.IsTrue(change.EndsSession);
	}

	[TestMethod]
	public void A_change_of_how_the_tile_looks_is_a_change_that_ends_no_session()
	{
		TileLayout layout = TilePresets.OneTile(L.Terminal(HostBinding.Linked));
		HostDirectory test = H.Directory(H.Host(1, HostEnvironment.Test, H.Ssh(11)));
		HostDirectory production = H.Directory(H.Host(1, HostEnvironment.Production, H.Ssh(11), H.Ssh(12)));

		TargetChange change = TileRetarget.Compare(TileTargets.Resolve(layout, H.G(1), test), TileTargets.Resolve(layout, H.G(1), production)).Single();

		Assert.AreEqual(HostEnvironment.Test, change.Before!.Environment);
		Assert.AreEqual(HostEnvironment.Production, change.After!.Environment);
		Assert.AreEqual(2, change.After.Candidates);
		Assert.IsFalse(change.EndsSession, "The same login on the same host.");
		Assert.IsFalse(change.EntersProduction, "It was on this host already.");
	}

	[TestMethod]
	public void Another_tool_in_a_tile_ends_the_session_of_the_old_one_though_the_login_is_the_same()
	{
		TileTarget terminal = Target(1, TargetState.Ready, 1, 11, kind: TileKind.Terminal);
		TileTarget files = Target(1, TargetState.Ready, 1, 11, kind: TileKind.Files);

		TargetChange change = TileRetarget.Compare([terminal], [files]).Single();

		Assert.IsTrue(change.EndsSession);
	}

	[TestMethod]
	public void A_tile_that_is_new_has_nothing_to_end_and_a_tile_that_is_gone_ends_its_own()
	{
		TileTarget kept = Target(1, TargetState.Ready, 1, 11);
		TileTarget gone = Target(2, TargetState.Ready, 1, 11);
		TileTarget goneWaiting = Target(3, TargetState.NeedsHost, kind: TileKind.Sql);
		TileTarget goneLocal = Target(5, TargetState.Local);
		TileTarget added = Target(4, TargetState.Ready, 1, 11);

		ImmutableArray<TargetChange> changes = TileRetarget.Compare([kept, gone, goneWaiting, goneLocal], [added, kept]);

		Assert.AreEqual(4, changes.Length);
		Assert.AreEqual(new TargetChange(new TileId(4), null, added), changes[0], "What is in the new list comes first, in its order.");
		Assert.AreEqual(new TargetChange(new TileId(2), gone, null), changes[1], "Then what is gone, in the order of the old list.");
		Assert.AreEqual(new TargetChange(new TileId(3), goneWaiting, null), changes[2]);
		Assert.AreEqual(new TargetChange(new TileId(5), goneLocal, null), changes[3]);
		CollectionAssert.AreEqual(new[] { false, true, false, true }, changes.Select(change => change.EndsSession).ToArray());
		Assert.IsFalse(changes[0].EntersProduction || changes[1].EntersProduction);
	}

	[TestMethod]
	[DataRow(TargetState.NoHost, false)]
	[DataRow(TargetState.Local, true)]
	[DataRow(TargetState.Ready, true)]
	[DataRow(TargetState.NeedsHost, false)]
	[DataRow(TargetState.HostMissing, false)]
	[DataRow(TargetState.NoEndpoint, false)]
	[DataRow(TargetState.EndpointMissing, false)]
	public void Only_a_tile_that_could_run_a_tool_has_a_session_to_end(TargetState was, bool ends)
	{
		TileTarget before = Target(1, was, was == TargetState.Ready ? 1 : 0, was == TargetState.Ready ? 11 : 0);

		Assert.AreEqual(ends, new TargetChange(new TileId(1), before, null).EndsSession, "gone");
		Assert.AreEqual(ends, new TargetChange(new TileId(1), before, Target(1, TargetState.HostMissing, 9)).EndsSession, "another state");
		Assert.IsFalse(new TargetChange(new TileId(1), null, before).EndsSession, "new");
	}

	[TestMethod]
	public void A_session_ends_when_the_login_or_the_host_is_not_the_same_and_not_otherwise()
	{
		TileTarget ready = Target(1, TargetState.Ready, 1, 11);

		Assert.IsTrue(new TargetChange(new TileId(1), ready, Target(1, TargetState.Ready, 2, 11)).EndsSession, "another host");
		Assert.IsTrue(new TargetChange(new TileId(1), ready, Target(1, TargetState.Ready, 1, 12)).EndsSession, "another login of the same host");
		Assert.IsTrue(new TargetChange(new TileId(1), ready, Target(1, TargetState.Local)).EndsSession, "this computer");
		Assert.IsFalse(new TargetChange(new TileId(1), ready, ready with { Candidates = 3, Environment = HostEnvironment.Production }).EndsSession, "the same login");
		Assert.IsFalse(new TargetChange(new TileId(1), Target(1, TargetState.Local), Target(1, TargetState.Local)).EndsSession, "this computer again");
	}

	[TestMethod]
	public void A_production_host_is_entered_by_a_tile_that_was_not_on_it()
	{
		TileTarget test = Target(1, TargetState.Ready, 1, 11, HostEnvironment.Test);
		TileTarget production = Target(1, TargetState.Ready, 2, 21, HostEnvironment.Production);
		TileTarget otherProduction = Target(1, TargetState.Ready, 3, 31, HostEnvironment.Production);
		TileTarget sameHostOtherLogin = Target(1, TargetState.Ready, 2, 22, HostEnvironment.Production);

		Assert.IsTrue(new TargetChange(new TileId(1), test, production).EntersProduction, "from a test host");
		Assert.IsTrue(new TargetChange(new TileId(1), production, otherProduction).EntersProduction, "from one production host to another");
		Assert.IsTrue(new TargetChange(new TileId(1), Target(1, TargetState.Local), production).EntersProduction, "from this computer");
		Assert.IsTrue(new TargetChange(new TileId(1), null, production).EntersProduction, "a new tile");
		Assert.IsTrue(new TargetChange(new TileId(1), Target(1, TargetState.HostMissing, 2), production).EntersProduction, "from a host that was missing");
		Assert.IsFalse(new TargetChange(new TileId(1), production, sameHostOtherLogin).EntersProduction, "another login of the host that it was on");
		Assert.IsFalse(new TargetChange(new TileId(1), test with { Environment = HostEnvironment.Production }, production with { Profile = H.G(1) }).EntersProduction, "the same host, which became production");
		Assert.IsFalse(new TargetChange(new TileId(1), production, test).EntersProduction, "to a test host");
		Assert.IsFalse(new TargetChange(new TileId(1), test, null).EntersProduction, "gone");
		Assert.IsFalse(new TargetChange(new TileId(1), test, Target(1, TargetState.NoEndpoint, 2, environment: HostEnvironment.Production)).EntersProduction, "a production host that offers nothing to start");
		Assert.IsFalse(new TargetChange(new TileId(1), test, Target(1, TargetState.EndpointMissing, 2, 21, HostEnvironment.Production)).EntersProduction, "a production host whose endpoint is gone");
		Assert.IsFalse(new TargetChange(new TileId(1), test, Target(1, TargetState.Local)).EntersProduction, "this computer");
	}

	[TestMethod]
	public void A_tile_twice_in_a_list_and_a_missing_list_are_refused()
	{
		TileTarget one = Target(1, TargetState.Local);

		Assert.ThrowsExactly<ArgumentException>(() => TileRetarget.Compare([one, one], []));
		Assert.ThrowsExactly<ArgumentException>(() => TileRetarget.Compare([], [one, one]));
		Assert.ThrowsExactly<ArgumentNullException>(() => TileRetarget.Compare(null!, []));
		Assert.ThrowsExactly<ArgumentNullException>(() => TileRetarget.Compare([], null!));
		Assert.ThrowsExactly<ArgumentNullException>(() => TileRetarget.Compare([null!], []));
		Assert.ThrowsExactly<ArgumentNullException>(() => TileRetarget.Compare([], [null!]));
	}

	[TestMethod]
	public void A_change_of_host_is_what_comparing_the_two_resolutions_gives()
	{
		TileLayout layout = Squares();
		HostDirectory hosts = TwoHosts();

		ImmutableArray<TargetChange> direct = TileRetarget.OnLinkedHostChange(layout, H.G(2), H.G(1), hosts);
		ImmutableArray<TargetChange> compared = TileRetarget.Compare(TileTargets.Resolve(layout, H.G(2), hosts), TileTargets.Resolve(layout, H.G(1), hosts));

		CollectionAssert.AreEqual(compared.ToArray(), direct.ToArray());
		Assert.AreNotEqual(0, direct.Length);
		Assert.ThrowsExactly<ArgumentNullException>(() => TileRetarget.OnLinkedHostChange(null!, None, None, hosts));
		Assert.ThrowsExactly<ArgumentNullException>(() => TileRetarget.OnLinkedHostChange(layout, None, None, null!));
	}
}
