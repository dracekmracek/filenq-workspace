// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using FluentFTP;
using FluentFTP.Exceptions;

namespace FilenQ.Ftp;

public sealed partial class FtpSession
{
	/// <summary>
	/// Downloads a file. The data goes into <c>&lt;target&gt;.filenq-&lt;size&gt;-&lt;modified&gt;.part</c> next to the target (size and modification time, in milliseconds since 1970, of the remote file that it continues) and the part file takes the final name only when the
	/// transfer is complete, so the target is never half a file. An interrupted or canceled download leaves the part file, and the next call continues from it (<see cref="FtpDownloadOptions.Resume"/>).
	/// </summary>
	/// <remarks>
	/// <para>
	/// A download that is canceled or fails after data began to flow ends the session (<see cref="FtpSessionState.Faulted"/>): the conversation holds a data connection and a final reply that are not
	/// in order any more, and the protocol has no reliable way to put them right. A download that the server refuses before any data flows (a file that is not there, no permission) does not.
	/// Use a session of its own for a transfer: it blocks the other calls of its session while it runs, and a canceled transfer takes the session with it.
	/// </para>
	/// <para>
	/// A remote file that shrinks or grows during the download fails with <see cref="FtpFailureReason.Conflict"/>. The size that the listing gave is the one to reach: a server that ends the data early and says it is done
	/// is found out, and a server that sends more than that size is cut off at it, so that it cannot fill the disk (the session ends and the part file goes); what is beyond the size is never written. A server that names no size
	/// is received to the end of its data. A resumed download cannot tell a file that changed without changing its size and its modification time.
	/// </para>
	/// </remarks>
	/// <exception cref="IOException">The local target is a folder, or exists and <see cref="FtpDownloadOptions.Overwrite"/> is off, or a local file operation failed (a full disk).</exception>
	/// <exception cref="FtpOperationException">The remote file does not exist, is not a regular file (<see cref="FtpFailureReason.NotAFile"/>), or the server or connection failed.</exception>
	public async Task<FtpDownloadResult> DownloadFileAsync(
		string remotePath,
		string localPath,
		FtpDownloadOptions? options = null,
		IProgress<FtpTransferProgress>? progress = null,
		CancellationToken cancellationToken = default)
	{
		FtpPath.ThrowIfInvalid(remotePath, nameof(remotePath));
		FtpPath.ThrowIfNamesNoEntry(remotePath, nameof(remotePath));
		ArgumentException.ThrowIfNullOrWhiteSpace(localPath);
		options ??= new FtpDownloadOptions();

		string remote = FtpPath.Normalize(remotePath);
		string target = Path.GetFullPath(localPath);

		if (Directory.Exists(target))
			throw new IOException("The download target is a folder.");

		if (File.Exists(target) && !options.Overwrite)
			throw new IOException("The download target already exists.");

		// What the file is, before anything is written. Local file work stays outside the calls to the server, so that what the file system throws reaches the caller as it is.
		(FtpEntry entry, long? size) = await RunAsync(
			remote,
			async (client, token) =>
			{
				FtpEntry found = await TryStatAsync(client, remote, token).ConfigureAwait(false)
					?? throw new FtpOperationException(FtpFailureReason.NotFound, "The path does not exist on the server.", remote);

				return (found, await FileSizeAsync(client, found, remote, token).ConfigureAwait(false));
			},
			cancellationToken).ConfigureAwait(false);

		// A link has the time of the link, not of the file it leads to, and a listing in the style of ls -l has the time to the minute: neither tells reliably that a file is the one that was started.
		FtpFileVersion? version = entry.Kind is FtpEntryKind.File && size is not null ? FtpFileVersion.Of(entry) : null;
		bool canResume = options.Resume && Features.HasFlag(FtpServerFeatures.Resume) && version is { IsExact: true } && size is not null;

		string partPath = FtpPartFile.PathFor(target, version ?? new FtpFileVersion(size ?? 0, DateTimeOffset.UnixEpoch, IsExact: false));

		FtpPartFile.DeleteStale(target, partPath);

		long resumeFrom = FtpPartFile.PrepareResume(partPath, size ?? 0, canResume);

		TransferProgress report = new(progress, TransferProgress.DefaultInterval);
		report.Begin(resumeFrom, size);
		report.ReportNow(0);

		long finalLength;

		try
		{
			await using (FileStream local = new(partPath, new FileStreamOptions
			{
				Mode = FileMode.OpenOrCreate,
				Access = FileAccess.Write,
				Share = FileShare.Read,
				BufferSize = 0,
				Options = FileOptions.Asynchronous,
			}))
			{
				// Exactly the kept prefix, nothing else.
				local.SetLength(resumeFrom);
				local.Position = resumeFrom;

				if (size is null || resumeFrom < size)
				{
					DownloadSink sink = new(local, resumeFrom, report, size);

					await RunAsync(
						remote,
						(client, scope, stop) => ReceiveAsync(client, scope, sink, remote, resumeFrom, stop),
						watch: report,
						stopWithCaller: true,
						cancellationToken).ConfigureAwait(false);
				}

				await local.FlushAsync(cancellationToken).ConfigureAwait(false);
				finalLength = local.Length;
			}
		}
		catch (FtpOperationException ex) when (ex.Reason is FtpFailureReason.Conflict)
		{
			// The server sent more than the size it named: the file is not the one that was asked for, and what was written is of no use.
			FtpPartFile.TryDelete(partPath);

			throw;
		}
		catch
		{
			// What arrived stays for a continuation; an empty file is no use to anyone.
			if (new FileInfo(partPath) is { Exists: true, Length: 0 })
				FtpPartFile.TryDelete(partPath);

			throw;
		}

		if (size is { } expected && finalLength != expected)
			throw await WrongLengthAsync(remote, partPath, expected, finalLength, version, cancellationToken).ConfigureAwait(false);

		if (options.PreserveModifiedTime && entry is { Kind: FtpEntryKind.File, Modified: { } modified, IsModifiedExact: true })
			File.SetLastWriteTimeUtc(partPath, modified.UtcDateTime);

		File.Move(partPath, target, options.Overwrite);

		report.ReportFinal(finalLength);
		FtpLog.Downloaded(_logger, _endpoint, finalLength, resumeFrom);

		return new FtpDownloadResult(finalLength, resumeFrom);
	}

	/// <summary>
	/// The data of a download ended at another length than the file has. Either it is not the file that was started (it changed, or the server did not continue where it was asked to) and what was written is
	/// of no use, or the server ended the data early and what arrived is a good start for another try.
	/// </summary>
	private async Task<FtpOperationException> WrongLengthAsync(string remote, string partPath, long expected, long actual, FtpFileVersion? started, CancellationToken cancellationToken)
	{
		bool changed = actual > expected || started is null;

		if (!changed)
		{
			try
			{
				FtpEntry? now = await RunAsync(remote, (client, token) => TryStatAsync(client, remote, token), cancellationToken).ConfigureAwait(false);

				changed = now is null || FtpFileVersion.Of(now) is not { } current || !started!.Value.Matches(current);
			}
			catch (FtpOperationException)
			{
				// Nobody to ask: what arrived is kept, and the next attempt looks at the file again before it continues.
			}
		}

		if (changed)
		{
			FtpPartFile.TryDelete(partPath);

			return new FtpOperationException(FtpFailureReason.Conflict, "The remote file changed while it was downloaded, or the server did not continue where it was asked to.", remote);
		}

		return new FtpOperationException(FtpFailureReason.ConnectionLost, "The server ended the data before the end of the file. What arrived is kept for a continuation.", remote);
	}

	private async Task<bool> ReceiveAsync(AsyncFtpClient client, CallScope scope, DownloadSink sink, string remote, long resumeFrom, CancellationToken stop)
	{
		// Between the steps of the conversation, not in the middle of one: a command that was left unfinished leaves its reply to be read by the next.
		stop.ThrowIfCancellationRequested();

		try
		{
			// The caller's cancel goes to the library here: it ends the data connection, and with it this session.
			if (!await client.DownloadStream(sink, remote, resumeFrom, null, stop).ConfigureAwait(false))
				throw new FtpOperationException(FtpFailureReason.Failure, $"FTP server {_endpoint} did not deliver the file.", remote);
		}
		catch (Exception ex)
		{
			Exception failure = AfterFailedTransfer(scope, ex, sink.LocalFailure, sink.Written);

			// The sink refused what came beyond the size that the server named, and the session has ended with it.
			if (sink.Overflowed)
				throw new FtpOperationException(FtpFailureReason.Conflict, "The server sent more data than the size that it named.", remote, failure);

			throw failure;
		}

		return true;
	}

	/// <summary>The size of the file that a download or an upload is about, or <see langword="null"/> when the server does not tell. A folder is no file; neither is a link that leads to none. A special file is not told apart from a file (see <see cref="FtpEntryKind"/>).</summary>
	private static async Task<long?> FileSizeAsync(AsyncFtpClient client, FtpEntry entry, string path, CancellationToken token)
	{
		if (entry.Kind is FtpEntryKind.Directory)
			throw new FtpOperationException(FtpFailureReason.NotAFile, "The remote path is not a regular file.", path);

		if (entry is { Kind: FtpEntryKind.File, Size: { } known })
			return known;

		// A link, or a listing without a size. SIZE is answered for files only, so what it answers is a file.
		long reported = await client.GetFileSize(path, -1, token).ConfigureAwait(false);

		if (reported >= 0)
			return reported;

		if (entry.Kind is FtpEntryKind.SymbolicLink)
			throw new FtpOperationException(FtpFailureReason.NotAFile, "The remote path is a link that does not lead to a file.", path);

		return null;
	}

	/// <summary>
	/// What a failed transfer leaves of the session and what the caller is told. The conversation is in order only when the server refused the request itself before any data flowed; anything else
	/// leaves a data connection and a final reply in a state that nobody knows, and the session ends. A failure of the local file is the cause when the file has one, whatever the library made of it.
	/// </summary>
	/// <returns>The exception to throw.</returns>
	internal Exception AfterFailedTransfer(CallScope scope, Exception failure, Exception? localFailure, long transferred)
	{
		if (localFailure is null && transferred is 0 && FtpErrors.CauseOf(failure) is FtpCommandException)
			return failure;

		EndSessionAfterInterruptedTransfer(scope, failure);

		if (localFailure is null)
			return failure;

		scope.IsLocalFailure = true;

		return localFailure;
	}

	private void EndSessionAfterInterruptedTransfer(CallScope scope, Exception cause)
	{
		FtpOperationException failure = new(FtpFailureReason.ConnectionLost, $"The connection to FTP server {_endpoint} was closed because a transfer was interrupted.", null, cause);

		if (Fault(failure, scope))
			FtpLog.TransferInterrupted(_logger, _endpoint, cause.GetType());
	}

	/// <summary>
	/// Uploads a file. Unless <see cref="FtpUploadOptions.WriteDirectly"/> is set, the data goes into a temporary file in the same folder (<c>.filenq-&lt;guid&gt;.tmp</c>), which receives the final name only
	/// when the transfer is complete: a failed or canceled upload leaves the old file untouched and removes the temporary file, as long as the connection is still in order. A path that is a symbolic link is
	/// written through, because a rename would replace the link itself.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A canceled upload ends in order: the data ends where it was, the server finishes, the temporary file is removed and the session lives on. An upload that fails because the connection is lost cannot remove its
	/// temporary file: it stays on the server, with the name above, until somebody removes it.
	/// </para>
	/// <para>
	/// Replacing a file with a temporary file loses what the protocol cannot carry over: the owner and the group of the old file, and its permissions as far as the listing does not show them or
	/// <c>SITE CHMOD</c> is not understood (an upload that would replace a file whose permissions are listed fails with <see cref="FtpFailureReason.Unsupported"/> when it cannot set them again). A server that does not list the
	/// folder cannot be told whether the path is a link and fails the same way. <see cref="FtpUploadOptions.WriteDirectly"/> keeps owner and permissions and gives up the all-or-nothing.
	/// </para>
	/// </remarks>
	/// <returns>What the server now has at the path, read back after the upload.</returns>
	/// <exception cref="FtpOperationException">
	/// <see cref="FtpFailureReason.AlreadyExists"/> (the target exists and may not be replaced, or is a folder), <see cref="FtpFailureReason.Conflict"/> (<see cref="FtpUploadOptions.ExpectedRemoteVersion"/> does not
	/// match), <see cref="FtpFailureReason.Unsupported"/> (see above), or a failure of the server or connection.
	/// </exception>
	public async Task<FtpEntry> UploadFileAsync(
		string localPath,
		string remotePath,
		FtpUploadOptions? options = null,
		IProgress<FtpTransferProgress>? progress = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(localPath);
		(string remote, FtpUploadOptions settings) = PrepareUpload(remotePath, options);

		// The local file first: a missing or unreadable local file is the caller's problem and must not touch the server.
		string source = Path.GetFullPath(localPath);

		await using FileStream input = new(source, new FileStreamOptions
		{
			Mode = FileMode.Open,
			Access = FileAccess.Read,
			Share = FileShare.ReadWrite | FileShare.Delete,
			BufferSize = 0,
			Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
		});

		long length = input.Length;
		DateTime localModified = File.GetLastWriteTimeUtc(source);

		// The file is read while it is sent. When it changes meanwhile, what the server would receive is neither the old nor the new content.
		void ThrowIfSourceChanged()
		{
			if (RandomAccess.GetLength(input.SafeFileHandle) != length || File.GetLastWriteTimeUtc(source) != localModified)
				throw new IOException("The local file changed while it was uploaded.");
		}

		return await UploadStreamAsync(input, length, localModified, ThrowIfSourceChanged, remote, settings, progress, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Creates an empty file. Without <paramref name="overwrite"/> the file is made only when nothing is there (the protocol has no exclusive create, so a name that was taken in the moment between the look and the
	/// creation is emptied). With it, an existing file is emptied in place (its permissions and owner stay) and a link is followed; a folder is never replaced.
	/// </summary>
	/// <exception cref="FtpOperationException"><see cref="FtpFailureReason.AlreadyExists"/> when something is there and cannot be emptied (without <paramref name="overwrite"/>, or a folder); <see cref="FtpFailureReason.NotFound"/> when the folder above is missing.</exception>
	public async Task CreateFileAsync(string path, bool overwrite = false, CancellationToken cancellationToken = default)
		=> _ = await UploadBytesAsync(path, [], new FtpUploadOptions { Overwrite = overwrite, WriteDirectly = true, PreserveModifiedTime = false }, cancellationToken).ConfigureAwait(false);

	/// <summary>Uploads bytes that are in memory the way <see cref="UploadFileAsync"/> uploads a file: with the same checks and the same guarantees. The modification time of the new file is the time of the upload.</summary>
	internal async Task<FtpEntry> UploadBytesAsync(string remotePath, byte[] content, FtpUploadOptions? options = null, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(content);
		(string remote, FtpUploadOptions settings) = PrepareUpload(remotePath, options);

		await using MemoryStream input = new(content, writable: false);

		return await UploadStreamAsync(input, content.Length, null, static () => { }, remote, settings, null, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>What an upload checks before it touches anything: the path names a file, and the permissions are a mode.</summary>
	private static (string Remote, FtpUploadOptions Options) PrepareUpload(string remotePath, FtpUploadOptions? options)
	{
		FtpPath.ThrowIfInvalid(remotePath, nameof(remotePath));
		FtpPath.ThrowIfNamesNoEntry(remotePath, nameof(remotePath));
		options ??= new FtpUploadOptions();

		if (options.Permissions is int permissions && permissions is < 0 or > 0xFFF)
			throw new ArgumentOutOfRangeException(nameof(options), "The permissions are not a valid mode.");

		string remote = FtpPath.Normalize(remotePath);

		if (!FtpPath.IsValidName(FtpPath.GetName(remote)))
			throw new ArgumentException("The remote path must name a file.", nameof(remotePath));

		return (remote, options);
	}

	internal async Task<FtpEntry> UploadStreamAsync(
		Stream input,
		long length,
		DateTime? sourceModified,
		Action verifySource,
		string remote,
		FtpUploadOptions options,
		IProgress<FtpTransferProgress>? progress,
		CancellationToken cancellationToken)
	{
		TransferProgress report = new(progress, TransferProgress.DefaultInterval);

		return await RunAsync(
			remote,
			(client, scope, stop) => UploadAsync(client, scope, input, length, sourceModified, verifySource, remote, options, report, stop),
			watch: report,
			stopWithCaller: true,
			cancellationToken).ConfigureAwait(false);
	}

	private async Task<FtpEntry> UploadAsync(
		AsyncFtpClient client,
		CallScope scope,
		Stream input,
		long length,
		DateTime? sourceModified,
		Action verifySource,
		string remote,
		FtpUploadOptions options,
		TransferProgress report,
		CancellationToken stop)
	{
		// What is asked of the server outside the data transfer uses the token of the session: the caller's cancel is looked at between the steps, not in the middle of one.
		CancellationToken forced = _lifetime.Token;

		report.Begin(0, length);
		report.ReportNow(0);

		FtpEntry? existing = await TryStatAsync(client, remote, forced).ConfigureAwait(false);

		CheckUploadTarget(existing, options, remote);
		stop.ThrowIfCancellationRequested();

		// What the listing in the style of ls -l says of the existing file: whether it is a link, and its permissions. Only a file that is replaced through a temporary file needs it.
		FtpEntry? itself = existing is not null && !options.WriteDirectly ? await FindExistingAsync(client, remote, forced).ConfigureAwait(false) : null;
		bool direct = options.WriteDirectly || itself is { Kind: FtpEntryKind.SymbolicLink };

		DateTime? modified = options.PreserveModifiedTime && sourceModified is { } time && CanBeSent(time) && Features.HasFlag(FtpServerFeatures.SetModifiedTime) ? time : null;

		stop.ThrowIfCancellationRequested();

		EndingStream data = new(input, report, stop);

		if (direct)
		{
			await SendAsync(client, scope, data, remote).ConfigureAwait(false);

			// The data is on the server already: all that is left to do is to say so.
			EndOfData(scope, data, verifySource);

			if (options.Permissions is { } mode)
				await SetModeAsync(client, remote, mode, forced).ConfigureAwait(false);

			if (modified is { } stamp)
				await TrySetModifiedTimeAsync(client, remote, stamp, forced).ConfigureAwait(false);
		}
		else
		{
			int? mode = options.Permissions ?? (existing is not null ? itself?.Mode : null);

			await UploadThroughTemporaryFileAsync(client, scope, data, remote, existing is not null, mode, modified, options.ExpectedRemoteVersion, length, verifySource).ConfigureAwait(false);
		}

		// The data is in place: read it back without letting a late cancel turn a stored file into an error. (A file that went through a temporary one was checked before it took its place.)
		FtpEntry stored = await ReadBackAsync(client, remote, direct ? length : null, forced).ConfigureAwait(false);

		report.ReportFinal(length);
		FtpLog.Uploaded(_logger, _endpoint, length);

		return stored;
	}

	/// <summary>The entry that the server has at <paramref name="path"/> after an upload. When <paramref name="length"/> is given, it is the number of bytes that were sent and the server must hold exactly that many.</summary>
	private static async Task<FtpEntry> ReadBackAsync(AsyncFtpClient client, string path, long? length, CancellationToken token)
	{
		FtpEntry stored = await TryStatAsync(client, path, token).ConfigureAwait(false)
			?? throw new FtpOperationException(FtpFailureReason.Failure, "The file is not on the server after it was uploaded.", path);

		if (length is { } sent)
		{
			// The size of a link is the size of the link itself; SIZE is answered for the file that it leads to.
			long? actual = stored.Kind is FtpEntryKind.File ? stored.Size : await FileSizeAsync(client, stored, path, token).ConfigureAwait(false);

			if (actual is { } count && count != sent)
				throw new FtpOperationException(FtpFailureReason.Failure, "The server stored a different number of bytes than were sent.", path);
		}

		return stored;
	}

	private static void CheckUploadTarget(FtpEntry? existing, FtpUploadOptions options, string remote)
	{
		if (existing is { Kind: FtpEntryKind.Directory })
			throw new FtpOperationException(FtpFailureReason.AlreadyExists, "A folder with this name exists.", remote);

		if (options.ExpectedRemoteVersion is { } expected)
		{
			// Somebody else removed or changed the file since the caller read it. Replacing it now would silently throw their work away.
			if (existing is null)
				throw new FtpOperationException(FtpFailureReason.Conflict, "The remote file was removed since it was read.", remote);

			if (FtpFileVersion.Of(existing) is not { } found || !expected.Matches(found))
				throw new FtpOperationException(FtpFailureReason.Conflict, "The remote file was changed since it was read.", remote);

			return;
		}

		if (existing is not null && !options.Overwrite)
			throw new FtpOperationException(FtpFailureReason.AlreadyExists, "The remote file already exists.", remote);
	}

	/// <summary>
	/// The entry as the listing in the style of <c>ls -l</c> shows it: the only one that tells a link from the file it leads to and has the permissions. A server that does not give it cannot be used to replace
	/// a file through a temporary file, which would turn a link into a file and lose the permissions without anybody noticing.
	/// </summary>
	private async Task<FtpEntry> FindExistingAsync(AsyncFtpClient client, string remote, CancellationToken token)
	{
		string directory = FtpPath.GetParent(remote) ?? FtpPath.Root;
		string name = FtpPath.GetName(remote);

		FolderListing listing;

		try
		{
			listing = await ReadFolderAsync(client, directory, forceList: true, includeHidden: true, token).ConfigureAwait(false);
		}
		catch (FtpOperationException ex) when (ex.Reason is FtpFailureReason.Unsupported or FtpFailureReason.Failure or FtpFailureReason.PermissionDenied)
		{
			throw new FtpOperationException(FtpFailureReason.Unsupported, $"FTP server {_endpoint} does not list the folder, so a link cannot be told from a file and the file cannot be replaced safely. Write it directly instead.", remote, ex);
		}

		// A server that does not tell upper case from lower case answers for the name as the caller spelled it and lists it as it was made.
		FtpEntry? found = listing.Entries.FirstOrDefault(entry => string.Equals(entry.Name, name, StringComparison.Ordinal));

		if (found is null && listing.Entries.Where(entry => string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase)).ToList() is [var only])
			found = only;

		return found ?? throw new FtpOperationException(FtpFailureReason.Unsupported, $"FTP server {_endpoint} does not list the file, so a link cannot be told from a file and the file cannot be replaced safely. Write it directly instead.", remote);
	}

	private async Task UploadThroughTemporaryFileAsync(
		AsyncFtpClient client,
		CallScope scope,
		EndingStream data,
		string target,
		bool targetExists,
		int? mode,
		DateTime? modified,
		FtpFileVersion? expectedVersion,
		long length,
		Action verifySource)
	{
		CancellationToken forced = _lifetime.Token;
		string directory = FtpPath.GetParent(target) ?? FtpPath.Root;
		TemporaryFile temporary = new(FtpPath.Combine(directory, $".filenq-{Guid.NewGuid():N}.tmp"));

		try
		{
			await SendAsync(client, scope, data, temporary.Path).ConfigureAwait(false);

			// Before the old file is replaced: a torn copy must never take the place of a good one.
			EndOfData(scope, data, verifySource);

			_ = await ReadBackAsync(client, temporary.Path, length, forced).ConfigureAwait(false);

			if (mode is { } bits)
				await SetModeAsync(client, temporary.Path, bits, forced).ConfigureAwait(false);

			if (modified is { } stamp)
				await TrySetModifiedTimeAsync(client, temporary.Path, stamp, forced).ConfigureAwait(false);

			if (expectedVersion is { } expected)
			{
				// The check before the upload covers the time up to then; an upload can take minutes, and somebody may have changed the file meanwhile.
				// This one narrows what is left to the moment of the swap (the protocol has no "replace only if unchanged").
				FtpEntry? now = await TryStatAsync(client, target, forced).ConfigureAwait(false);

				if (now is null || FtpFileVersion.Of(now) is not { } current || !expected.Matches(current))
					throw new FtpOperationException(FtpFailureReason.Conflict, "The remote file was changed while the new content was uploaded.", target);
			}

			await ReplaceAsync(client, temporary, target, targetExists).ConfigureAwait(false);
		}
		catch
		{
			if (!temporary.Keep)
				await DeleteTemporaryFileAsync(client, temporary.Path).ConfigureAwait(false);

			throw;
		}
	}

	/// <summary>Gives <paramref name="temporary"/> the name <paramref name="target"/>, replacing what is there.</summary>
	private async Task ReplaceAsync(AsyncFtpClient client, TemporaryFile temporary, string target, bool targetExists)
	{
		// The token of the session, not the caller's: past this point the old file may be gone, and the new content has to be put in place whatever the caller wants.
		CancellationToken token = _lifetime.Token;

		try
		{
			// A plain rename onto the old file: the servers of the unix family replace it in one step. One that does not refuses.
			await RenameEntryAsync(client, temporary.Path, target, overwrite: targetExists, token).ConfigureAwait(false);

			return;
		}
		catch (FtpOperationException ex) when (targetExists && ex.Reason is FtpFailureReason.Unsupported)
		{
			FtpLog.NoAtomicReplace(_logger, _endpoint);
		}

		// The server cannot replace in one step: remove the old file, then rename. Between the two the path does not exist, which is why this is only the fallback.
		await RemoveFileAsync(client, target, token).ConfigureAwait(false);

		try
		{
			await RenameEntryAsync(client, temporary.Path, target, overwrite: false, token).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is FtpOperationException or OperationCanceledException)
		{
			// The new content exists only under the temporary name now: do not delete it.
			temporary.Keep = true;

			throw new FtpOperationException(
				FtpFailureReason.Failure,
				"The old file was removed, but the new content could not be moved into place. It is kept under the temporary name.",
				temporary.Path,
				ex);
		}
	}

	/// <summary>Sends the data of the local file to <paramref name="remotePath"/>, which is new or may be overwritten (the caller has looked).</summary>
	private async Task SendAsync(AsyncFtpClient client, CallScope scope, EndingStream data, string remotePath)
	{
		FtpStatus status;

		try
		{
			// The token of the session, not the caller's: a cancel ends the data (EndingStream), so that the library finishes in order and the conversation stays usable.
			status = await client.UploadStream(data, remotePath, FtpRemoteExists.NoCheck, createRemoteDir: false, progress: null, token: _lifetime.Token).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			Exception thrown = AfterFailedTransfer(scope, ex, data.LocalFailure, data.BytesRead);

			// A refusal of the request itself says "550" for a folder that is not there as for a folder that may not be written to: when the conversation is in order, the folder is looked at.
			if (ReferenceEquals(thrown, ex) && State is FtpSessionState.Connected && FtpErrors.CauseOf(ex) is FtpCommandException { CompletionCode: "550" or "553" })
			{
				FtpOperationException? explained = await ExplainRefusedUploadAsync(client, remotePath).ConfigureAwait(false);

				if (explained is not null)
					throw explained;
			}

			throw thrown;
		}

		if (status is not FtpStatus.Success)
		{
			// The server said no at the end of the transfer (the disk is full, the data was refused): the answer was read and the conversation is in order.
			FtpReply reply = client.LastReply;

			if (!reply.Success && FtpErrors.ParseCode(reply.Code) >= 400)
				throw FtpErrors.FromReply(reply, _endpoint, remotePath);

			InvalidOperationException cause = new("The library did not report the upload as done.");

			EndSessionAfterInterruptedTransfer(scope, cause);

			throw new FtpOperationException(FtpFailureReason.Failure, $"FTP server {_endpoint} did not take the file.", remotePath, cause);
		}
	}

	/// <summary>Why the server refused to take a file, when the folder says: it is not there, or it is not a folder. <see langword="null"/> when the folder is as it should be (or cannot be looked at), and the refusal stands.</summary>
	private async Task<FtpOperationException?> ExplainRefusedUploadAsync(AsyncFtpClient client, string remotePath)
	{
		string directory = FtpPath.GetParent(remotePath) ?? FtpPath.Root;

		try
		{
			FtpEntry? folder = await TryStatAsync(client, directory, _lifetime.Token).ConfigureAwait(false);

			return folder switch
			{
				null => new FtpOperationException(FtpFailureReason.NotFound, "The folder does not exist on the server.", directory),
				{ Kind: FtpEntryKind.File } => new FtpOperationException(FtpFailureReason.NotADirectory, "The path of the folder is a file.", directory),
				_ => null,
			};
		}
		catch (Exception ex) when (ex is FtpException or IOException or OperationCanceledException or TimeoutException)
		{
			// Looking is a courtesy; the refusal of the server is what is reported.
			return null;
		}
	}

	/// <summary>Checks, after the library has returned, that the data ran to its end: a canceled upload and a local file that failed to be read end here, with the file as it was.</summary>
	private static void EndOfData(CallScope scope, EndingStream data, Action verifySource)
	{
		// Whatever is thrown here is the local file's or the caller's, never a failure of the server.
		scope.IsLocalFailure = true;

		data.ThrowIfEnded();
		verifySource();

		scope.IsLocalFailure = false;
	}

	private async Task SetModeAsync(AsyncFtpClient client, string path, int mode, CancellationToken token)
	{
		string octal = Convert.ToString(mode, 8).PadLeft(3, '0');

		await ExecuteCheckedAsync(client, $"SITE CHMOD {octal} {path}", path, token).ConfigureAwait(false);
	}

	/// <summary>Setting the time is nicety: a server that cannot, or refuses, leaves the file with the time of the upload.</summary>
	private async Task TrySetModifiedTimeAsync(AsyncFtpClient client, string path, DateTime utc, CancellationToken token)
	{
		string stamp = utc.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
		FtpReply reply = await client.Execute($"MFMT {stamp} {path}", token).ConfigureAwait(false);

		if (!reply.Success)
			FtpLog.ModifiedTimeNotSet(_logger, _endpoint);
	}

	/// <summary>Best effort: a failed upload must not stay failed because the cleanup failed too (a lost connection cannot delete anything).</summary>
	private async Task DeleteTemporaryFileAsync(AsyncFtpClient client, string path)
	{
		try
		{
			if (State is not FtpSessionState.Connected)
				return;

			using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
			timeout.CancelAfter(TimeSpan.FromSeconds(10));

			await RemoveFileAsync(client, path, timeout.Token).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is FtpOperationException or FtpException or OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException or TimeoutException)
		{
			// Only the type is logged: the message of a failure can hold the path.
			Type errorType = ex.GetType();

			FtpLog.CleanupFailed(_logger, _endpoint, "temporary file", errorType);
		}
	}

	/// <summary>True when a modification time can be sent: the protocol has no times before 1970, and a time of the year 9999 is not one that a file has.</summary>
	private static bool CanBeSent(DateTime utc)
		=> utc.Year is >= 1970 and <= 9998;

	private sealed class TemporaryFile(string path)
	{
		public string Path { get; } = path;

		/// <summary>The temporary file holds the only copy of the new content and must not be cleaned up.</summary>
		public bool Keep { get; set; }
	}
}
