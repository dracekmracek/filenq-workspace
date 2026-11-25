// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles;
using FilenQ.Sftp;

namespace FilenQ.Remote;

/// <summary>The failures of the SFTP library in the words that every protocol shares, for the parts of this layer that still meet an SFTP failure directly (the ones that call the library's own methods).</summary>
internal static class SftpFailures
{
	/// <summary>What a reason of the SFTP library is among the reasons of <see cref="RemoteFileException"/>. Goes when this layer works on <see cref="IRemoteFileSession"/> only.</summary>
	internal static RemoteFailureReason Neutral(SftpFailureReason reason)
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
			_ => RemoteFailureReason.Failure,
		};
}
