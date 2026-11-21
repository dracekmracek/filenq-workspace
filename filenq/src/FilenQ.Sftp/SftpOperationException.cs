// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Sftp;

public enum SftpFailureReason
{
	/// <summary>The path does not exist.</summary>
	NotFound,

	/// <summary>The server refused access to the path.</summary>
	PermissionDenied,

	/// <summary>The target exists and the operation was asked not to replace it, or it is a folder where a file was to be written.</summary>
	AlreadyExists,

	/// <summary>The path is a folder or a special file (a device, a pipe) where a regular file is needed. Such files are never opened: reading a pipe could wait forever.</summary>
	NotAFile,

	/// <summary>The path is a file or a special file where a folder is needed.</summary>
	NotADirectory,

	/// <summary>The SSH connection is gone. The session cannot be used again; open a new one.</summary>
	ConnectionLost,

	/// <summary>The server did not answer a request in time. See <see cref="SftpOptions.OperationTimeout"/>.</summary>
	OperationTimedOut,

	/// <summary>The remote file is not the version the caller expected: somebody changed it in the meantime.</summary>
	Conflict,

	/// <summary>The server does not support what was asked.</summary>
	Unsupported,

	/// <summary>The server reported a failure without saying why (the protocol has one generic code for many causes, such as a folder that is not empty).</summary>
	Failure,
}

/// <summary>
/// An SFTP operation failed on the server's side or on the way to it. Local file system problems (a full disk, a locked file) are not wrapped:
/// they surface as the usual <see cref="IOException"/> so that they can be told apart. Messages are safe to log and show: they never contain
/// credentials.
/// </summary>
public sealed class SftpOperationException : Exception
{
	public SftpOperationException(SftpFailureReason reason, string message, string? path = null, Exception? innerException = null)
		: base(message, innerException)
	{
		Reason = reason;
		Path = path;
	}

	public SftpFailureReason Reason { get; }

	/// <summary>The remote path that the operation was about, if there was one.</summary>
	public string? Path { get; }
}
