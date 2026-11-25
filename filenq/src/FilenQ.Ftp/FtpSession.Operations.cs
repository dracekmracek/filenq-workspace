// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using FluentFTP;

namespace FilenQ.Ftp;

public sealed partial class FtpSession
{
	/// <summary>How deep a folder tree may nest for a recursive delete. The delete does not recurse in code, so this is not about the stack: a tree nested deeper than any real one is a server that makes up folders.</summary>
	internal const int MaxDeleteDepth = 128;

	/// <summary>Creates a folder. With <paramref name="createParents"/> the missing folders above it are created too, and a folder that already exists is not an error (<c>mkdir -p</c>).</summary>
	/// <exception cref="FtpOperationException"><see cref="FtpFailureReason.AlreadyExists"/> when something is there already (without <paramref name="createParents"/>, or a file where a folder is needed); <see cref="FtpFailureReason.NotFound"/> when the folder above is missing.</exception>
	public async Task CreateDirectoryAsync(string path, bool createParents = false, CancellationToken cancellationToken = default)
	{
		FtpPath.ThrowIfInvalid(path, nameof(path));

		string normalized = FtpPath.Normalize(path);

		await RunAsync(
			normalized,
			async (client, token) =>
			{
				if (!createParents)
				{
					await MakeDirectoryAsync(client, normalized, token).ConfigureAwait(false);
					return;
				}

				foreach (string prefix in Prefixes(normalized))
				{
					if (await TryStatAsync(client, prefix, token).ConfigureAwait(false) is { } existing)
					{
						// A link is taken for a folder: where it leads is not known, and creating inside it says so if it is not one.
						if (existing.Kind is not (FtpEntryKind.Directory or FtpEntryKind.SymbolicLink))
							throw new FtpOperationException(FtpFailureReason.AlreadyExists, "A file exists where a folder is needed.", prefix);

						continue;
					}

					await MakeDirectoryAsync(client, prefix, token).ConfigureAwait(false);
				}
			},
			cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Removes the file, link or folder at <paramref name="path"/>. A symbolic link is removed itself, never what it points to, and a folder is removed together with its content only when
	/// <paramref name="recursive"/> is set (links inside it are removed, never followed).
	/// </summary>
	/// <remarks>
	/// A recursive delete is not atomic and not safe against somebody who replaces a folder with a link while it is being deleted. It stops at the first failure and leaves what is not yet deleted.
	/// It needs the listing in the style of <c>ls -l</c>, the only one that tells a link from a folder; a server that has none cannot delete folders recursively.
	/// Canceling stops it with the entry that is being removed (the caller is let go at once) and the session goes on; what is not yet deleted stays.
	/// </remarks>
	/// <exception cref="FtpOperationException">
	/// <see cref="FtpFailureReason.NotFound"/>, <see cref="FtpFailureReason.PermissionDenied"/>, or <see cref="FtpFailureReason.Failure"/> (a folder that is not empty and <paramref name="recursive"/> is off, among
	/// other causes), <see cref="FtpFailureReason.FolderTooLarge"/> for a tree that is too big or too deep.
	/// </exception>
	public async Task DeleteAsync(string path, bool recursive = false, CancellationToken cancellationToken = default)
	{
		FtpPath.ThrowIfInvalid(path, nameof(path));
		FtpPath.ThrowIfNamesNoEntry(path, nameof(path));

		string normalized = FtpPath.Normalize(path);

		await RunAsync(
			normalized,
			async (client, scope, token) =>
			{
				await DeleteEntryAsync(client, scope, normalized, recursive, token).ConfigureAwait(false);
				return true;
			},
			watch: null,
			stopWithCaller: false,
			cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Renames or moves the file, link or folder at <paramref name="oldPath"/>. Without <paramref name="overwrite"/> an existing target is never touched, as far as looking before acting can promise: the
	/// protocol has no exclusive rename, so something that appears at the target between the look and the rename is replaced by the servers that replace.
	/// </summary>
	/// <remarks>
	/// Replacing (<paramref name="overwrite"/>) is what the server does with a rename onto an existing file. Most servers replace it; a server that refuses ends the call with
	/// <see cref="FtpFailureReason.Unsupported"/>. The library never deletes the target first: a failure between the delete and the rename would lose both. A folder at the target is never replaced.
	/// </remarks>
	/// <exception cref="FtpOperationException"><see cref="FtpFailureReason.AlreadyExists"/> when the target exists and cannot or may not be replaced; <see cref="FtpFailureReason.NotFound"/> for a missing source.</exception>
	public async Task RenameAsync(string oldPath, string newPath, bool overwrite = false, CancellationToken cancellationToken = default)
	{
		FtpPath.ThrowIfInvalid(oldPath, nameof(oldPath));
		FtpPath.ThrowIfInvalid(newPath, nameof(newPath));
		FtpPath.ThrowIfNamesNoEntry(oldPath, nameof(oldPath));
		FtpPath.ThrowIfNamesNoEntry(newPath, nameof(newPath));

		string source = FtpPath.Normalize(oldPath);
		string target = FtpPath.Normalize(newPath);

		if (!FtpPath.IsValidName(FtpPath.GetName(target)))
			throw new ArgumentException("The new path must name a file or folder.", nameof(newPath));

		await RunAsync(source, (client, token) => RenameEntryAsync(client, source, target, overwrite, token), cancellationToken).ConfigureAwait(false);
	}

	/// <summary>Sets the permission bits (the twelve of <c>chmod</c>, setuid, setgid and sticky among them) with <c>SITE CHMOD</c>, which servers of the unix family understand and no standard defines.</summary>
	/// <exception cref="FtpOperationException"><see cref="FtpFailureReason.Unsupported"/> when the server does not know the command.</exception>
	public async Task SetPermissionsAsync(string path, int mode, CancellationToken cancellationToken = default)
	{
		FtpPath.ThrowIfInvalid(path, nameof(path));

		if (mode is < 0 or > 0xFFF)
			throw new ArgumentOutOfRangeException(nameof(mode), "A mode has at most the twelve permission bits.");

		string normalized = FtpPath.Normalize(path);
		string octal = Convert.ToString(mode, 8).PadLeft(3, '0');

		await RunAsync(normalized, (client, token) => ExecuteCheckedAsync(client, $"SITE CHMOD {octal} {normalized}", normalized, token), cancellationToken).ConfigureAwait(false);
	}

	/// <summary>Sets the modification time of a file (to the second) with <c>MFMT</c>, in UTC. A server without the command is not asked: see <see cref="FtpServerFeatures.SetModifiedTime"/>.</summary>
	/// <exception cref="FtpOperationException"><see cref="FtpFailureReason.Unsupported"/> when the server does not offer <c>MFMT</c>.</exception>
	public async Task SetModifiedTimeAsync(string path, DateTimeOffset modified, CancellationToken cancellationToken = default)
	{
		FtpPath.ThrowIfInvalid(path, nameof(path));

		DateTime utc = modified.UtcDateTime;

		if (utc.Year is < 1970 or > 9999)
			throw new ArgumentOutOfRangeException(nameof(modified), "The protocol carries times from 1970 to the year 9999.");

		string normalized = FtpPath.Normalize(path);
		string stamp = utc.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);

		await RunAsync(
			normalized,
			(client, token) => Features.HasFlag(FtpServerFeatures.SetModifiedTime)
				? ExecuteCheckedAsync(client, $"MFMT {stamp} {normalized}", normalized, token)
				: throw new FtpOperationException(FtpFailureReason.Unsupported, $"FTP server {_endpoint} cannot set the modification time of a file.", normalized),
			cancellationToken).ConfigureAwait(false);
	}

	private async Task MakeDirectoryAsync(AsyncFtpClient client, string path, CancellationToken token)
	{
		FtpReply reply = await client.Execute("MKD " + path, token).ConfigureAwait(false);

		if (reply.Success)
			return;

		FtpFailureReason reason = FtpErrors.ReasonOf(FtpErrors.ParseCode(reply.Code));

		// A refusal is sent for a name that is taken, for a folder above that is not there and for a folder that may not be written alike: the path is looked at.
		if (reason is FtpFailureReason.PermissionDenied or FtpFailureReason.Failure)
		{
			if (await TryStatAsync(client, path, token).ConfigureAwait(false) is not null)
			{
				reason = FtpFailureReason.AlreadyExists;
			}
			else if (FtpPath.GetParent(path) is { } parent)
			{
				reason = await TryStatAsync(client, parent, token).ConfigureAwait(false) switch
				{
					null => FtpFailureReason.NotFound,
					{ Kind: FtpEntryKind.File } => FtpFailureReason.NotADirectory,
					_ => reason,
				};
			}
		}

		throw FtpErrors.FromReply(reply, _endpoint, path, reason);
	}

	private async Task DeleteEntryAsync(AsyncFtpClient client, CallScope scope, string path, bool recursive, CancellationToken token)
	{
		FtpEntry entry = await TryStatAsync(client, path, token).ConfigureAwait(false)
			?? throw new FtpOperationException(FtpFailureReason.NotFound, "The path does not exist on the server.", path);

		if (entry.Kind is not FtpEntryKind.Directory)
		{
			await RemoveFileAsync(client, path, token).ConfigureAwait(false);
			return;
		}

		// Some servers describe a link to a folder as the folder it leads to. Only the listing of the folder above says what the entry itself is, and a link is removed, never entered.
		FtpEntry? itself = await FindInFolderAsync(client, FtpPath.GetParent(path) ?? FtpPath.Root, FtpPath.GetName(path), token).ConfigureAwait(false);

		if (itself is { Kind: FtpEntryKind.SymbolicLink })
		{
			await RemoveFileAsync(client, path, token).ConfigureAwait(false);
			return;
		}

		if (!recursive)
		{
			await RemoveFolderAsync(client, path, token).ConfigureAwait(false);
			return;
		}

		if (itself is null)
			throw new FtpOperationException(FtpFailureReason.Unsupported, $"FTP server {_endpoint} does not list the folder, so it cannot be told from a link and is not deleted recursively.", path);

		await DeleteTreeAsync(client, scope, path, token).ConfigureAwait(false);
	}

	/// <summary>Finds an entry of a folder by its name in a listing that tells links from folders; <see langword="null"/> when the listing does not have it.</summary>
	private async Task<FtpEntry?> FindInFolderAsync(AsyncFtpClient client, string directory, string name, CancellationToken token)
	{
		FolderListing listing = await ReadFolderAsync(client, directory, forceList: true, includeHidden: true, token).ConfigureAwait(false);

		foreach (FtpEntry entry in listing.Entries)
		{
			if (string.Equals(entry.Name, name, StringComparison.Ordinal))
				return entry;
		}

		return null;
	}

	/// <summary>
	/// Deletes a folder and everything in it, one level at a time and without recursion in the code. What a listing shows as a link, a file or anything else is removed with <c>DELE</c>, which never
	/// follows a link; only what it shows as a folder is entered. The caller's cancellation is looked at between the entries: the entry being removed is removed, and nothing after it (the library is not
	/// told, since a command that is left unfinished leaves its reply to be read by the next).
	/// </summary>
	private async Task DeleteTreeAsync(AsyncFtpClient client, CallScope scope, string root, CancellationToken token)
	{
		Stack<(string Path, bool Emptied, int Depth)> work = new();
		work.Push((root, false, 0));

		while (work.Count > 0)
		{
			scope.Caller.ThrowIfCancellationRequested();

			(string path, bool emptied, int depth) = work.Pop();

			if (emptied)
			{
				await RemoveFolderAsync(client, path, token).ConfigureAwait(false);
				continue;
			}

			if (depth > MaxDeleteDepth)
				throw new FtpOperationException(FtpFailureReason.FolderTooLarge, $"The folders are nested deeper than {MaxDeleteDepth} levels.", path);

			// Come back to remove the folder itself once its content is gone.
			work.Push((path, true, depth));

			FolderListing listing = await ReadFolderAsync(client, path, forceList: true, includeHidden: true, token).ConfigureAwait(false);

			if (listing.Truncated)
				throw new FtpOperationException(FtpFailureReason.FolderTooLarge, $"The folder holds more than {_options.MaxEntriesPerFolder} entries and is not deleted.", path);

			foreach (FtpEntry child in listing.Entries)
			{
				if (child.Kind is FtpEntryKind.Directory)
				{
					work.Push((child.FullPath, false, depth + 1));
					continue;
				}

				scope.Caller.ThrowIfCancellationRequested();

				await RemoveFileAsync(client, child.FullPath, token).ConfigureAwait(false);
			}
		}
	}

	private async Task RemoveFileAsync(AsyncFtpClient client, string path, CancellationToken token)
	{
		FtpReply reply = await client.Execute("DELE " + path, token).ConfigureAwait(false);

		if (!reply.Success)
			throw await RemovalFailureAsync(client, reply, path, token).ConfigureAwait(false);
	}

	private async Task RemoveFolderAsync(AsyncFtpClient client, string path, CancellationToken token)
	{
		FtpReply reply = await client.Execute("RMD " + path, token).ConfigureAwait(false);

		if (!reply.Success)
			throw await RemovalFailureAsync(client, reply, path, token).ConfigureAwait(false);
	}

	private async Task<FtpOperationException> RemovalFailureAsync(AsyncFtpClient client, FtpReply reply, string path, CancellationToken token)
	{
		FtpFailureReason reason = FtpErrors.ReasonOf(FtpErrors.ParseCode(reply.Code));

		if (reason is FtpFailureReason.PermissionDenied or FtpFailureReason.Failure && await TryStatAsync(client, path, token).ConfigureAwait(false) is null)
			reason = FtpFailureReason.NotFound;

		return FtpErrors.FromReply(reply, _endpoint, path, reason);
	}

	private async Task RenameEntryAsync(AsyncFtpClient client, string source, string target, bool overwrite, CancellationToken token)
	{
		FtpEntry? existing = await TryStatAsync(client, target, token).ConfigureAwait(false);

		if (existing is not null && (!overwrite || existing.Kind is FtpEntryKind.Directory))
			throw new FtpOperationException(FtpFailureReason.AlreadyExists, "The target already exists.", target);

		FtpReply from = await client.Execute("RNFR " + source, token).ConfigureAwait(false);

		if (!from.Success)
		{
			FtpFailureReason reason = FtpErrors.ReasonOf(FtpErrors.ParseCode(from.Code));

			if (reason is FtpFailureReason.PermissionDenied or FtpFailureReason.Failure && await TryStatAsync(client, source, token).ConfigureAwait(false) is null)
				reason = FtpFailureReason.NotFound;

			throw FtpErrors.FromReply(from, _endpoint, source, reason);
		}

		FtpReply to = await client.Execute("RNTO " + target, token).ConfigureAwait(false);

		if (to.Success)
		{
			if (existing is not null)
				FtpLog.ReplacedByRename(_logger, _endpoint);

			return;
		}

		FtpFailureReason failure = FtpErrors.ReasonOf(FtpErrors.ParseCode(to.Code));

		if (failure is FtpFailureReason.PermissionDenied or FtpFailureReason.Failure)
		{
			if (existing is not null)
				failure = FtpFailureReason.Unsupported;
			else if (await TryStatAsync(client, target, token).ConfigureAwait(false) is not null)
				failure = FtpFailureReason.AlreadyExists;
			else if (FtpPath.GetParent(target) is { } parent && await TryStatAsync(client, parent, token).ConfigureAwait(false) is null)
				failure = FtpFailureReason.NotFound;
		}

		throw FtpErrors.FromReply(to, _endpoint, target, failure);
	}

	/// <summary>Sends one command that has to be answered with a success, and turns a refusal into the failure that fits the path.</summary>
	private async Task ExecuteCheckedAsync(AsyncFtpClient client, string command, string path, CancellationToken token)
	{
		FtpReply reply = await client.Execute(command, token).ConfigureAwait(false);

		if (!reply.Success)
			throw await RemovalFailureAsync(client, reply, path, token).ConfigureAwait(false);
	}

	/// <summary>The paths from the first segment to the whole path: <c>/a/b/c</c> gives <c>/a</c>, <c>/a/b</c>, <c>/a/b/c</c>.</summary>
	private static IEnumerable<string> Prefixes(string normalizedPath)
	{
		bool absolute = FtpPath.IsAbsolute(normalizedPath);
		string current = string.Empty;

		foreach (string segment in normalizedPath.Split('/', StringSplitOptions.RemoveEmptyEntries))
		{
			current = current.Length is 0 && !absolute ? segment : current + "/" + segment;

			yield return current;
		}
	}
}
