// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace FilenQ.RemoteFiles;

/// <summary>
/// Folder transfers over any <see cref="IRemoteFileSession"/>: one engine for every protocol. A transfer follows a plan (<see cref="RemoteFolderPlanner"/>) one step after the other, with the
/// calls of the session that transfers single files.
/// </summary>
public static class RemoteFolderTransfer
{
	private const int MaxRecordedEntries = 1000;

	private const int ErrorDiskFull = unchecked((int)0x80070070);
	private const int ErrorHandleDiskFull = unchecked((int)0x80070027);
	private const int NoSpaceLeftOnDevice = 28;

	/// <summary>
	/// Downloads a folder with everything in it. Names that the local side cannot have are mapped (<see cref="LocalFileName"/>), and two remote names that come out as the same local name get a
	/// number, so that nothing overwrites anything else. Symbolic links and special files are left out (<see cref="RemoteSkipReason"/>): a link is never followed, so a tree cannot lead the transfer
	/// out of its folder or round in a circle. A local folder that is a link is not written through either; the entry fails. Files are transferred one after the other, each as
	/// <see cref="IRemoteFileSession.DownloadFileAsync"/> does it (part file, resume, replace in one step).
	/// </summary>
	/// <remarks>
	/// The local folder is created when it does not exist. Folders at the destination are merged with. A failure of one file or folder is recorded in the result and the rest goes on, unless
	/// <see cref="RemoteFolderTransferOptions.StopOnError"/> is set; a lost connection ends the call with an exception whichever it is. Cancellation throws; what was transferred before stays, and
	/// a file that was in progress leaves a part file that the next call continues. A protocol that must close the connection to cancel a transfer (FTP) ends the session with it.
	/// </remarks>
	/// <exception cref="RemoteFileException">
	/// <see cref="RemoteFailureReason.NotFound"/> or <see cref="RemoteFailureReason.NotADirectory"/> for the remote folder, <see cref="RemoteFailureReason.FolderTooLarge"/> for a tree with more
	/// folders than <see cref="RemoteFolderTransferOptions.MaxFolders"/>, or the connection failed.
	/// </exception>
	/// <exception cref="IOException">The local folder is a file or cannot be created.</exception>
	public static async Task<RemoteFolderTransferResult> DownloadFolderAsync(
		this IRemoteFileSession session,
		string remoteFolder,
		string localFolder,
		RemoteFolderTransferOptions? options = null,
		IProgress<RemoteFolderTransferProgress>? progress = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(session);
		ArgumentException.ThrowIfNullOrEmpty(remoteFolder);
		ArgumentException.ThrowIfNullOrWhiteSpace(localFolder);
		options ??= new RemoteFolderTransferOptions();
		options.Validate();
		cancellationToken.ThrowIfCancellationRequested();

		RemoteDownloadOptions fileOptions = new()
		{
			Overwrite = options.ExistingFiles is RemoteExistingFilePolicy.Overwrite,
			PreserveModifiedTime = options.PreserveModifiedTime,
		};

		return await RunAsync(
			RemoteFolderPlanner.PlanDownloadAsync(session, TrimTrailingSeparators(remoteFolder), Path.GetFullPath(localFolder), options, cancellationToken),
			options,
			progress,
			async (file, fileProgress, token) => (await session.DownloadFileAsync(file.Source, file.Destination, fileOptions, fileProgress, token).ConfigureAwait(false)).Bytes,
			cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Uploads a folder with everything in it, as <see cref="DownloadFolderAsync"/> downloads one: links are left out, the remote folders are merged with (and created with their parents), a name
	/// that the server cannot take fails its entry, and each file goes as <see cref="IRemoteFileSession.UploadFileAsync"/> sends it (temporary file, replace in one step).
	/// </summary>
	/// <remarks>
	/// With <see cref="RemoteExistingFilePolicy.Skip"/> a file that exists on the server is found out by the refusal of its upload; a folder at the path of a file is not an existing file and fails the
	/// entry.
	/// </remarks>
	/// <exception cref="DirectoryNotFoundException">The local folder does not exist.</exception>
	/// <exception cref="RemoteFileException">A file is where the remote folder should be (<see cref="RemoteFailureReason.AlreadyExists"/>), or the connection failed.</exception>
	public static async Task<RemoteFolderTransferResult> UploadFolderAsync(
		this IRemoteFileSession session,
		string localFolder,
		string remoteFolder,
		RemoteFolderTransferOptions? options = null,
		IProgress<RemoteFolderTransferProgress>? progress = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(session);
		ArgumentException.ThrowIfNullOrWhiteSpace(localFolder);
		ArgumentException.ThrowIfNullOrEmpty(remoteFolder);
		options ??= new RemoteFolderTransferOptions();
		options.Validate();
		cancellationToken.ThrowIfCancellationRequested();

		RemoteUploadOptions fileOptions = new()
		{
			Overwrite = options.ExistingFiles is RemoteExistingFilePolicy.Overwrite,
			PreserveModifiedTime = options.PreserveModifiedTime,
		};

		return await RunAsync(
			RemoteFolderPlanner.PlanUploadAsync(session, Path.GetFullPath(localFolder), TrimTrailingSeparators(remoteFolder), options, cancellationToken),
			options,
			progress,
			async (file, fileProgress, token) =>
			{
				try
				{
					RemoteEntry uploaded = await session.UploadFileAsync(file.Source, file.Destination, fileOptions, fileProgress, token).ConfigureAwait(false);

					return uploaded.Size ?? file.Size ?? 0;
				}
				catch (RemoteFileException ex) when (ex.Reason is RemoteFailureReason.AlreadyExists && options.ExistingFiles is RemoteExistingFilePolicy.Skip)
				{
					// Something is there. A file is left alone as asked; a folder is not "the file that exists" and stays a failure.
					if (await IsRemoteFileAsync(session, file.Destination, token).ConfigureAwait(false))
						return null;

					throw;
				}
			},
			cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// The kinds of failure that belong to one file or folder; anything else ends the transfer, because what follows would fail in the same way: a connection that is lost, a request that is not
	/// answered, a server that is closing or has no room, a disk that is full, a cancel, a closed session, a bug.
	/// </summary>
	internal static bool IsFailureOfOneEntry(Exception exception)
		=> exception switch
		{
			RemoteFileException { Reason: RemoteFailureReason.ConnectionLost or RemoteFailureReason.OperationTimedOut or RemoteFailureReason.ServiceUnavailable or RemoteFailureReason.InsufficientStorage } => false,
			RemoteFileException { Reason: RemoteFailureReason.ConnectionFailed or RemoteFailureReason.LoginFailed or RemoteFailureReason.EncryptionNotAvailable or RemoteFailureReason.CertificateNotTrusted } => false,
			RemoteFileException => true,
			IOException { HResult: ErrorDiskFull or ErrorHandleDiskFull or NoSpaceLeftOnDevice } => false,
			IOException or UnauthorizedAccessException => true,
			_ => false,
		};

	/// <summary>Appends <paramref name="name"/> to <paramref name="folder"/>; the name has been checked by the session.</summary>
	internal static string Combine(string folder, string name)
		=> folder.EndsWith('/') ? folder + name : folder + '/' + name;

	/// <summary>The path without the separators at its end, except that the root stays the root.</summary>
	internal static string TrimTrailingSeparators(string path)
	{
		string trimmed = path.TrimEnd('/');

		return trimmed.Length is 0 && path.Length > 0 ? "/" : trimmed;
	}

	/// <summary>
	/// Follows a plan one step after the other: the numbers go to the tally, a file is transferred by <paramref name="transferFile"/> (which says how many bytes it is, or <see langword="null"/>
	/// when it left the file alone because it exists), and a failure that belongs to one file or folder is recorded or, with <see cref="RemoteFolderTransferOptions.StopOnError"/>, thrown.
	/// </summary>
	internal static async Task<RemoteFolderTransferResult> RunAsync(
		IAsyncEnumerable<FolderStep> plan,
		RemoteFolderTransferOptions options,
		IProgress<RemoteFolderTransferProgress>? progress,
		Func<FileToTransfer, IProgress<RemoteTransferProgress>, CancellationToken, Task<long?>> transferFile,
		CancellationToken cancellationToken)
	{
		FolderTally tally = new(progress, options.ProgressInterval);

		await foreach (FolderStep step in plan.ConfigureAwait(false))
		{
			switch (step)
			{
				case FolderCreated:
					tally.FolderCreated();
					break;

				case EntrySkipped skipped:
					tally.Skipped(skipped.Path, skipped.Reason);
					break;

				case EntryFailed failed:
					tally.Failed(failed.Path, failed.Error);

					if (options.StopOnError)
						ExceptionDispatchInfo.Throw(failed.Error);

					break;

				case FileToTransfer file:
					try
					{
						if (await transferFile(file, tally.ForFile(file.Source), cancellationToken).ConfigureAwait(false) is { } bytes)
							tally.FileCompleted(bytes);
						else
							tally.Skipped(file.Source, RemoteSkipReason.ExistingFile);
					}
					catch (Exception ex) when (IsFailureOfOneEntry(ex))
					{
						tally.Failed(file.Source, ex);

						if (options.StopOnError)
							throw;
					}

					break;
			}
		}

		return tally.Finish();
	}

	private static async Task<bool> IsRemoteFileAsync(IRemoteFileSession session, string remotePath, CancellationToken cancellationToken)
	{
		try
		{
			return (await session.StatAsync(remotePath, cancellationToken).ConfigureAwait(false)).Kind is RemoteEntryKind.File;
		}
		catch (RemoteFileException ex) when (ex.Reason is RemoteFailureReason.NotFound)
		{
			return false;
		}
	}

	/// <summary>
	/// The numbers of a folder transfer, and the progress that is told about them: at most once in <c>interval</c> (a folder of a hundred thousand small files must not become a hundred thousand
	/// messages for a user interface), and always once at the end.
	/// </summary>
	private sealed class FolderTally(IProgress<RemoteFolderTransferProgress>? progress, TimeSpan interval)
	{
		private readonly Lock _gate = new();
		private readonly List<RemoteSkippedEntry> _skipped = [];
		private readonly List<RemoteTransferFailure> _failures = [];
		private int _files;
		private int _folders;
		private int _skippedTotal;
		private int _failuresTotal;
		private long _bytesCompleted;
		private long _currentBytes;
		private string? _current;
		private long? _lastReport;

		public IProgress<RemoteTransferProgress> ForFile(string path)
		{
			lock (_gate)
				_current = path;

			return new FileProgress(this);
		}

		public void FolderCreated()
		{
			lock (_gate)
				_folders++;

			Report();
		}

		public void FileCompleted(long bytes)
		{
			lock (_gate)
			{
				_files++;
				_bytesCompleted += bytes;
				_currentBytes = 0;
				_current = null;
			}

			Report();
		}

		public void Skipped(string path, RemoteSkipReason reason)
		{
			lock (_gate)
			{
				_skippedTotal++;
				_current = null;

				if (_skipped.Count < MaxRecordedEntries)
					_skipped.Add(new RemoteSkippedEntry(path, reason));
			}

			Report();
		}

		public void Failed(string path, Exception error)
		{
			lock (_gate)
			{
				_failuresTotal++;
				_currentBytes = 0;
				_current = null;

				if (_failures.Count < MaxRecordedEntries)
					_failures.Add(new RemoteTransferFailure(path, error));
			}

			Report();
		}

		public RemoteFolderTransferResult Finish()
		{
			Report(force: true);

			lock (_gate)
				return new RemoteFolderTransferResult(_files, _folders, _bytesCompleted, _skippedTotal, [.. _skipped], _failuresTotal, [.. _failures]);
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

			RemoteFolderTransferProgress snapshot;

			lock (_gate)
			{
				long now = Stopwatch.GetTimestamp();

				if (!force && _lastReport is { } last && Stopwatch.GetElapsedTime(last, now) < interval)
					return;

				_lastReport = now;
				snapshot = new RemoteFolderTransferProgress(_files, _skippedTotal, _failuresTotal, _folders, _bytesCompleted + _currentBytes, _current);
			}

			progress.Report(snapshot);
		}

		private sealed class FileProgress(FolderTally owner) : IProgress<RemoteTransferProgress>
		{
			public void Report(RemoteTransferProgress value)
				=> owner.OnFileProgress(value.BytesTransferred);
		}
	}
}
