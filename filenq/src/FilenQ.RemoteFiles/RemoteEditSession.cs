// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Security.Cryptography;

namespace FilenQ.RemoteFiles;

/// <summary>
/// A file on the server that is opened for editing: it is downloaded into a folder of its own, a program edits that working copy, and a save puts the changes
/// back without replacing what somebody else did in the meantime. The session decides nothing about the program that edits (that is the caller's, which
/// opens <see cref="LocalPath"/> and asks for a save when it wants one); it knows what was downloaded, whether the working copy differs from it and whether the
/// server's file still is the version that was downloaded.
/// <para>
/// Changes are never lost quietly. A save puts the working copy into a private copy first, so what is sent cannot change under the transfer, and the server's
/// file is replaced only when it still is the version that was downloaded (<see cref="RemoteUploadOptions.ExpectedRemoteVersion"/>); otherwise the session is in
/// conflict and waits for the caller. A session that is disposed with unsaved changes keeps its folder, and so do they.
/// </para>
/// <para>
/// A crash does not lose an edit either. The folder keeps a journal of what the working copy is compared with (the version of the server's file and the content that were
/// downloaded or saved last), changed with every download and every save, and a lock that the system lets go of when the process ends however it ends. What a crash leaves is
/// found by <see cref="RemoteEditRecovery.FindAsync"/> and taken up again by <see cref="AttachAsync"/>, which asks nothing of the server until the changes are sent.
/// </para>
/// A session is not tied to a connection: every call uses the <see cref="IRemoteFileSession"/> it was opened with, or the one that <see cref="UseSessionAsync"/> gave it last,
/// which must be usable for the call. A session that was taken up again has none until it is given one.
/// </summary>
public sealed class RemoteEditSession : IAsyncDisposable
{
	private const int MaxStageAttempts = 3;

	/// <summary>The longest path that programs which do not take long paths can open, less a margin; a file name is cut to fit what the folder leaves.</summary>
	private const int MaxLocalPathLength = 240;

	private static readonly TimeSpan StageRetryDelay = TimeSpan.FromMilliseconds(250);

	private IRemoteFileSession? _server;
	private readonly string _folder;
	private readonly string _context;
	private readonly DateTimeOffset _openedUtc;
	private readonly SemaphoreSlim _gate = new(1, 1);
	private EditFolderLock? _lock;
	private bool _journalStale;
	private RemoteFileVersion _remoteBaseline;
	private byte[] _contentBaseline;
	private LocalStamp _stampBaseline;
	private ServerFile? _conflictSeen;
	private Exception? _lastError;
	private int _state;
	private bool _writeInPlace;

	private RemoteEditSession(
		IRemoteFileSession? server,
		RemoteEditOptions options,
		string remotePath,
		string folder,
		string localPath,
		RemoteFileVersion remote,
		byte[] content,
		LocalStamp stamp,
		string context,
		DateTimeOffset openedUtc,
		EditFolderLock folderLock)
	{
		_server = server;
		_writeInPlace = options.WriteInPlace;
		_folder = folder;
		_context = context;
		_openedUtc = openedUtc;
		_lock = folderLock;
		RemotePath = remotePath;
		LocalPath = localPath;
		_remoteBaseline = remote;
		_contentBaseline = content;
		_stampBaseline = stamp;
	}

	/// <summary>The path of the file on the server, as it was opened (a link stays a link; what is replaced by a save is the file behind it).</summary>
	public string RemotePath { get; }

	/// <summary>The working copy: the file for a program to open. It is in a folder of its own, and its name is the remote name made safe for the local side (<see cref="LocalFileName"/>).</summary>
	public string LocalPath { get; }

	public RemoteEditState State
		=> (RemoteEditState)Volatile.Read(ref _state);

	/// <summary>Why the last save failed, until the next one ends in anything else (a save, a conflict, nothing left to save); <see langword="null"/> otherwise.</summary>
	public Exception? LastError
		=> Volatile.Read(ref _lastError);

	/// <summary>
	/// Whether a save writes into the file on the server (<see langword="true"/>) or replaces it with a new file (<see cref="RemoteEditOptions.WriteInPlace"/> is what a session starts with;
	/// <see cref="SetWriteInPlace"/> changes it).
	/// </summary>
	public bool WritesInPlace
		=> Volatile.Read(ref _writeInPlace);

	/// <summary>
	/// Makes the saves that start from now on write into the file on the server, or replace it with a new file. A save that is under way is not changed. For a caller that asked the person:
	/// writing in place is the only way to save into a folder in which the server does not let this user create a file, and a connection that fails in the middle of it leaves the file damaged
	/// (<see cref="RemoteEditOptions.WriteInPlace"/>).
	/// </summary>
	public void SetWriteInPlace(bool inPlace)
		=> Volatile.Write(ref _writeInPlace, inPlace);

	private IRemoteFileSession Server
		=> _server ?? throw new InvalidOperationException("The session has no connection yet: UseSessionAsync gives it one.");

	/// <summary>
	/// Downloads <paramref name="remotePath"/> into a new working copy. Nothing is left behind when it fails.
	/// </summary>
	/// <exception cref="RemoteEditException">The file is too large, or changed while it was downloaded.</exception>
	/// <exception cref="RemoteFileException">The path does not exist, is no regular file (<see cref="RemoteFailureReason.NotAFile"/>), or the server or connection failed.</exception>
	public static async Task<RemoteEditSession> OpenAsync(
		IRemoteFileSession server,
		string remotePath,
		RemoteEditOptions options,
		IProgress<RemoteTransferProgress>? progress = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(server);
		ArgumentNullException.ThrowIfNull(options);
		RemotePaths.ThrowIfInvalid(remotePath, nameof(remotePath));
		RemotePaths.ThrowIfNamesNoEntry(remotePath, nameof(remotePath));
		options.Validate();

		string remote = RemotePaths.Normalize(remotePath);
		RemoteEntry entry = await server.StatAsync(remote, cancellationToken).ConfigureAwait(false);

		if (entry.Kind is not RemoteEntryKind.File)
			throw new RemoteFileException(RemoteFailureReason.NotAFile, "The remote path is not a regular file.", remote);

		RemoteFileVersion remoteVersion = VersionOf(entry);

		if (entry.Size > options.MaxFileSize)
			throw new RemoteEditException(RemoteEditFailure.TooLarge, "The file is larger than the limit for editing.");

		string folder = CreateWorkFolder(options.WorkFolder);
		EditFolderLock? folderLock = null;

		try
		{
			// The lock comes first: a folder that has it and no journal is one whose download was cut short (see RemoteEditRecovery).
			folderLock = EditFolderLock.Create(folder);

			int nameBudget = Math.Clamp(MaxLocalPathLength - folder.Length - 1, LocalFileName.MinMaxBytes, LocalFileName.MaxBytes);
			string local = Path.Combine(folder, LocalFileName.Map(EditJournalFile.AvoidOwnNames(RemotePaths.GetName(remote)), nameBudget).Name);

			// The working copy has the time of the file on the server, which is what the user sees in the program that opens it; any save by a program has another.
			_ = await server.DownloadFileAsync(remote, local, new RemoteDownloadOptions { Resume = false, PreserveModifiedTime = true }, progress, cancellationToken).ConfigureAwait(false);

			// One version, or none: a file that changed while it was read is not a working copy of anything.
			RemoteEntry after = await server.StatAsync(remote, cancellationToken).ConfigureAwait(false);

			if (!remoteVersion.Matches(VersionOf(after)))
				throw new RemoteEditException(RemoteEditFailure.ChangedWhileDownloading, "The file changed on the server while it was downloaded.");

			MakePrivate(local);

			FileInfo info = new(local);
			byte[] content = await HashAsync(local, cancellationToken).ConfigureAwait(false);

			RemoteEditSession session = new(
				server,
				options,
				remote,
				folder,
				local,
				remoteVersion,
				content,
				new LocalStamp(info.Length, info.LastWriteTimeUtc),
				options.Context ?? string.Empty,
				DateTimeOffset.UtcNow,
				folderLock);

			// Before anybody can open the copy: an edit that has no journal could not be found again.
			await session.PersistAsync(strict: true).ConfigureAwait(false);

			return session;
		}
		catch
		{
			folderLock?.Dispose();
			DeleteFolder(folder);

			throw;
		}
	}

	/// <summary>
	/// Takes up the working folder that an earlier run left behind (<see cref="RemoteEditRecovery.FindAsync"/>) as a session again: the working copy is compared with
	/// what the journal says it was taken from, so the changes that were made before the application ended are saved by the usual rules, and a file that somebody else
	/// changed on the server meanwhile is a conflict, as it would have been. The server is not asked anything: the session has no connection until
	/// <see cref="UseSessionAsync"/> gives it one.
	/// </summary>
	/// <param name="options">The same folder that the edit was opened in: <see cref="RemoteEditOptions.WorkFolder"/> must contain the folder of <paramref name="leftover"/>.</param>
	/// <param name="leftover">
	/// What <see cref="RemoteEditRecovery.FindAsync"/> found. The folder is looked at again, and what the working copy is now counts, not what it was when the folder was found;
	/// but the journal must still name the file and the login that it did then, because those are what a person was shown and agreed to.
	/// </param>
	/// <returns>A session that is <see cref="RemoteEditState.Modified"/> when the working copy has changes that are not on the server, and <see cref="RemoteEditState.Clean"/> otherwise.</returns>
	/// <exception cref="RemoteEditException">
	/// <see cref="RemoteEditFailure.FolderInUse"/> when an edit has the folder open; <see cref="RemoteEditFailure.NotRecoverable"/> when it is not a folder with a working copy
	/// and a journal that can be trusted, or the working copy cannot be read now (a program holds it): the folder is left as it is, and a later try may work.
	/// </exception>
	/// <exception cref="ArgumentException">The folder is not one of the work folder's own.</exception>
	public static async Task<RemoteEditSession> AttachAsync(RemoteEditOptions options, RemoteEditLeftover leftover, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(options);
		ArgumentNullException.ThrowIfNull(leftover);
		options.Validate();

		string folder = RemoteEditRecovery.FolderIn(options.WorkFolder, leftover.Folder);

		RemoteEditRecovery.Examination examination;

		try
		{
			examination = await RemoteEditRecovery.ExamineAsync(folder, cancellationToken).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException)
		{
			throw new RemoteEditException(RemoteEditFailure.NotRecoverable, "The folder is gone.");
		}

		EditFolderLock? held = examination.Lock;

		try
		{
			RemoteEditLeftover now = examination.Leftover;

			if (now.Kind is RemoteEditLeftoverKind.InUse)
				throw new RemoteEditException(RemoteEditFailure.FolderInUse, "An edit that is open has the folder.");

			if (now.Kind is not (RemoteEditLeftoverKind.Unsent or RemoteEditLeftoverKind.Unchanged) || now.Journal is not { } journal || held is null || now.LocalPath is not { } local)
				throw new RemoteEditException(RemoteEditFailure.NotRecoverable, "The folder does not hold a working copy that can be taken up.");

			if (!string.Equals(journal.RemotePath, leftover.RemotePath, StringComparison.Ordinal) || !string.Equals(journal.Context, leftover.Context, StringComparison.Ordinal))
				throw new RemoteEditException(RemoteEditFailure.NotRecoverable, "The journal of the folder names another file or login than when the folder was found.");

			RemoteEditSession session = new(
				server: null,
				options,
				journal.RemotePath,
				folder,
				local,
				journal.Remote,
				journal.ContentSha256,
				new LocalStamp(journal.LocalLength, journal.LocalModifiedUtc),
				journal.Context,
				journal.OpenedUtc,
				held);

			session.SetState(now.Kind is RemoteEditLeftoverKind.Unsent ? RemoteEditState.Modified : RemoteEditState.Clean);
			held = null;

			return session;
		}
		finally
		{
			held?.Dispose();
		}
	}

	/// <summary>
	/// Looks at the working copy and says whether it differs from what was downloaded or saved last. A file that was only touched (its time changed, its content
	/// did not) is not a change.
	/// </summary>
	/// <exception cref="IOException">The working copy is held by a program that does not let it be read (on Windows, one that opened it exclusively): try again later.</exception>
	public async Task<RemoteEditState> RefreshAsync(CancellationToken cancellationToken = default)
	{
		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			ThrowIfClosed();

			if (State is RemoteEditState.Clean or RemoteEditState.Modified)
				SetState(await IsWorkingCopyModifiedAsync(cancellationToken).ConfigureAwait(false) ? RemoteEditState.Modified : RemoteEditState.Clean);

			return State;
		}
		finally
		{
			_ = _gate.Release();
		}
	}

	/// <summary>
	/// Makes <paramref name="server"/> the session that the following calls use: the one the session was opened with may have been lost, or returned to a pool that
	/// does not keep it for as long as a program edits the file. A call that is running keeps the session it started with; this waits for it.
	/// </summary>
	public async Task UseSessionAsync(IRemoteFileSession server, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(server);

		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			ThrowIfClosed();

			_server = server;
		}
		finally
		{
			_ = _gate.Release();
		}
	}

	/// <summary>
	/// Takes the server's version into the working copy when the working copy has no changes of its own and the server's file is another version (somebody changed it
	/// since it was downloaded or saved): what a person who opens the file again expects to see. A working copy with changes, one in conflict and one whose file is gone
	/// from the server are never touched.
	/// </summary>
	/// <returns><see langword="true"/> when the working copy was replaced.</returns>
	/// <exception cref="IOException">The working copy is held by a program that does not let it be replaced (on Windows): it stays as it was.</exception>
	/// <exception cref="RemoteEditException">The file changed on the server while it was downloaded: the working copy stays as it was.</exception>
	public async Task<bool> RefreshFromServerAsync(IProgress<RemoteTransferProgress>? progress = null, CancellationToken cancellationToken = default)
	{
		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			ThrowIfClosed();

			if (State is not RemoteEditState.Clean || await IsWorkingCopyModifiedAsync(cancellationToken).ConfigureAwait(false))
				return false;

			RemoteEntry? current = await TryStatRemoteAsync(cancellationToken).ConfigureAwait(false);

			if (current is not { Kind: RemoteEntryKind.File } || TryVersionOf(current) is not { } currentVersion || currentVersion.Matches(_remoteBaseline))
				return false;

			await TakeRemoteAsync(progress, cancellationToken).ConfigureAwait(false);

			return true;
		}
		finally
		{
			_ = _gate.Release();
		}
	}

	/// <summary>
	/// Puts the changes of the working copy on the server, unless the server's file is not the version that was downloaded.
	/// </summary>
	/// <returns>
	/// <see cref="RemoteEditSaveOutcome.Conflict"/> when somebody else changed or removed the file (the state is then <see cref="RemoteEditState.Conflict"/> and
	/// stays so until it is resolved; every later save says the same without asking the server again).
	/// </returns>
	/// <exception cref="RemoteFileException">The save failed on the server's side or on the way. The changes are not lost: the state is <see cref="RemoteEditState.Modified"/> and the call can be repeated.</exception>
	/// <exception cref="RemoteEditException">The working copy kept changing while it was copied.</exception>
	/// <exception cref="IOException">The working copy cannot be read (see <see cref="RefreshAsync"/>).</exception>
	public Task<RemoteEditSaveOutcome> SaveAsync(CancellationToken cancellationToken = default)
		=> SaveAsync(null, cancellationToken);

	/// <inheritdoc cref="SaveAsync(CancellationToken)"/>
	/// <param name="progress">Told how far the upload of the changes is.</param>
	/// <param name="cancellationToken">Cancels the save; the changes stay in the working copy and the server's file as it was.</param>
	public async Task<RemoteEditSaveOutcome> SaveAsync(IProgress<RemoteTransferProgress>? progress, CancellationToken cancellationToken)
	{
		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			ThrowIfClosed();

			if (State is RemoteEditState.Conflict)
				return RemoteEditSaveOutcome.Conflict;

			return await SaveCoreAsync(_remoteBaseline, expectRemote: true, force: false, progress, cancellationToken).ConfigureAwait(false);
		}
		finally
		{
			_ = _gate.Release();
		}
	}

	/// <summary>
	/// What the server has at the path now, for a caller that has to tell the user what the conflict is about: <see langword="null"/> when the file was
	/// removed. While the session is in conflict this is also the version that a decision is about: <see cref="ResolveConflictAsync(RemoteEditResolution, CancellationToken)"/> with
	/// <see cref="RemoteEditResolution.OverwriteRemote"/> replaces what was looked at last, and nothing newer.
	/// </summary>
	public async Task<RemoteEntry?> InspectRemoteAsync(CancellationToken cancellationToken = default)
	{
		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			ThrowIfClosed();

			RemoteEntry? current = await TryStatRemoteAsync(cancellationToken).ConfigureAwait(false);

			if (State is RemoteEditState.Conflict)
				_conflictSeen = ServerFile.Of(current);

			return current;
		}
		finally
		{
			_ = _gate.Release();
		}
	}

	/// <summary>
	/// Decides a <see cref="RemoteEditState.Conflict"/>. Either way the session is in step with the server afterwards, unless the answer is
	/// <see cref="RemoteEditSaveOutcome.Conflict"/> again: the file changed once more since the conflict was looked at (<see cref="InspectRemoteAsync"/>), and what
	/// nobody saw is not overwritten.
	/// </summary>
	/// <exception cref="InvalidOperationException">The session is not in conflict.</exception>
	public Task<RemoteEditSaveOutcome> ResolveConflictAsync(RemoteEditResolution resolution, CancellationToken cancellationToken = default)
		=> ResolveConflictAsync(resolution, null, cancellationToken);

	/// <inheritdoc cref="ResolveConflictAsync(RemoteEditResolution, CancellationToken)"/>
	/// <param name="resolution">What to do.</param>
	/// <param name="progress">Told how far the transfer is: the upload of the working copy, or the download of the server's version.</param>
	/// <param name="cancellationToken">Cancels the call; nothing is lost.</param>
	public async Task<RemoteEditSaveOutcome> ResolveConflictAsync(RemoteEditResolution resolution, IProgress<RemoteTransferProgress>? progress, CancellationToken cancellationToken)
	{
		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			ThrowIfClosed();

			if (State is not RemoteEditState.Conflict)
				throw new InvalidOperationException("The session is not in conflict.");

			switch (resolution)
			{
				case RemoteEditResolution.OverwriteRemote:
					{
						if (_conflictSeen is not { } seen)
						{
							// What the conflict is about is not known (the server could not be asked when it happened): look now, and let the caller decide again.
							_conflictSeen = ServerFile.Of(await TryStatRemoteAsync(cancellationToken).ConfigureAwait(false));

							return RemoteEditSaveOutcome.Conflict;
						}

						// Only what the conflict was about is replaced, which the server checks when the file is written: a file that changed (or came back) since is
						// another conflict, to be looked at. A file that was removed is put back by the working copy. Either way the working copy is sent, changed or
						// not: it is what was asked for.
						return seen.Exists
							? await SaveCoreAsync(seen.Version, expectRemote: true, force: true, progress, cancellationToken).ConfigureAwait(false)
							: await SaveCoreAsync(default, expectRemote: false, force: true, progress, cancellationToken).ConfigureAwait(false);
					}

				case RemoteEditResolution.TakeRemote:
					await TakeRemoteAsync(progress, cancellationToken).ConfigureAwait(false);

					return RemoteEditSaveOutcome.NothingToSave;

				default:
					throw new ArgumentOutOfRangeException(nameof(resolution));
			}
		}
		finally
		{
			_ = _gate.Release();
		}
	}

	/// <summary>
	/// Saves the working copy as a new file at <paramref name="remoteCopyPath"/>, which must not exist, and leaves the session as it is: the way out of a
	/// conflict that keeps both versions.
	/// </summary>
	/// <returns>What the server now has at the path.</returns>
	/// <exception cref="RemoteFileException"><see cref="RemoteFailureReason.AlreadyExists"/> when something is at the path.</exception>
	public Task<RemoteEntry> SaveCopyAsync(string remoteCopyPath, CancellationToken cancellationToken = default)
		=> SaveCopyAsync(remoteCopyPath, null, cancellationToken);

	/// <inheritdoc cref="SaveCopyAsync(string, CancellationToken)"/>
	/// <param name="remoteCopyPath">Where the copy goes.</param>
	/// <param name="progress">Told how far the upload is.</param>
	/// <param name="cancellationToken">Cancels the call; nothing is left on the server.</param>
	public async Task<RemoteEntry> SaveCopyAsync(string remoteCopyPath, IProgress<RemoteTransferProgress>? progress, CancellationToken cancellationToken)
	{
		RemotePaths.ThrowIfInvalid(remoteCopyPath, nameof(remoteCopyPath));
		RemotePaths.ThrowIfNamesNoEntry(remoteCopyPath, nameof(remoteCopyPath));

		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			ThrowIfClosed();

			StagedCopy staged = await StageAsync(force: true, cancellationToken).ConfigureAwait(false) ?? throw new InvalidOperationException("Nothing was staged.");

			try
			{
				return await Server.UploadFileAsync(staged.Path, remoteCopyPath, new RemoteUploadOptions { Overwrite = false }, progress, cancellationToken).ConfigureAwait(false);
			}
			finally
			{
				DeleteFile(staged.Path);
			}
		}
		finally
		{
			_ = _gate.Release();
		}
	}

	/// <summary>
	/// Ends the session and removes its folder, unless the working copy has changes that are not on the server (a session in conflict has them): then nothing is
	/// removed and the answer is <see langword="false"/>, unless <paramref name="discardChanges"/> says that the changes are not wanted.
	/// </summary>
	/// <returns><see langword="true"/> when the session is closed.</returns>
	public async Task<bool> CloseAsync(bool discardChanges = false, CancellationToken cancellationToken = default)
	{
		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			if (State is RemoteEditState.Closed)
				return true;

			if (!discardChanges && await HasUnsavedChangesAsync(cancellationToken).ConfigureAwait(false))
			{
				// The folder stays, and the next run finds it by its journal: that must say what is true now.
				if (_journalStale)
					await PersistAsync(strict: false).ConfigureAwait(false);

				return false;
			}

			// Windows does not remove a folder with a file open in it.
			ReleaseLock();
			DeleteFolder(_folder);
			SetState(RemoteEditState.Closed);

			return true;
		}
		finally
		{
			_ = _gate.Release();
		}
	}

	/// <summary>
	/// Ends the session without losing anything: the folder goes when the working copy has no unsaved changes and stays when it has. A caller that wants to
	/// be rid of them says so with <see cref="CloseAsync"/>.
	/// </summary>
	public async ValueTask DisposeAsync()
	{
		try
		{
			if (State is not RemoteEditState.Closed)
			{
				try
				{
					_ = await CloseAsync(discardChanges: false).ConfigureAwait(false);
				}
				catch (IOException)
				{
					// A working copy that cannot be read is not known to be unchanged: it stays.
				}
			}
		}
		finally
		{
			Volatile.Write(ref _state, (int)RemoteEditState.Closed);
			ReleaseLock();
		}
	}

	/// <summary>Ends the session the way a crash would: nothing is removed or written, and the folder is let go of. For tests of what is found afterwards.</summary>
	internal void Abandon()
	{
		Volatile.Write(ref _state, (int)RemoteEditState.Closed);
		ReleaseLock();
	}

	private void ReleaseLock()
		=> Interlocked.Exchange(ref _lock, null)?.Dispose();

	/// <summary>
	/// Writes what the folder is to remember: the baseline that the working copy is compared with. The caller holds the gate, or the session is not shared yet.
	/// </summary>
	/// <param name="strict">An edit that cannot be remembered must not start, so a failure is thrown; after a save the change is made already, and a journal that is a step behind
	/// costs no data (a run that finds it sees a conflict that is none, and asks), so a failure is noted and the write is tried again with the next change and when the session ends.</param>
	private async Task PersistAsync(bool strict)
	{
		try
		{
			await EditJournalFile.WriteAsync(
				_folder,
				new EditJournal(RemotePath, Path.GetFileName(LocalPath), _context, _remoteBaseline, _contentBaseline, _stampBaseline.Length, _stampBaseline.ModifiedUtc, _openedUtc),
				CancellationToken.None).ConfigureAwait(false);

			_journalStale = false;
		}
		catch (Exception ex) when (!strict && ex is IOException or UnauthorizedAccessException)
		{
			_journalStale = true;
		}
	}

	private async Task<RemoteEditSaveOutcome> SaveCoreAsync(RemoteFileVersion expected, bool expectRemote, bool force, IProgress<RemoteTransferProgress>? progress, CancellationToken cancellationToken)
	{
		StagedCopy? staged;

		try
		{
			staged = await StageAsync(force, cancellationToken).ConfigureAwait(false);
		}
		catch (RemoteEditException ex) when (ex.Reason is RemoteEditFailure.WorkingCopyKeepsChanging)
		{
			// It differs from the server's file, whatever else is not known about it.
			if (State is RemoteEditState.Clean)
				SetState(RemoteEditState.Modified);

			throw;
		}

		if (staged is null)
		{
			Volatile.Write(ref _lastError, null);
			SetState(RemoteEditState.Clean);

			return RemoteEditSaveOutcome.NothingToSave;
		}

		SetState(RemoteEditState.Saving);

		try
		{
			RemoteEntry saved = await Server.UploadFileAsync(
				staged.Path,
				RemotePath,
				new RemoteUploadOptions
				{
					ExpectedRemoteVersion = expectRemote ? expected : null,
					WriteDirectly = WritesInPlace,
					PreserveModifiedTime = true,
				},
				progress,
				cancellationToken).ConfigureAwait(false);

			_remoteBaseline = TryVersionOf(saved) ?? VersionOf(await StatRemoteAsync(cancellationToken).ConfigureAwait(false));
			_contentBaseline = staged.Content;
			_stampBaseline = staged.Source;
			_conflictSeen = null;
			Volatile.Write(ref _lastError, null);
			await PersistAsync(strict: false).ConfigureAwait(false);

			// The program may have written again while the copy was on its way.
			SetState(await IsWorkingCopyModifiedAsync(CancellationToken.None).ConfigureAwait(false) ? RemoteEditState.Modified : RemoteEditState.Clean);

			return RemoteEditSaveOutcome.Saved;
		}
		catch (RemoteFileException ex) when (ex.Reason is RemoteFailureReason.Conflict || (!expectRemote && ex.Reason is RemoteFailureReason.AlreadyExists))
		{
			// Somebody else wrote the file, or (when it was removed and is being put back) created it again. What the server has now is what the decision is about.
			_conflictSeen = null;
			Volatile.Write(ref _lastError, null);
			SetState(RemoteEditState.Conflict);
			_conflictSeen = await LookAtRemoteAsync(cancellationToken).ConfigureAwait(false);

			return RemoteEditSaveOutcome.Conflict;
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			Volatile.Write(ref _lastError, ex);
			SetState(RemoteEditState.Modified);

			throw;
		}
		catch (OperationCanceledException)
		{
			SetState(RemoteEditState.Modified);

			throw;
		}
		finally
		{
			DeleteFile(staged.Path);
		}
	}

	/// <summary>
	/// What identifies one version of a remote file for the conflict checks: its size and a modification time that is exact to the second. A server whose listing gives neither cannot have a file
	/// edited safely, because a change on the server would never be noticed.
	/// </summary>
	/// <exception cref="RemoteEditException"><see cref="RemoteEditFailure.NoVersion"/>.</exception>
	private static RemoteFileVersion VersionOf(RemoteEntry entry)
		=> TryVersionOf(entry) ?? throw new RemoteEditException(RemoteEditFailure.NoVersion, "The server lists no size or no exact modification time for the file, so a change on the server could not be noticed.");

	private static RemoteFileVersion? TryVersionOf(RemoteEntry entry)
		=> RemoteFileVersion.Of(entry) is { IsExact: true } version ? version : null;

	private Task<RemoteEntry> StatRemoteAsync(CancellationToken cancellationToken)
		=> Server.StatAsync(RemotePath, cancellationToken);

	private async Task<RemoteEntry?> TryStatRemoteAsync(CancellationToken cancellationToken)
	{
		try
		{
			return await Server.StatAsync(RemotePath, cancellationToken).ConfigureAwait(false);
		}
		catch (RemoteFileException ex) when (ex.Reason is RemoteFailureReason.NotFound)
		{
			return null;
		}
	}

	/// <summary>What the server has now, or <see langword="null"/> when that cannot be found out (the next decision looks again).</summary>
	private async Task<ServerFile?> LookAtRemoteAsync(CancellationToken cancellationToken)
	{
		try
		{
			return ServerFile.Of(await TryStatRemoteAsync(cancellationToken).ConfigureAwait(false));
		}
		catch (RemoteFileException)
		{
			return null;
		}
	}

	private async Task TakeRemoteAsync(IProgress<RemoteTransferProgress>? progress, CancellationToken cancellationToken)
	{
		IRemoteFileSession server = Server;
		RemoteEntry before = await server.StatAsync(RemotePath, cancellationToken).ConfigureAwait(false);
		string reload = Path.Combine(_folder, $".reload-{Guid.NewGuid():N}");

		try
		{
			_ = await server.DownloadFileAsync(RemotePath, reload, new RemoteDownloadOptions { Resume = false, PreserveModifiedTime = true }, progress, cancellationToken).ConfigureAwait(false);

			RemoteEntry after = await server.StatAsync(RemotePath, cancellationToken).ConfigureAwait(false);

			RemoteFileVersion afterVersion = VersionOf(after);

			if (!VersionOf(before).Matches(afterVersion))
				throw new RemoteEditException(RemoteEditFailure.ChangedWhileDownloading, "The file changed on the server while it was downloaded.");

			byte[] content = await HashAsync(reload, cancellationToken).ConfigureAwait(false);
			MakePrivate(reload);

			// On Windows this fails while a program holds the working copy open; the conflict stays as it was.
			File.Move(reload, LocalPath, overwrite: true);

			FileInfo info = new(LocalPath);
			_remoteBaseline = afterVersion;
			_contentBaseline = content;
			_stampBaseline = new LocalStamp(info.Length, info.LastWriteTimeUtc);
			_conflictSeen = null;
			await PersistAsync(strict: false).ConfigureAwait(false);
			SetState(RemoteEditState.Clean);
		}
		finally
		{
			DeleteFile(reload);
		}
	}

	/// <summary>A working copy that is gone has no changes to lose.</summary>
	private async Task<bool> HasUnsavedChangesAsync(CancellationToken cancellationToken)
	{
		try
		{
			return await IsWorkingCopyModifiedAsync(cancellationToken).ConfigureAwait(false);
		}
		catch (FileNotFoundException)
		{
			return false;
		}
	}

	/// <summary>Whether the working copy differs from the baseline: its size and time first (cheap), its content when those differ.</summary>
	private async Task<bool> IsWorkingCopyModifiedAsync(CancellationToken cancellationToken)
	{
		FileInfo info = new(LocalPath);

		if (!info.Exists)
			throw new FileNotFoundException("The working copy is gone.", LocalPath);

		LocalStamp stamp = new(info.Length, info.LastWriteTimeUtc);

		if (stamp == _stampBaseline)
			return false;

		byte[] content = await HashAsync(LocalPath, cancellationToken).ConfigureAwait(false);

		if (CryptographicOperations.FixedTimeEquals(content, _contentBaseline))
		{
			// Touched, or saved with the same content: the new time is the baseline from now on.
			_stampBaseline = stamp;

			return false;
		}

		return true;
	}

	/// <summary>
	/// Copies the working copy into a private file next to it, hashing as it goes, so that what is sent cannot change under the transfer. A copy during which
	/// the working copy changed is made again. <see langword="null"/> when there is nothing to save, unless <paramref name="force"/> asks for the copy anyway.
	/// </summary>
	private async Task<StagedCopy?> StageAsync(bool force, CancellationToken cancellationToken)
	{
		for (int attempt = 0; attempt < MaxStageAttempts; attempt++)
		{
			FileInfo before = new(LocalPath);

			if (!before.Exists)
				throw new FileNotFoundException("The working copy is gone.", LocalPath);

			LocalStamp stamp = new(before.Length, before.LastWriteTimeUtc);

			if (!force && stamp == _stampBaseline)
				return null;

			string stage = Path.Combine(_folder, $".stage-{Guid.NewGuid():N}");
			byte[] content;

			try
			{
				content = await CopyAsync(LocalPath, stage, cancellationToken).ConfigureAwait(false);
			}
			catch
			{
				DeleteFile(stage);

				throw;
			}

			FileInfo after = new(LocalPath);

			if (new LocalStamp(after.Length, after.LastWriteTimeUtc) != stamp)
			{
				DeleteFile(stage);
				await Task.Delay(StageRetryDelay, cancellationToken).ConfigureAwait(false);

				continue;
			}

			if (!force && CryptographicOperations.FixedTimeEquals(content, _contentBaseline))
			{
				DeleteFile(stage);
				_stampBaseline = stamp;

				return null;
			}

			File.SetLastWriteTimeUtc(stage, stamp.ModifiedUtc);

			return new StagedCopy(stage, content, stamp);
		}

		throw new RemoteEditException(RemoteEditFailure.WorkingCopyKeepsChanging, "The working copy kept changing while it was copied.");
	}

	private static async Task<byte[]> CopyAsync(string source, string destination, CancellationToken cancellationToken)
	{
		await using FileStream input = OpenForReading(source);
		await using FileStream output = new(destination, new FileStreamOptions
		{
			Mode = FileMode.CreateNew,
			Access = FileAccess.Write,
			Share = FileShare.None,
			Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
		});

		MakePrivate(destination);

		using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
		byte[] buffer = new byte[81920];
		int read;

		while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
		{
			hash.AppendData(buffer, 0, read);
			await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
		}

		await output.FlushAsync(cancellationToken).ConfigureAwait(false);

		return hash.GetHashAndReset();
	}

	internal static async Task<byte[]> HashAsync(string path, CancellationToken cancellationToken)
	{
		await using FileStream input = OpenForReading(path);

		return await SHA256.HashDataAsync(input, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>Opened so that the program that edits the file is not stopped by it, and so that a program that replaces the file does not fail.</summary>
	private static FileStream OpenForReading(string path)
		=> new(path, new FileStreamOptions
		{
			Mode = FileMode.Open,
			Access = FileAccess.Read,
			Share = FileShare.ReadWrite | FileShare.Delete,
			Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
		});

	private static string CreateWorkFolder(string root)
	{
		string parent = Path.GetFullPath(root);
		CreatePrivateDirectory(parent);

		for (int attempt = 0; attempt < 10; attempt++)
		{
			string folder = Path.Combine(parent, Guid.NewGuid().ToString("N")[..12]);

			if (Directory.Exists(folder))
				continue;

			CreatePrivateDirectory(folder);

			return folder;
		}

		throw new IOException("No unused folder name was found.");
	}

	/// <summary>On Windows the folders of the user's local application data are private already; elsewhere the mode says so.</summary>
	private static void CreatePrivateDirectory(string path)
	{
		if (OperatingSystem.IsWindows())
			_ = Directory.CreateDirectory(path);
		else
			_ = Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
	}

	private static void MakePrivate(string file)
	{
		if (!OperatingSystem.IsWindows())
			File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
	}

	private static void DeleteFolder(string folder)
	{
		try
		{
			Directory.Delete(folder, recursive: true);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			// A program still holds a file of it. What is left is a folder of this application's own work area and holds nothing that was not on the server.
		}
	}

	private static void DeleteFile(string path)
	{
		try
		{
			File.Delete(path);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			// A private file of the session in its own folder; removed with the folder.
		}
	}

	private void ThrowIfClosed()
		=> ObjectDisposedException.ThrowIf(State is RemoteEditState.Closed, this);

	private void SetState(RemoteEditState state)
		=> Volatile.Write(ref _state, (int)state);

	private readonly record struct LocalStamp(long Length, DateTime ModifiedUtc);

	/// <summary>What the server has at the path: a file of some version, or nothing.</summary>
	private readonly record struct ServerFile(bool Exists, RemoteFileVersion Version)
	{
		public static ServerFile Of(RemoteEntry? entry)
			=> entry is null ? default : new ServerFile(true, TryVersionOf(entry) ?? default);
	}

	private sealed record StagedCopy(string Path, byte[] Content, LocalStamp Source);
}
