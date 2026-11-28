// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Workspace.Binding;
using FilenQ.Workspace.Controller;
using FilenQ.Workspace.Storage;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

/// <summary>Switching between, making, renaming and deleting workspaces, and what the person decides about a file that is damaged or newer.</summary>
[TestClass]
public sealed class WorkspaceControllerManageTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	private static string Text(TileLayout layout)
		=> TileLayoutJson.Write(layout);

	private static string[] AsideFiles(TempFolder folder)
		=> [.. folder.Names().Where(name => name.StartsWith("workspaces.json.", StringComparison.Ordinal) && !name.EndsWith(".lock", StringComparison.Ordinal) && !name.EndsWith(".bak", StringComparison.Ordinal))];

	[TestMethod]
	public async Task Switching_writes_what_is_not_written_and_shows_the_other_workspace_as_the_file_has_it()
	{
		await using ControllerFixture f = new();
		await f.SeedAsync(Token, W.Doc(1), W.Doc(2, "Second"));
		await f.OpenAsync(Token);
		Assert.IsTrue(f.Controller.Edit(layout => layout.Focus(layout.Tiles[3].Id), persist: false).Changed);
		string edited = Text(f.Snapshot.Workspace!.Layout);

		Assert.IsTrue(await f.Controller.SwitchToAsync(H.G(2), Token));

		Assert.AreEqual("Second", f.Snapshot.Workspace!.Name);
		Assert.IsFalse(f.Snapshot.HasUnsavedChanges);
		Assert.AreEqual(edited, Text((await f.OnDiskAsync(Token)).Find(H.G(1))!.Layout), "The change in the first one was written before it was left.");
		Assert.AreEqual(WorkspaceNotices.None, f.Snapshot.Notices);
		ControllerFixture.AssertConsistent(f.Snapshot, HostDirectory.Empty);
	}

	[TestMethod]
	public async Task Switching_to_the_workspace_that_is_shown_changes_nothing_and_to_one_that_is_not_in_the_file_is_refused()
	{
		await using ControllerFixture f = new();
		await f.SeedAsync(Token, W.Doc(1), W.Doc(2));
		await f.OpenAsync(Token);
		WorkspaceControllerSnapshot before = f.Snapshot;

		Assert.IsTrue(await f.Controller.SwitchToAsync(H.G(1), Token));
		Assert.AreSame(before, f.Snapshot);

		Assert.IsFalse(await f.Controller.SwitchToAsync(H.G(9), Token));
		Assert.AreEqual(H.G(1), f.Snapshot.Workspace!.Id);
	}

	[TestMethod]
	public async Task Switching_finds_a_workspace_that_another_window_made_after_this_one_was_opened()
	{
		await using ControllerFixture f = new();
		await f.OpenAsync(Token);
		await f.SeedAsync(Token, W.Doc(7, "From another window"));

		Assert.IsTrue(await f.Controller.SwitchToAsync(H.G(7), Token));

		Assert.AreEqual("From another window", f.Snapshot.Workspace!.Name);
		Assert.HasCount(2, f.Snapshot.Workspaces);
	}

	[TestMethod]
	public async Task Switching_is_refused_when_what_is_shown_cannot_be_written_so_that_no_change_is_dropped()
	{
		await using ControllerFixture f = new(lockTimeout: TimeSpan.FromMilliseconds(200));
		await f.SeedAsync(Token, W.Doc(1), W.Doc(2));
		await f.OpenAsync(Token);
		string edited;

		await using (FileStream foreign = new(f.Folder.File() + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
		{
			Assert.IsTrue(f.Controller.Edit(layout => layout.Focus(layout.Tiles[3].Id)).Changed);
			edited = Text(f.Snapshot.Workspace!.Layout);

			Assert.IsFalse(await f.Controller.SwitchToAsync(H.G(2), Token));

			Assert.AreEqual(H.G(1), f.Snapshot.Workspace!.Id);
			Assert.AreEqual(WorkspaceSaveProblem.Busy, f.Snapshot.SaveProblem);
			Assert.IsTrue(f.Snapshot.HasUnsavedChanges);
		}

		Assert.IsTrue(await f.Controller.SwitchToAsync(H.G(2), Token));
		Assert.AreEqual(H.G(2), f.Snapshot.Workspace!.Id);
		Assert.AreEqual(edited, Text((await f.OnDiskAsync(Token)).Find(H.G(1))!.Layout), "The change that could not be written was written before the workspace was left.");
	}

	[TestMethod]
	public async Task Switching_is_refused_when_the_file_is_damaged_or_cannot_be_read()
	{
		await using ControllerFixture f = new();
		await f.SeedAsync(Token, W.Doc(1), W.Doc(2));
		await f.OpenAsync(Token);
		await File.WriteAllTextAsync(f.Folder.File(), "damaged", Token);

		Assert.IsFalse(await f.Controller.SwitchToAsync(H.G(2), Token));

		Assert.AreEqual(H.G(1), f.Snapshot.Workspace!.Id);
		Assert.AreEqual(WorkspaceStoreStatus.Unreadable, f.Snapshot.StoreStatus);
		Assert.AreEqual(WorkspaceSaveProblem.FileProtected, f.Snapshot.SaveProblem);
		Assert.IsFalse(f.Snapshot.CanSave);
	}

	[TestMethod]
	public async Task A_new_workspace_is_written_shown_on_no_host_and_named_apart_from_the_others()
	{
		await using ControllerFixture f = new();
		await f.SeedAsync(Token, W.Doc(1, "Ops"));
		await f.OpenAsync(Token);

		Assert.IsTrue(await f.Controller.CreateAsync("ops", BuiltInLayouts.PairKey, Token));

		WorkspaceControllerSnapshot snapshot = f.Snapshot;
		WorkspaceStoreSnapshot disk = await f.OnDiskAsync(Token);

		Assert.AreEqual("ops 2", snapshot.Workspace!.Name);
		Assert.AreEqual(Guid.Empty, snapshot.Workspace.LinkedHost);
		Assert.AreEqual(Text(BuiltInLayouts.Create(BuiltInLayouts.PairKey)!), Text(snapshot.Workspace.Layout));
		Assert.IsFalse(snapshot.HasUnsavedChanges);
		Assert.HasCount(2, snapshot.Workspaces);
		Assert.HasCount(2, disk.Workspaces);
		Assert.AreEqual(snapshot.Workspace.Id, disk.Workspaces[1].Id);
		Assert.AreEqual(WorkspaceNotices.None, snapshot.Notices);
		ControllerFixture.AssertConsistent(snapshot, HostDirectory.Empty);
	}

	[TestMethod]
	public async Task A_new_workspace_with_a_name_that_has_nothing_usable_gets_the_default_name_and_one_with_an_unknown_layout_is_refused()
	{
		await using ControllerFixture f = new("Mine");
		await f.OpenAsync(Token);

		Assert.IsTrue(await f.Controller.CreateAsync(" \t\u0001 ", BuiltInLayouts.SingleKey, Token));
		Assert.AreEqual("Mine 2", f.Snapshot.Workspace!.Name);

		WorkspaceControllerSnapshot before = f.Snapshot;
		Assert.IsFalse(await f.Controller.CreateAsync("x", "no-such-layout", Token));
		Assert.IsFalse(await f.Controller.CreateAsync("x", string.Empty, Token));
		Assert.AreSame(before, f.Snapshot);
		Assert.HasCount(2, (await f.OnDiskAsync(Token)).Workspaces);
	}

	[TestMethod]
	public async Task A_new_workspace_writes_what_was_not_written_of_the_one_that_it_replaces()
	{
		await using ControllerFixture f = new();
		await f.OpenAsync(Token);
		Guid first = f.Snapshot.Workspace!.Id;
		Assert.IsTrue(f.Controller.Edit(layout => layout.Focus(layout.Tiles[3].Id), persist: false).Changed);
		string edited = Text(f.Snapshot.Workspace.Layout);

		Assert.IsTrue(await f.Controller.CreateAsync("Second", BuiltInLayouts.SingleKey, Token));

		Assert.AreEqual(edited, Text((await f.OnDiskAsync(Token)).Find(first)!.Layout));
	}

	[TestMethod]
	public async Task A_new_workspace_is_refused_when_the_file_cannot_be_written_and_changes_nothing()
	{
		await using ControllerFixture f = new();
		await f.OpenAsync(Token);
		await File.WriteAllTextAsync(f.Folder.File(), "damaged", Token);
		_ = await f.Controller.ReloadAsync(Token);
		WorkspaceControllerSnapshot before = f.Snapshot;
		byte[] bytes = f.FileBytes();

		Assert.IsFalse(await f.Controller.CreateAsync("x", BuiltInLayouts.PairKey, Token));

		Assert.AreSame(before, f.Snapshot);
		CollectionAssert.AreEqual(bytes, f.FileBytes());
	}

	[TestMethod]
	public async Task A_new_workspace_is_refused_when_the_file_has_the_most_workspaces_and_the_snapshot_says_limit()
	{
		await using ControllerFixture f = new();
		await f.SeedAsync(Token, [.. Enumerable.Range(1, WorkspaceLimits.MaxWorkspaces).Select(number => W.Doc(number))]);
		await f.OpenAsync(Token);

		Assert.IsFalse(await f.Controller.CreateAsync("one too many", BuiltInLayouts.PairKey, Token));

		Assert.AreEqual(H.G(1), f.Snapshot.Workspace!.Id);
		Assert.AreEqual(WorkspaceSaveProblem.Limit, f.Snapshot.SaveProblem);
		Assert.HasCount(WorkspaceLimits.MaxWorkspaces, (await f.OnDiskAsync(Token)).Workspaces);

		Assert.IsTrue(await f.Controller.DeleteAsync(H.G(2), Token));
		Assert.AreEqual(WorkspaceSaveProblem.None, f.Snapshot.SaveProblem, "Making room ends the problem.");

		Assert.IsTrue(await f.Controller.CreateAsync("now there is room", BuiltInLayouts.PairKey, Token));
		Assert.AreEqual(WorkspaceSaveProblem.None, f.Snapshot.SaveProblem);
		Assert.HasCount(WorkspaceLimits.MaxWorkspaces, (await f.OnDiskAsync(Token)).Workspaces);
	}

	[TestMethod]
	public async Task A_new_workspace_is_refused_when_the_file_is_held_and_the_snapshot_says_busy()
	{
		await using ControllerFixture f = new(lockTimeout: TimeSpan.FromMilliseconds(200));
		await f.OpenAsync(Token);
		WorkspaceControllerSnapshot before = f.Snapshot;

		await using (FileStream foreign = new(f.Folder.File() + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
		{
			Assert.IsFalse(await f.Controller.CreateAsync("x", BuiltInLayouts.PairKey, Token));
		}

		Assert.AreEqual(before.Workspace!.Id, f.Snapshot.Workspace!.Id);
		Assert.AreEqual(WorkspaceSaveProblem.Busy, f.Snapshot.SaveProblem);
		Assert.IsFalse(f.Log.Entries.Any(entry => entry.Contains("unexpected", StringComparison.OrdinalIgnoreCase)));
		Assert.IsTrue(await f.Controller.CreateAsync("x", BuiltInLayouts.PairKey, Token), "It works when the file is free.");
		Assert.AreEqual(WorkspaceSaveProblem.None, f.Snapshot.SaveProblem);
	}

	[TestMethod]
	public async Task A_rename_is_cleaned_made_apart_from_the_others_written_and_one_with_nothing_usable_is_refused()
	{
		await using ControllerFixture f = new();
		await f.SeedAsync(Token, W.Doc(1, "First"), W.Doc(2, "Other"));
		await f.OpenAsync(Token);

		Assert.IsTrue(f.Controller.Rename("  other\u0001\tname "));
		Assert.AreEqual("other  name", f.Snapshot.Workspace!.Name, "Controls are spaces; the spaces are not collapsed.");

		Assert.IsTrue(f.Controller.Rename("OTHER"));
		Assert.AreEqual("OTHER 2", f.Snapshot.Workspace.Name, "Another workspace has the name, with another case.");

		WorkspaceControllerSnapshot before = f.Snapshot;
		Assert.IsFalse(f.Controller.Rename("   "));
		Assert.IsFalse(f.Controller.Rename("\u0001\u0002"));
		Assert.IsFalse(f.Controller.Rename(string.Empty));
		Assert.AreSame(before, f.Snapshot);

		await f.Controller.FlushAsync(Token);
		Assert.AreEqual("OTHER 2", (await f.OnDiskAsync(Token)).Find(H.G(1))!.Name);
		Assert.AreEqual("OTHER 2", f.Snapshot.Workspaces[0].Name, "The list shows the name that is on the screen.");
	}

	[TestMethod]
	public async Task A_rename_to_the_name_that_the_workspace_has_changes_nothing_and_is_not_written_and_a_change_of_case_is_a_change()
	{
		await using ControllerFixture f = new();
		await f.SeedAsync(Token, W.Doc(1, "Same"));
		await f.OpenAsync(Token);
		WorkspaceControllerSnapshot before = f.Snapshot;
		long revision = (await f.OnDiskAsync(Token)).Revision;

		Assert.IsTrue(f.Controller.Rename("Same"), "A name is made apart from the names of the others, not from its own.");
		await f.Controller.FlushAsync(Token);

		Assert.AreSame(before, f.Snapshot);
		Assert.AreEqual(revision, (await f.OnDiskAsync(Token)).Revision);

		Assert.IsTrue(f.Controller.Rename("same"));
		await f.Controller.FlushAsync(Token);

		Assert.AreEqual("same", f.Snapshot.Workspace!.Name);
		Assert.AreEqual("same", (await f.OnDiskAsync(Token)).Find(H.G(1))!.Name);
		Assert.AreEqual(revision + 1, (await f.OnDiskAsync(Token)).Revision);
	}

	[TestMethod]
	public async Task A_workspace_that_is_not_the_one_shown_is_removed_from_the_file_and_the_list()
	{
		await using ControllerFixture f = new();
		await f.SeedAsync(Token, W.Doc(1), W.Doc(2), W.Doc(3));
		await f.OpenAsync(Token);

		Assert.IsTrue(await f.Controller.DeleteAsync(H.G(2), Token));

		CollectionAssert.AreEqual(new[] { H.G(1), H.G(3) }, (await f.OnDiskAsync(Token)).Workspaces.Select(w => w.Id).ToArray());
		CollectionAssert.AreEqual(new[] { H.G(1), H.G(3) }, f.Snapshot.Workspaces.Select(w => w.Id).ToArray());
		Assert.AreEqual(H.G(1), f.Snapshot.Workspace!.Id);
	}

	[TestMethod]
	public async Task Removing_a_workspace_that_is_not_the_one_shown_keeps_the_one_shown_with_what_is_not_written_of_it()
	{
		await using ControllerFixture f = new();
		await f.SeedAsync(Token, W.Doc(1), W.Doc(2), W.Doc(3));
		await f.OpenAsync(Token);
		Assert.IsTrue(f.Controller.Edit(layout => layout.Focus(layout.Tiles[3].Id), persist: false).Changed);
		string edited = Text(f.Snapshot.Workspace!.Layout);

		Assert.IsTrue(await f.Controller.DeleteAsync(H.G(3), Token));

		Assert.AreEqual(H.G(1), f.Snapshot.Workspace!.Id);
		Assert.AreEqual(edited, Text(f.Snapshot.Workspace.Layout), "The change that was not written is not lost because another workspace was removed.");
		Assert.IsTrue(f.Snapshot.HasUnsavedChanges);

		await f.Controller.FlushAsync(Token);

		Assert.AreEqual(edited, Text((await f.OnDiskAsync(Token)).Find(H.G(1))!.Layout));
	}

	[TestMethod]
	public async Task The_workspace_that_replaces_a_removed_one_is_the_first_whatever_the_tab_asked_for()
	{
		HostDirectory hosts = ControllerFixture.Hosts(1);
		await using ControllerFixture f = new();
		await f.SeedAsync(Token, W.Doc(1), W.Doc(2, host: 1));
		await f.OpenAsync(Token, new WorkspaceTabTarget(host: H.G(1)), hosts);
		Assert.AreEqual(H.G(2), f.Snapshot.Workspace!.Id, "The tab asked for the host and got the workspace on it.");

		Assert.IsTrue(await f.Controller.DeleteAsync(H.G(2), Token));

		Assert.AreEqual(H.G(1), f.Snapshot.Workspace!.Id, "The person removed the workspace of the host; a tab that shows the first one is not asked to make another for the host.");
		Assert.IsFalse(f.Snapshot.HasUnsavedChanges);
		CollectionAssert.AreEqual(new[] { H.G(1) }, (await f.OnDiskAsync(Token)).Workspaces.Select(w => w.Id).ToArray(), "Nothing was made.");
		ControllerFixture.AssertConsistent(f.Snapshot, hosts);
	}

	[TestMethod]
	public async Task A_disk_that_refuses_makes_a_new_and_a_removed_workspace_a_failed_write_and_changes_nothing()
	{
		await using ControllerFixture f = new();
		await f.SeedAsync(Token, W.Doc(1), W.Doc(2));
		await f.OpenAsync(Token);
		File.Delete(f.Folder.File());
		Directory.CreateDirectory(f.Folder.File());

		Assert.IsFalse(await f.Controller.CreateAsync("New", BuiltInLayouts.PairKey, Token));
		Assert.AreEqual(WorkspaceSaveProblem.Failed, f.Snapshot.SaveProblem);

		Assert.IsFalse(await f.Controller.DeleteAsync(H.G(2), Token));
		Assert.AreEqual(WorkspaceSaveProblem.Failed, f.Snapshot.SaveProblem);

		Assert.AreEqual(H.G(1), f.Snapshot.Workspace!.Id);
		CollectionAssert.AreEqual(new[] { H.G(1), H.G(2) }, f.Snapshot.Workspaces.Select(w => w.Id).ToArray());
		Assert.AreEqual(2, f.Log.Entries.Count(entry => entry.Contains("not written", StringComparison.OrdinalIgnoreCase)), "Both failures are logged.");
		Assert.IsFalse(f.Log.Entries.Any(entry => entry.Contains("unexpected", StringComparison.OrdinalIgnoreCase)), "A disk that refuses is an expected failure.");
	}

	[TestMethod]
	public async Task The_workspace_that_is_shown_when_removed_is_replaced_by_the_first_that_is_left()
	{
		await using ControllerFixture f = new();
		await f.SeedAsync(Token, W.Doc(1), W.Doc(2), W.Doc(3));
		await f.OpenAsync(Token, new WorkspaceTabTarget(H.G(2)));

		Assert.IsTrue(await f.Controller.DeleteAsync(H.G(2), Token));

		Assert.AreEqual(H.G(1), f.Snapshot.Workspace!.Id);
		Assert.IsFalse(f.Snapshot.HasUnsavedChanges);
		Assert.AreEqual(WorkspaceNotices.None, f.Snapshot.Notices, "What the tab asked for was removed by the person, which is not a thing to say.");
		Assert.HasCount(2, f.Snapshot.Workspaces);
		ControllerFixture.AssertConsistent(f.Snapshot, HostDirectory.Empty);
	}

	[TestMethod]
	public async Task The_only_workspace_when_removed_is_replaced_by_a_new_one_that_is_written()
	{
		await using ControllerFixture f = new("Fresh");
		await f.OpenAsync(Token);
		Guid only = f.Snapshot.Workspace!.Id;

		Assert.IsTrue(await f.Controller.DeleteAsync(only, Token));

		Assert.AreNotEqual(only, f.Snapshot.Workspace!.Id);
		Assert.AreEqual("Fresh", f.Snapshot.Workspace.Name);
		Assert.IsFalse(f.Snapshot.HasUnsavedChanges);
		W.AssertSame([f.Snapshot.Workspace], (await f.OnDiskAsync(Token)).Workspaces, "on disk");
	}

	[TestMethod]
	public async Task Removing_a_workspace_that_is_not_in_the_file_changes_nothing_in_the_file()
	{
		await using ControllerFixture f = new();
		await f.SeedAsync(Token, W.Doc(1));
		await f.OpenAsync(Token);
		long revision = (await f.OnDiskAsync(Token)).Revision;

		Assert.IsTrue(await f.Controller.DeleteAsync(H.G(9), Token));

		Assert.AreEqual(revision, (await f.OnDiskAsync(Token)).Revision);
		Assert.AreEqual(H.G(1), f.Snapshot.Workspace!.Id);
	}

	[TestMethod]
	public async Task A_workspace_is_not_removed_from_a_file_that_cannot_be_written()
	{
		await using ControllerFixture f = new(lockTimeout: TimeSpan.FromMilliseconds(200));
		await f.SeedAsync(Token, W.Doc(1), W.Doc(2));
		await f.OpenAsync(Token);

		await using (FileStream foreign = new(f.Folder.File() + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
		{
			Assert.IsFalse(await f.Controller.DeleteAsync(H.G(2), Token));
			Assert.AreEqual(WorkspaceSaveProblem.Busy, f.Snapshot.SaveProblem);
		}

		Assert.HasCount(2, (await f.OnDiskAsync(Token)).Workspaces);

		await File.WriteAllTextAsync(f.Folder.File(), "damaged", Token);
		_ = await f.Controller.ReloadAsync(Token);

		Assert.IsFalse(await f.Controller.DeleteAsync(H.G(2), Token));
		Assert.AreEqual("damaged", await File.ReadAllTextAsync(f.Folder.File(), Token));
	}

	[TestMethod]
	public async Task A_workspace_that_is_removed_while_a_write_of_it_is_going_on_does_not_come_back()
	{
		for (int round = 0; round < 4; round++)
		{
			await using ControllerFixture f = new(lockTimeout: TimeSpan.FromSeconds(30));
			await f.OpenAsync(Token);
			Guid shown = f.Snapshot.Workspace!.Id;
			Task<bool> delete;

			await using (FileStream foreign = new(f.Folder.File() + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
			{
				Assert.IsTrue(f.Controller.Edit(layout => layout.Focus(layout.Tiles[3].Id)).Changed);
				await Task.Delay(30 + (round * 7), Token);
				delete = f.Controller.DeleteAsync(shown, Token).AsTask();
				await Task.Delay(120 + (round * 11), Token);
			}

			Assert.IsTrue(await delete, "Round " + round);
			await f.Controller.FlushAsync(Token);

			WorkspaceStoreSnapshot disk = await f.OnDiskAsync(Token);

			Assert.IsNull(disk.Find(shown), "Round " + round + ": the workspace that was removed is in the file.");
			Assert.AreNotEqual(shown, f.Snapshot.Workspace!.Id, "Round " + round);
			Assert.IsFalse(f.Snapshot.Workspaces.Any(item => item.Id == shown), "Round " + round + ": the list has the workspace that was removed.");
		}
	}

	[TestMethod]
	public async Task A_workspace_that_is_removed_at_once_after_a_change_that_starts_a_write_does_not_come_back()
	{
		for (int round = 0; round < 30; round++)
		{
			await using ControllerFixture f = new();
			await f.SeedAsync(Token, W.Doc(1), W.Doc(2));
			await f.OpenAsync(Token);

			Assert.IsTrue(f.Controller.Edit(layout => layout.Focus(layout.Tiles[3].Id)).Changed);
			Assert.IsTrue(await f.Controller.DeleteAsync(H.G(1), Token), "Round " + round);
			await f.Controller.FlushAsync(Token);

			Assert.IsNull((await f.OnDiskAsync(Token)).Find(H.G(1)), "Round " + round + ": the workspace that was removed is in the file.");
			Assert.AreEqual(H.G(2), f.Snapshot.Workspace!.Id, "Round " + round);
		}
	}

	[TestMethod]
	public async Task A_change_that_comes_while_the_workspace_is_being_removed_does_not_bring_it_back()
	{
		await using ControllerFixture f = new(lockTimeout: TimeSpan.FromSeconds(30));
		await f.OpenAsync(Token);
		Guid shown = f.Snapshot.Workspace!.Id;
		Task<bool> delete;

		await using (FileStream foreign = new(f.Folder.File() + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
		{
			delete = f.Controller.DeleteAsync(shown, Token).AsTask();
			await Task.Delay(200, Token);
			Assert.IsFalse(delete.IsCompleted, "The removal waits for the lock.");

			Assert.IsTrue(f.Controller.Edit(layout => layout.Focus(layout.Tiles[3].Id)).Changed);
			Assert.IsTrue(f.Controller.Rename("Changed meanwhile"));
			await Task.Delay(100, Token);
		}

		Assert.IsTrue(await delete);
		await f.Controller.FlushAsync(Token);

		Assert.IsNull((await f.OnDiskAsync(Token)).Find(shown), "The change did not write the workspace that was removed.");
		Assert.AreNotEqual(shown, f.Snapshot.Workspace!.Id);
		Assert.IsFalse(f.Snapshot.Workspaces.Any(item => item.Id == shown));
		Assert.IsFalse(f.Snapshot.HasUnsavedChanges);
	}

	[TestMethod]
	public async Task A_removal_that_fails_leaves_the_workspace_as_it_was_with_its_changes_still_to_be_written()
	{
		await using ControllerFixture f = new(lockTimeout: TimeSpan.FromMilliseconds(200));
		await f.SeedAsync(Token, W.Doc(1), W.Doc(2));
		await f.OpenAsync(Token);
		Assert.IsTrue(f.Controller.Edit(layout => layout.Focus(layout.Tiles[3].Id), persist: false).Changed);
		string edited = Text(f.Snapshot.Workspace!.Layout);

		await using (FileStream foreign = new(f.Folder.File() + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
		{
			Assert.IsFalse(await f.Controller.DeleteAsync(H.G(1), Token));

			Assert.AreEqual(H.G(1), f.Snapshot.Workspace!.Id);
			Assert.AreEqual(WorkspaceSaveProblem.Busy, f.Snapshot.SaveProblem);
			Assert.IsTrue(f.Snapshot.HasUnsavedChanges, "The change that was not written is still to be written.");
		}

		await f.Controller.FlushAsync(Token);

		Assert.IsFalse(f.Snapshot.HasUnsavedChanges);
		Assert.AreEqual(edited, Text((await f.OnDiskAsync(Token)).Find(H.G(1))!.Layout));
	}

	[TestMethod]
	public async Task A_removal_that_is_canceled_leaves_the_workspace_writable()
	{
		await using ControllerFixture f = new(lockTimeout: TimeSpan.FromSeconds(30));
		await f.SeedAsync(Token, W.Doc(1), W.Doc(2));
		await f.OpenAsync(Token);
		Assert.IsTrue(f.Controller.Edit(layout => layout.Focus(layout.Tiles[3].Id), persist: false).Changed);

		await using (FileStream foreign = new(f.Folder.File() + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
		{
			using CancellationTokenSource cancel = new(TimeSpan.FromMilliseconds(150));

			await Assert.ThrowsAsync<OperationCanceledException>(async () => await f.Controller.DeleteAsync(H.G(1), cancel.Token));
			Assert.IsTrue(f.Snapshot.HasUnsavedChanges);
		}

		Assert.IsTrue(f.Controller.Edit(layout => layout.Focus(layout.Tiles[2].Id)).Changed);
		await f.Controller.FlushAsync(Token);

		Assert.IsFalse(f.Snapshot.HasUnsavedChanges);
		Assert.AreEqual(Text(f.Snapshot.Workspace!.Layout), Text((await f.OnDiskAsync(Token)).Find(H.G(1))!.Layout), "It is written again after the removal was given up.");
	}

	[TestMethod]
	public async Task A_file_that_is_damaged_is_moved_aside_by_a_decision_and_the_workspace_that_is_shown_is_written_into_a_new_one()
	{
		await using ControllerFixture f = new();
		Directory.CreateDirectory(f.Folder.Path);
		await File.WriteAllTextAsync(f.Folder.File(), "{ damaged", Token);
		byte[] damaged = f.FileBytes();
		await f.OpenAsync(Token);
		Assert.IsTrue(f.Controller.Edit(layout => layout.Focus(layout.Tiles[3].Id)).Changed);
		string shown = Text(f.Snapshot.Workspace!.Layout);

		Assert.IsTrue(await f.Controller.StartFreshAsync(Token));

		WorkspaceControllerSnapshot snapshot = f.Snapshot;
		WorkspaceStoreSnapshot disk = await f.OnDiskAsync(Token);

		Assert.AreEqual(WorkspaceStoreStatus.Ok, snapshot.StoreStatus);
		Assert.IsTrue(snapshot.CanSave);
		Assert.AreEqual(WorkspaceSaveProblem.None, snapshot.SaveProblem);
		Assert.IsFalse(snapshot.HasUnsavedChanges);
		Assert.AreEqual(shown, Text(snapshot.Workspace!.Layout), "What the person was working on is kept.");
		W.AssertSame([snapshot.Workspace], disk.Workspaces, "on disk");
		string[] aside = AsideFiles(f.Folder);
		Assert.HasCount(1, aside, "The old file is kept: " + string.Join(", ", f.Folder.Names()));
		CollectionAssert.AreEqual(damaged, await File.ReadAllBytesAsync(Path.Combine(f.Folder.Path, aside[0]), Token));
	}

	[TestMethod]
	public async Task A_file_of_a_newer_build_is_moved_aside_the_same_way()
	{
		await using ControllerFixture f = new();
		Directory.CreateDirectory(f.Folder.Path);
		await File.WriteAllTextAsync(f.Folder.File(), W.FileText(version: "99", workspaces: "[]"), Token);
		byte[] newer = f.FileBytes();
		await f.OpenAsync(Token);
		Assert.AreEqual(WorkspaceStoreStatus.NewerVersion, f.Snapshot.StoreStatus);

		Assert.IsTrue(await f.Controller.StartFreshAsync(Token));

		Assert.AreEqual(WorkspaceStoreStatus.Ok, f.Snapshot.StoreStatus);
		Assert.IsFalse(f.Snapshot.HasUnsavedChanges);
		string[] aside = AsideFiles(f.Folder);
		Assert.HasCount(1, aside);
		CollectionAssert.AreEqual(newer, await File.ReadAllBytesAsync(Path.Combine(f.Folder.Path, aside[0]), Token));
	}

	[TestMethod]
	public async Task Starting_fresh_with_a_file_that_is_fine_changes_nothing()
	{
		await using ControllerFixture f = new();
		await f.SeedAsync(Token, W.Doc(1));
		await f.OpenAsync(Token);
		byte[] before = f.FileBytes();
		WorkspaceControllerSnapshot snapshot = f.Snapshot;

		Assert.IsFalse(await f.Controller.StartFreshAsync(Token));

		CollectionAssert.AreEqual(before, f.FileBytes());
		Assert.IsEmpty(AsideFiles(f.Folder));
		Assert.AreEqual(snapshot.StoreStatus, f.Snapshot.StoreStatus);
		Assert.AreEqual(snapshot.SaveProblem, f.Snapshot.SaveProblem);
	}

	[TestMethod]
	public async Task The_version_before_the_last_write_is_brought_back_by_a_decision_when_the_file_is_damaged()
	{
		await using ControllerFixture f = new();
		await f.SeedAsync(Token, W.Doc(1, "Other"), W.Doc(2, "Original"));
		await f.OpenAsync(Token, new WorkspaceTabTarget(H.G(2)));
		Assert.IsTrue(f.Controller.Rename("Renamed"));
		await f.Controller.FlushAsync(Token);
		Assert.IsTrue(f.Controller.Edit(layout => layout.Focus(layout.Tiles[3].Id)).Changed);
		await f.Controller.FlushAsync(Token);
		await File.WriteAllTextAsync(f.Folder.File(), "damaged by something else", Token);
		Assert.IsTrue(f.Controller.Rename("Third"));
		await f.Controller.FlushAsync(Token);
		Assert.AreEqual(WorkspaceStoreStatus.Unreadable, f.Snapshot.StoreStatus);
		Assert.IsTrue(f.Snapshot.BackupAvailable, "The last good write left a backup.");

		Assert.IsTrue(await f.Controller.RestoreBackupAsync(Token));

		WorkspaceControllerSnapshot snapshot = f.Snapshot;
		Assert.AreEqual(WorkspaceStoreStatus.Ok, snapshot.StoreStatus);
		Assert.IsTrue(snapshot.CanSave);
		Assert.AreEqual(H.G(2), snapshot.Workspace!.Id, "The workspace that the tab asked for is shown again out of the restored file, and not the first one.");
		Assert.AreEqual(WorkspaceSaveProblem.None, snapshot.SaveProblem);
		Assert.IsFalse(snapshot.HasUnsavedChanges);
		Assert.AreEqual(snapshot.Workspace.Name, (await f.OnDiskAsync(Token)).Find(H.G(2))!.Name);
		Assert.AreNotEqual("Third", snapshot.Workspace.Name, "What was only in memory is dropped.");
		Assert.HasCount(1, AsideFiles(f.Folder), "The damaged file is moved aside, not deleted.");
		ControllerFixture.AssertConsistent(snapshot, HostDirectory.Empty);
	}

	[TestMethod]
	public async Task Restoring_when_there_is_no_backup_is_refused_and_changes_nothing()
	{
		await using ControllerFixture f = new();
		Directory.CreateDirectory(f.Folder.Path);
		await File.WriteAllTextAsync(f.Folder.File(), "damaged", Token);
		await f.OpenAsync(Token);
		WorkspaceControllerSnapshot before = f.Snapshot;

		Assert.IsFalse(f.Snapshot.BackupAvailable);
		Assert.IsFalse(await f.Controller.RestoreBackupAsync(Token));

		Assert.AreEqual(before.StoreStatus, f.Snapshot.StoreStatus);
		Assert.AreEqual(before.Workspace!.Id, f.Snapshot.Workspace!.Id);
		Assert.AreEqual("damaged", await File.ReadAllTextAsync(f.Folder.File(), Token));
	}

	[TestMethod]
	public async Task A_reload_after_the_person_repaired_the_file_by_hand_writes_the_workspace_that_was_shown_from_memory()
	{
		await using ControllerFixture f = new();
		Directory.CreateDirectory(f.Folder.Path);
		await File.WriteAllTextAsync(f.Folder.File(), "damaged", Token);
		await f.OpenAsync(Token);
		string shown = Text(f.Snapshot.Workspace!.Layout);
		Assert.IsFalse(await f.Controller.ReloadAsync(Token), "It is still damaged.");

		File.Delete(f.Folder.File());

		Assert.IsTrue(await f.Controller.ReloadAsync(Token));
		Assert.AreEqual(WorkspaceStoreStatus.Ok, f.Snapshot.StoreStatus);
		Assert.IsFalse(f.Snapshot.HasUnsavedChanges);
		Assert.AreEqual(shown, Text((await f.OnDiskAsync(Token)).Workspaces.Single().Layout));
	}

	[TestMethod]
	public async Task A_reload_when_nothing_is_shown_opens_what_the_last_tab_asked_for_and_that_is_the_first_workspace_when_none_asked()
	{
		await using ControllerFixture f = new();
		await f.SeedAsync(Token, W.Doc(1), W.Doc(2));

		Assert.IsTrue(await f.Controller.ReloadAsync(Token));

		Assert.AreEqual(H.G(1), f.Snapshot.Workspace!.Id);
	}

	[TestMethod]
	public async Task Operations_that_are_started_together_run_one_after_the_other_and_all_succeed()
	{
		await using ControllerFixture f = new();
		await f.OpenAsync(Token);

		bool[] results = await Task.WhenAll(Enumerable.Range(0, 10).Select(number => f.Controller.CreateAsync("Created", BuiltInLayouts.SingleKey, Token).AsTask()));

		Assert.IsTrue(results.All(done => done));
		WorkspaceStoreSnapshot disk = await f.OnDiskAsync(Token);
		Assert.HasCount(11, disk.Workspaces);
		Assert.HasCount(11, disk.Workspaces.Select(workspace => workspace.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), "Every name is different.");
		ControllerFixture.AssertConsistent(f.Snapshot, HostDirectory.Empty);
	}

	[TestMethod]
	public async Task A_canceled_operation_changes_nothing_and_lets_the_next_one_run()
	{
		await using ControllerFixture f = new();
		await f.SeedAsync(Token, W.Doc(1), W.Doc(2));
		await f.OpenAsync(Token);
		WorkspaceControllerSnapshot before = f.Snapshot;
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(async () => await f.Controller.SwitchToAsync(H.G(2), canceled.Token));
		await Assert.ThrowsAsync<OperationCanceledException>(async () => await f.Controller.CreateAsync("x", BuiltInLayouts.PairKey, canceled.Token));
		await Assert.ThrowsAsync<OperationCanceledException>(async () => await f.Controller.DeleteAsync(H.G(2), canceled.Token));
		await Assert.ThrowsAsync<OperationCanceledException>(async () => await f.Controller.StartFreshAsync(canceled.Token));
		await Assert.ThrowsAsync<OperationCanceledException>(async () => await f.Controller.RestoreBackupAsync(canceled.Token));
		await Assert.ThrowsAsync<OperationCanceledException>(async () => await f.Controller.ReloadAsync(canceled.Token));

		Assert.AreSame(before, f.Snapshot);
		Assert.IsTrue(await f.Controller.SwitchToAsync(H.G(2), Token));
	}

	[TestMethod]
	public async Task A_closed_controller_refuses_every_operation()
	{
		await using ControllerFixture f = new();
		await f.SeedAsync(Token, W.Doc(1), W.Doc(2));
		await f.OpenAsync(Token);
		Assert.IsTrue(f.Controller.Rename("Renamed so that a backup exists"));
		await f.Controller.FlushAsync(Token);
		await f.Controller.DisposeAsync();
		WorkspaceControllerSnapshot before = f.Snapshot;

		Assert.IsFalse(await f.Controller.SwitchToAsync(H.G(2), Token));
		Assert.IsFalse(await f.Controller.CreateAsync("x", BuiltInLayouts.PairKey, Token));
		Assert.IsFalse(await f.Controller.DeleteAsync(H.G(2), Token));
		Assert.IsFalse(await f.Controller.StartFreshAsync(Token));
		Assert.IsFalse(await f.Controller.RestoreBackupAsync(Token));
		Assert.IsFalse(await f.Controller.ReloadAsync(Token));
		await f.Controller.OpenAsync(new WorkspaceTabTarget(H.G(2)), HostDirectory.Empty, Token);

		Assert.AreSame(before, f.Snapshot);
		Assert.HasCount(2, (await f.OnDiskAsync(Token)).Workspaces);

		await File.WriteAllTextAsync(f.Folder.File(), "damaged after the controller was closed", Token);
		byte[] damaged = f.FileBytes();
		string[] names = f.Folder.Names();

		Assert.IsFalse(await f.Controller.StartFreshAsync(Token), "A closed controller does not move a file aside.");
		Assert.IsFalse(await f.Controller.RestoreBackupAsync(Token), "And does not bring a backup back.");

		CollectionAssert.AreEqual(damaged, f.FileBytes());
		CollectionAssert.AreEqual(names, f.Folder.Names());
	}

	[TestMethod]
	public async Task Switching_is_refused_when_the_file_cannot_be_opened_and_the_snapshot_says_so_until_it_is_read_again()
	{
		await using ControllerFixture f = new();
		await f.SeedAsync(Token, W.Doc(1), W.Doc(2));
		await f.OpenAsync(Token);

		await using (FileStream holder = new(f.Folder.File(), FileMode.Open, FileAccess.Read, FileShare.None))
		{
			Assert.IsFalse(await f.Controller.SwitchToAsync(H.G(2), Token));

			Assert.AreEqual(H.G(1), f.Snapshot.Workspace!.Id);
			Assert.AreEqual(WorkspaceSaveProblem.FileNotRead, f.Snapshot.SaveProblem);
			Assert.IsFalse(f.Snapshot.CanSave);
			Assert.IsNotNull(holder);
		}

		Assert.IsTrue(await f.Controller.ReloadAsync(Token));
		Assert.AreEqual(WorkspaceSaveProblem.None, f.Snapshot.SaveProblem);
		Assert.IsTrue(f.Snapshot.CanSave);
		Assert.IsTrue(await f.Controller.SwitchToAsync(H.G(2), Token));
	}

	[TestMethod]
	public async Task Nothing_is_removed_from_a_file_that_was_not_read_until_it_is_read_again()
	{
		await using ControllerFixture f = new();
		await f.SeedAsync(Token, W.Doc(1), W.Doc(2));

		await using (FileStream holder = new(f.Folder.File(), FileMode.Open, FileAccess.Read, FileShare.None))
		{
			await f.OpenAsync(Token);
			Assert.AreEqual(WorkspaceSaveProblem.FileNotRead, f.Snapshot.SaveProblem);
			Assert.IsNotNull(holder);
		}

		Assert.IsFalse(await f.Controller.DeleteAsync(H.G(2), Token), "The file can be read now, but the controller has not read it: it writes nothing that it did not read.");
		Assert.HasCount(2, (await f.OnDiskAsync(Token)).Workspaces);

		Assert.IsTrue(await f.Controller.ReloadAsync(Token));
		Assert.IsTrue(await f.Controller.DeleteAsync(H.G(2), Token));
		Assert.IsNull((await f.OnDiskAsync(Token)).Find(H.G(2)));
	}

	[TestMethod]
	public async Task Starting_fresh_with_a_file_that_is_held_fails_as_busy_and_changes_nothing_and_works_when_it_is_free()
	{
		await using ControllerFixture f = new(lockTimeout: TimeSpan.FromMilliseconds(200));
		Directory.CreateDirectory(f.Folder.Path);
		await File.WriteAllTextAsync(f.Folder.File(), "{ damaged", Token);
		byte[] damaged = f.FileBytes();
		await f.OpenAsync(Token);

		await using (FileStream foreign = new(f.Folder.File() + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
		{
			Assert.IsFalse(await f.Controller.StartFreshAsync(Token));

			Assert.AreEqual(WorkspaceSaveProblem.Busy, f.Snapshot.SaveProblem);
			CollectionAssert.AreEqual(damaged, f.FileBytes());
			Assert.IsEmpty(AsideFiles(f.Folder));
		}

		Assert.IsTrue(await f.Controller.StartFreshAsync(Token));
		Assert.AreEqual(WorkspaceSaveProblem.None, f.Snapshot.SaveProblem);
	}

	[TestMethod]
	public async Task Restoring_with_a_file_that_is_held_fails_as_busy_and_changes_nothing_and_works_when_it_is_free()
	{
		await using ControllerFixture f = new(lockTimeout: TimeSpan.FromMilliseconds(200));
		await f.SeedAsync(Token, W.Doc(1, "Original"));
		await f.OpenAsync(Token);
		Assert.IsTrue(f.Controller.Rename("Renamed"));
		await f.Controller.FlushAsync(Token);
		await File.WriteAllTextAsync(f.Folder.File(), "damaged", Token);
		Assert.IsTrue(f.Controller.Rename("Renamed again"));
		await f.Controller.FlushAsync(Token);
		byte[] damaged = f.FileBytes();
		Assert.IsTrue(f.Snapshot.BackupAvailable);

		await using (FileStream foreign = new(f.Folder.File() + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
		{
			Assert.IsFalse(await f.Controller.RestoreBackupAsync(Token));

			Assert.AreEqual(WorkspaceSaveProblem.Busy, f.Snapshot.SaveProblem);
			CollectionAssert.AreEqual(damaged, f.FileBytes());
			Assert.IsEmpty(AsideFiles(f.Folder));
		}

		Assert.IsTrue(await f.Controller.RestoreBackupAsync(Token));
		Assert.AreEqual(WorkspaceStoreStatus.Ok, f.Snapshot.StoreStatus);
	}
}
