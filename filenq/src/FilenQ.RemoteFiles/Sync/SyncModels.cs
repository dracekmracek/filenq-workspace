// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.RemoteFiles.Sync;

/// <summary>Which side of a synchronization is made to look like the other.</summary>
public enum SyncDirection
{
	/// <summary>What is new or changed on this computer goes to the server.</summary>
	LocalToRemote,

	/// <summary>What is new or changed on the server comes to this computer.</summary>
	RemoteToLocal,

	/// <summary>
	/// The newer of two different files goes to the other side and what is on one side only is copied to the other. Nothing is ever deleted: without a record of an earlier synchronization a file that
	/// is missing on one side cannot be told from one that is new on the other.
	/// </summary>
	Both,
}

/// <summary>What tells two files with the same name apart.</summary>
[Flags]
public enum SyncCompare
{
	/// <summary>The sizes differ. A size that the server does not give is not compared.</summary>
	Size = 1,

	/// <summary>The modification times differ by more than <see cref="SyncOptions.TimeTolerance"/>. A time that is not exact (<see cref="RemoteEntry.IsModifiedExact"/>) is not compared.</summary>
	Time = 2,
}

/// <summary>What a synchronization looks at and what it may do. A comparison never reads the content of a file: two files with the same size and time are the same file.</summary>
public sealed class SyncOptions
{
	/// <summary>The most entries of a plan that are listed as problems; the totals count all of them.</summary>
	public const int MaxProblemsKept = 1000;

	/// <summary>The longest mask, in characters.</summary>
	public const int MaxMaskLength = 512;

	/// <summary>The most masks.</summary>
	public const int MaxMasks = 1000;

	public SyncDirection Direction { get; init; } = SyncDirection.LocalToRemote;

	/// <summary>
	/// Delete what is on the destination side only: with <see cref="SyncDirection.LocalToRemote"/> the files and folders that the server has and this computer has not, with
	/// <see cref="SyncDirection.RemoteToLocal"/> the other way round, and permanently. Off by default. A folder is deleted only when everything in it is deleted too: a file that is left out
	/// (excluded, a link, a name that cannot be used, a folder that could not be read) keeps its folders. It is not accepted with <see cref="SyncDirection.Both"/>.
	/// </summary>
	public bool DeleteOrphans { get; init; }

	/// <summary>
	/// In one direction only: replace a file at the destination that is newer than the one at the source. Off by default: such a file was changed on the other side, and replacing it would lose that
	/// change, so it is listed as a problem and left alone. With <see cref="SyncDirection.Both"/> the newer file always wins and this is not looked at.
	/// </summary>
	public bool OverwriteNewer { get; init; }

	public SyncCompare Compare { get; init; } = SyncCompare.Size | SyncCompare.Time;

	/// <summary>
	/// Two times that differ by no more than this are the same time. A server or a file system that keeps times to the second or to two seconds (FAT) must not make every file look changed.
	/// </summary>
	public TimeSpan TimeTolerance { get; init; } = TimeSpan.FromSeconds(2);

	/// <summary>
	/// Masks of the entries that are left out on both sides, and never changed or deleted: <c>*.tmp</c> or <c>Thumbs.db</c> (the name, at any depth), <c>build/</c> (a folder, with all that is in it),
	/// <c>docs/*.log</c> (a path from the synchronized folder, with <c>/</c>). <c>*</c> stands for any characters but <c>/</c>, <c>**</c> for any characters at all, <c>?</c> for one character; case
	/// does not matter.
	/// </summary>
	public IReadOnlyList<string> Exclude { get; init; } = [];

	/// <summary>The most actions of a plan. A plan with more fails with <see cref="RemoteFailureReason.FolderTooLarge"/>, before anything is changed.</summary>
	public int MaxActions { get; init; } = 200_000;

	/// <summary>The most folders a plan enters, on both sides together counted once per pair; a tree with more fails with <see cref="RemoteFailureReason.FolderTooLarge"/>.</summary>
	public int MaxFolders { get; init; } = 100_000;

	/// <summary>Folders nested deeper than this (the folder given is level 0) are not entered; they are listed as a problem.</summary>
	public int MaxDepth { get; init; } = 100;

	/// <summary>How seldom the progress is reported. The tests make it shorter.</summary>
	internal TimeSpan ProgressInterval { get; init; } = TimeSpan.FromMilliseconds(100);

	internal void Validate()
	{
		if (!Enum.IsDefined(Direction))
			throw new ArgumentOutOfRangeException(nameof(Direction));

		if (Direction is SyncDirection.Both && DeleteOrphans)
			throw new ArgumentException("A synchronization in both directions cannot tell a deleted file from a new one and deletes nothing.", nameof(DeleteOrphans));

		if (Compare is 0 || (Compare & ~(SyncCompare.Size | SyncCompare.Time)) is not 0)
			throw new ArgumentOutOfRangeException(nameof(Compare));

		ArgumentOutOfRangeException.ThrowIfLessThan(TimeTolerance, TimeSpan.Zero);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(TimeTolerance, TimeSpan.FromDays(1));
		ArgumentOutOfRangeException.ThrowIfLessThan(MaxActions, 1);
		ArgumentOutOfRangeException.ThrowIfLessThan(MaxFolders, 1);
		ArgumentOutOfRangeException.ThrowIfLessThan(MaxDepth, 1);
		ArgumentOutOfRangeException.ThrowIfLessThan(ProgressInterval, TimeSpan.Zero);
		ArgumentNullException.ThrowIfNull(Exclude);
		SyncMasks.Validate(Exclude);
	}
}

public enum SyncActionKind
{
	/// <summary>Make a folder on the server.</summary>
	CreateRemoteFolder,

	/// <summary>Make a folder on this computer.</summary>
	CreateLocalFolder,

	/// <summary>Send a file of this computer to the server.</summary>
	Upload,

	/// <summary>Fetch a file of the server to this computer.</summary>
	Download,

	/// <summary>Delete a file on the server.</summary>
	DeleteRemoteFile,

	/// <summary>Delete a file on this computer, permanently.</summary>
	DeleteLocalFile,

	/// <summary>Delete a folder on the server, which is empty by then.</summary>
	DeleteRemoteFolder,

	/// <summary>Delete a folder on this computer, which is empty by then.</summary>
	DeleteLocalFolder,
}

/// <summary>Why an action is in the plan.</summary>
public enum SyncReason
{
	/// <summary>The other side does not have the item.</summary>
	Missing,

	/// <summary>The file is newer on the side that sends it, by more than the tolerance.</summary>
	Newer,

	/// <summary>The sizes differ, and the times say nothing (equal within the tolerance, or not compared).</summary>
	SizeDiffers,

	/// <summary>The file at the destination is newer, and the person asked for newer files to be replaced.</summary>
	ReplacesNewer,

	/// <summary>The item is not on the side that is the source, and orphans are deleted.</summary>
	NotOnSource,
}

/// <summary>
/// One thing a synchronization does. What the action replaces or deletes is recorded as it was when it was compared (<see cref="LocalVersion"/>, <see cref="RemoteVersion"/>), and the action is
/// not done when the item is another version by the time it is its turn: a file that somebody changed in between is never overwritten or deleted.
/// </summary>
public sealed record SyncAction
{
	public required SyncActionKind Kind { get; init; }

	/// <summary>The path from the synchronized folders, with <c>/</c>; empty for the synchronized folder itself.</summary>
	public required string RelativePath { get; init; }

	/// <summary>The path on this computer.</summary>
	public required string LocalPath { get; init; }

	/// <summary>The path on the server.</summary>
	public required string RemotePath { get; init; }

	public SyncReason Reason { get; init; }

	/// <summary>The bytes that a transfer moves, or that a deleted file had; 0 for a folder.</summary>
	public long Size { get; init; }

	/// <summary>The file on this computer as it was when it was compared: the one that an upload sends and that a download replaces or a deletion deletes; <see langword="null"/> when there is none.</summary>
	public RemoteFileVersion? LocalVersion { get; init; }

	/// <summary>The file on the server as it was when it was compared: the one that a download fetches and that an upload replaces or a deletion deletes; <see langword="null"/> when there is none, or when the listing did not give its size and time.</summary>
	public RemoteFileVersion? RemoteVersion { get; init; }

	public bool IsTransfer
		=> Kind is SyncActionKind.Upload or SyncActionKind.Download;

	public bool IsDelete
		=> Kind is SyncActionKind.DeleteRemoteFile or SyncActionKind.DeleteLocalFile or SyncActionKind.DeleteRemoteFolder or SyncActionKind.DeleteLocalFolder;
}

/// <summary>Something that a plan leaves alone because it cannot decide, or cannot read, or may not.</summary>
public enum SyncProblemKind
{
	/// <summary>A file on one side and a folder on the other have the same name.</summary>
	TypeMismatch,

	/// <summary>In one direction: the file at the destination is newer, and newer files are not replaced (<see cref="SyncOptions.OverwriteNewer"/>).</summary>
	DestinationNewer,

	/// <summary>In both directions: two files differ, and nothing says which is the one to keep (the same time and another size, or no time that can be compared).</summary>
	Conflict,

	/// <summary>Names that differ only in case, on one side or across the two: the file system of one of the sides could take them for the same file.</summary>
	NameCollision,

	/// <summary>A name that the other side cannot have (on this computer: a character or a name that Windows does not allow; on the server: a name it does not take).</summary>
	NameNotUsable,

	/// <summary>A folder that could not be listed. Nothing in it, on either side, is changed or deleted.</summary>
	Unreadable,

	/// <summary>A folder nested deeper than <see cref="SyncOptions.MaxDepth"/>.</summary>
	TooDeep,
}

/// <param name="Kind">What is the matter.</param>
/// <param name="RelativePath">The item, from the synchronized folders, with <c>/</c>.</param>
/// <param name="Error">The reason for <see cref="SyncProblemKind.Unreadable"/>; otherwise <see langword="null"/>.</param>
public sealed record SyncProblem(SyncProblemKind Kind, string RelativePath, Exception? Error = null);

/// <summary>Where the comparison stands. The counts only grow.</summary>
/// <param name="FoldersScanned">Folders compared.</param>
/// <param name="EntriesSeen">Entries looked at, on both sides.</param>
/// <param name="ActionsPlanned">Actions in the plan so far.</param>
/// <param name="CurrentFolder">The folder that is being read, from the synchronized folders; for the user interface only.</param>
public readonly record struct SyncScanProgress(int FoldersScanned, int EntriesSeen, int ActionsPlanned, string? CurrentFolder);

/// <summary>
/// What a synchronization would do, as a list of actions in the order they are done (folders and transfers as they are met, then deleted files, then deleted folders from the deepest) and what it
/// leaves alone. A plan is made without changing anything on either side (a dry run) and is carried out with <see cref="RemoteFolderSync.ExecuteSyncAsync"/>.
/// </summary>
public sealed class SyncPlan
{
	internal SyncPlan(
		string localFolder,
		string remoteFolder,
		SyncOptions options,
		IReadOnlyList<SyncAction> actions,
		int problemsTotal,
		IReadOnlyList<SyncProblem> problems,
		int upToDate,
		int excluded,
		int leftOut,
		bool timesNotCompared,
		bool sourceFolderIsEmpty)
	{
		LocalFolder = localFolder;
		RemoteFolder = remoteFolder;
		Options = options;
		Actions = actions;
		ProblemsTotal = problemsTotal;
		Problems = problems;
		UpToDate = upToDate;
		Excluded = excluded;
		LeftOut = leftOut;
		TimesNotCompared = timesNotCompared;
		SourceFolderIsEmpty = sourceFolderIsEmpty;

		foreach (SyncAction action in actions)
		{
			switch (action.Kind)
			{
				case SyncActionKind.Upload:
					UploadCount++;
					BytesToUpload += action.Size;
					break;
				case SyncActionKind.Download:
					DownloadCount++;
					BytesToDownload += action.Size;
					break;
				case SyncActionKind.CreateRemoteFolder:
				case SyncActionKind.CreateLocalFolder:
					FoldersToCreate++;
					break;
				case SyncActionKind.DeleteRemoteFile:
				case SyncActionKind.DeleteLocalFile:
					FilesToDelete++;
					break;
				default:
					FoldersToDelete++;
					break;
			}
		}
	}

	/// <summary>The synchronized folder on this computer, as a full path.</summary>
	public string LocalFolder { get; }

	/// <summary>The synchronized folder on the server.</summary>
	public string RemoteFolder { get; }

	public SyncOptions Options { get; }

	public IReadOnlyList<SyncAction> Actions { get; }

	/// <summary>Everything that is left alone for a reason (<see cref="SyncProblemKind"/>), all of it.</summary>
	public int ProblemsTotal { get; }

	/// <summary>The first <see cref="SyncOptions.MaxProblemsKept"/> of them.</summary>
	public IReadOnlyList<SyncProblem> Problems { get; }

	/// <summary>Files that are the same on both sides.</summary>
	public int UpToDate { get; }

	/// <summary>Entries that the masks left out, on either side.</summary>
	public int Excluded { get; }

	/// <summary>Links and special files, which a synchronization neither copies nor follows nor deletes.</summary>
	public int LeftOut { get; }

	/// <summary>
	/// Some files were compared by size only although the times were asked for, because a server's times are not exact, or because a server that cannot keep a time would show every file that was
	/// sent as newer than its source.
	/// </summary>
	public bool TimesNotCompared { get; }

	/// <summary>
	/// The folder that the destination is made to look like has nothing in it, and orphans are deleted, so that the plan deletes everything that the destination has. It is what a drive that is not there,
	/// or a folder that was emptied by mistake, leads to; a screen should say so before it asks to go on.
	/// </summary>
	public bool SourceFolderIsEmpty { get; }

	public int UploadCount { get; }

	public int DownloadCount { get; }

	public long BytesToUpload { get; }

	public long BytesToDownload { get; }

	public int FoldersToCreate { get; }

	public int FilesToDelete { get; }

	public int FoldersToDelete { get; }

	/// <summary>True when there is nothing to do.</summary>
	public bool IsEmpty
		=> Actions.Count is 0;

	/// <summary>
	/// The actions in the order in which a person should read them, which is not the order in which they are done: what removes something first (deleted files, then deleted folders), then the replacement of a
	/// file that is newer than its source, then the other replacements, then the files that are new, then the folders that are made. A list that is cut short for a screen keeps what matters most.
	/// </summary>
	public IReadOnlyList<SyncAction> ByRisk()
		=> [.. Actions.OrderBy(static action => Rank(action))];

	private static int Rank(SyncAction action)
		=> action switch
		{
			{ IsDelete: true } => 0,
			{ IsTransfer: true, Reason: SyncReason.ReplacesNewer } => 1,
			{ IsTransfer: true, Reason: not SyncReason.Missing } => 2,
			{ IsTransfer: true } => 3,
			_ => 4,
		};
}

/// <summary>Where a synchronization stands. The counts only grow.</summary>
/// <param name="ActionsDone">Actions that ended, whether they worked or failed.</param>
/// <param name="ActionsTotal">Actions in the plan.</param>
/// <param name="ActionsFailed">Actions that failed.</param>
/// <param name="BytesDone">Bytes moved so far, with what the file in progress has moved.</param>
/// <param name="BytesTotal">Bytes that the transfers of the plan move.</param>
/// <param name="Current">The path (from the synchronized folders) of the action in progress; for the user interface only, never logged.</param>
public readonly record struct SyncProgress(int ActionsDone, int ActionsTotal, int ActionsFailed, long BytesDone, long BytesTotal, string? Current);

/// <summary>What a synchronization did. The list keeps the first 1000 failures; the totals count all of them.</summary>
public sealed record SyncResult(
	int FilesUploaded,
	int FilesDownloaded,
	int FoldersCreated,
	int FilesDeleted,
	int FoldersDeleted,
	long BytesTransferred,
	int FailuresTotal,
	IReadOnlyList<RemoteTransferFailure> Failures)
{
	/// <summary>Everything the plan said was done.</summary>
	public bool Succeeded
		=> FailuresTotal == 0;
}
