// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using FilenQ.Connections.HostKeys;
using FilenQ.RemoteFiles;
using Microsoft.Extensions.Logging;

namespace FilenQ.Sftp;

public sealed partial class SftpSession
{
	private const int MaxRecordedEntries = 1000;

	/// <summary>
	/// Downloads a folder with everything in it. Names that the local side cannot have are mapped (<see cref="LocalFileName"/>), and two remote names that come out
	/// as the same local name get a number, so that nothing overwrites anything else. Symbolic links and special files are left out (<see cref="SftpSkipReason"/>):
	/// a link is never followed, so a tree cannot lead the transfer out of its folder or round in a circle. A local folder that is a link is not written through
	/// either; the entry fails. Files are transferred one after the other, each as <see cref="DownloadFileAsync"/> does it (part file, resume, replace in one step).
	/// </summary>
	/// <remarks>
	/// The local folder is created when it does not exist. Folders at the destination are merged with. A failure of one file or folder is recorded in the result and
	/// the rest goes on, unless <see cref="SftpFolderTransferOptions.StopOnError"/> is set; a lost connection ends the call with an exception whichever it is.
	/// Cancellation throws; what was transferred before stays, and a file that was in progress leaves a part file that the next call continues.
	/// </remarks>
	/// <exception cref="SftpOperationException">
	/// <see cref="SftpFailureReason.NotFound"/> or <see cref="SftpFailureReason.NotADirectory"/> for the remote folder, or the connection failed.
	/// </exception>
	/// <exception cref="IOException">The local folder is a file or cannot be created.</exception>
	public async Task<SftpFolderTransferResult> DownloadFolderAsync(
		string remoteFolder,
		string localFolder,
		SftpFolderTransferOptions? options = null,
		IProgress<SftpFolderTransferProgress>? progress = null,
		CancellationToken cancellationToken = default)
	{
		SftpPath.ThrowIfInvalid(remoteFolder, nameof(remoteFolder));
		ArgumentException.ThrowIfNullOrWhiteSpace(localFolder);
		options ??= new SftpFolderTransferOptions();
		options.Validate();

		SftpDownloadOptions fileOptions = new()
		{
			Overwrite = options.ExistingFiles is SftpExistingFilePolicy.Overwrite,
			PreserveModifiedTime = options.PreserveModifiedTime,
		};

		return await RunFolderTransferAsync(
			PlanDownloadAsync(SftpPath.Normalize(remoteFolder), Path.GetFullPath(localFolder), options, cancellationToken),
			options,
			progress,
			async (file, fileProgress, token) => (await DownloadFileAsync(file.Source, file.Destination, fileOptions, fileProgress, token).ConfigureAwait(false)).Bytes,
			cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Uploads a folder with everything in it, as <see cref="DownloadFolderAsync"/> downloads one: links are left out, the remote folders are merged with (and created
	/// with their parents), a name that the server cannot take (more than 255 bytes in UTF-8) fails its entry, and each file goes as <see cref="UploadFileAsync"/> sends it
	/// (temporary file, replace in one step, read back).
	/// </summary>
	/// <remarks>
	/// With <see cref="SftpExistingFilePolicy.Skip"/> a file that exists on the server is found out by the refusal of its upload, which costs no extra request; a folder
	/// at the path of a file is not an existing file and fails the entry.
	/// </remarks>
	/// <exception cref="DirectoryNotFoundException">The local folder does not exist.</exception>
	/// <exception cref="SftpOperationException">A file is where the remote folder should be (<see cref="SftpFailureReason.AlreadyExists"/>), or the connection failed.</exception>
	public async Task<SftpFolderTransferResult> UploadFolderAsync(
		string localFolder,
		string remoteFolder,
		SftpFolderTransferOptions? options = null,
		IProgress<SftpFolderTransferProgress>? progress = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(localFolder);
		SftpPath.ThrowIfInvalid(remoteFolder, nameof(remoteFolder));
		options ??= new SftpFolderTransferOptions();
		options.Validate();

		SftpUploadOptions fileOptions = new()
		{
			Overwrite = options.ExistingFiles is SftpExistingFilePolicy.Overwrite,
			PreserveModifiedTime = options.PreserveModifiedTime,
		};

		return await RunFolderTransferAsync(
			PlanUploadAsync(Path.GetFullPath(localFolder), SftpPath.Normalize(remoteFolder), options, cancellationToken),
			options,
			progress,
			async (file, fileProgress, token) =>
			{
				try
				{
					return (await UploadFileAsync(file.Source, file.Destination, fileOptions, fileProgress, token).ConfigureAwait(false)).Size;
				}
				catch (SftpOperationException ex) when (ex.Reason is SftpFailureReason.AlreadyExists && options.ExistingFiles is SftpExistingFilePolicy.Skip)
				{
					// Something is there. A file is left alone as asked; a folder is not "the file that exists" and stays a failure.
					if (await IsRemoteFileAsync(file.Destination, token).ConfigureAwait(false))
						return null;

					throw;
				}
			},
			cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Follows a plan one step after the other: the numbers go to the tally, a file is transferred by <paramref name="transferFile"/> (which says how many bytes it is, or
	/// <see langword="null"/> when it left the file alone because it exists), and a failure that belongs to one file or folder is recorded or, with
	/// <see cref="SftpFolderTransferOptions.StopOnError"/>, thrown. Anything else (a lost connection, a cancel, a closed session) ends the transfer.
	/// </summary>
	private async Task<SftpFolderTransferResult> RunFolderTransferAsync(
		IAsyncEnumerable<FolderStep> plan,
		SftpFolderTransferOptions options,
		IProgress<SftpFolderTransferProgress>? progress,
		Func<FileToTransfer, IProgress<SftpTransferProgress>, CancellationToken, Task<long?>> transferFile,
		CancellationToken cancellationToken)
	{
		FolderTally tally = new(progress, ProgressInterval);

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
							tally.Skipped(file.Source, SftpSkipReason.ExistingFile);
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

		return tally.Finish(_logger, _endpoint);
	}

	/// <summary>
	/// The steps of a folder download, in the order in which they can be done: a folder is created before anything inside it is planned. The folders are created while
	/// this runs (a plan that only said what to do would let transfers start in folders that are not there); the files are left to the caller, which may transfer them one
	/// after the other or several at once.
	/// </summary>
	internal async IAsyncEnumerable<FolderStep> PlanDownloadAsync(
		string remoteFolder,
		string localFolder,
		SftpFolderTransferOptions options,
		[EnumeratorCancellation] CancellationToken cancellationToken)
	{
		SftpEntry root = await StatAsync(remoteFolder, cancellationToken).ConfigureAwait(false);

		if (root.Kind is not SftpEntryKind.Directory)
			throw new SftpOperationException(SftpFailureReason.NotADirectory, "The remote path is not a folder.", remoteFolder);

		bool rootExisted = Directory.Exists(localFolder);
		_ = Directory.CreateDirectory(localFolder);

		if (!rootExisted)
			yield return new FolderCreated(localFolder);

		StringComparison comparison = LocalNameComparison;
		Stack<(string Remote, string Local, int Depth)> pending = new();
		pending.Push((remoteFolder, localFolder, 0));

		while (pending.TryPop(out (string Remote, string Local, int Depth) current))
		{
			cancellationToken.ThrowIfCancellationRequested();

			List<SftpEntry>? entries = null;
			Exception? listFailure = null;

			try
			{
				entries = [];

				await foreach (SftpEntry entry in ListAsync(current.Remote, cancellationToken).ConfigureAwait(false))
					entries.Add(entry);
			}
			catch (SftpOperationException ex) when (ex.Reason is SftpFailureReason.NotFound or SftpFailureReason.PermissionDenied)
			{
				entries = null;
				listFailure = ex;
			}

			if (entries is null)
			{
				yield return new EntryFailed(current.Remote, listFailure!);
				continue;
			}

			entries.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
			HashSet<string> taken = new(comparison is StringComparison.Ordinal ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);

			foreach (SftpEntry entry in entries)
			{
				cancellationToken.ThrowIfCancellationRequested();

				switch (entry.Kind)
				{
					case SftpEntryKind.SymbolicLink:
						yield return new EntrySkipped(entry.FullPath, SftpSkipReason.SymbolicLink);
						break;

					case SftpEntryKind.Directory:
						{
							if (current.Depth + 1 > options.MaxDepth)
							{
								yield return new EntryFailed(entry.FullPath, new SftpOperationException(SftpFailureReason.Unsupported, "The folder is nested deeper than the transfer allows.", entry.FullPath));
								break;
							}

							string local = Path.Combine(current.Local, UniqueLocalName(entry.Name, taken));
							(bool created, Exception? problem) = PrepareLocalFolder(local);

							if (problem is not null)
							{
								yield return new EntryFailed(entry.FullPath, problem);
								break;
							}

							if (created)
								yield return new FolderCreated(local);

							pending.Push((entry.FullPath, local, current.Depth + 1));
							break;
						}

					case SftpEntryKind.File:
						{
							string local = Path.Combine(current.Local, UniqueLocalName(entry.Name, taken));

							// Names that were mapped cannot lead out of the folder; this is the check that says so for good.
							if (!IsBelow(localFolder, local, comparison))
							{
								yield return new EntryFailed(entry.FullPath, new IOException("The local path would lie outside of the destination folder."));
								break;
							}

							if (Directory.Exists(local))
							{
								yield return new EntryFailed(entry.FullPath, new IOException("A folder is where the file should go."));
								break;
							}

							if (File.Exists(local) && options.ExistingFiles is not SftpExistingFilePolicy.Overwrite)
							{
								if (options.ExistingFiles is SftpExistingFilePolicy.Skip)
									yield return new EntrySkipped(entry.FullPath, SftpSkipReason.ExistingFile);
								else
									yield return new EntryFailed(entry.FullPath, new IOException("The file exists already."));

								break;
							}

							yield return new FileToTransfer(entry.FullPath, local);
							break;
						}

					default:
						yield return new EntrySkipped(entry.FullPath, SftpSkipReason.SpecialFile);
						break;
				}
			}
		}
	}

	/// <summary>The steps of a folder upload (see <see cref="PlanDownloadAsync"/>): the remote folders are created while this runs.</summary>
	internal async IAsyncEnumerable<FolderStep> PlanUploadAsync(
		string localFolder,
		string remoteFolder,
		SftpFolderTransferOptions options,
		[EnumeratorCancellation] CancellationToken cancellationToken)
	{
		if (!Directory.Exists(localFolder))
			throw new DirectoryNotFoundException("The local folder does not exist.");

		bool rootExisted = await ExistsAsync(remoteFolder, cancellationToken).ConfigureAwait(false);

		// A link to a folder is fine for the root, which the caller named; a file in the way is an error and throws.
		await CreateDirectoryAsync(remoteFolder, createParents: true, cancellationToken).ConfigureAwait(false);

		if (!rootExisted)
			yield return new FolderCreated(remoteFolder);

		Stack<(string Local, string Remote, int Depth)> pending = new();
		pending.Push((localFolder, remoteFolder, 0));

		while (pending.TryPop(out (string Local, string Remote, int Depth) current))
		{
			cancellationToken.ThrowIfCancellationRequested();

			List<FileSystemInfo>? infos = null;
			Exception? listFailure = null;

			try
			{
				infos = [.. new DirectoryInfo(current.Local).EnumerateFileSystemInfos()];
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				listFailure = ex;
			}

			if (infos is null)
			{
				yield return new EntryFailed(current.Local, listFailure!);
				continue;
			}

			infos.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));

			foreach (FileSystemInfo info in infos)
			{
				cancellationToken.ThrowIfCancellationRequested();
				string path = info.FullName;

				if (IsLocalLink(info))
				{
					yield return new EntrySkipped(path, SftpSkipReason.SymbolicLink);
					continue;
				}

				if (!SftpPath.IsValidName(info.Name, MaxRemoteNameBytes))
				{
					yield return new EntryFailed(path, new SftpOperationException(SftpFailureReason.Unsupported, "The file name cannot be used on the server (it is longer than 255 bytes in UTF-8, or not a name).", null));
					continue;
				}

				string remote = SftpPath.Combine(current.Remote, info.Name);

				if (info is not DirectoryInfo)
				{
					yield return new FileToTransfer(path, remote);
					continue;
				}

				if (current.Depth + 1 > options.MaxDepth)
				{
					yield return new EntryFailed(path, new SftpOperationException(SftpFailureReason.Unsupported, "The folder is nested deeper than the transfer allows.", null));
					continue;
				}

				bool created = false;
				Exception? problem = null;

				try
				{
					created = await EnsureRemoteFolderAsync(remote, cancellationToken).ConfigureAwait(false);
				}
				catch (Exception ex) when (IsFailureOfOneEntry(ex))
				{
					problem = ex;
				}

				if (problem is not null)
				{
					yield return new EntryFailed(path, problem);
					continue;
				}

				if (created)
					yield return new FolderCreated(remote);

				pending.Push((path, remote, current.Depth + 1));
			}
		}
	}

	/// <summary>Creates a remote folder below one that exists. <see langword="false"/> when it existed already; a file at the path is an error.</summary>
	private async Task<bool> EnsureRemoteFolderAsync(string remotePath, CancellationToken cancellationToken)
	{
		try
		{
			await CreateDirectoryAsync(remotePath, createParents: false, cancellationToken).ConfigureAwait(false);

			return true;
		}
		catch (SftpOperationException ex) when (ex.Reason is SftpFailureReason.AlreadyExists)
		{
			SftpEntry existing = await StatAsync(remotePath, cancellationToken).ConfigureAwait(false);

			if (existing.Kind is not SftpEntryKind.Directory)
				throw new SftpOperationException(SftpFailureReason.AlreadyExists, "A file exists where a folder is needed.", remotePath);

			return false;
		}
	}

	private async Task<bool> IsRemoteFileAsync(string remotePath, CancellationToken cancellationToken)
	{
		try
		{
			return (await StatAsync(remotePath, cancellationToken).ConfigureAwait(false)).Kind is SftpEntryKind.File;
		}
		catch (SftpOperationException ex) when (ex.Reason is SftpFailureReason.NotFound)
		{
			return false;
		}
	}

	/// <summary>The kinds of failure that belong to one file or folder; anything else (a lost connection, a cancel, a closed session, a bug) ends the transfer.</summary>
	private static bool IsFailureOfOneEntry(Exception exception)
		=> exception switch
		{
			SftpOperationException { Reason: SftpFailureReason.ConnectionLost or SftpFailureReason.OperationTimedOut } => false,
			SftpOperationException => true,
			IOException or UnauthorizedAccessException => true,
			_ => false,
		};

	/// <summary>Names of one remote folder are compared the way the local file system compares them; on Windows and macOS that is without regard to case.</summary>
	private static StringComparison LocalNameComparison
		=> OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

	/// <summary>A local name for a remote one that no other entry of the same remote folder has taken.</summary>
	private static string UniqueLocalName(string remoteName, HashSet<string> taken)
	{
		string name = LocalFileName.MakeUnique(LocalFileName.Map(remoteName).Name, taken.Contains);
		_ = taken.Add(name);

		return name;
	}

	private static bool IsLocalLink(FileSystemInfo info)
		=> info.LinkTarget is not null;

	/// <summary>Whether <paramref name="path"/> lies inside <paramref name="folder"/>: not the folder itself, not a folder next to it that starts with the same letters, not a path that goes up and out.</summary>
	internal static bool IsBelow(string folder, string path, StringComparison comparison)
	{
		string prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
		string full = Path.GetFullPath(path);

		return full.Length > prefix.Length && full.StartsWith(prefix, comparison);
	}

	/// <summary>Makes sure a local folder exists, and says whether it had to be created. A link is not written through and a file is in the way.</summary>
	private static (bool Created, Exception? Problem) PrepareLocalFolder(string path)
	{
		try
		{
			if (new DirectoryInfo(path).LinkTarget is not null)
				return (false, new IOException("A folder of the destination is a link; a download does not write through links."));

			if (File.Exists(path))
				return (false, new IOException("A file is where the folder should be."));

			if (Directory.Exists(path))
				return (false, null);

			_ = Directory.CreateDirectory(path);

			return (true, null);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return (false, ex);
		}
	}

	internal abstract record FolderStep;

	internal sealed record FolderCreated(string Path) : FolderStep;

	internal sealed record FileToTransfer(string Source, string Destination) : FolderStep;

	internal sealed record EntrySkipped(string Path, SftpSkipReason Reason) : FolderStep;

	internal sealed record EntryFailed(string Path, Exception Error) : FolderStep;

	/// <summary>
	/// The numbers of a folder transfer, and the progress that is told about them: at most once in <c>interval</c> (a folder of a hundred thousand small files
	/// must not become a hundred thousand messages for a user interface), and always once at the end.
	/// </summary>
	private sealed class FolderTally(IProgress<SftpFolderTransferProgress>? progress, TimeSpan interval)
	{
		private readonly Lock _gate = new();
		private readonly List<SftpSkippedEntry> _skipped = [];
		private readonly List<SftpTransferFailure> _failures = [];
		private int _files;
		private int _folders;
		private int _skippedTotal;
		private int _failuresTotal;
		private long _bytesCompleted;
		private long _currentBytes;
		private string? _current;
		private long? _lastReport;

		public IProgress<SftpTransferProgress> ForFile(string path)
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

		public void Skipped(string path, SftpSkipReason reason)
		{
			lock (_gate)
			{
				_skippedTotal++;
				_current = null;

				if (_skipped.Count < MaxRecordedEntries)
					_skipped.Add(new SftpSkippedEntry(path, reason));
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
					_failures.Add(new SftpTransferFailure(path, error));
			}

			Report();
		}

		public SftpFolderTransferResult Finish(ILogger logger, HostEndpoint endpoint)
		{
			Report(force: true);

			lock (_gate)
			{
				SftpLog.FolderTransferred(logger, endpoint, _files, _folders, _bytesCompleted, _skippedTotal, _failuresTotal);

				return new SftpFolderTransferResult(_files, _folders, _bytesCompleted, _skippedTotal, [.. _skipped], _failuresTotal, [.. _failures]);
			}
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

			SftpFolderTransferProgress snapshot;

			lock (_gate)
			{
				long now = Stopwatch.GetTimestamp();

				if (!force && _lastReport is { } last && Stopwatch.GetElapsedTime(last, now) < interval)
					return;

				_lastReport = now;
				snapshot = new SftpFolderTransferProgress(_files, _skippedTotal, _failuresTotal, _folders, _bytesCompleted + _currentBytes, _current);
			}

			progress.Report(snapshot);
		}

		private sealed class FileProgress(FolderTally owner) : IProgress<SftpTransferProgress>
		{
			public void Report(SftpTransferProgress value)
				=> owner.OnFileProgress(value.BytesTransferred);
		}
	}
}
