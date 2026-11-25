// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Runtime.Versioning;
using FilenQ.RemoteFiles;
using FilenQ.Sftp;

namespace FilenQ.Remote.Tests;

// A server that does not let this user create a file next to the original cannot take a save that replaces the file. Writing into the file itself can: it keeps the owner, the group, the
// links and the attributes, and it leaves the file damaged when the connection fails in the middle. That is the person's choice, so the host offers it (CanWriteInPlace) and does it only when asked.
public sealed partial class RemoteEditHostTests
{
	private const UnixFileMode FolderThatTakesNoNewFile = UnixFileMode.UserRead | UnixFileMode.UserExecute;

	private const UnixFileMode FolderThatTakesFiles = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

	private const string AllowedInLog = "written into the file on the server";

	private const string RefusedInLog = "goes back to replacing the file";

	/// <summary>Takes the right to create files away from the folder on the server; <see langword="false"/> (and the folder as it was) when this account is not bound by the mode, as root is not.</summary>
	[UnsupportedOSPlatform("windows")]
	private static bool TryMakeFolderRefuseNewFiles(Edits edits)
	{
		File.SetUnixFileMode(edits.Remote.Path, FolderThatTakesNoNewFile);

		try
		{
			File.WriteAllText(edits.Remote.Combine("probe.tmp"), "x");
			File.Delete(edits.Remote.Combine("probe.tmp"));
		}
		catch (UnauthorizedAccessException)
		{
			return true;
		}

		File.SetUnixFileMode(edits.Remote.Path, FolderThatTakesFiles);

		return false;
	}

	private static string[] TemporaryFilesOfTheClient(Edits edits)
		=> [.. new DirectoryInfo(edits.Remote.Path).GetFiles().Select(static file => file.Name).Where(static name => name.StartsWith(".filenq-", StringComparison.Ordinal))];

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_in_a_folder_that_takes_no_new_file_is_written_into_when_the_person_allows_it_and_from_then_on_without_asking()
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The modes of a folder that the test server sees are those of a Unix file system.");

			return;
		}

		await using Edits edits = await Edits.StartAsync(Token);
		RemoteEdit edit = await edits.Host.OpenAsync(edits.Target, edits.Seed("doc.txt", "one"), cancellationToken: Token);

		Edit(edit, "two");

		if (!TryMakeFolderRefuseNewFiles(edits))
		{
			Assert.Inconclusive("This account creates files in a folder whatever its mode.");

			return;
		}

		try
		{
			Assert.IsFalse(edit.CanWriteInPlace, "nothing has failed yet");

			await edits.RestAndTickAsync(Token);

			Assert.IsTrue(edit.CanWriteInPlace, "the server refused to create a file, and that is what writing in place gets around");
			CollectionAssert.AreEqual(new[] { RemoteEditChange.Opened, RemoteEditChange.SaveFailed }, edits.Changes);
			Assert.AreEqual("one", ServerContent(edits, "doc.txt"));
			Assert.IsFalse(edit.Session.WritesInPlace, "nothing is written into a file before the person has said so");
			Assert.DoesNotContain(AllowedInLog, edits.Logger.All);

			Assert.AreEqual(RemoteEditSaveOutcome.Saved, await edit.AllowWriteInPlaceAsync(Token));

			Assert.Contains(AllowedInLog, edits.Logger.All, "what was allowed is on record");

			Assert.AreEqual("two", ServerContent(edits, "doc.txt"));
			Assert.AreEqual(RemoteEditState.Clean, edit.State);
			Assert.IsTrue(edit.Session.WritesInPlace);
			Assert.IsFalse(edit.CanWriteInPlace, "there is nothing left to allow");
			Assert.AreEqual(0, edit.Failures);
			Assert.IsNull(edit.LastError);
			Assert.IsNotNull(edit.LastSaved);
			Assert.AreEqual(RemoteEditChange.Saved, edits.Changes[^1]);
			Assert.IsEmpty(TemporaryFilesOfTheClient(edits));

			// The next change takes the same way, and nobody is asked.
			Edit(edit, "three");
			await edits.RestAndTickAsync(Token);

			Assert.AreEqual("three", ServerContent(edits, "doc.txt"));
			CollectionAssert.AreEqual(new[] { RemoteEditChange.Opened, RemoteEditChange.SaveFailed, RemoteEditChange.Saved, RemoteEditChange.Saved }, edits.Changes);
			Assert.IsFalse(edit.CanWriteInPlace);
		}
		finally
		{
			File.SetUnixFileMode(edits.Remote.Path, FolderThatTakesFiles);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_cannot_be_written_into_either_is_not_left_in_place_mode_and_its_changes_stay_unsaved()
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The modes of a folder that the test server sees are those of a Unix file system.");

			return;
		}

		await using Edits edits = await Edits.StartAsync(Token);
		string remote = edits.Seed("doc.txt", "one");
		File.SetUnixFileMode(edits.Remote.Combine("doc.txt"), UnixFileMode.UserRead);

		RemoteEdit edit = await edits.Host.OpenAsync(edits.Target, remote, cancellationToken: Token);

		Edit(edit, "two");

		if (!TryMakeFolderRefuseNewFiles(edits))
		{
			Assert.Inconclusive("This account creates files in a folder whatever its mode.");

			return;
		}

		try
		{
			await edits.RestAndTickAsync(Token);

			Assert.IsTrue(edit.CanWriteInPlace);

			RemoteFileException refused = await Assert.ThrowsAsync<RemoteFileException>(async () => await edit.AllowWriteInPlaceAsync(Token));

			Assert.AreEqual(RemoteFailureReason.PermissionDenied, refused.Reason);
			Assert.IsFalse(edit.Session.WritesInPlace, "what was allowed did not help, so it is not left on");
			Assert.Contains(AllowedInLog, edits.Logger.All);
			Assert.Contains(RefusedInLog, edits.Logger.All);
			Assert.AreEqual("one", ServerContent(edits, "doc.txt"));
			Assert.AreEqual(RemoteEditState.Modified, edit.State);
			Assert.IsTrue(edit.HasUnsavedChanges);
			Assert.AreEqual("two", await File.ReadAllTextAsync(edit.LocalPath, Token), "the changes are where they were");
			Assert.IsTrue(edit.CanWriteInPlace, "whether to offer it again is for the caller to decide");
			Assert.IsEmpty(TemporaryFilesOfTheClient(edits));
		}
		finally
		{
			File.SetUnixFileMode(edits.Remote.Path, FolderThatTakesFiles);
			File.SetUnixFileMode(edits.Remote.Combine("doc.txt"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Allowing_what_nothing_holds_back_is_refused_and_asks_nothing_of_the_server()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		RemoteEdit edit = await edits.Host.OpenAsync(edits.Target, edits.Seed("doc.txt", "one"), cancellationToken: Token);
		int attempts = edits.LeaseAttempts;

		Assert.IsFalse(edit.CanWriteInPlace, "nothing was changed");
		_ = await Assert.ThrowsAsync<InvalidOperationException>(async () => await edit.AllowWriteInPlaceAsync(Token));

		Edit(edit, "two");

		Assert.IsFalse(edit.CanWriteInPlace, "changes that have not been tried are not held back by anything");
		_ = await Assert.ThrowsAsync<InvalidOperationException>(async () => await edit.AllowWriteInPlaceAsync(Token));

		edits.LeaseFailure = new IOException("The server is away.");
		await edits.RestAndTickAsync(Token);

		Assert.AreEqual(1, edit.Failures);
		Assert.IsFalse(edit.CanWriteInPlace, "a server that is away has not refused to create a file");
		_ = await Assert.ThrowsAsync<InvalidOperationException>(async () => await edit.AllowWriteInPlaceAsync(Token));

		Assert.AreEqual(attempts + 1, edits.LeaseAttempts, "the only connection that was tried for is the save");
		Assert.IsFalse(edit.Session.WritesInPlace);
		Assert.AreEqual("one", ServerContent(edits, "doc.txt"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_host_that_writes_in_place_anyway_saves_into_such_a_folder_and_has_nothing_to_allow()
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The modes of a folder that the test server sees are those of a Unix file system.");

			return;
		}

		await using Edits edits = await Edits.StartAsync(Token, writeInPlace: true);
		RemoteEdit edit = await edits.Host.OpenAsync(edits.Target, edits.Seed("doc.txt", "one"), cancellationToken: Token);

		Edit(edit, "two");

		if (!TryMakeFolderRefuseNewFiles(edits))
		{
			Assert.Inconclusive("This account creates files in a folder whatever its mode.");

			return;
		}

		try
		{
			await edits.RestAndTickAsync(Token);

			Assert.AreEqual("two", ServerContent(edits, "doc.txt"));
			CollectionAssert.AreEqual(new[] { RemoteEditChange.Opened, RemoteEditChange.Saved }, edits.Changes);
			Assert.IsFalse(edit.CanWriteInPlace);
			Assert.IsTrue(edit.Session.WritesInPlace);
		}
		finally
		{
			File.SetUnixFileMode(edits.Remote.Path, FolderThatTakesFiles);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task What_the_person_allowed_stays_allowed_when_the_save_fails_for_another_reason_and_the_next_try_writes_in_place()
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The modes of a folder that the test server sees are those of a Unix file system.");

			return;
		}

		await using Edits edits = await Edits.StartAsync(Token);
		RemoteEdit edit = await edits.Host.OpenAsync(edits.Target, edits.Seed("doc.txt", "one"), cancellationToken: Token);

		Edit(edit, "two");

		if (!TryMakeFolderRefuseNewFiles(edits))
		{
			Assert.Inconclusive("This account creates files in a folder whatever its mode.");

			return;
		}

		try
		{
			await edits.RestAndTickAsync(Token);
			Assert.IsTrue(edit.CanWriteInPlace);

			edits.LeaseFailure = new IOException("The server is away.");
			_ = await Assert.ThrowsAsync<IOException>(async () => await edit.AllowWriteInPlaceAsync(Token));

			Assert.IsTrue(edit.Session.WritesInPlace, "the person said yes, and the server being away does not take that back");
			Assert.AreEqual("one", ServerContent(edits, "doc.txt"));

			edits.LeaseFailure = null;
			edits.Time.Advance(TimeSpan.FromMinutes(2));
			await edits.TickAsync(Token);

			Assert.AreEqual("two", ServerContent(edits, "doc.txt"));
			Assert.AreEqual(RemoteEditState.Clean, edit.State);
			Assert.AreEqual(RemoteEditChange.Saved, edits.Changes[^1]);
		}
		finally
		{
			File.SetUnixFileMode(edits.Remote.Path, FolderThatTakesFiles);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task What_the_person_allowed_for_one_file_is_not_allowed_for_another()
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The modes of a folder that the test server sees are those of a Unix file system.");

			return;
		}

		await using Edits edits = await Edits.StartAsync(Token);
		RemoteEdit first = await edits.Host.OpenAsync(edits.Target, edits.Seed("first.txt", "one"), cancellationToken: Token);
		RemoteEdit second = await edits.Host.OpenAsync(edits.Target, edits.Seed("second.txt", "one"), cancellationToken: Token);

		Edit(first, "first changed");
		Edit(second, "second changed");

		if (!TryMakeFolderRefuseNewFiles(edits))
		{
			Assert.Inconclusive("This account creates files in a folder whatever its mode.");

			return;
		}

		try
		{
			await edits.RestAndTickAsync(Token);

			Assert.IsTrue(first.CanWriteInPlace);
			Assert.IsTrue(second.CanWriteInPlace);

			Assert.AreEqual(RemoteEditSaveOutcome.Saved, await first.AllowWriteInPlaceAsync(Token));

			Assert.AreEqual("first changed", ServerContent(edits, "first.txt"));
			Assert.AreEqual("one", ServerContent(edits, "second.txt"));
			Assert.IsFalse(second.Session.WritesInPlace);
			Assert.IsTrue(second.CanWriteInPlace);
		}
		finally
		{
			File.SetUnixFileMode(edits.Remote.Path, FolderThatTakesFiles);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_host_that_writes_in_place_anyway_has_nothing_to_allow_when_the_file_itself_refuses()
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The modes of a file that the test server sees are those of a Unix file system.");

			return;
		}

		await using Edits edits = await Edits.StartAsync(Token, writeInPlace: true);
		string remote = edits.Seed("doc.txt", "one");
		File.SetUnixFileMode(edits.Remote.Combine("doc.txt"), UnixFileMode.UserRead);

		RemoteEdit edit = await edits.Host.OpenAsync(edits.Target, remote, cancellationToken: Token);

		Edit(edit, "two");

		try
		{
			await edits.RestAndTickAsync(Token);

			if (edits.Changes[^1] is RemoteEditChange.Saved)
			{
				Assert.Inconclusive("This account writes to a file whatever its mode.");

				return;
			}

			RemoteFileException refused = Assert.IsInstanceOfType<RemoteFileException>(edit.LastError);

			Assert.AreEqual(RemoteFailureReason.PermissionDenied, refused.Reason);
			Assert.IsTrue(edit.Session.WritesInPlace);
			Assert.IsFalse(edit.CanWriteInPlace, "it is written in place already: there is nothing more to allow");
			_ = await Assert.ThrowsAsync<InvalidOperationException>(async () => await edit.AllowWriteInPlaceAsync(Token));
		}
		finally
		{
			File.SetUnixFileMode(edits.Remote.Combine("doc.txt"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_failure_that_is_not_a_refusal_to_create_a_file_is_not_offered_to_be_worked_around()
	{
		await using Edits edits = await Edits.StartAsync(Token);
		RemoteEdit edit = await edits.Host.OpenAsync(edits.Target, edits.Seed("doc.txt", "one"), cancellationToken: Token);

		Edit(edit, "two");

		// A folder took the place of the file: a save fails, but not because the server does not let the user create files.
		File.Delete(edits.Remote.Combine("doc.txt"));
		_ = Directory.CreateDirectory(edits.Remote.Combine("doc.txt"));

		await edits.RestAndTickAsync(Token);

		Assert.AreEqual(RemoteEditChange.SaveFailed, edits.Changes[^1]);
		RemoteFileException failure = Assert.IsInstanceOfType<RemoteFileException>(edit.LastError);
		Assert.AreNotEqual(RemoteFailureReason.PermissionDenied, failure.Reason);
		Assert.AreEqual(RemoteEditState.Modified, edit.State);
		Assert.IsFalse(edit.CanWriteInPlace);
		_ = await Assert.ThrowsAsync<InvalidOperationException>(async () => await edit.AllowWriteInPlaceAsync(Token));
		Assert.IsFalse(edit.Session.WritesInPlace);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_edit_that_was_closed_has_nothing_to_allow()
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The modes of a folder that the test server sees are those of a Unix file system.");

			return;
		}

		await using Edits edits = await Edits.StartAsync(Token);
		RemoteEdit edit = await edits.Host.OpenAsync(edits.Target, edits.Seed("doc.txt", "one"), cancellationToken: Token);

		Edit(edit, "two");

		if (!TryMakeFolderRefuseNewFiles(edits))
		{
			Assert.Inconclusive("This account creates files in a folder whatever its mode.");

			return;
		}

		try
		{
			await edits.RestAndTickAsync(Token);
			Assert.IsTrue(edit.CanWriteInPlace);

			Assert.IsTrue(await edit.CloseAsync(discardChanges: true, Token));

			Assert.AreEqual(RemoteEditState.Closed, edit.State);
			Assert.IsFalse(edit.CanWriteInPlace, "changes that were dropped are not held back by anything");
		}
		finally
		{
			File.SetUnixFileMode(edits.Remote.Path, FolderThatTakesFiles);
		}
	}
}
