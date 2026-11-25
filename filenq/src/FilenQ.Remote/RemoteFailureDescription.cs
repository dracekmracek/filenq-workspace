// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.RemoteFiles;
using FilenQ.Sftp;

namespace FilenQ.Remote;

/// <summary>
/// What a person is told when a remote folder cannot be shown: a title and a message, and for a server whose key is not the one that was trusted, the
/// keys. Every text is safe to show, because it comes from the failures of this layer and of the SFTP library, which never hold a password, a passphrase
/// or key material. A failure that is not one of theirs is not explained with its own words (those are meant for programmers and may name internals); it is
/// reported in general terms, and what it was belongs in the log.
/// </summary>
/// <param name="Title">A short statement of what went wrong.</param>
/// <param name="Message">What happened and what can be done about it.</param>
/// <param name="Endpoint">For a failure of a server's key: the host and port the key belongs to.</param>
/// <param name="KeyVerdict">For a failure of a server's key: the key that was presented and the keys that were trusted.</param>
/// <param name="CanForgetHostKey">True when the trusted key can be forgotten (<see cref="RemoteConnector.ForgetHostKeyAsync"/>) so that the new key is asked about: the key has changed.</param>
/// <param name="CertificateVerdict">For a failure of a server's certificate: the certificate that was presented and the one that was trusted or pinned.</param>
/// <param name="CanForgetCertificate">True when the trusted certificate can be forgotten (<see cref="RemoteConnector.ForgetCertificateAsync"/>) so that the new certificate is asked about: the certificate has changed.</param>
public sealed record RemoteFailureDescription(string Title, string Message, HostEndpoint? Endpoint = null, HostKeyVerdict? KeyVerdict = null, bool CanForgetHostKey = false, CertificateVerdict? CertificateVerdict = null, bool CanForgetCertificate = false)
{
	/// <summary>Describes why a folder could not be opened or listed.</summary>
	public static RemoteFailureDescription Describe(Exception failure)
	{
		ArgumentNullException.ThrowIfNull(failure);

		return failure switch
		{
			RemoteConnectionException connection => FromConnection(connection),
			SftpOperationException operation => FromOperation(SftpFailures.Neutral(operation.Reason), operation.Message),
			RemoteFileException file => FromOperation(file.Reason, file.Message),
			_ => new RemoteFailureDescription("The folder cannot be shown", "Something went wrong while the folder was read. Try again; if it happens again, the log tells what it was."),
		};
	}

	/// <summary>
	/// Describes why a file could not be fetched to be edited, or why its changes could not be sent. The words are those of a file; the connection failures are the same as
	/// for a folder.
	/// </summary>
	public static RemoteFailureDescription DescribeFile(Exception failure)
	{
		ArgumentNullException.ThrowIfNull(failure);

		return failure switch
		{
			RemoteConnectionException connection => FromConnection(connection),
			SftpOperationException operation => FileFromOperation(SftpFailures.Neutral(operation.Reason), operation.Message),
			RemoteFileException file => FileFromOperation(file.Reason, file.Message),
			RemoteEditException edit => FileFromEdit(edit),
			_ => new RemoteFailureDescription("The file cannot be opened", "Something went wrong while the file was fetched or saved. Try again; if it happens again, the log tells what it was."),
		};
	}

	/// <summary>
	/// Describes why the permissions of an item could not be read or changed. The words are those of permissions; the connection failures are the same as for a folder.
	/// </summary>
	public static RemoteFailureDescription DescribePermissions(Exception failure)
	{
		ArgumentNullException.ThrowIfNull(failure);

		return failure switch
		{
			RemoteConnectionException connection => FromConnection(connection),
			SftpOperationException operation => PermissionsFromOperation(SftpFailures.Neutral(operation.Reason), operation.Message),
			RemoteFileException file => PermissionsFromOperation(file.Reason, file.Message),
			_ => new RemoteFailureDescription("The permissions cannot be shown or changed", "Something went wrong while the permissions were read or written. Try again; if it happens again, the log tells what it was."),
		};
	}

	/// <summary>
	/// Describes why a public key could not be put on a server. The words are those of keys and of the file that lists them; the connection failures are the same as for a folder.
	/// </summary>
	public static RemoteFailureDescription DescribeKeyInstall(Exception failure)
	{
		ArgumentNullException.ThrowIfNull(failure);

		return failure switch
		{
			RemoteConnectionException connection => FromConnection(connection),
			SftpOperationException operation => KeyInstallFromOperation(SftpFailures.Neutral(operation.Reason), operation.Message),
			RemoteFileException file => KeyInstallFromOperation(file.Reason, file.Message),
			_ => new RemoteFailureDescription("The key could not be installed", "Something went wrong while the key was put on the server. The file of keys on the server is either as it was or complete with the key; look at it before you try again. If it happens again, the log tells what it was."),
		};
	}

	/// <summary>
	/// Describes why a transfer of a file or a folder failed, for the line of the transfer list. The words are those of a transfer, and the connection failures are those of a folder, except that a server that
	/// was not trusted is asked about again by trying the transfer again. A failure on the side of this computer (a full disk, a locked file) is told in general terms: the words of the system name paths
	/// and internals that belong in the log.
	/// </summary>
	public static RemoteFailureDescription DescribeTransfer(Exception failure)
	{
		ArgumentNullException.ThrowIfNull(failure);

		return failure switch
		{
			RemoteConnectionException { Reason: RemoteConnectionFailure.HostKeyDeclined or RemoteConnectionFailure.CertificateDeclined } declined => FromConnection(declined) with { Message = declined.Message + " Try the transfer again to be asked once more." },
			RemoteConnectionException connection => FromConnection(connection),
			SftpOperationException operation => TransferFromOperation(SftpFailures.Neutral(operation.Reason), operation.Message),
			RemoteFileException file => TransferFromOperation(file.Reason, file.Message),
			UnauthorizedAccessException => new RemoteFailureDescription("This computer refused access", "A file or a folder on this computer could not be read or written: access was denied. Check the permissions of the folder and try again."),
			FileNotFoundException or DirectoryNotFoundException => new RemoteFailureDescription("The item on this computer was not found", "The file or folder that was to be sent, or the folder that the data was to go into, is not there any more."),
			IOException => new RemoteFailureDescription("A file on this computer could not be used", "A file or a folder on this computer could not be read or written. It may be in use by another program, or the disk may be full or no longer there. Check it and try again."),
			_ => new RemoteFailureDescription("The transfer failed", "Something went wrong while the data was moved. Try again; if it happens again, the log tells what it was."),
		};
	}

	/// <summary>
	/// Describes why a terminal could not be opened. The words are those of a terminal; the connection failures are the same as for a folder, except that a server
	/// that was not trusted is asked about again by connecting again, not by opening a folder.
	/// </summary>
	public static RemoteFailureDescription DescribeTerminal(Exception failure)
		=> DescribeConnecting(failure, "The terminal cannot be opened", "Something went wrong while the terminal was opened. Try again; if it happens again, the log tells what it was.");

	/// <summary>
	/// Describes why a connection through an SSH server (the forward of a database connection) could not be made. The words are those of the connection; a server that was
	/// not trusted is asked about again by connecting again, not by opening a folder.
	/// </summary>
	public static RemoteFailureDescription DescribeTunnel(Exception failure)
		=> DescribeConnecting(failure, "The connection through the server cannot be made", "Something went wrong while the connection through the SSH server was set up. Try again; if it happens again, the log tells what it was.");

	private static RemoteFailureDescription DescribeConnecting(Exception failure, string fallbackTitle, string fallbackMessage)
	{
		ArgumentNullException.ThrowIfNull(failure);

		return failure switch
		{
			RemoteConnectionException { Reason: RemoteConnectionFailure.HostKeyDeclined or RemoteConnectionFailure.CertificateDeclined } declined => FromConnection(declined) with { Message = declined.Message + " Connect again to be asked once more." },
			RemoteConnectionException connection => FromConnection(connection),
			_ => new RemoteFailureDescription(fallbackTitle, fallbackMessage),
		};
	}

	private static RemoteFailureDescription FromConnection(RemoteConnectionException failure)
	{
		string title = failure.Reason switch
		{
			RemoteConnectionFailure.InvalidProfile => "The connection is not set up correctly",
			RemoteConnectionFailure.NotSupported => "This kind of connection is not available yet",
			RemoteConnectionFailure.HostKeyDeclined => "The server was not trusted",
			RemoteConnectionFailure.HostKeyChanged => "The key of the server has changed",
			RemoteConnectionFailure.HostKeyPinMismatch => "The server does not match the pinned key",
			RemoteConnectionFailure.HostKeyStoreUnusable => "The list of trusted servers cannot be used",
			RemoteConnectionFailure.CertificateDeclined => "The certificate of the server was not trusted",
			RemoteConnectionFailure.CertificateChanged => "The certificate of the server has changed",
			RemoteConnectionFailure.CertificatePinMismatch => "The server does not match the pinned certificate",
			RemoteConnectionFailure.CertificateStoreUnusable => "The list of trusted certificates cannot be used",
			RemoteConnectionFailure.EncryptionNotAvailable => "The server does not offer encryption",
			RemoteConnectionFailure.SecretStoreFailed => "A saved password could not be read",
			RemoteConnectionFailure.AuthenticationFailed => "The server refused the login",
			RemoteConnectionFailure.KeyLoadFailed => "The private key could not be used",
			RemoteConnectionFailure.AgentUnavailable => "The SSH agent cannot be used",
			RemoteConnectionFailure.TooManyAttempts => "The server stopped asking for keys",
			RemoteConnectionFailure.ConnectTimeout => "The server did not answer in time",
			RemoteConnectionFailure.NoCommonAlgorithm => "No common encryption method",
			RemoteConnectionFailure.TerminalRefused => "The server did not open a terminal",
			RemoteConnectionFailure.TunnelFailed => "The connection through the server could not be set up",
			RemoteConnectionFailure.JumpHostFailed => "The server cannot be reached through the jump host",
			_ => "The server cannot be reached",
		};

		string message = failure.Reason switch
		{
			RemoteConnectionFailure.HostKeyDeclined => failure.Message + " Open the folder again to be asked once more.",
			RemoteConnectionFailure.HostKeyChanged => failure.Message + " This can be a server that was rebuilt, or somebody between you and the server. Ask the administrator for the new fingerprint before you trust it.",
			RemoteConnectionFailure.CertificateDeclined => failure.Message + " Open the folder again to be asked once more.",
			RemoteConnectionFailure.CertificateChanged => failure.Message + " This can be a server whose certificate was renewed or replaced, or somebody between you and the server. Ask the administrator for the new fingerprint before you trust it.",
			RemoteConnectionFailure.EncryptionNotAvailable => failure.Message + " A login can be set to use no encryption, but then the password and every file cross the network where anyone on the way can read and change them.",
			RemoteConnectionFailure.NoCommonAlgorithm => failure.Message + " The server may need an old algorithm that is switched off because it is weak.",
			RemoteConnectionFailure.TerminalRefused => failure.Message + " The login worked, so the server may allow files but no terminal for this user, or have no shell for it.",
			RemoteConnectionFailure.JumpHostFailed => failure.Message + " The login to the jump host worked.",
			RemoteConnectionFailure.TooManyAttempts => failure.Message + " Edit the login and name the key to use (the file of its public key), so that the agent offers that one only.",
			RemoteConnectionFailure.KeyLoadFailed => failure.Message + " The passphrase may be wrong, the file may be damaged or far too large to be a key, or the key may be one that FilenQ cannot read: an ECDSA key in the PEM format (BEGIN EC PRIVATE KEY) or in the PKCS#8 format. The command ssh-keygen -p -o -f, followed by the name of the file, writes a key again in the OpenSSH format, which can be read; it replaces the file, so make a copy first.",
			_ => failure.Message,
		};

		bool aboutKey = failure.Reason is RemoteConnectionFailure.HostKeyChanged or RemoteConnectionFailure.HostKeyPinMismatch or RemoteConnectionFailure.HostKeyDeclined;
		bool aboutCertificate = failure.Reason is RemoteConnectionFailure.CertificateChanged or RemoteConnectionFailure.CertificatePinMismatch or RemoteConnectionFailure.CertificateDeclined;

		return new RemoteFailureDescription(
			title,
			message,
			aboutKey || aboutCertificate ? failure.Endpoint : null,
			aboutKey ? failure.HostKeyVerdict : null,
			CanForgetHostKey: failure.Reason is RemoteConnectionFailure.HostKeyChanged && failure.Endpoint is not null,
			CertificateVerdict: aboutCertificate ? failure.CertificateVerdict : null,
			CanForgetCertificate: failure.Reason is RemoteConnectionFailure.CertificateChanged && failure.Endpoint is not null);
	}

	private static RemoteFailureDescription FromOperation(RemoteFailureReason reason, string text)
	{
		string title = reason switch
		{
			RemoteFailureReason.NotFound or RemoteFailureReason.NotADirectory => "The folder was not found",
			RemoteFailureReason.PermissionDenied => "Access denied",
			RemoteFailureReason.ConnectionLost => "The connection was lost",
			RemoteFailureReason.OperationTimedOut => "The server did not answer in time",
			RemoteFailureReason.Unsupported => "The server does not support this",
			_ => "The folder cannot be shown",
		};

		return new RemoteFailureDescription(title, text);
	}

	private static RemoteFailureDescription FileFromOperation(RemoteFailureReason reason, string text)
	{
		string title = reason switch
		{
			RemoteFailureReason.NotFound => "The file was not found",
			RemoteFailureReason.NotAFile or RemoteFailureReason.NotADirectory => "This is not a file that can be opened",
			RemoteFailureReason.PermissionDenied => "Access denied",
			RemoteFailureReason.AlreadyExists => "A file with this name exists already",
			RemoteFailureReason.Conflict => "The file changed on the server",
			RemoteFailureReason.ConnectionLost => "The connection was lost",
			RemoteFailureReason.OperationTimedOut => "The server did not answer in time",
			RemoteFailureReason.Unsupported => "The server does not support this",
			RemoteFailureReason.InsufficientStorage => "The server has no room for the file",
			_ => "The server could not do this",
		};

		return new RemoteFailureDescription(title, text);
	}

	private static RemoteFailureDescription TransferFromOperation(RemoteFailureReason reason, string text)
	{
		string title = reason switch
		{
			RemoteFailureReason.NotFound => "The item was not found",
			RemoteFailureReason.NotAFile => "This is not a file that can be transferred",
			RemoteFailureReason.NotADirectory => "A file is where a folder was expected",
			RemoteFailureReason.PermissionDenied => "Access denied",
			RemoteFailureReason.AlreadyExists => "An item with this name exists already",
			RemoteFailureReason.Conflict => "The file changed on the server",
			RemoteFailureReason.ConnectionLost => "The connection was lost",
			RemoteFailureReason.ConnectionFailed => "The server cannot be reached",
			RemoteFailureReason.LoginFailed => "The server refused the login",
			RemoteFailureReason.OperationTimedOut => "The server did not answer in time",
			RemoteFailureReason.ServiceUnavailable => "The server cannot take the request now",
			RemoteFailureReason.Unsupported => "The server does not support this",
			RemoteFailureReason.InsufficientStorage => "The server has no room for the data",
			RemoteFailureReason.FolderTooLarge => "The folder is too big for one transfer",
			_ => "The server could not do this",
		};

		return new RemoteFailureDescription(title, text);
	}

	private static RemoteFailureDescription PermissionsFromOperation(RemoteFailureReason reason, string text)
	{
		string title = reason switch
		{
			RemoteFailureReason.NotFound => "The item was not found",
			RemoteFailureReason.PermissionDenied => "Not allowed",
			RemoteFailureReason.ConnectionLost => "The connection was lost",
			RemoteFailureReason.OperationTimedOut => "The server did not answer in time",
			RemoteFailureReason.Unsupported => "The server does not support this",
			_ => "The server could not do this",
		};

		// The server's refusal is nearly always the same cause, and the generic words of the library do not say it.
		string message = reason is RemoteFailureReason.PermissionDenied
			? "The server did not let you do this. As a rule only the owner of an item, or an administrator, can change its permissions."
			: text;

		return new RemoteFailureDescription(title, message);
	}

	private static RemoteFailureDescription KeyInstallFromOperation(RemoteFailureReason reason, string text)
	{
		string title = reason switch
		{
			RemoteFailureReason.NotFound => "The home folder was not found",
			RemoteFailureReason.NotADirectory => "The home folder or .ssh is not a folder",
			RemoteFailureReason.NotAFile => "authorized_keys is not a file",
			RemoteFailureReason.PermissionDenied => "Not allowed",
			RemoteFailureReason.AlreadyExists or RemoteFailureReason.Conflict => "The file of keys keeps changing",
			RemoteFailureReason.ConnectionLost => "The connection was lost",
			RemoteFailureReason.OperationTimedOut => "The server did not answer in time",
			RemoteFailureReason.Unsupported => "The server does not support this",
			_ => "The server could not do this",
		};

		string message = reason switch
		{
			RemoteFailureReason.PermissionDenied => "The server did not let this account write the file of keys. The account needs to be allowed to write in its home folder and in the .ssh folder, and in the file if it exists.",
			RemoteFailureReason.AlreadyExists or RemoteFailureReason.Conflict => "Somebody else changed the file of keys on the server several times while the key was being added. Nothing was lost and nothing was overwritten. Try again in a moment.",
			_ => text,
		};

		return new RemoteFailureDescription(title, message);
	}

	private static RemoteFailureDescription FileFromEdit(RemoteEditException failure)
	{
		string title = failure.Reason switch
		{
			RemoteEditFailure.TooLarge => "The file is too large to open from a server",
			RemoteEditFailure.ChangedWhileDownloading => "The file changed while it was fetched",
			RemoteEditFailure.WorkingCopyKeepsChanging => "The copy on this computer keeps changing",
			RemoteEditFailure.FolderInUse => "The copy on this computer is in use",
			RemoteEditFailure.NotRecoverable => "The copy on this computer cannot be taken up again",
			RemoteEditFailure.AlreadyOpen => "The file is open already",
			RemoteEditFailure.NoVersion => "The server does not say enough about this file",
			_ => "The file cannot be opened",
		};

		return new RemoteFailureDescription(title, failure.Message);
	}
}
