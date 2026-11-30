// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using FilenQ.Shared;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilenQ.Workspace.Storage;

/// <summary>
/// The user's workspaces in one JSON file. Every change is validated as a whole, then written to a temporary file, flushed, and moved over the real file, so a crash leaves either the old or the new
/// file complete and never a half-written one. The version before the last write is kept as a backup. A file that cannot be read, or that a newer version of the application wrote, is never
/// overwritten.
/// </summary>
/// <remarks>
/// <para>
/// Several processes (two windows) may use one file: a change takes an exclusive lock on a sidecar file, reads the file again, applies the change to what it finds and writes. The change replaces a
/// workspace as a whole, so when two windows change the same workspace the last one wins; the workspaces that each of them did not touch stay as they are. Reading takes no lock.
/// </para>
/// <para>
/// The file holds layouts, which name the places that tiles start in, and the identity of a host's profile; it holds no address, no login and no secret. It is private to the user all the same.
/// </para>
/// </remarks>
public sealed class WorkspaceStore : IDisposable
{
	/// <summary>A suggested file name for the caller's application data folder.</summary>
	public const string DefaultFileName = "workspaces.json";

	private static readonly TimeSpan LockRetryDelay = TimeSpan.FromMilliseconds(20);

	private readonly string _path;
	private readonly string _backupPath;
	private readonly string _tempPath;
	private readonly string _lockPath;
	private readonly TimeProvider _time;
	private readonly ILogger _logger;
	private readonly SemaphoreSlim _gate = new(1, 1);

	/// <param name="filePath">Full path of the file. Its folder is created on the first write.</param>
	/// <param name="timeProvider">The clock that names the files that are moved aside.</param>
	/// <param name="logger">Where counts and statuses are logged, never a name or a place.</param>
	public WorkspaceStore(string filePath, TimeProvider? timeProvider = null, ILogger? logger = null)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
		if (!Path.IsPathFullyQualified(filePath))
			throw new ArgumentException("The workspace file path must be a full path.", nameof(filePath));

		_path = Path.GetFullPath(filePath);
		_backupPath = _path + ".bak";
		_tempPath = _path + ".tmp";
		_lockPath = _path + ".lock";
		_time = timeProvider ?? TimeProvider.System;
		_logger = logger ?? NullLogger.Instance;
	}

	/// <summary>Releases the store's internal lock. Call it when the application shuts down; the file needs no closing.</summary>
	public void Dispose()
		=> _gate.Dispose();

	/// <summary>How long a change waits for another process that holds the file lock before it fails with <see cref="WorkspaceStoreBusyException"/>.</summary>
	internal TimeSpan LockTimeout { get; init; } = TimeSpan.FromSeconds(10);

	/// <summary>The most bytes that the file may have; a test lowers it to reach the bound without writing megabytes.</summary>
	internal int MaxFileBytes { get; init; } = WorkspaceLimits.MaxFileBytes;

	/// <summary>
	/// Raised after this instance wrote a change, with the new state. It is raised on the thread that made the change, after all locks are released; a handler that needs the UI thread must switch to it.
	/// An exception in a handler is logged and does not fail the change.
	/// </summary>
	public event EventHandler<WorkspacesChangedEventArgs>? Changed;

	/// <summary>Reads the file. Never throws for a missing, unreadable or newer file: the status says so. I/O errors such as a denied access still throw.</summary>
	public async ValueTask<WorkspaceStoreSnapshot> LoadAsync(CancellationToken cancellationToken)
	{
		WorkspaceFileContent content = await ReadFileAsync(_path, cancellationToken).ConfigureAwait(false);
		WorkspaceStoreLog.Read(_logger, content.Status, content.Revision, content.Workspaces.Length);
		return ToSnapshot(content);
	}

	/// <summary>
	/// Adds the workspace, or replaces the one with the same identity where it is in the list. The store trims the name.
	/// </summary>
	/// <returns>The state after the change.</returns>
	/// <exception cref="ArgumentException">The workspace breaks a rule (<see cref="WorkspaceDocument.FindProblem"/>). Nothing was written.</exception>
	/// <exception cref="WorkspaceLimitException">The file would hold more workspaces, or be larger, than a file can. Nothing was written.</exception>
	/// <exception cref="WorkspaceStoreUnavailableException">The file is unreadable or newer than this version.</exception>
	public async ValueTask<WorkspaceStoreSnapshot> SaveAsync(WorkspaceDocument workspace, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(workspace);

		WorkspaceDocument prepared = workspace.Normalized();
		if (prepared.FindProblem() is { } problem)
			throw new ArgumentException(problem, nameof(workspace));

		(WorkspaceStoreSnapshot snapshot, bool written) = await CommitAsync(
			workspaces =>
			{
				int index = IndexOf(workspaces, prepared.Id);

				if (index < 0 && workspaces.Length >= WorkspaceLimits.MaxWorkspaces)
					throw new WorkspaceLimitException(WorkspaceLimit.Count);

				return index < 0 ? workspaces.Add(prepared) : workspaces.SetItem(index, prepared);
			},
			cancellationToken).ConfigureAwait(false);

		RaiseChanged(written ? snapshot : null);
		return snapshot;
	}

	/// <summary>Removes the workspace with the identity. When there is none, nothing is written.</summary>
	/// <returns>The state after the change.</returns>
	/// <exception cref="WorkspaceStoreUnavailableException">The file is unreadable or newer than this version.</exception>
	public async ValueTask<WorkspaceStoreSnapshot> RemoveAsync(Guid id, CancellationToken cancellationToken)
	{
		(WorkspaceStoreSnapshot snapshot, bool written) = await CommitAsync(
			workspaces =>
			{
				int index = IndexOf(workspaces, id);
				return index < 0 ? default : workspaces.RemoveAt(index);
			},
			cancellationToken).ConfigureAwait(false);

		RaiseChanged(written ? snapshot : null);
		return snapshot;
	}

	/// <summary>
	/// Moves an unreadable or newer file aside (it is renamed, not deleted) so that the store can start empty. This is the person's decision, never the program's.
	/// </summary>
	/// <exception cref="InvalidOperationException">The file is readable; nothing is moved.</exception>
	public async ValueTask<WorkspaceStoreSnapshot> StartFreshAsync(CancellationToken cancellationToken)
	{
		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			EnsureFolder();
			await using FileStream fileLock = await AcquireFileLockAsync(cancellationToken).ConfigureAwait(false);

			WorkspaceFileContent current = await ReadFileAsync(_path, cancellationToken).ConfigureAwait(false);
			if (current.Status is not (WorkspaceStoreStatus.Unreadable or WorkspaceStoreStatus.NewerVersion))
				throw new InvalidOperationException("The workspace file is readable; only an unreadable or newer file is moved aside.");

			MoveAside(_path, current.Status == WorkspaceStoreStatus.NewerVersion ? "newer" : "unreadable");
			WorkspaceStoreLog.MovedAside(_logger, current.Status);

			return ToSnapshot(new WorkspaceFileContent(WorkspaceStoreStatus.Missing, 0, [], null));
		}
		finally
		{
			_gate.Release();
		}
	}

	/// <summary>
	/// Replaces the current file with the backup (the version before the last write). The current file is moved aside, not deleted.
	/// </summary>
	/// <exception cref="InvalidOperationException">There is no backup.</exception>
	/// <exception cref="WorkspaceStoreUnavailableException">The backup cannot be used either.</exception>
	public async ValueTask<WorkspaceStoreSnapshot> RestoreBackupAsync(CancellationToken cancellationToken)
	{
		WorkspaceStoreSnapshot snapshot;

		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			EnsureFolder();
			await using FileStream fileLock = await AcquireFileLockAsync(cancellationToken).ConfigureAwait(false);

			if (!File.Exists(_backupPath))
				throw new InvalidOperationException("There is no backup of the workspace file.");

			WorkspaceFileContent backup = await ReadFileAsync(_backupPath, cancellationToken).ConfigureAwait(false);
			if (backup.Status != WorkspaceStoreStatus.Ok)
				throw new WorkspaceStoreUnavailableException(backup.Status == WorkspaceStoreStatus.Missing ? WorkspaceStoreStatus.Unreadable : backup.Status, "The backup cannot be used.");

			// The revision must go up even though the content goes back: another window that compares revisions has to notice the change.
			WorkspaceFileContent main = await ReadFileAsync(_path, cancellationToken).ConfigureAwait(false);
			long revision = Math.Max(backup.Revision, main.Revision) + 1;

			if (File.Exists(_path))
				MoveAside(_path, "replaced");

			await WriteAsync(revision, backup.Workspaces, cancellationToken).ConfigureAwait(false);

			WorkspaceStoreLog.Restored(_logger, revision, backup.Workspaces.Length);
			snapshot = ToSnapshot(new WorkspaceFileContent(WorkspaceStoreStatus.Ok, revision, backup.Workspaces, null));
		}
		finally
		{
			_gate.Release();
		}

		RaiseChanged(snapshot);
		return snapshot;
	}

	private async ValueTask<(WorkspaceStoreSnapshot Snapshot, bool Written)> CommitAsync(
		Func<ImmutableArray<WorkspaceDocument>, ImmutableArray<WorkspaceDocument>> change,
		CancellationToken cancellationToken)
	{
		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			EnsureFolder();
			await using FileStream fileLock = await AcquireFileLockAsync(cancellationToken).ConfigureAwait(false);

			WorkspaceFileContent current = await ReadFileAsync(_path, cancellationToken).ConfigureAwait(false);
			if (current.Status is WorkspaceStoreStatus.Unreadable or WorkspaceStoreStatus.NewerVersion)
			{
				WorkspaceStoreLog.Refused(_logger, current.Status);
				throw new WorkspaceStoreUnavailableException(current.Status, current.Problem);
			}

			ImmutableArray<WorkspaceDocument> next = change(current.Workspaces);
			if (next.IsDefault)
				return (ToSnapshot(current), false);

			long revision = current.Revision + 1;
			await WriteAsync(revision, next, cancellationToken).ConfigureAwait(false);
			WorkspaceStoreLog.Written(_logger, revision, next.Length);

			return (ToSnapshot(new WorkspaceFileContent(WorkspaceStoreStatus.Ok, revision, next, null)), true);
		}
		finally
		{
			_gate.Release();
		}
	}

	private async Task WriteAsync(long revision, ImmutableArray<WorkspaceDocument> workspaces, CancellationToken cancellationToken)
	{
		byte[] bytes = WorkspaceFile.Serialize(revision, workspaces);
		if (bytes.LongLength > MaxFileBytes)
			throw new WorkspaceLimitException(WorkspaceLimit.FileSize);

		// An earlier attempt may have died after creating the temporary file; it is never trusted, only replaced.
		await using (FileStream temp = new(_tempPath, PrivateFile(FileMode.Create, FileAccess.Write, FileOptions.WriteThrough | FileOptions.Asynchronous)))
		{
			await temp.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
			await temp.FlushAsync(cancellationToken).ConfigureAwait(false);
			temp.Flush(flushToDisk: true);
		}

		if (File.Exists(_path))
			await RetryAsync(() => File.Copy(_path, _backupPath, overwrite: true), cancellationToken).ConfigureAwait(false);

		// A rename over the old file is atomic on the same volume: the file is the old one or the new one, never both and never neither, and a window that is reading it does not stop it.
		await RetryAsync(() => AtomicFile.Replace(_tempPath, _path), cancellationToken).ConfigureAwait(false);
	}

	private async Task<WorkspaceFileContent> ReadFileAsync(string path, CancellationToken cancellationToken)
	{
		byte[] bytes;

		try
		{
			// Share delete and write, so that a writer in another process can move a new file into place while this read is open.
			await using FileStream stream = new(path, new FileStreamOptions
			{
				Mode = FileMode.Open,
				Access = FileAccess.Read,
				Share = FileShare.ReadWrite | FileShare.Delete,
				Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
			});

			if (stream.Length > MaxFileBytes)
				return new WorkspaceFileContent(WorkspaceStoreStatus.Unreadable, 0, [], "The file is larger than the limit.");

			bytes = new byte[(int)stream.Length];
			await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
		}
		catch (FileNotFoundException)
		{
			return new WorkspaceFileContent(WorkspaceStoreStatus.Missing, 0, [], null);
		}
		catch (DirectoryNotFoundException)
		{
			return new WorkspaceFileContent(WorkspaceStoreStatus.Missing, 0, [], null);
		}

		return WorkspaceFile.Parse(bytes);
	}

	private async Task<FileStream> AcquireFileLockAsync(CancellationToken cancellationToken)
	{
		long started = Stopwatch.GetTimestamp();

		while (true)
		{
			cancellationToken.ThrowIfCancellationRequested();

			try
			{
				return new FileStream(_lockPath, PrivateFile(FileMode.OpenOrCreate, FileAccess.ReadWrite, FileOptions.None));
			}
			catch (IOException) when (Stopwatch.GetElapsedTime(started) < LockTimeout)
			{
				await Task.Delay(LockRetryDelay, cancellationToken).ConfigureAwait(false);
			}
			catch (IOException)
			{
				throw new WorkspaceStoreBusyException();
			}
		}
	}

	/// <summary>Options for a file that only its owner may use. On Windows the file inherits the permissions of the user's data folder.</summary>
	private static FileStreamOptions PrivateFile(FileMode mode, FileAccess access, FileOptions options)
	{
		FileStreamOptions result = new() { Mode = mode, Access = access, Share = FileShare.None, Options = options };

		if (!OperatingSystem.IsWindows())
			result.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

		return result;
	}

	internal static async Task RetryAsync(Action action, CancellationToken cancellationToken)
	{
		// A virus scanner or an indexer can hold a file for a moment right after it was written; that is not an error worth reporting.
		for (int attempt = 1; ; attempt++)
		{
			try
			{
				action();
				return;
			}
			catch (Exception ex) when (attempt < 5 && IsTransient(ex))
			{
				await Task.Delay(TimeSpan.FromMilliseconds(40 * attempt), cancellationToken).ConfigureAwait(false);
			}
		}
	}

	/// <summary>An error that a moment can cure. On Windows, "access denied" is also what a file that another program holds without sharing it for deletion gives to a rename or a copy; on Unix it is a permission.</summary>
	private static bool IsTransient(Exception ex)
		=> ex is IOException || (ex is UnauthorizedAccessException && OperatingSystem.IsWindows());

	private void MoveAside(string path, string reason)
	{
		string stamp = _time.GetUtcNow().ToString("yyyyMMdd'T'HHmmssfff", CultureInfo.InvariantCulture);
		string target = $"{_path}.{reason}-{stamp}";

		for (int counter = 1; File.Exists(target); counter++)
			target = $"{_path}.{reason}-{stamp}-{counter}";

		File.Move(path, target);
	}

	private void EnsureFolder()
	{
		string? folder = Path.GetDirectoryName(_path);
		if (!string.IsNullOrEmpty(folder))
			Directory.CreateDirectory(folder);
	}

	private WorkspaceStoreSnapshot ToSnapshot(WorkspaceFileContent content)
		=> new(content.Workspaces, content.Revision, content.Status, content.Problem, File.Exists(_backupPath));

	private void RaiseChanged(WorkspaceStoreSnapshot? snapshot)
	{
		if (snapshot is null || Changed is not { } handlers)
			return;

		foreach (EventHandler<WorkspacesChangedEventArgs> handler in handlers.GetInvocationList().Cast<EventHandler<WorkspacesChangedEventArgs>>())
		{
			try
			{
				handler(this, new WorkspacesChangedEventArgs(snapshot));
			}
#pragma warning disable CA1031 // The change is written; a failing listener must not turn it into an error for the caller.
			catch (Exception ex)
#pragma warning restore CA1031
			{
				WorkspaceStoreLog.ChangedHandlerFailed(_logger, ex);
			}
		}
	}

	private static int IndexOf(ImmutableArray<WorkspaceDocument> workspaces, Guid id)
	{
		for (int index = 0; index < workspaces.Length; index++)
		{
			if (workspaces[index].Id == id)
				return index;
		}

		return -1;
	}
}
