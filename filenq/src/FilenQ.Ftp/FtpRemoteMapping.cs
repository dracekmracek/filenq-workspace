// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles;

namespace FilenQ.Ftp;

/// <summary>What this library's types turn into on the interface that every protocol shares (<see cref="IRemoteFileSession"/>), and back.</summary>
internal static class FtpRemoteMapping
{
	internal static RemoteEntry ToNeutral(FtpEntry entry)
	{
		ArgumentNullException.ThrowIfNull(entry);

		return new RemoteEntry
		{
			Name = entry.Name,
			FullPath = entry.FullPath,
			Kind = ToNeutral(entry.Kind),
			Size = entry.Size,
			Modified = entry.Modified,
			IsModifiedExact = entry.IsModifiedExact,
			Mode = entry.Mode,
			Owner = entry.Owner,
			Group = entry.Group,
			LinkTarget = entry.LinkTarget,
		};
	}

	internal static RemoteEntryKind ToNeutral(FtpEntryKind kind)
		=> kind switch
		{
			FtpEntryKind.File => RemoteEntryKind.File,
			FtpEntryKind.Directory => RemoteEntryKind.Directory,
			FtpEntryKind.SymbolicLink => RemoteEntryKind.SymbolicLink,
			_ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown kind of entry."),
		};

	internal static RemoteFailureReason ToNeutral(FtpFailureReason reason)
		=> reason switch
		{
			FtpFailureReason.NotFound => RemoteFailureReason.NotFound,
			FtpFailureReason.PermissionDenied => RemoteFailureReason.PermissionDenied,
			FtpFailureReason.AlreadyExists => RemoteFailureReason.AlreadyExists,
			FtpFailureReason.NotAFile => RemoteFailureReason.NotAFile,
			FtpFailureReason.NotADirectory => RemoteFailureReason.NotADirectory,
			FtpFailureReason.ConnectionLost => RemoteFailureReason.ConnectionLost,
			FtpFailureReason.OperationTimedOut => RemoteFailureReason.OperationTimedOut,
			FtpFailureReason.Conflict => RemoteFailureReason.Conflict,
			FtpFailureReason.Unsupported => RemoteFailureReason.Unsupported,
			FtpFailureReason.EncryptionNotAvailable => RemoteFailureReason.EncryptionNotAvailable,
			FtpFailureReason.CertificateNotTrusted => RemoteFailureReason.CertificateNotTrusted,
			FtpFailureReason.LoginFailed => RemoteFailureReason.LoginFailed,
			FtpFailureReason.ServiceUnavailable => RemoteFailureReason.ServiceUnavailable,
			FtpFailureReason.ConnectionFailed => RemoteFailureReason.ConnectionFailed,
			FtpFailureReason.FolderTooLarge => RemoteFailureReason.FolderTooLarge,
			FtpFailureReason.InsufficientStorage => RemoteFailureReason.InsufficientStorage,
			FtpFailureReason.Failure => RemoteFailureReason.Failure,
			_ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unknown reason of a failure."),
		};

	internal static RemoteFileException ToNeutral(FtpOperationException exception)
	{
		ArgumentNullException.ThrowIfNull(exception);

		return new RemoteFileException(ToNeutral(exception.Reason), exception.Message, exception.Path, exception, exception.ReplyCode, exception.ServerMessage);
	}

	internal static RemoteFeatures ToNeutral(FtpServerFeatures features)
	{
		// The protocol has no standard for permission bits; a server that does not take SITE CHMOD refuses with Unsupported.
		RemoteFeatures result = RemoteFeatures.Permissions;

		if (features.HasFlag(FtpServerFeatures.SetModifiedTime))
			result |= RemoteFeatures.SetModifiedTime;

		if (features.HasFlag(FtpServerFeatures.Resume))
			result |= RemoteFeatures.ResumeDownload;

		if (features.HasFlag(FtpServerFeatures.MachineListing))
			result |= RemoteFeatures.ExactModifiedTimes;

		return result;
	}

	internal static RemoteDownloadResult ToNeutral(FtpDownloadResult result)
		=> new(result.Bytes, result.ResumedFromBytes);

	internal static FtpFileVersion? ToFtp(RemoteFileVersion? version)
		=> version is { } value ? new FtpFileVersion(value.Size, value.Modified, value.IsExact) : null;

	internal static FtpDownloadOptions? ToFtp(RemoteDownloadOptions? options)
		=> options is null
			? null
			: new FtpDownloadOptions
			{
				Overwrite = options.Overwrite,
				Resume = options.Resume,
				PreserveModifiedTime = options.PreserveModifiedTime,
			};

	internal static FtpUploadOptions? ToFtp(RemoteUploadOptions? options)
		=> options is null
			? null
			: new FtpUploadOptions
			{
				Overwrite = options.Overwrite,
				PreserveModifiedTime = options.PreserveModifiedTime,
				Permissions = options.Permissions,
				WriteDirectly = options.WriteDirectly,
				ExpectedRemoteVersion = ToFtp(options.ExpectedRemoteVersion),
			};

	/// <summary>Passes progress on as it comes, on the thread that reports it: no <see cref="Progress{T}"/>, which would post to a synchronization context and report late and out of order.</summary>
	internal static IProgress<FtpTransferProgress>? ToFtp(IProgress<RemoteTransferProgress>? progress)
		=> progress is null ? null : new ProgressRelay(progress);

	private sealed class ProgressRelay(IProgress<RemoteTransferProgress> inner) : IProgress<FtpTransferProgress>
	{
		public void Report(FtpTransferProgress value)
			=> inner.Report(new RemoteTransferProgress(value.BytesTransferred, value.TotalBytes));
	}
}
