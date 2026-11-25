// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.TestSupport;

namespace FilenQ.RemoteFiles.Tests;

/// <summary>
/// A file opened for editing, changed in its working copy and saved back through <see cref="RemoteEditSession"/>, against a real server of each protocol: a real OpenSSH server and a real FTP server over
/// explicit TLS, as the current user. The edit session knows nothing of the protocol: it asks <see cref="IRemoteFileSession"/> for the version of the file (size and modification time to the second), downloads
/// and uploads, and decides from the versions what is a conflict. These tests show that what the sessions of the two protocols report is what that decision relies on. What a test prepares and checks on the
/// server's side it does with ordinary file APIs; the cases that are about one protocol only are in the subclass of that protocol.
/// </summary>
[TestClass]
public abstract class RemoteEditContractTests
{
	private static readonly DateTime SeededTime = new(2022, 1, 2, 3, 4, 5, DateTimeKind.Utc);

	public TestContext TestContext { get; set; } = null!;

	protected CancellationToken Token => TestContext.CancellationToken;

	protected abstract Task<ContractServer> StartServerAsync();

	private static RemoteEditOptions Options(TempDirectory work, string? context = null, long maxFileSize = 64L * 1024 * 1024)
		=> new() { WorkFolder = work.Path, MaxFileSize = maxFileSize, Context = context };

	/// <summary>Creates a file on the server, with a time that a test can tell, and returns the path of it as the session addresses it.</summary>
	protected static string Seed(ContractServer server, string name, string content)
	{
		File.WriteAllText(server.Local(name), content);
		File.SetLastWriteTimeUtc(server.Local(name), SeededTime);

		return server.Remote(name);
	}

	/// <summary>What a program does when it saves: new content and a later modification time (the time is set so that two saves in a row cannot get the same).</summary>
	private static void Edit(RemoteEditSession edit, string content)
	{
		File.WriteAllText(edit.LocalPath, content);
		File.SetLastWriteTimeUtc(edit.LocalPath, File.GetLastWriteTimeUtc(edit.LocalPath).AddSeconds(5));
	}

	/// <summary>What somebody else does to the file on the server: new content and another modification time, to the second.</summary>
	private static void ChangeOnServer(ContractServer server, string name, string content)
	{
		File.WriteAllText(server.Local(name), content);
		File.SetLastWriteTimeUtc(server.Local(name), DateTime.UtcNow.AddMinutes(10));
	}

	protected static string[] Names(string directory)
		=> [.. Directory.EnumerateFileSystemEntries(directory).Select(static p => Path.GetFileName(p)).Order(StringComparer.Ordinal)];

	/// <summary>The names in the folder of a working copy without the journal and the lock that every working folder has.</summary>
	private static string[] WorkingNames(string directory)
		=> [.. Names(directory).Where(static name => name is not (".filenq-edit.json" or ".filenq-edit.lock"))];

	private static DateTime Seconds(DateTime time)
		=> new(time.Ticks - (time.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Opening_a_file_downloads_it_into_a_private_folder_with_the_time_of_the_remote_file_and_starts_clean()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory work = new("filenq-edit-contract");
		string remote = Seed(server, "notes.txt", "hello\n");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		List<RemoteTransferProgress> reports = [];

		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(session, remote, Options(work), new Reports(reports), Token);

		Assert.AreEqual(RemoteEditState.Clean, edit.State);
		Assert.AreEqual(remote, edit.RemotePath);
		Assert.AreEqual("notes.txt", Path.GetFileName(edit.LocalPath));
		Assert.AreEqual("hello\n", await File.ReadAllTextAsync(edit.LocalPath, Token));
		Assert.AreEqual(SeededTime, File.GetLastWriteTimeUtc(edit.LocalPath), "the working copy has the time of the file on the server");
		Assert.IsNotEmpty(reports);
		Assert.AreEqual(6, reports[^1].BytesTransferred);

		// The working copy is in a folder of its own inside the folder that was given, and nothing else is there but what the folder remembers it by (no part file, no copy).
		string sessionFolder = Path.GetDirectoryName(edit.LocalPath)!;
		Assert.AreEqual(work.Path, Path.GetDirectoryName(sessionFolder));
		CollectionAssert.AreEqual(new[] { ".filenq-edit.json", ".filenq-edit.lock", "notes.txt" }, Names(sessionFolder));
		CollectionAssert.AreEqual(new[] { "notes.txt" }, Names(server.LocalRoot), "the server's folder is as it was");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Saving_replaces_the_remote_file_with_the_working_copy_and_what_was_saved_is_not_saved_again()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory work = new("filenq-edit-contract");
		string remote = Seed(server, "run.sh", "#!/bin/sh\necho one\n");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(session, remote, Options(work), cancellationToken: Token);

		Assert.AreEqual(RemoteEditSaveOutcome.NothingToSave, await edit.SaveAsync(Token), "nothing was changed");

		Edit(edit, "#!/bin/sh\necho two\n");
		Assert.AreEqual(RemoteEditState.Modified, await edit.RefreshAsync(Token));

		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(Token));

		Assert.AreEqual("#!/bin/sh\necho two\n", await File.ReadAllTextAsync(server.Local("run.sh"), Token));
		Assert.AreEqual(Seconds(File.GetLastWriteTimeUtc(edit.LocalPath)), Seconds(File.GetLastWriteTimeUtc(server.Local("run.sh"))), "the file on the server has the time of the edit");
		Assert.AreEqual(RemoteEditState.Clean, edit.State);
		Assert.IsNull(edit.LastError);
		Assert.AreEqual(RemoteEditSaveOutcome.NothingToSave, await edit.SaveAsync(Token), "and what was saved is not saved again");
		CollectionAssert.AreEqual(new[] { "run.sh" }, Names(server.LocalRoot), "no temporary file is left on the server");
		CollectionAssert.AreEqual(new[] { "run.sh" }, WorkingNames(Path.GetDirectoryName(edit.LocalPath)!), "and none in the working folder");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Edits_that_follow_each_other_are_each_saved_without_a_conflict_with_the_one_before()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory work = new("filenq-edit-contract");
		string remote = Seed(server, "doc.txt", "v0");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(session, remote, Options(work), cancellationToken: Token);

		for (int version = 1; version <= 3; version++)
		{
			Edit(edit, $"v{version}");

			Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(Token), $"save {version}");
			Assert.AreEqual($"v{version}", await File.ReadAllTextAsync(server.Local("doc.txt"), Token));
		}

		Assert.AreEqual(RemoteEditState.Clean, edit.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_was_only_touched_is_not_a_change_and_nothing_is_sent()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory work = new("filenq-edit-contract");
		string remote = Seed(server, "doc.txt", "same");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(session, remote, Options(work), cancellationToken: Token);

		File.SetLastWriteTimeUtc(edit.LocalPath, DateTime.UtcNow.AddMinutes(30));

		Assert.AreEqual(RemoteEditState.Clean, await edit.RefreshAsync(Token), "the content is what is compared");
		Assert.AreEqual(RemoteEditSaveOutcome.NothingToSave, await edit.SaveAsync(Token));
		Assert.AreEqual(SeededTime, File.GetLastWriteTimeUtc(server.Local("doc.txt")), "the file on the server was not written");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_change_made_on_the_server_meanwhile_is_not_overwritten_and_the_session_waits_for_a_decision()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory work = new("filenq-edit-contract");
		string remote = Seed(server, "doc.txt", "original");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(session, remote, Options(work), cancellationToken: Token);

		Edit(edit, "my change");
		ChangeOnServer(server, "doc.txt", "somebody else's change");

		Assert.AreEqual(RemoteEditSaveOutcome.Conflict, await edit.SaveAsync(Token));
		Assert.AreEqual(RemoteEditState.Conflict, edit.State);
		Assert.AreEqual("somebody else's change", await File.ReadAllTextAsync(server.Local("doc.txt"), Token), "nothing was replaced");
		Assert.AreEqual("my change", await File.ReadAllTextAsync(edit.LocalPath, Token), "and my change is still there");
		CollectionAssert.AreEqual(new[] { "doc.txt" }, Names(server.LocalRoot), "no temporary file is left on the server");
		Assert.AreEqual(RemoteEditSaveOutcome.Conflict, await edit.SaveAsync(Token), "it stays so until the caller decides");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_of_the_same_size_that_differs_by_a_second_in_time_is_a_conflict()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory work = new("filenq-edit-contract");
		string remote = Seed(server, "doc.txt", "original");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(session, remote, Options(work), cancellationToken: Token);

		// Another content of the same length with the time of the version that was downloaded one second later: only the time tells the files apart.
		Edit(edit, "my chang");
		File.WriteAllText(server.Local("doc.txt"), "theirs!!");
		File.SetLastWriteTimeUtc(server.Local("doc.txt"), SeededTime.AddSeconds(1));

		Assert.AreEqual(RemoteEditSaveOutcome.Conflict, await edit.SaveAsync(Token), "the time to the second tells");
		Assert.AreEqual("theirs!!", await File.ReadAllTextAsync(server.Local("doc.txt"), Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Resolving_a_conflict_by_overwriting_replaces_the_servers_file_and_goes_on_from_there()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory work = new("filenq-edit-contract");
		string remote = Seed(server, "doc.txt", "original");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(session, remote, Options(work), cancellationToken: Token);

		Edit(edit, "my change");
		ChangeOnServer(server, "doc.txt", "somebody else's change");
		Assert.AreEqual(RemoteEditSaveOutcome.Conflict, await edit.SaveAsync(Token));

		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.ResolveConflictAsync(RemoteEditResolution.OverwriteRemote, Token));

		Assert.AreEqual("my change", await File.ReadAllTextAsync(server.Local("doc.txt"), Token));
		Assert.AreEqual(RemoteEditState.Clean, edit.State);

		Edit(edit, "my second change");
		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(Token), "the version of the overwrite is the new baseline");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Resolving_a_conflict_by_taking_the_servers_version_drops_the_local_changes_and_goes_on_from_there()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory work = new("filenq-edit-contract");
		string remote = Seed(server, "doc.txt", "original");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(session, remote, Options(work), cancellationToken: Token);

		Edit(edit, "my change");
		ChangeOnServer(server, "doc.txt", "somebody else's change");
		Assert.AreEqual(RemoteEditSaveOutcome.Conflict, await edit.SaveAsync(Token));

		Assert.AreEqual(RemoteEditSaveOutcome.NothingToSave, await edit.ResolveConflictAsync(RemoteEditResolution.TakeRemote, Token));

		Assert.AreEqual("somebody else's change", await File.ReadAllTextAsync(edit.LocalPath, Token));
		Assert.AreEqual(RemoteEditState.Clean, edit.State);
		Assert.AreEqual("somebody else's change", await File.ReadAllTextAsync(server.Local("doc.txt"), Token), "the server was not touched");
		CollectionAssert.AreEqual(new[] { "doc.txt" }, WorkingNames(Path.GetDirectoryName(edit.LocalPath)!), "and the working folder has the one file");

		Edit(edit, "built on theirs");
		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(Token), "their version is the baseline now");
		Assert.AreEqual("built on theirs", await File.ReadAllTextAsync(server.Local("doc.txt"), Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_conflict_can_be_kept_as_a_copy_beside_the_original_and_a_copy_never_replaces_anything()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory work = new("filenq-edit-contract");
		string remote = Seed(server, "doc.txt", "original");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(session, remote, Options(work), cancellationToken: Token);

		Edit(edit, "my change");
		ChangeOnServer(server, "doc.txt", "somebody else's change");
		Assert.AreEqual(RemoteEditSaveOutcome.Conflict, await edit.SaveAsync(Token));

		RemoteEntry copy = await edit.SaveCopyAsync(server.Remote("doc (mine).txt"), Token);

		Assert.AreEqual(server.Remote("doc (mine).txt"), copy.FullPath);
		Assert.AreEqual("my change", await File.ReadAllTextAsync(server.Local("doc (mine).txt"), Token));
		Assert.AreEqual("somebody else's change", await File.ReadAllTextAsync(server.Local("doc.txt"), Token));
		Assert.AreEqual(RemoteEditState.Conflict, edit.State, "the session is where it was");
		CollectionAssert.AreEqual(new[] { "doc.txt" }, WorkingNames(Path.GetDirectoryName(edit.LocalPath)!), "and the copy that was sent is gone from the working folder");

		RemoteFileException refused = await Assert.ThrowsAsync<RemoteFileException>(() => edit.SaveCopyAsync(server.Remote("doc (mine).txt"), Token));
		Assert.AreEqual(RemoteFailureReason.AlreadyExists, refused.Reason);
		CollectionAssert.AreEqual(new[] { "doc (mine).txt", "doc.txt" }, Names(server.LocalRoot));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_removed_on_the_server_is_a_conflict_and_overwriting_puts_it_back()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory work = new("filenq-edit-contract");
		string remote = Seed(server, "doc.txt", "original");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(session, remote, Options(work), cancellationToken: Token);

		Edit(edit, "my change");
		File.Delete(server.Local("doc.txt"));

		Assert.AreEqual(RemoteEditSaveOutcome.Conflict, await edit.SaveAsync(Token));
		Assert.IsFalse(File.Exists(server.Local("doc.txt")), "a save does not bring back what somebody removed");
		Assert.IsNull(await edit.InspectRemoteAsync(Token), "the file is gone and the server says so");

		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.ResolveConflictAsync(RemoteEditResolution.OverwriteRemote, Token));
		Assert.AreEqual("my change", await File.ReadAllTextAsync(server.Local("doc.txt"), Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Refreshing_takes_a_newer_version_of_the_server_into_a_clean_working_copy_once_and_never_touches_changes()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory work = new("filenq-edit-contract");
		string remote = Seed(server, "doc.txt", "original");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(session, remote, Options(work), cancellationToken: Token);

		Assert.IsFalse(await edit.RefreshFromServerAsync(cancellationToken: Token), "the server has the version that was downloaded");

		ChangeOnServer(server, "doc.txt", "somebody else's change");

		Assert.IsTrue(await edit.RefreshFromServerAsync(cancellationToken: Token));
		Assert.AreEqual("somebody else's change", await File.ReadAllTextAsync(edit.LocalPath, Token));
		Assert.AreEqual(RemoteEditState.Clean, edit.State);
		Assert.IsFalse(await edit.RefreshFromServerAsync(cancellationToken: Token), "it is the baseline now");

		Edit(edit, "my change");
		ChangeOnServer(server, "doc.txt", "and another change");

		Assert.IsFalse(await edit.RefreshFromServerAsync(cancellationToken: Token), "unsaved changes are not replaced");
		Assert.AreEqual("my change", await File.ReadAllTextAsync(edit.LocalPath, Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_larger_than_the_limit_is_refused_before_anything_is_downloaded()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory work = new("filenq-edit-contract");
		string remote = Seed(server, "big.bin", new string('x', 2_000));
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		RemoteEditException refused = await Assert.ThrowsAsync<RemoteEditException>(() => RemoteEditSession.OpenAsync(session, remote, Options(work, maxFileSize: 1_999), cancellationToken: Token));
		Assert.AreEqual(RemoteEditFailure.TooLarge, refused.Reason);
		Assert.IsEmpty(Names(work.Path), "nothing was created locally");

		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(session, remote, Options(work, maxFileSize: 2_000), cancellationToken: Token);
		Assert.AreEqual(RemoteEditState.Clean, edit.State, "the limit is inclusive");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_a_missing_file_and_a_path_without_a_name_cannot_be_opened_for_editing_and_leave_nothing_behind()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory work = new("filenq-edit-contract");
		_ = Directory.CreateDirectory(server.Local("folder"));
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		RemoteFileException folder = await Assert.ThrowsAsync<RemoteFileException>(() => RemoteEditSession.OpenAsync(session, server.Remote("folder"), Options(work), cancellationToken: Token));
		Assert.AreEqual(RemoteFailureReason.NotAFile, folder.Reason);

		RemoteFileException missing = await Assert.ThrowsAsync<RemoteFileException>(() => RemoteEditSession.OpenAsync(session, server.Remote("missing.txt"), Options(work), cancellationToken: Token));
		Assert.AreEqual(RemoteFailureReason.NotFound, missing.Reason);

		_ = await Assert.ThrowsAsync<ArgumentException>(() => RemoteEditSession.OpenAsync(session, "/", Options(work), cancellationToken: Token));

		Assert.IsEmpty(Names(work.Path));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_save_that_fails_keeps_the_changes_and_can_be_repeated()
	{
		if (OperatingSystem.IsWindows())
			Assert.Inconclusive("The folder is made read-only with Unix permissions.");

		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory work = new("filenq-edit-contract");
		string remote = Seed(server, "doc.txt", "original");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(session, remote, Options(work), cancellationToken: Token);

		Edit(edit, "my change");

		// A replacing save creates a new file in the folder, which the user may not do there.
		File.SetUnixFileMode(server.LocalRoot, UnixFileMode.UserRead | UnixFileMode.UserExecute);

		try
		{
			RemoteFileException failure = await Assert.ThrowsAsync<RemoteFileException>(() => edit.SaveAsync(Token));

			Assert.AreEqual(RemoteFailureReason.PermissionDenied, failure.Reason);
			Assert.AreEqual(RemoteEditState.Modified, edit.State);
			Assert.AreSame(failure, edit.LastError);
			Assert.AreEqual("my change", await File.ReadAllTextAsync(edit.LocalPath, Token), "the changes are where they were");
		}
		finally
		{
			File.SetUnixFileMode(server.LocalRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}

		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(Token));
		Assert.IsNull(edit.LastError, "a save that works clears the error");
		Assert.AreEqual("my change", await File.ReadAllTextAsync(server.Local("doc.txt"), Token));
		CollectionAssert.AreEqual(new[] { "doc.txt" }, WorkingNames(Path.GetDirectoryName(edit.LocalPath)!), "no copy of the working file is left in the working folder");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_goes_on_with_another_connection_when_the_one_it_was_opened_with_is_gone()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory work = new("filenq-edit-contract");
		string remote = Seed(server, "doc.txt", "original");
		RemoteEditSession edit;

		await using (IRemoteFileSession first = await server.ConnectAsync(Token))
			edit = await RemoteEditSession.OpenAsync(first, remote, Options(work), cancellationToken: Token);

		await using (edit)
		{
			Edit(edit, "my change");

			await using IRemoteFileSession second = await server.ConnectAsync(Token);
			await edit.UseSessionAsync(second, Token);

			Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(Token));
			Assert.AreEqual("my change", await File.ReadAllTextAsync(server.Local("doc.txt"), Token));
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Disposing_removes_the_folder_of_a_clean_session_and_keeps_the_one_with_unsaved_changes()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory work = new("filenq-edit-contract");
		string clean = Seed(server, "clean.txt", "c");
		string changed = Seed(server, "changed.txt", "x");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		RemoteEditSession first = await RemoteEditSession.OpenAsync(session, clean, Options(work), cancellationToken: Token);
		RemoteEditSession second = await RemoteEditSession.OpenAsync(session, changed, Options(work), cancellationToken: Token);
		string firstFolder = Path.GetDirectoryName(first.LocalPath)!;
		string secondFolder = Path.GetDirectoryName(second.LocalPath)!;

		Edit(second, "unsaved work");

		await first.DisposeAsync();
		await second.DisposeAsync();

		Assert.IsFalse(Directory.Exists(firstFolder), "nothing to lose: removed");
		Assert.IsTrue(Directory.Exists(secondFolder), "unsaved work is never removed by a dispose");
		Assert.AreEqual("unsaved work", await File.ReadAllTextAsync(Path.Combine(secondFolder, "changed.txt"), Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Changes_that_were_not_sent_when_the_edit_ended_in_a_crash_are_found_taken_up_and_sent()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory work = new("filenq-edit-contract");
		string remote = Seed(server, "doc.txt", "original");
		string folder;

		await using (IRemoteFileSession session = await server.ConnectAsync(Token))
		{
			RemoteEditSession edit = await RemoteEditSession.OpenAsync(session, remote, Options(work, "contract://tester@example.test"), cancellationToken: Token);
			folder = Path.GetDirectoryName(edit.LocalPath)!;
			Edit(edit, "changes that a crash must not lose");
			edit.Abandon();
		}

		RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));
		Assert.AreEqual(RemoteEditLeftoverKind.Unsent, leftover.Kind);
		Assert.AreEqual(folder, leftover.Folder);
		Assert.AreEqual(remote, leftover.RemotePath);
		Assert.AreEqual("contract://tester@example.test", leftover.Context);
		Assert.AreEqual("original", await File.ReadAllTextAsync(server.Local("doc.txt"), Token), "nothing was sent");

		await using RemoteEditSession taken = await RemoteEditSession.AttachAsync(Options(work), leftover, Token);

		Assert.AreEqual(RemoteEditState.Modified, taken.State);
		Assert.AreEqual(remote, taken.RemotePath);

		await using IRemoteFileSession later = await server.ConnectAsync(Token);
		await taken.UseSessionAsync(later, Token);

		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await taken.SaveAsync(Token), "the version that the journal kept is the one the server has: no conflict");
		Assert.AreEqual("changes that a crash must not lose", await File.ReadAllTextAsync(server.Local("doc.txt"), Token));
		Assert.AreEqual(RemoteEditState.Clean, taken.State);
		Assert.IsTrue(await taken.CloseAsync(cancellationToken: Token));
		Assert.IsEmpty(Names(work.Path), "a clean edit leaves nothing");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_somebody_else_changed_meanwhile_is_a_conflict_after_the_way_back_as_it_would_have_been()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory work = new("filenq-edit-contract");
		string remote = Seed(server, "doc.txt", "original");

		await using (IRemoteFileSession session = await server.ConnectAsync(Token))
		{
			RemoteEditSession edit = await RemoteEditSession.OpenAsync(session, remote, Options(work), cancellationToken: Token);
			Edit(edit, "mine");
			edit.Abandon();
		}

		ChangeOnServer(server, "doc.txt", "theirs");

		RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));
		await using RemoteEditSession taken = await RemoteEditSession.AttachAsync(Options(work), leftover, Token);
		await using IRemoteFileSession later = await server.ConnectAsync(Token);
		await taken.UseSessionAsync(later, Token);

		Assert.AreEqual(RemoteEditSaveOutcome.Conflict, await taken.SaveAsync(Token));
		Assert.AreEqual("theirs", await File.ReadAllTextAsync(server.Local("doc.txt"), Token), "what somebody else did is not overwritten");
		Assert.AreEqual("mine", await File.ReadAllTextAsync(taken.LocalPath, Token), "nor are the changes lost");
		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await taken.ResolveConflictAsync(RemoteEditResolution.OverwriteRemote, Token), "the decision is the person's, as before");
		Assert.AreEqual("mine", await File.ReadAllTextAsync(server.Local("doc.txt"), Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_was_removed_from_the_server_meanwhile_is_a_conflict_after_the_way_back()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory work = new("filenq-edit-contract");
		string remote = Seed(server, "doc.txt", "original");

		await using (IRemoteFileSession session = await server.ConnectAsync(Token))
		{
			RemoteEditSession edit = await RemoteEditSession.OpenAsync(session, remote, Options(work), cancellationToken: Token);
			Edit(edit, "mine");
			edit.Abandon();
		}

		File.Delete(server.Local("doc.txt"));

		RemoteEditLeftover leftover = Assert.ContainsSingle(await RemoteEditRecovery.FindAsync(work.Path, Token));
		await using RemoteEditSession taken = await RemoteEditSession.AttachAsync(Options(work), leftover, Token);
		await using IRemoteFileSession later = await server.ConnectAsync(Token);
		await taken.UseSessionAsync(later, Token);

		Assert.AreEqual(RemoteEditSaveOutcome.Conflict, await taken.SaveAsync(Token));
		Assert.IsFalse(File.Exists(server.Local("doc.txt")));
		Assert.AreEqual("mine", await File.ReadAllTextAsync(taken.LocalPath, Token));
	}

	private sealed class Reports(List<RemoteTransferProgress> seen) : IProgress<RemoteTransferProgress>
	{
		public void Report(RemoteTransferProgress value)
			=> seen.Add(value);
	}
}

[TestClass]
public sealed class SftpRemoteEditContractTests : RemoteEditContractTests
{
	protected override async Task<ContractServer> StartServerAsync()
		=> await SftpContractServer.StartAsync();
}

[TestClass]
public sealed class FtpRemoteEditContractTests : RemoteEditContractTests
{
	protected override async Task<ContractServer> StartServerAsync()
		=> await FtpContractServer.StartAsync();

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_lists_no_exact_time_cannot_have_a_file_edited_because_a_change_could_not_be_noticed()
	{
		// Without the machine-readable listing and without MDTM the only time is that of an ls-style listing: the server's local time to the minute.
		await using ContractServer server = await Integration.RequireAsync(() => FtpContractServer.StartAsync(new FtpServerOptions { DisabledCommands = ["MLST", "MLSD", "MDTM"] }));
		using TempDirectory work = new("filenq-edit-contract");
		string remote = Seed(server, "doc.txt", "original");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		RemoteEditException refused = await Assert.ThrowsAsync<RemoteEditException>(() => RemoteEditSession.OpenAsync(session, remote, new RemoteEditOptions { WorkFolder = work.Path }, cancellationToken: Token));

		Assert.AreEqual(RemoteEditFailure.NoVersion, refused.Reason);
		Assert.IsEmpty(Names(work.Path), "nothing was created locally");
	}
}
