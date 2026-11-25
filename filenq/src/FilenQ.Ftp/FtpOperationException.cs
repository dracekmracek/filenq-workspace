// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Ftp;

public enum FtpFailureReason
{
	/// <summary>The path does not exist.</summary>
	NotFound,

	/// <summary>The server refused access to the path.</summary>
	PermissionDenied,

	/// <summary>The target exists and the operation was asked not to replace it, or it is a folder where a file was to be written.</summary>
	AlreadyExists,

	/// <summary>The path is a folder, or a link that leads to no file, where a regular file is needed.</summary>
	NotAFile,

	/// <summary>The path is a file where a folder is needed.</summary>
	NotADirectory,

	/// <summary>The connection is gone. The session cannot be used again; open a new one.</summary>
	ConnectionLost,

	/// <summary>The server did not answer in time. See <see cref="FtpOptions.OperationTimeout"/>.</summary>
	OperationTimedOut,

	/// <summary>The remote file is not the version the caller expected: somebody changed it in the meantime.</summary>
	Conflict,

	/// <summary>The server does not support what was asked.</summary>
	Unsupported,

	/// <summary>
	/// The connection was to be encrypted and could not be: the server does not offer TLS, or it refused to encrypt the data connections. Nothing secret was sent
	/// (with explicit TLS the user name and the password follow the encryption, and the data connections are asked for before any transfer).
	/// </summary>
	EncryptionNotAvailable,

	/// <summary>The certificate of the server was not accepted. The exception is an <see cref="FtpCertificateException"/> and says why and whose certificate it was.</summary>
	CertificateNotTrusted,

	/// <summary>The server refused the user name or the password (reply 530).</summary>
	LoginFailed,

	/// <summary>The server does not take the connection now: it has too many users, it is closing, or it asks to try later (a reply of 421 or another temporary one).</summary>
	ServiceUnavailable,

	/// <summary>No connection to the server could be made (no route, refused, no answer). Raised by <see cref="FtpSession.ConnectAsync"/> only; a connection that was lost later is <see cref="ConnectionLost"/>.</summary>
	ConnectionFailed,

	/// <summary>A folder holds more entries than <see cref="FtpOptions.MaxEntriesPerFolder"/> allows to be listed, or a folder tree is deeper or bigger than a folder operation takes.</summary>
	FolderTooLarge,

	/// <summary>The server has no room for the data: its disk is full or the quota of the account is used up (a reply of 452 or 552).</summary>
	InsufficientStorage,

	/// <summary>The server reported a failure without saying why, or one that has no better name here.</summary>
	Failure,
}

/// <summary>
/// An FTP operation failed on the server's side or on the way to it. Local file system problems (a full disk, a locked file) are not wrapped: they surface as
/// the usual <see cref="IOException"/> so that they can be told apart. Messages are safe to log and show: they may name the server, never a
/// path, a credential or what the server wrote (the path is in <see cref="Path"/>, the code in <see cref="ReplyCode"/>). The server's own words are in <see cref="ServerMessage"/>, cleaned of control characters and cut short, for
/// a screen that shows them and for nothing that logs them (a server can write anything, a user name or a path among it).
/// </summary>
public class FtpOperationException : Exception
{
	/// <summary>The most characters of what a server wrote that <see cref="ServerMessage"/> keeps.</summary>
	public const int MaxServerMessageLength = 200;

	public FtpOperationException(FtpFailureReason reason, string message, string? path = null, Exception? innerException = null, int? replyCode = null, string? serverMessage = null)
		: base(message, innerException)
	{
		Reason = reason;
		Path = path;
		ReplyCode = replyCode;
		ServerMessage = serverMessage;
	}

	public FtpFailureReason Reason { get; }

	/// <summary>The remote path that the operation was about, if there was one.</summary>
	public string? Path { get; }

	/// <summary>The three-digit reply code of the server that caused the failure, when there was one.</summary>
	public int? ReplyCode { get; }

	/// <summary>What the server wrote with the reply code, without control characters and at most <see cref="MaxServerMessageLength"/> characters long. Untrusted text.</summary>
	public string? ServerMessage { get; }
}

/// <summary>
/// The certificate of the server was refused, and with it the connection. Nothing was sent that needs protection: the check comes before the user name
/// and the password. What the person is shown comes from <see cref="Certificate"/> and <see cref="Problems"/>; to go on after a decision, the fingerprint is
/// added to <see cref="FtpConnectionOptions.TrustedCertificateFingerprints"/> and the connection is made again. The library never does that by itself.
/// </summary>
public sealed class FtpCertificateException : FtpOperationException
{
	public FtpCertificateException(FtpCertificateInfo? certificate, FtpCertificateProblems problems, string message, Exception? innerException = null)
		: base(FtpFailureReason.CertificateNotTrusted, message, null, innerException)
	{
		Certificate = certificate;
		Problems = problems;
	}

	/// <summary>The certificate that was refused, or <see langword="null"/> when the server presented none.</summary>
	public FtpCertificateInfo? Certificate { get; }

	public FtpCertificateProblems Problems { get; }
}
