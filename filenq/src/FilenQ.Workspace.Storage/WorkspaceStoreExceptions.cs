// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Workspace.Storage;

/// <summary>The file is unreadable or newer than this version, so a change would risk what the person saved. See <see cref="WorkspaceStore.StartFreshAsync"/>.</summary>
public sealed class WorkspaceStoreUnavailableException(WorkspaceStoreStatus status, string? problem)
	: InvalidOperationException($"The workspace file cannot be changed: {Describe(status, problem)}")
{
	public WorkspaceStoreStatus Status { get; } = status;

	public string? Problem { get; } = problem;

	private static string Describe(WorkspaceStoreStatus status, string? problem)
		=> status switch
		{
			WorkspaceStoreStatus.Unreadable => "it is unreadable" + (problem is null ? "." : ": " + problem),
			WorkspaceStoreStatus.NewerVersion => "it was written by a newer version of the application.",
			_ => "the store is not writable.",
		};
}

/// <summary>Another process (or window) held the file lock for longer than the store waits. Nothing was written; try again.</summary>
public sealed class WorkspaceStoreBusyException()
	: IOException("The workspace file is in use by another process.");

/// <summary>The bound that a change would have gone past.</summary>
public enum WorkspaceLimit
{
	/// <summary>More than <see cref="WorkspaceLimits.MaxWorkspaces"/> workspaces.</summary>
	Count = 0,

	/// <summary>A file larger than <see cref="WorkspaceLimits.MaxFileBytes"/> bytes.</summary>
	FileSize = 1,
}

/// <summary>A change would have gone past a bound of the file (<see cref="WorkspaceLimits"/>). Nothing was written.</summary>
public sealed class WorkspaceLimitException(WorkspaceLimit limit)
	: InvalidOperationException(limit == WorkspaceLimit.Count
		? $"There are already {WorkspaceLimits.MaxWorkspaces} workspaces; remove one first."
		: "The workspaces would be larger than the file can be.")
{
	public WorkspaceLimit Limit { get; } = limit;
}
