// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Workspace.Binding;
using FilenQ.Workspace.Storage;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Controller;

/// <summary>Things that a tab asked for and did not get exactly, which the window says once when it opens.</summary>
[Flags]
public enum WorkspaceNotices
{
	/// <summary>Nothing to say.</summary>
	None = 0,

	/// <summary>The tab named a workspace that the file does not have (it was deleted, or the tab came from another computer): another workspace is shown.</summary>
	WorkspaceNotFound = 1,

	/// <summary>The tab asked for the workspace of a host that is not among the profiles: a workspace that is on no host is shown, and no host was made up.</summary>
	HostNotFound = 2,

	/// <summary>The profile of the host prefers a layout that is not one of the built-in layouts (<see cref="WorkspaceControllerSnapshot.UnknownLayoutKey"/>): the standard one was used.</summary>
	UnknownLayout = 4,
}

/// <summary>Why the workspace is not written, or was not the last time it was tried. Every one of them leaves the workspace as it is on the screen; none loses it.</summary>
public enum WorkspaceSaveProblem
{
	/// <summary>Nothing is in the way: the last write succeeded, or none was needed.</summary>
	None = 0,

	/// <summary>The file is damaged or was written by a newer build and is protected until the person decides (<see cref="WorkspaceControllerSnapshot.StoreStatus"/>).</summary>
	FileProtected = 1,

	/// <summary>Another window or program held the file for longer than the store waits. A later change or a flush tries again.</summary>
	Busy = 2,

	/// <summary>The file would hold more workspaces than a file may, or be larger than it may be.</summary>
	Limit = 3,

	/// <summary>The disk refused: no room, no permission, a folder that is gone. A later change or a flush tries again.</summary>
	Failed = 4,

	/// <summary>The file could not be read at all (an access that is denied, a disk that fails), which is not the same as a file that is damaged: nothing is written over what could not be read, and opening again reads it again.</summary>
	FileNotRead = 5,
}

/// <summary>A workspace in the list that a person switches between.</summary>
/// <param name="Id">The identity.</param>
/// <param name="Name">The name.</param>
/// <param name="LinkedHost">The host that the workspace is on, or <see cref="Guid.Empty"/>.</param>
public sealed record WorkspaceListItem(Guid Id, string Name, Guid LinkedHost);

/// <summary>What a window that shows one workspace draws, at one moment. It is immutable: a later change makes a new one.</summary>
/// <param name="Revision">Counts the snapshots that the controller made, from 0; no two have the same.</param>
/// <param name="Workspace">The workspace that is shown, or null before one is opened, after the controller was closed, and when opening failed.</param>
/// <param name="Targets">What each tile of <see cref="Workspace"/> works on, in the order of <see cref="TileLayout.Tiles"/>. Empty when no workspace is shown. A target holds no session: that it can start does not mean that anything is connected.</param>
/// <param name="Workspaces">The workspaces that a person can switch to: those in the file, in the order of the file, and the one that is shown when it is not in the file yet.</param>
/// <param name="StoreStatus">What the file was when it was last read or written.</param>
/// <param name="StoreProblem">What is wrong with a file that is <see cref="WorkspaceStoreStatus.Unreadable"/> or <see cref="WorkspaceStoreStatus.NewerVersion"/>, without any content of it.</param>
/// <param name="BackupAvailable">Whether the version of the file before the last write exists.</param>
/// <param name="CanSave">Whether a change would be written: the file could be read and is not protected.</param>
/// <param name="HasUnsavedChanges">Whether what is on the screen differs from what is in the file, because a write is on its way, did not succeed, or is not possible.</param>
/// <param name="SaveProblem">Why the last write did not succeed.</param>
/// <param name="Notices">What the window says about how the workspace was found.</param>
/// <param name="UnknownLayoutKey">The layout that the host's profile prefers when <see cref="WorkspaceNotices.UnknownLayout"/> is set, else null.</param>
public sealed record WorkspaceControllerSnapshot(
	long Revision,
	WorkspaceDocument? Workspace,
	ImmutableArray<TileTarget> Targets,
	ImmutableArray<WorkspaceListItem> Workspaces,
	WorkspaceStoreStatus StoreStatus,
	string? StoreProblem,
	bool BackupAvailable,
	bool CanSave,
	bool HasUnsavedChanges,
	WorkspaceSaveProblem SaveProblem,
	WorkspaceNotices Notices,
	string? UnknownLayoutKey)
{
	/// <summary>Whether a workspace is shown.</summary>
	public bool IsOpen
		=> Workspace is not null;

	/// <summary>The target of a tile, or null when the tile is not in the workspace.</summary>
	public TileTarget? TargetOf(TileId tile)
	{
		foreach (TileTarget target in Targets)
		{
			if (target.Tile == tile)
				return target;
		}

		return null;
	}
}

/// <summary>Raised after the snapshot of a controller changed.</summary>
public sealed class WorkspaceControllerChangedEventArgs(WorkspaceControllerSnapshot snapshot) : EventArgs
{
	/// <summary>The state after the change.</summary>
	public WorkspaceControllerSnapshot Snapshot { get; } = snapshot;
}

/// <summary>What became of a request to change the layout.</summary>
public enum WorkspaceEditOutcome
{
	/// <summary>No workspace is shown, so there was nothing to change.</summary>
	NotOpen = 0,

	/// <summary>The edit was refused (<see cref="WorkspaceEditResult.Refusal"/> says why); nothing changed.</summary>
	Refused = 1,

	/// <summary>The edit was carried out and found nothing to change.</summary>
	Unchanged = 2,

	/// <summary>The layout changed.</summary>
	Changed = 3,

	/// <summary>The key is not one of <see cref="FilenQ.Workspace.Tiles.BuiltInLayouts.Keys"/>; nothing changed.</summary>
	UnknownLayout = 4,

	/// <summary>The host is not among the profiles that the controller was given; nothing changed.</summary>
	UnknownHost = 5,
}

/// <summary>The answer to a change of the layout, of the host that the workspace is on, or of the hosts that exist.</summary>
/// <param name="Outcome">What became of the request.</param>
/// <param name="Refusal">Why a layout edit was refused, else <see cref="LayoutRefusal.None"/>.</param>
/// <param name="Changes">What the tiles now work on that they did not, with the sessions that must end (<see cref="TargetChange.EndsSession"/>) and the production hosts that a tile now works on (<see cref="TargetChange.EntersProduction"/>). Empty unless the layout changed.</param>
public readonly record struct WorkspaceEditResult(WorkspaceEditOutcome Outcome, LayoutRefusal Refusal, ImmutableArray<TargetChange> Changes)
{
	/// <summary>Whether the workspace changed.</summary>
	public bool Changed
		=> Outcome == WorkspaceEditOutcome.Changed;

	internal static WorkspaceEditResult NotOpen
		=> new(WorkspaceEditOutcome.NotOpen, LayoutRefusal.None, []);

	internal static WorkspaceEditResult Unchanged
		=> new(WorkspaceEditOutcome.Unchanged, LayoutRefusal.None, []);

	internal static WorkspaceEditResult RefusedFor(LayoutRefusal refusal)
		=> new(WorkspaceEditOutcome.Refused, refusal, []);

	internal static WorkspaceEditResult UnknownLayout
		=> new(WorkspaceEditOutcome.UnknownLayout, LayoutRefusal.None, []);

	internal static WorkspaceEditResult UnknownHost
		=> new(WorkspaceEditOutcome.UnknownHost, LayoutRefusal.None, []);

	internal static WorkspaceEditResult ChangedBy(ImmutableArray<TargetChange> changes)
		=> new(WorkspaceEditOutcome.Changed, LayoutRefusal.None, changes);
}
