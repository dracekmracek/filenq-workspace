// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.RemoteFiles.Sync;

/// <summary>
/// Directory synchronization over any <see cref="IRemoteFileSession"/>, in two steps that the person sees apart: <see cref="PlanSyncAsync"/> compares a folder of this computer with a folder of the
/// server and says what would be done (a dry run: nothing on either side is changed), and <see cref="ExecuteSyncAsync"/> does it. What a comparison looks at is the size and the modification time of a
/// file, never its content. The plan never touches what it did not understand, and a deletion is only for the entries that the destination alone has, only when asked for, and only if the
/// entry is still what was compared when its turn comes (<see cref="SyncAction"/>).
/// </summary>
public static class RemoteFolderSync
{
	/// <summary>
	/// Compares a folder of this computer with a folder of the server. Links and special files, names that differ only in case, names that the other side cannot have, folders that cannot be
	/// read, entries that a mask leaves out, a file where a folder is and a newer file that is not to be replaced are left alone; the ones that need a person's look are listed in
	/// <see cref="SyncPlan.Problems"/>. Folders that are on both sides are compared down the tree on the same terms.
	/// </summary>
	/// <param name="session">The session that lists the folder of the server. It does one thing at a time: use one that nothing else is using.</param>
	/// <param name="localFolder">The folder on this computer. It has to exist, except when files come from the server (<see cref="SyncDirection.RemoteToLocal"/>, <see cref="SyncDirection.Both"/>), where it is made.</param>
	/// <param name="remoteFolder">The folder on the server, likewise.</param>
	/// <param name="options">What to compare and what may be done.</param>
	/// <param name="progress">Told how far the comparison has come, at most once per interval and once at the end.</param>
	/// <exception cref="DirectoryNotFoundException">The folder that the files come from does not exist on this computer, or neither folder exists.</exception>
	/// <exception cref="IOException">The local path is a file.</exception>
	/// <exception cref="RemoteFileException">
	/// <see cref="RemoteFailureReason.NotFound"/> or <see cref="RemoteFailureReason.NotADirectory"/> for the folder of the server, <see cref="RemoteFailureReason.FolderTooLarge"/> for trees with more
	/// folders or more things to do than the options allow, <see cref="RemoteFailureReason.Unsupported"/> for a two-way synchronization with a server that cannot keep a modification time, or the
	/// connection failed.
	/// </exception>
	public static Task<SyncPlan> PlanSyncAsync(
		this IRemoteFileSession session,
		string localFolder,
		string remoteFolder,
		SyncOptions options,
		IProgress<SyncScanProgress>? progress = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(session);
		ArgumentException.ThrowIfNullOrWhiteSpace(localFolder);
		ArgumentException.ThrowIfNullOrEmpty(remoteFolder);
		ArgumentNullException.ThrowIfNull(options);
		options.Validate();

		return SyncPlanner.PlanAsync(session, localFolder, remoteFolder, options, progress, cancellationToken);
	}

	/// <summary>
	/// Does what a plan says, in its order. The failure of one action (a file that was changed since the comparison, a name the server refuses, a file that is open) is recorded in the result and the
	/// rest goes on, unless <paramref name="stopOnError"/> is set; a lost connection, a timeout, a server that is closing or has no room or a disk that is full ends the run with an exception, as
	/// a cancel does (what was done before stays done). A plan is carried out once: a second run would find the files that the first one changed and fail those actions, so make a new plan.
	/// </summary>
	/// <param name="session">The session that does the work; it does one thing at a time.</param>
	/// <param name="plan">A plan from <see cref="PlanSyncAsync"/>, for the same folders.</param>
	/// <param name="progress">Told how far the run has come, at most once per interval and once at the end.</param>
	/// <param name="stopOnError">End the run at the first action that fails and throw its exception.</param>
	public static Task<SyncResult> ExecuteSyncAsync(
		this IRemoteFileSession session,
		SyncPlan plan,
		IProgress<SyncProgress>? progress = null,
		bool stopOnError = false,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(session);
		ArgumentNullException.ThrowIfNull(plan);
		cancellationToken.ThrowIfCancellationRequested();

		return SyncExecutor.RunAsync(session, plan, stopOnError, progress, cancellationToken);
	}
}
