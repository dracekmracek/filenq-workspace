// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Profiles;
using FilenQ.Workspace.Binding;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

[TestClass]
public sealed class TileTargetsTests
{
	private static readonly Guid None = Guid.Empty;

	private static TileTarget Resolve(TileContent content, Guid linked, HostDirectory hosts)
		=> TileTargets.Resolve(TilePresets.OneTile(content), linked, hosts)[0];

	private static TileContent Of(TileKind kind, HostBinding host = default)
		=> TileContent.Of(kind, host);

	[TestMethod]
	[DataRow(TileKind.Empty)]
	[DataRow(TileKind.Hosts)]
	[DataRow(TileKind.Transfers)]
	public void A_tool_that_has_no_host_has_no_target_whatever_the_workspace_is_on(TileKind kind)
	{
		HostDirectory hosts = H.Directory(H.Host(1, HostEnvironment.Production, H.Ssh(11), H.Postgres(12)));

		foreach (Guid linked in new[] { None, H.G(1), H.G(9) })
		{
			TileTarget target = Resolve(Of(kind), linked, hosts);

			Assert.AreEqual(new TileTarget(new TileId(1), kind, TargetState.NoHost, None, None, string.Empty, HostEnvironment.Unspecified, 0), target);
			Assert.IsFalse(target.CanStart);
		}
	}

	[TestMethod]
	[DataRow(TileKind.Files, TargetState.Local)]
	[DataRow(TileKind.Terminal, TargetState.Local)]
	[DataRow(TileKind.Sql, TargetState.NeedsHost)]
	[DataRow(TileKind.RemoteDesktop, TargetState.NeedsHost)]
	public void A_tile_that_has_no_host_works_on_this_computer_when_its_tool_can_and_waits_for_one_when_it_cannot(TileKind kind, TargetState expected)
	{
		HostDirectory hosts = H.Directory(H.Host(1, HostEnvironment.Production, H.Ssh(11), H.Postgres(12), H.Rdp(13)));

		foreach (Guid linked in new[] { None, H.G(1), H.G(9) })
		{
			TileTarget target = Resolve(Of(kind, HostBinding.None), linked, hosts);

			Assert.AreEqual(new TileTarget(new TileId(1), kind, expected, None, None, string.Empty, HostEnvironment.Unspecified, 0), target, "The host of the workspace is not the business of a tile that has none.");
			Assert.AreEqual(expected == TargetState.Local, target.CanStart);
		}
	}

	[TestMethod]
	[DataRow(TileKind.Files, TargetState.Local)]
	[DataRow(TileKind.Terminal, TargetState.Local)]
	[DataRow(TileKind.Sql, TargetState.NeedsHost)]
	[DataRow(TileKind.RemoteDesktop, TargetState.NeedsHost)]
	public void A_linked_tile_that_has_no_host_to_follow_is_a_tile_that_has_none(TileKind kind, TargetState expected)
	{
		HostDirectory hosts = H.Directory(H.Host(1, HostEnvironment.Unspecified, H.Ssh(11), H.Postgres(12), H.Rdp(13)));

		TileTarget target = Resolve(Of(kind, HostBinding.Linked), None, hosts);

		Assert.AreEqual(new TileTarget(new TileId(1), kind, expected, None, None, string.Empty, HostEnvironment.Unspecified, 0), target);
	}

	[TestMethod]
	public void A_linked_tile_follows_the_host_that_the_workspace_is_on()
	{
		HostDirectory hosts = H.Directory(H.Host(1, HostEnvironment.Test, H.Ssh(11)), H.Host(2, HostEnvironment.Production, H.Ssh(21)));

		TileTarget first = Resolve(Of(TileKind.Terminal, HostBinding.Linked), H.G(1), hosts);
		TileTarget second = Resolve(Of(TileKind.Terminal, HostBinding.Linked), H.G(2), hosts);

		Assert.AreEqual(new TileTarget(new TileId(1), TileKind.Terminal, TargetState.Ready, H.G(1), H.G(11), "ssh", HostEnvironment.Test, 1), first);
		Assert.AreEqual(new TileTarget(new TileId(1), TileKind.Terminal, TargetState.Ready, H.G(2), H.G(21), "ssh", HostEnvironment.Production, 1), second);
		Assert.IsTrue(first.CanStart);
	}

	[TestMethod]
	public void A_pinned_tile_stays_on_its_own_host_whatever_the_workspace_is_on()
	{
		HostDirectory hosts = H.Directory(H.Host(1, HostEnvironment.Test, H.Ssh(11)), H.Host(2, HostEnvironment.Production, H.Ssh(21)));

		foreach (Guid linked in new[] { None, H.G(1), H.G(2), H.G(9) })
		{
			TileTarget target = Resolve(Of(TileKind.Terminal, HostBinding.Pinned(H.G(1))), linked, hosts);

			Assert.AreEqual(new TileTarget(new TileId(1), TileKind.Terminal, TargetState.Ready, H.G(1), H.G(11), "ssh", HostEnvironment.Test, 1), target);
		}
	}

	[TestMethod]
	[DataRow(TileKind.Files)]
	[DataRow(TileKind.Terminal)]
	[DataRow(TileKind.Sql)]
	[DataRow(TileKind.RemoteDesktop)]
	public void A_tile_that_follows_a_host_that_is_not_there_says_so_and_is_never_moved_to_this_computer(TileKind kind)
	{
		HostDirectory hosts = H.Directory(H.Host(1, HostEnvironment.Unspecified, H.Ssh(11), H.Postgres(12), H.Rdp(13)));

		TileTarget target = Resolve(Of(kind, HostBinding.Linked), H.G(9), hosts);

		Assert.AreEqual(new TileTarget(new TileId(1), kind, TargetState.HostMissing, H.G(9), None, string.Empty, HostEnvironment.Unspecified, 0), target);
		Assert.IsFalse(target.CanStart);
	}

	[TestMethod]
	[DataRow(TileKind.Files)]
	[DataRow(TileKind.Terminal)]
	[DataRow(TileKind.Sql)]
	[DataRow(TileKind.RemoteDesktop)]
	public void A_pinned_tile_whose_host_was_deleted_says_so_and_is_moved_neither_to_the_host_of_the_workspace_nor_to_this_computer(TileKind kind)
	{
		HostDirectory hosts = H.Directory(H.Host(1, HostEnvironment.Unspecified, H.Ssh(11), H.Postgres(12), H.Rdp(13)));

		TileTarget target = Resolve(Of(kind, HostBinding.Pinned(H.G(9))), H.G(1), hosts);

		Assert.AreEqual(new TileTarget(new TileId(1), kind, TargetState.HostMissing, H.G(9), None, string.Empty, HostEnvironment.Unspecified, 0), target);
	}

	[TestMethod]
	public void A_host_that_has_nothing_that_the_tool_can_work_on_says_so_and_keeps_its_own_kind_of_host()
	{
		HostDirectory hosts = H.Directory(
			H.Host(1, HostEnvironment.Production, H.Ftp(11)),
			H.Host(2, HostEnvironment.Development, H.SqlServer(21), H.Tunnel(22, 23), H.Ssh(23)),
			H.Host(3, HostEnvironment.Test));

		Assert.AreEqual(
			new TileTarget(new TileId(1), TileKind.Terminal, TargetState.NoEndpoint, H.G(1), None, string.Empty, HostEnvironment.Production, 0),
			Resolve(Of(TileKind.Terminal, HostBinding.Linked), H.G(1), hosts),
			"An FTP login is not a shell.");
		Assert.AreEqual(
			new TileTarget(new TileId(1), TileKind.Sql, TargetState.NoEndpoint, H.G(2), None, string.Empty, HostEnvironment.Development, 0),
			Resolve(Of(TileKind.Sql, HostBinding.Linked), H.G(2), hosts),
			"No tool opens a SQL Server database yet.");
		Assert.AreEqual(
			new TileTarget(new TileId(1), TileKind.RemoteDesktop, TargetState.NoEndpoint, H.G(2), None, string.Empty, HostEnvironment.Development, 0),
			Resolve(Of(TileKind.RemoteDesktop, HostBinding.Pinned(H.G(2))), None, hosts));
		Assert.AreEqual(
			new TileTarget(new TileId(1), TileKind.Files, TargetState.NoEndpoint, H.G(3), None, string.Empty, HostEnvironment.Test, 0),
			Resolve(Of(TileKind.Files, HostBinding.Linked), H.G(3), hosts),
			"A host with no endpoint at all.");
	}

	[TestMethod]
	public void The_preferred_kind_comes_first_and_the_order_of_the_host_decides_within_a_kind()
	{
		HostDirectory hosts = H.Directory(
			H.Host(1, HostEnvironment.Unspecified, H.Ftp(11), H.Ssh(12), H.Ssh(13)),
			H.Host(2, HostEnvironment.Unspecified, H.Ftp(21)),
			H.Host(3, HostEnvironment.Unspecified, H.Postgres(31, "b"), H.Postgres(32, "a")));

		TileTarget files = Resolve(Of(TileKind.Files, HostBinding.Linked), H.G(1), hosts);
		TileTarget ftpOnly = Resolve(Of(TileKind.Files, HostBinding.Linked), H.G(2), hosts);
		TileTarget terminal = Resolve(Of(TileKind.Terminal, HostBinding.Linked), H.G(1), hosts);
		TileTarget sql = Resolve(Of(TileKind.Sql, HostBinding.Linked), H.G(3), hosts);

		Assert.AreEqual(H.G(12), files.Endpoint, "SFTP is preferred to FTP even when the FTP login comes first.");
		Assert.AreEqual("ssh", files.EndpointKind);
		Assert.AreEqual(3, files.Candidates, "Two SSH logins and an FTP login.");
		Assert.AreEqual(H.G(21), ftpOnly.Endpoint);
		Assert.AreEqual("ftp", ftpOnly.EndpointKind);
		Assert.AreEqual(1, ftpOnly.Candidates);
		Assert.AreEqual(H.G(12), terminal.Endpoint);
		Assert.AreEqual(2, terminal.Candidates, "The FTP login is not one that a terminal can use.");
		Assert.AreEqual(H.G(31), sql.Endpoint, "The first database of the host.");
		Assert.AreEqual(2, sql.Candidates);
	}

	[TestMethod]
	public void An_endpoint_that_the_tool_cannot_work_on_is_never_chosen()
	{
		HostDirectory hosts = H.Directory(H.Host(1, HostEnvironment.Unspecified, H.Tunnel(11, 14), H.SqlServer(12), H.Rdp(13), H.Ssh(14), H.Ftp(15)));

		Assert.AreEqual(H.G(14), Resolve(Of(TileKind.Terminal, HostBinding.Linked), H.G(1), hosts).Endpoint);
		Assert.AreEqual(H.G(13), Resolve(Of(TileKind.RemoteDesktop, HostBinding.Linked), H.G(1), hosts).Endpoint);
		Assert.AreEqual(TargetState.NoEndpoint, Resolve(Of(TileKind.Sql, HostBinding.Linked), H.G(1), hosts).State);
	}

	[TestMethod]
	public void A_pinned_tile_that_names_an_endpoint_works_on_it_even_when_it_is_not_the_first()
	{
		HostDirectory hosts = H.Directory(H.Host(1, HostEnvironment.Production, H.Postgres(11, "app"), H.Postgres(12, "reports"), H.Ssh(13), H.Ftp(14)));

		TileTarget sql = Resolve(Of(TileKind.Sql, HostBinding.Pinned(H.G(1), H.G(12))), None, hosts);
		TileTarget files = Resolve(Of(TileKind.Files, HostBinding.Pinned(H.G(1), H.G(14))), None, hosts);

		Assert.AreEqual(new TileTarget(new TileId(1), TileKind.Sql, TargetState.Ready, H.G(1), H.G(12), "postgresql", HostEnvironment.Production, 2), sql);
		Assert.AreEqual(new TileTarget(new TileId(1), TileKind.Files, TargetState.Ready, H.G(1), H.G(14), "ftp", HostEnvironment.Production, 2), files, "The FTP login, though the SSH login is preferred.");
	}

	[TestMethod]
	public void An_endpoint_that_the_host_does_not_have_any_more_is_a_state_of_its_own()
	{
		HostDirectory hosts = H.Directory(H.Host(1, HostEnvironment.Production, H.Postgres(11), H.Postgres(12)));

		TileTarget target = Resolve(Of(TileKind.Sql, HostBinding.Pinned(H.G(1), H.G(19))), H.G(1), hosts);

		Assert.AreEqual(new TileTarget(new TileId(1), TileKind.Sql, TargetState.EndpointMissing, H.G(1), H.G(19), string.Empty, HostEnvironment.Production, 2), target, "The others are named so that a person can choose; none is chosen for them.");
		Assert.IsFalse(target.CanStart);
	}

	[TestMethod]
	public void An_endpoint_that_the_tool_cannot_work_on_is_missing_even_when_the_host_has_it()
	{
		HostDirectory hosts = H.Directory(H.Host(1, HostEnvironment.Test, H.Ftp(11), H.Ssh(12), H.Postgres(13)));

		TileTarget terminal = Resolve(Of(TileKind.Terminal, HostBinding.Pinned(H.G(1), H.G(11))), None, hosts);
		TileTarget sql = Resolve(Of(TileKind.Sql, HostBinding.Pinned(H.G(1), H.G(12))), None, hosts);

		Assert.AreEqual(new TileTarget(new TileId(1), TileKind.Terminal, TargetState.EndpointMissing, H.G(1), H.G(11), "ftp", HostEnvironment.Test, 1), terminal);
		Assert.AreEqual(new TileTarget(new TileId(1), TileKind.Sql, TargetState.EndpointMissing, H.G(1), H.G(12), "ssh", HostEnvironment.Test, 1), sql);
	}

	[TestMethod]
	public void When_a_profile_has_two_endpoints_with_one_identity_the_first_is_the_one_that_is_named()
	{
		// A store never makes this; the answer is still the same every time.
		HostDirectory hosts = H.Directory(H.Host(1, HostEnvironment.Unspecified, H.Ftp(11), H.Ssh(11)));

		TileTarget terminal = Resolve(Of(TileKind.Terminal, HostBinding.Pinned(H.G(1), H.G(11))), None, hosts);
		TileTarget files = Resolve(Of(TileKind.Files, HostBinding.Pinned(H.G(1), H.G(11))), None, hosts);

		Assert.AreEqual(TargetState.EndpointMissing, terminal.State, "The first is an FTP login.");
		Assert.AreEqual("ftp", terminal.EndpointKind);
		Assert.AreEqual(TargetState.Ready, files.State);
		Assert.AreEqual("ftp", files.EndpointKind);
	}

	[TestMethod]
	public void An_endpoint_of_a_host_that_is_not_there_is_a_missing_host_and_the_endpoint_is_not_looked_at()
	{
		TileTarget target = Resolve(Of(TileKind.Sql, HostBinding.Pinned(H.G(9), H.G(11))), H.G(1), H.Directory(H.Host(1, HostEnvironment.Unspecified, H.Postgres(11))));

		Assert.AreEqual(new TileTarget(new TileId(1), TileKind.Sql, TargetState.HostMissing, H.G(9), None, string.Empty, HostEnvironment.Unspecified, 0), target);
	}

	[TestMethod]
	public void The_endpoint_of_another_host_is_not_the_endpoint_of_this_one()
	{
		HostDirectory hosts = H.Directory(H.Host(1, HostEnvironment.Unspecified, H.Postgres(11)), H.Host(2, HostEnvironment.Unspecified, H.Postgres(21)));

		TileTarget target = Resolve(Of(TileKind.Sql, HostBinding.Pinned(H.G(1), H.G(21))), None, hosts);

		Assert.AreEqual(TargetState.EndpointMissing, target.State);
		Assert.AreEqual(H.G(1), target.Profile);
	}

	[TestMethod]
	public void A_linked_tile_never_names_an_endpoint_so_the_host_that_it_follows_chooses()
	{
		HostDirectory hosts = H.Directory(H.Host(1, HostEnvironment.Unspecified, H.Postgres(11), H.Postgres(12)), H.Host(2, HostEnvironment.Unspecified, H.Postgres(21)));

		Assert.AreEqual(H.G(11), Resolve(Of(TileKind.Sql, HostBinding.Linked), H.G(1), hosts).Endpoint);
		Assert.AreEqual(H.G(21), Resolve(Of(TileKind.Sql, HostBinding.Linked), H.G(2), hosts).Endpoint);
	}

	[TestMethod]
	public void The_kind_of_host_is_carried_whenever_the_host_is_known_and_is_unspecified_otherwise()
	{
		HostDirectory hosts = H.Directory(H.Host(1, HostEnvironment.Production, H.Ssh(11)));
		TileTarget[] known =
		[
			Resolve(Of(TileKind.Terminal, HostBinding.Linked), H.G(1), hosts),
			Resolve(Of(TileKind.Sql, HostBinding.Linked), H.G(1), hosts),
			Resolve(Of(TileKind.Terminal, HostBinding.Pinned(H.G(1), H.G(19))), None, hosts),
		];
		TileTarget[] unknown =
		[
			Resolve(Of(TileKind.Terminal, HostBinding.Linked), None, hosts),
			Resolve(Of(TileKind.Sql, HostBinding.Linked), None, hosts),
			Resolve(Of(TileKind.Terminal, HostBinding.Linked), H.G(9), hosts),
			Resolve(Of(TileKind.Hosts), H.G(1), hosts),
		];

		CollectionAssert.AreEqual(new[] { TargetState.Ready, TargetState.NoEndpoint, TargetState.EndpointMissing }, known.Select(target => target.State).ToArray());

		foreach (TileTarget target in known)
			Assert.AreEqual(HostEnvironment.Production, target.Environment, target.State.ToString());

		foreach (TileTarget target in unknown)
			Assert.AreEqual(HostEnvironment.Unspecified, target.Environment, target.State.ToString());
	}

	[TestMethod]
	public void The_targets_of_a_layout_are_one_for_each_tile_in_reading_order()
	{
		TileLayout layout = L.Parse("C500(R500(1 2) R500(3 4))", content: number => number switch
		{
			1 => L.Files(),
			2 => L.Terminal(HostBinding.Linked),
			3 => L.Sql(HostBinding.Linked),
			_ => TileContent.Of(TileKind.RemoteDesktop, HostBinding.Linked),
		});
		HostDirectory hosts = H.Directory(H.Host(1, HostEnvironment.Test, H.Ssh(11), H.Postgres(12)));

		ImmutableArray<TileTarget> targets = TileTargets.Resolve(layout, H.G(1), hosts);

		CollectionAssert.AreEqual(layout.Tiles.Select(tile => tile.Id).ToArray(), targets.Select(target => target.Tile).ToArray());
		CollectionAssert.AreEqual(
			new[] { TargetState.Local, TargetState.Ready, TargetState.Ready, TargetState.NoEndpoint },
			targets.Select(target => target.State).ToArray());
		CollectionAssert.AreEqual(new[] { TileKind.Files, TileKind.Terminal, TileKind.Sql, TileKind.RemoteDesktop }, targets.Select(target => target.Kind).ToArray());
	}

	[TestMethod]
	public void Four_squares_follow_one_host_where_it_has_what_each_tool_needs()
	{
		TileLayout layout = TilePresets.FourSquares(L.Files(), L.Terminal(HostBinding.Linked), L.Sql(HostBinding.Linked), TileContent.Of(TileKind.RemoteDesktop, HostBinding.Linked));
		HostDirectory hosts = H.Directory(
			H.Host(1, HostEnvironment.Production, H.Ssh(11), H.Postgres(12)),
			H.Host(2, HostEnvironment.Development, H.Ssh(21), H.Postgres(22), H.Rdp(23)));

		TargetState[] first = [.. TileTargets.Resolve(layout, H.G(1), hosts).Select(target => target.State)];
		TargetState[] second = [.. TileTargets.Resolve(layout, H.G(2), hosts).Select(target => target.State)];
		TargetState[] nobody = [.. TileTargets.Resolve(layout, None, hosts).Select(target => target.State)];

		CollectionAssert.AreEqual(new[] { TargetState.Local, TargetState.Ready, TargetState.Ready, TargetState.NoEndpoint }, first);
		CollectionAssert.AreEqual(new[] { TargetState.Local, TargetState.Ready, TargetState.Ready, TargetState.Ready }, second);
		CollectionAssert.AreEqual(new[] { TargetState.Local, TargetState.Local, TargetState.NeedsHost, TargetState.NeedsHost }, nobody);
	}

	[TestMethod]
	public void Resolving_one_tile_gives_what_resolving_its_layout_gives()
	{
		TileLayout layout = TilePresets.Grid(2, 2, [L.Files(), L.Terminal(HostBinding.Linked), L.Sql(HostBinding.Pinned(H.G(1), H.G(12))), TileContent.Of(TileKind.Hosts)]);
		HostDirectory hosts = H.Directory(H.Host(1, HostEnvironment.Test, H.Ssh(11), H.Postgres(12)));

		ImmutableArray<TileTarget> all = TileTargets.Resolve(layout, H.G(1), hosts);

		for (int index = 0; index < all.Length; index++)
			Assert.AreEqual(all[index], TileTargets.Resolve(layout.Tiles[index], H.G(1), hosts));
	}

	[TestMethod]
	public void The_same_inputs_give_the_same_targets()
	{
		TileLayout layout = L.Squares();
		HostDirectory hosts = H.Directory(H.Host(1, HostEnvironment.Test, H.Ssh(11), H.Postgres(12)));

		CollectionAssert.AreEqual(TileTargets.Resolve(layout, H.G(1), hosts).ToArray(), TileTargets.Resolve(layout, H.G(1), hosts).ToArray());
	}

	[TestMethod]
	public void A_layout_that_is_not_valid_and_a_content_that_cannot_be_held_are_refused()
	{
		TileLayout broken = TilePresets.OneTile(L.Files()) with { Focused = new TileId(99) };
		TileNode tile = new(new TileId(1), TileContent.Of(TileKind.Terminal, new HostBinding(HostBindingMode.Linked, H.G(1))));

		Assert.ThrowsExactly<ArgumentException>(() => TileTargets.Resolve(broken, None, HostDirectory.Empty));
		Assert.ThrowsExactly<ArgumentException>(() => TileTargets.Resolve(tile, None, HostDirectory.Empty));
		Assert.ThrowsExactly<ArgumentException>(() => TileTargets.Resolve(new TileNode(new TileId(1), TileContent.Of((TileKind)42)), None, HostDirectory.Empty));
	}

	[TestMethod]
	public void A_missing_argument_is_refused()
	{
		Assert.ThrowsExactly<ArgumentNullException>(() => TileTargets.Resolve((TileLayout)null!, None, HostDirectory.Empty));
		Assert.ThrowsExactly<ArgumentNullException>(() => TileTargets.Resolve(L.Squares(), None, null!));
		Assert.ThrowsExactly<ArgumentNullException>(() => TileTargets.Resolve((TileNode)null!, None, HostDirectory.Empty));
		Assert.ThrowsExactly<ArgumentNullException>(() => TileTargets.Resolve(L.Squares().Tiles[0], None, null!));
	}

	[TestMethod]
	public void Targets_are_the_same_target_when_what_the_tool_runs_on_is_the_same()
	{
		TileTarget target = new(new TileId(1), TileKind.Sql, TargetState.Ready, H.G(1), H.G(2), "postgresql", HostEnvironment.Test, 1);

		Assert.IsTrue(target.IsSameTargetAs(target with { Environment = HostEnvironment.Production, Candidates = 4 }), "How the tile looks is not what it is connected to.");
		Assert.IsFalse(target.IsSameTargetAs(target with { Tile = new TileId(2) }));
		Assert.IsFalse(target.IsSameTargetAs(target with { Kind = TileKind.Terminal }));
		Assert.IsFalse(target.IsSameTargetAs(target with { State = TargetState.NoEndpoint }));
		Assert.IsFalse(target.IsSameTargetAs(target with { Profile = H.G(3) }));
		Assert.IsFalse(target.IsSameTargetAs(target with { Endpoint = H.G(3) }));
		Assert.ThrowsExactly<ArgumentNullException>(() => target.IsSameTargetAs(null!));
	}
}
