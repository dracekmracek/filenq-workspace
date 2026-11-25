// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles;
using FilenQ.Sftp;

namespace FilenQ.Remote;

/// <summary>
/// A file of a server that is edited in a program of this computer: its working copy, and what stands between it and the file on the server. Created by
/// <see cref="RemoteEditHost.OpenAsync"/>; the host sends the changes by itself when the working copy has been quiet for a moment, and tells what happened.
/// </summary>
public sealed class RemoteEdit
{
	private readonly RemoteEditHost _host;
	private long _lastSaved;

	internal RemoteEdit(RemoteEditHost host, RemoteTarget target, string key, RemoteEditSession session)
	{
		_host = host;
		Target = target;
		Key = key;
		Session = session;
	}

	/// <summary>The login the file belongs to.</summary>
	public RemoteTarget Target { get; }

	/// <summary>The path of the file on the server.</summary>
	public string RemotePath
		=> Session.RemotePath;

	/// <summary>The working copy: the file that a program opens. Its name is the remote name made safe for this computer.</summary>
	public string LocalPath
		=> Session.LocalPath;

	public RemoteEditState State
		=> Session.State;

	/// <summary>Why the last save failed, until the next save ends in anything else; <see langword="null"/> otherwise.</summary>
	public Exception? LastError
		=> Session.LastError;

	/// <summary>True while the working copy has changes that are not on the server, or a save is under way: what is lost when the working copy is discarded.</summary>
	public bool HasUnsavedChanges
		=> State is RemoteEditState.Modified or RemoteEditState.Saving or RemoteEditState.Conflict;

	/// <summary>
	/// True when the changes are held back because the server does not let this user create a file next to the original (which is how a save replaces the file) and the edit is
	/// not set to write into the file itself. Only the person can decide about that: <see cref="AllowWriteInPlaceAsync"/>. It stays true until the changes are saved (either way) or dropped,
	/// or a save is refused by the server for another reason.
	/// </summary>
	public bool CanWriteInPlace
		=> !Session.WritesInPlace && State is RemoteEditState.Modified && Session.LastError is RemoteFileException { Reason: RemoteFailureReason.PermissionDenied };

	/// <summary>When the last save finished, or <see langword="null"/> when none has since the file was opened.</summary>
	public DateTimeOffset? LastSaved
	{
		get
		{
			long ticks = Volatile.Read(ref _lastSaved);

			return ticks == 0 ? null : new DateTimeOffset(ticks, TimeSpan.Zero);
		}
	}

	internal string Key { get; }

	internal RemoteEditSession Session { get; }

	/// <summary>One thing at a time happens to a working copy: a save, a decision, a look at the server, the end.</summary>
	internal SemaphoreSlim Gate { get; } = new(1, 1);

	/// <summary>What the working copy looked like at the last look (size and time), to tell a file that is being written from one that rests.</summary>
	internal (long Length, DateTime ModifiedUtc)? LastStamp { get; set; }

	/// <summary>The moment (timestamp of the host's clock) from which <see cref="LastStamp"/> did not change.</summary>
	internal long? StableSince { get; set; }

	/// <summary>The moment of the last failed save of a run of failures, and how many there were; the next try waits as long as the run says.</summary>
	internal long? FailedAt { get; set; }

	internal int Failures { get; set; }

	/// <summary>Sends the changes now, without waiting for the working copy to rest.</summary>
	/// <returns>The same outcomes as <see cref="RemoteEditSession.SaveAsync(CancellationToken)"/>.</returns>
	public Task<RemoteEditSaveOutcome> SaveAsync(CancellationToken cancellationToken = default)
		=> _host.SaveAsync(this, cancellationToken);

	/// <summary>
	/// Saves the changes by writing into the file on the server and keeps doing so for this edit, after the person agreed to it (<see cref="CanWriteInPlace"/>). The file keeps its
	/// owner, group, links and attributes, and a connection that fails in the middle of a save leaves it damaged: that is what the person agreed to, so the call is for after the question.
	/// When the file cannot be written either (<see cref="RemoteFailureReason.PermissionDenied"/>), the failure is thrown and the edit goes back to replacing the file.
	/// </summary>
	/// <returns>The same outcomes as <see cref="SaveAsync"/>.</returns>
	/// <exception cref="InvalidOperationException">The changes are not held back by that refusal (<see cref="CanWriteInPlace"/> is <see langword="false"/>): there is nothing to allow.</exception>
	public Task<RemoteEditSaveOutcome> AllowWriteInPlaceAsync(CancellationToken cancellationToken = default)
		=> _host.AllowWriteInPlaceAsync(this, cancellationToken);

	/// <summary>What the server has at the path now; <see langword="null"/> when the file is gone. For a person who has to decide a conflict.</summary>
	public Task<RemoteEntry?> InspectRemoteAsync(CancellationToken cancellationToken = default)
		=> _host.InspectRemoteAsync(this, cancellationToken);

	/// <summary>Decides a <see cref="RemoteEditState.Conflict"/>; see <see cref="RemoteEditSession.ResolveConflictAsync(RemoteEditResolution, CancellationToken)"/>.</summary>
	public Task<RemoteEditSaveOutcome> ResolveConflictAsync(RemoteEditResolution resolution, CancellationToken cancellationToken = default)
		=> _host.ResolveConflictAsync(this, resolution, cancellationToken);

	/// <summary>Saves the working copy as a new file at <paramref name="remoteCopyPath"/>, which must not exist, and leaves the edit as it is.</summary>
	public Task<RemoteEntry> SaveCopyAsync(string remoteCopyPath, CancellationToken cancellationToken = default)
		=> _host.SaveCopyAsync(this, remoteCopyPath, cancellationToken);

	/// <summary>
	/// Saves the working copy as a new file in the folder of the original, under a name that is free: <c>report (my changes).txt</c>, then <c>report (my changes 2).txt</c> and
	/// so on (<see cref="RemoteNaming.WithLabel"/>). Leaves the edit as it is, as <see cref="SaveCopyAsync"/> does.
	/// </summary>
	/// <param name="label">The words in the brackets.</param>
	/// <returns>The path of the copy on the server.</returns>
	/// <exception cref="ArgumentException"><paramref name="label"/> cannot be a part of a file name (<see cref="RemoteNaming.WithLabel"/>).</exception>
	public Task<string> SaveCopyBesideAsync(string label, CancellationToken cancellationToken = default)
		=> _host.SaveCopyBesideAsync(this, label, cancellationToken);

	/// <summary>Ends the edit and removes the working copy, unless it has changes that are not on the server and <paramref name="discardChanges"/> does not say they are not wanted.</summary>
	/// <returns><see langword="true"/> when the edit is closed.</returns>
	public Task<bool> CloseAsync(bool discardChanges = false, CancellationToken cancellationToken = default)
		=> _host.CloseAsync(this, discardChanges, cancellationToken);

	internal void MarkSaved(DateTimeOffset when)
		=> Volatile.Write(ref _lastSaved, when.UtcTicks);
}
