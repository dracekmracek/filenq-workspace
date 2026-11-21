// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Security.Cryptography;

namespace FilenQ.Sftp;

/// <summary>
/// A file on the server that is opened for editing: it is downloaded into a folder of its own, a program edits that working copy, and a save puts the changes
/// back without replacing what somebody else did in the meantime. The session decides nothing about the program that edits (that is the caller's, which
/// opens <see cref="LocalPath"/> and asks for a save when it wants one); it knows what was downloaded, whether the working copy differs from it and whether the
/// server's file still is the version that was downloaded.
/// <para>
/// Changes are never lost quietly. A save puts the working copy into a private copy first, so what is sent cannot change under the transfer, and the server's
/// file is replaced only when it still is the version that was downloaded (<see cref="SftpUploadOptions.ExpectedRemoteVersion"/>); otherwise the session is in
/// conflict and waits for the caller. A session that is disposed with unsaved changes keeps its folder, and so do they.
/// </para>
/// A session is not tied to a connection: every call uses the <see cref="SftpSession"/> it was opened with, or the one that <see cref="UseSessionAsync"/> gave it last,
/// which must be usable for the call.
/// </summary>
public sealed class RemoteEditSession : IAsyncDisposable
{
	private const int MaxStageAttempts = 3;

	/// <summary>The longest path that programs which do not take long paths can open, less a margin; a file name is cut to fit what the folder leaves.</summary>
	private const int MaxLocalPathLength = 240;

	private static readonly TimeSpan StageRetryDelay = TimeSpan.FromMilliseconds(250);

	private SftpSession _sftp;
	private readonly RemoteEditOptions _options;
	private readonly string _folder;
	private readonly SemaphoreSlim _gate = new(1, 1);
	private SftpFileVersion _remoteBaseline;
	private byte[] _contentBaseline;
	private LocalStamp _stampBaseline;
	private ServerFile? _conflictSeen;
	private Exception? _lastError;
	private int _state;

	private RemoteEditSession(SftpSession sftp, RemoteEditOptions options, string remotePath, string folder, string localPath, SftpFileVersion remote, byte[] content, LocalStamp stamp)
	{
		_sftp = sftp;
		_options = options;
		_folder = folder;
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
	/// Downloads <paramref name="remotePath"/> into a new working copy. Nothing is left behind when it fails.
	/// </summary>
	/// <exception cref="RemoteEditException">The file is too large, or changed while it was downloaded.</exception>
	/// <exception cref="SftpOperationException">The path does not exist, is no regular file (<see cref="SftpFailureReason.NotAFile"/>), or the server or connection failed.</exception>
	public static async Task<RemoteEditSession> OpenAsync(
		SftpSession sftp,
		string remotePath,
		RemoteEditOptions options,
		IProgress<SftpTransferProgress>? progress = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(sftp);
		ArgumentNullException.ThrowIfNull(options);
		SftpPath.ThrowIfInvalid(remotePath, nameof(remotePath));
		SftpPath.ThrowIfNamesNoEntry(remotePath, nameof(remotePath));
		options.Validate();

		string remote = SftpPath.Normalize(remotePath);
		SftpEntry entry = await sftp.StatAsync(remote, cancellationToken).ConfigureAwait(false);

		if (entry.Kind is not SftpEntryKind.File)
			throw new SftpOperationException(SftpFailureReason.NotAFile, "The remote path is not a regular file.", remote);

		if (entry.Size > options.MaxFileSize)
			throw new RemoteEditException(RemoteEditFailure.TooLarge, "The file is larger than the limit for editing.");

		string folder = CreateWorkFolder(options.WorkFolder);

		try
		{
			int nameBudget = Math.Clamp(MaxLocalPathLength - folder.Length - 1, LocalFileName.MinMaxBytes, LocalFileName.MaxBytes);
			string local = Path.Combine(folder, LocalFileName.Map(SftpPath.GetName(remote), nameBudget).Name);

			// The working copy has the time of the file on the server, which is what the user sees in the program that opens it; any save by a program has another.
			_ = await sftp.DownloadFileAsync(remote, local, new SftpDownloadOptions { Resume = false, PreserveModifiedTime = true }, progress, cancellationToken).ConfigureAwait(false);

			// One version, or none: a file that changed while it was read is not a working copy of anything.
			SftpEntry after = await sftp.StatAsync(remote, cancellationToken).ConfigureAwait(false);

			if (!SftpFileVersion.Of(entry).Matches(SftpFileVersion.Of(after)))
				throw new RemoteEditException(RemoteEditFailure.ChangedWhileDownloading, "The file changed on the server while it was downloaded.");

			MakePrivate(local);

			FileInfo info = new(local);
			byte[] content = await HashAsync(local, cancellationToken).ConfigureAwait(false);

			return new RemoteEditSession(sftp, options, remote, folder, local, SftpFileVersion.Of(after), content, new LocalStamp(info.Length, info.LastWriteTimeUtc));
		}
		catch
		{
			DeleteFolder(folder);

			throw;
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
	/// Makes <paramref name="sftp"/> the session that the following calls use: the one the session was opened with may have been lost, or returned to a pool that
	/// does not keep it for as long as a program edits the file. A call that is running keeps the session it started with; this waits for it.
	/// </summary>
	public async Task UseSessionAsync(SftpSession sftp, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(sftp);

		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			ThrowIfClosed();

			_sftp = sftp;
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
	public async Task<bool> RefreshFromServerAsync(IProgress<SftpTransferProgress>? progress = null, CancellationToken cancellationToken = default)
	{
		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			ThrowIfClosed();

			if (State is not RemoteEditState.Clean || await IsWorkingCopyModifiedAsync(cancellationToken).ConfigureAwait(false))
				return false;

			SftpEntry? current = await TryStatRemoteAsync(cancellationToken).ConfigureAwait(false);

			if (current is not { Kind: SftpEntryKind.File } || SftpFileVersion.Of(current).Matches(_remoteBaseline))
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
	/// <exception cref="SftpOperationException">The save failed on the server's side or on the way. The changes are not lost: the state is <see cref="RemoteEditState.Modified"/> and the call can be repeated.</exception>
	/// <exception cref="RemoteEditException">The working copy kept changing while it was copied.</exception>
	/// <exception cref="IOException">The working copy cannot be read (see <see cref="RefreshAsync"/>).</exception>
	public Task<RemoteEditSaveOutcome> SaveAsync(CancellationToken cancellationToken = default)
		=> SaveAsync(null, cancellationToken);

	/// <inheritdoc cref="SaveAsync(CancellationToken)"/>
	/// <param name="progress">Told how far the upload of the changes is.</param>
	/// <param name="cancellationToken">Cancels the save; the changes stay in the working copy and the server's file as it was.</param>
	public async Task<RemoteEditSaveOutcome> SaveAsync(IProgress<SftpTransferProgress>? progress, CancellationToken cancellationToken)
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
	public async Task<SftpEntry?> InspectRemoteAsync(CancellationToken cancellationToken = default)
	{
		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			ThrowIfClosed();

			SftpEntry? current = await TryStatRemoteAsync(cancellationToken).ConfigureAwait(false);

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
	public async Task<RemoteEditSaveOutcome> ResolveConflictAsync(RemoteEditResolution resolution, IProgress<SftpTransferProgress>? progress, CancellationToken cancellationToken)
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
	/// <exception cref="SftpOperationException"><see cref="SftpFailureReason.AlreadyExists"/> when something is at the path.</exception>
	public Task<SftpEntry> SaveCopyAsync(string remoteCopyPath, CancellationToken cancellationToken = default)
		=> SaveCopyAsync(remoteCopyPath, null, cancellationToken);

	/// <inheritdoc cref="SaveCopyAsync(string, CancellationToken)"/>
	/// <param name="remoteCopyPath">Where the copy goes.</param>
	/// <param name="progress">Told how far the upload is.</param>
	/// <param name="cancellationToken">Cancels the call; nothing is left on the server.</param>
	public async Task<SftpEntry> SaveCopyAsync(string remoteCopyPath, IProgress<SftpTransferProgress>? progress, CancellationToken cancellationToken)
	{
		SftpPath.ThrowIfInvalid(remoteCopyPath, nameof(remoteCopyPath));
		SftpPath.ThrowIfNamesNoEntry(remoteCopyPath, nameof(remoteCopyPath));

		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			ThrowIfClosed();

			StagedCopy staged = await StageAsync(force: true, cancellationToken).ConfigureAwait(false) ?? throw new InvalidOperationException("Nothing was staged.");

			try
			{
				return await _sftp.UploadFileAsync(staged.Path, remoteCopyPath, new SftpUploadOptions { Overwrite = false }, progress, cancellationToken).ConfigureAwait(false);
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
				return false;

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
		}
	}

	private async Task<RemoteEditSaveOutcome> SaveCoreAsync(SftpFileVersion expected, bool expectRemote, bool force, IProgress<SftpTransferProgress>? progress, CancellationToken cancellationToken)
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
			SftpEntry saved = await _sftp.UploadFileAsync(
				staged.Path,
				RemotePath,
				new SftpUploadOptions
				{
					ExpectedRemoteVersion = expectRemote ? expected : null,
					WriteDirectly = _options.WriteInPlace,
					PreserveModifiedTime = true,
				},
				progress,
				cancellationToken).ConfigureAwait(false);

			_remoteBaseline = SftpFileVersion.Of(saved);
			_contentBaseline = staged.Content;
			_stampBaseline = staged.Source;
			_conflictSeen = null;
			Volatile.Write(ref _lastError, null);

			// The program may have written again while the copy was on its way.
			SetState(await IsWorkingCopyModifiedAsync(CancellationToken.None).ConfigureAwait(false) ? RemoteEditState.Modified : RemoteEditState.Clean);

			return RemoteEditSaveOutcome.Saved;
		}
		catch (SftpOperationException ex) when (ex.Reason is SftpFailureReason.Conflict || (!expectRemote && ex.Reason is SftpFailureReason.AlreadyExists))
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

	private async Task<SftpEntry?> TryStatRemoteAsync(CancellationToken cancellationToken)
	{
		try
		{
			return await _sftp.StatAsync(RemotePath, cancellationToken).ConfigureAwait(false);
		}
		catch (SftpOperationException ex) when (ex.Reason is SftpFailureReason.NotFound)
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
		catch (SftpOperationException)
		{
			return null;
		}
	}

	private async Task TakeRemoteAsync(IProgress<SftpTransferProgress>? progress, CancellationToken cancellationToken)
	{
		SftpEntry before = await _sftp.StatAsync(RemotePath, cancellationToken).ConfigureAwait(false);
		string reload = Path.Combine(_folder, $".reload-{Guid.NewGuid():N}");

		try
		{
			_ = await _sftp.DownloadFileAsync(RemotePath, reload, new SftpDownloadOptions { Resume = false, PreserveModifiedTime = true }, progress, cancellationToken).ConfigureAwait(false);

			SftpEntry after = await _sftp.StatAsync(RemotePath, cancellationToken).ConfigureAwait(false);

			if (!SftpFileVersion.Of(before).Matches(SftpFileVersion.Of(after)))
				throw new RemoteEditException(RemoteEditFailure.ChangedWhileDownloading, "The file changed on the server while it was downloaded.");

			byte[] content = await HashAsync(reload, cancellationToken).ConfigureAwait(false);
			MakePrivate(reload);

			// On Windows this fails while a program holds the working copy open; the conflict stays as it was.
			File.Move(reload, LocalPath, overwrite: true);

			FileInfo info = new(LocalPath);
			_remoteBaseline = SftpFileVersion.Of(after);
			_contentBaseline = content;
			_stampBaseline = new LocalStamp(info.Length, info.LastWriteTimeUtc);
			_conflictSeen = null;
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

	private static async Task<byte[]> HashAsync(string path, CancellationToken cancellationToken)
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
	private readonly record struct ServerFile(bool Exists, SftpFileVersion Version)
	{
		public static ServerFile Of(SftpEntry? entry)
			=> entry is null ? default : new ServerFile(true, SftpFileVersion.Of(entry));
	}

	private sealed record StagedCopy(string Path, byte[] Content, LocalStamp Source);
}
