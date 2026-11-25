// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Renci.SshNet.Sftp;

namespace FilenQ.Sftp;

public sealed partial class SftpSession
{
	private const int MaxRecordedEntries = 1000;

	/// <summary>
	/// Changes the permissions of the file, folder or link at <paramref name="path"/> and, with <see cref="PermissionChangeOptions.Recursive"/>, of what is inside a folder
	/// (<c>chmod</c>, <c>chmod -R</c>). Symbolic links inside a folder are never followed and special files are never touched, so a tree cannot lead the change out of
	/// itself or round in a circle. A link that is the item itself is followed, because the file manager shows it as what it points to: it changes what it points to, and when
	/// that is a folder and the change is recursive, the folder is entered (<c>chmod -R -H</c>).
	/// </summary>
	/// <remarks>
	/// <para>
	/// A failure of one item (a file that belongs to somebody else, a folder that cannot be read) is recorded in the result and the rest goes on, as <c>chmod -R</c> does; a lost
	/// connection ends the call with an exception whichever item it is. Cancellation throws; what was changed before stays changed, there is no way back.
	/// </para>
	/// <para>
	/// A folder is changed after what is inside it, so that a change that takes the access away from a folder does not stop the walk through it; a folder that cannot be read
	/// is changed first, once, because the change may be what lets it be read (<c>u+rx</c> on a folder that has no permissions at all). Every item counts once in the result.
	/// </para>
	/// <para>
	/// The protocol has no way to open a folder or to change an entry without following a link, so this is not safe against somebody who replaces an entry of the tree with
	/// a link while the walk is under way (the same as <see cref="DeleteAsync"/>). Do not run it on a tree that others can write to and that you do not trust.
	/// </para>
	/// </remarks>
	/// <param name="path">The item. The root of the server is not accepted, and neither is a link that leads to it when the change is recursive.</param>
	/// <param name="change">What to do to the permission bits.</param>
	/// <param name="options">Whether to enter folders and which items inside them to change; the default is the item alone.</param>
	/// <param name="progress">Told how far the work has come, at most once per progress interval, and once more at the end.</param>
	/// <exception cref="SftpOperationException"><see cref="SftpFailureReason.NotFound"/> when the item does not exist, or the connection failed.</exception>
	public async Task<PermissionChangeResult> ChangePermissionsAsync(
		string path,
		PermissionChange change,
		PermissionChangeOptions? options = null,
		IProgress<PermissionChangeProgress>? progress = null,
		CancellationToken cancellationToken = default)
	{
		SftpPath.ThrowIfInvalid(path, nameof(path));
		SftpPath.ThrowIfNamesNoEntry(path, nameof(path));
		ArgumentNullException.ThrowIfNull(change);

		options ??= new PermissionChangeOptions();

		if ((options.Targets & ~PermissionTargets.All) != 0)
			throw new ArgumentOutOfRangeException(nameof(options), "The targets are files and folders only.");

		string normalized = SftpPath.Normalize(path);
		PermissionTally tally = new(progress, ProgressInterval);
		ISftpFile root = await ResolveEntryAsync(normalized, cancellationToken).ConfigureAwait(false);

		if (root.IsSymbolicLink)
			await ChangeThroughLinkAsync(normalized, change, options, tally, cancellationToken).ConfigureAwait(false);
		else
			await ChangeTreeAsync(root, normalized, change, options, tally, cancellationToken).ConfigureAwait(false);

		PermissionChangeResult result = tally.Finish();
		SftpLog.PermissionsChanged(_logger, _endpoint, result.Changed, result.Unchanged, result.LinksSkipped + result.OthersSkipped, result.FailuresTotal);

		return result;
	}

	/// <summary>
	/// The item is a link, and the file manager shows it as what it points to. A folder is entered when the change is recursive (the links inside it are still not followed);
	/// anything else is changed through the link, which is what the protocol does. A link that points nowhere is one failure.
	/// </summary>
	private async Task ChangeThroughLinkAsync(string linkPath, PermissionChange change, PermissionChangeOptions options, PermissionTally tally, CancellationToken cancellationToken)
	{
		ResolvedEntry target;

		try
		{
			target = await StatResolvedAsync(linkPath, cancellationToken).ConfigureAwait(false);
		}
		catch (Exception ex) when (IsFailureOfOneEntry(ex))
		{
			tally.Failed(linkPath, ex);
			return;
		}

		if (options.Recursive && target.Entry.IsDirectory)
		{
			string folderPath = SftpPath.Normalize(target.ResolvedPath);

			if (folderPath == SftpPath.Root)
				throw new ArgumentException("A link that leads to the root of the server is not changed recursively.", nameof(linkPath));

			ISftpFile folder;

			try
			{
				// The real folder by its real path: the walk never meets the link again.
				folder = await ResolveEntryAsync(folderPath, cancellationToken).ConfigureAwait(false);
			}
			catch (Exception ex) when (IsFailureOfOneEntry(ex))
			{
				tally.Failed(linkPath, ex);
				return;
			}

			await ChangeTreeAsync(folder, folderPath, change, options, tally, cancellationToken).ConfigureAwait(false);
			return;
		}

		int mode = change.ApplyTo(target.Entry.Mode, target.Entry.Kind);

		if (mode == target.Entry.Mode)
		{
			tally.Unchanged();
			return;
		}

		try
		{
			await SetPermissionsAsync(linkPath, mode, cancellationToken).ConfigureAwait(false);
			tally.Changed();
		}
		catch (Exception ex) when (IsFailureOfOneEntry(ex))
		{
			tally.Failed(linkPath, ex);
		}
	}

	private async Task ChangeTreeAsync(
		ISftpFile root,
		string rootPath,
		PermissionChange change,
		PermissionChangeOptions options,
		PermissionTally tally,
		CancellationToken cancellationToken)
	{
		SftpEntryKind rootKind = KindOf(root);

		if (rootKind is not SftpEntryKind.Directory || !options.Recursive)
		{
			await ApplyAsync(tally, root, rootPath, rootKind, change, cancellationToken).ConfigureAwait(false);
			return;
		}

		// One level at a time and without recursion in the code, so that no depth of nesting can overflow the stack (like DeleteTreeAsync).
		Stack<(FolderToChange Folder, bool ContentDone)> work = new();
		work.Push((new FolderToChange(rootPath, root, isRoot: true), false));

		while (work.Count > 0)
		{
			cancellationToken.ThrowIfCancellationRequested();

			(FolderToChange folder, bool contentDone) = work.Pop();

			if (contentDone)
			{
				// The folder itself, after what is inside it. The named folder is always changed; a folder inside it only when folders are among the targets.
				if (!folder.Settled && ChangesFolder(folder, options))
					await ApplyAsync(tally, folder.Handle, folder.Path, SftpEntryKind.Directory, change, cancellationToken).ConfigureAwait(false);

				continue;
			}

			work.Push((folder, true));

			await VisitFolderAsync(folder, change, options, tally, work, cancellationToken).ConfigureAwait(false);
		}
	}

	/// <summary>The kinds of failure that belong to one item; anything else (a lost connection, a cancel, a closed session, a bug) ends the walk.</summary>
	private static bool IsFailureOfOneEntry(Exception exception)
		=> exception is SftpOperationException { Reason: not (SftpFailureReason.ConnectionLost or SftpFailureReason.OperationTimedOut) };

	private static bool ChangesFolder(FolderToChange folder, PermissionChangeOptions options)
		=> folder.IsRoot || options.Targets.HasFlag(PermissionTargets.Folders);

	/// <summary>Lists a folder and changes the files in it on the way; the folders in it are left on <paramref name="work"/> for later.</summary>
	private async Task VisitFolderAsync(
		FolderToChange folder,
		PermissionChange change,
		PermissionChangeOptions options,
		PermissionTally tally,
		Stack<(FolderToChange Folder, bool ContentDone)> work,
		CancellationToken cancellationToken)
	{
		bool anyEntry = false;
		bool mayChangeFolderFirst = ChangesFolder(folder, options);

		while (true)
		{
			try
			{
				await foreach (ISftpFile child in EnumerateAsync(folder.Path, cancellationToken).ConfigureAwait(false))
				{
					anyEntry = true;
					cancellationToken.ThrowIfCancellationRequested();

					await VisitEntryAsync(child, SftpPath.Combine(folder.Path, child.Name), change, options, tally, work, cancellationToken).ConfigureAwait(false);
				}

				return;
			}
			catch (SftpOperationException ex) when (mayChangeFolderFirst && !anyEntry && ex.Reason is SftpFailureReason.PermissionDenied)
			{
				mayChangeFolderFirst = false;
				folder.Settled = true;

				// The folder cannot be read, and the change may be what makes it readable: it goes first this once. When it changes nothing, the folder stays unread.
				try
				{
					if (await WriteAsync(folder.Handle, folder.Path, SftpEntryKind.Directory, change, cancellationToken).ConfigureAwait(false))
					{
						tally.Changed();
						continue;
					}
				}
				catch (Exception inner) when (IsFailureOfOneEntry(inner))
				{
					tally.Failed(folder.Path, inner);
					return;
				}

				tally.Failed(folder.Path, ex);
				return;
			}
			catch (Exception ex) when (IsFailureOfOneEntry(ex))
			{
				// What is inside a folder that cannot be read is not reached; the folder counts as one failure, and the walk goes on beside it.
				folder.Settled = true;
				tally.Failed(folder.Path, ex);
				return;
			}
		}
	}

	private async Task VisitEntryAsync(
		ISftpFile entry,
		string path,
		PermissionChange change,
		PermissionChangeOptions options,
		PermissionTally tally,
		Stack<(FolderToChange Folder, bool ContentDone)> work,
		CancellationToken cancellationToken)
	{
		// A listed entry is described as it is, not as what it points to: a link to a folder is a link here, and is neither changed nor entered.
		switch (KindOf(entry))
		{
			case SftpEntryKind.Directory:
				work.Push((new FolderToChange(path, entry, isRoot: false), false));
				break;

			case SftpEntryKind.File:
				if (options.Targets.HasFlag(PermissionTargets.Files))
					await ApplyAsync(tally, entry, path, SftpEntryKind.File, change, cancellationToken).ConfigureAwait(false);

				break;

			case SftpEntryKind.SymbolicLink:
				tally.LinkSkipped();
				break;

			default:
				tally.OtherSkipped();
				break;
		}
	}

	/// <summary>Writes the new bits of one item when they differ from its own and counts it. A failure that belongs to the item is recorded; anything else (a lost connection, a cancel) ends the call.</summary>
	private async Task ApplyAsync(PermissionTally tally, ISftpFile handle, string path, SftpEntryKind kind, PermissionChange change, CancellationToken cancellationToken)
	{
		try
		{
			if (await WriteAsync(handle, path, kind, change, cancellationToken).ConfigureAwait(false))
				tally.Changed();
			else
				tally.Unchanged();
		}
		catch (Exception ex) when (IsFailureOfOneEntry(ex))
		{
			tally.Failed(path, ex);
		}
	}

	/// <summary>Sends the new bits of one item when they differ from its own.</summary>
	/// <returns><see langword="true"/> when they were sent, <see langword="false"/> when the item had them already.</returns>
	private async Task<bool> WriteAsync(ISftpFile handle, string path, SftpEntryKind kind, PermissionChange change, CancellationToken cancellationToken)
	{
		int current = ModeOf(handle);
		int mode = change.ApplyTo(current, kind);

		if (mode == current)
			return false;

		// The handle is what the listing returned: the request names the entry itself, and one request is all it takes.
		await InvokeBlockingAsync(path, _ =>
		{
			SetMode(handle, mode);
			handle.UpdateStatus();
		}, cancellationToken).ConfigureAwait(false);

		return true;
	}

	/// <summary>A folder of the walk: where it is, the handle of the listing that found it, and whether it has been counted already (a folder that was changed to be read, or could not be).</summary>
	private sealed class FolderToChange(string path, ISftpFile handle, bool isRoot)
	{
		public string Path { get; } = path;

		public ISftpFile Handle { get; } = handle;

		public bool IsRoot { get; } = isRoot;

		public bool Settled { get; set; }
	}

	/// <summary>The numbers of a walk. One task runs it from start to end, so nothing here is locked.</summary>
	private sealed class PermissionTally(IProgress<PermissionChangeProgress>? progress, TimeSpan interval)
	{
		private readonly List<PermissionChangeFailure> _failures = [];
		private int _changed;
		private int _unchanged;
		private int _links;
		private int _others;
		private int _failed;
		private long? _lastReport;

		private int Visited
			=> _changed + _unchanged + _links + _others + _failed;

		public void Changed()
		{
			_changed++;
			Report();
		}

		public void Unchanged()
		{
			_unchanged++;
			Report();
		}

		public void LinkSkipped()
		{
			_links++;
			Report();
		}

		public void OtherSkipped()
		{
			_others++;
			Report();
		}

		public void Failed(string path, Exception error)
		{
			_failed++;

			if (_failures.Count < MaxRecordedEntries)
				_failures.Add(new PermissionChangeFailure(path, error));

			Report();
		}

		public PermissionChangeResult Finish()
		{
			Report(force: true);

			return new PermissionChangeResult(_changed, _unchanged, _links, _others, _failed, [.. _failures]);
		}

		private void Report(bool force = false)
		{
			if (progress is null)
				return;

			TimeProvider time = TimeProvider.System;
			long now = time.GetTimestamp();

			if (!force && _lastReport is long last && time.GetElapsedTime(last, now) < interval)
				return;

			_lastReport = now;
			progress.Report(new PermissionChangeProgress(Visited, _changed, _failed));
		}
	}
}
