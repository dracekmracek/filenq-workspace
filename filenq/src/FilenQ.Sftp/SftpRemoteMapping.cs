// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using FilenQ.RemoteFiles;

namespace FilenQ.Sftp;

/// <summary>What this library's types turn into on the interface that every protocol shares (<see cref="IRemoteFileSession"/>), and back.</summary>
internal static class SftpRemoteMapping
{
	internal static RemoteEntry ToNeutral(SftpEntry entry)
	{
		ArgumentNullException.ThrowIfNull(entry);

		return new RemoteEntry
		{
			Name = entry.Name,
			FullPath = entry.FullPath,
			Kind = ToNeutral(entry.Kind),
			Size = entry.Size,
			Modified = entry.Modified,
			IsModifiedExact = true,
			Mode = entry.Mode,
			Owner = entry.OwnerId.ToString(CultureInfo.InvariantCulture),
			Group = entry.GroupId.ToString(CultureInfo.InvariantCulture),
		};
	}

	internal static RemoteEntryKind ToNeutral(SftpEntryKind kind)
		=> kind switch
		{
			SftpEntryKind.File => RemoteEntryKind.File,
			SftpEntryKind.Directory => RemoteEntryKind.Directory,
			SftpEntryKind.SymbolicLink => RemoteEntryKind.SymbolicLink,
			SftpEntryKind.Other => RemoteEntryKind.Other,
			_ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown kind of entry."),
		};

	internal static RemoteFailureReason ToNeutral(SftpFailureReason reason)
		=> reason switch
		{
			SftpFailureReason.NotFound => RemoteFailureReason.NotFound,
			SftpFailureReason.PermissionDenied => RemoteFailureReason.PermissionDenied,
			SftpFailureReason.AlreadyExists => RemoteFailureReason.AlreadyExists,
			SftpFailureReason.NotAFile => RemoteFailureReason.NotAFile,
			SftpFailureReason.NotADirectory => RemoteFailureReason.NotADirectory,
			SftpFailureReason.ConnectionLost => RemoteFailureReason.ConnectionLost,
			SftpFailureReason.OperationTimedOut => RemoteFailureReason.OperationTimedOut,
			SftpFailureReason.Conflict => RemoteFailureReason.Conflict,
			SftpFailureReason.Unsupported => RemoteFailureReason.Unsupported,
			SftpFailureReason.Failure => RemoteFailureReason.Failure,
			_ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unknown reason of a failure."),
		};

	internal static RemoteFileException ToNeutral(SftpOperationException exception)
	{
		ArgumentNullException.ThrowIfNull(exception);

		return new RemoteFileException(ToNeutral(exception.Reason), exception.Message, exception.Path, exception);
	}

	/// <summary>The failures that a change of permissions recorded, in the words of the interface: whoever reads them reads those of every protocol.</summary>
	internal static PermissionChangeResult ToNeutral(PermissionChangeResult result)
	{
		ArgumentNullException.ThrowIfNull(result);

		if (!result.Failures.Any(static failure => failure.Error is SftpOperationException))
			return result;

		return result with
		{
			Failures = [.. result.Failures.Select(static failure => failure.Error is SftpOperationException error ? failure with { Error = ToNeutral(error) } : failure)],
		};
	}

	internal static RemoteDownloadResult ToNeutral(SftpDownloadResult result)
		=> new(result.Bytes, result.ResumedFromBytes);

	internal static SftpFileVersion? ToSftp(RemoteFileVersion? version)
		=> version is { } value ? new SftpFileVersion(value.Size, value.Modified) : null;

	internal static SftpDownloadOptions? ToSftp(RemoteDownloadOptions? options)
		=> options is null
			? null
			: new SftpDownloadOptions
			{
				Overwrite = options.Overwrite,
				Resume = options.Resume,
				PreserveModifiedTime = options.PreserveModifiedTime,
			};

	internal static SftpUploadOptions? ToSftp(RemoteUploadOptions? options)
		=> options is null
			? null
			: new SftpUploadOptions
			{
				Overwrite = options.Overwrite,
				PreserveModifiedTime = options.PreserveModifiedTime,
				Permissions = options.Permissions,
				WriteDirectly = options.WriteDirectly,
				ExpectedRemoteVersion = ToSftp(options.ExpectedRemoteVersion),
			};

	/// <summary>Passes progress on as it comes, on the thread that reports it: no <see cref="Progress{T}"/>, which would post to a synchronization context and report late and out of order.</summary>
	internal static IProgress<SftpTransferProgress>? ToSftp(IProgress<RemoteTransferProgress>? progress)
		=> progress is null ? null : new ProgressRelay(progress);

	private sealed class ProgressRelay(IProgress<RemoteTransferProgress> inner) : IProgress<SftpTransferProgress>
	{
		public void Report(SftpTransferProgress value)
			=> inner.Report(new RemoteTransferProgress(value.BytesTransferred, value.TotalBytes));
	}
}
