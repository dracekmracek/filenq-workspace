// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Workspace.Controller;
using FilenQ.Workspace.Storage;

namespace FilenQ.Workspace.Plans;

/// <summary>What a bar of the workspace says; the window puts the words on it.</summary>
public enum WorkspaceBannerKind
{
	/// <summary>The file of workspaces is damaged. It is left as it is, nothing is written to it, and what is on the screen stays there.</summary>
	FileUnreadable = 0,

	/// <summary>The file of workspaces was written by a newer version. It is left as it is.</summary>
	FileNewer = 1,

	/// <summary>The file of workspaces could not be read at all, which is not the same as a file that is damaged: nothing is written over what could not be read.</summary>
	FileNotRead = 2,

	/// <summary>The workspaces do not fit in the file.</summary>
	LimitReached = 3,

	/// <summary>The tab named a workspace that is not in the file: another one is shown.</summary>
	WorkspaceNotFound = 4,

	/// <summary>The tab named a host that does not exist: the workspace is on none.</summary>
	HostNotFound = 5,

	/// <summary>The host prefers a layout that this version does not know: the standard layout was used.</summary>
	UnknownLayout = 6,
}

/// <summary>What the buttons of a bar do, in the order that they are shown. Each of them is the person's decision, and the window asks before the ones that replace a file.</summary>
[Flags]
public enum WorkspaceBannerActions
{
	/// <summary>No button.</summary>
	None = 0,

	/// <summary>Reads the file again.</summary>
	TryAgain = 1,

	/// <summary>Sets the file that cannot be used aside and writes the workspace that is shown into a new one.</summary>
	StartFresh = 2,

	/// <summary>Brings back the version of the file from before the last write.</summary>
	RestoreBackup = 4,
}

/// <summary>One bar that the workspace shows above its tiles.</summary>
/// <param name="Key">What the bar is a bar of: the window keeps the bar that it made while the key is the same, and a closed bar is remembered by it.</param>
/// <param name="Kind">What the bar says.</param>
/// <param name="Problem">The reason that the store gave, when it gave one for this bar; null otherwise.</param>
/// <param name="Actions">The buttons.</param>
/// <param name="Closable">Whether the person can close the bar (a notice of what a tab asked for); a bar about the file stays while the file is a problem.</param>
public sealed record WorkspaceBanner(string Key, WorkspaceBannerKind Kind, string? Problem, WorkspaceBannerActions Actions, bool Closable);

/// <summary>Works out which bars a workspace shows from what the controller reports. Pure: the bars that were closed are given, and nothing is kept.</summary>
public static class WorkspaceBanners
{
	/// <summary>The key of the bar about a damaged file.</summary>
	public const string UnreadableKey = "unreadable";

	/// <summary>The key of the bar about a file of a newer version.</summary>
	public const string NewerKey = "newer";

	/// <summary>The key of the bar about a file that could not be read.</summary>
	public const string NotReadKey = "not-read";

	/// <summary>The key of the bar about the limit of the file.</summary>
	public const string LimitKey = "limit";

	/// <summary>The key of the notice that the workspace of the tab was not found.</summary>
	public const string WorkspaceNotFoundKey = "notice-workspace";

	/// <summary>The key of the notice that the host of the tab was not found.</summary>
	public const string HostNotFoundKey = "notice-host";

	/// <summary>The key of the notice that the preferred layout is not known.</summary>
	public const string UnknownLayoutKey = "notice-layout";

	/// <summary>The bars of a snapshot.</summary>
	/// <param name="snapshot">What the controller reports.</param>
	/// <param name="dismissed">The keys of the notices that the person closed.</param>
	public static ImmutableArray<WorkspaceBanner> Of(WorkspaceControllerSnapshot snapshot, IReadOnlySet<string> dismissed)
	{
		ArgumentNullException.ThrowIfNull(snapshot);

		return Of(snapshot.StoreStatus, snapshot.StoreProblem, snapshot.BackupAvailable, snapshot.SaveProblem, snapshot.Notices, dismissed);
	}

	/// <summary>The bars for what the controller reports.</summary>
	/// <param name="status">What the file was when it was last read or written.</param>
	/// <param name="problem">The reason that the store gave for a file that cannot be used, or null.</param>
	/// <param name="backupAvailable">Whether the version before the last write exists.</param>
	/// <param name="saveProblem">Why the workspace is not written.</param>
	/// <param name="notices">What a tab asked for and did not get.</param>
	/// <param name="dismissed">The keys of the notices that the person closed.</param>
	public static ImmutableArray<WorkspaceBanner> Of(WorkspaceStoreStatus status, string? problem, bool backupAvailable, WorkspaceSaveProblem saveProblem, WorkspaceNotices notices, IReadOnlySet<string> dismissed)
	{
		ArgumentNullException.ThrowIfNull(dismissed);

		ImmutableArray<WorkspaceBanner>.Builder banners = ImmutableArray.CreateBuilder<WorkspaceBanner>();
		WorkspaceBannerActions fileActions = backupAvailable ? WorkspaceBannerActions.StartFresh | WorkspaceBannerActions.RestoreBackup : WorkspaceBannerActions.StartFresh;

		switch (status)
		{
			case WorkspaceStoreStatus.Unreadable:
				banners.Add(new(UnreadableKey, WorkspaceBannerKind.FileUnreadable, string.IsNullOrWhiteSpace(problem) ? null : problem, fileActions, false));
				break;

			case WorkspaceStoreStatus.NewerVersion:
				banners.Add(new(NewerKey, WorkspaceBannerKind.FileNewer, null, fileActions, false));
				break;
		}

		if (saveProblem == WorkspaceSaveProblem.FileNotRead)
			banners.Add(new(NotReadKey, WorkspaceBannerKind.FileNotRead, null, WorkspaceBannerActions.TryAgain, false));

		if (saveProblem == WorkspaceSaveProblem.Limit)
			banners.Add(new(LimitKey, WorkspaceBannerKind.LimitReached, null, WorkspaceBannerActions.None, false));

		AddNotice(banners, notices, WorkspaceNotices.WorkspaceNotFound, WorkspaceNotFoundKey, WorkspaceBannerKind.WorkspaceNotFound, dismissed);
		AddNotice(banners, notices, WorkspaceNotices.HostNotFound, HostNotFoundKey, WorkspaceBannerKind.HostNotFound, dismissed);
		AddNotice(banners, notices, WorkspaceNotices.UnknownLayout, UnknownLayoutKey, WorkspaceBannerKind.UnknownLayout, dismissed);

		return banners.ToImmutable();
	}

	private static void AddNotice(ImmutableArray<WorkspaceBanner>.Builder banners, WorkspaceNotices notices, WorkspaceNotices notice, string key, WorkspaceBannerKind kind, IReadOnlySet<string> dismissed)
	{
		if (notices.HasFlag(notice) && !dismissed.Contains(key))
			banners.Add(new(key, kind, null, WorkspaceBannerActions.None, true));
	}
}
