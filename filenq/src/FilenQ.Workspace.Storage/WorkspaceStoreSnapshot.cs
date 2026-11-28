// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;

namespace FilenQ.Workspace.Storage;

/// <summary>What the store found in its file.</summary>
public enum WorkspaceStoreStatus
{
	/// <summary>The file was read and every workspace in it is valid.</summary>
	Ok = 0,

	/// <summary>There is no file yet. The store is empty and a write creates the file.</summary>
	Missing = 1,

	/// <summary>The file exists but cannot be used (not valid JSON, a rule is broken, a layout is wrong, it is too large). It is never overwritten without the person's say.</summary>
	Unreadable = 2,

	/// <summary>A newer version of the application wrote the file. This version leaves it alone, so that nothing it does not know is lost.</summary>
	NewerVersion = 3,
}

/// <summary>An immutable view of the store at one moment.</summary>
/// <param name="Workspaces">The workspaces in the order of the file. Empty unless <see cref="Status"/> is <see cref="WorkspaceStoreStatus.Ok"/>.</param>
/// <param name="Revision">The write counter of the file; 0 when there is no file.</param>
/// <param name="Status">Whether the file could be used.</param>
/// <param name="Problem">When the status is <see cref="WorkspaceStoreStatus.Unreadable"/> or <see cref="WorkspaceStoreStatus.NewerVersion"/>: what is wrong, without any content of the file.</param>
/// <param name="BackupAvailable">Whether the version before the last write exists and could be restored.</param>
public sealed record WorkspaceStoreSnapshot(ImmutableArray<WorkspaceDocument> Workspaces, long Revision, WorkspaceStoreStatus Status, string? Problem, bool BackupAvailable)
{
	/// <summary>Whether a change would be accepted. A file that is unreadable or newer is protected until the person decides what to do with it.</summary>
	public bool CanWrite
		=> Status is WorkspaceStoreStatus.Ok or WorkspaceStoreStatus.Missing;

	/// <summary>The workspace with the identity, or null.</summary>
	public WorkspaceDocument? Find(Guid id)
	{
		foreach (WorkspaceDocument workspace in Workspaces)
		{
			if (workspace.Id == id)
				return workspace;
		}

		return null;
	}
}

/// <summary>Raised after the store wrote a change.</summary>
public sealed class WorkspacesChangedEventArgs(WorkspaceStoreSnapshot snapshot) : EventArgs
{
	public WorkspaceStoreSnapshot Snapshot { get; } = snapshot;
}
