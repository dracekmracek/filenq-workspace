// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Workspace.Binding;
using FilenQ.Workspace.Controller;
using FilenQ.Workspace.Storage;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

/// <summary>Writing in the background: what a failure says, that nothing is lost by it, and that a file that must not be written is not.</summary>
[TestClass]
public sealed class WorkspaceControllerSaveTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	private static string Text(TileLayout layout)
		=> TileLayoutJson.Write(layout);

	private static int NotWrittenCount(ControllerFixture f)
		=> f.Log.Entries.Count(entry => entry.Contains("not written", StringComparison.OrdinalIgnoreCase));

	[TestMethod]
	public async Task A_write_that_cannot_get_the_lock_is_busy_keeps_the_change_and_is_not_tried_in_a_loop_and_a_flush_writes_it_when_the_lock_is_free()
	{
		await using ControllerFixture f = new(lockTimeout: TimeSpan.FromMilliseconds(200));
		await f.OpenAsync(Token);
		string shown;

		await using (FileStream foreign = new(f.Folder.File() + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
		{
			Assert.IsTrue(f.Controller.Edit(layout => layout.Focus(layout.Tiles[3].Id)).Changed);
			await f.Controller.FlushAsync(Token);

			WorkspaceControllerSnapshot failed = f.Snapshot;
			shown = Text(failed.Workspace!.Layout);

			Assert.AreEqual(WorkspaceSaveProblem.Busy, failed.SaveProblem);
			Assert.IsTrue(failed.HasUnsavedChanges);
			Assert.IsTrue(failed.CanSave, "The file is fine; it is held.");
			Assert.AreEqual(1, NotWrittenCount(f));
			Assert.IsFalse(f.Log.Entries.Any(entry => entry.Contains("unexpected", StringComparison.OrdinalIgnoreCase)), "A busy file is an expected failure.");
			Assert.AreNotEqual(shown, Text((await f.OnDiskAsync(Token)).Workspaces.Single().Layout));

			await Task.Delay(500, Token);
			Assert.AreEqual(1, NotWrittenCount(f), "A write that failed is not tried again by itself.");

			await f.Controller.FlushAsync(Token);
			Assert.AreEqual(2, NotWrittenCount(f), "A flush tries again.");
			Assert.AreEqual(WorkspaceSaveProblem.Busy, f.Snapshot.SaveProblem);
		}

		await f.Controller.FlushAsync(Token);

		Assert.AreEqual(WorkspaceSaveProblem.None, f.Snapshot.SaveProblem);
		Assert.IsFalse(f.Snapshot.HasUnsavedChanges);
		Assert.AreEqual(shown, Text((await f.OnDiskAsync(Token)).Workspaces.Single().Layout));
		Assert.IsTrue(f.Seen.Any(snapshot => snapshot.SaveProblem == WorkspaceSaveProblem.Busy), "The window was told.");
		Assert.AreEqual(WorkspaceSaveProblem.None, f.Seen[^1].SaveProblem);
	}

	[TestMethod]
	public async Task The_next_change_tries_a_write_that_failed_again_without_a_flush()
	{
		await using ControllerFixture f = new(lockTimeout: TimeSpan.FromMilliseconds(200));
		await f.OpenAsync(Token);

		await using (FileStream foreign = new(f.Folder.File() + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
		{
			Assert.IsTrue(f.Controller.Edit(layout => layout.Focus(layout.Tiles[1].Id)).Changed);
			await f.Controller.FlushAsync(Token);
			Assert.AreEqual(WorkspaceSaveProblem.Busy, f.Snapshot.SaveProblem);
		}

		Assert.IsTrue(f.Controller.Edit(layout => layout.Focus(layout.Tiles[2].Id)).Changed);
		await f.Controller.FlushAsync(Token);

		Assert.AreEqual(WorkspaceSaveProblem.None, f.Snapshot.SaveProblem);
		Assert.AreEqual(Text(f.Snapshot.Workspace!.Layout), Text((await f.OnDiskAsync(Token)).Workspaces.Single().Layout), "Both changes are in the file: the one that failed and the one after it.");
	}

	[TestMethod]
	public async Task A_disk_that_refuses_is_a_failed_write_and_the_change_is_written_when_it_does_not_refuse()
	{
		await using ControllerFixture f = new();
		await f.OpenAsync(Token);
		File.Delete(f.Folder.File());
		Directory.CreateDirectory(f.Folder.File());

		Assert.IsTrue(f.Controller.Edit(layout => layout.Focus(layout.Tiles[3].Id)).Changed);
		await f.Controller.FlushAsync(Token);

		Assert.AreEqual(WorkspaceSaveProblem.Failed, f.Snapshot.SaveProblem);
		Assert.IsTrue(f.Snapshot.HasUnsavedChanges);
		Assert.IsTrue(f.Snapshot.CanSave);
		Assert.IsFalse(f.Log.Entries.Any(entry => entry.Contains(f.Folder.Path, StringComparison.Ordinal)), "No place is logged.");
		Assert.AreEqual(1, NotWrittenCount(f));
		Assert.IsFalse(f.Log.Entries.Any(entry => entry.Contains("unexpected", StringComparison.OrdinalIgnoreCase)), "A disk that refuses is an expected failure.");

		Directory.Delete(f.Folder.File());
		await f.Controller.FlushAsync(Token);

		Assert.AreEqual(WorkspaceSaveProblem.None, f.Snapshot.SaveProblem);
		Assert.IsFalse(f.Snapshot.HasUnsavedChanges);
		W.AssertSame([f.Snapshot.Workspace!], (await f.OnDiskAsync(Token)).Workspaces, "on disk");
	}

	[TestMethod]
	public async Task A_file_that_would_be_too_large_is_a_limit_that_the_person_gets_out_of_by_making_the_workspace_smaller()
	{
		int size;

		await using (ControllerFixture probe = new())
		{
			await probe.OpenAsync(Token);
			size = probe.FileBytes().Length;
		}

		await using ControllerFixture f = new(maxFileBytes: size + 20);
		await f.OpenAsync(Token);
		byte[] before = f.FileBytes();

		Assert.IsTrue(f.Controller.Rename(new string('a', WorkspaceLimits.MaxNameLength)));
		await f.Controller.FlushAsync(Token);

		Assert.AreEqual(WorkspaceSaveProblem.Limit, f.Snapshot.SaveProblem);
		Assert.IsTrue(f.Snapshot.HasUnsavedChanges);
		Assert.IsTrue(f.Snapshot.CanSave);
		CollectionAssert.AreEqual(before, f.FileBytes(), "A file that does not fit is not written at all.");

		Assert.IsTrue(f.Controller.Rename("Smaller"));
		await f.Controller.FlushAsync(Token);

		Assert.AreEqual(WorkspaceSaveProblem.None, f.Snapshot.SaveProblem);
		Assert.IsFalse(f.Snapshot.HasUnsavedChanges);
		Assert.AreEqual("Smaller", (await f.OnDiskAsync(Token)).Workspaces.Single().Name);
	}

	[TestMethod]
	public async Task A_file_that_another_window_left_damaged_is_not_written_from_then_on_and_the_snapshot_says_what_it_is()
	{
		await using ControllerFixture f = new();
		await f.SeedAsync(Token, W.Doc(1), W.Doc(2), W.Doc(3));
		await f.OpenAsync(Token);
		Assert.HasCount(3, f.Snapshot.Workspaces);
		await File.WriteAllTextAsync(f.Folder.File(), "{ damaged by another window", Token);
		byte[] damaged = f.FileBytes();

		Assert.IsTrue(f.Controller.Edit(layout => layout.Focus(layout.Tiles[3].Id)).Changed);
		await f.Controller.FlushAsync(Token);

		WorkspaceControllerSnapshot snapshot = f.Snapshot;

		Assert.AreEqual(WorkspaceSaveProblem.FileProtected, snapshot.SaveProblem);
		Assert.AreEqual(WorkspaceStoreStatus.Unreadable, snapshot.StoreStatus);
		Assert.IsNotNull(snapshot.StoreProblem);
		Assert.IsFalse(snapshot.CanSave);
		Assert.IsTrue(snapshot.HasUnsavedChanges);
		Assert.HasCount(1, snapshot.Workspaces, "What the file had is not known any more; the one that is shown is.");

		Assert.IsTrue(f.Controller.Edit(layout => layout.Focus(layout.Tiles[0].Id)).Changed);
		await f.Controller.FlushAsync(Token);
		Assert.IsTrue(f.Controller.Rename("again"));
		await f.Controller.FlushAsync(Token);

		CollectionAssert.AreEqual(damaged, f.FileBytes());
		Assert.AreEqual(1, NotWrittenCount(f), "Only the first change tried: a file that is known to be protected is not tried again.");
		Assert.IsFalse(f.Log.Entries.Any(entry => entry.Contains("unexpected", StringComparison.OrdinalIgnoreCase)), "A protected file is an expected failure.");
	}

	[TestMethod]
	public async Task A_file_that_a_newer_build_wrote_while_the_workspace_was_shown_is_not_written()
	{
		await using ControllerFixture f = new();
		await f.OpenAsync(Token);
		await File.WriteAllTextAsync(f.Folder.File(), W.FileText(version: "99", workspaces: "[]"), Token);
		byte[] newer = f.FileBytes();

		Assert.IsTrue(f.Controller.Edit(layout => layout.Focus(layout.Tiles[3].Id)).Changed);
		await f.Controller.FlushAsync(Token);

		Assert.AreEqual(WorkspaceStoreStatus.NewerVersion, f.Snapshot.StoreStatus);
		Assert.AreEqual(WorkspaceSaveProblem.FileProtected, f.Snapshot.SaveProblem);
		CollectionAssert.AreEqual(newer, f.FileBytes());
	}

	[TestMethod]
	public async Task A_closed_controller_writes_nothing_more_even_when_its_last_flush_failed()
	{
		await using ControllerFixture f = new(lockTimeout: TimeSpan.FromMilliseconds(200));
		await f.OpenAsync(Token);
		Assert.IsTrue(f.Controller.Edit(layout => layout.Focus(layout.Tiles[3].Id), persist: false).Changed);
		string shown = Text(f.Snapshot.Workspace!.Layout);

		await using (FileStream foreign = new(f.Folder.File() + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
			await f.Controller.DisposeAsync();

		byte[] before = f.FileBytes();
		Assert.AreNotEqual(shown, Text((await f.OnDiskAsync(Token)).Workspaces.Single().Layout), "The flush that closed the controller could not write: the file was held.");

		await f.Controller.FlushAsync(Token);

		CollectionAssert.AreEqual(before, f.FileBytes(), "The file is free now, and a controller that is closed does not write into it.");
	}

	[TestMethod]
	public async Task A_failure_that_nobody_expected_is_a_failed_write_and_its_type_is_logged_and_nothing_else_about_it()
	{
		await using ControllerFixture f = new();
		await f.OpenAsync(Token);
		f.Store.Dispose();

		Assert.IsTrue(f.Controller.Edit(layout => layout.Focus(layout.Tiles[3].Id)).Changed);
		await f.Controller.FlushAsync(Token);

		Assert.AreEqual(WorkspaceSaveProblem.Failed, f.Snapshot.SaveProblem);
		Assert.IsTrue(f.Snapshot.HasUnsavedChanges);
		Assert.AreEqual(1, f.Log.Entries.Count(entry => entry.Contains("unexpected", StringComparison.OrdinalIgnoreCase)));
		Assert.IsTrue(f.Log.Entries.Any(entry => entry.Contains(nameof(ObjectDisposedException), StringComparison.Ordinal)), "The type of the exception is logged.");
		Assert.IsFalse(f.Log.Entries.Any(entry => entry.Contains(f.Folder.Path, StringComparison.Ordinal)), "No place is logged.");
	}

	[TestMethod]
	public async Task A_folder_that_cannot_be_made_is_a_failed_write_and_not_an_unexpected_one_and_the_change_is_written_when_it_can()
	{
		await using ControllerFixture f = new();
		await f.OpenAsync(Token);
		await f.Controller.FlushAsync(Token);
		string folder = f.Folder.Path;

		Directory.Delete(folder, recursive: true);
		await File.WriteAllTextAsync(folder, "A file where the folder of the workspaces should be.", Token);

		Assert.IsTrue(f.Controller.Edit(layout => layout.Focus(layout.Tiles[3].Id)).Changed);
		await f.Controller.FlushAsync(Token);

		Assert.AreEqual(WorkspaceSaveProblem.Failed, f.Snapshot.SaveProblem);
		Assert.IsTrue(f.Snapshot.HasUnsavedChanges);
		Assert.IsFalse(f.Log.Entries.Any(entry => entry.Contains("unexpected", StringComparison.OrdinalIgnoreCase)), "A disk error is an expected failure.");

		File.Delete(folder);
		Directory.CreateDirectory(folder);
		await f.Controller.FlushAsync(Token);

		Assert.AreEqual(WorkspaceSaveProblem.None, f.Snapshot.SaveProblem);
		Assert.IsFalse(f.Snapshot.HasUnsavedChanges);
		W.AssertSame([f.Snapshot.Workspace!], (await f.OnDiskAsync(Token)).Workspaces, "on disk");
	}

	[TestMethod]
	public async Task A_write_keeps_the_workspaces_that_another_window_added_meanwhile()
	{
		await using ControllerFixture f = new();
		await f.OpenAsync(Token);
		await f.SeedAsync(Token, W.Doc(1, "Other one"), W.Doc(2, "Other two"));

		Assert.IsTrue(f.Controller.Edit(layout => layout.Focus(layout.Tiles[3].Id)).Changed);
		await f.Controller.FlushAsync(Token);

		WorkspaceStoreSnapshot disk = await f.OnDiskAsync(Token);

		Assert.HasCount(3, disk.Workspaces);
		Assert.IsTrue(disk.Workspaces.Any(workspace => workspace.Name == "Other one"));
		Assert.IsTrue(disk.Workspaces.Any(workspace => workspace.Name == "Other two"));
		Assert.AreEqual(Text(f.Snapshot.Workspace!.Layout), Text(disk.Find(f.Snapshot.Workspace.Id)!.Layout));
	}

	[TestMethod]
	public async Task A_change_is_written_in_the_background_without_a_flush_and_so_is_a_new_name()
	{
		await using ControllerFixture f = new();
		await f.OpenAsync(Token);

		Assert.IsTrue(f.Controller.Edit(layout => layout.Focus(layout.Tiles[3].Id)).Changed);
		await WaitForAsync(async () => !f.Snapshot.HasUnsavedChanges);
		Assert.AreEqual(Text(f.Snapshot.Workspace!.Layout), Text((await f.OnDiskAsync(Token)).Workspaces.Single().Layout));

		Assert.IsTrue(f.Controller.Rename("Written by itself"));
		await WaitForAsync(async () => (await f.OnDiskAsync(Token)).Workspaces.Single().Name == "Written by itself");
	}

	[TestMethod]
	public async Task While_a_write_is_going_on_a_new_snapshot_still_says_that_changes_are_not_written()
	{
		await using ControllerFixture f = new(lockTimeout: TimeSpan.FromSeconds(30));
		await f.OpenAsync(Token, new WorkspaceTabTarget(host: H.G(1)), ControllerFixture.Hosts(1));

		await using (FileStream foreign = new(f.Folder.File() + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
		{
			Assert.IsTrue(f.Controller.Edit(layout => layout.Focus(layout.Tiles[3].Id)).Changed);
			await Task.Delay(150, Token);

			Assert.IsNotEmpty(f.Controller.UpdateHosts(ControllerFixture.Hosts(2)), "The host of the workspace is gone, which is a change of the snapshot that is not a change to write.");
			Assert.IsTrue(f.Snapshot.HasUnsavedChanges, "The write has begun and has not ended.");
		}

		await f.Controller.FlushAsync(Token);
		Assert.IsFalse(f.Snapshot.HasUnsavedChanges);
	}

	private static async Task WaitForAsync(Func<Task<bool>> condition)
	{
		long started = System.Diagnostics.Stopwatch.GetTimestamp();

		while (!await condition())
		{
			Assert.IsLessThan(10_000, (int)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, "What was changed was not written by itself.");
			await Task.Delay(20);
		}
	}

	[TestMethod]
	public async Task A_flush_with_nothing_to_write_writes_nothing()
	{
		await using ControllerFixture f = new();
		await f.OpenAsync(Token);
		long revision = (await f.OnDiskAsync(Token)).Revision;
		int announced = f.Seen.Count;

		await f.Controller.FlushAsync(Token);
		await f.Controller.FlushAsync(Token);

		Assert.AreEqual(revision, (await f.OnDiskAsync(Token)).Revision);
		Assert.AreEqual(announced, f.Seen.Count);
	}

	[TestMethod]
	public async Task Canceling_the_wait_for_a_flush_does_not_cancel_the_write()
	{
		await using ControllerFixture f = new(lockTimeout: TimeSpan.FromSeconds(30));
		await f.OpenAsync(Token);
		string shown;

		await using (FileStream foreign = new(f.Folder.File() + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
		{
			Assert.IsTrue(f.Controller.Edit(layout => layout.Focus(layout.Tiles[3].Id)).Changed);
			shown = Text(f.Snapshot.Workspace!.Layout);
			using CancellationTokenSource cancel = new(TimeSpan.FromMilliseconds(150));

			await Assert.ThrowsAsync<OperationCanceledException>(async () => await f.Controller.FlushAsync(cancel.Token));

			Assert.IsTrue(f.Snapshot.HasUnsavedChanges);
		}

		await f.Controller.FlushAsync(Token);

		Assert.IsFalse(f.Snapshot.HasUnsavedChanges);
		Assert.AreEqual(WorkspaceSaveProblem.None, f.Snapshot.SaveProblem);
		Assert.AreEqual(shown, Text((await f.OnDiskAsync(Token)).Workspaces.Single().Layout));
	}

	[TestMethod]
	public async Task Closing_the_controller_writes_what_is_not_written_and_a_closed_controller_is_quiet()
	{
		await using ControllerFixture f = new();
		await f.OpenAsync(Token);
		Assert.IsTrue(f.Controller.Edit(layout => layout.Focus(layout.Tiles[3].Id), persist: false).Changed);
		string shown = Text(f.Snapshot.Workspace!.Layout);

		await f.Controller.DisposeAsync();
		await f.Controller.DisposeAsync();

		Assert.AreEqual(shown, Text((await f.OnDiskAsync(Token)).Workspaces.Single().Layout));
		int announced = f.Seen.Count;
		Assert.IsFalse(f.Controller.Rename("after"));
		await f.Controller.FlushAsync(Token);
		Assert.AreEqual(announced, f.Seen.Count);
		Assert.AreEqual(shown, Text((await f.OnDiskAsync(Token)).Workspaces.Single().Layout));
	}

	[TestMethod]
	public async Task Closing_the_controller_when_the_file_is_protected_loses_nothing_that_was_in_the_file_and_does_not_hang()
	{
		await using ControllerFixture f = new();
		Directory.CreateDirectory(f.Folder.Path);
		await File.WriteAllTextAsync(f.Folder.File(), "not json", Token);
		byte[] before = f.FileBytes();
		await f.OpenAsync(Token);
		Assert.IsTrue(f.Controller.Edit(layout => layout.Focus(layout.Tiles[3].Id)).Changed);

		await f.Controller.DisposeAsync();

		CollectionAssert.AreEqual(before, f.FileBytes());
	}

	[TestMethod]
	public async Task Edits_from_many_threads_with_flushes_between_them_end_with_the_file_that_the_snapshot_describes_and_every_revision_announced_once()
	{
		await using ControllerFixture f = new();
		await f.OpenAsync(Token);
		SplitId[] splits = [.. f.Snapshot.Workspace!.Layout.Splits.Select(split => split.Id)];
		Exception? failure = null;

		Task[] workers = [.. Enumerable.Range(0, 6).Select(worker => Task.Run(async () =>
		{
			Random random = new(worker + 1);

			try
			{
				for (int index = 0; index < 150; index++)
				{
					int choice = random.Next(10);

					if (choice < 6)
					{
						SplitId split = splits[random.Next(splits.Length)];
						int share = 100 + random.Next(800);
						_ = f.Controller.Edit(layout => layout.Resize(split, share), persist: random.Next(3) != 0);
					}
					else if (choice < 8)
					{
						_ = f.Controller.Edit(layout => layout.Focus(layout.Tiles[random.Next(layout.TileCount)].Id));
					}
					else if (choice < 9)
					{
						_ = f.Controller.Rename("name " + random.Next(1000));
					}
					else
					{
						await f.Controller.FlushAsync(Token);
					}
				}
			}
#pragma warning disable CA1031 // The test reports what any worker threw.
			catch (Exception ex)
			{
				failure = ex;
			}
#pragma warning restore CA1031
		}, Token))];

		await Task.WhenAll(workers);
		await f.Controller.FlushAsync(Token);

		Assert.IsNull(failure, failure?.ToString());
		WorkspaceControllerSnapshot snapshot = f.Snapshot;
		WorkspaceStoreSnapshot disk = await f.OnDiskAsync(Token);

		Assert.IsFalse(snapshot.HasUnsavedChanges);
		Assert.AreEqual(WorkspaceSaveProblem.None, snapshot.SaveProblem);
		W.AssertSame([snapshot.Workspace!], disk.Workspaces, "on disk");
		ControllerFixture.AssertConsistent(snapshot, HostDirectory.Empty);

		long[] revisions = [.. f.Seen.Select(seen => seen.Revision).Order()];
		CollectionAssert.AreEqual(Enumerable.Range(1, (int)snapshot.Revision).Select(number => (long)number).ToArray(), revisions, "Every revision was announced, once.");
	}
}
