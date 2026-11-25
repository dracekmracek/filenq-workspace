// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.RemoteFiles;

/// <summary>What a folder transfer does with a file that is at the destination already.</summary>
public enum RemoteExistingFilePolicy
{
	/// <summary>The file is not touched and the transfer records a failure for it (<see cref="RemoteFailureReason.AlreadyExists"/>); the rest goes on.</summary>
	Fail,

	/// <summary>The file is not touched, and that is not a failure.</summary>
	Skip,

	/// <summary>The file is replaced.</summary>
	Overwrite,
}

/// <summary>Why an entry of a folder was left out of a transfer.</summary>
public enum RemoteSkipReason
{
	/// <summary>A symbolic link (or, on Windows, a junction): neither copied nor followed, so that a link can never lead a transfer out of its folder or round in a circle.</summary>
	SymbolicLink,

	/// <summary>A socket, a device or a pipe: never opened.</summary>
	SpecialFile,

	/// <summary>A file that is at the destination already, which <see cref="RemoteExistingFilePolicy.Skip"/> leaves alone.</summary>
	ExistingFile,
}

public sealed class RemoteFolderTransferOptions
{
	/// <summary>What happens to a file that is at the destination already. Folders are never a conflict: the content of a folder is merged into one that exists.</summary>
	public RemoteExistingFilePolicy ExistingFiles { get; init; } = RemoteExistingFilePolicy.Fail;

	/// <summary>
	/// Stop at the first file or folder that fails and throw its exception. Off (the default): the failure is recorded, the rest goes on, and the result lists what failed.
	/// A lost connection, a timeout, a server that is closing or a disk that is full ends the transfer either way, because everything after it would fail as well.
	/// </summary>
	public bool StopOnError { get; init; }

	/// <summary>Folders nested deeper than this (the folder given is level 0) are not entered; the folder that is too deep counts as a failure.</summary>
	public int MaxDepth { get; init; } = 100;

	/// <summary>
	/// The most folders a transfer enters (the folder given included). A tree with more ends the transfer with <see cref="RemoteFailureReason.FolderTooLarge"/>. Protocols that cannot tell
	/// a link from a folder list a link that leads back up as a folder again and again; this keeps such a tree from keeping the transfer busy for days.
	/// </summary>
	public int MaxFolders { get; init; } = 100_000;

	/// <summary>Give each file the modification time of its source.</summary>
	public bool PreserveModifiedTime { get; init; } = true;

	/// <summary>How seldom the progress of a transfer is reported (a folder of a hundred thousand small files must not become a hundred thousand messages). The tests make it shorter.</summary>
	internal TimeSpan ProgressInterval { get; init; } = TimeSpan.FromMilliseconds(100);

	internal void Validate()
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(MaxDepth, 1);
		ArgumentOutOfRangeException.ThrowIfLessThan(MaxFolders, 1);
		ArgumentOutOfRangeException.ThrowIfLessThan(ProgressInterval, TimeSpan.Zero);

		if (!Enum.IsDefined(ExistingFiles))
			throw new ArgumentOutOfRangeException(nameof(ExistingFiles));
	}
}

/// <summary>Where a folder transfer stands. The counts only grow.</summary>
/// <param name="FilesCompleted">Files that are at the destination now.</param>
/// <param name="FilesSkipped">Entries left out (<see cref="RemoteSkipReason"/>).</param>
/// <param name="FilesFailed">Entries that failed.</param>
/// <param name="FoldersCreated">Folders that were created at the destination.</param>
/// <param name="BytesTransferred">Bytes of the completed files plus what the file in progress has moved.</param>
/// <param name="CurrentFile">The path (at the source) of the file in progress; for the user interface only, never logged.</param>
public readonly record struct RemoteFolderTransferProgress(int FilesCompleted, int FilesSkipped, int FilesFailed, int FoldersCreated, long BytesTransferred, string? CurrentFile);

/// <summary>An entry of a folder transfer that failed: the path at the source and why.</summary>
public sealed record RemoteTransferFailure(string Path, Exception Error);

/// <summary>An entry of a folder transfer that was left out: the path at the source and why.</summary>
public sealed record RemoteSkippedEntry(string Path, RemoteSkipReason Reason);

/// <summary>What a folder transfer did. The lists keep the first 1000 entries; the totals count all of them.</summary>
/// <param name="FilesTransferred">Files that were transferred.</param>
/// <param name="FoldersCreated">Folders that were created at the destination (one that was there already is not counted).</param>
/// <param name="BytesTransferred">Size of the files that were transferred; a file that was continued from a part file counts whole.</param>
/// <param name="SkippedTotal">Entries that were left out, all of them.</param>
/// <param name="Skipped">The first entries that were left out, and why.</param>
/// <param name="FailuresTotal">Entries that failed, all of them.</param>
/// <param name="Failures">The first entries that failed, and why.</param>
public sealed record RemoteFolderTransferResult(
	int FilesTransferred,
	int FoldersCreated,
	long BytesTransferred,
	int SkippedTotal,
	IReadOnlyList<RemoteSkippedEntry> Skipped,
	int FailuresTotal,
	IReadOnlyList<RemoteTransferFailure> Failures)
{
	/// <summary>Everything that was meant to be transferred is at the destination or was left out on purpose.</summary>
	public bool Succeeded
		=> FailuresTotal == 0;
}
