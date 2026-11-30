// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using FilenQ.RemoteFiles;
using FilenQ.TestSupport;
using static FilenQ.Sftp.Tests.SftpTestHelpers;

namespace FilenQ.Sftp.Tests;

/// <summary>
/// What an edit leaves in its folder so that a crash does not lose it: the journal and the lock, how they follow the edit, how the folders that a crash leaves are told apart
/// (changes that were not sent, a copy that has none, a folder that is not to be trusted, one that is in use) and how one is taken up again. Folders made by hand stand for
/// what a crash leaves where the test is about how a folder is read; sessions on a real server, ended without cleaning up, stand for it where the test is about the way back.
/// </summary>
[TestClass]
public sealed class RemoteEditRecoveryTests
{
	private const string WorkerVariable = "FILENQ_TEST_EDIT_LOCK_WORKER";
	private const string TestName = nameof(A_folder_that_another_process_holds_is_in_use_until_that_process_ends);
	private const string Remove = "<remove>";

	private static readonly DateTime FixedTime = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	// ---- The journal and the lock follow the edit ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Opening_writes_a_journal_that_says_what_the_copy_was_taken_from_and_holds_the_lock()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-recovery");
		string remote = Seed(server, "notes.txt", "hello\n");

		await using SftpSession sftp = await server.ConnectAsync(Token);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work, "sftp://tester@example.test:2222"), cancellationToken: Token);
		string folder = Path.GetDirectoryName(edit.LocalPath)!;

		EditJournal journal = await ReadJournalAsync(folder);

		Assert.AreEqual(remote, journal.RemotePath);
		Assert.AreEqual("notes.txt", journal.LocalName);
		Assert.AreEqual("sftp://tester@example.test:2222", journal.Context);
		Assert.AreEqual(6, journal.Remote.Size);
		Assert.AreEqual(Unix(File.GetLastWriteTimeUtc(server.Path("notes.txt"))), journal.Remote.Modified.ToUnixTimeSeconds());
		CollectionAssert.AreEqual(SHA256.HashData("hello\n"u8), journal.ContentSha256);
		Assert.AreEqual(6, journal.LocalLength);
		Assert.AreEqual(File.GetLastWriteTimeUtc(edit.LocalPath), journal.LocalModifiedUtc);
		Assert.IsLessThan(TimeSpan.FromMinutes(1), (DateTimeOffset.UtcNow - journal.OpenedUtc).Duration());

		using EditFolderLock? other = EditFolderLock.TryTake(folder);
		Assert.IsNull(other, "the session holds the lock for as long as it is open");
		CollectionAssert.AreEqual(new[] { ".filenq-edit.json", ".filenq-edit.lock", "notes.txt" }, LocalNames(folder), "and the folder has nothing of the journal's writing left");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_edit_without_a_context_has_an_empty_one()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-recovery");
		string remote = Seed(server, "notes.txt", "x");

		await using SftpSession sftp = await server.ConnectAsync(Token);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: Token);

		Assert.AreEqual(string.Empty, (await ReadJournalAsync(Path.GetDirectoryName(edit.LocalPath)!)).Context);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_save_puts_the_version_that_was_saved_into_the_journal()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-recovery");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(Token);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: Token);
		string folder = Path.GetDirectoryName(edit.LocalPath)!;
		EditJournal before = await ReadJournalAsync(folder);

		Edit(edit, "changed!");
		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(Token));

		EditJournal after = await ReadJournalAsync(folder);

		CollectionAssert.AreEqual(SHA256.HashData("changed!"u8), after.ContentSha256);
		Assert.AreEqual(8, after.Remote.Size);
		Assert.AreEqual(Unix(File.GetLastWriteTimeUtc(server.Path("doc.txt"))), after.Remote.Modified.ToUnixTimeSeconds());
		Assert.AreEqual(8, after.LocalLength);
		Assert.AreEqual(File.GetLastWriteTimeUtc(edit.LocalPath), after.LocalModifiedUtc);
		Assert.AreEqual(before.OpenedUtc, after.OpenedUtc, "it is the same edit");
		Assert.AreEqual(before.RemotePath, after.RemotePath);
		Assert.AreEqual(before.Context, after.Context);
		CollectionAssert.AreEqual(new[] { ".filenq-edit.json", ".filenq-edit.lock", "doc.txt" }, LocalNames(folder));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_save_that_found_nothing_to_send_changes_nothing_in_the_journal()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-recovery");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(Token);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: Token);
		string journalFile = Path.Combine(Path.GetDirectoryName(edit.LocalPath)!, ".filenq-edit.json");
		byte[] before = await File.ReadAllBytesAsync(journalFile, Token);

		Assert.AreEqual(RemoteEditSaveOutcome.NothingToSave, await edit.SaveAsync(Token));

		CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(journalFile, Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Taking_the_servers_version_after_a_conflict_puts_that_version_into_the_journal()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-recovery");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(Token);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: Token);
		string folder = Path.GetDirectoryName(edit.LocalPath)!;

		Edit(edit, "mine");
		ChangeOnServer(server, "doc.txt", "theirs, longer");
		Assert.AreEqual(RemoteEditSaveOutcome.Conflict, await edit.SaveAsync(Token));
		CollectionAssert.AreEqual(SHA256.HashData("original"u8), (await ReadJournalAsync(folder)).ContentSha256, "a conflict decides nothing yet");

		_ = await edit.ResolveConflictAsync(RemoteEditResolution.TakeRemote, Token);

		EditJournal journal = await ReadJournalAsync(folder);

		CollectionAssert.AreEqual(SHA256.HashData("theirs, longer"u8), journal.ContentSha256);
		Assert.AreEqual(14, journal.Remote.Size);
		Assert.AreEqual(Unix(File.GetLastWriteTimeUtc(server.Path("doc.txt"))), journal.Remote.Modified.ToUnixTimeSeconds());
		Assert.AreEqual(File.GetLastWriteTimeUtc(edit.LocalPath), journal.LocalModifiedUtc);
		Assert.AreEqual(14, journal.LocalLength);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Bringing_a_clean_copy_up_to_the_servers_version_puts_that_version_into_the_journal()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-recovery");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(Token);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: Token);

		ChangeOnServer(server, "doc.txt", "changed on the server");
		Assert.IsTrue(await edit.RefreshFromServerAsync(cancellationToken: Token));

		EditJournal journal = await ReadJournalAsync(Path.GetDirectoryName(edit.LocalPath)!);

		CollectionAssert.AreEqual(SHA256.HashData("changed on the server"u8), journal.ContentSha256);
		Assert.AreEqual(21, journal.Remote.Size);
		Assert.AreEqual(21, journal.LocalLength);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Closing_a_clean_session_removes_the_folder_with_its_journal_and_lock()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-recovery");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(Token);
		RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: Token);

		Assert.IsTrue(await edit.CloseAsync(cancellationToken: Token));

		Assert.IsEmpty(LocalNames(work.Path), "a clean edit leaves nothing for a later run to find");
		Assert.IsEmpty(await RemoteEditRecovery.FindAsync(work.Path, Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Disposing_with_unsaved_changes_keeps_the_folder_and_lets_go_of_its_lock()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-recovery");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(Token);
		RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: Token);
		string folder = Path.GetDirectoryName(edit.LocalPath)!;

		Edit(edit, "unsaved");
		await edit.DisposeAsync();

		using (EditFolderLock? taken = EditFolderLock.TryTake(folder))
			Assert.IsNotNull(taken, "nobody holds the folder any more");

		RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));
		Assert.AreEqual(RemoteEditLeftoverKind.Unsent, leftover.Kind);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Disposing_a_session_twice_or_after_closing_it_is_harmless()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-recovery");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(Token);
		RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: Token);

		Assert.IsTrue(await edit.CloseAsync(cancellationToken: Token));
		await edit.DisposeAsync();
		await edit.DisposeAsync();

		Assert.IsEmpty(LocalNames(work.Path));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	[DataRow(".filenq-edit.json")]
	[DataRow(".filenq-edit.lock")]
	[DataRow(".filenq-edit.json.tmp")]
	[DataRow(".FILENQ-EDIT.LOCK")]
	public async Task A_file_on_the_server_called_like_one_of_the_folders_own_files_gets_another_name_and_is_still_saved_under_its_own(string name)
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-recovery");
		string remote = Seed(server, name, "one");

		await using SftpSession sftp = await server.ConnectAsync(Token);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work, "ctx"), cancellationToken: Token);

		Assert.AreEqual("_" + name, Path.GetFileName(edit.LocalPath));
		Assert.AreEqual("one", await File.ReadAllTextAsync(edit.LocalPath, Token));
		Assert.AreEqual("_" + name, (await ReadJournalAsync(Path.GetDirectoryName(edit.LocalPath)!)).LocalName);

		Edit(edit, "two");
		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(Token));

		Assert.AreEqual("two", await File.ReadAllTextAsync(server.Path(name), Token));
		CollectionAssert.AreEqual(new[] { name }, LocalNames(server.Root), "nothing else on the server");

		string folder = Path.GetDirectoryName(edit.LocalPath)!;
		edit.Abandon();

		RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));
		Assert.AreEqual(RemoteEditLeftoverKind.Unchanged, leftover.Kind, "the folder is read as it was written");
		Assert.AreEqual(folder, leftover.Folder);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_edit_whose_journal_cannot_be_written_does_not_start_and_takes_its_folder_with_it()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-recovery");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(Token);

		// Where the journal is written first there is a folder, so that the write cannot be made. It is the last step of an open (the download is over by then),
		// and it is the only thing that fails here: the same on every system and for every user.
		SyncProgress<RemoteTransferProgress> blockJournal = new(report =>
		{
			foreach (string folder in Directory.GetDirectories(work.Path))
				_ = Directory.CreateDirectory(Path.Combine(folder, ".filenq-edit.json.tmp"));
		});

		RemoteEditSession? edit = null;
		Exception? failure = null;

		try
		{
			edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), blockJournal, Token);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			failure = ex;
		}

		if (edit is not null)
		{
			await edit.DisposeAsync();
			Assert.Fail("The edit started although its journal could not be written: a crash would have lost it.");
		}

		Assert.IsNotNull(failure, "the open says that it failed");
		Assert.IsEmpty(LocalNames(work.Path), "nothing is left of an edit that never started");
		Assert.IsEmpty(await RemoteEditRecovery.FindAsync(work.Path, Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_that_a_failed_open_could_not_remove_is_found_unfinished_and_can_be_removed()
	{
		if (OperatingSystem.IsWindows())
			Assert.Inconclusive("The failure is made with the mode of a folder, which Windows does not have.");

		if (Environment.IsPrivilegedProcess)
			Assert.Inconclusive("A privileged user can write into a folder that has no write permission, so the failure could not be made.");

		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-recovery");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(Token);

		// The folder is made read-only as the download starts: the download fails, and so does the removal of the folder by the failed open (it has no right to remove what is in it).
		SyncProgress<RemoteTransferProgress> closeFolder = new(_ =>
		{
			foreach (string folder in Directory.GetDirectories(work.Path))
				File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
		});

		try
		{
			_ = await Assert.ThrowsAsync<UnauthorizedAccessException>(async () => await RemoteEditSession.OpenAsync(sftp, remote, Options(work), closeFolder, Token));
		}
		finally
		{
			foreach (string folder in Directory.GetDirectories(work.Path))
				File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}

		RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));
		Assert.AreEqual(RemoteEditLeftoverKind.Unfinished, leftover.Kind, "no program ever got a copy, and the folder says so");
		Assert.IsTrue(await RemoteEditRecovery.DiscardAsync(leftover, work.Path, cancellationToken: Token));
		Assert.IsEmpty(LocalNames(work.Path));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_journal_that_could_not_be_written_after_a_save_does_not_fail_the_save_and_is_written_again_when_the_session_ends()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-recovery");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(Token);
		RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: Token);
		string folder = Path.GetDirectoryName(edit.LocalPath)!;
		string blocker = Path.Combine(folder, ".filenq-edit.json.tmp");

		// Where the journal is written first there is a folder, so that the write cannot be made.
		_ = Directory.CreateDirectory(blocker);

		Edit(edit, "saved");
		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(Token), "the change is on the server whatever the journal says");
		Assert.AreEqual("saved", await File.ReadAllTextAsync(server.Path("doc.txt"), Token));
		CollectionAssert.AreEqual(SHA256.HashData("original"u8), (await ReadJournalAsync(folder)).ContentSha256, "the journal is a step behind");

		Directory.Delete(blocker);
		Edit(edit, "and then changed again");
		await edit.DisposeAsync();

		EditJournal journal = await ReadJournalAsync(folder);
		CollectionAssert.AreEqual(SHA256.HashData("saved"u8), journal.ContentSha256, "a folder that stays says what is on the server");
		Assert.AreEqual(5, journal.Remote.Size);

		RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));
		Assert.AreEqual(RemoteEditLeftoverKind.Unsent, leftover.Kind, "only the second change is unsent");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_journal_that_is_a_step_behind_is_written_again_with_the_next_change()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-recovery");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(Token);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: Token);
		string folder = Path.GetDirectoryName(edit.LocalPath)!;
		string blocker = Path.Combine(folder, ".filenq-edit.json.tmp");

		_ = Directory.CreateDirectory(blocker);
		Edit(edit, "first");
		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(Token));
		Directory.Delete(blocker);

		Edit(edit, "second");
		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(Token));

		CollectionAssert.AreEqual(SHA256.HashData("second"u8), (await ReadJournalAsync(folder)).ContentSha256);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_journal_that_is_not_behind_any_more_is_not_written_again_when_the_session_ends()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-recovery");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(Token);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: Token);
		string folder = Path.GetDirectoryName(edit.LocalPath)!;
		string blocker = Path.Combine(folder, ".filenq-edit.json.tmp");
		string journalFile = Path.Combine(folder, ".filenq-edit.json");

		_ = Directory.CreateDirectory(blocker);
		Edit(edit, "first");
		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(Token));
		Directory.Delete(blocker);

		Edit(edit, "second");
		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(Token));
		CollectionAssert.AreEqual(SHA256.HashData("second"u8), (await ReadJournalAsync(folder)).ContentSha256, "the journal caught up");

		// Not a journal, only a witness: whatever writes the journal again replaces it.
		await File.WriteAllTextAsync(journalFile, "witness", Token);
		Edit(edit, "third, never saved");

		Assert.IsFalse(await edit.CloseAsync(cancellationToken: Token), "a copy with changes that are not sent stays");
		Assert.AreEqual("witness", await File.ReadAllTextAsync(journalFile, Token), "the journal was not behind, so it was not written again");
	}

	// ---- How a folder is read ----

	[TestMethod]
	public async Task A_folder_with_a_journal_and_an_untouched_copy_is_unchanged()
	{
		using TempDirectory work = new("filenq-recovery");
		string folder = await MakeFolderAsync(work, "doc.txt", "original");

		RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));

		Assert.AreEqual(RemoteEditLeftoverKind.Unchanged, leftover.Kind);
		Assert.AreEqual(folder, leftover.Folder);
		Assert.AreEqual("/srv/doc.txt", leftover.RemotePath);
		Assert.AreEqual("sftp://user@host.example:22", leftover.Context);
		Assert.AreEqual(Path.Combine(folder, "doc.txt"), leftover.LocalPath);
		Assert.AreEqual(8, leftover.Length);
		Assert.AreEqual(new DateTimeOffset(FixedTime), leftover.ModifiedUtc);
		Assert.AreEqual(new DateTimeOffset(FixedTime), leftover.OpenedUtc);
		Assert.IsNull(leftover.Problem);
	}

	[TestMethod]
	public async Task A_copy_that_was_only_touched_is_unchanged_too()
	{
		using TempDirectory work = new("filenq-recovery");
		string folder = await MakeFolderAsync(work, "doc.txt", "original");
		File.SetLastWriteTimeUtc(Path.Combine(folder, "doc.txt"), FixedTime.AddHours(3));

		RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));

		Assert.AreEqual(RemoteEditLeftoverKind.Unchanged, leftover.Kind, "the same content is the same file, whatever its time");
		Assert.AreEqual(new DateTimeOffset(FixedTime.AddHours(3)), leftover.ModifiedUtc);
	}

	[TestMethod]
	[DataRow("changed!", 0, DisplayName = "same size, later time")]
	[DataRow("a longer text than the original", 0, DisplayName = "longer, later time")]
	[DataRow("short", 0, DisplayName = "shorter, later time")]
	[DataRow("changed!", -3600, DisplayName = "same size, earlier time")]
	[DataRow("", 0, DisplayName = "emptied")]
	public async Task A_copy_with_other_content_is_unsent_whatever_its_size_and_time(string content, int secondsFromBaseline)
	{
		using TempDirectory work = new("filenq-recovery");
		string folder = await MakeFolderAsync(work, "doc.txt", "original");
		string copy = Path.Combine(folder, "doc.txt");
		await File.WriteAllTextAsync(copy, content, Token);
		File.SetLastWriteTimeUtc(copy, FixedTime.AddSeconds(secondsFromBaseline is 0 ? 3600 : secondsFromBaseline));

		RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));

		Assert.AreEqual(RemoteEditLeftoverKind.Unsent, leftover.Kind);
		Assert.AreEqual(content.Length, leftover.Length);
		Assert.AreEqual(copy, leftover.LocalPath);
	}

	[TestMethod]
	public async Task A_copy_that_has_the_size_and_the_time_of_the_baseline_is_not_read_again()
	{
		using TempDirectory work = new("filenq-recovery");
		string folder = await MakeFolderAsync(work, "doc.txt", "original");
		string copy = Path.Combine(folder, "doc.txt");

		// The same size and the same time to the tick: what the edit itself takes for the same file (and what a program cannot do by accident).
		await File.WriteAllTextAsync(copy, "ORIGINAL", Token);
		File.SetLastWriteTimeUtc(copy, FixedTime);

		Assert.AreEqual(RemoteEditLeftoverKind.Unchanged, Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token)).Kind);
	}

	[TestMethod]
	public async Task A_file_without_content_is_a_file_like_any_other_for_the_journal()
	{
		using TempDirectory work = new("filenq-recovery");
		string untouched = await MakeFolderAsync(work, "empty.txt", string.Empty);
		string written = await MakeFolderAsync(work, "empty.txt", string.Empty, copyContent: "now it has some content");

		IReadOnlyList<RemoteEditLeftover> found = await RemoteEditRecovery.FindAsync(work.Path, Token);

		Assert.HasCount(2, found);
		Assert.AreEqual(RemoteEditLeftoverKind.Unchanged, found.Single(leftover => leftover.Folder == untouched).Kind, "a journal of a file of no bytes is a journal");
		Assert.AreEqual(RemoteEditLeftoverKind.Unsent, found.Single(leftover => leftover.Folder == written).Kind);
	}

	[TestMethod]
	public async Task A_folder_whose_copy_is_gone_is_found_as_such_and_has_nothing_to_send()
	{
		using TempDirectory work = new("filenq-recovery");
		string folder = await MakeFolderAsync(work, "doc.txt", "original");
		File.Delete(Path.Combine(folder, "doc.txt"));

		RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));

		Assert.AreEqual(RemoteEditLeftoverKind.CopyMissing, leftover.Kind);
		Assert.AreEqual("/srv/doc.txt", leftover.RemotePath);
		Assert.IsNull(leftover.Length);
		Assert.IsTrue(await RemoteEditRecovery.DiscardAsync(leftover, work.Path, cancellationToken: Token));
		Assert.IsFalse(Directory.Exists(folder));
	}

	[TestMethod]
	public async Task A_directory_in_place_of_the_copy_counts_as_a_copy_that_is_gone()
	{
		using TempDirectory work = new("filenq-recovery");
		string folder = await MakeFolderAsync(work, "doc.txt", "original");
		File.Delete(Path.Combine(folder, "doc.txt"));
		_ = Directory.CreateDirectory(Path.Combine(folder, "doc.txt"));

		Assert.AreEqual(RemoteEditLeftoverKind.CopyMissing, Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token)).Kind);
	}

	[TestMethod]
	public async Task A_lock_without_a_journal_is_a_download_that_was_cut_short_and_goes_without_asking()
	{
		using TempDirectory work = new("filenq-recovery");
		string folder = await MakeFolderAsync(work, "doc.txt", "partial", journal: false);

		RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));

		Assert.AreEqual(RemoteEditLeftoverKind.Unfinished, leftover.Kind);
		Assert.IsNull(leftover.RemotePath);
		Assert.IsTrue(await RemoteEditRecovery.DiscardAsync(leftover, work.Path, cancellationToken: Token));
		Assert.IsFalse(Directory.Exists(folder));
	}

	[TestMethod]
	public async Task A_folder_that_is_empty_is_a_crash_between_making_it_and_locking_it()
	{
		using TempDirectory work = new("filenq-recovery");
		string folder = work.Combine("0123456789ab");
		_ = Directory.CreateDirectory(folder);

		RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));

		Assert.AreEqual(RemoteEditLeftoverKind.Unfinished, leftover.Kind);
		Assert.IsTrue(await RemoteEditRecovery.DiscardAsync(leftover, work.Path, cancellationToken: Token));
		Assert.IsFalse(Directory.Exists(folder));
	}

	[TestMethod]
	public async Task A_folder_with_files_and_no_lock_is_not_one_of_ours_and_stays_unless_a_person_says_otherwise()
	{
		using TempDirectory work = new("filenq-recovery");
		string folder = await MakeFolderAsync(work, "doc.txt", "original", lockFile: false);

		RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));

		Assert.AreEqual(RemoteEditLeftoverKind.Unreadable, leftover.Kind);
		Assert.IsFalse(string.IsNullOrWhiteSpace(leftover.Problem));
		Assert.IsNull(leftover.RemotePath, "what is in an unknown folder is not believed");
		Assert.IsFalse(await RemoteEditRecovery.DiscardAsync(leftover, work.Path, cancellationToken: Token));
		Assert.IsTrue(File.Exists(Path.Combine(folder, "doc.txt")));

		Assert.IsTrue(await RemoteEditRecovery.DiscardAsync(leftover, work.Path, discardChanges: true, Token));
		Assert.IsFalse(Directory.Exists(folder));
	}

	[TestMethod]
	[DataRow("version", "2")]
	[DataRow("version", "0")]
	[DataRow("version", Remove)]
	[DataRow("remotePath", "\"relative/path.txt\"")]
	[DataRow("remotePath", "\"/a/./b\"")]
	[DataRow("remotePath", "\"/a//b\"")]
	[DataRow("remotePath", "\"/\"")]
	[DataRow("remotePath", "\"/a/..\"")]
	[DataRow("remotePath", "\"\"")]
	[DataRow("remotePath", "\"/a\\u0000b\"")]
	[DataRow("remotePath", "null")]
	[DataRow("remotePath", Remove)]
	[DataRow("localName", "\"..\"")]
	[DataRow("localName", "\".\"")]
	[DataRow("localName", "\"\"")]
	[DataRow("localName", "\"a/b.txt\"")]
	[DataRow("localName", "\"a\\\\b.txt\"")]
	[DataRow("localName", "\"C:evil.txt\"")]
	[DataRow("localName", "\"con.txt\"")]
	[DataRow("localName", "\".filenq-edit.lock\"")]
	[DataRow("localName", "\".filenq-edit.json\"")]
	[DataRow("localName", "\".FILENQ-EDIT.JSON\"")]
	[DataRow("localName", "null")]
	[DataRow("localName", Remove)]
	[DataRow("context", "\"two\\nlines\"")]
	[DataRow("context", "null")]
	[DataRow("context", Remove)]
	[DataRow("remoteSize", "-1")]
	[DataRow("remoteSize", "\"6\"")]
	[DataRow("remoteSize", Remove)]
	[DataRow("remoteModifiedUnixSeconds", "99999999999999999")]
	[DataRow("remoteModifiedUnixSeconds", "-99999999999999999")]
	[DataRow("remoteModifiedUnixSeconds", Remove)]
	[DataRow("contentSha256", "\"abc\"")]
	[DataRow("contentSha256", "\"zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz\"")]
	[DataRow("contentSha256", "\"0000000000000000000000000000000000000000000000000000000000000000ff\"")]
	[DataRow("contentSha256", "null")]
	[DataRow("contentSha256", Remove)]
	[DataRow("localLength", "-1")]
	[DataRow("localLength", Remove)]
	[DataRow("localModifiedUtc", "\"not a time\"")]
	[DataRow("localModifiedUtc", "null")]
	[DataRow("localModifiedUtc", Remove)]
	[DataRow("openedUtc", "\"yesterday\"")]
	[DataRow("openedUtc", Remove)]
	[DataRow("somethingElse", "1")]
	public async Task A_journal_that_is_not_exactly_what_a_session_writes_makes_the_folder_unreadable_and_nothing_removes_it(string member, string json)
	{
		using TempDirectory work = new("filenq-recovery");
		string folder = await MakeFolderAsync(work, "doc.txt", "original");
		string path = Path.Combine(folder, ".filenq-edit.json");
		JsonObject journal = JsonNode.Parse(await File.ReadAllTextAsync(path, Token))!.AsObject();

		if (json == Remove)
			Assert.IsTrue(journal.Remove(member), "the member exists in what a session writes");
		else
			journal[member] = JsonNode.Parse(json);

		await File.WriteAllTextAsync(path, journal.ToJsonString(), Token);

		await AssertFolderIsNotTrustedAsync(work, folder);
	}

	[TestMethod]
	public async Task A_journal_that_is_not_json_is_not_trusted()
	{
		using TempDirectory work = new("filenq-recovery");
		string folder = await MakeFolderAsync(work, "doc.txt", "original");
		await File.WriteAllTextAsync(Path.Combine(folder, ".filenq-edit.json"), "{ this is not json", Token);

		await AssertFolderIsNotTrustedAsync(work, folder);
	}

	[TestMethod]
	[DataRow(0, DisplayName = "a name in front of the others")]
	[DataRow(1, DisplayName = "a name after the others")]
	[DataRow(2, DisplayName = "the value of the name of the copy")]
	public async Task A_journal_with_a_name_or_a_value_that_is_half_of_a_pair_is_not_trusted_and_nothing_throws(int where)
	{
		using TempDirectory work = new("filenq-recovery");
		string folder = await MakeFolderAsync(work, "doc.txt", "original");
		string path = Path.Combine(folder, ".filenq-edit.json");
		string valid = await File.ReadAllTextAsync(path, Token);
		Assert.AreEqual(1, valid.Split("\"doc.txt\"").Length - 1, "the name of the copy occurs once in the journal");

		string damaged = where switch
		{
			0 => valid.Insert(valid.IndexOf('{', StringComparison.Ordinal) + 1, "\"\\ud800\": 1,"),
			1 => valid.Insert(valid.LastIndexOf('}'), ", \"\\udc00\": 1"),
			_ => valid.Replace("\"doc.txt\"", "\"\\ud83d\"", StringComparison.Ordinal),
		};

		Assert.AreNotEqual(valid, damaged);
		await File.WriteAllTextAsync(path, damaged, Token);

		await AssertFolderIsNotTrustedAsync(work, folder);
	}

	[TestMethod]
	public async Task A_journal_that_is_empty_or_not_an_object_is_not_trusted()
	{
		using TempDirectory work = new("filenq-recovery");
		string first = await MakeFolderAsync(work, "doc.txt", "original");
		string second = await MakeFolderAsync(work, "doc.txt", "original");
		string third = await MakeFolderAsync(work, "doc.txt", "original");
		await File.WriteAllBytesAsync(Path.Combine(first, ".filenq-edit.json"), [], Token);
		await File.WriteAllTextAsync(Path.Combine(second, ".filenq-edit.json"), "null", Token);
		await File.WriteAllTextAsync(Path.Combine(third, ".filenq-edit.json"), "[1, 2]", Token);

		IReadOnlyList<RemoteEditLeftover> found = await RemoteEditRecovery.FindAsync(work.Path, Token);

		Assert.HasCount(3, found);
		Assert.IsTrue(found.All(leftover => leftover.Kind is RemoteEditLeftoverKind.Unreadable && !string.IsNullOrWhiteSpace(leftover.Problem)));
	}

	[TestMethod]
	public async Task A_journal_that_is_too_large_to_be_one_is_not_read()
	{
		using TempDirectory work = new("filenq-recovery");
		string folder = await MakeFolderAsync(work, "doc.txt", "original");
		await File.WriteAllTextAsync(Path.Combine(folder, ".filenq-edit.json"), "{\"version\":1,\"pad\":\"" + new string('x', 70 * 1024) + "\"}", Token);

		await AssertFolderIsNotTrustedAsync(work, folder);
	}

	[TestMethod]
	public async Task A_valid_journal_is_not_read_when_it_is_larger_than_a_journal_can_be()
	{
		using TempDirectory work = new("filenq-recovery");
		string folder = await MakeFolderAsync(work, "doc.txt", "original");
		string path = Path.Combine(folder, ".filenq-edit.json");
		string valid = await File.ReadAllTextAsync(path, Token);
		int limit = 64 * 1024;

		// Spaces after the closing brace are valid JSON: what is wrong is the size, and only the size.
		await File.WriteAllTextAsync(path, valid + new string(' ', limit - Encoding.UTF8.GetByteCount(valid)), Token);

		Assert.AreEqual(limit, new FileInfo(path).Length);
		Assert.AreEqual(RemoteEditLeftoverKind.Unchanged, Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token)).Kind, "exactly 64 KiB is still read");

		await File.WriteAllTextAsync(path, valid + new string(' ', limit - Encoding.UTF8.GetByteCount(valid) + 1), Token);

		Assert.AreEqual(limit + 1, new FileInfo(path).Length);
		await AssertFolderIsNotTrustedAsync(work, folder);
	}

	[TestMethod]
	public async Task A_context_that_is_too_long_is_not_trusted()
	{
		using TempDirectory work = new("filenq-recovery");
		string folder = await MakeFolderAsync(work, "doc.txt", "original", context: new string('c', 2048));

		Assert.AreEqual(RemoteEditLeftoverKind.Unchanged, Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token)).Kind, "2048 is allowed");

		string path = Path.Combine(folder, ".filenq-edit.json");
		JsonObject journal = JsonNode.Parse(await File.ReadAllTextAsync(path, Token))!.AsObject();
		journal["context"] = new string('c', 2049);
		await File.WriteAllTextAsync(path, journal.ToJsonString(), Token);

		await AssertFolderIsNotTrustedAsync(work, folder);
	}

	[TestMethod]
	public async Task A_copy_that_cannot_be_read_is_not_taken_for_unchanged()
	{
		if (OperatingSystem.IsWindows())
			Assert.Inconclusive("The failure is made with the mode of a file, which Windows does not have.");

		using TempDirectory work = new("filenq-recovery");
		string folder = await MakeFolderAsync(work, "doc.txt", "original");
		string copy = Path.Combine(folder, "doc.txt");
		await File.WriteAllTextAsync(copy, "changed!", Token);
		File.SetLastWriteTimeUtc(copy, FixedTime.AddHours(1));
		File.SetUnixFileMode(copy, UnixFileMode.None);

		try
		{
			if (CanRead(copy))
				Assert.Inconclusive("This user can read a file that has no permission, so the failure could not be made.");

			RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));

			Assert.AreEqual(RemoteEditLeftoverKind.Unreadable, leftover.Kind, "what cannot be read is not known to be unchanged");
			Assert.IsTrue(leftover.Problem!.StartsWith("The working copy cannot be read", StringComparison.Ordinal), leftover.Problem);
			Assert.IsFalse(await RemoteEditRecovery.DiscardAsync(leftover, work.Path, cancellationToken: Token));
		}
		finally
		{
			File.SetUnixFileMode(copy, UnixFileMode.UserRead | UnixFileMode.UserWrite);
		}
	}

	[TestMethod]
	public async Task A_folder_that_cannot_be_listed_is_unreadable_and_neither_taken_up_nor_removed()
	{
		if (OperatingSystem.IsWindows())
			Assert.Inconclusive("The failure is made with the mode of a folder, which Windows does not have.");

		using TempDirectory work = new("filenq-recovery");
		string folder = await MakeFolderAsync(work, "doc.txt", "original", copyContent: "changed!");
		File.SetUnixFileMode(folder, UnixFileMode.None);

		try
		{
			if (CanList(folder))
				Assert.Inconclusive("This user can list a folder that has no permission, so the failure could not be made.");

			RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));

			Assert.AreEqual(RemoteEditLeftoverKind.Unreadable, leftover.Kind, "what cannot be looked at is not known to be anything");
			Assert.IsFalse(string.IsNullOrWhiteSpace(leftover.Problem));
			Assert.IsFalse(await RemoteEditRecovery.DiscardAsync(leftover, work.Path, cancellationToken: Token));
			Assert.IsFalse(await RemoteEditRecovery.DiscardAsync(leftover, work.Path, discardChanges: true, Token), "a folder that could not be removed is still there, and the answer says so");
			Assert.IsTrue(Directory.Exists(folder));
		}
		finally
		{
			File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}

		Assert.AreEqual("changed!", await File.ReadAllTextAsync(Path.Combine(folder, "doc.txt"), Token), "nothing of it was touched");
	}

	[TestMethod]
	public async Task Only_folders_that_are_named_like_the_ones_of_sessions_are_looked_at()
	{
		using TempDirectory work = new("filenq-recovery");
		string ours = await MakeFolderAsync(work, "doc.txt", "original");
		string[] others = ["notes", "ABCDEF012345", "0123456789a", "0123456789abc", "0123456789ag", "0123456789 b", ".0123456789a"];

		foreach (string name in others)
		{
			string other = work.Combine(name);
			_ = Directory.CreateDirectory(other);
			File.WriteAllText(Path.Combine(other, "keep.txt"), "mine");
		}

		File.WriteAllText(work.Combine("0123456789ab.txt"), "a file, not a folder");
		File.WriteAllText(work.Combine("fedcba987654"), "a file named like a folder");

		RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));

		Assert.AreEqual(ours, leftover.Folder);

		foreach (string name in others)
			Assert.AreEqual("mine", await File.ReadAllTextAsync(Path.Combine(work.Combine(name), "keep.txt"), Token), $"{name} was not touched");

		Assert.AreEqual("a file named like a folder", await File.ReadAllTextAsync(work.Combine("fedcba987654"), Token));
	}

	[TestMethod]
	public async Task Leftovers_come_in_the_order_of_their_names_and_each_is_judged_by_itself()
	{
		using TempDirectory work = new("filenq-recovery");
		string unchanged = await MakeFolderAsync(work, "a.txt", "one");
		string unsent = await MakeFolderAsync(work, "b.txt", "two", copyContent: "TWO!");
		string gone = await MakeFolderAsync(work, "c.txt", "three");
		File.Delete(Path.Combine(gone, "c.txt"));

		// So many that a file system which lists in the order of a hash or of creation cannot hand them over sorted by chance.
		string[] more = new string[16];

		for (int index = 0; index < more.Length; index++)
			more[index] = await MakeFolderAsync(work, $"m{index}.txt", "same");

		IReadOnlyList<RemoteEditLeftover> found = await RemoteEditRecovery.FindAsync(work.Path, Token);

		CollectionAssert.AreEqual(new[] { unchanged, unsent, gone }.Concat(more).Order(StringComparer.Ordinal).ToArray(), found.Select(leftover => leftover.Folder).ToArray());

		Dictionary<string, RemoteEditLeftoverKind> expected = new()
		{
			[unchanged] = RemoteEditLeftoverKind.Unchanged,
			[unsent] = RemoteEditLeftoverKind.Unsent,
			[gone] = RemoteEditLeftoverKind.CopyMissing,
		};

		foreach (string folder in more)
			expected[folder] = RemoteEditLeftoverKind.Unchanged;

		foreach (RemoteEditLeftover leftover in found)
			Assert.AreEqual(expected[leftover.Folder], leftover.Kind, leftover.Folder);
	}

	[TestMethod]
	public async Task A_work_folder_that_is_not_there_has_no_leftovers_and_a_bad_one_is_refused()
	{
		using TempDirectory work = new("filenq-recovery");

		Assert.IsEmpty(await RemoteEditRecovery.FindAsync(work.Combine("not-made-yet"), Token));
		Assert.IsEmpty(await RemoteEditRecovery.FindAsync(work.Path, Token));

		await Assert.ThrowsAsync<ArgumentException>(() => RemoteEditRecovery.FindAsync(" ", Token));
		await Assert.ThrowsAsync<ArgumentNullException>(() => RemoteEditRecovery.FindAsync(null!, Token));
	}

	[TestMethod]
	public async Task Looking_for_leftovers_can_be_stopped()
	{
		using TempDirectory work = new("filenq-recovery");
		_ = await MakeFolderAsync(work, "doc.txt", "original");
		using CancellationTokenSource stop = new();
		await stop.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(() => RemoteEditRecovery.FindAsync(work.Path, stop.Token));

		// Also where no folder has a journal to be read, which is what would notice it otherwise.
		using TempDirectory unfinished = new("filenq-recovery");
		_ = Directory.CreateDirectory(unfinished.Combine("0123456789ab"));

		await Assert.ThrowsAsync<OperationCanceledException>(() => RemoteEditRecovery.FindAsync(unfinished.Path, stop.Token));
	}

	[TestMethod]
	public async Task A_look_that_is_stopped_halfway_does_not_keep_the_lock_of_the_folder()
	{
		using TempDirectory work = new("filenq-recovery");
		string folder = await MakeFolderAsync(work, "doc.txt", "original");
		using CancellationTokenSource stop = new();
		await stop.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(() => RemoteEditRecovery.ExamineAsync(folder, stop.Token));

		using EditFolderLock? taken = EditFolderLock.TryTake(folder);
		Assert.IsNotNull(taken, "the folder is not held by a look that ended");
	}

	[TestMethod]
	public async Task Looking_at_a_folder_that_is_not_there_says_so()
	{
		using TempDirectory work = new("filenq-recovery");

		_ = await Assert.ThrowsAsync<DirectoryNotFoundException>(() => RemoteEditRecovery.ExamineAsync(work.Combine("0123456789ab"), Token));
	}

	// ---- Links are not followed ----

	[TestMethod]
	public async Task A_copy_that_is_a_link_is_not_followed()
	{
		using TempDirectory work = new("filenq-recovery");
		using TempDirectory elsewhere = new("filenq-recovery-elsewhere");
		string folder = await MakeFolderAsync(work, "doc.txt", "original");
		string target = elsewhere.Combine("secret.txt");
		await File.WriteAllTextAsync(target, "not part of the edit", Token);
		File.Delete(Path.Combine(folder, "doc.txt"));
		RequireLinks(() => File.CreateSymbolicLink(Path.Combine(folder, "doc.txt"), target));

		RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));

		Assert.AreEqual(RemoteEditLeftoverKind.Unreadable, leftover.Kind);
		Assert.AreEqual("The working copy is a link.", leftover.Problem);
		await Assert.ThrowsAsync<RemoteEditException>(() => RemoteEditSession.AttachAsync(Options(work), leftover, Token));

		Assert.IsTrue(await RemoteEditRecovery.DiscardAsync(leftover, work.Path, discardChanges: true, Token));
		Assert.IsFalse(Directory.Exists(folder));
		Assert.AreEqual("not part of the edit", await File.ReadAllTextAsync(target, Token), "what the link led to is not touched");
	}

	[TestMethod]
	public async Task A_folder_that_is_a_link_is_not_followed_and_nothing_is_removed_through_it()
	{
		using TempDirectory work = new("filenq-recovery");
		using TempDirectory elsewhere = new("filenq-recovery-elsewhere");
		string real = await MakeFolderAsync(elsewhere, "doc.txt", "original");
		string link = work.Combine("0123456789ab");
		RequireLinks(() => Directory.CreateSymbolicLink(link, real));

		RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));

		Assert.AreEqual(RemoteEditLeftoverKind.Unreadable, leftover.Kind);
		Assert.AreEqual("The folder is a link.", leftover.Problem);

		Assert.IsTrue(await RemoteEditRecovery.DiscardAsync(leftover, work.Path, discardChanges: true, Token));
		Assert.IsFalse(Directory.Exists(link));
		Assert.IsTrue(File.Exists(Path.Combine(real, "doc.txt")), "the folder behind the link was not emptied");
		Assert.IsTrue(File.Exists(Path.Combine(real, ".filenq-edit.json")));
	}

	// ---- Removing ----

	[TestMethod]
	public async Task Removing_takes_what_has_nothing_to_lose_and_keeps_what_has_until_a_person_says_otherwise()
	{
		using TempDirectory work = new("filenq-recovery");
		string unchanged = await MakeFolderAsync(work, "a.txt", "one");
		string missing = await MakeFolderAsync(work, "b.txt", "two");
		File.Delete(Path.Combine(missing, "b.txt"));
		string unfinished = await MakeFolderAsync(work, "c.txt", "three", journal: false);
		string unsent = await MakeFolderAsync(work, "d.txt", "four", copyContent: "FOUR!");
		string foreign = await MakeFolderAsync(work, "e.txt", "five", lockFile: false);
		string damaged = await MakeFolderAsync(work, "f.txt", "six");
		await File.WriteAllTextAsync(Path.Combine(damaged, ".filenq-edit.json"), "{", Token);

		IReadOnlyList<RemoteEditLeftover> found = await RemoteEditRecovery.FindAsync(work.Path, Token);
		RemoteEditLeftover Of(string folder) => found.Single(leftover => leftover.Folder == folder);

		foreach (string folder in new[] { unchanged, missing, unfinished })
		{
			Assert.IsTrue(await RemoteEditRecovery.DiscardAsync(Of(folder), work.Path, cancellationToken: Token), folder);
			Assert.IsFalse(Directory.Exists(folder), folder);
		}

		foreach (string folder in new[] { unsent, foreign, damaged })
		{
			Assert.IsFalse(await RemoteEditRecovery.DiscardAsync(Of(folder), work.Path, cancellationToken: Token), folder);
			Assert.IsTrue(Directory.Exists(folder), folder);
		}

		foreach (string folder in new[] { unsent, foreign, damaged })
		{
			Assert.IsTrue(await RemoteEditRecovery.DiscardAsync(Of(folder), work.Path, discardChanges: true, Token), folder);
			Assert.IsFalse(Directory.Exists(folder), folder);
		}

		Assert.IsEmpty(LocalNames(work.Path));
	}

	[TestMethod]
	public async Task Removing_looks_at_the_folder_again_so_a_change_since_it_was_found_is_not_lost()
	{
		using TempDirectory work = new("filenq-recovery");
		string folder = await MakeFolderAsync(work, "doc.txt", "original");
		RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));
		Assert.AreEqual(RemoteEditLeftoverKind.Unchanged, leftover.Kind);

		// A program that was started before the application ended saves into the copy.
		string copy = Path.Combine(folder, "doc.txt");
		await File.WriteAllTextAsync(copy, "saved by an editor that is still open", Token);

		Assert.IsFalse(await RemoteEditRecovery.DiscardAsync(leftover, work.Path, cancellationToken: Token), "it has changes now");
		Assert.AreEqual("saved by an editor that is still open", await File.ReadAllTextAsync(copy, Token));
	}

	[TestMethod]
	public async Task Removing_a_folder_that_is_gone_is_a_success()
	{
		using TempDirectory work = new("filenq-recovery");
		string folder = await MakeFolderAsync(work, "doc.txt", "original");
		RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));
		Directory.Delete(folder, recursive: true);

		Assert.IsTrue(await RemoteEditRecovery.DiscardAsync(leftover, work.Path, discardChanges: true, Token));
	}

	[TestMethod]
	public async Task Removing_refuses_a_folder_that_is_not_one_of_the_work_folders_own()
	{
		using TempDirectory work = new("filenq-recovery");
		using TempDirectory other = new("filenq-recovery-other");
		_ = await MakeFolderAsync(work, "doc.txt", "original");
		string foreign = await MakeFolderAsync(other, "doc.txt", "original");
		RemoteEditLeftover fromElsewhere = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(other.Path, Token));

		await Assert.ThrowsAsync<ArgumentException>(() => RemoteEditRecovery.DiscardAsync(fromElsewhere, work.Path, discardChanges: true, Token));
		await Assert.ThrowsAsync<ArgumentNullException>(() => RemoteEditRecovery.DiscardAsync(null!, work.Path, discardChanges: true, Token));
		Assert.IsTrue(Directory.Exists(foreign));
	}

	[TestMethod]
	public void Only_a_folder_made_by_a_session_directly_in_the_work_folder_is_one_of_its_own()
	{
		using TempDirectory work = new("filenq-recovery");
		string good = work.Combine("0123456789ab");

		Assert.AreEqual(good, RemoteEditRecovery.FolderIn(work.Path, good));
		Assert.AreEqual(good, RemoteEditRecovery.FolderIn(work.Path + Path.DirectorySeparatorChar, good + Path.DirectorySeparatorChar), "a trailing separator is not a difference");
		Assert.AreEqual(good, RemoteEditRecovery.FolderIn(work.Path, Path.Combine(work.Path, ".", "0123456789ab")), "nor is a dot");

		Assert.Throws<ArgumentException>(() => RemoteEditRecovery.FolderIn(work.Path, work.Path), "the work folder itself");
		Assert.Throws<ArgumentException>(() => RemoteEditRecovery.FolderIn(work.Path, Path.Combine(good, "0123456789ab")), "one level too deep");
		Assert.Throws<ArgumentException>(() => RemoteEditRecovery.FolderIn(work.Path, Path.Combine(work.Path, "..", "0123456789ab")), "one level up");
		Assert.Throws<ArgumentException>(() => RemoteEditRecovery.FolderIn(work.Path, work.Combine("notes")), "not named like a session's");
		Assert.Throws<ArgumentException>(() => RemoteEditRecovery.FolderIn(work.Path, work.Combine("0123456789AB")), "not in lowercase");
		Assert.Throws<ArgumentException>(() => RemoteEditRecovery.FolderIn(Path.Combine(work.Path, "other"), good), "another work folder");

		// Windows takes letter case for no difference; elsewhere a path that is spelled differently is another path, and the answer is no.
		if (!OperatingSystem.IsWindows())
			Assert.Throws<ArgumentException>(() => RemoteEditRecovery.FolderIn(work.Path.ToUpperInvariant(), good), "the work folder spelled in capitals");
		else
			Assert.AreEqual(good, RemoteEditRecovery.FolderIn(work.Path.ToUpperInvariant(), good), "letter case is no difference on Windows");

		Assert.Throws<ArgumentException>(() => RemoteEditRecovery.FolderIn(work.Path, " "));
		Assert.Throws<ArgumentException>(() => RemoteEditRecovery.FolderIn(" ", good));
	}

	// ---- In use ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_that_an_edit_has_open_is_in_use_and_neither_taken_nor_removed()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-recovery");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(Token);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: Token);
		Edit(edit, "unsaved");

		RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));

		Assert.AreEqual(RemoteEditLeftoverKind.InUse, leftover.Kind);
		Assert.AreEqual(Path.GetDirectoryName(edit.LocalPath), leftover.Folder);
		Assert.IsNull(leftover.RemotePath, "nothing is read from a folder that is in use");

		RemoteEditException taken = await Assert.ThrowsAsync<RemoteEditException>(() => RemoteEditSession.AttachAsync(Options(work), leftover, Token));
		Assert.AreEqual(RemoteEditFailure.FolderInUse, taken.Reason);
		Assert.IsFalse(await RemoteEditRecovery.DiscardAsync(leftover, work.Path, discardChanges: true, Token));

		Assert.AreEqual(RemoteEditState.Modified, await edit.RefreshAsync(Token), "the edit itself is as it was");
		Assert.AreEqual("unsaved", await File.ReadAllTextAsync(edit.LocalPath, Token));
	}

	[TestMethod]
	public async Task A_folder_that_is_held_is_in_use_whatever_is_in_it()
	{
		using TempDirectory work = new("filenq-recovery");
		string folder = await MakeFolderAsync(work, "doc.txt", "original", copyContent: "changed, and longer");

		using (EditFolderLock? held = EditFolderLock.TryTake(folder))
		{
			Assert.IsNotNull(held);
			Assert.AreEqual(RemoteEditLeftoverKind.InUse, Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token)).Kind);
		}

		Assert.AreEqual(RemoteEditLeftoverKind.Unsent, Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token)).Kind, "and when it is let go of, it is looked at");
	}

	[TestMethod]
	public async Task A_lock_is_taken_once_and_let_go_of_by_disposing()
	{
		using TempDirectory work = new("filenq-recovery");
		string folder = await MakeFolderAsync(work, "doc.txt", "original");

		EditFolderLock? first = EditFolderLock.TryTake(folder);
		Assert.IsNotNull(first);
		Assert.IsNull(EditFolderLock.TryTake(folder));

		first.Dispose();
		first.Dispose();

		using EditFolderLock? second = EditFolderLock.TryTake(folder);
		Assert.IsNotNull(second);
	}

	[TestMethod]
	public async Task A_lock_of_a_folder_that_has_none_is_not_made_by_taking_it()
	{
		using TempDirectory work = new("filenq-recovery");
		string folder = await MakeFolderAsync(work, "doc.txt", "original", lockFile: false);

		Assert.Throws<FileNotFoundException>(() => EditFolderLock.TryTake(folder));
		Assert.IsFalse(File.Exists(Path.Combine(folder, ".filenq-edit.lock")), "looking at a folder does not make it one of ours");
		Assert.Throws<DirectoryNotFoundException>(() => EditFolderLock.TryTake(work.Combine("nowhere")));
	}

	[TestMethod]
	public void A_lock_that_cannot_be_opened_for_another_reason_is_not_taken_for_one_that_somebody_holds()
	{
		using TempDirectory work = new("filenq-recovery");

		// A name that no file system accepts: the open fails with an IOException that has nothing to do with another holder of the lock, and the folder is not
		// reported as in use (it is looked at as one that cannot be read).
		string tooLong = work.Combine(new string('a', 5000));

		// Which exception names it depends on the system: a path that is too long on Unix, a folder that is not found on Windows. Both are IOExceptions, and a sharing
		// violation, the one thing that means "somebody holds it", is not reported by throwing.
		_ = Assert.Throws<IOException>(() => EditFolderLock.TryTake(tooLong));
	}

	[TestMethod]
	public void The_lock_of_a_new_folder_is_made_once_and_never_taken_over_from_a_folder_that_has_one()
	{
		using TempDirectory work = new("filenq-recovery");
		string folder = Directory.CreateDirectory(work.Combine("0123456789ab")).FullName;

		EditFolderLock.Create(folder).Dispose();

		_ = Assert.Throws<IOException>(() => EditFolderLock.Create(folder));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_that_another_process_holds_is_in_use_until_that_process_ends()
	{
		if (Environment.GetEnvironmentVariable(WorkerVariable) is { } job)
		{
			await HoldAsync(job);

			return;
		}

		using TempDirectory work = new("filenq-recovery");
		using TempDirectory control = new("filenq-recovery-control");
		string folder = await MakeFolderAsync(work, "doc.txt", "original", copyContent: "changed in another process");
		string ready = control.Combine("ready");
		(string fileName, string[] arguments) = TestProgram();

		await using ManagedProcess other = ManagedProcess.Start(fileName, arguments, environment: new Dictionary<string, string> { [WorkerVariable] = $"{folder}|{ready}" });

		await WaitForFileAsync(ready, other);

		RemoteEditLeftover held = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));
		Assert.AreEqual(RemoteEditLeftoverKind.InUse, held.Kind, "another process holds it");
		Assert.AreEqual(RemoteEditFailure.FolderInUse, (await Assert.ThrowsAsync<RemoteEditException>(() => RemoteEditSession.AttachAsync(Options(work), held, Token))).Reason);
		Assert.IsFalse(await RemoteEditRecovery.DiscardAsync(held, work.Path, discardChanges: true, Token));

		// The process ends the way a crash does: nothing is let go of by it, and the system does it.
		other.Kill();
		await other.WaitForExitAsync(TimeSpan.FromSeconds(30));

		RemoteEditLeftover freed = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));
		Assert.AreEqual(RemoteEditLeftoverKind.Unsent, freed.Kind, "and its changes can be taken up");

		await using RemoteEditSession taken = await RemoteEditSession.AttachAsync(Options(work), freed, Token);
		Assert.AreEqual(RemoteEditState.Modified, taken.State);
	}

	// ---- The way back ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Changes_that_were_not_sent_when_the_edit_ended_in_a_crash_are_found_taken_up_and_sent()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-recovery");
		string remote = Seed(server, "doc.txt", "original");
		string folder;

		await using (SftpSession sftp = await server.ConnectAsync(Token))
		{
			RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work, "sftp://tester@example.test"), cancellationToken: Token);
			folder = Path.GetDirectoryName(edit.LocalPath)!;
			Edit(edit, "changes that a crash must not lose");
			edit.Abandon();
		}

		RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));
		Assert.AreEqual(RemoteEditLeftoverKind.Unsent, leftover.Kind);
		Assert.AreEqual(folder, leftover.Folder);
		Assert.AreEqual(remote, leftover.RemotePath);
		Assert.AreEqual("sftp://tester@example.test", leftover.Context);
		Assert.AreEqual("changes that a crash must not lose".Length, leftover.Length);
		Assert.AreEqual("original", await File.ReadAllTextAsync(server.Path("doc.txt"), Token), "nothing was sent");

		await using RemoteEditSession taken = await RemoteEditSession.AttachAsync(Options(work), leftover, Token);

		Assert.AreEqual(RemoteEditState.Modified, taken.State);
		Assert.AreEqual(remote, taken.RemotePath);
		Assert.AreEqual(Path.Combine(folder, "doc.txt"), taken.LocalPath);

		await using SftpSession later = await server.ConnectAsync(Token);
		await taken.UseSessionAsync(later, Token);

		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await taken.SaveAsync(Token));
		Assert.AreEqual("changes that a crash must not lose", await File.ReadAllTextAsync(server.Path("doc.txt"), Token));
		Assert.AreEqual(RemoteEditState.Clean, taken.State);

		EditJournal journal = await ReadJournalAsync(folder);
		CollectionAssert.AreEqual(SHA256.HashData("changes that a crash must not lose"u8), journal.ContentSha256, "what was saved is what the journal says now");
		Assert.AreEqual("sftp://tester@example.test", journal.Context, "and the context went along");

		Assert.IsTrue(await taken.CloseAsync(cancellationToken: Token));
		Assert.IsEmpty(LocalNames(work.Path), "a clean edit leaves nothing");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_somebody_else_changed_meanwhile_is_a_conflict_after_the_way_back_as_it_would_have_been()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-recovery");
		string remote = Seed(server, "doc.txt", "original");

		await using (SftpSession sftp = await server.ConnectAsync(Token))
		{
			RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: Token);
			Edit(edit, "mine");
			edit.Abandon();
		}

		ChangeOnServer(server, "doc.txt", "theirs");

		RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));
		await using RemoteEditSession taken = await RemoteEditSession.AttachAsync(Options(work), leftover, Token);
		await using SftpSession later = await server.ConnectAsync(Token);
		await taken.UseSessionAsync(later, Token);

		Assert.AreEqual(RemoteEditSaveOutcome.Conflict, await taken.SaveAsync(Token));
		Assert.AreEqual("theirs", await File.ReadAllTextAsync(server.Path("doc.txt"), Token), "what somebody else did is not overwritten");
		Assert.AreEqual("mine", await File.ReadAllTextAsync(taken.LocalPath, Token), "nor are the changes lost");

		Assert.IsNotNull(await taken.InspectRemoteAsync(Token));
		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await taken.ResolveConflictAsync(RemoteEditResolution.OverwriteRemote, Token), "the decision is the person's, as before");
		Assert.AreEqual("mine", await File.ReadAllTextAsync(server.Path("doc.txt"), Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_was_removed_from_the_server_meanwhile_is_a_conflict_after_the_way_back()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-recovery");
		string remote = Seed(server, "doc.txt", "original");

		await using (SftpSession sftp = await server.ConnectAsync(Token))
		{
			RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: Token);
			Edit(edit, "mine");
			edit.Abandon();
		}

		File.Delete(server.Path("doc.txt"));

		RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));
		await using RemoteEditSession taken = await RemoteEditSession.AttachAsync(Options(work), leftover, Token);
		await using SftpSession later = await server.ConnectAsync(Token);
		await taken.UseSessionAsync(later, Token);

		Assert.AreEqual(RemoteEditSaveOutcome.Conflict, await taken.SaveAsync(Token));
		Assert.IsFalse(File.Exists(server.Path("doc.txt")), "a file that somebody removed is not put back unasked");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_copy_without_changes_is_taken_up_clean_and_what_a_program_saves_into_it_later_is_sent()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-recovery");
		string remote = Seed(server, "doc.txt", "original");

		await using (SftpSession sftp = await server.ConnectAsync(Token))
		{
			RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: Token);
			edit.Abandon();
		}

		RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));
		Assert.AreEqual(RemoteEditLeftoverKind.Unchanged, leftover.Kind);
		EditJournal opened = await ReadJournalAsync(leftover.Folder);

		await using RemoteEditSession taken = await RemoteEditSession.AttachAsync(Options(work), leftover, Token);
		Assert.AreEqual(RemoteEditState.Clean, taken.State);
		Assert.AreEqual(RemoteEditState.Clean, await taken.RefreshAsync(Token));

		// The program that opened the copy before the application ended is still running, and saves.
		Edit(taken, "saved by the program that was still open");

		Assert.AreEqual(RemoteEditState.Modified, await taken.RefreshAsync(Token));

		await using SftpSession later = await server.ConnectAsync(Token);
		await taken.UseSessionAsync(later, Token);
		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await taken.SaveAsync(Token));
		Assert.AreEqual("saved by the program that was still open", await File.ReadAllTextAsync(server.Path("doc.txt"), Token));
		Assert.AreEqual(opened.OpenedUtc, (await ReadJournalAsync(leftover.Folder)).OpenedUtc, "the folder still says when the file was opened, not when it was taken up");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_copy_that_was_only_touched_is_clean_after_it_was_taken_up_as_well()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-recovery");
		string remote = Seed(server, "doc.txt", "original");

		await using (SftpSession sftp = await server.ConnectAsync(Token))
		{
			RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: Token);
			edit.Abandon();
		}

		RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));
		await using RemoteEditSession taken = await RemoteEditSession.AttachAsync(Options(work), leftover, Token);

		// A program saved the same content again: the time is another, the content is what the server has.
		File.SetLastWriteTimeUtc(taken.LocalPath, File.GetLastWriteTimeUtc(taken.LocalPath).AddMinutes(7));

		Assert.AreEqual(RemoteEditState.Clean, await taken.RefreshAsync(Token), "what the journal says the content was is what it is compared with");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_copy_that_is_taken_up_as_it_was_is_not_read_again_to_find_that_it_is_unchanged()
	{
		if (OperatingSystem.IsWindows())
			Assert.Inconclusive("The failure is made with the mode of a file, which Windows does not have.");

		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-recovery");
		string remote = Seed(server, "doc.txt", "original");

		await using (SftpSession sftp = await server.ConnectAsync(Token))
		{
			RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: Token);
			edit.Abandon();
		}

		RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));
		await using RemoteEditSession taken = await RemoteEditSession.AttachAsync(Options(work), leftover, Token);
		File.SetUnixFileMode(taken.LocalPath, UnixFileMode.None);

		try
		{
			if (CanRead(taken.LocalPath))
				Assert.Inconclusive("This user can read a file that has no permission, so the failure could not be made.");

			// A look that read the content could not tell anything here; the size and the time of the baseline do.
			Assert.AreEqual(RemoteEditState.Clean, await taken.RefreshAsync(Token));
		}
		finally
		{
			File.SetUnixFileMode(taken.LocalPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_that_was_taken_up_has_no_connection_until_it_gets_one_and_a_save_without_one_keeps_the_changes()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-recovery");
		string remote = Seed(server, "doc.txt", "original");

		await using (SftpSession sftp = await server.ConnectAsync(Token))
		{
			RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: Token);
			Edit(edit, "mine");
			edit.Abandon();
		}

		RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));
		await using RemoteEditSession taken = await RemoteEditSession.AttachAsync(Options(work), leftover, Token);

		Assert.AreEqual(RemoteEditState.Modified, await taken.RefreshAsync(Token), "what is local needs no connection");

		_ = await Assert.ThrowsAsync<InvalidOperationException>(() => taken.SaveAsync(Token));
		_ = await Assert.ThrowsAsync<InvalidOperationException>(() => taken.InspectRemoteAsync(Token));
		_ = await Assert.ThrowsAsync<InvalidOperationException>(() => taken.SaveCopyAsync(server.Remote("copy.txt"), Token));

		Assert.AreEqual(RemoteEditState.Modified, taken.State, "the changes are still to be sent");
		Assert.AreEqual("mine", await File.ReadAllTextAsync(taken.LocalPath, Token));
		Assert.AreEqual("original", await File.ReadAllTextAsync(server.Path("doc.txt"), Token));
		CollectionAssert.AreEqual(new[] { "doc.txt" }, WorkingNames(Path.GetDirectoryName(taken.LocalPath)!), "no copy for a save is left behind");

		await using SftpSession later = await server.ConnectAsync(Token);
		await taken.UseSessionAsync(later, Token);
		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await taken.SaveAsync(Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_is_taken_up_once_and_the_second_try_finds_it_in_use()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-recovery");
		string remote = Seed(server, "doc.txt", "original");

		await using (SftpSession sftp = await server.ConnectAsync(Token))
		{
			RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: Token);
			Edit(edit, "mine");
			edit.Abandon();
		}

		RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));
		await using RemoteEditSession first = await RemoteEditSession.AttachAsync(Options(work), leftover, Token);

		RemoteEditException second = await Assert.ThrowsAsync<RemoteEditException>(() => RemoteEditSession.AttachAsync(Options(work), leftover, Token));
		Assert.AreEqual(RemoteEditFailure.FolderInUse, second.Reason);
		Assert.AreEqual(RemoteEditLeftoverKind.InUse, Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token)).Kind);
		Assert.AreEqual(RemoteEditState.Modified, await first.RefreshAsync(Token), "and the first is as it was");

		await first.DisposeAsync();

		Assert.AreEqual(RemoteEditLeftoverKind.Unsent, Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token)).Kind, "ended with changes, it leaves them for the next time");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Taking_up_looks_at_the_folder_again_so_what_changed_since_it_was_found_counts()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-recovery");
		string remote = Seed(server, "doc.txt", "original");

		await using (SftpSession sftp = await server.ConnectAsync(Token))
		{
			RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: Token);
			edit.Abandon();
		}

		RemoteEditLeftover found = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));
		Assert.AreEqual(RemoteEditLeftoverKind.Unchanged, found.Kind);
		Edit(found.LocalPath!, "changed after it was found");

		await using RemoteEditSession taken = await RemoteEditSession.AttachAsync(Options(work), found, Token);

		Assert.AreEqual(RemoteEditState.Modified, taken.State, "it has changes now");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Only_a_copy_with_or_without_changes_can_be_taken_up()
	{
		using TempDirectory work = new("filenq-recovery");
		string missing = await MakeFolderAsync(work, "a.txt", "one");
		File.Delete(Path.Combine(missing, "a.txt"));
		string unfinished = await MakeFolderAsync(work, "b.txt", "two", journal: false);
		string damaged = await MakeFolderAsync(work, "c.txt", "three");
		await File.WriteAllTextAsync(Path.Combine(damaged, ".filenq-edit.json"), "{", Token);
		string foreign = await MakeFolderAsync(work, "d.txt", "four", lockFile: false);

		IReadOnlyList<RemoteEditLeftover> found = await RemoteEditRecovery.FindAsync(work.Path, Token);

		Assert.HasCount(4, found);

		foreach (RemoteEditLeftover leftover in found)
		{
			RemoteEditException refused = await Assert.ThrowsAsync<RemoteEditException>(() => RemoteEditSession.AttachAsync(Options(work), leftover, Token));
			Assert.AreEqual(RemoteEditFailure.NotRecoverable, refused.Reason, leftover.Folder);
		}

		Assert.IsTrue(Directory.Exists(missing) && Directory.Exists(unfinished) && Directory.Exists(damaged) && Directory.Exists(foreign), "nothing was removed by trying");
		Assert.IsFalse(File.Exists(Path.Combine(foreign, ".filenq-edit.lock")), "and a folder that had no lock did not get one");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	[DataRow("file", DisplayName = "the journal names another file on the server")]
	[DataRow("login", DisplayName = "the journal names another login")]
	public async Task A_folder_whose_journal_names_another_file_or_login_than_when_it_was_found_is_not_taken_up(string what)
	{
		using TempDirectory work = new("filenq-recovery");
		string folder = await MakeFolderAsync(work, "doc.txt", "original", copyContent: "changed, and longer");
		RemoteEditLeftover found = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));
		Assert.AreEqual(RemoteEditLeftoverKind.Unsent, found.Kind);

		EditJournal journal = await ReadJournalAsync(folder);
		await EditJournalFile.WriteAsync(
			folder,
			what is "login" ? journal with { Context = "sftp://somebody@elsewhere.example" } : journal with { RemotePath = "/etc/cron.d/doc.txt" },
			Token);

		RemoteEditException refused = await Assert.ThrowsAsync<RemoteEditException>(() => RemoteEditSession.AttachAsync(Options(work), found, Token));
		Assert.AreEqual(RemoteEditFailure.NotRecoverable, refused.Reason);
		Assert.AreEqual("changed, and longer", await File.ReadAllTextAsync(Path.Combine(folder, "doc.txt"), Token), "nothing was touched");

		// What a person is shown now is what the journal says now, and that can be taken up.
		RemoteEditLeftover again = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));
		Assert.AreEqual(what is "login" ? journal.RemotePath : "/etc/cron.d/doc.txt", again.RemotePath);
		await using RemoteEditSession taken = await RemoteEditSession.AttachAsync(Options(work), again, Token);
		Assert.AreEqual(RemoteEditState.Modified, taken.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_that_is_gone_cannot_be_taken_up_and_one_of_another_work_folder_is_refused()
	{
		using TempDirectory work = new("filenq-recovery");
		using TempDirectory other = new("filenq-recovery-other");
		string folder = await MakeFolderAsync(work, "doc.txt", "original");
		RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));
		RemoteEditLeftover foreign = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(await MakeWorkAsync(other), Token));

		await Assert.ThrowsAsync<ArgumentException>(() => RemoteEditSession.AttachAsync(Options(work), foreign, Token));
		await Assert.ThrowsAsync<ArgumentNullException>(() => RemoteEditSession.AttachAsync(Options(work), null!, Token));
		await Assert.ThrowsAsync<ArgumentNullException>(() => RemoteEditSession.AttachAsync(null!, leftover, Token));

		Directory.Delete(folder, recursive: true);

		RemoteEditException gone = await Assert.ThrowsAsync<RemoteEditException>(() => RemoteEditSession.AttachAsync(Options(work), leftover, Token));
		Assert.AreEqual(RemoteEditFailure.NotRecoverable, gone.Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_copy_that_cannot_be_read_when_it_is_taken_up_fails_without_taking_the_lock_for_good()
	{
		if (OperatingSystem.IsWindows())
			Assert.Inconclusive("The failure is made with the mode of a file, which Windows does not have.");

		using TempDirectory work = new("filenq-recovery");
		string folder = await MakeFolderAsync(work, "doc.txt", "original");
		string copy = Path.Combine(folder, "doc.txt");
		RemoteEditLeftover found = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));
		await File.WriteAllTextAsync(copy, "changed!", Token);
		File.SetLastWriteTimeUtc(copy, FixedTime.AddHours(1));
		File.SetUnixFileMode(copy, UnixFileMode.None);

		try
		{
			if (CanRead(copy))
				Assert.Inconclusive("This user can read a file that has no permission, so the failure could not be made.");

			RemoteEditException refused = await Assert.ThrowsAsync<RemoteEditException>(() => RemoteEditSession.AttachAsync(Options(work), found, Token));
			Assert.AreEqual(RemoteEditFailure.NotRecoverable, refused.Reason);

			using EditFolderLock? free = EditFolderLock.TryTake(folder);
			Assert.IsNotNull(free, "the lock was let go of");
		}
		finally
		{
			File.SetUnixFileMode(copy, UnixFileMode.UserRead | UnixFileMode.UserWrite);
		}
	}

	[TestMethod]
	public void A_context_that_is_too_long_or_has_control_characters_is_refused()
	{
		Assert.Throws<ArgumentException>(() => new RemoteEditOptions { WorkFolder = "x", Context = new string('c', 2049) }.Validate());
		Assert.Throws<ArgumentException>(() => new RemoteEditOptions { WorkFolder = "x", Context = "a\nb" }.Validate());
		Assert.Throws<ArgumentException>(() => new RemoteEditOptions { WorkFolder = "x", Context = "a\0b" }.Validate());

		new RemoteEditOptions { WorkFolder = "x", Context = new string('c', 2048) }.Validate();
		new RemoteEditOptions { WorkFolder = "x", Context = string.Empty }.Validate();
		new RemoteEditOptions { WorkFolder = "x", Context = null }.Validate();
	}

	// ---- The journal file ----

	[TestMethod]
	[DataRow("/home/uživatel/složka s mezerou/a \"quoted\" + plus & ampersand <tag>.txt", DisplayName = "unusual characters")]
	[DataRow("/a/../b", DisplayName = "dots that the server resolves: a session accepts such a path, so its journal must be readable")]
	public async Task A_journal_is_read_back_as_it_was_written(string path)
	{
		using TempDirectory work = new("filenq-recovery");
		string folder = work.Combine("0123456789ab");
		_ = Directory.CreateDirectory(folder);
		DateTimeOffset opened = new(2026, 11, 21, 12, 34, 56, 789, TimeSpan.Zero);
		EditJournal written = new(
			path,
			"a _quoted_ + plus & ampersand _tag_.txt",
			"sftp://user@host.example:2222",
			new RemoteFileVersion(123456789012, DateTimeOffset.FromUnixTimeSeconds(1_700_000_000), IsExact: true),
			SHA256.HashData("x"u8),
			42,
			new DateTime(2026, 11, 21, 12, 34, 56, 789, DateTimeKind.Utc).AddTicks(1234),
			opened);

		await EditJournalFile.WriteAsync(folder, written, Token);
		EditJournalReading reading = await EditJournalFile.ReadAsync(folder, Token);

		Assert.AreEqual(EditJournalStatus.Valid, reading.Status, reading.Problem);
		EditJournal read = reading.Journal!;
		Assert.AreEqual(written.RemotePath, read.RemotePath);
		Assert.AreEqual(written.LocalName, read.LocalName);
		Assert.AreEqual(written.Context, read.Context);
		Assert.AreEqual(written.Remote, read.Remote);
		CollectionAssert.AreEqual(written.ContentSha256, read.ContentSha256);
		Assert.AreEqual(written.LocalLength, read.LocalLength);
		Assert.AreEqual(written.LocalModifiedUtc, read.LocalModifiedUtc, "to the tick");
		Assert.AreEqual(DateTimeKind.Utc, read.LocalModifiedUtc.Kind);
		Assert.AreEqual(written.OpenedUtc, read.OpenedUtc);
		Assert.IsFalse(File.Exists(Path.Combine(folder, ".filenq-edit.json.tmp")));
	}

	[TestMethod]
	public async Task A_journal_is_replaced_as_a_whole_and_a_failed_write_leaves_the_old_one()
	{
		using TempDirectory work = new("filenq-recovery");
		string folder = await MakeFolderAsync(work, "doc.txt", "original");
		string file = Path.Combine(folder, ".filenq-edit.json");
		byte[] old = await File.ReadAllBytesAsync(file, Token);
		EditJournal journal = (await ReadJournalAsync(folder)) with { Context = "another" };

		await EditJournalFile.WriteAsync(folder, journal, Token);

		Assert.AreEqual("another", (await ReadJournalAsync(folder)).Context);
		CollectionAssert.AreNotEqual(old, await File.ReadAllBytesAsync(file, Token));

		byte[] current = await File.ReadAllBytesAsync(file, Token);
		_ = Directory.CreateDirectory(Path.Combine(folder, ".filenq-edit.json.tmp"));

		await Assert.ThrowsAsync<UnauthorizedAccessException>(() => EditJournalFile.WriteAsync(folder, journal with { Context = "never written" }, Token));

		CollectionAssert.AreEqual(current, await File.ReadAllBytesAsync(file, Token), "the journal that was there is still there");
	}

	[TestMethod]
	public async Task A_write_that_fails_after_the_temporary_file_was_written_leaves_none_of_it_behind()
	{
		using TempDirectory work = new("filenq-recovery");
		string folder = await MakeFolderAsync(work, "doc.txt", "original", journal: false);
		string target = Path.Combine(folder, ".filenq-edit.json");
		EditJournal journal = new("/srv/doc.txt", "doc.txt", string.Empty, new RemoteFileVersion(8, DateTimeOffset.UnixEpoch, IsExact: true), SHA256.HashData("x"u8), 8, FixedTime, DateTimeOffset.UnixEpoch);

		// A directory where the journal goes: the temporary file is written, and moving it over the directory fails.
		_ = Directory.CreateDirectory(target);

		Exception failure = await Assert.ThrowsAsync<Exception>(() => EditJournalFile.WriteAsync(folder, journal, Token));

		Assert.IsTrue(failure is IOException or UnauthorizedAccessException, failure.ToString());
		Assert.IsFalse(File.Exists(Path.Combine(folder, ".filenq-edit.json.tmp")), "the half-made file is removed");
		Assert.IsTrue(Directory.Exists(target));
	}

	[TestMethod]
	public async Task A_journal_is_private_to_the_user_where_files_have_modes()
	{
		if (OperatingSystem.IsWindows())
			Assert.Inconclusive("Files have no modes on Windows; the folders of the application's data are private to the user already.");

		using TempDirectory work = new("filenq-recovery");
		string folder = await MakeFolderAsync(work, "doc.txt", "original");
		string file = Path.Combine(folder, ".filenq-edit.json");
		File.Delete(file);

		await EditJournalFile.WriteAsync(folder, new EditJournal("/srv/doc.txt", "doc.txt", string.Empty, new RemoteFileVersion(8, DateTimeOffset.UnixEpoch, IsExact: true), SHA256.HashData("x"u8), 8, FixedTime, DateTimeOffset.UnixEpoch), Token);

		Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_lock_and_the_journal_of_a_session_are_private_to_the_user_where_files_have_modes()
	{
		if (OperatingSystem.IsWindows())
			Assert.Inconclusive("Files have no modes on Windows; the folders of the application's data are private to the user already.");

		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-recovery");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(Token);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: Token);
		string folder = Path.GetDirectoryName(edit.LocalPath)!;

		Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(folder, ".filenq-edit.json")));
		Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(folder, ".filenq-edit.lock")));
	}

	// ---- Helpers ----

	private static RemoteEditOptions Options(TempDirectory work, string? context = null)
		=> new() { WorkFolder = work.Path, Context = context };

	/// <summary>Creates a file on the server and returns the remote path of it.</summary>
	private static string Seed(SftpServer server, string name, string content)
	{
		File.WriteAllText(server.Path(name), content);

		return server.Remote(name);
	}

	private static long Unix(DateTime time)
		=> new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Utc)).ToUnixTimeSeconds();

	/// <summary>What a program does when it saves: new content and a later modification time (so that two saves in a row cannot get the same).</summary>
	private static void Edit(RemoteEditSession edit, string content)
		=> Edit(edit.LocalPath, content);

	private static void Edit(string path, string content)
	{
		File.WriteAllText(path, content);
		File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddSeconds(5));
	}

	/// <summary>What somebody else does to the file on the server: new content and another modification time, to the second.</summary>
	private static void ChangeOnServer(SftpServer server, string name, string content)
	{
		File.WriteAllText(server.Path(name), content);
		File.SetLastWriteTimeUtc(server.Path(name), DateTime.UtcNow.AddMinutes(10));
	}

	private async Task<EditJournal> ReadJournalAsync(string folder)
	{
		EditJournalReading reading = await EditJournalFile.ReadAsync(folder, Token);

		Assert.AreEqual(EditJournalStatus.Valid, reading.Status, reading.Problem);
		Assert.IsNull(reading.Problem, "a journal that can be trusted has nothing to complain about");

		return reading.Journal!;
	}

	/// <summary>
	/// A working folder as a session leaves it, made by hand: with a lock (unless <paramref name="lockFile"/> is off), a journal for a copy that was <paramref name="content"/> at
	/// <see cref="FixedTime"/> (unless <paramref name="journal"/> is off), and the copy, which has <paramref name="copyContent"/> when that is given and the same time.
	/// </summary>
	private async Task<string> MakeFolderAsync(TempDirectory work, string name, string content, string? copyContent = null, string context = "sftp://user@host.example:22", bool lockFile = true, bool journal = true)
	{
		string folder = work.Combine(Guid.NewGuid().ToString("N")[..12]);
		_ = Directory.CreateDirectory(folder);

		string copy = Path.Combine(folder, name);
		await File.WriteAllTextAsync(copy, copyContent ?? content, Token);
		File.SetLastWriteTimeUtc(copy, FixedTime);

		if (lockFile)
			await File.WriteAllBytesAsync(Path.Combine(folder, ".filenq-edit.lock"), [], Token);

		if (journal)
		{
			await EditJournalFile.WriteAsync(
				folder,
				new EditJournal(
					"/srv/" + name,
					name,
					context,
					new RemoteFileVersion(content.Length, new DateTimeOffset(FixedTime), IsExact: true),
					SHA256.HashData(Encoding.UTF8.GetBytes(content)),
					content.Length,
					FixedTime,
					new DateTimeOffset(FixedTime)),
				Token);
		}

		return folder;
	}

	private async Task<string> MakeWorkAsync(TempDirectory directory)
	{
		_ = await MakeFolderAsync(directory, "doc.txt", "original");

		return directory.Path;
	}

	/// <summary>The folder is read as unreadable, with a reason, and neither taken up nor removed, and nothing in it was changed by the looking.</summary>
	private async Task AssertFolderIsNotTrustedAsync(TempDirectory work, string folder)
	{
		string[] before = LocalNames(folder);
		string copyBefore = await File.ReadAllTextAsync(Path.Combine(folder, "doc.txt"), Token);

		RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));

		Assert.AreEqual(RemoteEditLeftoverKind.Unreadable, leftover.Kind, leftover.Problem);
		Assert.IsFalse(string.IsNullOrWhiteSpace(leftover.Problem));
		Assert.IsNull(leftover.RemotePath);
		Assert.IsNull(leftover.Context);

		RemoteEditException refused = await Assert.ThrowsAsync<RemoteEditException>(() => RemoteEditSession.AttachAsync(Options(work), leftover, Token));
		Assert.AreEqual(RemoteEditFailure.NotRecoverable, refused.Reason);
		Assert.IsFalse(await RemoteEditRecovery.DiscardAsync(leftover, work.Path, cancellationToken: Token));

		CollectionAssert.AreEqual(before, LocalNames(folder), "nothing was added or removed");
		Assert.AreEqual(copyBefore, await File.ReadAllTextAsync(Path.Combine(folder, "doc.txt"), Token));
	}

	private static bool CanList(string folder)
	{
		try
		{
			_ = Directory.GetFileSystemEntries(folder);

			return true;
		}
		catch (UnauthorizedAccessException)
		{
			return false;
		}
	}

	private static bool CanRead(string path)
	{
		try
		{
			using FileStream stream = File.OpenRead(path);

			return true;
		}
		catch (UnauthorizedAccessException)
		{
			return false;
		}
	}

	/// <summary>Links need a privilege on Windows; where they cannot be made the test is not run.</summary>
	private static void RequireLinks(Action makeLink)
	{
		try
		{
			makeLink();
		}
		catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
		{
			Assert.Inconclusive("Links cannot be made here: " + ex.Message);
		}
	}

	private async Task WaitForFileAsync(string path, ManagedProcess process)
	{
		DateTime until = DateTime.UtcNow.AddSeconds(60);

		while (!File.Exists(path))
		{
			if (process.HasExited)
				Assert.Fail("The other process ended before it held the folder. Output:" + Environment.NewLine + process.Output);

			if (DateTime.UtcNow > until)
				Assert.Fail("The other process did not hold the folder in time. Output:" + Environment.NewLine + process.Output);

			await Task.Delay(50, Token);
		}
	}

	/// <summary>The other process: takes the lock of the folder, says so by a file, and holds the lock until it is killed.</summary>
	private static async Task HoldAsync(string job)
	{
		string[] parts = job.Split('|');
		using EditFolderLock? held = EditFolderLock.TryTake(parts[0]);

		if (held is null)
			Assert.Fail("The folder was held already.");

		await File.WriteAllTextAsync(parts[1], "held", CancellationToken.None);
		await Task.Delay(TimeSpan.FromSeconds(90), CancellationToken.None);
	}

	/// <summary>The program that runs the tests, told to run only this test.</summary>
	private static (string FileName, string[] Arguments) TestProgram()
	{
		string program = Environment.ProcessPath ?? throw new InvalidOperationException("The path of the test program is not known.");
		string[] filter = ["--filter", $"FullyQualifiedName~{TestName}"];

		return Path.GetFileNameWithoutExtension(program).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
			? (program, [typeof(RemoteEditRecoveryTests).Assembly.Location, .. filter])
			: (program, filter);
	}
}
