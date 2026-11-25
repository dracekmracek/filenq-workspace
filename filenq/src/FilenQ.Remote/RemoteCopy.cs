// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles;

namespace FilenQ.Remote;

/// <summary>
/// The content of files moving between a server and the local side, with the collision rules of a file manager. The transfers themselves are those of
/// <see cref="IRemoteFileSession"/> (a download never leaves half a file under the final name, an upload replaces a file in one step where the server can); what is added
/// here is the decision about names, the staging of a stream or of a server's file in a <see cref="WorkArea"/> where a file is needed, and that nothing is left behind.
/// </summary>
public static class RemoteCopy
{
	/// <summary>The system's <c>ERROR_ALREADY_EXISTS</c> as an <c>HRESULT</c>, which is how a file manager recognizes a name that is taken.</summary>
	private const int AlreadyExistsHResult = unchecked((int)0x800700B7);

	private const int CopyBufferSize = 1 << 20;

	/// <summary>
	/// Downloads <paramref name="remoteFile"/> into the local <paramref name="localFolder"/> under <paramref name="desiredName"/>, as <paramref name="collision"/> says when that
	/// name is taken, and returns the full path of the file. The name is made safe for the local side first (<see cref="LocalFileName.Map(string)"/>): a server may name a file
	/// <c>..\x</c> or <c>CON</c>, and writing that as it is would reach another folder or a device.
	/// </summary>
	/// <remarks>
	/// <see cref="RemoteCollision.OpenIfExists"/> uses the file that is there and downloads nothing; <see cref="RemoteCollision.ReplaceExisting"/> replaces a file but never a folder.
	/// The download is that of <see cref="IRemoteFileSession.DownloadFileAsync"/>: an interrupted one leaves a part file next to the target, which the next call continues.
	/// </remarks>
	/// <exception cref="IOException">The name is taken and the rule refuses it (<c>HResult</c> <c>0x800700B7</c>), or a local file operation failed.</exception>
	/// <exception cref="DirectoryNotFoundException"><paramref name="localFolder"/> does not exist.</exception>
	/// <exception cref="RemoteFileException">The remote file does not exist or is not a regular file, or the server or connection failed.</exception>
	public static async ValueTask<string> DownloadToFolderAsync(
		IRemoteFileSession session,
		string remoteFile,
		string localFolder,
		string desiredName,
		RemoteCollision collision,
		IProgress<RemoteTransferProgress>? progress = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(session);
		ArgumentException.ThrowIfNullOrEmpty(remoteFile);
		ArgumentException.ThrowIfNullOrWhiteSpace(localFolder);

		if (!RemotePaths.IsValidName(desiredName))
			throw new ArgumentException("The name is not a valid file name.", nameof(desiredName));

		if (!Enum.IsDefined(collision))
			throw new ArgumentOutOfRangeException(nameof(collision));

		string folder = Path.GetFullPath(localFolder);

		if (!Directory.Exists(folder))
			throw new DirectoryNotFoundException("The folder does not exist.");

		string name = LocalFileName.Map(desiredName).Name;
		string target = Path.Combine(folder, name);

		if (Exists(target))
		{
			switch (collision)
			{
				case RemoteCollision.FailIfExists:
					throw AlreadyExists();

				case RemoteCollision.OpenIfExists when File.Exists(target):
					return target;

				case RemoteCollision.OpenIfExists:
					throw AlreadyExists();

				case RemoteCollision.GenerateUniqueName:
					target = Path.Combine(folder, LocalFileName.MakeUnique(name, candidate => Exists(Path.Combine(folder, candidate))));
					break;
			}
		}

		_ = await session.DownloadFileAsync(
			remoteFile,
			target,
			new RemoteDownloadOptions { Overwrite = collision is RemoteCollision.ReplaceExisting },
			progress,
			cancellationToken).ConfigureAwait(false);

		return target;
	}

	/// <summary>
	/// Sends what <paramref name="content"/> holds to the server as a new file <paramref name="desiredName"/> in <paramref name="remoteFolder"/>, as <paramref name="collision"/>
	/// says when that name is taken, and returns what the server has afterwards. The stream is read to its end into a file of <paramref name="workArea"/> first, because the
	/// upload verifies what it sends and replaces a file only when everything has arrived; that file is gone when the call ends, however it ends.
	/// </summary>
	/// <exception cref="RemoteFileException"><see cref="RemoteFailureReason.AlreadyExists"/> when the name is taken and the rule refuses it, or when the name is a folder; the other reasons of the server.</exception>
	public static async ValueTask<RemoteEntry> UploadStreamAsync(
		IRemoteFileSession session,
		Stream content,
		WorkArea workArea,
		string remoteFolder,
		string desiredName,
		RemoteCollision collision,
		IProgress<RemoteTransferProgress>? progress = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(session);
		ArgumentNullException.ThrowIfNull(content);
		ArgumentNullException.ThrowIfNull(workArea);
		ArgumentException.ThrowIfNullOrEmpty(remoteFolder);

		if (!content.CanRead)
			throw new ArgumentException("The stream cannot be read.", nameof(content));

		if (!RemotePaths.IsValidName(desiredName))
			throw new ArgumentException("The name is not a valid file name on a server.", nameof(desiredName));

		if (!Enum.IsDefined(collision))
			throw new ArgumentOutOfRangeException(nameof(collision));

		// A name that is refused is refused before the stream is read: its content may be large.
		if (collision is RemoteCollision.FailIfExists)
			_ = await RemoteNaming.ResolveAsync(session, remoteFolder, desiredName, collision, cancellationToken).ConfigureAwait(false);

		using WorkFolder work = workArea.CreateFolder();
		string staged = work.FilePath("content");

		await using (FileStream file = new(staged, new FileStreamOptions
		{
			Mode = FileMode.CreateNew,
			Access = FileAccess.Write,
			Share = FileShare.None,
			Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
		}))
		{
			WorkArea.MakePrivate(staged);

			await content.CopyToAsync(file, CopyBufferSize, cancellationToken).ConfigureAwait(false);
			await file.FlushAsync(cancellationToken).ConfigureAwait(false);
		}

		return await UploadStagedAsync(session, staged, remoteFolder, desiredName, collision, preserveModifiedTime: false, progress, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Copies <paramref name="remoteFile"/> on <paramref name="source"/> to <paramref name="destinationFolder"/> on <paramref name="destination"/> (the same server or another one) under
	/// <paramref name="desiredName"/>, as <paramref name="collision"/> says, and returns what the destination has afterwards. The protocol has no copy between servers and
	/// none within one, so the data goes through a file of <paramref name="workArea"/>, which is gone when the call ends. The modification time is kept. The progress runs over both
	/// legs as one transfer of twice the size of the file: the first half is the download and the second the upload.
	/// </summary>
	/// <exception cref="RemoteFileException">The same reasons as <see cref="UploadStreamAsync"/> and, for the source, a missing file or one that is not a regular file.</exception>
	public static async ValueTask<RemoteEntry> CopyAsync(
		IRemoteFileSession source,
		string remoteFile,
		IRemoteFileSession destination,
		WorkArea workArea,
		string destinationFolder,
		string desiredName,
		RemoteCollision collision,
		IProgress<RemoteTransferProgress>? progress = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(source);
		ArgumentNullException.ThrowIfNull(destination);
		ArgumentNullException.ThrowIfNull(workArea);
		ArgumentException.ThrowIfNullOrEmpty(remoteFile);
		ArgumentException.ThrowIfNullOrEmpty(destinationFolder);

		if (!RemotePaths.IsValidName(desiredName))
			throw new ArgumentException("The name is not a valid file name on a server.", nameof(desiredName));

		if (!Enum.IsDefined(collision))
			throw new ArgumentOutOfRangeException(nameof(collision));

		// A name that is refused is refused before anything is downloaded.
		if (collision is RemoteCollision.FailIfExists)
			_ = await RemoteNaming.ResolveAsync(destination, destinationFolder, desiredName, collision, cancellationToken).ConfigureAwait(false);

		using StagedFile staged = await StageAsync(source, remoteFile, workArea, long.MaxValue, progress is null ? null : new LegProgress(progress, secondLeg: false), cancellationToken).ConfigureAwait(false);

		return await UploadStagedAsync(destination, staged.Path, destinationFolder, desiredName, collision, preserveModifiedTime: true, progress is null ? null : new LegProgress(progress, secondLeg: true), cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Downloads <paramref name="remoteFile"/> into a work folder so that something can read it as a file (a preview, or a stream for a copy), and returns it. The caller disposes
	/// the result when done, which removes the copy.
	/// </summary>
	/// <param name="maxBytes">The largest file that is staged; a larger one is refused before anything is downloaded, so that a preview cannot fill the disk. A file whose size the server does not say is refused too, unless this is <see cref="long.MaxValue"/> (no limit).</param>
	/// <exception cref="RemoteFileException"><see cref="RemoteFailureReason.Unsupported"/> when the file is larger than <paramref name="maxBytes"/> or its size is not known and there is a limit; <see cref="RemoteFailureReason.NotAFile"/> when it is no regular file; the other reasons of the server.</exception>
	public static async ValueTask<StagedFile> StageAsync(
		IRemoteFileSession session,
		string remoteFile,
		WorkArea workArea,
		long maxBytes,
		IProgress<RemoteTransferProgress>? progress = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(session);
		ArgumentNullException.ThrowIfNull(workArea);
		ArgumentException.ThrowIfNullOrEmpty(remoteFile);
		ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);

		string remote = RemotePaths.Normalize(remoteFile);
		RemoteEntry entry = await session.StatAsync(remote, cancellationToken).ConfigureAwait(false);

		if (entry.Kind is not RemoteEntryKind.File)
			throw new RemoteFileException(RemoteFailureReason.NotAFile, "The remote path is not a regular file.", remote);

		// A limit is only a limit when the size is known: a server that does not say how large the file is could fill the disk of a preview.
		if (entry.Size is not { } size)
		{
			if (maxBytes != long.MaxValue)
				throw new RemoteFileException(RemoteFailureReason.Unsupported, "The server does not say how large the file is, so it is not fetched for this. Copy it to read it.", remote);
		}
		else if (size > maxBytes)
		{
			throw new RemoteFileException(RemoteFailureReason.Unsupported, $"The file has {size:N0} bytes, more than the {maxBytes:N0} that are fetched for this. Copy it to read it.", remote);
		}

		WorkFolder work = workArea.CreateFolder();

		try
		{
			string path = work.FilePath(LocalFileName.Map(RemotePaths.GetName(remote)).Name);

			_ = await session.DownloadFileAsync(remote, path, new RemoteDownloadOptions { Resume = false }, progress, cancellationToken).ConfigureAwait(false);
			WorkArea.MakePrivate(path);

			return new StagedFile(work, path);
		}
		catch
		{
			work.Dispose();

			throw;
		}
	}

	private static async ValueTask<RemoteEntry> UploadStagedAsync(
		IRemoteFileSession session,
		string localPath,
		string remoteFolder,
		string desiredName,
		RemoteCollision collision,
		bool preserveModifiedTime,
		IProgress<RemoteTransferProgress>? progress,
		CancellationToken cancellationToken)
	{
		RemoteNameDecision decision = await RemoteNaming.ResolveAsync(session, remoteFolder, desiredName, collision, cancellationToken).ConfigureAwait(false);

		// A name that is taken after it was found free is refused by the upload, which never replaces what it did not know of; that refusal is the answer.
		return await session.UploadFileAsync(
			localPath,
			RemotePaths.Combine(remoteFolder, decision.Name),
			new RemoteUploadOptions { Overwrite = decision.Exists, PreserveModifiedTime = preserveModifiedTime },
			progress,
			cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// What a copy through the work area reports: the download and the upload are one transfer of twice the size, the first half being the download and the second the upload,
	/// so that what a person sees goes from nothing to everything once, and not twice.
	/// </summary>
	internal sealed class LegProgress(IProgress<RemoteTransferProgress> inner, bool secondLeg) : IProgress<RemoteTransferProgress>
	{
		public void Report(RemoteTransferProgress value)
		{
			// Without a size there is nothing to put the legs side by side in: what is known is passed on.
			if (value.TotalBytes is not { } size)
			{
				inner.Report(value);

				return;
			}

			inner.Report(new RemoteTransferProgress(secondLeg ? Saturated(size, value.BytesTransferred) : value.BytesTransferred, Saturated(size, size)));
		}

		/// <summary>The sum of two sizes, held at the largest size when it would not fit: a server can name any size.</summary>
		private static long Saturated(long first, long second)
			=> first > long.MaxValue - second ? long.MaxValue : first + second;
	}

	private static bool Exists(string path)
		=> File.Exists(path) || Directory.Exists(path);

	private static IOException AlreadyExists()
		=> new("A file or folder with this name exists already.") { HResult = AlreadyExistsHResult };
}

/// <summary>A server's file that was downloaded into a work folder; disposing removes it.</summary>
public sealed class StagedFile : IDisposable
{
	private readonly WorkFolder _folder;

	internal StagedFile(WorkFolder folder, string path)
	{
		_folder = folder;
		Path = path;
	}

	/// <summary>The full path of the local copy.</summary>
	public string Path { get; }

	/// <summary>
	/// Opens the copy for reading, for something that reads a stream (a preview, a copy to a place that takes a stream). The stream owns the copy: closing it removes the
	/// work folder, as disposing this object does; whichever comes first.
	/// </summary>
	public FileStream OpenRead()
		=> new OwningReadStream(Path, this);

	public void Dispose()
		=> _folder.Dispose();

	private sealed class OwningReadStream(string path, StagedFile owner)
		: FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, FileOptions.Asynchronous)
	{
		// Disposing asynchronously ends here as well: a stream of a derived type disposes through Dispose(bool).
		protected override void Dispose(bool disposing)
		{
			base.Dispose(disposing);

			if (disposing)
				owner.Dispose();
		}
	}
}
