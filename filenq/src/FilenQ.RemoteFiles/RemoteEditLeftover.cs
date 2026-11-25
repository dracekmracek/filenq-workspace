// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.RemoteFiles;

/// <summary>What a working folder that nobody uses holds, and so what can be done with it.</summary>
public enum RemoteEditLeftoverKind
{
	/// <summary>The working copy has changes that never reached the server: they are what is worth recovering.</summary>
	Unsent,

	/// <summary>
	/// The working copy is what the server gave (or what was saved last). Nothing is lost by removing the folder, but a program that was started before the application
	/// ended may still have the copy open and save into it, so the folder is better taken up again (<see cref="RemoteEditSession.AttachAsync"/>) than removed.
	/// </summary>
	Unchanged,

	/// <summary>The folder remembers its edit, but the working copy is not there: there is nothing to send, and nothing to recover.</summary>
	CopyMissing,

	/// <summary>The application ended while the file was downloaded: no program ever got the copy, and nothing in the folder is of use.</summary>
	Unfinished,

	/// <summary>
	/// The folder is not one that this version made, or its journal cannot be trusted, or the working copy cannot be read (<see cref="RemoteEditLeftover.Problem"/> says
	/// which). Nothing is done to it unless a person asks (<see cref="RemoteEditRecovery.DiscardAsync"/> with <c>discardChanges</c>).
	/// </summary>
	Unreadable,

	/// <summary>An edit that is open holds the folder: of this process, or of another one.</summary>
	InUse,
}

/// <summary>
/// A working folder that an earlier run of the application left behind (see <see cref="RemoteEditRecovery.FindAsync"/>). It is what the folder was when it was looked at; the
/// operations that use it look again.
/// </summary>
public sealed class RemoteEditLeftover
{
	internal RemoteEditLeftover(string folder, RemoteEditLeftoverKind kind, EditJournal? journal = null, string? localPath = null, string? problem = null, long? length = null, DateTimeOffset? modifiedUtc = null)
	{
		Folder = folder;
		Kind = kind;
		Journal = journal;
		LocalPath = localPath;
		Problem = problem;
		Length = length;
		ModifiedUtc = modifiedUtc;
	}

	public string Folder { get; }

	public RemoteEditLeftoverKind Kind { get; }

	/// <summary>The file on the server that the working copy belongs to; known for <see cref="RemoteEditLeftoverKind.Unsent"/>, <see cref="RemoteEditLeftoverKind.Unchanged"/> and <see cref="RemoteEditLeftoverKind.CopyMissing"/>.</summary>
	public string? RemotePath
		=> Journal?.RemotePath;

	/// <summary>What the caller of <see cref="RemoteEditSession.OpenAsync"/> put in <see cref="RemoteEditOptions.Context"/>, where <see cref="RemotePath"/> is known.</summary>
	public string? Context
		=> Journal?.Context;

	/// <summary>When the file was opened, where <see cref="RemotePath"/> is known.</summary>
	public DateTimeOffset? OpenedUtc
		=> Journal?.OpenedUtc;

	/// <summary>The working copy, where there is a journal that names it (it may not be there: <see cref="RemoteEditLeftoverKind.CopyMissing"/>).</summary>
	public string? LocalPath { get; }

	/// <summary>The size of the working copy now, where it was looked at.</summary>
	public long? Length { get; }

	/// <summary>When the working copy was written last, where it was looked at.</summary>
	public DateTimeOffset? ModifiedUtc { get; }

	/// <summary>Why a folder is <see cref="RemoteEditLeftoverKind.Unreadable"/>.</summary>
	public string? Problem { get; }

	internal EditJournal? Journal { get; }
}
