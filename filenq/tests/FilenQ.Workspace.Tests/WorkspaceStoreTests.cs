// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Text;
using FilenQ.Workspace.Storage;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

/// <summary>The file of workspaces as a person uses it: saving, loading, replacing, removing, the revision, the limits and the event.</summary>
[TestClass]
public sealed class WorkspaceStoreTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	[TestMethod]
	public async Task A_store_without_a_file_is_empty_and_writable_and_reading_creates_nothing()
	{
		using TempFolder folder = new();
		using WorkspaceStore store = new(folder.File());

		WorkspaceStoreSnapshot snapshot = await store.LoadAsync(Token);

		Assert.AreEqual(WorkspaceStoreStatus.Missing, snapshot.Status);
		Assert.IsEmpty(snapshot.Workspaces);
		Assert.AreEqual(0, snapshot.Revision);
		Assert.IsTrue(snapshot.CanWrite);
		Assert.IsFalse(snapshot.BackupAvailable);
		Assert.IsNull(snapshot.Problem);
		Assert.IsFalse(Directory.Exists(folder.Path), "A read does not make the folder.");
	}

	[TestMethod]
	public void The_path_of_the_file_must_be_a_full_path()
	{
		Assert.ThrowsExactly<ArgumentException>(() => new WorkspaceStore("workspaces.json"));
		Assert.ThrowsExactly<ArgumentException>(() => new WorkspaceStore("  "));
		Assert.ThrowsExactly<ArgumentException>(() => new WorkspaceStore(string.Empty));
		Assert.ThrowsExactly<ArgumentNullException>(() => new WorkspaceStore(null!));
		Assert.AreEqual("workspaces.json", WorkspaceStore.DefaultFileName);
	}

	[TestMethod]
	public async Task Saving_makes_the_folder_and_the_file_and_what_is_saved_reads_back_in_another_store()
	{
		using TempFolder folder = new();
		string path = Path.Combine(folder.Path, "deeper", "still", "workspaces.json");
		WorkspaceDocument workspace = W.Doc(1, "  Main  ", TilePresets.TwoColumns(L.Files("/srv/www"), L.Terminal(HostBinding.Pinned(L.HostA), "/home")), host: 6);

		using (WorkspaceStore writer = new(path))
		{
			WorkspaceStoreSnapshot saved = await writer.SaveAsync(workspace, Token);

			Assert.AreEqual(WorkspaceStoreStatus.Ok, saved.Status);
			Assert.AreEqual(1, saved.Revision);
			Assert.HasCount(1, saved.Workspaces);
			Assert.AreEqual("Main", saved.Workspaces[0].Name, "The answer has the name trimmed.");
		}

		Assert.IsTrue(File.Exists(path));
		StringAssert.Contains(await File.ReadAllTextAsync(path, Token), "\"name\": \"Main\"", "The file has the name trimmed.");

		using WorkspaceStore reader = new(path);
		WorkspaceStoreSnapshot loaded = await reader.LoadAsync(Token);

		Assert.AreEqual(WorkspaceStoreStatus.Ok, loaded.Status);
		Assert.AreEqual(1, loaded.Revision);
		W.AssertSame([workspace.Normalized()], loaded.Workspaces, "loaded");
		Assert.AreEqual("Main", loaded.Workspaces[0].Name, "The store keeps the name trimmed.");
		Assert.AreEqual(H.G(6), loaded.Find(H.G(1))!.LinkedHost);
	}

	[TestMethod]
	public async Task A_workspace_with_an_identity_that_is_there_is_replaced_where_it_stands_and_a_new_one_goes_to_the_end()
	{
		using TempFolder folder = new();
		using WorkspaceStore store = new(folder.File());

		await store.SaveAsync(W.Doc(1), Token);
		await store.SaveAsync(W.Doc(2), Token);
		await store.SaveAsync(W.Doc(3), Token);
		WorkspaceStoreSnapshot replaced = await store.SaveAsync(W.Doc(2, "Renamed", TilePresets.OneTile(L.Hosts()), host: 4), Token);

		CollectionAssert.AreEqual(new[] { H.G(1), H.G(2), H.G(3) }, replaced.Workspaces.Select(w => w.Id).ToArray());
		Assert.AreEqual("Renamed", replaced.Workspaces[1].Name);
		Assert.AreEqual(H.G(4), replaced.Workspaces[1].LinkedHost);
		Assert.AreEqual("Workspace 1", replaced.Workspaces[0].Name, "The others are as they were.");

		WorkspaceStoreSnapshot added = await store.SaveAsync(W.Doc(0x7A), Token);
		CollectionAssert.AreEqual(new[] { H.G(1), H.G(2), H.G(3), H.G(0x7A) }, added.Workspaces.Select(w => w.Id).ToArray());
		W.AssertSame(added.Workspaces, (await store.LoadAsync(Token)).Workspaces, "reloaded");
	}

	[TestMethod]
	public async Task Every_write_raises_the_revision_by_one_and_a_removal_of_nothing_is_not_a_write()
	{
		using TempFolder folder = new();
		using WorkspaceStore store = new(folder.File());

		Assert.AreEqual(1, (await store.SaveAsync(W.Doc(1), Token)).Revision);
		Assert.AreEqual(2, (await store.SaveAsync(W.Doc(1), Token)).Revision, "Saving the same thing again is a write.");
		Assert.AreEqual(3, (await store.SaveAsync(W.Doc(2), Token)).Revision);

		byte[] before = await File.ReadAllBytesAsync(folder.File(), Token);
		WorkspaceStoreSnapshot nothing = await store.RemoveAsync(H.G(99), Token);

		Assert.AreEqual(3, nothing.Revision);
		Assert.HasCount(2, nothing.Workspaces);
		CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(folder.File(), Token), "Nothing was written.");
		Assert.AreEqual(4, (await store.RemoveAsync(H.G(1), Token)).Revision);
	}

	[TestMethod]
	public async Task Removing_a_workspace_removes_that_one_and_keeps_the_order_of_the_others()
	{
		using TempFolder folder = new();
		using WorkspaceStore store = new(folder.File());

		foreach (int number in new[] { 1, 2, 3, 4 })
			await store.SaveAsync(W.Doc(number), Token);

		WorkspaceStoreSnapshot snapshot = await store.RemoveAsync(H.G(2), Token);

		CollectionAssert.AreEqual(new[] { H.G(1), H.G(3), H.G(4) }, snapshot.Workspaces.Select(w => w.Id).ToArray());
		Assert.IsNull(snapshot.Find(H.G(2)));
		Assert.IsNotNull(snapshot.Find(H.G(3)));

		snapshot = await store.RemoveAsync(H.G(1), Token);
		snapshot = await store.RemoveAsync(H.G(3), Token);
		snapshot = await store.RemoveAsync(H.G(4), Token);

		Assert.IsEmpty(snapshot.Workspaces);
		Assert.AreEqual(WorkspaceStoreStatus.Ok, snapshot.Status, "A file without workspaces is a file.");
		Assert.AreEqual(WorkspaceStoreStatus.Ok, (await store.LoadAsync(Token)).Status);
	}

	[TestMethod]
	public async Task Removing_from_a_store_that_has_no_file_writes_no_file()
	{
		using TempFolder folder = new();
		using WorkspaceStore store = new(folder.File());

		WorkspaceStoreSnapshot snapshot = await store.RemoveAsync(H.G(1), Token);

		Assert.AreEqual(WorkspaceStoreStatus.Missing, snapshot.Status);
		Assert.IsFalse(File.Exists(folder.File()));
		CollectionAssert.AreEqual(new[] { "workspaces.json.lock" }, folder.Names(), "Only the lock was made.");
	}

	[TestMethod]
	public async Task A_workspace_that_breaks_a_rule_is_refused_before_anything_is_written()
	{
		using TempFolder folder = new();
		using WorkspaceStore store = new(folder.File());
		TileLayout broken = L.Squares() with { NextId = 0 };

		foreach (WorkspaceDocument bad in new[] { new WorkspaceDocument(Guid.Empty, "Main", L.Squares()), W.Doc(1, ""), W.Doc(1, new string('x', 65)), W.Doc(1, "cut \uD83D"), W.Doc(1, layout: broken), new WorkspaceDocument(H.G(1), "Main", null!) })
			await Assert.ThrowsExactlyAsync<ArgumentException>(async () => await store.SaveAsync(bad, Token));

		await Assert.ThrowsExactlyAsync<ArgumentNullException>(async () => await store.SaveAsync(null!, Token));

		Assert.IsFalse(Directory.Exists(folder.Path), "No folder, no file and no lock were made.");
	}

	[TestMethod]
	public async Task The_sentence_of_a_refusal_is_the_one_that_the_workspace_gives()
	{
		using TempFolder folder = new();
		using WorkspaceStore store = new(folder.File());

		ArgumentException failure = await Assert.ThrowsExactlyAsync<ArgumentException>(async () => await store.SaveAsync(W.Doc(1, " "), Token));

		StringAssert.StartsWith(failure.Message, "A workspace needs a name.");
		Assert.AreEqual("workspace", failure.ParamName);
	}

	[TestMethod]
	public async Task A_refused_workspace_leaves_the_file_as_it_was()
	{
		using TempFolder folder = new();
		using WorkspaceStore store = new(folder.File());
		await store.SaveAsync(W.Doc(1), Token);
		byte[] before = await File.ReadAllBytesAsync(folder.File(), Token);

		await Assert.ThrowsExactlyAsync<ArgumentException>(async () => await store.SaveAsync(W.Doc(1, ""), Token));

		CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(folder.File(), Token));
		CollectionAssert.AreEqual(new[] { "workspaces.json", "workspaces.json.lock" }, folder.Names(), "No backup and no temporary file.");
	}

	[TestMethod]
	public async Task The_most_workspaces_can_be_kept_and_a_new_one_after_that_is_refused_while_a_change_to_one_that_is_there_is_not()
	{
		using TempFolder folder = new();
		using WorkspaceStore store = new(folder.File());

		for (int number = 1; number <= WorkspaceLimits.MaxWorkspaces; number++)
			await store.SaveAsync(W.Doc(number), Token);

		byte[] before = await File.ReadAllBytesAsync(folder.File(), Token);
		WorkspaceLimitException failure = await Assert.ThrowsExactlyAsync<WorkspaceLimitException>(async () => await store.SaveAsync(W.Doc(WorkspaceLimits.MaxWorkspaces + 1), Token));

		Assert.AreEqual(WorkspaceLimit.Count, failure.Limit);
		StringAssert.Contains(failure.Message, "32 workspaces");
		CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(folder.File(), Token), "Nothing was written.");

		WorkspaceStoreSnapshot replaced = await store.SaveAsync(W.Doc(5, "Still allowed"), Token);
		Assert.HasCount(WorkspaceLimits.MaxWorkspaces, replaced.Workspaces);
		Assert.AreEqual("Still allowed", replaced.Workspaces[4].Name);

		WorkspaceStoreSnapshot removed = await store.RemoveAsync(H.G(1), Token);
		Assert.HasCount(WorkspaceLimits.MaxWorkspaces - 1, removed.Workspaces);
		Assert.HasCount(WorkspaceLimits.MaxWorkspaces, (await store.SaveAsync(W.Doc(WorkspaceLimits.MaxWorkspaces + 1), Token)).Workspaces);
	}

	[TestMethod]
	public async Task A_file_may_be_as_large_as_the_limit_and_not_one_byte_larger_when_it_is_written_and_when_it_is_read()
	{
		using TempFolder folder = new();
		WorkspaceDocument workspace = W.Doc(1);
		int size = WorkspaceFile.Serialize(1, [workspace]).Length;

		using (WorkspaceStore exact = new(folder.File()) { MaxFileBytes = size })
		{
			Assert.AreEqual(WorkspaceStoreStatus.Ok, (await exact.SaveAsync(workspace, Token)).Status, "A file of the limit is written.");
			Assert.AreEqual(size, new FileInfo(folder.File()).Length);
			Assert.AreEqual(WorkspaceStoreStatus.Ok, (await exact.LoadAsync(Token)).Status, "A file of the limit is read.");
		}

		using (WorkspaceStore smaller = new(folder.File()) { MaxFileBytes = size - 1 })
		{
			WorkspaceStoreSnapshot loaded = await smaller.LoadAsync(Token);
			Assert.AreEqual(WorkspaceStoreStatus.Unreadable, loaded.Status, "A file one byte over the limit is not read.");
			StringAssert.Contains(loaded.Problem, "larger than the limit");
		}

		using TempFolder other = new();
		using WorkspaceStore refusing = new(other.File()) { MaxFileBytes = size - 1 };

		WorkspaceLimitException failure = await Assert.ThrowsExactlyAsync<WorkspaceLimitException>(async () => await refusing.SaveAsync(workspace, Token));
		Assert.AreEqual(WorkspaceLimit.FileSize, failure.Limit);
		Assert.IsFalse(File.Exists(other.File()), "Nothing was written.");
		CollectionAssert.AreEqual(new[] { "workspaces.json.lock" }, other.Names(), "No temporary file is left either.");
	}

	[TestMethod]
	public async Task The_most_workspaces_of_the_largest_kind_fit_in_the_file_when_the_last_is_saved_through_the_store_and_read_back()
	{
		using TempFolder folder = new();
		TileLayout layout = TilePresets.Grid(4, 4, [.. Enumerable.Range(0, TileLimits.MaxTiles).Select(_ => L.Files(new string('<', TileLimits.MaxLocationLength)))]);

		// The file is written whole for all but the last, which goes through the store and its limits: saving 32 of them one by one would write a gigabyte for nothing.
		Directory.CreateDirectory(folder.Path);
		await File.WriteAllBytesAsync(folder.File(), WorkspaceFile.Serialize(31, [.. Enumerable.Range(1, WorkspaceLimits.MaxWorkspaces - 1).Select(n => W.Doc(n, layout: layout))]), Token);

		using WorkspaceStore store = new(folder.File());
		WorkspaceStoreSnapshot saved = await store.SaveAsync(W.Doc(WorkspaceLimits.MaxWorkspaces, layout: layout), Token);
		WorkspaceStoreSnapshot loaded = await store.LoadAsync(Token);

		Assert.AreEqual(WorkspaceStoreStatus.Ok, saved.Status);
		Assert.AreEqual(WorkspaceStoreStatus.Ok, loaded.Status, loaded.Problem);
		Assert.AreEqual(32, loaded.Revision);
		Assert.HasCount(WorkspaceLimits.MaxWorkspaces, loaded.Workspaces);
		Assert.IsLessThan(WorkspaceLimits.MaxFileBytes, new FileInfo(folder.File()).Length);
		Assert.AreEqual(TileLayoutJson.Write(layout), TileLayoutJson.Write(loaded.Workspaces[^1].Layout));
	}

	[TestMethod]
	public async Task Changes_are_announced_with_the_state_after_them_and_nothing_else_is()
	{
		using TempFolder folder = new();
		using WorkspaceStore store = new(folder.File());
		List<WorkspaceStoreSnapshot> seen = [];
		store.Changed += (_, e) => seen.Add(e.Snapshot);

		await store.LoadAsync(Token);
		await store.RemoveAsync(H.G(1), Token);
		Assert.IsEmpty(seen, "Neither a read nor a removal of nothing is a change.");

		WorkspaceStoreSnapshot saved = await store.SaveAsync(W.Doc(1), Token);
		await store.SaveAsync(W.Doc(2), Token);
		await store.RemoveAsync(H.G(1), Token);
		await Assert.ThrowsExactlyAsync<ArgumentException>(async () => await store.SaveAsync(W.Doc(3, ""), Token));

		Assert.HasCount(3, seen);
		Assert.AreSame(saved, seen[0]);
		CollectionAssert.AreEqual(new long[] { 1, 2, 3 }, seen.Select(s => s.Revision).ToArray());
		CollectionAssert.AreEqual(new[] { H.G(2) }, seen[2].Workspaces.Select(w => w.Id).ToArray());
	}

	[TestMethod]
	public async Task A_handler_that_throws_does_not_fail_the_change_and_the_others_are_still_told()
	{
		using TempFolder folder = new();
		using WorkspaceStore store = new(folder.File());
		int told = 0;
		store.Changed += (_, _) => throw new InvalidOperationException("a listener failed");
		store.Changed += (_, _) => told++;

		WorkspaceStoreSnapshot saved = await store.SaveAsync(W.Doc(1), Token);

		Assert.AreEqual(WorkspaceStoreStatus.Ok, saved.Status);
		Assert.AreEqual(1, told);
		Assert.HasCount(1, (await store.LoadAsync(Token)).Workspaces);
	}

	[TestMethod]
	public async Task A_store_that_was_disposed_refuses_work()
	{
		using TempFolder folder = new();
		WorkspaceStore store = new(folder.File());
		store.Dispose();

		await Assert.ThrowsExactlyAsync<ObjectDisposedException>(async () => await store.SaveAsync(W.Doc(1), Token));
		await Assert.ThrowsExactlyAsync<ObjectDisposedException>(async () => await store.RemoveAsync(H.G(1), Token));
		await Assert.ThrowsExactlyAsync<ObjectDisposedException>(async () => await store.StartFreshAsync(Token));
		await Assert.ThrowsExactlyAsync<ObjectDisposedException>(async () => await store.RestoreBackupAsync(Token));
	}

	[TestMethod]
	public async Task The_file_is_text_that_a_person_can_read_and_holds_no_more_than_the_workspaces()
	{
		using TempFolder folder = new();
		using WorkspaceStore store = new(folder.File());
		await store.SaveAsync(W.Doc(1, "Správa", TilePresets.OneTile(L.Terminal(HostBinding.Pinned(L.HostA), "/srv")), host: 2), Token);

		string text = await File.ReadAllTextAsync(folder.File(), Encoding.UTF8, Token);

		StringAssert.StartsWith(text, "{\n  \"schemaVersion\": 1,\n  \"revision\": 1,\n  \"workspaces\": [");
		StringAssert.Contains(text, "\"name\": \"Spr\\u00E1va\"");
		StringAssert.Contains(text, "\"location\": \"/srv\"");
		Assert.IsFalse(text.Contains("password", StringComparison.OrdinalIgnoreCase));
		Assert.IsFalse(text.Contains('\r', StringComparison.Ordinal));
	}

	[TestMethod]
	public async Task Workspaces_that_were_loaded_are_not_changed_by_a_later_save()
	{
		using TempFolder folder = new();
		using WorkspaceStore store = new(folder.File());
		await store.SaveAsync(W.Doc(1, "One"), Token);

		WorkspaceStoreSnapshot first = await store.LoadAsync(Token);
		await store.SaveAsync(W.Doc(1, "Changed"), Token);
		await store.SaveAsync(W.Doc(2), Token);

		Assert.AreEqual("One", first.Workspaces[0].Name);
		Assert.HasCount(1, first.Workspaces);
		Assert.AreEqual(1, first.Revision);
	}

	[TestMethod]
	public void A_snapshot_finds_a_workspace_by_identity_and_says_whether_a_change_would_be_accepted()
	{
		ImmutableArray<WorkspaceDocument> workspaces = W.Docs(1, 2);
		WorkspaceStoreSnapshot ok = new(workspaces, 4, WorkspaceStoreStatus.Ok, null, false);

		Assert.AreSame(workspaces[1], ok.Find(H.G(2)));
		Assert.IsNull(ok.Find(H.G(3)));
		Assert.IsNull(ok.Find(Guid.Empty));
		Assert.IsTrue(ok.CanWrite);
		Assert.IsTrue((ok with { Status = WorkspaceStoreStatus.Missing }).CanWrite);
		Assert.IsFalse((ok with { Status = WorkspaceStoreStatus.Unreadable }).CanWrite);
		Assert.IsFalse((ok with { Status = WorkspaceStoreStatus.NewerVersion }).CanWrite);
	}
}
