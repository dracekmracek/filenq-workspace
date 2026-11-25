// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;

namespace FilenQ.RemoteFiles.Sync;

/// <summary>
/// Does what a <see cref="SyncPlan"/> says, one action after the other over one session. Each action is checked again just before it is done: a file that is another version than the one that was
/// compared (somebody saved it in between) is neither replaced nor deleted, and the action fails with a reason that says so. The failure of one action is recorded and the rest goes on, unless the
/// caller asked to stop; a lost connection, a timeout, a server that is closing or has no room, a disk that is full, a cancel and a closed session end the run.
/// </summary>
internal static class SyncExecutor
{
	public static async Task<SyncResult> RunAsync(IRemoteFileSession session, SyncPlan plan, bool stopOnError, IProgress<SyncProgress>? progress, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();

		SyncTally tally = new(plan, progress, plan.Options.ProgressInterval);

		foreach (SyncAction action in plan.Actions)
		{
			cancellationToken.ThrowIfCancellationRequested();
			tally.Begin(action.RelativePath);

			try
			{
				await DoAsync(session, action, tally, cancellationToken).ConfigureAwait(false);
			}
			catch (Exception ex) when (RemoteFolderTransfer.IsFailureOfOneEntry(ex))
			{
				tally.Failed(action.RelativePath, ex);

				if (stopOnError)
					throw;
			}
		}

		return tally.Finish();
	}

	private static Task DoAsync(IRemoteFileSession session, SyncAction action, SyncTally tally, CancellationToken cancellationToken)
		=> action.Kind switch
		{
			SyncActionKind.CreateRemoteFolder => CreateRemoteFolderAsync(session, action, tally, cancellationToken),
			SyncActionKind.CreateLocalFolder => CreateLocalFolderAsync(action, tally),
			SyncActionKind.Upload => UploadAsync(session, action, tally, cancellationToken),
			SyncActionKind.Download => DownloadAsync(session, action, tally, cancellationToken),
			SyncActionKind.DeleteRemoteFile => DeleteRemoteAsync(session, action, tally, folder: false, cancellationToken),
			SyncActionKind.DeleteRemoteFolder => DeleteRemoteAsync(session, action, tally, folder: true, cancellationToken),
			SyncActionKind.DeleteLocalFile => DeleteLocalFileAsync(action, tally),
			_ => DeleteLocalFolderAsync(action, tally),
		};

	private static async Task CreateRemoteFolderAsync(IRemoteFileSession session, SyncAction action, SyncTally tally, CancellationToken cancellationToken)
	{
		try
		{
			// The folder that was asked for may need its parents; every other one is made below a folder that was made before it.
			await session.CreateDirectoryAsync(action.RemotePath, createParents: action.RelativePath.Length is 0, cancellationToken).ConfigureAwait(false);
		}
		catch (RemoteFileException ex) when (ex.Reason is RemoteFailureReason.AlreadyExists)
		{
			RemoteEntry existing = await session.StatAsync(action.RemotePath, cancellationToken).ConfigureAwait(false);

			if (existing.Kind is not RemoteEntryKind.Directory)
				throw new RemoteFileException(RemoteFailureReason.AlreadyExists, "A file is on the server where a folder is needed.", action.RemotePath);

			tally.Skipped();

			return;
		}

		tally.FolderCreated();
	}

	private static Task CreateLocalFolderAsync(SyncAction action, SyncTally tally)
	{
		_ = Directory.CreateDirectory(action.LocalPath);
		tally.FolderCreated();

		return Task.CompletedTask;
	}

	private static async Task UploadAsync(IRemoteFileSession session, SyncAction action, SyncTally tally, CancellationToken cancellationToken)
	{
		// A file that was there is replaced only if it is still the one that was compared (the session says Conflict when it is not); one that was not there is not allowed to appear.
		RemoteUploadOptions options = action.RemoteVersion is { } expected
			? new RemoteUploadOptions { ExpectedRemoteVersion = expected }
			: new RemoteUploadOptions { Overwrite = action.Reason is not SyncReason.Missing };

		RemoteEntry uploaded = await session.UploadFileAsync(action.LocalPath, action.RemotePath, options, tally.ForFile(), cancellationToken).ConfigureAwait(false);

		tally.Uploaded(uploaded.Size ?? action.Size);
	}

	private static async Task DownloadAsync(IRemoteFileSession session, SyncAction action, SyncTally tally, CancellationToken cancellationToken)
	{
		if (action.LocalVersion is { } planned && !IsSameLocalFile(action.LocalPath, planned))
			throw new IOException("The file on this computer changed after the comparison and is not replaced.");

		RemoteDownloadResult downloaded = await session.DownloadFileAsync(
			action.RemotePath,
			action.LocalPath,
			new RemoteDownloadOptions { Overwrite = action.LocalVersion is not null, PreserveModifiedTime = true },
			tally.ForFile(),
			cancellationToken).ConfigureAwait(false);

		tally.Downloaded(downloaded.Bytes);
	}

	private static async Task DeleteRemoteAsync(IRemoteFileSession session, SyncAction action, SyncTally tally, bool folder, CancellationToken cancellationToken)
	{
		RemoteEntry current;

		try
		{
			current = await session.StatAsync(action.RemotePath, cancellationToken).ConfigureAwait(false);
		}
		catch (RemoteFileException ex) when (ex.Reason is RemoteFailureReason.NotFound)
		{
			// Gone already: what was to be deleted is not there, which is what the person wanted, and not something this run did.
			tally.Skipped();

			return;
		}

		if (current.Kind is not (RemoteEntryKind.Directory or RemoteEntryKind.File) || (current.Kind is RemoteEntryKind.Directory) != folder)
			throw new RemoteFileException(RemoteFailureReason.Conflict, "What is on the server is not what was compared and is not deleted.", action.RemotePath);

		if (!folder && action.RemoteVersion is { } planned && RemoteFileVersion.Of(current) is { } now && !now.Matches(planned))
			throw new RemoteFileException(RemoteFailureReason.Conflict, "The file on the server changed after the comparison and is not deleted.", action.RemotePath);

		await session.DeleteAsync(action.RemotePath, recursive: false, cancellationToken).ConfigureAwait(false);

		tally.Deleted(folder);
	}

	private static Task DeleteLocalFileAsync(SyncAction action, SyncTally tally)
	{
		FileInfo info = new(action.LocalPath);

		if (!info.Exists && info.LinkTarget is null)
		{
			tally.Skipped();

			return Task.CompletedTask;
		}

		if (info.LinkTarget is not null || (action.LocalVersion is { } planned && !IsSameLocalFile(action.LocalPath, planned)))
			throw new IOException("The file on this computer changed after the comparison and is not deleted.");

		info.Delete();
		tally.Deleted(folder: false);

		return Task.CompletedTask;
	}

	private static Task DeleteLocalFolderAsync(SyncAction action, SyncTally tally)
	{
		DirectoryInfo info = new(action.LocalPath);

		if (!info.Exists)
		{
			tally.Skipped();

			return Task.CompletedTask;
		}

		if (info.LinkTarget is not null)
			throw new IOException("The folder on this computer is a link now and is not deleted.");

		// Not recursive: what is still inside was not in the plan, and a folder that holds it stays.
		info.Delete(recursive: false);
		tally.Deleted(folder: true);

		return Task.CompletedTask;
	}

	private static bool IsSameLocalFile(string path, RemoteFileVersion planned)
	{
		FileInfo info = new(path);

		return info.Exists
			&& info.LinkTarget is null
			&& info.Length == planned.Size
			&& new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero).UtcTicks == planned.Modified.UtcTicks;
	}

	/// <summary>The numbers of a run, and the progress that is told about them: at most once in <c>interval</c> and once at the end.</summary>
	private sealed class SyncTally(SyncPlan plan, IProgress<SyncProgress>? progress, TimeSpan interval)
	{
		private readonly Lock _gate = new();
		private readonly List<RemoteTransferFailure> _failures = [];
		private readonly long _bytesTotal = plan.BytesToUpload + plan.BytesToDownload;
		private int _done;
		private int _failed;
		private int _uploaded;
		private int _downloaded;
		private int _foldersCreated;
		private int _filesDeleted;
		private int _foldersDeleted;
		private long _bytesCompleted;
		private long _currentBytes;
		private string? _current;
		private long? _lastReport;

		public void Begin(string relativePath)
		{
			lock (_gate)
			{
				_current = relativePath;
				_currentBytes = 0;
			}

			Report();
		}

		public IProgress<RemoteTransferProgress> ForFile()
			=> new FileProgress(this);

		/// <summary>An action whose goal was reached before it was done: it counts as done, and not as something that this run did.</summary>
		public void Skipped()
		{
			lock (_gate)
				_done++;

			Report();
		}

		public void FolderCreated()
		{
			lock (_gate)
			{
				_done++;
				_foldersCreated++;
			}

			Report();
		}

		public void Uploaded(long bytes)
		{
			lock (_gate)
			{
				_done++;
				_uploaded++;
				_bytesCompleted += bytes;
				_currentBytes = 0;
			}

			Report();
		}

		public void Downloaded(long bytes)
		{
			lock (_gate)
			{
				_done++;
				_downloaded++;
				_bytesCompleted += bytes;
				_currentBytes = 0;
			}

			Report();
		}

		public void Deleted(bool folder)
		{
			lock (_gate)
			{
				_done++;

				if (folder)
					_foldersDeleted++;
				else
					_filesDeleted++;
			}

			Report();
		}

		public void Failed(string relativePath, Exception error)
		{
			lock (_gate)
			{
				_done++;
				_failed++;
				_currentBytes = 0;

				if (_failures.Count < SyncOptions.MaxProblemsKept)
					_failures.Add(new RemoteTransferFailure(relativePath, error));
			}

			Report();
		}

		public SyncResult Finish()
		{
			Report(force: true);

			lock (_gate)
				return new SyncResult(_uploaded, _downloaded, _foldersCreated, _filesDeleted, _foldersDeleted, _bytesCompleted, _failed, [.. _failures]);
		}

		private void OnFileProgress(long bytes)
		{
			lock (_gate)
				_currentBytes = bytes;

			Report();
		}

		private void Report(bool force = false)
		{
			if (progress is null)
				return;

			SyncProgress snapshot;

			lock (_gate)
			{
				long now = Stopwatch.GetTimestamp();

				if (!force && _lastReport is { } last && Stopwatch.GetElapsedTime(last, now) < interval)
					return;

				_lastReport = now;
				snapshot = new SyncProgress(_done, plan.Actions.Count, _failed, _bytesCompleted + _currentBytes, _bytesTotal, _current);
			}

			progress.Report(snapshot);
		}

		private sealed class FileProgress(SyncTally owner) : IProgress<RemoteTransferProgress>
		{
			public void Report(RemoteTransferProgress value)
				=> owner.OnFileProgress(value.BytesTransferred);
		}
	}
}
