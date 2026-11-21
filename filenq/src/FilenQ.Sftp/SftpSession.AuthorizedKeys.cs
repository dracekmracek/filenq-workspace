// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers;
using FilenQ.Connections.Keys;
using Renci.SshNet;
using Renci.SshNet.Sftp;

namespace FilenQ.Sftp;

public sealed partial class SftpSession
{
	/// <summary>The longest <c>authorized_keys</c> file that is read into memory: thousands of keys. A file of more is not a list of keys that a person looks after.</summary>
	internal const int MaxAuthorizedKeysBytes = 2 * 1024 * 1024;

	private const string SshFolderName = ".ssh";
	private const string AuthorizedKeysFileName = "authorized_keys";

	/// <summary>How often an install starts again when the file changed under it, or appeared, between reading and writing it.</summary>
	private const int InstallAttempts = 4;

	// 0700 and 0600, which is what sshd wants of the folder and the file (it ignores a file that others can write).
	private const int SshFolderMode = 0b111_000_000;
	private const int AuthorizedKeysMode = 0b110_000_000;

	/// <summary>Write permission of the group (020) and of everybody (002): what sshd refuses with <c>StrictModes</c>.</summary>
	private const int GroupAndOthersWrite = 0b000_010_010;

	/// <summary>
	/// Test seam: runs, with the number of the attempt, after the server told what the <c>authorized_keys</c> file is and before the file is read, to change the file at that moment.
	/// </summary>
	internal Func<int, Task>? AfterStatOfAuthorizedKeys { get; set; }

	/// <summary>
	/// Test seam: runs, with the number of the attempt, after the <c>authorized_keys</c> file was read and before the key is written into it, to change the file at that moment.
	/// </summary>
	internal Func<int, Task>? AfterReadingAuthorizedKeys { get; set; }

	/// <summary>The file that <see cref="InstallPublicKeyAsync"/> works on: <c>.ssh/authorized_keys</c> in the home folder, so that a person can see the path before they agree.</summary>
	/// <param name="homeDirectory">The home folder of the user on the server; <see langword="null"/> for the folder that the server starts in (<see cref="InitialDirectory"/>).</param>
	public string GetAuthorizedKeysPath(string? homeDirectory = null)
		=> SftpPath.Combine(SftpPath.Combine(ResolveHome(homeDirectory), SshFolderName), AuthorizedKeysFileName);

	/// <summary>
	/// Lets <paramref name="key"/> log in: adds it as a new last line to <c>.ssh/authorized_keys</c> in the home folder, like <c>ssh-copy-id</c>. A <c>.ssh</c> folder or a file that is
	/// missing is created with the permissions that sshd wants (0700 and 0600); an existing file keeps its permissions and its name, even when it is a link. A key that is in the file
	/// already is not added a second time. What was in the file is kept byte for byte: the library adds a line and never rewrites one.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The new content goes into a temporary file that is renamed over the old one (see <see cref="UploadFileAsync"/>), so a server that reads the file at that moment sees the old
	/// or the new list, never half of one. The protocol has no way to replace a file only when it is unchanged: the version of the file (size and modification time) is checked again
	/// right before the rename, and a change found by then makes the install start again from reading the file, a few times; a change in the moment between the check and the rename
	/// is not caught.
	/// </para>
	/// <para>
	/// Only the usual place is used. A server that is set up to look for keys elsewhere (<c>AuthorizedKeysFile</c>), an account whose keys sshd reads from another file (an
	/// administrator on Windows), and a user who is confined to a folder by the server (<c>ChrootDirectory</c>) cannot be served this way: the key is in the file, and the server does not
	/// look there.
	/// </para>
	/// </remarks>
	/// <param name="key">The key to install.</param>
	/// <param name="homeDirectory">The home folder of the user on the server; <see langword="null"/> for the folder that the server starts in, which for OpenSSH is the home folder.</param>
	/// <exception cref="ArgumentException">The home folder is not an absolute path.</exception>
	/// <exception cref="SftpOperationException">
	/// The home folder is missing or not a folder (<see cref="SftpFailureReason.NotFound"/>, <see cref="SftpFailureReason.NotADirectory"/>); <c>.ssh</c> is a file
	/// (<see cref="SftpFailureReason.NotADirectory"/>); <c>authorized_keys</c> is a folder or a special file (<see cref="SftpFailureReason.NotAFile"/>) or is larger than
	/// <see cref="MaxAuthorizedKeysBytes"/> (<see cref="SftpFailureReason.Failure"/>); the user may not write there (<see cref="SftpFailureReason.PermissionDenied"/>); the file
	/// kept changing under the install (<see cref="SftpFailureReason.Conflict"/>); or the server or connection failed.
	/// </exception>
	public async Task<SftpKeyInstallResult> InstallPublicKeyAsync(SshPublicKey key, string? homeDirectory = null, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(key);

		string home = ResolveHome(homeDirectory);
		string sshFolder = SftpPath.Combine(home, SshFolderName);
		string path = SftpPath.Combine(sshFolder, AuthorizedKeysFileName);

		// The home folder must be there: a folder that is made under a path that does not exist would be made up out of nothing, and so would the answer.
		SftpEntry homeEntry = (await StatResolvedAsync(home, cancellationToken).ConfigureAwait(false)).Entry;

		if (homeEntry.Kind is not SftpEntryKind.Directory)
			throw new SftpOperationException(SftpFailureReason.NotADirectory, "The home folder is not a folder.", home);

		(int sshFolderMode, bool createdSshFolder) = await EnsureSshFolderAsync(sshFolder, cancellationToken).ConfigureAwait(false);

		for (int attempt = 1; ; attempt++)
		{
			AuthorizedKeysFile? current = await ReadAuthorizedKeysAsync(path, attempt, cancellationToken).ConfigureAwait(false);
			byte[] content = current?.Content ?? [];
			AuthorizedKeyState state = AuthorizedKeys.Find(content, key);

			// A file that is not there has no key in it, so "already" always has a file to take the permissions from.
			if (current is { } present && state is not AuthorizedKeyState.NotPresent)
			{
				SftpKeyInstallOutcome outcome = state is AuthorizedKeyState.Present ? SftpKeyInstallOutcome.AlreadyInstalled : SftpKeyInstallOutcome.AlreadyInstalledWithOptions;

				return Finish(outcome, present.Mode, createdFile: false);
			}

			if (AfterReadingAuthorizedKeys is { } afterReading)
				await afterReading(attempt).ConfigureAwait(false);

			// A file that was there is replaced only when it is still the version that was read; a file that was not is made only when nobody made it meanwhile. The
			// modification time is the time of the change, like an editor makes it.
			SftpUploadOptions options = current is { } file
				? new SftpUploadOptions { ExpectedRemoteVersion = file.Version, PreserveModifiedTime = false }
				: new SftpUploadOptions { Permissions = AuthorizedKeysMode, PreserveModifiedTime = false };

			SftpEntry stored;

			try
			{
				stored = await UploadBytesAsync(path, AuthorizedKeys.Append(content, key), options, cancellationToken).ConfigureAwait(false);
			}
			catch (SftpOperationException ex) when (attempt < InstallAttempts && ex.Reason is SftpFailureReason.Conflict or SftpFailureReason.AlreadyExists)
			{
				continue;
			}

			return Finish(SftpKeyInstallOutcome.Installed, stored.Mode, createdFile: current is null);
		}

		SftpKeyInstallResult Finish(SftpKeyInstallOutcome outcome, int fileMode, bool createdFile)
		{
			SftpLog.PublicKeyInstalled(_logger, _endpoint, outcome);

			return new SftpKeyInstallResult(outcome, path, createdSshFolder, createdFile, ((homeEntry.Mode | sshFolderMode | fileMode) & GroupAndOthersWrite) != 0);
		}
	}

	/// <summary>The home folder to work in: the one that the caller names, or the one that the server starts in.</summary>
	private string ResolveHome(string? homeDirectory)
	{
		string home = homeDirectory ?? InitialDirectory;

		SftpPath.ThrowIfInvalid(home, nameof(homeDirectory));

		if (!SftpPath.IsAbsolute(home))
			throw new ArgumentException("The home folder must be an absolute path.", nameof(homeDirectory));

		return SftpPath.Normalize(home);
	}

	/// <summary>The <c>.ssh</c> folder as it is, or made with the permissions that sshd wants. Something that is not a folder at its path is the end of the install.</summary>
	private async Task<(int Mode, bool Created)> EnsureSshFolderAsync(string folder, CancellationToken cancellationToken)
	{
		if (await TryStatResolvedAsync(folder, cancellationToken).ConfigureAwait(false) is { } existing)
		{
			if (existing.Entry.Kind is not SftpEntryKind.Directory)
				throw new SftpOperationException(SftpFailureReason.NotADirectory, "The .ssh path is not a folder.", folder);

			return (existing.Entry.Mode, false);
		}

		await CreateDirectoryAsync(folder, createParents: false, cancellationToken).ConfigureAwait(false);
		await SetPermissionsAsync(folder, SshFolderMode, cancellationToken).ConfigureAwait(false);

		return (SshFolderMode, true);
	}

	/// <summary>
	/// The <c>authorized_keys</c> file with the version that the server reported for it before it was read, so that a change after that is found when the file is replaced
	/// (what is read is never older than the version). <see langword="null"/> when there is no file.
	/// </summary>
	private async Task<AuthorizedKeysFile?> ReadAuthorizedKeysAsync(string path, int attempt, CancellationToken cancellationToken)
	{
		if (await TryStatResolvedAsync(path, cancellationToken).ConfigureAwait(false) is not { } found)
			return null;

		SftpEntry entry = found.Entry;

		// A pipe or a device could be opened for reading and never end.
		if (entry.Kind is not SftpEntryKind.File)
			throw new SftpOperationException(SftpFailureReason.NotAFile, "The authorized_keys path is not a regular file.", path);

		if (entry.Size > MaxAuthorizedKeysBytes)
			throw new SftpOperationException(SftpFailureReason.Failure, "The authorized_keys file is too large to be changed here.", path);

		if (AfterStatOfAuthorizedKeys is { } afterStat)
			await afterStat(attempt).ConfigureAwait(false);

		TransferProgress report = new(null, 0, entry.Size, ProgressInterval);
		byte[] content = [];

		await InvokeTransferAsync(path, report, async (client, token) => content = await ReadWholeFileAsync(client, path, MaxAuthorizedKeysBytes, report, token).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);

		return new AuthorizedKeysFile(content, SftpFileVersion.Of(entry), entry.Mode);
	}

	/// <summary>Reads a remote file to its end, and refuses one that is, or grows to be, longer than <paramref name="maxBytes"/>.</summary>
	private async Task<byte[]> ReadWholeFileAsync(SftpClient client, string remote, int maxBytes, TransferProgress report, CancellationToken cancellationToken)
	{
		await using SftpFileStream remoteStream = await client.OpenAsync(remote, FileMode.Open, FileAccess.Read, cancellationToken).ConfigureAwait(false);

		using MemoryStream result = new();
		byte[] buffer = ArrayPool<byte>.Shared.Rent(_options.BufferSize);

		try
		{
			while (true)
			{
				int read = await remoteStream.ReadAsync(buffer.AsMemory(0, _options.BufferSize), cancellationToken).ConfigureAwait(false);

				if (read == 0)
					break;

				if (result.Length + read > maxBytes)
					throw new SftpOperationException(SftpFailureReason.Failure, "The file is too large to be read here.", remote);

				result.Write(buffer, 0, read);
				report.Report(result.Length);
			}
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(buffer);
		}

		return result.ToArray();
	}

	private readonly record struct AuthorizedKeysFile(byte[] Content, SftpFileVersion Version, int Mode);
}
