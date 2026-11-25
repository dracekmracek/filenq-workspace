// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using FilenQ.RemoteFiles;
using FilenQ.TestSupport;
using static FilenQ.Sftp.Tests.SftpTestHelpers;

namespace FilenQ.Sftp.Tests;

/// <summary>
/// A file on a real server, opened for editing, changed in its working copy and saved back, with somebody else changing it meanwhile. The server runs on the local
/// file system, so what a save did is looked at with ordinary file APIs.
/// </summary>
[TestClass]
public sealed class RemoteEditTests
{
	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Opening_a_file_downloads_it_into_a_private_folder_and_starts_clean()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "notes.txt", "hello\n", UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		List<RemoteTransferProgress> reports = [];

		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), new SyncProgress<RemoteTransferProgress>(reports.Add), TestContext.CancellationToken);

		Assert.AreEqual(RemoteEditState.Clean, edit.State);
		Assert.AreEqual(remote, edit.RemotePath);
		Assert.AreEqual("notes.txt", Path.GetFileName(edit.LocalPath));
		Assert.AreEqual("hello\n", await File.ReadAllTextAsync(edit.LocalPath, TestContext.CancellationToken));
		Assert.IsNotEmpty(reports);
		Assert.AreEqual(6, reports[^1].BytesTransferred);

		// The working copy is inside the folder that was given, in a folder of its own, and nothing else is there but what the folder remembers it by (no part file, no copy).
		string sessionFolder = Path.GetDirectoryName(edit.LocalPath)!;
		Assert.AreEqual(work.Path, Path.GetDirectoryName(sessionFolder));
		CollectionAssert.AreEqual(new[] { ".filenq-edit.json", ".filenq-edit.lock", "notes.txt" }, LocalNames(sessionFolder));

		if (!OperatingSystem.IsWindows())
		{
			Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(sessionFolder), "private to the user");
			Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(edit.LocalPath), "and so is the file, whatever its permissions on the server");
		}

		CollectionAssert.AreEqual(new[] { "notes.txt" }, LocalNames(server.Root), "the server's folder is as it was");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_remote_name_that_the_local_side_cannot_have_gets_a_safe_name_and_is_still_saved_under_its_own()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "a:b?.txt", "one");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual("a_b_.txt", Path.GetFileName(edit.LocalPath));

		Edit(edit, "two");
		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(TestContext.CancellationToken));

		Assert.AreEqual("two", await File.ReadAllTextAsync(server.Path("a:b?.txt"), TestContext.CancellationToken));
		CollectionAssert.AreEqual(new[] { "a:b?.txt" }, LocalNames(server.Root));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Saving_replaces_the_remote_file_with_the_working_copy_and_keeps_its_permissions()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		UnixFileMode script = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute;
		string remote = Seed(server, "run.sh", "#!/bin/sh\necho one\n", script);

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(RemoteEditSaveOutcome.NothingToSave, await edit.SaveAsync(TestContext.CancellationToken), "nothing was changed");

		Edit(edit, "#!/bin/sh\necho two\n");
		Assert.AreEqual(RemoteEditState.Modified, await edit.RefreshAsync(TestContext.CancellationToken));

		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(TestContext.CancellationToken));

		Assert.AreEqual("#!/bin/sh\necho two\n", await File.ReadAllTextAsync(server.Path("run.sh"), TestContext.CancellationToken));

		if (!OperatingSystem.IsWindows())
			Assert.AreEqual(script, File.GetUnixFileMode(server.Path("run.sh")), "a script stays executable");

		Assert.AreEqual(Seconds(File.GetLastWriteTimeUtc(edit.LocalPath)), Seconds(File.GetLastWriteTimeUtc(server.Path("run.sh"))), "the file on the server has the time of the edit");
		Assert.AreEqual(RemoteEditState.Clean, edit.State);
		Assert.IsNull(edit.LastError);
		Assert.AreEqual(RemoteEditSaveOutcome.NothingToSave, await edit.SaveAsync(TestContext.CancellationToken), "and what was saved is not saved again");
		CollectionAssert.AreEqual(new[] { "run.sh" }, LocalNames(server.Root), "no temporary file is left on the server");
		CollectionAssert.AreEqual(new[] { "run.sh" }, WorkingNames(Path.GetDirectoryName(edit.LocalPath)!), "and none in the working folder");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Edits_that_follow_each_other_are_each_saved_without_a_conflict_with_the_one_before()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "v0");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		for (int version = 1; version <= 3; version++)
		{
			Edit(edit, $"v{version}");

			Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(TestContext.CancellationToken), $"save {version}");
			Assert.AreEqual($"v{version}", await File.ReadAllTextAsync(server.Path("doc.txt"), TestContext.CancellationToken));
		}

		Assert.AreEqual(RemoteEditState.Clean, edit.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_was_only_touched_is_not_a_change_and_nothing_is_sent()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "same");
		DateTime remoteTime = File.GetLastWriteTimeUtc(server.Path("doc.txt"));

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		// Saved again with the same content (some programs do), and only touched.
		File.WriteAllText(edit.LocalPath, "same");
		File.SetLastWriteTimeUtc(edit.LocalPath, DateTime.UtcNow.AddMinutes(5));

		Assert.AreEqual(RemoteEditState.Clean, await edit.RefreshAsync(TestContext.CancellationToken));
		Assert.AreEqual(RemoteEditSaveOutcome.NothingToSave, await edit.SaveAsync(TestContext.CancellationToken));
		Assert.AreEqual(remoteTime, File.GetLastWriteTimeUtc(server.Path("doc.txt")), "the server's file was not replaced");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_program_that_saves_by_replacing_the_file_is_noticed()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "before");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		// Write a new file next to it and move it over the old one, as many editors do.
		string replacement = Path.Combine(Path.GetDirectoryName(edit.LocalPath)!, "doc.txt.new");
		await File.WriteAllTextAsync(replacement, "after!", TestContext.CancellationToken);
		File.Move(replacement, edit.LocalPath, overwrite: true);

		Assert.AreEqual(RemoteEditState.Modified, await edit.RefreshAsync(TestContext.CancellationToken));
		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(TestContext.CancellationToken));
		Assert.AreEqual("after!", await File.ReadAllTextAsync(server.Path("doc.txt"), TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_change_made_on_the_server_meanwhile_is_not_overwritten_and_the_session_waits_for_a_decision()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		Edit(edit, "my change");
		ChangeOnServer(server, "doc.txt", "somebody else's change");

		Assert.AreEqual(RemoteEditSaveOutcome.Conflict, await edit.SaveAsync(TestContext.CancellationToken));
		Assert.AreEqual(RemoteEditState.Conflict, edit.State);
		Assert.AreEqual("somebody else's change", await File.ReadAllTextAsync(server.Path("doc.txt"), TestContext.CancellationToken), "nothing was replaced");
		Assert.AreEqual("my change", await File.ReadAllTextAsync(edit.LocalPath, TestContext.CancellationToken), "and my change is still there");
		CollectionAssert.AreEqual(new[] { "doc.txt" }, LocalNames(server.Root), "no temporary file is left on the server");

		// It stays so, and asks nothing of the server: even when the server's file would now match, the caller has not decided.
		Assert.AreEqual(RemoteEditSaveOutcome.Conflict, await edit.SaveAsync(TestContext.CancellationToken));
		Assert.AreEqual(RemoteEditState.Conflict, await edit.RefreshAsync(TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Resolving_a_conflict_by_overwriting_replaces_the_servers_file_and_goes_on_from_there()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		Edit(edit, "my change");
		ChangeOnServer(server, "doc.txt", "somebody else's change");
		Assert.AreEqual(RemoteEditSaveOutcome.Conflict, await edit.SaveAsync(TestContext.CancellationToken));

		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.ResolveConflictAsync(RemoteEditResolution.OverwriteRemote, TestContext.CancellationToken));

		Assert.AreEqual("my change", await File.ReadAllTextAsync(server.Path("doc.txt"), TestContext.CancellationToken));
		Assert.AreEqual(RemoteEditState.Clean, edit.State);

		Edit(edit, "my second change");
		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(TestContext.CancellationToken), "the version of the overwrite is the new baseline");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Overwriting_sends_the_working_copy_even_when_it_has_no_changes_of_its_own()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		// The conflict comes from a change that is then taken back in the working copy: it equals the baseline again, and the caller still asked to overwrite.
		Edit(edit, "my change");
		ChangeOnServer(server, "doc.txt", "somebody else's change");
		Assert.AreEqual(RemoteEditSaveOutcome.Conflict, await edit.SaveAsync(TestContext.CancellationToken));
		Edit(edit, "original");

		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.ResolveConflictAsync(RemoteEditResolution.OverwriteRemote, TestContext.CancellationToken));
		Assert.AreEqual("original", await File.ReadAllTextAsync(server.Path("doc.txt"), TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Resolving_a_conflict_by_taking_the_servers_version_drops_the_local_changes_and_goes_on_from_there()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		Edit(edit, "my change");
		ChangeOnServer(server, "doc.txt", "somebody else's change");
		Assert.AreEqual(RemoteEditSaveOutcome.Conflict, await edit.SaveAsync(TestContext.CancellationToken));

		Assert.AreEqual(RemoteEditSaveOutcome.NothingToSave, await edit.ResolveConflictAsync(RemoteEditResolution.TakeRemote, TestContext.CancellationToken));

		Assert.AreEqual("somebody else's change", await File.ReadAllTextAsync(edit.LocalPath, TestContext.CancellationToken));
		Assert.AreEqual(RemoteEditState.Clean, edit.State);
		Assert.AreEqual("somebody else's change", await File.ReadAllTextAsync(server.Path("doc.txt"), TestContext.CancellationToken), "the server was not touched");
		CollectionAssert.AreEqual(new[] { "doc.txt" }, WorkingNames(Path.GetDirectoryName(edit.LocalPath)!), "and the working folder has the one file");

		if (!OperatingSystem.IsWindows())
			Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(edit.LocalPath), "the new working copy is as private as the first one");

		File.SetLastWriteTimeUtc(edit.LocalPath, DateTime.UtcNow.AddMinutes(30));
		Assert.AreEqual(RemoteEditState.Clean, await edit.RefreshAsync(TestContext.CancellationToken), "a file that is only touched is still no change: their content is what is compared with now");

		Edit(edit, "built on theirs");
		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(TestContext.CancellationToken), "their version is the baseline now");
		Assert.AreEqual("built on theirs", await File.ReadAllTextAsync(server.Path("doc.txt"), TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_conflict_can_be_kept_as_a_copy_beside_the_original_and_a_copy_never_replaces_anything()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		Edit(edit, "my change");
		ChangeOnServer(server, "doc.txt", "somebody else's change");
		Assert.AreEqual(RemoteEditSaveOutcome.Conflict, await edit.SaveAsync(TestContext.CancellationToken));

		RemoteEntry copy = await edit.SaveCopyAsync(server.Remote("doc (mine).txt"), TestContext.CancellationToken);

		Assert.AreEqual(server.Remote("doc (mine).txt"), copy.FullPath);
		Assert.AreEqual("my change", await File.ReadAllTextAsync(server.Path("doc (mine).txt"), TestContext.CancellationToken));
		Assert.AreEqual("somebody else's change", await File.ReadAllTextAsync(server.Path("doc.txt"), TestContext.CancellationToken));
		Assert.AreEqual(RemoteEditState.Conflict, edit.State, "the session is where it was");
		CollectionAssert.AreEqual(new[] { "doc.txt" }, WorkingNames(Path.GetDirectoryName(edit.LocalPath)!), "and the copy that was sent is gone from the working folder");

		RemoteFileException refused = await Assert.ThrowsAsync<RemoteFileException>(() => edit.SaveCopyAsync(server.Remote("doc (mine).txt"), TestContext.CancellationToken));
		Assert.AreEqual(RemoteFailureReason.AlreadyExists, refused.Reason);
		CollectionAssert.AreEqual(new[] { "doc (mine).txt", "doc.txt" }, LocalNames(server.Root));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_removed_on_the_server_is_a_conflict_and_overwriting_puts_it_back()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		Edit(edit, "my change");
		File.Delete(server.Path("doc.txt"));

		Assert.AreEqual(RemoteEditSaveOutcome.Conflict, await edit.SaveAsync(TestContext.CancellationToken));
		Assert.IsFalse(File.Exists(server.Path("doc.txt")), "a save does not bring back what somebody removed");

		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.ResolveConflictAsync(RemoteEditResolution.OverwriteRemote, TestContext.CancellationToken));
		Assert.AreEqual("my change", await File.ReadAllTextAsync(server.Path("doc.txt"), TestContext.CancellationToken));
		Assert.AreEqual(RemoteEditState.Clean, edit.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_came_back_after_the_conflict_was_seen_is_not_overwritten_unseen()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		Edit(edit, "my change");
		File.Delete(server.Path("doc.txt"));
		Assert.AreEqual(RemoteEditSaveOutcome.Conflict, await edit.SaveAsync(TestContext.CancellationToken));

		// Somebody creates it again before the caller has decided: that is not what the conflict was about.
		await File.WriteAllTextAsync(server.Path("doc.txt"), "a new file", TestContext.CancellationToken);

		Assert.AreEqual(RemoteEditSaveOutcome.Conflict, await edit.ResolveConflictAsync(RemoteEditResolution.OverwriteRemote, TestContext.CancellationToken));
		Assert.AreEqual(RemoteEditState.Conflict, edit.State);
		Assert.AreEqual("a new file", await File.ReadAllTextAsync(server.Path("doc.txt"), TestContext.CancellationToken), "what nobody saw is not overwritten");

		// That is the file the session knows of now: the same decision goes through.
		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.ResolveConflictAsync(RemoteEditResolution.OverwriteRemote, TestContext.CancellationToken));
		Assert.AreEqual("my change", await File.ReadAllTextAsync(server.Path("doc.txt"), TestContext.CancellationToken));
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_changed_again_after_the_conflict_is_overwritten_only_once_somebody_has_looked_at_it(bool lookedAtIt)
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		Edit(edit, "my change");
		ChangeOnServer(server, "doc.txt", "first other change");
		Assert.AreEqual(RemoteEditSaveOutcome.Conflict, await edit.SaveAsync(TestContext.CancellationToken));

		ChangeOnServer(server, "doc.txt", "second other change, which is longer");

		if (lookedAtIt)
		{
			// The caller shows the user what is on the server now; what the user then decides is about that.
			RemoteEntry? shown = await edit.InspectRemoteAsync(TestContext.CancellationToken);

			Assert.IsNotNull(shown);
			Assert.AreEqual("second other change, which is longer".Length, shown.Size);
		}
		else
		{
			// Nobody looked: the decision was about the first change, and the second is not covered by it.
			Assert.AreEqual(RemoteEditSaveOutcome.Conflict, await edit.ResolveConflictAsync(RemoteEditResolution.OverwriteRemote, TestContext.CancellationToken));
			Assert.AreEqual("second other change, which is longer", await File.ReadAllTextAsync(server.Path("doc.txt"), TestContext.CancellationToken), "not overwritten");
			Assert.AreEqual(RemoteEditState.Conflict, edit.State);
		}

		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.ResolveConflictAsync(RemoteEditResolution.OverwriteRemote, TestContext.CancellationToken));
		Assert.AreEqual("my change", await File.ReadAllTextAsync(server.Path("doc.txt"), TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Looking_at_the_server_tells_what_is_there_and_nothing_when_the_file_is_gone()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		RemoteEntry? present = await edit.InspectRemoteAsync(TestContext.CancellationToken);
		Assert.IsNotNull(present);
		Assert.AreEqual(remote, present.FullPath);
		Assert.AreEqual(8, present.Size);
		Assert.AreEqual(RemoteEditState.Clean, edit.State, "looking changes nothing");

		File.Delete(server.Path("doc.txt"));
		Assert.IsNull(await edit.InspectRemoteAsync(TestContext.CancellationToken));
		Assert.AreEqual(RemoteEditState.Clean, edit.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Taking_the_servers_version_of_a_file_that_is_gone_fails_and_changes_nothing()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		Edit(edit, "my change");
		File.Delete(server.Path("doc.txt"));
		Assert.AreEqual(RemoteEditSaveOutcome.Conflict, await edit.SaveAsync(TestContext.CancellationToken));

		RemoteFileException failure = await Assert.ThrowsAsync<RemoteFileException>(() => edit.ResolveConflictAsync(RemoteEditResolution.TakeRemote, TestContext.CancellationToken));

		Assert.AreEqual(RemoteFailureReason.NotFound, failure.Reason);
		Assert.AreEqual(RemoteEditState.Conflict, edit.State);
		Assert.AreEqual("my change", await File.ReadAllTextAsync(edit.LocalPath, TestContext.CancellationToken), "the changes were not dropped for nothing");
		CollectionAssert.AreEqual(new[] { "doc.txt" }, WorkingNames(Path.GetDirectoryName(edit.LocalPath)!), "and no download is left behind");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Resolving_without_a_conflict_is_refused()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		await Assert.ThrowsAsync<InvalidOperationException>(() => edit.ResolveConflictAsync(RemoteEditResolution.OverwriteRemote, TestContext.CancellationToken));
		await Assert.ThrowsAsync<InvalidOperationException>(() => edit.ResolveConflictAsync(RemoteEditResolution.TakeRemote, TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_larger_than_the_limit_is_refused_before_anything_is_downloaded()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "big.bin", new string('x', 2_000));

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);

		RemoteEditException refused = await Assert.ThrowsAsync<RemoteEditException>(() => RemoteEditSession.OpenAsync(sftp, remote, Options(work, maxFileSize: 1_999), cancellationToken: TestContext.CancellationToken));
		Assert.AreEqual(RemoteEditFailure.TooLarge, refused.Reason);
		Assert.IsEmpty(LocalNames(work.Path), "nothing was created locally");

		// The limit is inclusive.
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work, maxFileSize: 2_000), cancellationToken: TestContext.CancellationToken);
		Assert.AreEqual(RemoteEditState.Clean, edit.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_a_missing_file_and_a_path_without_a_name_cannot_be_opened_for_editing_and_leave_nothing_behind()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		Directory.CreateDirectory(server.Path("folder"));

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);

		RemoteFileException folder = await Assert.ThrowsAsync<RemoteFileException>(() => RemoteEditSession.OpenAsync(sftp, server.Remote("folder"), Options(work), cancellationToken: TestContext.CancellationToken));
		Assert.AreEqual(RemoteFailureReason.NotAFile, folder.Reason);

		RemoteFileException missing = await Assert.ThrowsAsync<RemoteFileException>(() => RemoteEditSession.OpenAsync(sftp, server.Remote("missing.txt"), Options(work), cancellationToken: TestContext.CancellationToken));
		Assert.AreEqual(RemoteFailureReason.NotFound, missing.Reason);

		await Assert.ThrowsAsync<ArgumentException>(() => RemoteEditSession.OpenAsync(sftp, "/", Options(work), cancellationToken: TestContext.CancellationToken));

		Assert.IsEmpty(LocalNames(work.Path));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_changes_on_the_server_while_it_is_downloaded_is_not_taken_and_leaves_nothing_behind()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		SftpServer.WriteRandomFile(server.Path("moving.bin"), 16 * MiB, seed: 71);

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		int changed = 0;

		// Appended to when a quarter of it has arrived; the version that the working copy would be a copy of is gone by the time it is complete.
		SyncProgress<RemoteTransferProgress> progress = new(report =>
		{
			if (report.BytesTransferred < 4 * MiB || Interlocked.Exchange(ref changed, 1) is not 0)
				return;

			using (FileStream stream = new(server.Path("moving.bin"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
				stream.WriteByte(1);

			File.SetLastWriteTimeUtc(server.Path("moving.bin"), DateTime.UtcNow.AddMinutes(1));
		});

		RemoteEditException refused = await Assert.ThrowsAsync<RemoteEditException>(() => RemoteEditSession.OpenAsync(sftp, server.Remote("moving.bin"), Options(work), progress, TestContext.CancellationToken));

		Assert.AreEqual(RemoteEditFailure.ChangedWhileDownloading, refused.Reason);
		Assert.IsEmpty(LocalNames(work.Path));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_save_that_fails_keeps_the_changes_and_can_be_repeated()
	{
		if (OperatingSystem.IsWindows())
			Assert.Inconclusive("The folder is made read-only with Unix permissions.");

		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		Edit(edit, "my change");

		// A replacing save creates a new file in the folder, which the user may not do there.
		File.SetUnixFileMode(server.Root, UnixFileMode.UserRead | UnixFileMode.UserExecute);

		try
		{
			RemoteFileException failure = await Assert.ThrowsAsync<RemoteFileException>(() => edit.SaveAsync(TestContext.CancellationToken));

			Assert.AreEqual(RemoteFailureReason.PermissionDenied, failure.Reason);
			Assert.AreEqual(RemoteEditState.Modified, edit.State);
			Assert.AreSame(failure, edit.LastError);
			Assert.AreEqual("my change", await File.ReadAllTextAsync(edit.LocalPath, TestContext.CancellationToken), "the changes are where they were");
		}
		finally
		{
			File.SetUnixFileMode(server.Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}

		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(TestContext.CancellationToken));
		Assert.IsNull(edit.LastError, "a save that works clears the error");
		Assert.AreEqual("my change", await File.ReadAllTextAsync(server.Path("doc.txt"), TestContext.CancellationToken));
		CollectionAssert.AreEqual(new[] { "doc.txt" }, WorkingNames(Path.GetDirectoryName(edit.LocalPath)!), "no copy of the working file is left in the working folder");
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_starts_with_the_way_of_saving_that_the_options_say_and_can_be_switched(bool startInPlace)
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work, inPlace: startInPlace), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(startInPlace, edit.WritesInPlace);

		edit.SetWriteInPlace(!startInPlace);
		Assert.AreEqual(!startInPlace, edit.WritesInPlace);

		edit.SetWriteInPlace(startInPlace);
		Assert.AreEqual(startInPlace, edit.WritesInPlace);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_that_is_switched_to_writing_in_place_saves_into_a_folder_that_takes_no_new_file_and_can_be_switched_back()
	{
		if (OperatingSystem.IsWindows())
			Assert.Inconclusive("The folder is made read-only with Unix permissions.");

		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		Edit(edit, "my change");
		File.SetUnixFileMode(server.Root, UnixFileMode.UserRead | UnixFileMode.UserExecute);

		try
		{
			RemoteFileException refused = await Assert.ThrowsAsync<RemoteFileException>(() => edit.SaveAsync(TestContext.CancellationToken));
			Assert.AreEqual(RemoteFailureReason.PermissionDenied, refused.Reason, "a replacing save needs to create a file in the folder");

			edit.SetWriteInPlace(true);

			Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(TestContext.CancellationToken));
			Assert.AreEqual("my change", await File.ReadAllTextAsync(server.Path("doc.txt"), TestContext.CancellationToken));
			Assert.IsNull(edit.LastError);
			Assert.IsFalse(Directory.GetFiles(server.Root).Any(static file => Path.GetFileName(file).StartsWith(".filenq-", StringComparison.Ordinal)), "nothing was created next to the file");

			edit.SetWriteInPlace(false);
			Edit(edit, "another change");

			RemoteFileException refusedAgain = await Assert.ThrowsAsync<RemoteFileException>(() => edit.SaveAsync(TestContext.CancellationToken));
			Assert.AreEqual(RemoteFailureReason.PermissionDenied, refusedAgain.Reason, "the switch back took effect for the next save");
			Assert.AreEqual("my change", await File.ReadAllTextAsync(server.Path("doc.txt"), TestContext.CancellationToken), "and the server still has what was saved");
		}
		finally
		{
			File.SetUnixFileMode(server.Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_save_that_is_canceled_leaves_the_server_untouched_and_the_changes_in_place()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "big.bin", "original");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		byte[] big = new byte[24 * MiB];
		new Random(72).NextBytes(big);
		File.WriteAllBytes(edit.LocalPath, big);
		File.SetLastWriteTimeUtc(edit.LocalPath, DateTime.UtcNow.AddMinutes(1));

		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);

		// Canceled when the upload of the staged copy is a megabyte under way.
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => edit.SaveAsync(CancelEditAt(MiB, cancel), cancel.Token));

		Assert.AreEqual(RemoteEditState.Modified, edit.State);
		Assert.AreEqual("original", await File.ReadAllTextAsync(server.Path("big.bin"), TestContext.CancellationToken), "the old file is as it was");
		CollectionAssert.AreEqual(new[] { "big.bin" }, LocalNames(server.Root), "no temporary file is left on the server");
		CollectionAssert.AreEqual(new[] { "big.bin" }, WorkingNames(Path.GetDirectoryName(edit.LocalPath)!), "and the copy that was being sent is gone");

		// The next save works.
		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(TestContext.CancellationToken));
		CollectionAssert.AreEqual(Sha(big), SftpServer.Sha256(server.Path("big.bin")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_progress_of_a_save_is_reported()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		Edit(edit, "a longer text than before");
		List<RemoteTransferProgress> reports = [];

		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(new SyncProgress<RemoteTransferProgress>(reports.Add), TestContext.CancellationToken));

		Assert.IsNotEmpty(reports);
		Assert.AreEqual(25, reports[^1].BytesTransferred);
		Assert.AreEqual(25, reports[^1].TotalBytes);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_working_copy_that_keeps_changing_is_not_sent_and_the_save_can_be_repeated()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "growing.log", "start");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		byte[] big = new byte[48 * MiB];
		new Random(73).NextBytes(big);
		File.WriteAllBytes(edit.LocalPath, big);

		// A program that writes to the file all the time: a copy cannot be taken of it that is one version.
		using CancellationTokenSource writerStop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		Task writer = Task.Run(
			async () =>
			{
				while (!writerStop.IsCancellationRequested)
				{
					using (FileStream stream = new(edit.LocalPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
						stream.WriteByte(1);

					await Task.Delay(1, CancellationToken.None);
				}
			},
			CancellationToken.None);

		try
		{
			RemoteEditException failure = await Assert.ThrowsAsync<RemoteEditException>(() => edit.SaveAsync(TestContext.CancellationToken));

			Assert.AreEqual(RemoteEditFailure.WorkingCopyKeepsChanging, failure.Reason);
			Assert.AreEqual(RemoteEditState.Modified, edit.State, "it is known to differ from what the server has");
			Assert.AreEqual("start", await File.ReadAllTextAsync(server.Path("growing.log"), TestContext.CancellationToken), "nothing was sent");
			CollectionAssert.AreEqual(new[] { "growing.log" }, WorkingNames(Path.GetDirectoryName(edit.LocalPath)!), "and no partial copy is left");
		}
		finally
		{
			await writerStop.CancelAsync();
			await writer;
		}

		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(TestContext.CancellationToken), "when the program is done, the save works");
		Assert.AreEqual(new FileInfo(edit.LocalPath).Length, new FileInfo(server.Path("growing.log")).Length);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Saves_at_the_same_time_are_made_one_after_the_other()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		Edit(edit, "my change");

		RemoteEditSaveOutcome[] outcomes = await Task.WhenAll(edit.SaveAsync(TestContext.CancellationToken), edit.SaveAsync(TestContext.CancellationToken), edit.SaveAsync(TestContext.CancellationToken));

		Assert.AreEqual(1, outcomes.Count(static o => o is RemoteEditSaveOutcome.Saved), "one of them sent the change");
		Assert.AreEqual(2, outcomes.Count(static o => o is RemoteEditSaveOutcome.NothingToSave), "and the others found nothing left to send");
		Assert.AreEqual(RemoteEditState.Clean, edit.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_link_is_edited_through_to_the_file_behind_it_and_stays_a_link()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		Directory.CreateDirectory(server.Path("releases"));
		await File.WriteAllTextAsync(server.Path("releases/app.conf"), "old", TestContext.CancellationToken);
		File.CreateSymbolicLink(server.Path("app.conf"), "releases/app.conf");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, server.Remote("app.conf"), Options(work), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual("old", await File.ReadAllTextAsync(edit.LocalPath, TestContext.CancellationToken));

		Edit(edit, "new");
		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(TestContext.CancellationToken));

		Assert.AreEqual("releases/app.conf", new FileInfo(server.Path("app.conf")).LinkTarget, "the link is still a link to the same place");
		Assert.AreEqual("new", await File.ReadAllTextAsync(server.Path("releases/app.conf"), TestContext.CancellationToken));

		// A change at the target is seen as a change of the file, whatever the path it was opened by.
		Edit(edit, "newer");
		ChangeOnServer(server, "releases/app.conf", "changed behind the link");
		Assert.AreEqual(RemoteEditSaveOutcome.Conflict, await edit.SaveAsync(TestContext.CancellationToken));
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_hard_link_of_the_file_follows_a_save_only_when_it_is_written_in_place(bool writeInPlace)
	{
		if (OperatingSystem.IsWindows())
			Assert.Inconclusive("A hard link is made with the ln tool.");

		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "old");
		_ = await ManagedProcess.RunAsync("/bin/ln", [server.Path("doc.txt"), server.Path("hard.txt")], TimeSpan.FromSeconds(10));

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work, inPlace: writeInPlace), cancellationToken: TestContext.CancellationToken);

		Edit(edit, "new");
		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(TestContext.CancellationToken));

		Assert.AreEqual("new", await File.ReadAllTextAsync(server.Path("doc.txt"), TestContext.CancellationToken));
		Assert.AreEqual(writeInPlace ? "new" : "old", await File.ReadAllTextAsync(server.Path("hard.txt"), TestContext.CancellationToken), writeInPlace ? "the same file was written" : "a new file took the name; the hard link still has the old one");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Closing_with_unsaved_changes_is_refused_and_keeps_the_folder_until_the_changes_are_dropped()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);
		string folder = Path.GetDirectoryName(edit.LocalPath)!;

		Edit(edit, "unsaved");

		Assert.IsFalse(await edit.CloseAsync(cancellationToken: TestContext.CancellationToken));
		Assert.IsTrue(Directory.Exists(folder));
		Assert.AreNotEqual(RemoteEditState.Closed, edit.State);

		Assert.IsTrue(await edit.CloseAsync(discardChanges: true, TestContext.CancellationToken));
		Assert.IsFalse(Directory.Exists(folder));
		Assert.AreEqual(RemoteEditState.Closed, edit.State);
		Assert.IsTrue(await edit.CloseAsync(cancellationToken: TestContext.CancellationToken), "closing twice is fine");

		await Assert.ThrowsAsync<ObjectDisposedException>(() => edit.SaveAsync(TestContext.CancellationToken));
		await Assert.ThrowsAsync<ObjectDisposedException>(() => edit.RefreshAsync(TestContext.CancellationToken));
		await Assert.ThrowsAsync<ObjectDisposedException>(() => edit.InspectRemoteAsync(TestContext.CancellationToken));
		await Assert.ThrowsAsync<ObjectDisposedException>(() => edit.ResolveConflictAsync(RemoteEditResolution.OverwriteRemote, TestContext.CancellationToken));
		await Assert.ThrowsAsync<ObjectDisposedException>(() => edit.SaveCopyAsync(server.Remote("copy.txt"), TestContext.CancellationToken));
		Assert.AreEqual("original", await File.ReadAllTextAsync(server.Path("doc.txt"), TestContext.CancellationToken));
		CollectionAssert.AreEqual(new[] { "doc.txt" }, LocalNames(server.Root), "none of them touched the server");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_in_conflict_is_not_closed_without_the_say_of_the_caller()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		Edit(edit, "my change");
		ChangeOnServer(server, "doc.txt", "somebody else's change");
		Assert.AreEqual(RemoteEditSaveOutcome.Conflict, await edit.SaveAsync(TestContext.CancellationToken));

		Assert.IsFalse(await edit.CloseAsync(cancellationToken: TestContext.CancellationToken));
		Assert.IsTrue(File.Exists(edit.LocalPath), "the working copy is still there");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Disposing_removes_the_folder_of_a_clean_session_and_keeps_the_one_with_unsaved_changes()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string clean = Seed(server, "clean.txt", "c");
		string changed = Seed(server, "changed.txt", "x");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		RemoteEditSession first = await RemoteEditSession.OpenAsync(sftp, clean, Options(work), cancellationToken: TestContext.CancellationToken);
		RemoteEditSession second = await RemoteEditSession.OpenAsync(sftp, changed, Options(work), cancellationToken: TestContext.CancellationToken);
		string firstFolder = Path.GetDirectoryName(first.LocalPath)!;
		string secondFolder = Path.GetDirectoryName(second.LocalPath)!;

		Edit(second, "unsaved work");

		await first.DisposeAsync();
		await second.DisposeAsync();

		Assert.IsFalse(Directory.Exists(firstFolder), "nothing to lose: removed");
		Assert.IsTrue(Directory.Exists(secondFolder), "unsaved work is never removed by a dispose");
		Assert.AreEqual("unsaved work", await File.ReadAllTextAsync(Path.Combine(secondFolder, "changed.txt"), TestContext.CancellationToken));
		Assert.AreEqual(RemoteEditState.Closed, second.State, "the session itself is over");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_working_copy_that_is_gone_has_nothing_to_lose_and_cannot_be_saved()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);
		string folder = Path.GetDirectoryName(edit.LocalPath)!;

		File.Delete(edit.LocalPath);

		await Assert.ThrowsAsync<FileNotFoundException>(() => edit.SaveAsync(TestContext.CancellationToken));
		await Assert.ThrowsAsync<FileNotFoundException>(() => edit.RefreshAsync(TestContext.CancellationToken));
		Assert.AreEqual("original", await File.ReadAllTextAsync(server.Path("doc.txt"), TestContext.CancellationToken), "a deleted working copy does not delete the file on the server");

		Assert.IsTrue(await edit.CloseAsync(cancellationToken: TestContext.CancellationToken));
		Assert.IsFalse(Directory.Exists(folder));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_save_through_a_session_that_was_closed_fails_and_keeps_the_changes()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "original");

		SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		Edit(edit, "my change");
		await sftp.DisposeAsync();

		await Assert.ThrowsAsync<ObjectDisposedException>(() => edit.SaveAsync(TestContext.CancellationToken));

		Assert.AreEqual(RemoteEditState.Modified, edit.State);
		Assert.IsInstanceOfType<ObjectDisposedException>(edit.LastError);
		Assert.AreEqual("my change", await File.ReadAllTextAsync(edit.LocalPath, TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Opening_gives_the_working_copy_the_modified_time_of_the_remote_file()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "dated.txt", "content");
		DateTime remoteTime = new(2020, 5, 17, 10, 30, 15, DateTimeKind.Utc);
		File.SetLastWriteTimeUtc(server.Path("dated.txt"), remoteTime);

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(remoteTime, File.GetLastWriteTimeUtc(edit.LocalPath), "the user sees the date of the file, not the day it was opened");
		Assert.AreEqual(RemoteEditState.Clean, await edit.RefreshAsync(TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_copy_of_a_working_copy_without_changes_is_saved_too()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		RemoteEntry copy = await edit.SaveCopyAsync(server.Remote("doc copy.txt"), TestContext.CancellationToken);

		Assert.AreEqual(8, copy.Size);
		Assert.AreEqual("original", await File.ReadAllTextAsync(server.Path("doc copy.txt"), TestContext.CancellationToken));
		Assert.AreEqual(RemoteEditState.Clean, edit.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_working_copy_that_stops_changing_is_saved_by_a_later_attempt()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "growing.log", "start");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		byte[] big = new byte[64 * MiB];
		new Random(74).NextBytes(big);
		File.WriteAllBytes(edit.LocalPath, big);

		// A program that writes for a moment: the first copy is torn by it, a later one is not.
		Task writer = Task.Run(
			async () =>
			{
				long end = Stopwatch.GetTimestamp() + (Stopwatch.Frequency / 8);

				while (Stopwatch.GetTimestamp() < end)
				{
					using (FileStream stream = new(edit.LocalPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
						stream.WriteByte(1);

					await Task.Delay(1, CancellationToken.None);
				}
			},
			CancellationToken.None);

		RemoteEditSaveOutcome outcome = await edit.SaveAsync(TestContext.CancellationToken);
		await writer;

		Assert.AreEqual(RemoteEditSaveOutcome.Saved, outcome);
		Assert.AreEqual(RemoteEditState.Clean, edit.State);
		CollectionAssert.AreEqual(SftpServer.Sha256(edit.LocalPath), SftpServer.Sha256(server.Path("growing.log")), "what the server has is one whole version of the working copy");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_was_saved_and_only_touched_afterwards_is_clean()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		Edit(edit, "saved text");
		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(TestContext.CancellationToken));

		File.SetLastWriteTimeUtc(edit.LocalPath, DateTime.UtcNow.AddMinutes(30));

		Assert.AreEqual(RemoteEditState.Clean, await edit.RefreshAsync(TestContext.CancellationToken), "what was saved is the content to compare with from now on");
		Assert.AreEqual(RemoteEditSaveOutcome.NothingToSave, await edit.SaveAsync(TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_change_made_while_a_save_is_under_way_is_not_lost_from_the_state_and_goes_with_the_next_save()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		Edit(edit, "first version of the text");
		int written = 0;

		SyncProgress<RemoteTransferProgress> progress = new(_ =>
		{
			if (Interlocked.Exchange(ref written, 1) is 0)
				Edit(edit, "second version, written during the save");
		});

		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(progress, TestContext.CancellationToken));

		Assert.AreEqual("first version of the text", await File.ReadAllTextAsync(server.Path("doc.txt"), TestContext.CancellationToken), "what was sent is the copy that was taken, not what the program wrote meanwhile");
		Assert.AreEqual(RemoteEditState.Modified, edit.State, "and the later change is known");

		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(TestContext.CancellationToken));
		Assert.AreEqual("second version, written during the save", await File.ReadAllTextAsync(server.Path("doc.txt"), TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_copy_that_is_sent_is_as_private_as_the_working_copy_and_is_in_the_folder_of_the_session()
	{
		if (OperatingSystem.IsWindows())
			Assert.Inconclusive("Unix permissions.");

		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "secret.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);
		string folder = Path.GetDirectoryName(edit.LocalPath)!;

		Edit(edit, "changed");

		List<UnixFileMode> modes = [];

		SyncProgress<RemoteTransferProgress> progress = new(_ =>
		{
			foreach (string path in Directory.EnumerateFiles(folder, ".stage-*"))
				modes.Add(File.GetUnixFileMode(path));
		});

		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(progress, TestContext.CancellationToken));

		Assert.IsNotEmpty(modes, "the copy was in the folder of the session while it was sent");
		Assert.IsTrue(modes.All(static mode => mode == (UnixFileMode.UserRead | UnixFileMode.UserWrite)), "and nobody but the user could read it");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_long_name_is_cut_so_that_the_whole_path_stays_within_what_windows_programs_take()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string longName = new string('n', 200) + ".txt";
		string remote = Seed(server, longName, "original");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		Assert.IsLessThanOrEqualTo(240, edit.LocalPath.Length, "the path of the working copy");
		Assert.IsGreaterThanOrEqualTo(100, Path.GetFileName(edit.LocalPath).Length, "a long name is cut as little as the folder requires");
		Assert.EndsWith(".txt", edit.LocalPath, "the extension decides which program opens it");

		Edit(edit, "changed");
		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(TestContext.CancellationToken));

		CollectionAssert.AreEqual(new[] { longName }, LocalNames(server.Root), "it is saved under its own name");
		Assert.AreEqual("changed", await File.ReadAllTextAsync(server.Path(longName), TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Reverting_the_changes_makes_the_save_a_no_op_and_the_session_clean()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "original");
		DateTime remoteTime = File.GetLastWriteTimeUtc(server.Path("doc.txt"));

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		Edit(edit, "changed");
		Assert.AreEqual(RemoteEditState.Modified, await edit.RefreshAsync(TestContext.CancellationToken));

		Edit(edit, "original");

		Assert.AreEqual(RemoteEditSaveOutcome.NothingToSave, await edit.SaveAsync(TestContext.CancellationToken));
		Assert.AreEqual(RemoteEditState.Clean, edit.State);
		Assert.AreEqual(remoteTime, File.GetLastWriteTimeUtc(server.Path("doc.txt")), "nothing was sent");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_servers_version_that_changes_while_it_is_taken_is_not_taken()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		SftpServer.WriteRandomFile(server.Path("big.bin"), 16 * MiB, seed: 75);

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, server.Remote("big.bin"), Options(work), cancellationToken: TestContext.CancellationToken);

		File.WriteAllText(edit.LocalPath, "mine");
		File.SetLastWriteTimeUtc(edit.LocalPath, DateTime.UtcNow.AddMinutes(1));
		_ = SftpServer.WriteRandomFile(server.Path("big.bin"), 16 * MiB, seed: 76);
		File.SetLastWriteTimeUtc(server.Path("big.bin"), DateTime.UtcNow.AddMinutes(10));
		Assert.AreEqual(RemoteEditSaveOutcome.Conflict, await edit.SaveAsync(TestContext.CancellationToken));

		int changed = 0;

		SyncProgress<RemoteTransferProgress> progress = new(report =>
		{
			if (report.BytesTransferred < 4 * MiB || Interlocked.Exchange(ref changed, 1) is not 0)
				return;

			using (FileStream stream = new(server.Path("big.bin"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
				stream.WriteByte(1);

			File.SetLastWriteTimeUtc(server.Path("big.bin"), DateTime.UtcNow.AddMinutes(20));
		});

		RemoteEditException refused = await Assert.ThrowsAsync<RemoteEditException>(() => edit.ResolveConflictAsync(RemoteEditResolution.TakeRemote, progress, TestContext.CancellationToken));

		Assert.AreEqual(RemoteEditFailure.ChangedWhileDownloading, refused.Reason);
		Assert.AreEqual(RemoteEditState.Conflict, edit.State);
		Assert.AreEqual("mine", await File.ReadAllTextAsync(edit.LocalPath, TestContext.CancellationToken), "the working copy is as it was");
		CollectionAssert.AreEqual(new[] { "big.bin" }, WorkingNames(Path.GetDirectoryName(edit.LocalPath)!), "and nothing of the download is left");
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_failure_is_forgotten_when_the_next_attempt_ends_in_a_conflict_or_has_nothing_left_to_save(bool serverChanged)
	{
		if (OperatingSystem.IsWindows())
			Assert.Inconclusive("The folder is made read-only with Unix permissions.");

		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		Edit(edit, "my change");
		File.SetUnixFileMode(server.Root, UnixFileMode.UserRead | UnixFileMode.UserExecute);

		try
		{
			_ = await Assert.ThrowsAsync<RemoteFileException>(() => edit.SaveAsync(TestContext.CancellationToken));
			Assert.IsNotNull(edit.LastError);
		}
		finally
		{
			File.SetUnixFileMode(server.Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}

		if (serverChanged)
		{
			ChangeOnServer(server, "doc.txt", "somebody else's change");
			Assert.AreEqual(RemoteEditSaveOutcome.Conflict, await edit.SaveAsync(TestContext.CancellationToken));
		}
		else
		{
			Edit(edit, "original");
			Assert.AreEqual(RemoteEditSaveOutcome.NothingToSave, await edit.SaveAsync(TestContext.CancellationToken));
		}

		Assert.IsNull(edit.LastError, "the failure belongs to a save that is not what stands now");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Refreshing_takes_a_newer_version_of_the_server_into_a_clean_working_copy_once()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		Assert.IsFalse(await edit.RefreshFromServerAsync(cancellationToken: TestContext.CancellationToken), "the server has the version that was downloaded");

		ChangeOnServer(server, "doc.txt", "somebody else's change");

		Assert.IsTrue(await edit.RefreshFromServerAsync(cancellationToken: TestContext.CancellationToken));
		Assert.AreEqual("somebody else's change", await File.ReadAllTextAsync(edit.LocalPath, TestContext.CancellationToken));
		Assert.AreEqual(RemoteEditState.Clean, edit.State);
		Assert.IsFalse(await edit.RefreshFromServerAsync(cancellationToken: TestContext.CancellationToken), "it is the baseline now");
		CollectionAssert.AreEqual(new[] { "doc.txt" }, WorkingNames(Path.GetDirectoryName(edit.LocalPath)!), "nothing is left in the working folder");

		Edit(edit, "built on theirs");
		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(TestContext.CancellationToken), "a save after a refresh is no conflict");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Refreshing_never_touches_a_working_copy_that_has_changes_or_is_in_conflict()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		Edit(edit, "my change");
		ChangeOnServer(server, "doc.txt", "somebody else's change");

		Assert.IsFalse(await edit.RefreshFromServerAsync(cancellationToken: TestContext.CancellationToken), "unsaved changes are not replaced");
		Assert.AreEqual("my change", await File.ReadAllTextAsync(edit.LocalPath, TestContext.CancellationToken));

		Assert.AreEqual(RemoteEditSaveOutcome.Conflict, await edit.SaveAsync(TestContext.CancellationToken));
		Assert.IsFalse(await edit.RefreshFromServerAsync(cancellationToken: TestContext.CancellationToken), "a conflict waits for a decision");
		Assert.AreEqual("my change", await File.ReadAllTextAsync(edit.LocalPath, TestContext.CancellationToken));
		Assert.AreEqual(RemoteEditState.Conflict, edit.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Refreshing_leaves_the_working_copy_alone_when_the_file_is_gone_from_the_server()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		File.Delete(server.Path("doc.txt"));

		Assert.IsFalse(await edit.RefreshFromServerAsync(cancellationToken: TestContext.CancellationToken));
		Assert.AreEqual("original", await File.ReadAllTextAsync(edit.LocalPath, TestContext.CancellationToken));
		Assert.AreEqual(RemoteEditState.Clean, edit.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_goes_on_with_another_connection_when_the_one_it_was_opened_with_is_gone()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession first = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(first, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		await first.DisposeAsync();
		Edit(edit, "after the connection was gone");

		await using SftpSession second = await server.ConnectAsync(TestContext.CancellationToken);
		await edit.UseSessionAsync(second, TestContext.CancellationToken);

		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.SaveAsync(TestContext.CancellationToken));
		Assert.AreEqual("after the connection was gone", await File.ReadAllTextAsync(server.Path("doc.txt"), TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_that_was_closed_takes_no_other_connection_and_none_can_be_null()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory work = new("filenq-edit");
		string remote = Seed(server, "doc.txt", "original");

		await using SftpSession sftp = await server.ConnectAsync(TestContext.CancellationToken);
		await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(sftp, remote, Options(work), cancellationToken: TestContext.CancellationToken);

		await Assert.ThrowsAsync<ArgumentNullException>(async () => await edit.UseSessionAsync(null!, TestContext.CancellationToken));

		Assert.IsTrue(await edit.CloseAsync(cancellationToken: TestContext.CancellationToken));

		await Assert.ThrowsAsync<ObjectDisposedException>(async () => await edit.UseSessionAsync(sftp, TestContext.CancellationToken));
		await Assert.ThrowsAsync<ObjectDisposedException>(async () => await edit.RefreshFromServerAsync(cancellationToken: TestContext.CancellationToken));
	}

	[TestMethod]
	public void Options_that_make_no_sense_are_refused()
	{
		Assert.Throws<ArgumentException>(() => new RemoteEditOptions { WorkFolder = " " }.Validate());
		Assert.Throws<ArgumentOutOfRangeException>(() => new RemoteEditOptions { WorkFolder = "x", MaxFileSize = 0 }.Validate());
	}

	private static RemoteEditOptions Options(TempDirectory work, bool inPlace = false, long maxFileSize = 64 * MiB)
		=> new() { WorkFolder = work.Path, WriteInPlace = inPlace, MaxFileSize = maxFileSize };

	/// <summary>Creates a file on the server and returns the remote path of it.</summary>
	private static string Seed(SftpServer server, string name, string content, UnixFileMode? mode = null)
	{
		File.WriteAllText(server.Path(name), content);

		if (mode is { } bits && !OperatingSystem.IsWindows())
			File.SetUnixFileMode(server.Path(name), bits);

		return server.Remote(name);
	}

	/// <summary>What a program does when it saves: new content and a later modification time (the time is set so that two saves in a row cannot get the same).</summary>
	private static void Edit(RemoteEditSession edit, string content)
	{
		File.WriteAllText(edit.LocalPath, content);
		File.SetLastWriteTimeUtc(edit.LocalPath, File.GetLastWriteTimeUtc(edit.LocalPath).AddSeconds(5));
	}

	/// <summary>What somebody else does to the file on the server: new content and another modification time, to the second.</summary>
	private static void ChangeOnServer(SftpServer server, string name, string content)
	{
		File.WriteAllText(server.Path(name), content);
		File.SetLastWriteTimeUtc(server.Path(name), DateTime.UtcNow.AddMinutes(10));
	}

	private static DateTime Seconds(DateTime time)
		=> new(time.Ticks - (time.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);

	private static byte[] Sha(byte[] data)
		=> System.Security.Cryptography.SHA256.HashData(data);
}
