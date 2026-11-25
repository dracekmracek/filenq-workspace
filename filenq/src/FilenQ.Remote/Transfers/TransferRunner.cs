// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles;

namespace FilenQ.Remote.Transfers;

/// <summary>
/// Moves what one <see cref="TransferRequest"/> says over a session that the caller leased: a file with the single-file calls of <see cref="IRemoteFileSession"/> (part file and resume for a download,
/// a temporary file for an upload), a folder with the folder transfer engine. Everything else (who gets a session, in what order, what happens to a failure) is the queue's.
/// </summary>
internal static class TransferRunner
{
	/// <summary>Runs the transfer and tells how far it is. A canceled token ends it with an <see cref="OperationCanceledException"/>; any other failure ends it with the exception of the session.</summary>
	/// <param name="report">Called on the thread that moves the data; it must return quickly.</param>
	public static Task<TransferOutcome> RunAsync(IRemoteFileSession session, TransferRequest request, Action<TransferProgress> report, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(session);
		ArgumentNullException.ThrowIfNull(request);
		ArgumentNullException.ThrowIfNull(report);

		return (request.Direction, request.Kind) switch
		{
			(TransferDirection.Download, TransferItemKind.File) => DownloadFileAsync(session, request, report, cancellationToken),
			(TransferDirection.Upload, TransferItemKind.File) => UploadFileAsync(session, request, report, cancellationToken),
			(TransferDirection.Download, TransferItemKind.Folder) => DownloadFolderAsync(session, request, report, cancellationToken),
			_ => UploadFolderAsync(session, request, report, cancellationToken),
		};
	}

	private static async Task<TransferOutcome> DownloadFileAsync(IRemoteFileSession session, TransferRequest request, Action<TransferProgress> report, CancellationToken cancellationToken)
	{
		string local = request.LocalPath;

		if (request.ExistingFiles is RemoteExistingFilePolicy.Skip && File.Exists(local))
			return Skipped(request.RemotePath);

		// A file is saved under the name that was asked for, in a folder that may not be there yet.
		if (Path.GetDirectoryName(local) is { Length: > 0 } folder)
			_ = Directory.CreateDirectory(folder);

		RemoteDownloadResult result = await session.DownloadFileAsync(
			request.RemotePath,
			local,
			new RemoteDownloadOptions { Overwrite = request.ExistingFiles is RemoteExistingFilePolicy.Overwrite, PreserveModifiedTime = request.PreserveModifiedTime },
			new FileProgress(report),
			cancellationToken).ConfigureAwait(false);

		return Done(result.Bytes, result.ResumedFromBytes);
	}

	private static async Task<TransferOutcome> UploadFileAsync(IRemoteFileSession session, TransferRequest request, Action<TransferProgress> report, CancellationToken cancellationToken)
	{
		// The size is read first: a file that is not there fails the transfer before the server is asked for anything.
		long size = new FileInfo(request.LocalPath).Length;

		try
		{
			RemoteEntry uploaded = await session.UploadFileAsync(
				request.LocalPath,
				request.RemotePath,
				new RemoteUploadOptions { Overwrite = request.ExistingFiles is RemoteExistingFilePolicy.Overwrite, PreserveModifiedTime = request.PreserveModifiedTime },
				new FileProgress(report),
				cancellationToken).ConfigureAwait(false);

			return Done(uploaded.Size ?? size, resumedFromBytes: 0);
		}
		catch (RemoteFileException ex) when (ex.Reason is RemoteFailureReason.AlreadyExists && request.ExistingFiles is RemoteExistingFilePolicy.Skip)
		{
			// Something is there. A file is left alone as asked; a folder is not "the file that exists" and stays a failure.
			if (await IsRemoteFileAsync(session, request.RemotePath, cancellationToken).ConfigureAwait(false))
				return Skipped(request.LocalPath);

			throw;
		}
	}

	private static async Task<TransferOutcome> DownloadFolderAsync(IRemoteFileSession session, TransferRequest request, Action<TransferProgress> report, CancellationToken cancellationToken)
		=> Of(await session.DownloadFolderAsync(request.RemotePath, request.LocalPath, FolderOptions(request), new FolderProgress(report), cancellationToken).ConfigureAwait(false));

	private static async Task<TransferOutcome> UploadFolderAsync(IRemoteFileSession session, TransferRequest request, Action<TransferProgress> report, CancellationToken cancellationToken)
		=> Of(await session.UploadFolderAsync(request.LocalPath, request.RemotePath, FolderOptions(request), new FolderProgress(report), cancellationToken).ConfigureAwait(false));

	private static RemoteFolderTransferOptions FolderOptions(TransferRequest request)
		=> new() { ExistingFiles = request.ExistingFiles, PreserveModifiedTime = request.PreserveModifiedTime };

	private static TransferOutcome Of(RemoteFolderTransferResult result)
		=> new(result.FilesTransferred, result.FoldersCreated, result.BytesTransferred, 0, result.SkippedTotal, result.Skipped, result.FailuresTotal, result.Failures);

	private static TransferOutcome Done(long bytes, long resumedFromBytes)
		=> new(1, 0, bytes, resumedFromBytes, 0, [], 0, []);

	private static TransferOutcome Skipped(string path)
		=> new(0, 0, 0, 0, 1, [new RemoteSkippedEntry(path, RemoteSkipReason.ExistingFile)], 0, []);

	private static async Task<bool> IsRemoteFileAsync(IRemoteFileSession session, string remotePath, CancellationToken cancellationToken)
	{
		try
		{
			return (await session.StatAsync(remotePath, cancellationToken).ConfigureAwait(false)).Kind is RemoteEntryKind.File;
		}
		catch (RemoteFileException ex) when (ex.Reason is RemoteFailureReason.NotFound)
		{
			return false;
		}
	}

	private sealed class FileProgress(Action<TransferProgress> report) : IProgress<RemoteTransferProgress>
	{
		public void Report(RemoteTransferProgress value)
			=> report(new TransferProgress(value.BytesTransferred, value.TotalBytes, 0, 0, 0, 0, null));
	}

	internal sealed class FolderProgress(Action<TransferProgress> report) : IProgress<RemoteFolderTransferProgress>
	{
		public void Report(RemoteFolderTransferProgress value)
			=> report(new TransferProgress(value.BytesTransferred, null, value.FilesCompleted, value.FilesSkipped, value.FilesFailed, value.FoldersCreated, value.CurrentFile));
	}
}
