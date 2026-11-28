// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Profiles;
using FilenQ.Workspace.Binding;
using FilenQ.Workspace.Controller;
using FilenQ.Workspace.Storage;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

/// <summary>Changing the workspace that is shown: the layout, the host that it is on and the hosts that exist, and what each says about the sessions of the tiles.</summary>
[TestClass]
public sealed class WorkspaceControllerEditTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	/// <summary>A workspace of four squares that is on the first of the hosts, which have a login and a database, so that three tiles work on it.</summary>
	private async Task<ControllerFixture> OpenOnHostAsync(params int[] hostNumbers)
	{
		ControllerFixture f = new();

		try
		{
			await f.OpenAsync(Token, new WorkspaceTabTarget(host: H.G(hostNumbers[0])), ControllerFixture.Hosts(hostNumbers));
		}
		catch
		{
			await f.DisposeAsync();

			throw;
		}

		return f;
	}

	private static string Text(TileLayout layout)
		=> TileLayoutJson.Write(layout);

	[TestMethod]
	public async Task A_split_adds_a_tile_that_is_new_in_the_answer_ends_no_session_and_is_written_when_flushed()
	{
		await using ControllerFixture f = await OpenOnHostAsync(1);
		HostDirectory hosts = ControllerFixture.Hosts(1);
		TileId files = f.TileOf(TileKind.Files);
		long revision = f.Snapshot.Revision;

		WorkspaceEditResult result = f.Controller.Edit(layout => layout.Split(files, SplitDirection.Columns, TileContent.Of(TileKind.Terminal, HostBinding.Linked)));

		Assert.AreEqual(WorkspaceEditOutcome.Changed, result.Outcome);
		Assert.IsTrue(result.Changed);
		Assert.AreEqual(LayoutRefusal.None, result.Refusal);
		TargetChange added = result.Changes.Single();
		Assert.IsNull(added.Before);
		Assert.AreEqual(TargetState.Ready, added.After!.State);
		Assert.AreEqual(TileKind.Terminal, added.After.Kind);
		Assert.IsFalse(added.EndsSession);
		Assert.AreEqual(5, f.Snapshot.Workspace!.Layout.TileCount);
		Assert.AreEqual(5, f.Snapshot.Targets.Length);
		Assert.IsGreaterThan(revision, f.Snapshot.Revision);
		ControllerFixture.AssertConsistent(f.Snapshot, hosts);

		await f.Controller.FlushAsync(Token);

		Assert.IsFalse(f.Snapshot.HasUnsavedChanges);
		Assert.AreEqual(Text(f.Snapshot.Workspace.Layout), Text((await f.OnDiskAsync(Token)).Workspaces.Single().Layout));
	}

	[TestMethod]
	public async Task Closing_a_tile_that_works_on_a_host_says_that_its_session_ends()
	{
		await using ControllerFixture f = await OpenOnHostAsync(1);
		HostDirectory hosts = ControllerFixture.Hosts(1);
		TileId terminal = f.TileOf(TileKind.Terminal);
		TileTarget before = f.Snapshot.TargetOf(terminal)!;

		WorkspaceEditResult result = f.Controller.Edit(layout => layout.Close(terminal));

		Assert.IsTrue(result.Changed);
		TargetChange gone = result.Changes.Single();
		Assert.AreEqual(terminal, gone.Tile);
		Assert.AreEqual(before, gone.Before);
		Assert.IsNull(gone.After);
		Assert.IsTrue(gone.EndsSession, "A terminal that was connected has nowhere to go.");
		Assert.IsNull(f.Snapshot.TargetOf(terminal));
		ControllerFixture.AssertConsistent(f.Snapshot, hosts);
	}

	[TestMethod]
	public async Task Changing_the_tool_of_a_tile_is_a_change_of_its_target_and_ends_the_session_of_the_old_tool()
	{
		await using ControllerFixture f = await OpenOnHostAsync(1);
		HostDirectory hosts = ControllerFixture.Hosts(1);
		TileId terminal = f.TileOf(TileKind.Terminal);

		WorkspaceEditResult result = f.Controller.Edit(layout => layout.ChangeKind(terminal, TileKind.Transfers));

		TargetChange change = result.Changes.Single();
		Assert.AreEqual(TileKind.Terminal, change.Before!.Kind);
		Assert.AreEqual(TileKind.Transfers, change.After!.Kind);
		Assert.IsTrue(change.EndsSession);
		ControllerFixture.AssertConsistent(f.Snapshot, hosts);
	}

	[TestMethod]
	public async Task An_edit_that_the_layout_refuses_changes_nothing_and_says_why()
	{
		await using ControllerFixture f = await OpenOnHostAsync(1);
		Assert.IsTrue(f.Controller.ReplaceLayout(BuiltInLayouts.SingleKey).Changed);
		await f.Controller.FlushAsync(Token);
		WorkspaceControllerSnapshot before = f.Snapshot;
		int announced = f.Seen.Count;

		WorkspaceEditResult onlyOne = f.Controller.Edit(layout => layout.Close(layout.Tiles[0].Id));
		WorkspaceEditResult unknown = f.Controller.Edit(layout => layout.Focus(new TileId(99)));

		Assert.AreEqual(WorkspaceEditOutcome.Refused, onlyOne.Outcome);
		Assert.AreEqual(LayoutRefusal.OnlyOneTile, onlyOne.Refusal);
		Assert.IsFalse(onlyOne.Changed);
		Assert.IsEmpty(onlyOne.Changes);
		Assert.AreEqual(WorkspaceEditOutcome.Refused, unknown.Outcome);
		Assert.AreEqual(LayoutRefusal.UnknownTile, unknown.Refusal);
		Assert.AreSame(before, f.Snapshot, "A refused edit does not make a new snapshot.");
		Assert.AreEqual(announced, f.Seen.Count, "And announces nothing.");
	}

	[TestMethod]
	public async Task An_edit_that_finds_nothing_to_change_is_not_a_change()
	{
		await using ControllerFixture f = await OpenOnHostAsync(1);
		WorkspaceControllerSnapshot before = f.Snapshot;

		WorkspaceEditResult result = f.Controller.Edit(layout => layout.Focus(layout.Focused));

		Assert.AreEqual(WorkspaceEditOutcome.Unchanged, result.Outcome);
		Assert.IsFalse(result.Changed);
		Assert.IsEmpty(result.Changes);
		Assert.AreSame(before, f.Snapshot);
		Assert.IsFalse(f.Snapshot.HasUnsavedChanges);
	}

	[TestMethod]
	public async Task A_layout_that_an_edit_function_makes_up_and_the_library_would_not_is_refused()
	{
		await using ControllerFixture f = await OpenOnHostAsync(1);
		WorkspaceControllerSnapshot before = f.Snapshot;

		WorkspaceEditResult result = f.Controller.Edit(layout => new LayoutEdit(layout with { Focused = new TileId(99) }, null, LayoutRefusal.None, true));

		Assert.AreEqual(WorkspaceEditOutcome.Refused, result.Outcome);
		Assert.AreEqual(LayoutRefusal.InvalidContent, result.Refusal);
		Assert.AreSame(before, f.Snapshot);
	}

	[TestMethod]
	public async Task An_edit_that_is_not_written_yet_is_in_the_snapshot_and_a_flush_writes_it()
	{
		await using ControllerFixture f = await OpenOnHostAsync(1);
		long revision = (await f.OnDiskAsync(Token)).Revision;

		WorkspaceEditResult result = f.Controller.Edit(layout => layout.Focus(layout.Tiles[3].Id), persist: false);

		Assert.IsTrue(result.Changed);
		Assert.IsTrue(f.Snapshot.HasUnsavedChanges);
		Assert.AreEqual(revision, (await f.OnDiskAsync(Token)).Revision, "Nothing was written.");
		await Task.Delay(100, Token);
		Assert.AreEqual(revision, (await f.OnDiskAsync(Token)).Revision, "And nothing is written later by itself.");

		await f.Controller.FlushAsync(Token);

		Assert.IsFalse(f.Snapshot.HasUnsavedChanges);
		Assert.AreEqual(revision + 1, (await f.OnDiskAsync(Token)).Revision);
		Assert.AreEqual(Text(f.Snapshot.Workspace!.Layout), Text((await f.OnDiskAsync(Token)).Workspaces.Single().Layout));
	}

	[TestMethod]
	public async Task Many_edits_that_are_written_in_the_background_end_with_the_last_one_in_the_file_and_fewer_writes_than_edits()
	{
		await using ControllerFixture f = await OpenOnHostAsync(1);
		SplitId split = f.Snapshot.Workspace!.Layout.Splits[0].Id;
		long revision = (await f.OnDiskAsync(Token)).Revision;
		const int edits = 300;

		for (int index = 0; index < edits; index++)
		{
			int share = 300 + (index % 2 == 0 ? 0 : 100) + (index % 7);
			WorkspaceEditResult result = f.Controller.Edit(layout => layout.Resize(split, share));

			Assert.AreNotEqual(WorkspaceEditOutcome.Refused, result.Outcome, $"Edit {index}.");
		}

		await f.Controller.FlushAsync(Token);

		WorkspaceStoreSnapshot disk = await f.OnDiskAsync(Token);

		Assert.IsFalse(f.Snapshot.HasUnsavedChanges);
		Assert.AreEqual(WorkspaceSaveProblem.None, f.Snapshot.SaveProblem);
		Assert.AreEqual(Text(f.Snapshot.Workspace!.Layout), Text(disk.Workspaces.Single().Layout), "What is in the file is what was done last.");
		Assert.IsGreaterThanOrEqualTo(1, disk.Revision - revision);
		Assert.IsLessThanOrEqualTo(edits, disk.Revision - revision);
	}

	[TestMethod]
	public async Task A_drag_that_is_not_written_and_ends_with_an_edit_that_is_written_leaves_the_last_share_in_the_file()
	{
		await using ControllerFixture f = await OpenOnHostAsync(1);
		SplitId split = f.Snapshot.Workspace!.Layout.Splits[0].Id;
		long revision = (await f.OnDiskAsync(Token)).Revision;

		for (int share = 400; share < 450; share++)
			Assert.IsTrue(f.Controller.Edit(layout => layout.Resize(split, share), persist: false).Changed);

		Assert.AreEqual(revision, (await f.OnDiskAsync(Token)).Revision);

		Assert.IsTrue(f.Controller.Edit(layout => layout.Resize(split, 450)).Changed);
		await f.Controller.FlushAsync(Token);

		WorkspaceStoreSnapshot disk = await f.OnDiskAsync(Token);
		Assert.AreEqual(450, disk.Workspaces.Single().Layout.Splits[0].FirstShare);
		Assert.IsLessThanOrEqualTo(revision + 2, disk.Revision, "The fifty steps were one write, or at most two.");
	}

	[TestMethod]
	public async Task Replacing_the_layout_by_a_built_in_one_keeps_the_tiles_that_are_the_same_and_ends_the_sessions_of_the_others()
	{
		await using ControllerFixture f = await OpenOnHostAsync(1);
		HostDirectory hosts = ControllerFixture.Hosts(1);
		ImmutableArray<TileTarget> before = f.Snapshot.Targets;

		WorkspaceEditResult result = f.Controller.ReplaceLayout(BuiltInLayouts.PairKey);

		Assert.AreEqual(WorkspaceEditOutcome.Changed, result.Outcome);
		Assert.AreEqual(Text(BuiltInLayouts.Create(BuiltInLayouts.PairKey)!), Text(f.Snapshot.Workspace!.Layout));
		CollectionAssert.AreEqual(TileRetarget.Compare(before, f.Snapshot.Targets).ToArray(), result.Changes.ToArray());
		Assert.IsTrue(result.Changes.Any(change => change.After is null && change.EndsSession), "The database and the list of hosts are gone.");
		Assert.AreEqual(2, f.Snapshot.Targets.Length);
		Assert.AreEqual(H.G(1), f.Snapshot.Workspace.LinkedHost, "The host of the workspace is not changed by its layout.");
		ControllerFixture.AssertConsistent(f.Snapshot, hosts);

		await f.Controller.FlushAsync(Token);
		Assert.AreEqual(Text(f.Snapshot.Workspace.Layout), Text((await f.OnDiskAsync(Token)).Workspaces.Single().Layout));
	}

	[TestMethod]
	public async Task A_layout_that_is_not_built_in_is_refused_by_name_and_nothing_changes()
	{
		await using ControllerFixture f = await OpenOnHostAsync(1);
		WorkspaceControllerSnapshot before = f.Snapshot;

		foreach (string key in new[] { "Sysadmin", "mine", string.Empty, "pair " })
		{
			WorkspaceEditResult result = f.Controller.ReplaceLayout(key);

			Assert.AreEqual(WorkspaceEditOutcome.UnknownLayout, result.Outcome, key);
			Assert.IsFalse(result.Changed);
			Assert.IsEmpty(result.Changes);
		}

		Assert.AreSame(before, f.Snapshot);
	}

	[TestMethod]
	public async Task Putting_the_workspace_on_a_host_gives_the_tiles_that_follow_it_that_host_and_says_which_sessions_end()
	{
		await using ControllerFixture f = new();
		HostDirectory hosts = ControllerFixture.Hosts(1, 2);
		await f.OpenAsync(Token, hosts: hosts);
		ImmutableArray<TileTarget> before = f.Snapshot.Targets;

		WorkspaceEditResult result = f.Controller.SetLinkedHost(H.G(2));

		Assert.AreEqual(WorkspaceEditOutcome.Changed, result.Outcome);
		Assert.AreEqual(H.G(2), f.Snapshot.Workspace!.LinkedHost);
		CollectionAssert.AreEqual(TileRetarget.Compare(before, f.Snapshot.Targets).ToArray(), result.Changes.ToArray());
		Assert.HasCount(3, result.Changes, "The tiles of files, terminal and database; the list of hosts is the same.");
		Assert.IsTrue(result.Changes.Where(change => change.Before!.Kind is TileKind.Files or TileKind.Terminal).All(change => change.EndsSession), "A tile that worked on this computer works on a host now.");
		Assert.IsFalse(result.Changes.Single(change => change.Before!.Kind == TileKind.Sql).EndsSession, "A database tile had nothing to end.");
		Assert.IsTrue(result.Changes.All(change => change.After!.State == TargetState.Ready && change.After.Profile == H.G(2)));
		ControllerFixture.AssertConsistent(f.Snapshot, hosts);

		await f.Controller.FlushAsync(Token);
		Assert.AreEqual(H.G(2), (await f.OnDiskAsync(Token)).Workspaces.Single().LinkedHost);
	}

	[TestMethod]
	public async Task Moving_the_workspace_from_one_host_to_a_production_host_says_that_a_tile_enters_production()
	{
		await using ControllerFixture f = new();
		HostDirectory hosts = new([ControllerFixture.HostWith(1), ControllerFixture.HostWith(2, HostEnvironment.Production)]);
		await f.OpenAsync(Token, new WorkspaceTabTarget(host: H.G(1)), hosts);

		WorkspaceEditResult result = f.Controller.SetLinkedHost(H.G(2));

		Assert.IsTrue(result.Changes.All(change => change.EntersProduction));
		Assert.IsTrue(result.Changes.All(change => change.EndsSession));
		Assert.IsFalse(f.Controller.SetLinkedHost(H.G(1)).Changes.Any(change => change.EntersProduction), "Leaving production is not entering it.");
	}

	[TestMethod]
	public async Task Previewing_a_host_says_what_setting_it_would_say_and_changes_nothing()
	{
		await using ControllerFixture f = new();
		HostDirectory hosts = ControllerFixture.Hosts(1, 2);
		await f.OpenAsync(Token, hosts: hosts);
		WorkspaceControllerSnapshot before = f.Snapshot;
		int announced = f.Seen.Count;

		ImmutableArray<TargetChange> preview = f.Controller.PreviewLinkedHost(H.G(2));

		Assert.AreSame(before, f.Snapshot);
		Assert.AreEqual(announced, f.Seen.Count);
		Assert.IsNotEmpty(preview);
		CollectionAssert.AreEqual(preview.ToArray(), f.Controller.SetLinkedHost(H.G(2)).Changes.ToArray());
		Assert.IsEmpty(f.Controller.PreviewLinkedHost(H.G(2)), "Nothing would change now.");
		CollectionAssert.AreEqual(f.Controller.PreviewLinkedHost(Guid.Empty).ToArray(), f.Controller.SetLinkedHost(Guid.Empty).Changes.ToArray());
	}

	[TestMethod]
	public async Task The_same_host_again_is_no_change_and_a_host_that_is_not_among_the_profiles_is_refused()
	{
		await using ControllerFixture f = new();
		HostDirectory hosts = ControllerFixture.Hosts(1);
		await f.OpenAsync(Token, hosts: hosts);
		_ = f.Controller.SetLinkedHost(H.G(1));
		WorkspaceControllerSnapshot before = f.Snapshot;

		Assert.AreEqual(WorkspaceEditOutcome.Unchanged, f.Controller.SetLinkedHost(H.G(1)).Outcome);
		Assert.AreEqual(WorkspaceEditOutcome.UnknownHost, f.Controller.SetLinkedHost(H.G(9)).Outcome);
		Assert.AreSame(before, f.Snapshot);
		Assert.AreEqual(H.G(1), f.Snapshot.Workspace!.LinkedHost);
		Assert.AreEqual(WorkspaceEditOutcome.Changed, f.Controller.SetLinkedHost(Guid.Empty).Outcome, "This computer is always a place to put the workspace.");
		Assert.AreEqual(Guid.Empty, f.Snapshot.Workspace.LinkedHost);
	}

	[TestMethod]
	public async Task A_host_that_is_removed_ends_the_sessions_of_the_tiles_that_follow_it_and_the_tiles_say_so()
	{
		await using ControllerFixture f = await OpenOnHostAsync(1, 2);
		long revision = f.Snapshot.Revision;
		HostDirectory without = ControllerFixture.Hosts(2);

		ImmutableArray<TargetChange> changes = f.Controller.UpdateHosts(without);

		Assert.HasCount(3, changes);
		Assert.IsTrue(f.Log.Entries.Any(entry => entry.Contains("3 tile(s) work on changed", StringComparison.Ordinal)), "How many tiles changed is logged, and nothing else of them.");
		Assert.IsTrue(changes.All(change => change.Before!.State == TargetState.Ready && change.After!.State == TargetState.HostMissing && change.EndsSession));
		Assert.IsGreaterThan(revision, f.Snapshot.Revision);
		Assert.AreEqual(H.G(1), f.Snapshot.Workspace!.LinkedHost, "The workspace stays on a host that is gone: it is not moved to this computer.");
		Assert.IsFalse(f.Snapshot.HasUnsavedChanges, "A change of the hosts is not a change of the workspace.");
		ControllerFixture.AssertConsistent(f.Snapshot, without);
		Assert.AreEqual(1, (await f.OnDiskAsync(Token)).Revision, "Nothing was written.");

		ImmutableArray<TargetChange> back = f.Controller.UpdateHosts(ControllerFixture.Hosts(1, 2));

		Assert.HasCount(3, back);
		Assert.IsTrue(back.All(change => change.After!.State == TargetState.Ready && !change.EndsSession), "A tile whose host is back does not end a session that it did not have.");
		ControllerFixture.AssertConsistent(f.Snapshot, ControllerFixture.Hosts(1, 2));
	}

	[TestMethod]
	public async Task A_host_that_was_only_renamed_changes_nothing_that_a_tile_works_on_and_announces_nothing()
	{
		await using ControllerFixture f = await OpenOnHostAsync(1);
		HostDirectory hosts = ControllerFixture.Hosts(1);
		WorkspaceControllerSnapshot before = f.Snapshot;
		int announced = f.Seen.Count;
		HostDirectory renamed = new([ControllerFixture.HostWith(1) with { Name = "other name", Notes = "notes", Address = "other.example.test" }]);

		ImmutableArray<TargetChange> changes = f.Controller.UpdateHosts(renamed);

		Assert.IsEmpty(changes);
		Assert.AreSame(before, f.Snapshot);
		Assert.AreEqual(announced, f.Seen.Count);
		ControllerFixture.AssertConsistent(f.Snapshot, hosts);
	}

	[TestMethod]
	public async Task A_host_that_becomes_a_production_host_changes_how_the_tiles_look_and_ends_no_session()
	{
		await using ControllerFixture f = await OpenOnHostAsync(1);
		HostDirectory production = new([ControllerFixture.HostWith(1, HostEnvironment.Production)]);

		ImmutableArray<TargetChange> changes = f.Controller.UpdateHosts(production);

		Assert.HasCount(3, changes);
		Assert.IsTrue(changes.All(change => !change.EndsSession && change.After!.Environment == HostEnvironment.Production && change.Before!.Environment == HostEnvironment.Unspecified));
		ControllerFixture.AssertConsistent(f.Snapshot, production);
	}

	[TestMethod]
	public async Task A_host_that_loses_the_database_ends_the_session_of_the_database_tile_only()
	{
		await using ControllerFixture f = await OpenOnHostAsync(1);
		HostDirectory noDatabase = new([H.Host(1, HostEnvironment.Unspecified, H.Ssh(10))]);

		ImmutableArray<TargetChange> changes = f.Controller.UpdateHosts(noDatabase);

		TargetChange change = changes.Single();
		Assert.AreEqual(TileKind.Sql, change.Before!.Kind);
		Assert.AreEqual(TargetState.NoEndpoint, change.After!.State);
		Assert.IsTrue(change.EndsSession);
		ControllerFixture.AssertConsistent(f.Snapshot, noDatabase);
	}

	[TestMethod]
	public async Task The_hosts_that_are_given_before_a_workspace_is_shown_are_the_ones_that_it_is_resolved_against()
	{
		await using ControllerFixture f = new();
		HostDirectory hosts = ControllerFixture.Hosts(1);
		Assert.IsEmpty(f.Controller.UpdateHosts(hosts));

		await f.OpenAsync(Token, new WorkspaceTabTarget(host: H.G(1)), hosts);

		Assert.IsTrue(f.Snapshot.Targets.Any(target => target.State == TargetState.Ready));
	}

	[TestMethod]
	public async Task A_workspace_that_is_edited_is_in_the_list_with_its_new_host()
	{
		await using ControllerFixture f = new();
		HostDirectory hosts = ControllerFixture.Hosts(1);
		await f.OpenAsync(Token, hosts: hosts);

		_ = f.Controller.SetLinkedHost(H.G(1), persist: false);

		Assert.AreEqual(H.G(1), f.Snapshot.Workspaces.Single().LinkedHost, "The list shows the workspace as it is on the screen, before the file has it.");
		Assert.AreEqual(Guid.Empty, (await f.OnDiskAsync(Token)).Workspaces.Single().LinkedHost);
	}

	[TestMethod]
	public async Task An_edit_after_the_controller_was_closed_does_nothing()
	{
		await using ControllerFixture f = await OpenOnHostAsync(1);
		HostDirectory hosts = ControllerFixture.Hosts(1);
		await f.Controller.DisposeAsync();
		WorkspaceControllerSnapshot snapshot = f.Snapshot;

		Assert.AreEqual(WorkspaceEditOutcome.NotOpen, f.Controller.Edit(layout => layout.Equalize()).Outcome);
		Assert.AreEqual(WorkspaceEditOutcome.NotOpen, f.Controller.ReplaceLayout(BuiltInLayouts.PairKey).Outcome);
		Assert.AreEqual(WorkspaceEditOutcome.NotOpen, f.Controller.SetLinkedHost(Guid.Empty).Outcome);
		Assert.IsEmpty(f.Controller.PreviewLinkedHost(Guid.Empty));
		Assert.IsEmpty(f.Controller.UpdateHosts(HostDirectory.Empty));
		Assert.IsFalse(f.Controller.Rename("x"));
		Assert.AreSame(snapshot, f.Snapshot);
		ControllerFixture.AssertConsistent(f.Snapshot, hosts);
	}
}
