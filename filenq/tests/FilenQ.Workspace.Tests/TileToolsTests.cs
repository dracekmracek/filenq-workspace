// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Profiles;
using FilenQ.Workspace.Binding;
using FilenQ.Workspace.Plans;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

[TestClass]
public sealed class TileToolsTests
{
	[TestMethod]
	public void The_tools_that_a_person_can_put_in_a_tile_are_the_six_in_the_order_of_the_menus_and_not_the_empty_tile()
	{
		CollectionAssert.AreEqual(
			new[] { TileKind.Files, TileKind.Terminal, TileKind.Hosts, TileKind.Sql, TileKind.Transfers, TileKind.RemoteDesktop },
			TileTools.Offered.ToArray());
		Assert.DoesNotContain(TileKind.Empty, TileTools.Offered);
	}

	[TestMethod]
	[DataRow(TileKind.Files, HostBindingMode.Linked)]
	[DataRow(TileKind.Terminal, HostBindingMode.Linked)]
	[DataRow(TileKind.Sql, HostBindingMode.Linked)]
	[DataRow(TileKind.RemoteDesktop, HostBindingMode.Linked)]
	[DataRow(TileKind.Hosts, HostBindingMode.None)]
	[DataRow(TileKind.Transfers, HostBindingMode.None)]
	[DataRow(TileKind.Empty, HostBindingMode.None)]
	public void A_tool_that_can_work_on_a_host_follows_the_host_of_the_workspace_and_one_that_cannot_holds_none(TileKind kind, HostBindingMode expected)
	{
		TileContent content = TileTools.ContentOf(kind);

		Assert.AreEqual(kind, content.Kind);
		Assert.AreEqual(expected, content.Host.Mode);
		Assert.AreEqual(Guid.Empty, content.Host.Profile);
		Assert.AreEqual(Guid.Empty, content.Host.Endpoint);
		Assert.IsNull(content.Location, "A tool that is put in a tile starts where it starts.");
		Assert.IsNull(content.FindProblem());
	}

	[TestMethod]
	public void Every_tool_that_is_offered_is_one_that_a_layout_accepts_in_a_tile_whatever_the_tile_held()
	{
		TileContent[] before =
		[
			TileContent.Empty,
			TileContent.Of(TileKind.Terminal, HostBinding.Pinned(H.G(1), H.G(11)), "/var/log"),
			TileContent.Of(TileKind.Sql, HostBinding.Pinned(H.G(1), H.G(12))),
			TileContent.Of(TileKind.Hosts),
		];

		foreach (TileContent held in before)
		{
			TileLayout layout = TilePresets.OneTile(held);

			foreach (TileKind kind in TileTools.Offered)
			{
				LayoutEdit edit = layout.SetContent(new TileId(1), TileTools.ContentOf(kind));

				Assert.AreEqual(LayoutRefusal.None, edit.Refusal, held.Kind + " to " + kind);
				Assert.IsNull(edit.Layout.Find(new TileId(1))!.Content.FindProblem(), held.Kind + " to " + kind);
				Assert.AreEqual(kind, edit.Layout.Find(new TileId(1))!.Content.Kind);
			}
		}
	}

	[TestMethod]
	public void A_tool_that_is_put_in_a_tile_works_on_the_host_of_the_workspace_when_it_can_and_on_nothing_when_it_cannot()
	{
		HostDirectory hosts = H.Directory(H.Host(1, HostEnvironment.Unspecified, H.Ssh(11), H.Postgres(12), H.Rdp(13)));

		foreach (TileKind kind in TileTools.Offered)
		{
			TileTarget target = TileTargets.Resolve(TilePresets.OneTile(TileTools.ContentOf(kind)), H.G(1), hosts)[0];

			if (kind is TileKind.Hosts or TileKind.Transfers)
			{
				Assert.AreEqual(TargetState.NoHost, target.State, kind.ToString());
			}
			else
			{
				Assert.AreEqual(TargetState.Ready, target.State, kind.ToString());
				Assert.AreEqual(H.G(1), target.Profile, kind.ToString());
			}
		}

		Assert.AreEqual(H.G(11), TileTargets.Resolve(TilePresets.OneTile(TileTools.ContentOf(TileKind.Terminal)), H.G(1), hosts)[0].Endpoint);
		Assert.AreEqual(H.G(12), TileTargets.Resolve(TilePresets.OneTile(TileTools.ContentOf(TileKind.Sql)), H.G(1), hosts)[0].Endpoint);
		Assert.AreEqual(H.G(13), TileTargets.Resolve(TilePresets.OneTile(TileTools.ContentOf(TileKind.RemoteDesktop)), H.G(1), hosts)[0].Endpoint);
	}

	[TestMethod]
	public void The_tools_that_are_offered_are_listed_once_and_are_all_known()
	{
		ImmutableArray<TileKind> offered = TileTools.Offered;

		Assert.HasCount(offered.Length, offered.Distinct());
		Assert.IsTrue(offered.All(TileKinds.IsDefined));
	}
}
