// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles;

namespace FilenQ.Remote.Transfers;

/// <summary>Which way a transfer moves its data.</summary>
public enum TransferDirection
{
	/// <summary>From the server to this computer.</summary>
	Download,

	/// <summary>From this computer to the server.</summary>
	Upload,
}

/// <summary>What a transfer moves.</summary>
public enum TransferItemKind
{
	/// <summary>One file.</summary>
	File,

	/// <summary>A folder with everything in it.</summary>
	Folder,
}

/// <summary>Where a transfer stands. <see cref="Completed"/>, <see cref="CompletedWithErrors"/>, <see cref="Failed"/> and <see cref="Canceled"/> are final until somebody asks for a retry.</summary>
public enum TransferState
{
	/// <summary>Waiting for a place, or for the time of the next try (<see cref="TransferSnapshot.RetryAt"/>).</summary>
	Queued,

	/// <summary>Getting a session of its own. The person may be asked a question meanwhile (a password, a host key).</summary>
	Connecting,

	/// <summary>Moving data.</summary>
	Running,

	/// <summary>Everything that was meant to be moved is at the destination or was left out on purpose.</summary>
	Completed,

	/// <summary>A folder was moved except for entries that failed; <see cref="TransferOutcome.Failures"/> says which.</summary>
	CompletedWithErrors,

	/// <summary>The transfer ended without finishing: the connection, the server or this computer's disk failed it. <see cref="TransferSnapshot.Failure"/> says how.</summary>
	Failed,

	/// <summary>Somebody canceled it, or the person declined a question that the connection needed, or the queue was disposed.</summary>
	Canceled,
}

/// <summary>What a change of the queue is about.</summary>
public enum TransferChange
{
	/// <summary>A transfer was added.</summary>
	Added,

	/// <summary>A transfer changed its <see cref="TransferState"/>, or was told to start another attempt.</summary>
	State,

	/// <summary>A running transfer moved on. These come at most once in <see cref="TransferManagerOptions.ProgressInterval"/> for a transfer.</summary>
	Progress,

	/// <summary>A finished transfer was taken out of the queue, by a call or because the queue keeps only so many.</summary>
	Removed,
}

/// <summary>
/// One thing to move between this computer and a server. For a file, <see cref="LocalPath"/> and <see cref="RemotePath"/> are the file at each end (the name included), as for a folder they are the
/// folder at each end: a folder is merged into the one that is there, and created when it is not. Both ends are full paths.
/// </summary>
public sealed record TransferRequest
{
	/// <summary>The login the transfer runs on. The queue gives it a session of its own.</summary>
	public required RemoteTarget Target { get; init; }

	public required TransferDirection Direction { get; init; }

	public required TransferItemKind Kind { get; init; }

	/// <summary>The path on the server: absolute, with <c>/</c> as separator.</summary>
	public required string RemotePath { get; init; }

	/// <summary>The path on this computer: a full path.</summary>
	public required string LocalPath { get; init; }

	/// <summary>What happens to a file that is at the destination already. Folders are never a conflict: their content is merged.</summary>
	public RemoteExistingFilePolicy ExistingFiles { get; init; } = RemoteExistingFilePolicy.Fail;

	/// <summary>Give each file the modification time of its source, where the destination can take it.</summary>
	public bool PreserveModifiedTime { get; init; } = true;

	/// <summary>The name of what is moved, for a list: the last segment of the source, or the name of the login when the source has none (the root of a server).</summary>
	public string Name
	{
		get
		{
			string name = Direction is TransferDirection.Download
				? RemotePaths.GetName(RemotePath)
				: Path.GetFileName(Path.TrimEndingDirectorySeparator(LocalPath));

			return name.Length > 0 ? name : Target.DisplayName;
		}
	}

	/// <summary>
	/// A download of <paramref name="remotePath"/> into the existing folder <paramref name="localFolder"/>, under the name that the item has on the server (made safe for this computer: a server may name a file
	/// <c>CON</c> or end a name in a dot).
	/// </summary>
	/// <exception cref="ArgumentException">The item has no name (the root of a server), or <paramref name="localFolder"/> is not a full path.</exception>
	public static TransferRequest DownloadInto(RemoteTarget target, string remotePath, TransferItemKind kind, string localFolder, RemoteExistingFilePolicy existingFiles = RemoteExistingFilePolicy.Fail)
	{
		ArgumentNullException.ThrowIfNull(target);
		ArgumentException.ThrowIfNullOrEmpty(remotePath);
		ArgumentException.ThrowIfNullOrWhiteSpace(localFolder);

		string name = RemotePaths.GetName(remotePath);

		if (!RemotePaths.IsValidName(name))
			throw new ArgumentException("The path has no name to download under.", nameof(remotePath));

		if (!Path.IsPathRooted(localFolder))
			throw new ArgumentException("The local folder must be a full path.", nameof(localFolder));

		return new TransferRequest
		{
			Target = target,
			Direction = TransferDirection.Download,
			Kind = kind,
			RemotePath = RemotePaths.Normalize(remotePath),
			LocalPath = Path.Combine(localFolder, LocalFileName.Map(name).Name),
			ExistingFiles = existingFiles,
		};
	}

	/// <summary>An upload of the file or folder <paramref name="localPath"/> into the folder <paramref name="remoteFolder"/> of the server, under the name that the item has here.</summary>
	/// <exception cref="ArgumentException">The item has no name that a server can take, or <paramref name="localPath"/> is not a full path.</exception>
	public static TransferRequest UploadInto(RemoteTarget target, string localPath, TransferItemKind kind, string remoteFolder, RemoteExistingFilePolicy existingFiles = RemoteExistingFilePolicy.Fail)
	{
		ArgumentNullException.ThrowIfNull(target);
		ArgumentException.ThrowIfNullOrWhiteSpace(localPath);
		ArgumentException.ThrowIfNullOrEmpty(remoteFolder);

		if (!Path.IsPathRooted(localPath))
			throw new ArgumentException("The local path must be a full path.", nameof(localPath));

		string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(localPath));

		if (!RemotePaths.IsValidName(name))
			throw new ArgumentException("The item has no name that a server can take.", nameof(localPath));

		return new TransferRequest
		{
			Target = target,
			Direction = TransferDirection.Upload,
			Kind = kind,
			RemotePath = RemotePaths.Combine(RemotePaths.Normalize(remoteFolder), name),
			LocalPath = localPath,
			ExistingFiles = existingFiles,
		};
	}

	internal void Validate()
	{
		ArgumentNullException.ThrowIfNull(Target);
		ArgumentException.ThrowIfNullOrEmpty(RemotePath);
		ArgumentException.ThrowIfNullOrWhiteSpace(LocalPath);

		if (!Enum.IsDefined(Direction))
			throw new ArgumentOutOfRangeException(nameof(Direction));

		if (!Enum.IsDefined(Kind))
			throw new ArgumentOutOfRangeException(nameof(Kind));

		if (!Enum.IsDefined(ExistingFiles))
			throw new ArgumentOutOfRangeException(nameof(ExistingFiles));

		if (!RemotePaths.IsAbsolute(RemotePath))
			throw new ArgumentException("The path on the server must be absolute (begin with '/').", nameof(RemotePath));

		if (!Path.IsPathRooted(LocalPath))
			throw new ArgumentException("The local path must be a full path.", nameof(LocalPath));

		if (HasControlCharacter(RemotePath) || HasControlCharacter(LocalPath))
			throw new ArgumentException("A path must not contain a control character.", nameof(RemotePath));
	}

	private static bool HasControlCharacter(string path)
	{
		foreach (char c in path)
		{
			if (char.IsControl(c) || c is '\u2028' or '\u2029')
				return true;
		}

		return false;
	}
}

/// <summary>
/// Where a transfer stands. For a file <see cref="TotalBytes"/> is its size when it is known; for a folder it is <see langword="null"/>, because the tree is planned while it is moved. The counts of files
/// are those of a folder (a file counts as one when it is done).
/// </summary>
/// <param name="BytesTransferred">Bytes that are at the destination, plus what the file in progress has moved.</param>
/// <param name="TotalBytes">The size of the file, when it is known.</param>
/// <param name="FilesCompleted">Files that are at the destination now.</param>
/// <param name="FilesSkipped">Entries left out.</param>
/// <param name="FilesFailed">Entries that failed.</param>
/// <param name="FoldersCreated">Folders that were created at the destination.</param>
/// <param name="CurrentFile">The path (at the source) of the file in progress; for the user interface only, never logged.</param>
public readonly record struct TransferProgress(long BytesTransferred, long? TotalBytes, int FilesCompleted, int FilesSkipped, int FilesFailed, int FoldersCreated, string? CurrentFile)
{
	/// <summary>The fraction that is done (0 to 1), or <see langword="null"/> when the size is not known.</summary>
	public double? Fraction
		=> TotalBytes is > 0 ? Math.Min(1.0, (double)BytesTransferred / TotalBytes.Value) : (TotalBytes is 0 ? 1.0 : null);
}

/// <summary>What a finished transfer did. The lists keep the first 1000 entries; the totals count all of them.</summary>
/// <param name="FilesTransferred">Files that were transferred.</param>
/// <param name="FoldersCreated">Folders that were created at the destination.</param>
/// <param name="BytesTransferred">Size of the files that were transferred (a file that was continued from a part file counts whole).</param>
/// <param name="ResumedFromBytes">For a download of a file: how much was there from an interrupted attempt and was not transferred again.</param>
/// <param name="SkippedTotal">Entries that were left out, all of them.</param>
/// <param name="Skipped">The first entries that were left out, and why.</param>
/// <param name="FailuresTotal">Entries that failed, all of them.</param>
/// <param name="Failures">The first entries that failed, and why.</param>
public sealed record TransferOutcome(
	int FilesTransferred,
	int FoldersCreated,
	long BytesTransferred,
	long ResumedFromBytes,
	int SkippedTotal,
	IReadOnlyList<RemoteSkippedEntry> Skipped,
	int FailuresTotal,
	IReadOnlyList<RemoteTransferFailure> Failures);

/// <summary>A transfer of the queue as it was at one moment. Nothing in it changes afterwards.</summary>
/// <param name="Id">What identifies the transfer in the queue.</param>
/// <param name="Request">What is moved. After a retry of a folder this has the rule for files that are there already that the retry used (<see cref="TransferManager.Retry"/>).</param>
/// <param name="State">Where it stands.</param>
/// <param name="Attempt">How many times it was started (0 for one that never was).</param>
/// <param name="Progress">How far the current attempt is.</param>
/// <param name="BytesPerSecond">The speed of the last few seconds of a running transfer, or <see langword="null"/> when it is not known (yet).</param>
/// <param name="QueuedAt">When it was added.</param>
/// <param name="StartedAt">When the current attempt started; <see langword="null"/> while it waits.</param>
/// <param name="FinishedAt">When it ended; <see langword="null"/> while it has not.</param>
/// <param name="RetryAt">For a queued transfer that waits to try again after a failure: when it will.</param>
/// <param name="Outcome">What a transfer that ended moved, and what failed in it.</param>
/// <param name="Failure">Why a transfer failed, or the failure of the last attempt of one that waits to try again. The message holds no secret; it may hold a path.</param>
public sealed record TransferSnapshot(
	Guid Id,
	TransferRequest Request,
	TransferState State,
	int Attempt,
	TransferProgress Progress,
	double? BytesPerSecond,
	DateTimeOffset QueuedAt,
	DateTimeOffset? StartedAt,
	DateTimeOffset? FinishedAt,
	DateTimeOffset? RetryAt,
	TransferOutcome? Outcome,
	Exception? Failure)
{
	/// <summary>True once the transfer ended in one way or the other.</summary>
	public bool IsFinished
		=> State is TransferState.Completed or TransferState.CompletedWithErrors or TransferState.Failed or TransferState.Canceled;

	/// <summary>True when <see cref="TransferManager.Retry"/> would start it again.</summary>
	public bool CanRetry
		=> State is TransferState.CompletedWithErrors or TransferState.Failed or TransferState.Canceled;

	/// <summary>True when <see cref="TransferManager.Cancel"/> would stop it.</summary>
	public bool CanCancel
		=> !IsFinished;
}

/// <summary>What <see cref="TransferManager.Changed"/> tells.</summary>
public sealed class TransferChangedEventArgs(TransferChange change, TransferSnapshot transfer) : EventArgs
{
	public TransferChange Change { get; } = change;

	/// <summary>The transfer as it was when the change happened; for <see cref="TransferChange.Removed"/>, as it was when it was removed.</summary>
	public TransferSnapshot Transfer { get; } = transfer;
}
