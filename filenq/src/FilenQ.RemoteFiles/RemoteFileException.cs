// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.RemoteFiles;

/// <summary>Why an operation on a server failed, in words that every protocol shares and that a screen can choose its text by.</summary>
public enum RemoteFailureReason
{
	/// <summary>The path does not exist.</summary>
	NotFound,

	/// <summary>The server refused access to the path.</summary>
	PermissionDenied,

	/// <summary>The target exists and the operation was asked not to replace it, or it is a folder where a file was to be written.</summary>
	AlreadyExists,

	/// <summary>The path is a folder, a special file or a link that leads to no file where a regular file is needed.</summary>
	NotAFile,

	/// <summary>The path is a file where a folder is needed.</summary>
	NotADirectory,

	/// <summary>The connection is gone. The session cannot be used again; open a new one.</summary>
	ConnectionLost,

	/// <summary>The server did not answer in time.</summary>
	OperationTimedOut,

	/// <summary>The remote file is not the version the caller expected: somebody changed it in the meantime.</summary>
	Conflict,

	/// <summary>The server does not support what was asked.</summary>
	Unsupported,

	/// <summary>The connection was to be encrypted and could not be. Nothing secret was sent.</summary>
	EncryptionNotAvailable,

	/// <summary>The certificate of the server was not accepted.</summary>
	CertificateNotTrusted,

	/// <summary>The server refused the user name or the password.</summary>
	LoginFailed,

	/// <summary>The server does not take the request now: too many users, closing, or an invitation to try later.</summary>
	ServiceUnavailable,

	/// <summary>No connection to the server could be made.</summary>
	ConnectionFailed,

	/// <summary>A folder holds more entries than a listing takes, or a tree is deeper or bigger than an operation on a tree takes.</summary>
	FolderTooLarge,

	/// <summary>The server has no room for the data: its disk is full or the quota of the account is used up.</summary>
	InsufficientStorage,

	/// <summary>The server reported a failure without saying why, or one that has no better name here.</summary>
	Failure,
}

/// <summary>
/// An operation on a server failed on the server's side or on the way to it. The protocol's own exception is the <see cref="Exception.InnerException"/>. Local file system problems (a full disk, a
/// locked file) are not wrapped: they surface as the usual <see cref="IOException"/> so that they can be told apart. The message is that of the protocol's exception and is safe to log and show:
/// it holds no credential. The path is in <see cref="Path"/> and what the server wrote is in <see cref="ServerMessage"/>, for a screen and for nothing that logs them.
/// </summary>
public sealed class RemoteFileException : Exception
{
	public RemoteFileException(RemoteFailureReason reason, string message, string? path = null, Exception? innerException = null, int? replyCode = null, string? serverMessage = null)
		: base(message, innerException)
	{
		Reason = reason;
		Path = path;
		ReplyCode = replyCode;
		ServerMessage = serverMessage;
	}

	public RemoteFailureReason Reason { get; }

	/// <summary>The remote path that the operation was about, if there was one.</summary>
	public string? Path { get; }

	/// <summary>The code of the server's reply that caused the failure, for a protocol that has them.</summary>
	public int? ReplyCode { get; }

	/// <summary>What the server wrote with the reply, cleaned and cut short by the protocol's library. Untrusted text.</summary>
	public string? ServerMessage { get; }
}
