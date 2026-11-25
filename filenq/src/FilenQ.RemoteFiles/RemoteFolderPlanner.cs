// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Runtime.CompilerServices;

namespace FilenQ.RemoteFiles;

internal abstract record FolderStep;

internal sealed record FolderCreated(string Path) : FolderStep;

/// <summary>A file to transfer. <see cref="Size"/> is what the source said at the time of the plan, or <see langword="null"/>.</summary>
internal sealed record FileToTransfer(string Source, string Destination, long? Size) : FolderStep;

internal sealed record EntrySkipped(string Path, RemoteSkipReason Reason) : FolderStep;

internal sealed record EntryFailed(string Path, Exception Error) : FolderStep;

/// <summary>
/// The steps of a folder transfer, in the order in which they can be done: a folder is created before anything inside it is planned. The folders are created while a plan is read (a plan that only
/// said what to do would let transfers start in folders that are not there); the files are left to the caller, which may transfer them one after the other or several at once. Nothing is planned
/// ahead of the reader.
/// </summary>
internal static class RemoteFolderPlanner
{
	/// <summary>Names of one remote folder are compared the way the local file system compares them; on Windows and macOS that is without regard to case.</summary>
	internal static StringComparison LocalNameComparison
		=> OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

	public static async IAsyncEnumerable<FolderStep> PlanDownloadAsync(
		IRemoteFileSession session,
		string remoteFolder,
		string localFolder,
		RemoteFolderTransferOptions options,
		[EnumeratorCancellation] CancellationToken cancellationToken)
	{
		RemoteEntry root = await session.StatAsync(remoteFolder, cancellationToken).ConfigureAwait(false);

		if (root.Kind is not RemoteEntryKind.Directory)
			throw new RemoteFileException(RemoteFailureReason.NotADirectory, "The remote path is not a folder.", remoteFolder);

		bool rootExisted = Directory.Exists(localFolder);
		_ = Directory.CreateDirectory(localFolder);

		if (!rootExisted)
			yield return new FolderCreated(localFolder);

		StringComparison comparison = LocalNameComparison;
		Stack<(string Remote, string Local, int Depth)> pending = new();
		pending.Push((remoteFolder, localFolder, 0));
		int entered = 0;

		while (pending.TryPop(out (string Remote, string Local, int Depth) current))
		{
			cancellationToken.ThrowIfCancellationRequested();
			ThrowIfTooManyFolders(++entered, options);

			List<RemoteEntry>? entries = null;
			Exception? listFailure = null;

			try
			{
				entries = [];

				await foreach (RemoteEntry entry in session.ListAsync(current.Remote, cancellationToken).ConfigureAwait(false))
					entries.Add(entry);
			}
			catch (Exception ex) when (RemoteFolderTransfer.IsFailureOfOneEntry(ex))
			{
				entries = null;
				listFailure = ex;
			}

			if (entries is null)
			{
				yield return new EntryFailed(current.Remote, listFailure!);
				continue;
			}

			entries.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
			HashSet<string> taken = new(comparison is StringComparison.Ordinal ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);

			foreach (RemoteEntry entry in entries)
			{
				cancellationToken.ThrowIfCancellationRequested();

				// A session lists only valid names. A name that is not one must not become a path, whoever it comes from.
				if (!session.IsValidName(entry.Name) || !LocalFileName.CanMap(entry.Name))
				{
					yield return new EntryFailed(entry.FullPath, new RemoteFileException(RemoteFailureReason.Failure, "The server listed a name that cannot be used.", entry.FullPath));
					continue;
				}

				switch (entry.Kind)
				{
					case RemoteEntryKind.SymbolicLink:
						yield return new EntrySkipped(entry.FullPath, RemoteSkipReason.SymbolicLink);
						break;

					case RemoteEntryKind.Directory:
						{
							if (current.Depth + 1 > options.MaxDepth)
							{
								yield return new EntryFailed(entry.FullPath, new RemoteFileException(RemoteFailureReason.FolderTooLarge, "The folder is nested deeper than the transfer allows.", entry.FullPath));
								break;
							}

							string local = Path.Combine(current.Local, UniqueLocalName(entry.Name, taken));
							(bool created, Exception? problem) = PrepareLocalFolder(local);

							if (problem is not null)
							{
								yield return new EntryFailed(entry.FullPath, problem);
								break;
							}

							if (created)
								yield return new FolderCreated(local);

							pending.Push((entry.FullPath, local, current.Depth + 1));
							break;
						}

					case RemoteEntryKind.File:
						{
							string local = Path.Combine(current.Local, UniqueLocalName(entry.Name, taken));

							// Names that were mapped cannot lead out of the folder; this is the check that says so for good.
							if (!IsBelow(localFolder, local, comparison))
							{
								yield return new EntryFailed(entry.FullPath, new IOException("The local path would lie outside of the destination folder."));
								break;
							}

							if (Directory.Exists(local))
							{
								yield return new EntryFailed(entry.FullPath, new IOException("A folder is where the file should go."));
								break;
							}

							if (File.Exists(local) && options.ExistingFiles is not RemoteExistingFilePolicy.Overwrite)
							{
								if (options.ExistingFiles is RemoteExistingFilePolicy.Skip)
									yield return new EntrySkipped(entry.FullPath, RemoteSkipReason.ExistingFile);
								else
									yield return new EntryFailed(entry.FullPath, new IOException("The file exists already."));

								break;
							}

							yield return new FileToTransfer(entry.FullPath, local, entry.Size);
							break;
						}

					default:
						yield return new EntrySkipped(entry.FullPath, RemoteSkipReason.SpecialFile);
						break;
				}
			}
		}
	}

	public static async IAsyncEnumerable<FolderStep> PlanUploadAsync(
		IRemoteFileSession session,
		string localFolder,
		string remoteFolder,
		RemoteFolderTransferOptions options,
		[EnumeratorCancellation] CancellationToken cancellationToken)
	{
		if (!Directory.Exists(localFolder))
			throw new DirectoryNotFoundException("The local folder does not exist.");

		bool rootExisted = await session.ExistsAsync(remoteFolder, cancellationToken).ConfigureAwait(false);

		// A link to a folder is fine for the root, which the caller named; a file in the way is an error and throws.
		await session.CreateDirectoryAsync(remoteFolder, createParents: true, cancellationToken).ConfigureAwait(false);

		if (!rootExisted)
			yield return new FolderCreated(remoteFolder);

		Stack<(string Local, string Remote, int Depth)> pending = new();
		pending.Push((localFolder, remoteFolder, 0));
		int entered = 0;

		while (pending.TryPop(out (string Local, string Remote, int Depth) current))
		{
			cancellationToken.ThrowIfCancellationRequested();
			ThrowIfTooManyFolders(++entered, options);

			List<FileSystemInfo>? infos = null;
			Exception? listFailure = null;

			try
			{
				infos = [.. new DirectoryInfo(current.Local).EnumerateFileSystemInfos()];
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				listFailure = ex;
			}

			if (infos is null)
			{
				yield return new EntryFailed(current.Local, listFailure!);
				continue;
			}

			infos.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));

			foreach (FileSystemInfo info in infos)
			{
				cancellationToken.ThrowIfCancellationRequested();
				string path = info.FullName;

				if (IsLocalLink(info))
				{
					yield return new EntrySkipped(path, RemoteSkipReason.SymbolicLink);
					continue;
				}

				if (!session.IsValidName(info.Name))
				{
					yield return new EntryFailed(path, new RemoteFileException(RemoteFailureReason.Unsupported, "The file name cannot be used on the server (it is longer than the server takes, or not a name).", null));
					continue;
				}

				string remote = RemoteFolderTransfer.Combine(current.Remote, info.Name);

				if (info is not DirectoryInfo)
				{
					yield return new FileToTransfer(path, remote, (info as FileInfo)?.Length);
					continue;
				}

				if (current.Depth + 1 > options.MaxDepth)
				{
					yield return new EntryFailed(path, new RemoteFileException(RemoteFailureReason.FolderTooLarge, "The folder is nested deeper than the transfer allows.", null));
					continue;
				}

				bool created = false;
				Exception? problem = null;

				try
				{
					created = await EnsureRemoteFolderAsync(session, remote, cancellationToken).ConfigureAwait(false);
				}
				catch (Exception ex) when (RemoteFolderTransfer.IsFailureOfOneEntry(ex))
				{
					problem = ex;
				}

				if (problem is not null)
				{
					yield return new EntryFailed(path, problem);
					continue;
				}

				if (created)
					yield return new FolderCreated(remote);

				pending.Push((path, remote, current.Depth + 1));
			}
		}
	}

	/// <summary>Whether <paramref name="path"/> lies inside <paramref name="folder"/>: not the folder itself, not a folder next to it that starts with the same letters, not a path that goes up and out.</summary>
	internal static bool IsBelow(string folder, string path, StringComparison comparison)
	{
		string prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
		string full = Path.GetFullPath(path);

		return full.Length > prefix.Length && full.StartsWith(prefix, comparison);
	}

	private static void ThrowIfTooManyFolders(int entered, RemoteFolderTransferOptions options)
	{
		if (entered > options.MaxFolders)
			throw new RemoteFileException(RemoteFailureReason.FolderTooLarge, $"The tree holds more than {options.MaxFolders} folders. A server that does not mark links lists a link that leads back up as a folder again and again.");
	}

	/// <summary>Creates a remote folder below one that exists. <see langword="false"/> when it existed already; a file at the path is an error.</summary>
	private static async Task<bool> EnsureRemoteFolderAsync(IRemoteFileSession session, string remotePath, CancellationToken cancellationToken)
	{
		try
		{
			await session.CreateDirectoryAsync(remotePath, createParents: false, cancellationToken).ConfigureAwait(false);

			return true;
		}
		catch (RemoteFileException ex) when (ex.Reason is RemoteFailureReason.AlreadyExists)
		{
			RemoteEntry existing = await session.StatAsync(remotePath, cancellationToken).ConfigureAwait(false);

			if (existing.Kind is not RemoteEntryKind.Directory)
				throw new RemoteFileException(RemoteFailureReason.AlreadyExists, "A file exists where a folder is needed.", remotePath);

			return false;
		}
	}

	/// <summary>A local name for a remote one that no other entry of the same remote folder has taken.</summary>
	private static string UniqueLocalName(string remoteName, HashSet<string> taken)
	{
		string name = LocalFileName.MakeUnique(LocalFileName.Map(remoteName).Name, taken.Contains);
		_ = taken.Add(name);

		return name;
	}

	private static bool IsLocalLink(FileSystemInfo info)
		=> info.LinkTarget is not null;

	/// <summary>Makes sure a local folder exists, and says whether it had to be created. A link is not written through and a file is in the way.</summary>
	private static (bool Created, Exception? Problem) PrepareLocalFolder(string path)
	{
		try
		{
			if (new DirectoryInfo(path).LinkTarget is not null)
				return (false, new IOException("A folder of the destination is a link; a download does not write through links."));

			if (File.Exists(path))
				return (false, new IOException("A file is where the folder should be."));

			if (Directory.Exists(path))
				return (false, null);

			_ = Directory.CreateDirectory(path);

			return (true, null);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return (false, ex);
		}
	}
}
