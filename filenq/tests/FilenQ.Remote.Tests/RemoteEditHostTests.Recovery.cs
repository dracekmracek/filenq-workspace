// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text.Json.Nodes;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.RemoteFiles;
using FilenQ.Sftp;
using FilenQ.TestSupport;

namespace FilenQ.Remote.Tests;

// What a run of the application leaves for the next one: changes that were not sent. The host of the next run finds them, and takes them up again with the rules of any other edit.
// A run that ended is a host that was disposed with changes in a working copy; a crash differs only in that the lock is let go of by the system instead of by the session.
public sealed partial class RemoteEditHostTests
{
	private const string ChangedContent = "changed in a program";

	private static string FolderOf(RemoteEdit edit)
		=> Path.GetDirectoryName(edit.LocalPath)!;

	/// <summary>Opens the file in the first host, changes the working copy the way a program does, and ends the run. Returns the folder that is left.</summary>
	private async Task<string> EndFirstRunWithChangesAsync(Edits edits, string remote, string content = ChangedContent)
	{
		RemoteEdit edit = await edits.Host.OpenAsync(edits.Target, remote, cancellationToken: Token);
		string folder = FolderOf(edit);

		Edit(edit, content);
		await edits.Host.DisposeAsync();

		return folder;
	}

	private static string JournalOf(string folder)
		=> Path.Combine(folder, ".filenq-edit.json");

	/// <summary>Writes another note about the login into the journal, as it would have been if the file had been opened for another login (or by a program that makes none).</summary>
	private static void SetContext(string folder, string context)
	{
		JsonObject journal = JsonNode.Parse(File.ReadAllText(JournalOf(folder)))!.AsObject();
		journal["context"] = context;
		File.WriteAllText(JournalOf(folder), journal.ToJsonString());
	}

	/// <summary>
	/// A copy of the folder of an edit, as a crash leaves it: the working copy and the journal as they are, and a lock that nobody holds (a lock that is held cannot be
	/// copied, and a copy of it would hold nothing).
	/// </summary>
	private static string CopyAsALeftover(string folder)
	{
		string copy = Path.Combine(Path.GetDirectoryName(folder)!, Guid.NewGuid().ToString("N")[..12]);
		_ = Directory.CreateDirectory(copy);

		foreach (string file in Directory.GetFiles(folder))
		{
			string name = Path.GetFileName(file);

			if (name is ".filenq-edit.lock")
				File.WriteAllBytes(Path.Combine(copy, name), []);
			else
				File.Copy(file, Path.Combine(copy, name));
		}

		return copy;
	}

	// ---- Finding and taking up ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Changes_that_a_run_ended_without_sending_are_found_by_the_next_run_and_sent_by_it()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		string remote = edits.Seed("doc.txt", "original");
		string folder = await EndFirstRunWithChangesAsync(edits, remote);
		int leases = edits.LeaseAttempts;

		RemoteEditHost next = edits.NextRun();
		RemoteEditLeftover leftover = Assert.ContainsSingle(await next.FindLeftoversAsync(Token));

		Assert.AreEqual(RemoteEditLeftoverKind.Unsent, leftover.Kind);
		Assert.AreEqual(folder, leftover.Folder);
		Assert.AreEqual(remote, leftover.RemotePath);
		Assert.AreEqual(edits.Target.ToServerUrl().ToString(), leftover.Context, "the note that says which login the file belongs to");
		Assert.AreEqual(leases, edits.LeaseAttempts, "looking asks no server");

		RemoteEdit recovered = await next.RecoverAsync(leftover, edits.Target, Token);

		Assert.AreEqual(leases, edits.LeaseAttempts, "and neither does taking the changes up");
		Assert.AreEqual(remote, recovered.RemotePath);
		Assert.AreEqual(leftover.LocalPath, recovered.LocalPath);
		Assert.AreEqual(RemoteEditState.Modified, recovered.State);
		Assert.IsTrue(recovered.HasUnsavedChanges);
		Assert.AreSame(recovered, next.Edits.Single());
		Assert.AreEqual(RemoteEditChange.Opened, edits.Changes[^1], "it is told like an edit that was opened");
		Assert.AreEqual("original", ServerContent(edits, "doc.txt"));

		await edits.RestAndTickAsync(next, Token);

		Assert.AreEqual(ChangedContent, ServerContent(edits, "doc.txt"));
		Assert.AreEqual(RemoteEditState.Clean, recovered.State);
		Assert.AreEqual(leases + 1, edits.LeaseAttempts, "the save asked for the connection, as every save does");
		Assert.AreEqual(RemoteEditChange.Saved, edits.Changes[^1]);
		CollectionAssert.AreEqual(new[] { RemoteEditChange.Opened, RemoteEditChange.Opened, RemoteEditChange.Saved }, edits.Changes);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_somebody_else_changed_meanwhile_is_a_conflict_for_the_next_run_as_it_was_for_the_one_that_ended()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		string remote = edits.Seed("doc.txt", "original");
		_ = await EndFirstRunWithChangesAsync(edits, remote);
		ChangeOnServer(edits, "doc.txt", "theirs");

		RemoteEditHost next = edits.NextRun();
		RemoteEdit recovered = await next.RecoverAsync(Assert.ContainsSingle(await next.FindLeftoversAsync(Token)), edits.Target, Token);

		await edits.RestAndTickAsync(next, Token);

		Assert.AreEqual(RemoteEditState.Conflict, recovered.State);
		Assert.AreEqual("theirs", ServerContent(edits, "doc.txt"), "never over what somebody else did");
		Assert.AreEqual(ChangedContent, await File.ReadAllTextAsync(recovered.LocalPath, Token), "and the changes are kept");
		CollectionAssert.AreEqual(new[] { RemoteEditChange.Opened, RemoteEditChange.Opened, RemoteEditChange.Conflict }, edits.Changes);

		Assert.IsNotNull(await recovered.InspectRemoteAsync(Token), "the person is shown what the server has");
		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await recovered.ResolveConflictAsync(RemoteEditResolution.OverwriteRemote, Token));

		Assert.AreEqual(ChangedContent, ServerContent(edits, "doc.txt"));
		Assert.AreEqual(RemoteEditState.Clean, recovered.State);
		Assert.AreEqual(RemoteEditChange.Resolved, edits.Changes[^1]);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_conflict_of_the_next_run_can_be_decided_by_taking_the_servers_version_which_then_lets_the_folder_go()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		string folder = await EndFirstRunWithChangesAsync(edits, edits.Seed("doc.txt", "original"));
		ChangeOnServer(edits, "doc.txt", "theirs");

		RemoteEditHost next = edits.NextRun();
		RemoteEdit recovered = await next.RecoverAsync(Assert.ContainsSingle(await next.FindLeftoversAsync(Token)), edits.Target, Token);

		await edits.RestAndTickAsync(next, Token);
		Assert.AreEqual(RemoteEditState.Conflict, recovered.State);

		RemoteEntry copy = await recovered.SaveCopyAsync(edits.RemotePath("doc (mine).txt"), Token);

		Assert.AreEqual("doc (mine).txt", copy.Name);
		Assert.AreEqual(ChangedContent, ServerContent(edits, "doc (mine).txt"), "what was changed is kept as a copy first");
		Assert.AreEqual(RemoteEditSaveOutcome.NothingToSave, await recovered.ResolveConflictAsync(RemoteEditResolution.TakeRemote, Token));
		Assert.AreEqual("theirs", await File.ReadAllTextAsync(recovered.LocalPath, Token));
		Assert.AreEqual(RemoteEditState.Clean, recovered.State);

		Assert.IsTrue(await recovered.CloseAsync(cancellationToken: Token), "nothing is left to keep");
		Assert.IsFalse(Directory.Exists(folder));
		Assert.IsEmpty(Directory.GetFileSystemEntries(edits.Work.Path));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_recovered_edit_is_what_opening_the_file_again_finds_and_what_it_holds_is_never_replaced()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		string remote = edits.Seed("doc.txt", "original");
		_ = await EndFirstRunWithChangesAsync(edits, remote);

		RemoteEditHost next = edits.NextRun();
		RemoteEdit recovered = await next.RecoverAsync(Assert.ContainsSingle(await next.FindLeftoversAsync(Token)), edits.Target, Token);
		ChangeOnServer(edits, "doc.txt", "theirs");

		RemoteEdit again = await next.OpenAsync(edits.Target, remote, cancellationToken: Token);

		Assert.AreSame(recovered, again);
		Assert.AreEqual(ChangedContent, await File.ReadAllTextAsync(again.LocalPath, Token), "the changes of the person are not replaced by the server's file");
		Assert.AreEqual(2, edits.Changes.Count(change => change is RemoteEditChange.Opened), "and nothing is told again");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Two_files_that_a_run_ended_with_are_two_edits_of_the_next_run_and_each_is_sent_to_its_own_file()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		RemoteEdit a = await edits.Host.OpenAsync(edits.Target, edits.Seed("a.txt", "a"), cancellationToken: Token);
		RemoteEdit b = await edits.Host.OpenAsync(edits.Target, edits.Seed("b.txt", "b"), cancellationToken: Token);
		RemoteEdit untouched = await edits.Host.OpenAsync(edits.Target, edits.Seed("untouched.txt", "u"), cancellationToken: Token);
		Edit(a, "a2");
		Edit(b, "b2");
		await edits.Host.DisposeAsync();

		RemoteEditHost next = edits.NextRun();
		IReadOnlyList<RemoteEditLeftover> found = await next.FindLeftoversAsync(Token);

		Assert.HasCount(2, found, "the copy without changes went with the run");
		Assert.IsFalse(Directory.Exists(FolderOf(untouched)));
		CollectionAssert.AreEquivalent(new[] { edits.RemotePath("a.txt"), edits.RemotePath("b.txt") }, found.Select(leftover => leftover.RemotePath).ToArray());

		foreach (RemoteEditLeftover leftover in found)
			_ = await next.RecoverAsync(leftover, edits.Target, Token);

		Assert.HasCount(2, next.Edits);

		await edits.RestAndTickAsync(next, Token);

		Assert.AreEqual("a2", ServerContent(edits, "a.txt"));
		Assert.AreEqual("b2", ServerContent(edits, "b.txt"));
		Assert.AreEqual("u", ServerContent(edits, "untouched.txt"));
		Assert.AreEqual(2, edits.Changes.Count(change => change is RemoteEditChange.Saved));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_without_changes_is_taken_up_clean_and_what_a_program_that_is_still_open_saves_into_it_later_is_sent()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		RemoteEdit edit = await edits.Host.OpenAsync(edits.Target, edits.Seed("doc.txt", "original"), cancellationToken: Token);
		string leftFolder = CopyAsALeftover(FolderOf(edit));
		await edits.Host.DisposeAsync();

		RemoteEditHost next = edits.NextRun();
		RemoteEditLeftover leftover = Assert.ContainsSingle(await next.FindLeftoversAsync(Token));

		Assert.AreEqual(RemoteEditLeftoverKind.Unchanged, leftover.Kind);
		Assert.AreEqual(leftFolder, leftover.Folder);

		RemoteEdit recovered = await next.RecoverAsync(leftover, edits.Target, Token);

		Assert.AreEqual(RemoteEditState.Clean, recovered.State);
		await edits.RestAndTickAsync(next, Token);
		Assert.AreEqual("original", ServerContent(edits, "doc.txt"));
		CollectionAssert.AreEqual(new[] { RemoteEditChange.Opened, RemoteEditChange.Opened }, edits.Changes, "nothing is sent for a copy that did not change");

		// The program that was started before the application ended saves now.
		Edit(recovered, "saved by the program that was left open");
		await edits.RestAndTickAsync(next, Token);

		Assert.AreEqual("saved by the program that was left open", ServerContent(edits, "doc.txt"));
		Assert.AreEqual(RemoteEditChange.Saved, edits.Changes[^1]);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_recovered_edit_that_is_sent_is_closed_like_any_other_and_takes_its_folder_with_it()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		string folder = await EndFirstRunWithChangesAsync(edits, edits.Seed("doc.txt", "original"));

		RemoteEditHost next = edits.NextRun();
		RemoteEdit recovered = await next.RecoverAsync(Assert.ContainsSingle(await next.FindLeftoversAsync(Token)), edits.Target, Token);

		Assert.IsFalse(await recovered.CloseAsync(cancellationToken: Token), "the changes are not on the server");
		Assert.IsTrue(Directory.Exists(folder));

		Assert.AreEqual(RemoteEditSaveOutcome.Saved, await recovered.SaveAsync(Token));
		Assert.AreEqual(ChangedContent, ServerContent(edits, "doc.txt"));
		Assert.IsTrue(await recovered.CloseAsync(cancellationToken: Token));
		Assert.IsEmpty(Directory.GetFileSystemEntries(edits.Work.Path), "the copy, the journal and the lock are gone");
		Assert.IsEmpty(await next.FindLeftoversAsync(Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Flushing_at_the_end_sends_what_a_recovered_edit_still_holds()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		_ = await EndFirstRunWithChangesAsync(edits, edits.Seed("doc.txt", "original"));

		RemoteEditHost next = edits.NextRun();
		RemoteEdit recovered = await next.RecoverAsync(Assert.ContainsSingle(await next.FindLeftoversAsync(Token)), edits.Target, Token);

		Assert.IsEmpty(await next.FlushAsync(Token));

		Assert.AreEqual(ChangedContent, ServerContent(edits, "doc.txt"));
		Assert.AreEqual(RemoteEditState.Clean, recovered.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Changes_that_a_run_could_not_send_are_there_for_the_run_after_it()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		string remote = edits.Seed("doc.txt", "original");
		string folder = await EndFirstRunWithChangesAsync(edits, remote);

		RemoteEditHost second = edits.NextRun();
		RemoteEdit taken = await second.RecoverAsync(Assert.ContainsSingle(await second.FindLeftoversAsync(Token)), edits.Target, Token);

		edits.LeaseFailure = new IOException("The server is away.");
		await edits.RestAndTickAsync(second, Token);

		Assert.AreEqual(1, taken.Failures);
		Assert.AreEqual(RemoteEditState.Modified, taken.State, "the changes are kept");
		Assert.AreEqual(RemoteEditChange.SaveFailed, edits.Changes[^1]);
		Assert.AreEqual("original", ServerContent(edits, "doc.txt"));

		await second.DisposeAsync();

		Assert.IsTrue(Directory.Exists(folder), "the second run ended with them as well");

		edits.LeaseFailure = null;
		RemoteEditHost third = edits.NextRun();
		RemoteEditLeftover again = Assert.ContainsSingle(await third.FindLeftoversAsync(Token));

		Assert.AreEqual(RemoteEditLeftoverKind.Unsent, again.Kind);

		RemoteEdit retaken = await third.RecoverAsync(again, edits.Target, Token);
		await edits.RestAndTickAsync(third, Token);

		Assert.AreEqual(ChangedContent, ServerContent(edits, "doc.txt"));
		Assert.AreEqual(RemoteEditState.Clean, retaken.State);
	}

	// ---- What is not taken up ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_is_taken_up_once_and_a_file_that_was_opened_anew_leaves_the_folder_as_it_is()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		string remote = edits.Seed("doc.txt", "original");
		string folder = await EndFirstRunWithChangesAsync(edits, remote);

		RemoteEditHost next = edits.NextRun();
		RemoteEditLeftover leftover = Assert.ContainsSingle(await next.FindLeftoversAsync(Token));

		// The person opened the file again before anything took the folder up: it is another download, into another folder.
		RemoteEdit fresh = await next.OpenAsync(edits.Target, remote, cancellationToken: Token);

		RemoteEditException taken = await Assert.ThrowsAsync<RemoteEditException>(async () => await next.RecoverAsync(leftover, edits.Target, Token));
		Assert.AreEqual(RemoteEditFailure.AlreadyOpen, taken.Reason);
		Assert.AreEqual(ChangedContent, await File.ReadAllTextAsync(leftover.LocalPath!, Token), "the changes are still in their folder");

		IReadOnlyList<RemoteEditLeftover> found = await next.FindLeftoversAsync(Token);

		Assert.HasCount(2, found);
		Assert.AreEqual(RemoteEditLeftoverKind.Unsent, found.Single(item => item.Folder == folder).Kind);
		Assert.AreEqual(RemoteEditLeftoverKind.InUse, found.Single(item => item.Folder == FolderOf(fresh)).Kind, "and the open edit's folder is told apart");

		// Once the open edit is closed, the folder can be taken up.
		Assert.IsTrue(await fresh.CloseAsync(cancellationToken: Token));

		RemoteEdit recovered = await next.RecoverAsync(Assert.ContainsSingle(await next.FindLeftoversAsync(Token)), edits.Target, Token);
		Assert.AreEqual(RemoteEditState.Modified, recovered.State);

		RemoteEditException twice = await Assert.ThrowsAsync<RemoteEditException>(async () => await next.RecoverAsync(leftover, edits.Target, Token));
		Assert.AreEqual(RemoteEditFailure.AlreadyOpen, twice.Reason, "a second try finds the edit that took the folder up");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Only_changes_and_a_copy_that_a_program_may_still_save_into_can_be_taken_up()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		string folder = await EndFirstRunWithChangesAsync(edits, edits.Seed("doc.txt", "original"));
		File.Delete(Path.Combine(folder, "doc.txt"));

		RemoteEditHost next = edits.NextRun();
		RemoteEdit open = await next.OpenAsync(edits.Target, edits.Seed("other.txt", "other"), cancellationToken: Token);
		IReadOnlyList<RemoteEditLeftover> found = await next.FindLeftoversAsync(Token);

		Assert.HasCount(2, found);
		Assert.AreEqual(RemoteEditLeftoverKind.CopyMissing, found.Single(item => item.Folder == folder).Kind);
		Assert.AreEqual(RemoteEditLeftoverKind.InUse, found.Single(item => item.Folder == FolderOf(open)).Kind);

		foreach (RemoteEditLeftover leftover in found)
			_ = await Assert.ThrowsAsync<ArgumentException>(async () => await next.RecoverAsync(leftover, edits.Target, Token));

		Assert.IsTrue(Directory.Exists(folder));
		Assert.AreSame(open, next.Edits.Single(), "and nothing was taken up");

		_ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await next.RecoverAsync(null!, edits.Target, Token));
		_ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await next.RecoverAsync(found[0], null!, Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	[DataRow("the server and the user of the note", true)]
	[DataRow("the server of a note that names no user", true)]
	[DataRow("a note that is empty", true)]
	[DataRow("another user", false)]
	[DataRow("another port", false)]
	[DataRow("another server", false)]
	[DataRow("a note that is no address", false)]
	public async Task Changes_are_only_sent_to_the_server_that_the_note_of_the_folder_names(string note, bool accepted)
	{
		await using Edits edits = await Edits.StartAsync(Token);
		string folder = await EndFirstRunWithChangesAsync(edits, edits.Seed("doc.txt", "original"));
		RemoteUrl server = RemoteUrl.Parse(edits.Target.ToServerUrl().ToString());

		string context = note switch
		{
			"the server and the user of the note" => server.ToString(),
			"the server of a note that names no user" => server.WithUserName(null).ToString(),
			"a note that is empty" => string.Empty,
			"another user" => server.WithUserName("somebody-else").ToString(),
			"another port" => RemoteUrl.CreateSftp(server.Host, server.Port == 2222 ? 2223 : 2222, server.UserName).ToString(),
			"another server" => RemoteUrl.CreateSftp("elsewhere.example", server.Port, server.UserName).ToString(),
			"a note that is no address" => "this is not an address",
			_ => throw new ArgumentOutOfRangeException(nameof(note), note, "Not a case of this test."),
		};

		SetContext(folder, context);

		RemoteEditHost next = edits.NextRun();
		RemoteEditLeftover leftover = Assert.ContainsSingle(await next.FindLeftoversAsync(Token));

		Assert.AreEqual(RemoteEditLeftoverKind.Unsent, leftover.Kind);
		Assert.AreEqual(context, leftover.Context);

		if (accepted)
		{
			RemoteEdit recovered = await next.RecoverAsync(leftover, edits.Target, Token);

			Assert.AreEqual(RemoteEditState.Modified, recovered.State);

			return;
		}

		ArgumentException refused = await Assert.ThrowsAsync<ArgumentException>(async () => await next.RecoverAsync(leftover, edits.Target, Token));
		Assert.AreEqual("target", refused.ParamName);
		Assert.IsEmpty(next.Edits, "nothing was taken up");
		Assert.AreEqual(ChangedContent, await File.ReadAllTextAsync(Path.Combine(folder, "doc.txt"), Token), "and nothing was touched");

		// The refusal did not hold on to the folder: with the right note it is taken up.
		SetContext(folder, server.ToString());

		RemoteEdit afterwards = await next.RecoverAsync(Assert.ContainsSingle(await next.FindLeftoversAsync(Token)), edits.Target, Token);
		Assert.AreEqual(RemoteEditState.Modified, afterwards.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_login_that_is_an_address_and_no_saved_host_is_taken_up_for_its_server_too()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		string folder = await EndFirstRunWithChangesAsync(edits, edits.Seed("doc.txt", "original"));
		RemoteUrl server = RemoteUrl.Parse(edits.Target.ToServerUrl().ToString());

		SetContext(folder, server.WithPath("/somewhere/else").ToString());

		RemoteEditHost next = edits.NextRun();
		RemoteEdit recovered = await next.RecoverAsync(Assert.ContainsSingle(await next.FindLeftoversAsync(Token)), RemoteTarget.ForUrl(server), Token);

		Assert.AreEqual(RemoteEditState.Modified, recovered.State, "a folder in the address of the note does not matter: the note names a server");
		Assert.AreNotEqual(edits.Target, RemoteTarget.ForUrl(server));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_host_that_has_ended_takes_nothing_up_and_a_request_that_is_canceled_leaves_the_folder_as_it_was()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		string folder = await EndFirstRunWithChangesAsync(edits, edits.Seed("doc.txt", "original"));

		RemoteEditHost next = edits.NextRun();
		RemoteEditLeftover leftover = Assert.ContainsSingle(await next.FindLeftoversAsync(Token));

		using (CancellationTokenSource canceled = new())
		{
			await canceled.CancelAsync();

			_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await next.RecoverAsync(leftover, edits.Target, canceled.Token));
			_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await next.FindLeftoversAsync(canceled.Token));
		}

		Assert.AreEqual(RemoteEditLeftoverKind.Unsent, Assert.ContainsSingle(await next.FindLeftoversAsync(Token)).Kind, "the lock of the canceled look was let go of");

		await next.DisposeAsync();

		_ = await Assert.ThrowsAsync<ObjectDisposedException>(async () => await next.RecoverAsync(leftover, edits.Target, Token));

		Assert.IsTrue(Directory.Exists(folder));
		Assert.AreEqual(ChangedContent, await File.ReadAllTextAsync(leftover.LocalPath!, Token));
		Assert.AreEqual(RemoteEditLeftoverKind.Unsent, Assert.ContainsSingle(await edits.NextRun().FindLeftoversAsync(Token)).Kind, "and it is not held by the host that refused");
	}

	// ---- A file that is opened or an edit that ends while a folder is taken up ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_is_being_downloaded_cannot_be_taken_up_from_an_old_folder_at_the_same_time()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		string remote = edits.Seed("doc.txt", "original");
		string folder = await EndFirstRunWithChangesAsync(edits, remote);

		RemoteEditHost next = edits.NextRun();
		RemoteEditLeftover leftover = Assert.ContainsSingle(await next.FindLeftoversAsync(Token));
		TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
		edits.HoldLeases(release.Task);

		// The download of the file is under way (it waits for its connection), and the edit that it will be is not registered yet.
		Task<RemoteEdit> opening = next.OpenAsync(edits.Target, remote, cancellationToken: Token).AsTask();

		try
		{
			RemoteEditException taken = await Assert.ThrowsAsync<RemoteEditException>(async () => await next.RecoverAsync(leftover, edits.Target, Token));

			Assert.AreEqual(RemoteEditFailure.AlreadyOpen, taken.Reason, "the file is on its way into another folder");
			Assert.IsEmpty(next.Edits);
		}
		finally
		{
			release.SetResult();
		}

		RemoteEdit fresh = await opening;

		Assert.AreSame(fresh, next.Edits.Single(), "the download became the edit of the file, and nothing replaced it");
		Assert.AreEqual(ChangedContent, await File.ReadAllTextAsync(leftover.LocalPath!, Token), "the changes are where they were");
		Assert.AreEqual(RemoteEditLeftoverKind.Unsent, (await next.FindLeftoversAsync(Token)).Single(item => item.Folder == folder).Kind);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_is_opened_while_a_folder_is_taken_up_keeps_its_place_and_the_folder_stays_as_it_is()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		string remote = edits.Seed("doc.txt", "original");
		string folder = await EndFirstRunWithChangesAsync(edits, remote);

		RemoteEditHost next = edits.NextRun();
		RemoteEditLeftover leftover = Assert.ContainsSingle(await next.FindLeftoversAsync(Token));
		RemoteEdit? fresh = null;

		// After the folder was taken up and before its edit is registered, the person opens the file again: that edit is the first.
		next.AfterRecoveredAttach = async () =>
		{
			fresh = await next.OpenAsync(edits.Target, remote, cancellationToken: Token);
		};

		RemoteEditException taken = await Assert.ThrowsAsync<RemoteEditException>(async () => await next.RecoverAsync(leftover, edits.Target, Token));

		Assert.AreEqual(RemoteEditFailure.AlreadyOpen, taken.Reason);
		Assert.IsNotNull(fresh);
		Assert.AreSame(fresh, next.Edits.Single(), "the edit that was open is still the edit of the file");
		Assert.AreEqual(ChangedContent, await File.ReadAllTextAsync(leftover.LocalPath!, Token), "the changes are still in their folder");

		IReadOnlyList<RemoteEditLeftover> found = await next.FindLeftoversAsync(Token);

		Assert.HasCount(2, found);
		Assert.AreEqual(RemoteEditLeftoverKind.Unsent, found.Single(item => item.Folder == folder).Kind, "and the folder is let go of");
		Assert.AreEqual(RemoteEditLeftoverKind.InUse, found.Single(item => item.Folder == FolderOf(fresh)).Kind);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_host_that_ends_while_a_folder_is_taken_up_leaves_the_folder_with_its_changes()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		string folder = await EndFirstRunWithChangesAsync(edits, edits.Seed("doc.txt", "original"));

		RemoteEditHost next = edits.NextRun();
		RemoteEditLeftover leftover = Assert.ContainsSingle(await next.FindLeftoversAsync(Token));
		next.AfterRecoveredAttach = async () => await next.DisposeAsync();

		_ = await Assert.ThrowsAsync<ObjectDisposedException>(async () => await next.RecoverAsync(leftover, edits.Target, Token));

		Assert.IsEmpty(next.Edits);
		Assert.AreEqual(ChangedContent, await File.ReadAllTextAsync(Path.Combine(folder, "doc.txt"), Token));
		Assert.AreEqual(RemoteEditLeftoverKind.Unsent, Assert.ContainsSingle(await edits.NextRun().FindLeftoversAsync(Token)).Kind, "and the host that ended does not hold it");
	}

	// ---- How a recovered edit is sent ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	[DataRow(false)]
	[DataRow(true)]
	public async Task A_recovered_edit_is_sent_the_way_the_host_is_set_to_send_edits(bool writeInPlace)
	{
		if (OperatingSystem.IsWindows())
			Assert.Inconclusive("A hard link is made with the ln tool.");

		await using Edits edits = await Edits.StartAsync(Token, writeInPlace: writeInPlace);
		string remote = edits.Seed("doc.txt", "original");
		_ = await ManagedProcess.RunAsync("/bin/ln", [edits.Remote.Combine("doc.txt"), edits.Remote.Combine("hard.txt")], TimeSpan.FromSeconds(10));
		_ = await EndFirstRunWithChangesAsync(edits, remote);

		RemoteEditHost next = edits.NextRun();
		_ = await next.RecoverAsync(Assert.ContainsSingle(await next.FindLeftoversAsync(Token)), edits.Target, Token);

		await edits.RestAndTickAsync(next, Token);

		Assert.AreEqual(ChangedContent, ServerContent(edits, "doc.txt"));
		Assert.AreEqual(writeInPlace ? ChangedContent : "original", ServerContent(edits, "hard.txt"), writeInPlace ? "the same file was written" : "a new file took the name; the hard link still has the old content");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_login_whose_address_cannot_be_written_is_not_the_login_that_a_note_names()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		string folder = await EndFirstRunWithChangesAsync(edits, edits.Seed("doc.txt", "original"));

		SshEndpoint strange = new() { Id = Guid.NewGuid(), Name = "main", Host = "not a host name", Port = 22, UserName = "root", Authentication = SshAuthMethod.Password };
		HostProfile profile = new() { Id = Guid.NewGuid(), Name = "Strange", Address = "server.example", Endpoints = [strange] };

		RemoteEditHost next = edits.NextRun();
		RemoteEditLeftover leftover = Assert.ContainsSingle(await next.FindLeftoversAsync(Token));

		ArgumentException refused = await Assert.ThrowsAsync<ArgumentException>(async () => await next.RecoverAsync(leftover, RemoteTarget.ForProfile(profile, strange), Token));

		Assert.AreEqual("target", refused.ParamName);
		Assert.IsEmpty(next.Edits);
		Assert.AreEqual(ChangedContent, await File.ReadAllTextAsync(Path.Combine(folder, "doc.txt"), Token));
	}

	// ---- Removing ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_leftover_is_removed_when_it_has_nothing_to_lose_and_otherwise_only_when_a_person_says_so()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		RemoteEdit unchanged = await edits.Host.OpenAsync(edits.Target, edits.Seed("clean.txt", "clean"), cancellationToken: Token);
		string unchangedFolder = CopyAsALeftover(FolderOf(unchanged));
		RemoteEdit changed = await edits.Host.OpenAsync(edits.Target, edits.Seed("changed.txt", "x"), cancellationToken: Token);
		string changedFolder = FolderOf(changed);
		Edit(changed, "x2");
		await edits.Host.DisposeAsync();

		RemoteEditHost next = edits.NextRun();
		RemoteEdit open = await next.OpenAsync(edits.Target, edits.Seed("open.txt", "o"), cancellationToken: Token);
		IReadOnlyList<RemoteEditLeftover> found = await next.FindLeftoversAsync(Token);

		Assert.HasCount(3, found);

		RemoteEditLeftover Of(string folder)
			=> found.Single(item => item.Folder == folder);

		Assert.IsFalse(await next.DiscardLeftoverAsync(Of(FolderOf(open)), discardChanges: true, Token), "a folder that an edit holds is never removed");
		Assert.IsTrue(Directory.Exists(FolderOf(open)));

		Assert.IsFalse(await next.DiscardLeftoverAsync(Of(changedFolder), cancellationToken: Token), "changes that were not sent are not lost by a look");
		Assert.IsTrue(Directory.Exists(changedFolder));

		Assert.IsTrue(await next.DiscardLeftoverAsync(Of(unchangedFolder), cancellationToken: Token), "a copy that is on the server goes");
		Assert.IsFalse(Directory.Exists(unchangedFolder));

		Assert.IsTrue(await next.DiscardLeftoverAsync(Of(changedFolder), discardChanges: true, Token), "when a person decided");
		Assert.IsFalse(Directory.Exists(changedFolder));
		Assert.AreEqual("x", ServerContent(edits, "changed.txt"), "the server never saw the changes");

		Assert.AreSame(open, next.Edits.Single());
		Assert.AreEqual(RemoteEditLeftoverKind.InUse, Assert.ContainsSingle(await next.FindLeftoversAsync(Token)).Kind);
	}
}
