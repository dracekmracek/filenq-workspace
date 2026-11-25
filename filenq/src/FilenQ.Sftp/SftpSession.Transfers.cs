// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using FilenQ.RemoteFiles;
using Renci.SshNet;
using Renci.SshNet.Sftp;

namespace FilenQ.Sftp;

public sealed partial class SftpSession
{
	/// <summary>
	/// Downloads a file. The data goes into <c>&lt;target&gt;.filenq-&lt;size&gt;-&lt;modified&gt;.part</c> next to the target (for a target name longer than 160 bytes,
	/// the name is shortened, see <see cref="PartFilePath"/>) and the part file takes the final name only when the transfer is complete, so the target is never half a file. An interrupted or canceled download leaves the part
	/// file, and the next call continues from it (<see cref="SftpDownloadOptions.Resume"/>); the size and modification time of the remote file
	/// are in its name, so a remote file that changed is downloaded again from the start.
	/// </summary>
	/// <remarks>
	/// A remote file that shrinks during the download fails with <see cref="SftpFailureReason.Conflict"/>; one that grows (a log that is being
	/// written) is taken as far as it has grown when the server reports the end. A resumed download cannot tell a file that changed without
	/// changing its size and its modification time (to the second).
	/// </remarks>
	/// <exception cref="IOException">The local target is a folder, or exists and <see cref="SftpDownloadOptions.Overwrite"/> is off, or a local file operation failed (a full disk).</exception>
	/// <exception cref="SftpOperationException">The remote file does not exist, is not a regular file (<see cref="SftpFailureReason.NotAFile"/>), or the server or connection failed.</exception>
	public async Task<SftpDownloadResult> DownloadFileAsync(
		string remotePath,
		string localPath,
		SftpDownloadOptions? options = null,
		IProgress<SftpTransferProgress>? progress = null,
		CancellationToken cancellationToken = default)
	{
		SftpPath.ThrowIfInvalid(remotePath, nameof(remotePath));
		ArgumentException.ThrowIfNullOrWhiteSpace(localPath);
		options ??= new SftpDownloadOptions();

		string remote = SftpPath.Normalize(remotePath);
		string target = Path.GetFullPath(localPath);

		if (Directory.Exists(target))
			throw new IOException("The download target is a folder.");

		if (File.Exists(target) && !options.Overwrite)
			throw new IOException("The download target already exists.");

		SftpEntry entry = (await StatResolvedAsync(remote, cancellationToken).ConfigureAwait(false)).Entry;

		// A pipe or a device could be opened for reading and never end.
		if (entry.Kind is not SftpEntryKind.File)
			throw new SftpOperationException(SftpFailureReason.NotAFile, "The remote path is not a regular file.", remote);

		long size = entry.Size;
		string partPath = PartFilePath(target, SftpFileVersion.Of(entry));

		DeleteStalePartFiles(target, partPath);
		long resumeFrom = PrepareResume(partPath, size, options.Resume);

		TransferProgress report = new(progress, resumeFrom, size, ProgressInterval);
		report.ReportNow(0);

		long finalLength;

		await using (FileStream local = new(partPath, new FileStreamOptions
		{
			Mode = FileMode.OpenOrCreate,
			Access = FileAccess.Write,
			Share = FileShare.Read,
			BufferSize = 0,
			Options = FileOptions.Asynchronous,
		}))
		{
			// Exactly the verified prefix, nothing else.
			local.SetLength(resumeFrom);
			local.Position = resumeFrom;

			if (resumeFrom < size)
			{
				await InvokeTransferAsync(
					remote,
					report,
					async (client, token) =>
					{
						if (resumeFrom == 0)
							await client.DownloadFileAsync(remote, local, new DownloadProgressAdapter(report), token).ConfigureAwait(false);
						else
							await ContinueDownloadAsync(client, remote, local, resumeFrom, report, token).ConfigureAwait(false);
					},
					cancellationToken).ConfigureAwait(false);
			}

			await local.FlushAsync(cancellationToken).ConfigureAwait(false);
			finalLength = local.Length;
		}

		if (finalLength < size)
		{
			// The remote file was cut short, or the server ended the data early: what is here is not the file.
			TryDelete(partPath);
			throw new SftpOperationException(SftpFailureReason.Conflict, "The remote file changed while it was downloaded.", remote);
		}

		if (options.PreserveModifiedTime)
			File.SetLastWriteTimeUtc(partPath, entry.Modified.UtcDateTime);

		File.Move(partPath, target, options.Overwrite);

		report.ReportFinal(finalLength);
		SftpLog.Downloaded(_logger, _endpoint, finalLength, resumeFrom);

		return new SftpDownloadResult(finalLength, resumeFrom);
	}

	/// <summary>
	/// Uploads a file. Unless <see cref="SftpUploadOptions.WriteDirectly"/> is set, the data goes into a temporary file in the same folder, which
	/// receives the final name only when the transfer is complete (replacing an existing file in one step where the server can): a failed or
	/// canceled upload leaves the old file untouched and no temporary file behind. A replaced file keeps its permissions; a path that is a symbolic link
	/// to a file replaces the file the link points to and leaves the link alone.
	/// </summary>
	/// <returns>What the server now has at the path (the real file, when the path was a link), read back after the upload.</returns>
	/// <exception cref="SftpOperationException">
	/// <see cref="SftpFailureReason.AlreadyExists"/> (the target exists and may not be replaced, or is a folder),
	/// <see cref="SftpFailureReason.Conflict"/> (<see cref="SftpUploadOptions.ExpectedRemoteVersion"/> does not match), or a failure of the server or connection.
	/// </exception>
	public async Task<SftpEntry> UploadFileAsync(
		string localPath,
		string remotePath,
		SftpUploadOptions? options = null,
		IProgress<SftpTransferProgress>? progress = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(localPath);
		(string remote, SftpUploadOptions settings) = PrepareUpload(remotePath, options);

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
	/// Uploads bytes that are in memory the way <see cref="UploadFileAsync"/> uploads a file: through a temporary file, with the same checks, and with the same
	/// guarantees for the file that is replaced. The modification time of the new file is the time of the upload.
	/// </summary>
	internal async Task<SftpEntry> UploadBytesAsync(string remotePath, byte[] content, SftpUploadOptions? options = null, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(content);
		(string remote, SftpUploadOptions settings) = PrepareUpload(remotePath, options);

		await using MemoryStream input = new(content, writable: false);

		return await UploadStreamAsync(input, content.Length, null, static () => { }, remote, settings, null, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>What an upload checks before it touches anything: the path names a file, and the permissions are a mode.</summary>
	private static (string Remote, SftpUploadOptions Options) PrepareUpload(string remotePath, SftpUploadOptions? options)
	{
		SftpPath.ThrowIfInvalid(remotePath, nameof(remotePath));
		SftpPath.ThrowIfNamesNoEntry(remotePath, nameof(remotePath));
		options ??= new SftpUploadOptions();

		if (options.Permissions is int permissions && !UnixPermissions.IsValid(permissions))
			throw new ArgumentOutOfRangeException(nameof(options), "The permissions are not a valid mode.");

		string remote = SftpPath.Normalize(remotePath);

		if (!SftpPath.IsValidName(SftpPath.GetName(remote)))
			throw new ArgumentException("The remote path must name a file.", nameof(remotePath));

		return (remote, options);
	}

	/// <summary>The upload itself, whatever the data comes from.</summary>
	/// <param name="sourceModified">The modification time of the local file, for <see cref="SftpUploadOptions.PreserveModifiedTime"/>; <see langword="null"/> when the data is not a file.</param>
	/// <param name="verifySource">Throws when the source changed while it was read; runs before an existing remote file is replaced.</param>
	private async Task<SftpEntry> UploadStreamAsync(
		Stream input,
		long length,
		DateTime? sourceModified,
		Action verifySource,
		string remote,
		SftpUploadOptions options,
		IProgress<SftpTransferProgress>? progress,
		CancellationToken cancellationToken)
	{
		ResolvedEntry? existing = await TryStatResolvedAsync(remote, cancellationToken).ConfigureAwait(false);
		CheckUploadTarget(existing, options, remote);

		// Write through a link: the file it points to is replaced and the link stays what it is.
		string target = existing?.ResolvedPath ?? remote;
		DateTime? modified = options.PreserveModifiedTime && sourceModified is { } time && CanBeSent(time) ? time : null;

		TransferProgress report = new(progress, 0, length, ProgressInterval);
		report.ReportNow(0);

		Stream data = UploadSource?.Invoke(input) ?? input;

		if (options.WriteDirectly)
		{
			await InvokeTransferAsync(
				target,
				report,
				(client, stop, forced) => SendFileAsync(client, data, target, canOverride: true, report, stop, forced),
				cancellationToken).ConfigureAwait(false);

			// The data is on the server already: all that is left to do is to say so.
			verifySource();

			if (options.Permissions is not null || modified is not null)
				await ApplyAttributesAsync(target, options.Permissions, modified, cancellationToken).ConfigureAwait(false);
		}
		else
		{
			await UploadThroughTemporaryFileAsync(data, target, existing is not null, options.Permissions ?? existing?.Entry.Mode, modified, options.ExpectedRemoteVersion, verifySource, report, cancellationToken).ConfigureAwait(false);
		}

		if (BeforeReadBack is { } beforeReadBack)
			await beforeReadBack().ConfigureAwait(false);

		// The data is in place: read it back without letting a late cancel turn a stored file into an error.
		ResolvedEntry stored = await StatResolvedAsync(target, CancellationToken.None).ConfigureAwait(false);

		if (stored.Entry.Size != length)
			throw new SftpOperationException(SftpFailureReason.Failure, "The server stored a different number of bytes than were sent.", target);

		report.ReportFinal(length);
		SftpLog.Uploaded(_logger, _endpoint, length);

		return stored.Entry;
	}

	private static void CheckUploadTarget(ResolvedEntry? existing, SftpUploadOptions options, string remote)
	{
		if (existing is { Entry.Kind: SftpEntryKind.Directory })
			throw new SftpOperationException(SftpFailureReason.AlreadyExists, "A folder with this name exists.", remote);

		if (existing is { Entry.Kind: not SftpEntryKind.File })
			throw new SftpOperationException(SftpFailureReason.NotAFile, "The remote path is not a regular file.", remote);

		if (options.ExpectedRemoteVersion is { } expected)
		{
			// Somebody else removed or changed the file since the caller read it. Replacing it now would silently throw their work away.
			if (existing is not { } found)
				throw new SftpOperationException(SftpFailureReason.Conflict, "The remote file was removed since it was read.", remote);

			if (!expected.Matches(SftpFileVersion.Of(found.Entry)))
				throw new SftpOperationException(SftpFailureReason.Conflict, "The remote file was changed since it was read.", remote);

			return;
		}

		if (existing is not null && !options.Overwrite)
			throw new SftpOperationException(SftpFailureReason.AlreadyExists, "The remote file already exists.", remote);
	}

	private async Task UploadThroughTemporaryFileAsync(
		Stream input,
		string target,
		bool targetExists,
		int? mode,
		DateTime? modified,
		SftpFileVersion? expectedVersion,
		Action verifySource,
		TransferProgress report,
		CancellationToken cancellationToken)
	{
		string directory = SftpPath.GetParent(target) ?? (SftpPath.IsAbsolute(target) ? SftpPath.Root : ".");
		TemporaryFile temporary = new(SftpPath.Combine(directory, $".filenq-{Guid.NewGuid():N}.tmp"));

		try
		{
			// canOverride is off: the name is new, and if it is not, the server refuses instead of writing through whatever is there.
			await InvokeTransferAsync(
				temporary.Path,
				report,
				(client, stop, forced) => SendFileAsync(client, input, temporary.Path, canOverride: false, report, stop, forced),
				cancellationToken).ConfigureAwait(false);

			// Before the old file is replaced: a torn copy must never take the place of a good one.
			verifySource();

			if (mode is not null || modified is not null)
				await ApplyAttributesAsync(temporary.Path, mode, modified, cancellationToken).ConfigureAwait(false);

			if (expectedVersion is { } expected)
			{
				// The check before the upload covers the time up to then; an upload can take minutes, and somebody may have changed the file meanwhile.
				// This one narrows what is left to the moment of the swap (the protocol has no "replace only if unchanged").
				ResolvedEntry? now = await TryStatResolvedAsync(target, cancellationToken).ConfigureAwait(false);

				if (now is not { } current || !expected.Matches(SftpFileVersion.Of(current.Entry)))
					throw new SftpOperationException(SftpFailureReason.Conflict, "The remote file was changed while the new content was uploaded.", target);
			}

			await ReplaceAsync(temporary, target, targetExists, cancellationToken).ConfigureAwait(false);
		}
		catch
		{
			if (!temporary.Keep)
				await DeleteTemporaryFileAsync(temporary.Path).ConfigureAwait(false);

			throw;
		}
	}

	/// <summary>Gives <paramref name="temporary"/> the name <paramref name="target"/>, replacing what is there.</summary>
	private async Task ReplaceAsync(TemporaryFile temporary, string target, bool targetExists, CancellationToken cancellationToken)
	{
		if (!targetExists)
		{
			try
			{
				// A plain rename: it fails when somebody created the target in the meantime, instead of replacing their file.
				await InvokeAsync(target, client => client.RenameFileAsync(temporary.Path, target, cancellationToken), cancellationToken).ConfigureAwait(false);
			}
			catch (SftpOperationException ex) when (ex.Reason is SftpFailureReason.Failure)
			{
				if (await ExistsAsync(target, CancellationToken.None).ConfigureAwait(false))
					throw new SftpOperationException(SftpFailureReason.AlreadyExists, "The remote file was created by somebody else in the meantime.", target, ex);

				throw;
			}

			return;
		}

		if (UsePosixRename)
		{
			try
			{
				await InvokeBlockingAsync(target, client => client.RenameFile(temporary.Path, target, isPosix: true), cancellationToken).ConfigureAwait(false);
				return;
			}
			catch (SftpOperationException ex) when (ex.Reason is SftpFailureReason.Unsupported)
			{
				SftpLog.NoAtomicReplace(_logger, _endpoint);
			}
		}

		// The server cannot replace in one step (the plain rename refuses an existing target): remove the old file, then rename. Between the two the
		// path does not exist, which is why this is only the fallback.
		await InvokeAsync(target, client => client.DeleteFileAsync(target, cancellationToken), cancellationToken).ConfigureAwait(false);

		try
		{
			if (AfterRemovalOfOldFile is { } afterRemoval)
				await afterRemoval().ConfigureAwait(false);

			// The old file is gone, so finish the swap even if the caller cancels now.
			await InvokeAsync(target, client => client.RenameFileAsync(temporary.Path, target, CancellationToken.None), CancellationToken.None).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			// The new content exists only under the temporary name now: do not delete it.
			temporary.Keep = true;

			throw new SftpOperationException(
				SftpFailureReason.Failure,
				"The old file was removed, but the new content could not be moved into place. It is kept under the temporary name.",
				temporary.Path,
				ex);
		}
	}

	/// <summary>
	/// Sends the local file. A cancellation ends the data instead of aborting the library (<paramref name="stop"/> is read by <see cref="EndingStream"/>, only
	/// <paramref name="forced"/>, which fires when the transfer is given up, reaches the library), so that the library closes the remote file in order:
	/// aborted, it leaves the file open on the server until the session ends.
	/// </summary>
	private static async Task SendFileAsync(SftpClient client, Stream input, string remotePath, bool canOverride, TransferProgress report, CancellationToken stop, CancellationToken forced)
	{
		using EndingStream data = new(input, stop);

		await client.UploadFileAsync(data, remotePath, canOverride, new UploadProgressAdapter(report), forced).ConfigureAwait(false);

		data.ThrowIfEnded();
	}

	/// <summary>Changes permissions and modification time of a remote file in one go (the library has no way to do it without reading the file first).</summary>
	private Task ApplyAttributesAsync(string path, int? mode, DateTime? modifiedUtc, CancellationToken cancellationToken)
	{
		return InvokeBlockingAsync(
			path,
			client =>
			{
				ISftpFile file = client.Get(path);

				if (mode is int bits)
					SetMode(file, bits);

				if (modifiedUtc is DateTime time)
					file.LastWriteTimeUtc = time;

				file.UpdateStatus();
			},
			cancellationToken);
	}

	/// <summary>Best effort: a failed upload must not stay failed because the cleanup failed too (a lost connection cannot delete anything).</summary>
	private async Task DeleteTemporaryFileAsync(string path)
	{
		try
		{
			using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));

			await InvokeAsync(path, client => client.DeleteFileAsync(path, timeout.Token), timeout.Token).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			// Only the type is logged: the message of a failure can hold the path.
			Type errorType = ex.GetType();

			SftpLog.CleanupFailed(_logger, _endpoint, CleanupStep.TemporaryFile, errorType);
		}
	}

	private async Task ContinueDownloadAsync(SftpClient client, string remote, FileStream local, long resumeFrom, TransferProgress report, CancellationToken cancellationToken)
	{
		await using SftpFileStream remoteStream = await client.OpenAsync(remote, FileMode.Open, FileAccess.Read, cancellationToken).ConfigureAwait(false);

		remoteStream.Seek(resumeFrom, SeekOrigin.Begin);

		byte[] buffer = ArrayPool<byte>.Shared.Rent(_options.BufferSize);

		try
		{
			long transferred = 0;

			while (true)
			{
				int read = await remoteStream.ReadAsync(buffer.AsMemory(0, _options.BufferSize), cancellationToken).ConfigureAwait(false);

				if (read == 0)
					break;

				await local.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);

				transferred += read;
				report.Report(transferred);
			}
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(buffer);
		}
	}

	/// <summary>
	/// The part file of a download: the target's name and the version of the remote file it continues. A target name too long for the suffix to fit into a
	/// file name is shortened (<see cref="PartFilePrefix"/>), so that the longest name a file system allows can still be downloaded.
	/// </summary>
	internal static string PartFilePath(string target, SftpFileVersion version)
	{
		string name = PartFilePrefix(Path.GetFileName(target))
			+ string.Create(CultureInfo.InvariantCulture, $".filenq-{version.Size}-{version.Modified.ToUnixTimeSeconds()}.part");

		return Path.Join(Path.GetDirectoryName(target), name);
	}

	/// <summary>
	/// What stands for the target's file name in the name of its part file: the name itself, or, for a name longer than 160 bytes (the suffix adds up to
	/// about 45, and a file name may have 255 bytes or characters, depending on the system), its first characters and a hash of the whole name.
	/// </summary>
	private static string PartFilePrefix(string fileName)
	{
		if (Encoding.UTF8.GetByteCount(fileName) <= FullPartPrefixBytes)
			return fileName;

		string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(fileName)).AsSpan(0, 8));

		return string.Concat(LocalFileName.CutToBytes(fileName, ShortenedPartPrefixBytes), "~", hash);
	}

	/// <summary>How much of a part file can be kept: all of it, or nothing (and then the file is gone).</summary>
	private static long PrepareResume(string partPath, long size, bool resume)
	{
		FileInfo part = new(partPath);

		if (!part.Exists)
			return 0;

		// More than the file has can only be somebody else's data, and without resume the caller wants a fresh copy.
		if (!resume || part.Length > size)
		{
			part.Delete();
			return 0;
		}

		return part.Length;
	}

	/// <summary>Removes part files of older versions of the same target: they can never be continued.</summary>
	private static void DeleteStalePartFiles(string target, string keepPath)
	{
		string? directory = Path.GetDirectoryName(target);

		if (directory is null || !Directory.Exists(directory))
			return;

		StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
		string prefix = PartFilePrefix(Path.GetFileName(target)) + ".filenq-";

		try
		{
			foreach (string candidate in Directory.EnumerateFiles(directory, "*.part"))
			{
				string name = Path.GetFileName(candidate);

				// The exact shape, so that another file's part file (or any other file) with a similar name is never touched.
				if (name.StartsWith(prefix, comparison)
					&& PartSuffix().IsMatch(name.AsSpan(prefix.Length))
					&& !string.Equals(candidate, keepPath, comparison))
				{
					TryDelete(candidate);
				}
			}
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			// Leftovers are a nuisance, not a reason to fail the download.
		}
	}

	[GeneratedRegex(@"^\d+-\d+\.part$", RegexOptions.CultureInvariant)]
	private static partial Regex PartSuffix();

	private const int FullPartPrefixBytes = 160;
	private const int ShortenedPartPrefixBytes = 100;

	private static void TryDelete(string path)
	{
		try
		{
			File.Delete(path);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			// Same: a leftover is better than a failure that hides the real error.
		}
	}

	/// <summary>True when a modification time fits the 32-bit seconds of the protocol; others (unset times, the year 2200) are not sent.</summary>
	private static bool CanBeSent(DateTime utc)
		=> utc >= DateTime.UnixEpoch && utc <= DateTime.UnixEpoch.AddSeconds(uint.MaxValue);

	private sealed class TemporaryFile(string path)
	{
		public string Path { get; } = path;

		/// <summary>The temporary file holds the only copy of the new content and must not be cleaned up.</summary>
		public bool Keep { get; set; }
	}

	private sealed class DownloadProgressAdapter(TransferProgress report) : IProgress<DownloadFileProgressReport>
	{
		public void Report(DownloadFileProgressReport value)
			=> report.Report((long)value.TotalBytesDownloaded);
	}

	private sealed class UploadProgressAdapter(TransferProgress report) : IProgress<UploadFileProgressReport>
	{
		public void Report(UploadFileProgressReport value)
			=> report.Report((long)value.TotalBytesUploaded);
	}

	/// <summary>
	/// Hands progress to the caller at most once per interval (100 ms by default) and never backwards, however many threads report. Reports under a lock so that the
	/// order the caller sees is the order of the values; the callback is expected to return quickly (a <see cref="Progress{T}"/> only posts). Every report, delivered
	/// or not, also counts as a sign of life for the watch over the transfer (<see cref="LastActivity"/>).
	/// </summary>
	internal sealed class TransferProgress(IProgress<SftpTransferProgress>? target, long baseOffset, long? total, TimeSpan interval, TimeProvider? time = null)
	{
		private readonly TimeProvider _time = time ?? TimeProvider.System;
		private readonly Lock _gate = new();
		private long _lastTimestamp;
		private long _lastReported = -1;
		private long _lastActivity = (time ?? TimeProvider.System).GetTimestamp();

		/// <summary>When data last moved, as a <see cref="TimeProvider.GetTimestamp"/> value. Readable from any thread.</summary>
		public long LastActivity
			=> Volatile.Read(ref _lastActivity);

		/// <summary>Counts the moment as a sign of life (the start of a transfer, before the first data).</summary>
		public void Touch()
			=> Volatile.Write(ref _lastActivity, _time.GetTimestamp());

		/// <param name="transferred">Bytes transferred by this call, not counting what a resumed transfer already had.</param>
		public void Report(long transferred)
		{
			Touch();

			if (target is null)
				return;

			long absolute = baseOffset + transferred;

			lock (_gate)
			{
				if (absolute <= _lastReported)
					return;

				long now = _time.GetTimestamp();

				if (_lastReported >= 0 && _time.GetElapsedTime(_lastTimestamp, now) < interval)
					return;

				_lastTimestamp = now;
				_lastReported = absolute;
				target.Report(new SftpTransferProgress(absolute, total));
			}
		}

		/// <summary>The start of a transfer, so that a resumed one shows where it continues.</summary>
		public void ReportNow(long transferred)
		{
			Touch();

			if (target is null)
				return;

			long absolute = baseOffset + transferred;

			lock (_gate)
			{
				_lastTimestamp = _time.GetTimestamp();
				_lastReported = absolute;
				target.Report(new SftpTransferProgress(absolute, total));
			}
		}

		/// <summary>The end of a transfer, always delivered, whatever the interval.</summary>
		public void ReportFinal(long absolute)
		{
			Touch();

			if (target is null)
				return;

			lock (_gate)
			{
				_lastReported = absolute;
				target.Report(new SftpTransferProgress(absolute, total));
			}
		}
	}
}
