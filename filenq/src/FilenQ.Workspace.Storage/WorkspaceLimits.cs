// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Workspace.Storage;

/// <summary>
/// The bounds of the file of workspaces. A change that would go past one is refused, and a file that is past one is unreadable: what reads the file
/// is not trusted to find it well formed, and what writes it must never produce a file that the reader refuses.
/// </summary>
public static class WorkspaceLimits
{
	/// <summary>The most workspaces in the file. A workspace is a tab that a person arranged; nobody keeps more than this open or ready.</summary>
	public const int MaxWorkspaces = 32;

	/// <summary>The longest name of a workspace, in UTF-16 characters. It is shown on a tab and in a list.</summary>
	public const int MaxNameLength = 64;

	/// <summary>The largest file, in bytes. The most workspaces with the longest places in every tile, every character escaped, are smaller than this (a test holds the arithmetic).</summary>
	public const int MaxFileBytes = 16 * 1024 * 1024;
}
