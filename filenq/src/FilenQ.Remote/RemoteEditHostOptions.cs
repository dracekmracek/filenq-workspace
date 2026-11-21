// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Remote;

/// <summary>What happened to a file that is edited in a program of this computer (<see cref="RemoteEditChangedEventArgs"/>).</summary>
public enum RemoteEditChange
{
	/// <summary>A file was downloaded and its working copy is ready to be opened.</summary>
	Opened,

	/// <summary>Changes of the working copy are on the server.</summary>
	Saved,

	/// <summary>A save failed. Said once for a run of failures; the changes are kept and the save is tried again, later and later, until it works or the person decides.</summary>
	SaveFailed,

	/// <summary>The server has another version than the one that was downloaded and the working copy has changes of its own. Nothing is saved until the person decides.</summary>
	Conflict,

	/// <summary>A conflict was decided.</summary>
	Resolved,

	/// <summary>The edit ended and its working copy was removed.</summary>
	Closed,
}

public sealed class RemoteEditChangedEventArgs(RemoteEdit edit, RemoteEditChange change, Exception? error = null) : EventArgs
{
	public RemoteEdit Edit { get; } = edit;

	public RemoteEditChange Change { get; } = change;

	/// <summary>What stopped a save (<see cref="RemoteEditChange.SaveFailed"/>); <see langword="null"/> for the others.</summary>
	public Exception? Error { get; } = error;
}

public sealed class RemoteEditHostOptions
{
	/// <summary>A folder of this application's own, private to the user, for the working copies. It is not swept: a working copy with changes that are not on the server must stay.</summary>
	public required string WorkFolder { get; init; }

	/// <summary>The largest file that is opened, in bytes.</summary>
	public long MaxFileSize { get; init; } = 64L * 1024 * 1024;

	/// <summary>Write the changes straight into the file on the server instead of replacing it with a new one (see <see cref="FilenQ.Sftp.RemoteEditOptions.WriteInPlace"/>).</summary>
	public bool WriteInPlace { get; init; }

	/// <summary>How often the working copies are looked at.</summary>
	public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(1);

	/// <summary>
	/// How long a working copy that was changed has to stay as it is before its changes are sent: a person types, and a program writes a file in several steps.
	/// </summary>
	public TimeSpan SaveDelay { get; init; } = TimeSpan.FromSeconds(2);

	/// <summary>How long to wait after the first failed save before the next try; it doubles with every failure, up to <see cref="MaxRetryDelay"/>.</summary>
	public TimeSpan FirstRetryDelay { get; init; } = TimeSpan.FromSeconds(5);

	public TimeSpan MaxRetryDelay { get; init; } = TimeSpan.FromMinutes(2);

	internal void Validate()
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(WorkFolder);
		ArgumentOutOfRangeException.ThrowIfLessThan(MaxFileSize, 1);
		ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(PollInterval, TimeSpan.Zero);
		ArgumentOutOfRangeException.ThrowIfLessThan(SaveDelay, TimeSpan.Zero);
		ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(FirstRetryDelay, TimeSpan.Zero);
		ArgumentOutOfRangeException.ThrowIfLessThan(MaxRetryDelay, FirstRetryDelay);
	}
}
