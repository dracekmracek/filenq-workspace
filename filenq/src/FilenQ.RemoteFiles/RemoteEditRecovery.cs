// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text.RegularExpressions;

namespace FilenQ.RemoteFiles;

/// <summary>
/// Finds the working folders that a run of the application left behind (it crashed, was killed, or ended while a save could not be made) and says what each one holds, so that
/// changes that never reached the server are not lost with the crash. Looking changes nothing; what is done with a folder is up to the caller: <see cref="RemoteEditSession.AttachAsync"/>
/// takes it up again, <see cref="DiscardAsync"/> removes it.
/// </summary>
/// <remarks>
/// Only folders that the edit sessions made (a name of twelve hexadecimal digits, directly in the work folder) are looked at; anything else in the work folder is not touched and
/// not reported. A folder is never trusted more than what a session wrote into it: a journal that is not exactly that makes the folder
/// <see cref="RemoteEditLeftoverKind.Unreadable"/>, and nothing is ever removed on a guess.
/// </remarks>
public static partial class RemoteEditRecovery
{
	/// <summary>What <see cref="ExamineAsync"/> found, and the lock of the folder when it was taken (the caller owns it).</summary>
	internal readonly record struct Examination(RemoteEditLeftover Leftover, EditFolderLock? Lock);

	/// <summary>Looks at every working folder in <paramref name="workFolder"/>, in the order of their names.</summary>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
	public static async Task<IReadOnlyList<RemoteEditLeftover>> FindAsync(string workFolder, CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(workFolder);

		string root = Path.GetFullPath(workFolder);

		if (!Directory.Exists(root))
			return [];

		List<RemoteEditLeftover> found = [];

		foreach (string folder in Directory.EnumerateDirectories(root).Where(static path => IsSessionFolderName(Path.GetFileName(path))).Order(StringComparer.Ordinal))
		{
			cancellationToken.ThrowIfCancellationRequested();

			try
			{
				Examination examination = await ExamineAsync(folder, cancellationToken).ConfigureAwait(false);
				examination.Lock?.Dispose();
				found.Add(examination.Leftover);
			}
			catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException)
			{
				// Removed while the others were looked at (by another run of the application, or by its owner), or while it was looked at: nothing to report.
			}
		}

		return found;
	}

	/// <summary>
	/// Removes a working folder that nobody uses. A folder that has nothing to lose goes (<see cref="RemoteEditLeftoverKind.Unchanged"/>, <see cref="RemoteEditLeftoverKind.CopyMissing"/>,
	/// <see cref="RemoteEditLeftoverKind.Unfinished"/>); one with changes that were not sent, or one that cannot be trusted, goes only when <paramref name="discardChanges"/> says
	/// that a person decided so. The folder is looked at again first: what it was when <paramref name="leftover"/> was found does not matter.
	/// </summary>
	/// <param name="leftover">What <see cref="FindAsync"/> found.</param>
	/// <param name="workFolder">The folder it was found in.</param>
	/// <param name="discardChanges">Also remove a folder whose working copy has changes that are not on the server, and one that cannot be read.</param>
	/// <returns><see langword="true"/> when the folder is gone. <see langword="false"/> when something is in use or must not go, or a program holds a file of it.</returns>
	/// <exception cref="ArgumentException">The folder is not one of <paramref name="workFolder"/>'s own.</exception>
	public static async Task<bool> DiscardAsync(RemoteEditLeftover leftover, string workFolder, bool discardChanges = false, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(leftover);

		string folder = FolderIn(workFolder, leftover.Folder);
		Examination now;

		try
		{
			now = await ExamineAsync(folder, cancellationToken).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException)
		{
			return true;
		}

		using EditFolderLock? held = now.Lock;

		if (!MayBeRemoved(now.Leftover.Kind, discardChanges))
			return false;

		// Windows does not remove a folder with a file open in it, and the lock is a file of the folder.
		held?.Dispose();

		try
		{
			Directory.Delete(folder, recursive: true);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			// A program still holds a file of it.
		}

		return !Directory.Exists(folder);
	}

	/// <summary>The folder of a leftover, when it is one of the work folder's own: a folder made by a session, directly in the work folder.</summary>
	internal static string FolderIn(string workFolder, string folder)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(workFolder);
		ArgumentException.ThrowIfNullOrWhiteSpace(folder);

		string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workFolder));
		string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
		StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

		if (!string.Equals(Path.GetDirectoryName(full), root, comparison) || !IsSessionFolderName(Path.GetFileName(full)))
			throw new ArgumentException("The folder is not one that an edit session made in the work folder.", nameof(folder));

		return full;
	}

	/// <summary>
	/// Looks at one working folder. The lock of a folder that a session of this version made is taken for the looking and returned still held (the caller's to let go of or to
	/// give to a session), unless somebody else has it (<see cref="RemoteEditLeftoverKind.InUse"/>).
	/// </summary>
	/// <exception cref="DirectoryNotFoundException">The folder is not there.</exception>
	internal static async Task<Examination> ExamineAsync(string folder, CancellationToken cancellationToken)
	{
		EditFolderLock? held = null;

		try
		{
			if (new DirectoryInfo(folder).LinkTarget is not null)
				return Unreadable(folder, "The folder is a link.");

			// Without a lock file the folder is not one of ours (a session makes the lock first), unless it is empty: a crash between the two.
			if (!File.Exists(Path.Combine(folder, EditJournalFile.LockFileName)))
			{
				return Directory.EnumerateFileSystemEntries(folder).Any()
					? Unreadable(folder, "The folder was not made by this program.")
					: new Examination(new RemoteEditLeftover(folder, RemoteEditLeftoverKind.Unfinished), null);
			}

			held = EditFolderLock.TryTake(folder);

			if (held is null)
				return new Examination(new RemoteEditLeftover(folder, RemoteEditLeftoverKind.InUse), null);

			EditJournalReading reading = await EditJournalFile.ReadAsync(folder, cancellationToken).ConfigureAwait(false);

			// A journal is written before a session is handed out, so a folder with a lock and no journal never had a working copy that a program could open: its download
			// was cut short. Nothing in it is of use.
			if (reading.Status is EditJournalStatus.Missing)
				return Held(new RemoteEditLeftover(folder, RemoteEditLeftoverKind.Unfinished), ref held);

			if (reading is not { Status: EditJournalStatus.Valid, Journal: { } journal })
				return Held(new RemoteEditLeftover(folder, RemoteEditLeftoverKind.Unreadable, problem: reading.Problem), ref held);

			return Held(await ExamineCopyAsync(folder, journal, cancellationToken).ConfigureAwait(false), ref held);
		}
		catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && ex is not (DirectoryNotFoundException or FileNotFoundException))
		{
			return Unreadable(folder, ex.Message);
		}
		finally
		{
			held?.Dispose();
		}
	}

	private static async Task<RemoteEditLeftover> ExamineCopyAsync(string folder, EditJournal journal, CancellationToken cancellationToken)
	{
		string copy = Path.Combine(folder, journal.LocalName);
		FileInfo info = new(copy);

		if (!info.Exists)
			return new RemoteEditLeftover(folder, RemoteEditLeftoverKind.CopyMissing, journal, copy);

		if (info.LinkTarget is not null)
			return new RemoteEditLeftover(folder, RemoteEditLeftoverKind.Unreadable, journal, copy, problem: "The working copy is a link.");

		long length = info.Length;
		DateTime modified = info.LastWriteTimeUtc;

		// What the session compares first, and so what it would find: the same size and time as at the last download or save is the same file.
		if (length == journal.LocalLength && modified == journal.LocalModifiedUtc)
			return new RemoteEditLeftover(folder, RemoteEditLeftoverKind.Unchanged, journal, copy, length: length, modifiedUtc: modified);

		byte[] hash;

		try
		{
			hash = await RemoteEditSession.HashAsync(copy, cancellationToken).ConfigureAwait(false);
		}
		catch (FileNotFoundException)
		{
			return new RemoteEditLeftover(folder, RemoteEditLeftoverKind.CopyMissing, journal, copy);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			// A program that holds the copy and does not let it be read (a Windows program that opened it exclusively): what it holds is not known to be unchanged.
			return new RemoteEditLeftover(folder, RemoteEditLeftoverKind.Unreadable, journal, copy, problem: "The working copy cannot be read: " + ex.Message);
		}

		RemoteEditLeftoverKind kind = hash.AsSpan().SequenceEqual(journal.ContentSha256) ? RemoteEditLeftoverKind.Unchanged : RemoteEditLeftoverKind.Unsent;

		return new RemoteEditLeftover(folder, kind, journal, copy, length: length, modifiedUtc: modified);
	}

	private static bool MayBeRemoved(RemoteEditLeftoverKind kind, bool discardChanges)
		=> kind switch
		{
			RemoteEditLeftoverKind.Unchanged or RemoteEditLeftoverKind.CopyMissing or RemoteEditLeftoverKind.Unfinished => true,
			RemoteEditLeftoverKind.Unsent or RemoteEditLeftoverKind.Unreadable => discardChanges,
			_ => false,
		};

	/// <summary>Hands the lock to the caller with the answer: the folder was looked at, and the caller decides what happens next.</summary>
	private static Examination Held(RemoteEditLeftover leftover, ref EditFolderLock? held)
	{
		EditFolderLock? lockOfFolder = held;
		held = null;

		return new Examination(leftover, lockOfFolder);
	}

	private static Examination Unreadable(string folder, string problem)
		=> new(new RemoteEditLeftover(folder, RemoteEditLeftoverKind.Unreadable, problem: problem), null);

	/// <summary>The name that <c>RemoteEditSession</c> gives a folder: twelve lowercase hexadecimal digits.</summary>
	private static bool IsSessionFolderName(string name)
		=> SessionFolderName().IsMatch(name);

	[GeneratedRegex("^[0-9a-f]{12}$", RegexOptions.CultureInvariant)]
	private static partial Regex SessionFolderName();
}
