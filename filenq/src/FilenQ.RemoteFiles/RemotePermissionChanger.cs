// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.RemoteFiles;

/// <summary>
/// Changes the permissions of an item and of what is inside it with nothing but what every protocol offers: a listing and a change of the bits of one item
/// (<see cref="IRemoteFileSession.ListAsync"/> and <see cref="IRemoteFileSession.SetPermissionsAsync"/>). It is the walk of a protocol that has no walk of its own (FTP); the walk of
/// SFTP is faster, because it changes an item with the handle that the listing returned, and means the same by the same words (the tests of both run on the same trees).
/// </summary>
/// <remarks>
/// <para>
/// A folder is changed after what is inside it, so that a change that takes the access away from a folder does not stop the walk through it; a folder that cannot be read is changed first,
/// once, because the change may be what lets it be read (<c>u+rx</c> on a folder that has no permissions at all). Every item counts once in the result. Symbolic links inside a folder are
/// never followed and special files are never touched, so a tree cannot lead the change out of itself or round in a circle.
/// </para>
/// <para>
/// The item that was named is changed as the server reports it. A server that follows a link when it is asked about it (<c>MLST</c> does, mostly) reports what the link points to, and that is
/// changed, and entered when the change is recursive. A link that the server reports as a link has no permissions of its own to change (the server changes what it points to), so it is changed only
/// by a change that gives every item the same bits, and is never entered; any other change counts it as one failure.
/// </para>
/// <para>
/// A server may list no permission bits (a listing without them, a server that does not say). A change that gives every item the same bits (<see cref="PermissionChange.Exact"/>) needs none and is
/// sent; a change of some of the bits needs the bits that the item has, and counts such an item as one failure.
/// </para>
/// <para>
/// There is no way to open a folder or to change an item without following a link, so this is not safe against somebody who replaces an item of the tree with a link while the walk is under way.
/// Do not run it on a tree that others can write to and that you do not trust.
/// </para>
/// </remarks>
public static class RemotePermissionChanger
{
	/// <summary>The least time between two reports of progress.</summary>
	public static TimeSpan ProgressInterval { get; } = TimeSpan.FromMilliseconds(100);

	/// <inheritdoc cref="IRemoteFileSession.ChangePermissionsAsync"/>
	/// <param name="session">The session whose server holds the item.</param>
	/// <param name="source">How to describe the item and to list its folders in a way that tells a link from what it points to, for a server whose listing in the session follows links; <see langword="null"/> when the listing of the session does not.</param>
	/// <exception cref="ArgumentException">The path is not an absolute path of an item, or the options name something that is neither files nor folders.</exception>
	public static Task<PermissionChangeResult> ChangeAsync(
		IRemoteFileSession session,
		string path,
		PermissionChange change,
		PermissionChangeOptions? options = null,
		IProgress<PermissionChangeProgress>? progress = null,
		IPermissionWalkSource? source = null,
		CancellationToken cancellationToken = default)
		=> ChangeAsync(session, path, change, options, progress, TimeProvider.System, source, cancellationToken);

	internal static async Task<PermissionChangeResult> ChangeAsync(
		IRemoteFileSession session,
		string path,
		PermissionChange change,
		PermissionChangeOptions? options,
		IProgress<PermissionChangeProgress>? progress,
		TimeProvider time,
		IPermissionWalkSource? source,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(session);
		ArgumentNullException.ThrowIfNull(change);
		RemotePaths.ThrowIfInvalid(path, nameof(path));
		RemotePaths.ThrowIfNamesNoEntry(path, nameof(path));

		options ??= new PermissionChangeOptions();

		if ((options.Targets & ~PermissionTargets.All) != 0)
			throw new ArgumentOutOfRangeException(nameof(options), "The targets are files and folders only.");

		string normalized = RemotePaths.Normalize(path);
		PermissionChangeTally tally = new(progress, ProgressInterval, time);
		source ??= new SessionSource(session);
		RemoteEntry root = await session.StatAsync(normalized, cancellationToken).ConfigureAwait(false);

		await new Walk(session, source, change, options, tally).RunAsync(root, normalized, cancellationToken).ConfigureAwait(false);

		return tally.Finish();
	}

	/// <summary>The listing of the session, for a server whose listing tells a link from what it points to.</summary>
	private sealed class SessionSource(IRemoteFileSession session) : IPermissionWalkSource
	{
		public IAsyncEnumerable<RemoteEntry> ListAsync(string path, CancellationToken cancellationToken)
			=> session.ListAsync(path, cancellationToken);

		public Task<int?> FindModeAsync(string path, CancellationToken cancellationToken)
			=> Task.FromResult<int?>(null);
	}

	/// <summary>One walk: what it changes, how far it reaches and what it has counted.</summary>
	private sealed class Walk(IRemoteFileSession session, IPermissionWalkSource source, PermissionChange change, PermissionChangeOptions options, PermissionChangeTally tally)
	{
		public async Task RunAsync(RemoteEntry root, string rootPath, CancellationToken cancellationToken)
		{
			// What the server said of the named item may have no bits (the machine-readable answer of an FTP server often has none) and the change may need them: the source is asked, once. The items that
			// a listing brings are not asked again, because what the listing did not say, another listing would not say either.
			if (root.Mode is null && !root.IsSymbolicLink && NeedsBits(root.Kind) && await source.FindModeAsync(rootPath, cancellationToken).ConfigureAwait(false) is int found)
				root = root with { Mode = found };

			// Only a folder is entered. A link that the server reports as a link is none: where it leads is something that a listing cannot say.
			if (!root.IsDirectory || !options.Recursive)
			{
				await ApplyAsync(root, rootPath, cancellationToken).ConfigureAwait(false);
				return;
			}

			// One level at a time and without recursion in the code, so that no depth of nesting can overflow the stack.
			Stack<(FolderToChange Folder, bool ContentDone)> work = new();
			work.Push((new FolderToChange(rootPath, root, isRoot: true), false));

			while (work.Count > 0)
			{
				cancellationToken.ThrowIfCancellationRequested();

				(FolderToChange folder, bool contentDone) = work.Pop();

				if (contentDone)
				{
					// The folder itself, after what is inside it. The named folder is always changed; a folder inside it only when folders are among the targets.
					if (!folder.Settled && ChangesFolder(folder))
						await ApplyAsync(folder.Entry, folder.Path, cancellationToken).ConfigureAwait(false);

					continue;
				}

				work.Push((folder, true));

				await VisitFolderAsync(folder, work, cancellationToken).ConfigureAwait(false);
			}
		}

		/// <summary>The kinds of failure that belong to one item; anything else (a lost connection, a cancel, a closed session, a bug) ends the walk.</summary>
		private bool IsFailureOfOneEntry(Exception exception)
			=> exception is RemoteFileException { Reason: var reason }
				&& reason switch
				{
					RemoteFailureReason.NotFound
						or RemoteFailureReason.PermissionDenied
						or RemoteFailureReason.AlreadyExists
						or RemoteFailureReason.NotAFile
						or RemoteFailureReason.NotADirectory
						or RemoteFailureReason.Conflict
						or RemoteFailureReason.FolderTooLarge
						or RemoteFailureReason.InsufficientStorage
						or RemoteFailureReason.Failure => true,

					// A server that refuses the first change because it takes none (an FTP server without SITE CHMOD) would refuse every other change as well: the walk ends, as the
					// person who asked for it would want, and not after the thousand failures that it would record. A server that has taken a change refuses the next one for that item.
					RemoteFailureReason.Unsupported => tally.ChangedCount > 0,
					_ => false,
				};

		private bool ChangesFolder(FolderToChange folder)
			=> folder.IsRoot || options.Targets.HasFlag(PermissionTargets.Folders);

		/// <summary>Lists a folder and changes the files in it on the way; the folders in it are left on <paramref name="work"/> for later.</summary>
		private async Task VisitFolderAsync(FolderToChange folder, Stack<(FolderToChange Folder, bool ContentDone)> work, CancellationToken cancellationToken)
		{
			bool anyEntry = false;
			bool mayChangeFolderFirst = ChangesFolder(folder);

			while (true)
			{
				try
				{
					await foreach (RemoteEntry child in source.ListAsync(folder.Path, cancellationToken).ConfigureAwait(false))
					{
						anyEntry = true;
						cancellationToken.ThrowIfCancellationRequested();

						await VisitEntryAsync(child, RemotePaths.Combine(folder.Path, child.Name), work, cancellationToken).ConfigureAwait(false);
					}

					return;
				}
				catch (RemoteFileException ex) when (mayChangeFolderFirst && !anyEntry && ex.Reason is RemoteFailureReason.PermissionDenied)
				{
					mayChangeFolderFirst = false;
					folder.Settled = true;

					// The folder cannot be read, and the change may be what makes it readable: it goes first this once. When it changes nothing, the folder stays unread.
					try
					{
						if (await WriteAsync(folder.Entry, folder.Path, cancellationToken).ConfigureAwait(false) is Written.Yes)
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

		private async Task VisitEntryAsync(RemoteEntry entry, string path, Stack<(FolderToChange Folder, bool ContentDone)> work, CancellationToken cancellationToken)
		{
			// A listed entry is described as it is, not as what it points to: a link to a folder is a link here, and is neither changed nor entered.
			switch (entry.Kind)
			{
				case RemoteEntryKind.Directory:
					work.Push((new FolderToChange(path, entry, isRoot: false), false));
					break;

				case RemoteEntryKind.File:
					if (options.Targets.HasFlag(PermissionTargets.Files))
						await ApplyAsync(entry, path, cancellationToken).ConfigureAwait(false);

					break;

				case RemoteEntryKind.SymbolicLink:
					tally.LinkSkipped();
					break;

				default:
					tally.OtherSkipped();
					break;
			}
		}

		/// <summary>Writes the new bits of one item when they differ from its own and counts it. A failure that belongs to the item is recorded; anything else (a lost connection, a cancel) ends the call.</summary>
		private async Task ApplyAsync(RemoteEntry entry, string path, CancellationToken cancellationToken)
		{
			try
			{
				switch (await WriteAsync(entry, path, cancellationToken).ConfigureAwait(false))
				{
					case Written.Yes:
						tally.Changed();
						break;

					case Written.AlreadyAsWanted:
						tally.Unchanged();
						break;

					default:
						tally.Failed(path, new RemoteFileException(
							RemoteFailureReason.Unsupported,
							"The server does not say which permissions the item has, so a change of only some of them cannot be worked out; setting all of them at once can.",
							path));
						break;
				}
			}
			catch (Exception ex) when (IsFailureOfOneEntry(ex))
			{
				tally.Failed(path, ex);
			}
		}

		/// <summary>Whether the new bits of an item of this kind depend on the bits that it has: a change that ends in the same bits whatever they were does not.</summary>
		private bool NeedsBits(RemoteEntryKind kind)
			=> change.ApplyTo(0, kind) != change.ApplyTo(UnixPermissions.AllBits, kind);

		/// <summary>Sends the new bits of one item when they differ from its own.</summary>
		private async Task<Written> WriteAsync(RemoteEntry entry, string path, CancellationToken cancellationToken)
		{
			int mode;

			// What the item has is what the listing said, and a link has none of its own (the server changes what it points to).
			if (entry.Mode is int current && !entry.IsSymbolicLink)
			{
				mode = change.ApplyTo(current, entry.Kind);

				if (mode == current)
					return Written.AlreadyAsWanted;
			}
			else
			{
				// Nothing is known of the bits that the item has: a change that ends in the same bits whatever they were can still be made, and any other cannot be worked out.
				if (NeedsBits(entry.Kind))
					return Written.CannotBeWorkedOut;

				mode = change.ApplyTo(0, entry.Kind);
			}

			await session.SetPermissionsAsync(path, mode, cancellationToken).ConfigureAwait(false);

			return Written.Yes;
		}
	}

	private enum Written
	{
		Yes,
		AlreadyAsWanted,
		CannotBeWorkedOut,
	}

	/// <summary>A folder of the walk: where it is, what its listing said of it, and whether it has been counted already (a folder that was changed to be read, or could not be).</summary>
	private sealed class FolderToChange(string path, RemoteEntry entry, bool isRoot)
	{
		public string Path { get; } = path;

		public RemoteEntry Entry { get; } = entry;

		public bool IsRoot { get; } = isRoot;

		public bool Settled { get; set; }
	}
}
