// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.Workspace.Storage;

namespace FilenQ.Workspace.Tests;

/// <summary>
/// What protects what a person saved: a file that cannot be read or is newer is never overwritten, a crash leaves a whole file, two windows do not lose each other's workspaces, a backup can be
/// put back, and a lock that is held makes a change wait and then fail without writing.
/// </summary>
[TestClass]
public sealed class WorkspaceStoreFileSafetyTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	private static async Task<byte[]> WriteFileAsync(TempFolder folder, string text, CancellationToken token, string? name = null)
	{
		Directory.CreateDirectory(folder.Path);
		byte[] bytes = Encoding.UTF8.GetBytes(text);
		await File.WriteAllBytesAsync(folder.File(name ?? WorkspaceStore.DefaultFileName), bytes, token);
		return bytes;
	}

	private static readonly string[] Unreadable =
	[
		string.Empty,
		"not json",
		"[]",
		"{\"schemaVersion\":1}",
		"{\"schemaVersion\":1,\"revision\":1,\"workspaces\":[{\"id\":\"11111111-1111-1111-1111-111111111111\"}]}",
		"{\"schemaVersion\":1,\"revision\":1,\"workspaces\":[],\"extra\":true}",
	];

	[TestMethod]
	public async Task A_file_that_cannot_be_read_is_reported_and_no_change_goes_through_and_the_file_stays_byte_for_byte()
	{
		foreach (string content in Unreadable)
		{
			using TempFolder folder = new();
			byte[] bytes = await WriteFileAsync(folder, content, Token);
			using WorkspaceStore store = new(folder.File());
			int announced = 0;
			store.Changed += (_, _) => announced++;

			WorkspaceStoreSnapshot snapshot = await store.LoadAsync(Token);
			Assert.AreEqual(WorkspaceStoreStatus.Unreadable, snapshot.Status, content);
			Assert.IsFalse(snapshot.CanWrite, content);
			Assert.IsEmpty(snapshot.Workspaces, content);
			Assert.IsFalse(string.IsNullOrWhiteSpace(snapshot.Problem), content);

			WorkspaceStoreUnavailableException save = await Assert.ThrowsExactlyAsync<WorkspaceStoreUnavailableException>(async () => await store.SaveAsync(W.Doc(1), Token));
			WorkspaceStoreUnavailableException remove = await Assert.ThrowsExactlyAsync<WorkspaceStoreUnavailableException>(async () => await store.RemoveAsync(H.G(1), Token));

			Assert.AreEqual(WorkspaceStoreStatus.Unreadable, save.Status, content);
			Assert.AreEqual(snapshot.Problem, save.Problem, content);
			StringAssert.Contains(save.Message, "it is unreadable: " + snapshot.Problem);
			Assert.AreEqual(WorkspaceStoreStatus.Unreadable, remove.Status, content);
			CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(folder.File(), Token), "The file is as it was: " + content);
			CollectionAssert.AreEqual(new[] { "workspaces.json", "workspaces.json.lock" }, folder.Names(), "No temporary file and no backup: " + content);
			Assert.AreEqual(0, announced, content);
		}
	}

	[TestMethod]
	public async Task A_file_of_a_newer_version_is_neither_read_nor_changed()
	{
		using TempFolder folder = new();
		byte[] bytes = await WriteFileAsync(folder, "{\"schemaVersion\":2,\"revision\":9,\"workspaces\":[{\"fields\":\"that only the newer version knows\"}]}", Token);
		using WorkspaceStore store = new(folder.File());

		WorkspaceStoreSnapshot snapshot = await store.LoadAsync(Token);

		Assert.AreEqual(WorkspaceStoreStatus.NewerVersion, snapshot.Status);
		Assert.IsFalse(snapshot.CanWrite);
		Assert.IsEmpty(snapshot.Workspaces);

		WorkspaceStoreUnavailableException failure = await Assert.ThrowsExactlyAsync<WorkspaceStoreUnavailableException>(async () => await store.SaveAsync(W.Doc(1), Token));
		Assert.AreEqual(WorkspaceStoreStatus.NewerVersion, failure.Status);
		StringAssert.Contains(failure.Message, "newer version");
		await Assert.ThrowsExactlyAsync<WorkspaceStoreUnavailableException>(async () => await store.RemoveAsync(H.G(1), Token));
		CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(folder.File(), Token));
	}

	[TestMethod]
	public async Task A_file_that_was_cut_off_is_unreadable_and_not_empty_so_that_it_is_not_written_over()
	{
		using TempFolder folder = new();
		using (WorkspaceStore writer = new(folder.File()))
			await writer.SaveAsync(W.Doc(1), Token);

		byte[] whole = await File.ReadAllBytesAsync(folder.File(), Token);
		byte[] cut = whole[..(whole.Length / 2)];
		await File.WriteAllBytesAsync(folder.File(), cut, Token);

		using WorkspaceStore store = new(folder.File());

		Assert.AreEqual(WorkspaceStoreStatus.Unreadable, (await store.LoadAsync(Token)).Status);
		await Assert.ThrowsExactlyAsync<WorkspaceStoreUnavailableException>(async () => await store.SaveAsync(W.Doc(2), Token));
		CollectionAssert.AreEqual(cut, await File.ReadAllBytesAsync(folder.File(), Token));
	}

	[TestMethod]
	public async Task A_file_larger_than_the_limit_is_unreadable_and_is_not_read()
	{
		using TempFolder folder = new();
		await WriteFileAsync(folder, new string(' ', 5000), Token);
		using WorkspaceStore store = new(folder.File()) { MaxFileBytes = 4096 };

		WorkspaceStoreSnapshot snapshot = await store.LoadAsync(Token);

		Assert.AreEqual(WorkspaceStoreStatus.Unreadable, snapshot.Status);
		StringAssert.Contains(snapshot.Problem, "larger than the limit");
	}

	[TestMethod]
	public async Task Starting_fresh_moves_an_unreadable_file_aside_whole_and_the_store_can_be_written_again()
	{
		using TempFolder folder = new();
		byte[] bytes = await WriteFileAsync(folder, "{ broken", Token);
		using WorkspaceStore store = new(folder.File(), new FixedTime());

		WorkspaceStoreSnapshot fresh = await store.StartFreshAsync(Token);

		Assert.AreEqual(WorkspaceStoreStatus.Missing, fresh.Status);
		Assert.IsTrue(fresh.CanWrite);
		Assert.IsEmpty(fresh.Workspaces);
		Assert.AreEqual(0, fresh.Revision);
		Assert.IsFalse(File.Exists(folder.File()));
		CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(folder.File() + ".unreadable-20261128T100000000", Token), "The file was renamed, not copied or cut.");

		WorkspaceStoreSnapshot saved = await store.SaveAsync(W.Doc(1), Token);
		Assert.AreEqual(WorkspaceStoreStatus.Ok, saved.Status);
		Assert.AreEqual(1, saved.Revision);
	}

	[TestMethod]
	public async Task Starting_fresh_moves_a_newer_file_aside_under_a_name_that_says_so()
	{
		using TempFolder folder = new();
		byte[] bytes = await WriteFileAsync(folder, "{\"schemaVersion\":5,\"anything\":1}", Token);
		using WorkspaceStore store = new(folder.File(), new FixedTime());

		await store.StartFreshAsync(Token);

		CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(folder.File() + ".newer-20261128T100000000", Token));
		Assert.IsFalse(File.Exists(folder.File()));
	}

	[TestMethod]
	public async Task Two_files_moved_aside_at_the_same_moment_do_not_overwrite_each_other()
	{
		using TempFolder folder = new();
		using WorkspaceStore store = new(folder.File(), new FixedTime());

		byte[] first = await WriteFileAsync(folder, "first", Token);
		await store.StartFreshAsync(Token);
		byte[] second = await WriteFileAsync(folder, "second", Token);
		await store.StartFreshAsync(Token);
		byte[] third = await WriteFileAsync(folder, "third", Token);
		await store.StartFreshAsync(Token);

		CollectionAssert.AreEqual(first, await File.ReadAllBytesAsync(folder.File() + ".unreadable-20261128T100000000", Token));
		CollectionAssert.AreEqual(second, await File.ReadAllBytesAsync(folder.File() + ".unreadable-20261128T100000000-1", Token));
		CollectionAssert.AreEqual(third, await File.ReadAllBytesAsync(folder.File() + ".unreadable-20261128T100000000-2", Token));
	}

	[TestMethod]
	public async Task Starting_fresh_refuses_a_file_that_can_be_read_and_one_that_is_not_there_and_moves_nothing()
	{
		using TempFolder folder = new();
		using WorkspaceStore store = new(folder.File());

		await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await store.StartFreshAsync(Token));

		await store.SaveAsync(W.Doc(1), Token);
		byte[] before = await File.ReadAllBytesAsync(folder.File(), Token);

		InvalidOperationException failure = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await store.StartFreshAsync(Token));

		StringAssert.Contains(failure.Message, "only an unreadable or newer file");
		CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(folder.File(), Token));
		Assert.DoesNotContain(".unreadable", string.Join(' ', folder.Names()));
	}

	[TestMethod]
	public async Task The_version_before_the_last_write_is_kept_as_a_backup_and_the_first_write_has_none()
	{
		using TempFolder folder = new();
		using WorkspaceStore store = new(folder.File());

		WorkspaceStoreSnapshot first = await store.SaveAsync(W.Doc(1), Token);
		Assert.IsFalse(first.BackupAvailable);
		Assert.IsFalse(File.Exists(folder.File() + ".bak"));

		byte[] afterFirst = await File.ReadAllBytesAsync(folder.File(), Token);
		WorkspaceStoreSnapshot second = await store.SaveAsync(W.Doc(2), Token);

		Assert.IsTrue(second.BackupAvailable);
		Assert.IsTrue((await store.LoadAsync(Token)).BackupAvailable);
		CollectionAssert.AreEqual(afterFirst, await File.ReadAllBytesAsync(folder.File() + ".bak", Token));

		byte[] afterSecond = await File.ReadAllBytesAsync(folder.File(), Token);
		await store.SaveAsync(W.Doc(3), Token);
		CollectionAssert.AreEqual(afterSecond, await File.ReadAllBytesAsync(folder.File() + ".bak", Token), "The backup is always the version before the last write.");
	}

	[TestMethod]
	public async Task Restoring_puts_the_backup_in_place_moves_the_current_file_aside_and_raises_the_revision()
	{
		using TempFolder folder = new();
		using WorkspaceStore store = new(folder.File(), new FixedTime());
		List<WorkspaceStoreSnapshot> seen = [];
		store.Changed += (_, e) => seen.Add(e.Snapshot);

		await store.SaveAsync(W.Doc(1), Token);
		await store.SaveAsync(W.Doc(2), Token);
		byte[] current = await File.ReadAllBytesAsync(folder.File(), Token);
		seen.Clear();

		WorkspaceStoreSnapshot restored = await store.RestoreBackupAsync(Token);

		Assert.AreEqual(WorkspaceStoreStatus.Ok, restored.Status);
		Assert.AreEqual(3, restored.Revision, "The revision goes up although the content goes back.");
		CollectionAssert.AreEqual(new[] { H.G(1) }, restored.Workspaces.Select(w => w.Id).ToArray());
		CollectionAssert.AreEqual(current, await File.ReadAllBytesAsync(folder.File() + ".replaced-20261128T100000000", Token), "The file that was replaced is kept.");
		Assert.HasCount(1, seen);
		Assert.AreSame(restored, seen[0]);

		WorkspaceStoreSnapshot loaded = await store.LoadAsync(Token);
		CollectionAssert.AreEqual(new[] { H.G(1) }, loaded.Workspaces.Select(w => w.Id).ToArray());
		Assert.AreEqual(3, loaded.Revision);
		Assert.IsTrue(loaded.BackupAvailable);
	}

	[TestMethod]
	public async Task Restoring_brings_back_what_an_unreadable_file_held_before_it_was_broken()
	{
		using TempFolder folder = new();
		using WorkspaceStore store = new(folder.File(), new FixedTime());
		await store.SaveAsync(W.Doc(1, "Kept"), Token);
		await store.SaveAsync(W.Doc(1, "Kept"), Token);
		await File.WriteAllTextAsync(folder.File(), "{ the file was damaged", Token);

		Assert.AreEqual(WorkspaceStoreStatus.Unreadable, (await store.LoadAsync(Token)).Status);

		WorkspaceStoreSnapshot restored = await store.RestoreBackupAsync(Token);

		Assert.AreEqual(WorkspaceStoreStatus.Ok, restored.Status);
		Assert.AreEqual("Kept", restored.Workspaces[0].Name);
		Assert.AreEqual(2, restored.Revision, "The revision of the backup and one more: the damaged file has no revision that can be read.");
		Assert.AreEqual("{ the file was damaged", await File.ReadAllTextAsync(folder.File() + ".replaced-20261128T100000000", Token));
	}

	[TestMethod]
	public async Task Restoring_without_a_backup_or_with_a_backup_that_cannot_be_used_changes_nothing()
	{
		using TempFolder folder = new();
		using WorkspaceStore store = new(folder.File());
		await store.SaveAsync(W.Doc(1), Token);

		await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await store.RestoreBackupAsync(Token));

		await store.SaveAsync(W.Doc(2), Token);
		await File.WriteAllTextAsync(folder.File() + ".bak", "not json", Token);
		byte[] current = await File.ReadAllBytesAsync(folder.File(), Token);

		WorkspaceStoreUnavailableException failure = await Assert.ThrowsExactlyAsync<WorkspaceStoreUnavailableException>(async () => await store.RestoreBackupAsync(Token));

		Assert.AreEqual(WorkspaceStoreStatus.Unreadable, failure.Status);
		CollectionAssert.AreEqual(current, await File.ReadAllBytesAsync(folder.File(), Token), "The file stays when the backup is not usable.");
		Assert.DoesNotContain(".replaced", string.Join(' ', folder.Names()));

		await File.WriteAllTextAsync(folder.File() + ".bak", "{\"schemaVersion\":2}", Token);
		WorkspaceStoreUnavailableException newer = await Assert.ThrowsExactlyAsync<WorkspaceStoreUnavailableException>(async () => await store.RestoreBackupAsync(Token));
		Assert.AreEqual(WorkspaceStoreStatus.NewerVersion, newer.Status);

		File.Delete(folder.File() + ".bak");
		await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await store.RestoreBackupAsync(Token));
	}

	[TestMethod]
	public async Task A_temporary_file_left_by_a_crash_is_never_read_and_is_replaced_by_the_next_write()
	{
		using TempFolder folder = new();
		using WorkspaceStore store = new(folder.File());
		await store.SaveAsync(W.Doc(1), Token);
		await File.WriteAllTextAsync(folder.File() + ".tmp", "half a fi", Token);

		WorkspaceStoreSnapshot loaded = await store.LoadAsync(Token);
		Assert.AreEqual(WorkspaceStoreStatus.Ok, loaded.Status);
		Assert.HasCount(1, loaded.Workspaces);

		await store.SaveAsync(W.Doc(2), Token);

		Assert.HasCount(2, (await store.LoadAsync(Token)).Workspaces);
		Assert.IsFalse(File.Exists(folder.File() + ".tmp"), "The temporary file was moved into place.");
	}

	[TestMethod]
	public async Task A_lock_file_left_behind_by_an_earlier_process_blocks_nobody()
	{
		using TempFolder folder = new();
		Directory.CreateDirectory(folder.Path);
		await File.WriteAllTextAsync(folder.File() + ".lock", "left over", Token);
		using WorkspaceStore store = new(folder.File());

		Assert.AreEqual(WorkspaceStoreStatus.Ok, (await store.SaveAsync(W.Doc(1), Token)).Status);
	}

	[TestMethod]
	public async Task A_write_that_fails_leaves_the_file_as_it_was_and_the_store_works_again_afterwards()
	{
		using TempFolder folder = new();
		using WorkspaceStore store = new(folder.File());
		await store.SaveAsync(W.Doc(1), Token);
		byte[] before = await File.ReadAllBytesAsync(folder.File(), Token);

		// A folder where the temporary file has to be makes writing it impossible.
		Directory.CreateDirectory(folder.File() + ".tmp");

		Exception failure = await Assert.ThrowsAsync<Exception>(async () => await store.SaveAsync(W.Doc(2), Token));
		Assert.IsTrue(failure is IOException or UnauthorizedAccessException, failure.GetType().Name);
		CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(folder.File(), Token), "The file is as it was.");
		Assert.IsFalse(File.Exists(folder.File() + ".bak"), "No backup was made of a write that did not happen.");

		Directory.Delete(folder.File() + ".tmp");

		WorkspaceStoreSnapshot after = await store.SaveAsync(W.Doc(2), Token);
		Assert.HasCount(2, after.Workspaces);
		Assert.AreEqual(2, after.Revision, "The failed write did not use up a revision.");
	}

	[TestMethod]
	public async Task A_change_waits_for_a_lock_that_is_held_then_fails_as_busy_without_writing_and_works_when_it_is_released()
	{
		using TempFolder folder = new();
		Directory.CreateDirectory(folder.Path);
		using WorkspaceStore store = new(folder.File()) { LockTimeout = TimeSpan.FromMilliseconds(250) };

		await using (FileStream foreign = new(folder.File() + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
		{
			long started = System.Diagnostics.Stopwatch.GetTimestamp();

			await Assert.ThrowsExactlyAsync<WorkspaceStoreBusyException>(async () => await store.SaveAsync(W.Doc(1), Token));

			Assert.IsGreaterThanOrEqualTo(200, (int)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, "The change waited for the lock before it gave up.");
			Assert.IsFalse(File.Exists(folder.File()));

			await Assert.ThrowsExactlyAsync<WorkspaceStoreBusyException>(async () => await store.RemoveAsync(H.G(1), Token));
			await Assert.ThrowsExactlyAsync<WorkspaceStoreBusyException>(async () => await store.StartFreshAsync(Token));
			await Assert.ThrowsExactlyAsync<WorkspaceStoreBusyException>(async () => await store.RestoreBackupAsync(Token));

			Assert.AreEqual(WorkspaceStoreStatus.Missing, (await store.LoadAsync(Token)).Status, "Reading takes no lock.");
		}

		Assert.AreEqual(WorkspaceStoreStatus.Ok, (await store.SaveAsync(W.Doc(1), Token)).Status);
	}

	[TestMethod]
	public async Task Waiting_for_a_lock_can_be_canceled()
	{
		using TempFolder folder = new();
		Directory.CreateDirectory(folder.Path);
		using WorkspaceStore store = new(folder.File()) { LockTimeout = TimeSpan.FromSeconds(30) };
		using CancellationTokenSource cancel = new(TimeSpan.FromMilliseconds(150));

		await using FileStream foreign = new(folder.File() + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
		long started = System.Diagnostics.Stopwatch.GetTimestamp();

		await Assert.ThrowsAsync<OperationCanceledException>(async () => await store.SaveAsync(W.Doc(1), cancel.Token));

		Assert.IsLessThan(10_000, (int)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, "The wait ended with the cancellation, not with the timeout.");
	}

	[TestMethod]
	public async Task A_token_that_is_already_canceled_stops_every_change_before_it_changes_anything()
	{
		using TempFolder folder = new();
		using WorkspaceStore store = new(folder.File());
		await store.SaveAsync(W.Doc(1), Token);
		await store.SaveAsync(W.Doc(2), Token);
		byte[] before = await File.ReadAllBytesAsync(folder.File(), Token);
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(async () => await store.SaveAsync(W.Doc(3), canceled.Token));
		await Assert.ThrowsAsync<OperationCanceledException>(async () => await store.RemoveAsync(H.G(1), canceled.Token));
		await Assert.ThrowsAsync<OperationCanceledException>(async () => await store.StartFreshAsync(canceled.Token));
		await Assert.ThrowsAsync<OperationCanceledException>(async () => await store.RestoreBackupAsync(canceled.Token));

		CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(folder.File(), Token));
		Assert.HasCount(2, (await store.LoadAsync(Token)).Workspaces);
	}

	[TestMethod]
	public async Task Saves_at_the_same_time_through_one_store_are_all_kept()
	{
		using TempFolder folder = new();
		using WorkspaceStore store = new(folder.File());

		await Task.WhenAll(Enumerable.Range(1, 20).Select(number => store.SaveAsync(W.Doc(number), Token).AsTask()));

		WorkspaceStoreSnapshot loaded = await store.LoadAsync(Token);
		Assert.HasCount(20, loaded.Workspaces);
		Assert.AreEqual(20, loaded.Revision);
		CollectionAssert.AreEquivalent(Enumerable.Range(1, 20).Select(H.G).ToArray(), loaded.Workspaces.Select(w => w.Id).ToArray());
	}

	[TestMethod]
	public async Task Saves_at_the_same_time_through_several_stores_on_one_file_the_way_two_windows_would_are_all_kept()
	{
		using TempFolder folder = new();
		WorkspaceStore[] stores = [new(folder.File()), new(folder.File()), new(folder.File())];

		try
		{
			await Task.WhenAll(Enumerable.Range(1, 24).Select(number => stores[number % stores.Length].SaveAsync(W.Doc(number), Token).AsTask()));

			WorkspaceStoreSnapshot loaded = await stores[0].LoadAsync(Token);
			Assert.HasCount(24, loaded.Workspaces, "Each change reads the file again under the lock, so none is lost.");
			Assert.AreEqual(24, loaded.Revision);
			Assert.AreEqual(WorkspaceStoreStatus.Ok, loaded.Status);
		}
		finally
		{
			foreach (WorkspaceStore store in stores)
				store.Dispose();
		}
	}

	[TestMethod]
	public async Task A_window_that_changes_a_workspace_does_not_undo_what_another_window_changed_in_another_workspace()
	{
		using TempFolder folder = new();
		using WorkspaceStore first = new(folder.File());
		using WorkspaceStore second = new(folder.File());

		await first.SaveAsync(W.Doc(1, "One"), Token);
		await first.SaveAsync(W.Doc(2, "Two"), Token);
		await second.LoadAsync(Token);

		await first.SaveAsync(W.Doc(1, "One, changed by the first window"), Token);
		WorkspaceStoreSnapshot result = await second.SaveAsync(W.Doc(2, "Two, changed by the second window"), Token);

		Assert.AreEqual("One, changed by the first window", result.Find(H.G(1))!.Name);
		Assert.AreEqual("Two, changed by the second window", result.Find(H.G(2))!.Name);
	}

	[TestMethod]
	public async Task A_reader_never_sees_a_half_written_file_while_another_store_keeps_writing()
	{
		using TempFolder folder = new();
		using WorkspaceStore reader = new(folder.File());
		using WorkspaceStore writer = new(folder.File());
		await writer.SaveAsync(W.Doc(1, new string('a', 40)), Token);
		using CancellationTokenSource stop = new();
		List<WorkspaceStoreStatus> statuses = [];

		Task reading = Task.Run(
			async () =>
			{
				while (!stop.IsCancellationRequested)
					statuses.Add((await reader.LoadAsync(Token)).Status);
			},
			Token);

		for (int round = 0; round < 60; round++)
			await writer.SaveAsync(W.Doc(1 + (round % 5), new string((char)('a' + (round % 26)), 40)), Token);

		await stop.CancelAsync();
		await reading;

		Assert.IsGreaterThan(0, statuses.Count);
		Assert.IsTrue(statuses.All(status => status == WorkspaceStoreStatus.Ok), string.Join(", ", statuses.GroupBy(s => s).Select(g => $"{g.Key} x{g.Count()}")));
	}

	[TestMethod]
	public async Task A_file_that_is_held_for_a_moment_is_tried_again_up_to_five_times_and_the_last_failure_is_the_error()
	{
		int calls = 0;

		await WorkspaceStore.RetryAsync(
			() =>
			{
				if (++calls < 5)
					throw new IOException("held");
			},
			Token);

		Assert.AreEqual(5, calls, "Four failures and then a success need five calls.");

		calls = 0;

		IOException failure = await Assert.ThrowsExactlyAsync<IOException>(async () => await WorkspaceStore.RetryAsync(() =>
		{
			calls++;
			throw new IOException("held for good");
		}, Token));

		Assert.AreEqual(5, calls, "The fifth failure is not tried again.");
		Assert.AreEqual("held for good", failure.Message);
	}

	[TestMethod]
	public async Task An_error_that_is_not_an_io_error_is_not_tried_again()
	{
		int calls = 0;

		await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await WorkspaceStore.RetryAsync(() =>
		{
			calls++;
			throw new InvalidOperationException();
		}, Token));

		Assert.AreEqual(1, calls);
	}

	[TestMethod]
	public async Task Access_denied_is_tried_again_on_Windows_where_a_scanner_can_hold_a_file_and_is_a_permission_on_Unix_where_it_is_not()
	{
		int calls = 0;

		await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(async () => await WorkspaceStore.RetryAsync(() =>
		{
			calls++;
			throw new UnauthorizedAccessException();
		}, Token));

		Assert.AreEqual(OperatingSystem.IsWindows() ? 5 : 1, calls);
	}

	[TestMethod]
	public async Task A_cancel_ends_the_wait_between_two_tries()
	{
		using CancellationTokenSource cancel = new();
		int calls = 0;

		await Assert.ThrowsAsync<OperationCanceledException>(async () => await WorkspaceStore.RetryAsync(() =>
		{
			calls++;
			cancel.Cancel();
			throw new IOException("held");
		}, cancel.Token));

		Assert.AreEqual(1, calls, "The wait after the first failure was cancelled, so there was no second try.");
	}

	[TestMethod]
	public async Task On_Unix_the_file_the_backup_and_the_lock_are_private_to_the_user()
	{
		if (OperatingSystem.IsWindows())
			return;

		using TempFolder folder = new();
		using WorkspaceStore store = new(folder.File());
		await store.SaveAsync(W.Doc(1), Token);
		await store.SaveAsync(W.Doc(2), Token);

		UnixFileMode expected = UnixFileMode.UserRead | UnixFileMode.UserWrite;

		Assert.AreEqual(expected, File.GetUnixFileMode(folder.File()));
		Assert.AreEqual(expected, File.GetUnixFileMode(folder.File() + ".bak"));
		Assert.AreEqual(expected, File.GetUnixFileMode(folder.File() + ".lock"));
	}
}
