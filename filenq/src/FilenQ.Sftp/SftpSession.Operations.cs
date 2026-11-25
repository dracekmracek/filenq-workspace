// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles;
using Renci.SshNet;
using Renci.SshNet.Sftp;

namespace FilenQ.Sftp;

public sealed partial class SftpSession
{
	/// <summary>Creates a folder. With <paramref name="createParents"/> the missing folders above it are created too, and a folder that already exists is not an error (<c>mkdir -p</c>).</summary>
	/// <exception cref="SftpOperationException"><see cref="SftpFailureReason.AlreadyExists"/> when something is there already (without <paramref name="createParents"/>, or a file where a folder is needed).</exception>
	public async Task CreateDirectoryAsync(string path, bool createParents = false, CancellationToken cancellationToken = default)
	{
		SftpPath.ThrowIfInvalid(path, nameof(path));

		string normalized = SftpPath.Normalize(path);

		if (!createParents)
		{
			await CreateOneDirectoryAsync(normalized, cancellationToken).ConfigureAwait(false);
			return;
		}

		foreach (string prefix in Prefixes(normalized))
		{
			if (await TryStatResolvedAsync(prefix, cancellationToken).ConfigureAwait(false) is { } existing)
			{
				if (existing.Entry.Kind is not SftpEntryKind.Directory)
					throw new SftpOperationException(SftpFailureReason.AlreadyExists, "A file exists where a folder is needed.", prefix);

				continue;
			}

			await CreateOneDirectoryAsync(prefix, cancellationToken).ConfigureAwait(false);
		}
	}

	/// <summary>
	/// Creates an empty file. Without <paramref name="overwrite"/> the request asks the server for exclusive creation, so something that is at the path (also a
	/// name that was taken a moment after the caller looked) is never touched. With it, an existing file is emptied in place (its permissions and owner stay) and
	/// a link is followed, like <c>: &gt; file</c>; a folder is never replaced.
	/// </summary>
	/// <exception cref="SftpOperationException"><see cref="SftpFailureReason.AlreadyExists"/> when something is there and cannot be emptied (without <paramref name="overwrite"/>, or a folder); <see cref="SftpFailureReason.NotFound"/> when the folder above is missing.</exception>
	public async Task CreateFileAsync(string path, bool overwrite = false, CancellationToken cancellationToken = default)
	{
		SftpPath.ThrowIfInvalid(path, nameof(path));
		SftpPath.ThrowIfNamesNoEntry(path, nameof(path));

		string normalized = SftpPath.Normalize(path);
		FileMode mode = overwrite ? FileMode.Create : FileMode.CreateNew;

		try
		{
			await InvokeBlockingAsync(normalized, client => client.Open(normalized, mode, FileAccess.Write).Dispose(), cancellationToken).ConfigureAwait(false);
		}
		catch (SftpOperationException ex) when (ex.Reason is SftpFailureReason.Failure)
		{
			// The protocol answers "failure" for many causes; something at the path is the usual one, and the caller deserves to be told.
			if (await TryStatResolvedAsync(normalized, CancellationToken.None).ConfigureAwait(false) is not null)
				throw new SftpOperationException(SftpFailureReason.AlreadyExists, "Something with this name exists already.", normalized, ex);

			throw;
		}
	}

	/// <summary>
	/// Removes the file, link or folder at <paramref name="path"/>. A symbolic link is removed itself, never what it points to, and a folder is
	/// removed together with its content only when <paramref name="recursive"/> is set (links inside it are removed, never followed).
	/// </summary>
	/// <remarks>
	/// A recursive delete is not safe against somebody who replaces a folder with a link while it is being deleted: the protocol has no way to open
	/// a folder without following a link. It stops at the first failure and leaves what is not yet deleted.
	/// </remarks>
	/// <exception cref="SftpOperationException">
	/// <see cref="SftpFailureReason.NotFound"/>, <see cref="SftpFailureReason.PermissionDenied"/>, or <see cref="SftpFailureReason.Failure"/>
	/// (the protocol's answer for many causes, among them a folder that is not empty and <paramref name="recursive"/> is off).
	/// </exception>
	public async Task DeleteAsync(string path, bool recursive = false, CancellationToken cancellationToken = default)
	{
		SftpPath.ThrowIfInvalid(path, nameof(path));
		SftpPath.ThrowIfNamesNoEntry(path, nameof(path));

		string normalized = SftpPath.Normalize(path);
		ISftpFile entry = await ResolveEntryAsync(normalized, cancellationToken).ConfigureAwait(false);

		if (entry.IsDirectory && recursive)
			await DeleteTreeAsync(entry, normalized, cancellationToken).ConfigureAwait(false);
		else
			await DeleteHandleAsync(entry, normalized, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Renames or moves the file, link or folder at <paramref name="oldPath"/>; a link is moved itself, not what it points to. Without
	/// <paramref name="overwrite"/> an existing target is never touched.
	/// </summary>
	/// <remarks>
	/// Replacing (<paramref name="overwrite"/>) needs the server's <c>posix-rename</c> extension and is refused for a link, which the library cannot
	/// replace atomically. A link at the target is followed: the file it points to is what gets replaced.
	/// </remarks>
	/// <exception cref="SftpOperationException"><see cref="SftpFailureReason.AlreadyExists"/> when the target exists and <paramref name="overwrite"/> is off; <see cref="SftpFailureReason.Unsupported"/> when the server cannot replace.</exception>
	public async Task RenameAsync(string oldPath, string newPath, bool overwrite = false, CancellationToken cancellationToken = default)
	{
		SftpPath.ThrowIfInvalid(oldPath, nameof(oldPath));
		SftpPath.ThrowIfInvalid(newPath, nameof(newPath));
		SftpPath.ThrowIfNamesNoEntry(oldPath, nameof(oldPath));
		SftpPath.ThrowIfNamesNoEntry(newPath, nameof(newPath));

		string source = SftpPath.Normalize(oldPath);
		string target = SftpPath.Normalize(newPath);

		if (!SftpPath.IsValidName(SftpPath.GetName(target)))
			throw new ArgumentException("The new path must name a file or folder.", nameof(newPath));

		ISftpFile entry = await ResolveEntryAsync(source, cancellationToken).ConfigureAwait(false);

		if (overwrite)
		{
			if (entry.IsSymbolicLink)
				throw new SftpOperationException(SftpFailureReason.Unsupported, "A link cannot be moved over an existing file.", source);

			// The handle's own path is the real path of a file that is not a link, so a by-path call acts on the entry itself here.
			string actual = entry.FullName;

			await InvokeBlockingAsync(source, client => client.RenameFile(actual, target, isPosix: true), cancellationToken).ConfigureAwait(false);
			return;
		}

		try
		{
			await InvokeBlockingAsync(source, _ => entry.MoveTo(target), cancellationToken).ConfigureAwait(false);
		}
		catch (SftpOperationException ex) when (ex.Reason is SftpFailureReason.Failure)
		{
			// The protocol answers "failure" for many causes; an existing target is the usual one, and the caller deserves to be told.
			if (await ExistsAsync(target, CancellationToken.None).ConfigureAwait(false))
				throw new SftpOperationException(SftpFailureReason.AlreadyExists, "The target already exists.", target, ex);

			throw;
		}
	}

	/// <summary>Sets the permission bits (see <see cref="UnixPermissions"/>), including setuid, setgid and sticky. Like <c>chmod</c> it acts on what a link points to.</summary>
	public Task SetPermissionsAsync(string path, int mode, CancellationToken cancellationToken = default)
	{
		SftpPath.ThrowIfInvalid(path, nameof(path));

		if (!UnixPermissions.IsValid(mode))
			throw new ArgumentOutOfRangeException(nameof(mode), "A mode has at most the twelve permission bits.");

		return ApplyAttributesAsync(SftpPath.Normalize(path), mode, null, cancellationToken);
	}

	/// <summary>
	/// Sets the modification time (to the second; the protocol cannot do better). Like <c>touch -d</c> it acts on what a link points to. The protocol
	/// sets the access time in the same request, so it is written back with the value it had, which is only kept to the second.
	/// </summary>
	public Task SetModifiedTimeAsync(string path, DateTimeOffset modified, CancellationToken cancellationToken = default)
	{
		SftpPath.ThrowIfInvalid(path, nameof(path));

		if (!CanBeSent(modified.UtcDateTime))
			throw new ArgumentOutOfRangeException(nameof(modified), "The protocol carries times from 1970 to 2106 only.");

		return ApplyAttributesAsync(SftpPath.Normalize(path), null, modified.UtcDateTime, cancellationToken);
	}

	private async Task CreateOneDirectoryAsync(string path, CancellationToken cancellationToken)
	{
		try
		{
			await InvokeAsync(path, client => client.CreateDirectoryAsync(path, cancellationToken), cancellationToken).ConfigureAwait(false);
		}
		catch (SftpOperationException ex) when (ex.Reason is SftpFailureReason.Failure)
		{
			if (await TryStatResolvedAsync(path, CancellationToken.None).ConfigureAwait(false) is not null)
				throw new SftpOperationException(SftpFailureReason.AlreadyExists, "Something with this name exists already.", path, ex);

			throw;
		}
	}

	/// <summary>
	/// The handle of the entry at <paramref name="normalizedPath"/> itself, not of what a symbolic link there points to.
	/// </summary>
	/// <remarks>
	/// SSH.NET resolves a path with the server's <c>realpath</c> before it removes or renames, and so, given a link, it removes or renames what the
	/// link points to (observed against OpenSSH, see <c>SshNetCharacterizationTests</c>): deleting a link would delete the file behind it. A handle that
	/// comes from a folder listing acts on the listed entry itself. Listing the folder costs time in proportion to its size, so one request
	/// first checks whether the last segment is a link at all; the listing is the way out only when it is, or when the check cannot tell.
	/// </remarks>
	private async Task<ISftpFile> ResolveEntryAsync(string normalizedPath, CancellationToken cancellationToken)
	{
		string name = SftpPath.GetName(normalizedPath);

		if (!SftpPath.IsValidName(name))
			throw new ArgumentException("The path must name a file or folder, not the root or a '.' or '..' segment.", nameof(normalizedPath));

		string parent = SftpPath.GetParent(normalizedPath) ?? (SftpPath.IsAbsolute(normalizedPath) ? SftpPath.Root : ".");

		ISftpFile? probe = await TryGetHandleAsync(normalizedPath, cancellationToken).ConfigureAwait(false);

		if (probe is not null)
		{
			ISftpFile folder = await InvokeAsync(parent, client => client.GetAsync(parent, cancellationToken), cancellationToken).ConfigureAwait(false);

			// The probe never says "link": it describes what the path leads to. But the server resolved the path to a real one, and only when that is
			// exactly <real folder>/<name> is the last segment no link (a link would lead elsewhere, or to another name).
			if (string.Equals(probe.FullName, SftpPath.Combine(folder.FullName, name), StringComparison.Ordinal))
				return probe;
		}

		await foreach (ISftpFile candidate in EnumerateAsync(parent, cancellationToken).ConfigureAwait(false))
		{
			if (string.Equals(candidate.Name, name, StringComparison.Ordinal))
				return candidate;
		}

		throw new SftpOperationException(SftpFailureReason.NotFound, "The path does not exist on the server.", normalizedPath);
	}

	/// <summary>The handle SSH.NET gives for a path (which resolves links), or <see langword="null"/> when there is nothing at the path, or a link that points nowhere.</summary>
	private async Task<ISftpFile?> TryGetHandleAsync(string normalizedPath, CancellationToken cancellationToken)
	{
		try
		{
			return await InvokeAsync(normalizedPath, client => client.GetAsync(normalizedPath, cancellationToken), cancellationToken).ConfigureAwait(false);
		}
		catch (SftpOperationException ex) when (ex.Reason is SftpFailureReason.NotFound)
		{
			return null;
		}
	}

	private Task DeleteHandleAsync(ISftpFile entry, string path, CancellationToken cancellationToken)
		=> InvokeAsync(path, _ => entry.DeleteAsync(cancellationToken), cancellationToken);

	/// <summary>Deletes a folder and everything in it, one level at a time and without recursion in the code, so that no depth of nesting can overflow the stack.</summary>
	private async Task DeleteTreeAsync(ISftpFile root, string rootPath, CancellationToken cancellationToken)
	{
		Stack<(string Path, ISftpFile Handle, bool Emptied)> work = new();
		work.Push((rootPath, root, false));

		while (work.Count > 0)
		{
			(string path, ISftpFile handle, bool emptied) = work.Pop();

			if (emptied)
			{
				await DeleteHandleAsync(handle, path, cancellationToken).ConfigureAwait(false);
				continue;
			}

			// Come back to remove the folder itself once its content is gone.
			work.Push((path, handle, true));

			// The whole listing first: removing entries while the server is still handing out the listing is not defined by the protocol.
			List<ISftpFile> children = [];

			await foreach (ISftpFile child in EnumerateAsync(path, cancellationToken).ConfigureAwait(false))
				children.Add(child);

			foreach (ISftpFile child in children)
			{
				string childPath = SftpPath.Combine(path, child.Name);

				// A listed entry is described as it is, not as what it points to: a link to a folder is not a folder here, and is removed, not entered.
				if (child.IsDirectory)
					work.Push((childPath, child, false));
				else
					await DeleteHandleAsync(child, childPath, cancellationToken).ConfigureAwait(false);
			}
		}
	}

	/// <summary>The paths from the first segment to the whole path: <c>/a/b/c</c> gives <c>/a</c>, <c>/a/b</c>, <c>/a/b/c</c>.</summary>
	private static IEnumerable<string> Prefixes(string normalizedPath)
	{
		bool absolute = SftpPath.IsAbsolute(normalizedPath);
		string current = string.Empty;

		foreach (string segment in normalizedPath.Split('/', StringSplitOptions.RemoveEmptyEntries))
		{
			current = current.Length is 0 && !absolute ? segment : current + "/" + segment;

			yield return current;
		}
	}
}
