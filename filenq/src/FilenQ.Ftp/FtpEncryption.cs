// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Ftp;

/// <summary>How the connection to an FTP server is protected. There is no mode that tries TLS and goes on without it when the server does not offer it.</summary>
public enum FtpEncryption
{
	/// <summary>
	/// FTPS as RFC 4217 describes it, usually on port 21: the connection starts in the clear, TLS is requested before anything secret is sent, and the
	/// data connections are encrypted as well. A server that does not offer TLS is refused (<see cref="FtpFailureReason.EncryptionNotAvailable"/>) and
	/// the user name and the password are not sent.
	/// </summary>
	Explicit = 0,

	/// <summary>FTPS that is encrypted from the first byte, usually on port 990. The data connections are encrypted as well.</summary>
	Implicit = 1,

	/// <summary>
	/// No encryption at all. The password, every name and every byte of every file cross the network where anyone on the way can read and change
	/// them. It exists for servers that cannot do better; an application must say so to the user and never choose it on its own.
	/// </summary>
	None = 2,
}
