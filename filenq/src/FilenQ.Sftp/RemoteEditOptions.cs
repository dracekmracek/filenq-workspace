// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Sftp;

/// <summary>Where a <see cref="RemoteEditSession"/> stands between its working copy and the file on the server.</summary>
public enum RemoteEditState
{
	/// <summary>The working copy is what was downloaded, or what was saved last.</summary>
	Clean,

	/// <summary>The working copy was changed and the change is not on the server: it was not saved yet, or the last save failed (<see cref="RemoteEditSession.LastError"/>).</summary>
	Modified,

	/// <summary>A save is under way.</summary>
	Saving,

	/// <summary>
	/// The file on the server is not the version that was downloaded (it was changed or removed by somebody else) and the working copy has changes of its own.
	/// Nothing is saved until the caller decides (<see cref="RemoteEditSession.ResolveConflictAsync"/>, <see cref="RemoteEditSession.SaveCopyAsync"/>).
	/// </summary>
	Conflict,

	/// <summary>The session was closed.</summary>
	Closed,
}

/// <summary>What a save did.</summary>
public enum RemoteEditSaveOutcome
{
	/// <summary>The working copy has no changes (or only a new modification time): nothing was sent.</summary>
	NothingToSave,

	/// <summary>The changes are on the server.</summary>
	Saved,

	/// <summary>The server's file is another version than the one that was downloaded. Nothing was replaced.</summary>
	Conflict,
}

/// <summary>What to do with a <see cref="RemoteEditState.Conflict"/>.</summary>
public enum RemoteEditResolution
{
	/// <summary>Replace what is on the server (or put the file back, when it was removed) with the working copy: the other change is lost.</summary>
	OverwriteRemote,

	/// <summary>Take what is on the server into the working copy: the changes of the working copy are lost.</summary>
	TakeRemote,
}

/// <summary>Why a remote edit could not start or go on, other than the server and the network failing (<see cref="SftpOperationException"/>) or the local file system (<see cref="IOException"/>).</summary>
public enum RemoteEditFailure
{
	/// <summary>The file is larger than <see cref="RemoteEditOptions.MaxFileSize"/>: an editor is not what one opens such a file with, and it should not be downloaded for nothing.</summary>
	TooLarge,

	/// <summary>The file on the server changed while it was downloaded, so the working copy is not one version of it.</summary>
	ChangedWhileDownloading,

	/// <summary>The working copy kept changing while it was copied for a save (a program is writing it): the save was not made and can be repeated.</summary>
	WorkingCopyKeepsChanging,
}

public sealed class RemoteEditException(RemoteEditFailure reason, string message) : Exception(message)
{
	public RemoteEditFailure Reason { get; } = reason;
}

public sealed class RemoteEditOptions
{
	/// <summary>A folder of this application's own, private to the user, in which a session makes a folder of its own for the working copy (under the local application data, for one).</summary>
	public required string WorkFolder { get; init; }

	/// <summary>The largest file that is opened, in bytes. A larger file is refused before anything is downloaded.</summary>
	public long MaxFileSize { get; init; } = 64L * 1024 * 1024;

	/// <summary>
	/// Write the changes straight into the file on the server instead of replacing it with a new file. Off: a save never leaves half a file, but the new file
	/// belongs to the user who saves (an owner or group that is another one is lost, as are hard links and extended attributes). On: the file keeps all
	/// that, and a connection that fails in the middle of a save leaves it damaged.
	/// </summary>
	public bool WriteInPlace { get; init; }

	internal void Validate()
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(WorkFolder);
		ArgumentOutOfRangeException.ThrowIfLessThan(MaxFileSize, 1);
	}
}
