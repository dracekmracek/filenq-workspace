// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Profiles;
using FilenQ.Workspace.Binding;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

[TestClass]
public sealed class BuiltInLayoutsTests
{
	private static TileLayout Layout(string key)
		=> BuiltInLayouts.Create(key) ?? throw new InvalidOperationException(key + " has no layout.");

	[TestMethod]
	public void The_keys_are_single_pair_and_sysadmin_in_the_order_of_a_list()
	{
		CollectionAssert.AreEqual(new[] { "single", "pair", "sysadmin" }, BuiltInLayouts.Keys.ToArray());
		Assert.AreEqual("single", BuiltInLayouts.SingleKey);
		Assert.AreEqual("pair", BuiltInLayouts.PairKey);
		Assert.AreEqual("sysadmin", BuiltInLayouts.SysadminKey);
	}

	[TestMethod]
	public void Every_key_is_one_that_a_profile_accepts_as_its_preferred_layout()
	{
		foreach (string key in BuiltInLayouts.Keys)
		{
			ImmutableArray<ProfileProblem> problems = ProfileValidator.Validate(H.Host(1) with { PreferredLayout = key });

			Assert.IsFalse(problems.Any(problem => problem.Path == "PreferredLayout"), key + ": " + string.Join("; ", problems.Select(problem => problem.Message)));
		}
	}

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow(" ")]
	[DataRow("Sysadmin")]
	[DataRow("SINGLE")]
	[DataRow("sysadmin ")]
	[DataRow("builtin:sysadmin")]
	[DataRow("four")]
	[DataRow("workspace:11111111-1111-1111-1111-111111111111")]
	public void Anything_that_is_not_a_key_is_not_built_in_and_has_no_layout(string? key)
	{
		Assert.IsFalse(BuiltInLayouts.IsBuiltIn(key));
		Assert.IsNull(BuiltInLayouts.Create(key));
	}

	[TestMethod]
	public void Every_key_makes_a_layout_that_passes_the_validator_and_survives_the_file_form()
	{
		foreach (string key in BuiltInLayouts.Keys)
		{
			TileLayout layout = Layout(key);

			Assert.IsTrue(BuiltInLayouts.IsBuiltIn(key), key);
			Assert.IsTrue(TileLayoutValidator.Validate(layout).IsEmpty, key);

			LayoutReadResult read = TileLayoutJson.Read(TileLayoutJson.Write(layout));

			Assert.AreEqual(LayoutReadStatus.Ok, read.Status, key);
			Assert.AreEqual(layout, read.Layout, key);
		}
	}

	[TestMethod]
	public void Each_call_makes_a_layout_of_its_own_that_equals_the_others_and_has_the_focus_on_the_first_tile()
	{
		foreach (string key in BuiltInLayouts.Keys)
		{
			TileLayout first = Layout(key);

			Assert.AreEqual(first, Layout(key), key);
			Assert.AreEqual(first.Tiles[0].Id, first.Focused, key);
			Assert.IsNull(first.Zoomed, key);
		}
	}

	[TestMethod]
	public void The_shapes_and_the_tools_are_the_ones_that_the_documents_state()
	{
		Assert.AreEqual("1", L.Shape(Layout("single")));
		Assert.AreEqual("C500(1 2)", L.Shape(Layout("pair")));
		Assert.AreEqual("R500(C500(1 2) C500(3 4))", L.Shape(Layout("sysadmin")));

		CollectionAssert.AreEqual(new[] { TileKind.Files }, Layout("single").Tiles.Select(tile => tile.Content.Kind).ToArray());
		CollectionAssert.AreEqual(new[] { TileKind.Files, TileKind.Terminal }, Layout("pair").Tiles.Select(tile => tile.Content.Kind).ToArray());
		CollectionAssert.AreEqual(new[] { TileKind.Files, TileKind.Terminal, TileKind.Hosts, TileKind.Sql }, Layout("sysadmin").Tiles.Select(tile => tile.Content.Kind).ToArray());
	}

	[TestMethod]
	public void A_tile_that_can_use_a_host_follows_the_host_of_the_workspace_and_none_has_a_place_or_a_host_of_its_own()
	{
		foreach (string key in BuiltInLayouts.Keys)
		{
			foreach (TileNode tile in Layout(key).Tiles)
			{
				HostBinding expected = tile.Content.Kind == TileKind.Hosts ? HostBinding.None : HostBinding.Linked;

				Assert.AreEqual(expected, tile.Content.Host, key + " tile " + tile.Id);
				Assert.IsNull(tile.Content.Location, key + " tile " + tile.Id);
			}
		}
	}

	[TestMethod]
	public void On_a_workspace_with_no_host_the_layouts_work_on_this_computer_and_the_database_waits_for_a_host()
	{
		TargetState[] single = [.. TileTargets.Resolve(Layout("single"), Guid.Empty, H.Directory()).Select(target => target.State)];
		TargetState[] pair = [.. TileTargets.Resolve(Layout("pair"), Guid.Empty, H.Directory()).Select(target => target.State)];
		TargetState[] sysadmin = [.. TileTargets.Resolve(Layout("sysadmin"), Guid.Empty, H.Directory()).Select(target => target.State)];

		CollectionAssert.AreEqual(new[] { TargetState.Local }, single);
		CollectionAssert.AreEqual(new[] { TargetState.Local, TargetState.Local }, pair);
		CollectionAssert.AreEqual(new[] { TargetState.Local, TargetState.Local, TargetState.NoHost, TargetState.NeedsHost }, sysadmin);
	}

	[TestMethod]
	public void On_a_workspace_on_a_host_with_a_login_and_a_database_every_tile_that_uses_a_host_is_ready()
	{
		HostProfile host = H.Host(1, endpoints: [H.Ssh(2), H.Postgres(3)]);
		HostDirectory hosts = H.Directory(host);

		TileTarget[] targets = [.. TileTargets.Resolve(Layout("sysadmin"), host.Id, hosts)];

		CollectionAssert.AreEqual(new[] { TargetState.Ready, TargetState.Ready, TargetState.NoHost, TargetState.Ready }, targets.Select(target => target.State).ToArray());
		CollectionAssert.AreEqual(new[] { "ssh", "ssh", string.Empty, "postgresql" }, targets.Select(target => target.EndpointKind).ToArray());
		Assert.AreEqual(H.G(2), targets[0].Endpoint);
		Assert.AreEqual(H.G(3), targets[3].Endpoint);
	}

	[TestMethod]
	public void On_a_host_that_is_gone_a_tile_says_so_and_is_not_moved_to_this_computer()
	{
		TargetState[] states = [.. TileTargets.Resolve(Layout("sysadmin"), H.G(9), H.Directory()).Select(target => target.State)];

		CollectionAssert.AreEqual(new[] { TargetState.HostMissing, TargetState.HostMissing, TargetState.NoHost, TargetState.HostMissing }, states);
	}
}
