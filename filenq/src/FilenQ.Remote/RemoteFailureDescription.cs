// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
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
public sealed record RemoteFailureDescription(string Title, string Message, HostEndpoint? Endpoint = null, HostKeyVerdict? KeyVerdict = null, bool CanForgetHostKey = false)
{
	/// <summary>Describes why a folder could not be opened or listed.</summary>
	public static RemoteFailureDescription Describe(Exception failure)
	{
		ArgumentNullException.ThrowIfNull(failure);

		return failure switch
		{
			RemoteConnectionException connection => FromConnection(connection),
			SftpOperationException operation => FromOperation(operation),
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
			SftpOperationException operation => FileFromOperation(operation),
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
			SftpOperationException operation => PermissionsFromOperation(operation),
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
			SftpOperationException operation => KeyInstallFromOperation(operation),
			_ => new RemoteFailureDescription("The key could not be installed", "Something went wrong while the key was put on the server. The file of keys on the server is either as it was or complete with the key; look at it before you try again. If it happens again, the log tells what it was."),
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
			RemoteConnectionException { Reason: RemoteFailureReason.HostKeyDeclined } declined => FromConnection(declined) with { Message = declined.Message + " Connect again to be asked once more." },
			RemoteConnectionException connection => FromConnection(connection),
			_ => new RemoteFailureDescription(fallbackTitle, fallbackMessage),
		};
	}

	private static RemoteFailureDescription FromConnection(RemoteConnectionException failure)
	{
		string title = failure.Reason switch
		{
			RemoteFailureReason.InvalidProfile => "The connection is not set up correctly",
			RemoteFailureReason.NotSupported => "This kind of connection is not available yet",
			RemoteFailureReason.HostKeyDeclined => "The server was not trusted",
			RemoteFailureReason.HostKeyChanged => "The key of the server has changed",
			RemoteFailureReason.HostKeyPinMismatch => "The server does not match the pinned key",
			RemoteFailureReason.HostKeyStoreUnusable => "The list of trusted servers cannot be used",
			RemoteFailureReason.SecretStoreFailed => "A saved password could not be read",
			RemoteFailureReason.AuthenticationFailed => "The server refused the login",
			RemoteFailureReason.KeyLoadFailed => "The private key could not be used",
			RemoteFailureReason.AgentUnavailable => "The SSH agent cannot be used",
			RemoteFailureReason.TooManyAttempts => "The server stopped asking for keys",
			RemoteFailureReason.ConnectTimeout => "The server did not answer in time",
			RemoteFailureReason.NoCommonAlgorithm => "No common encryption method",
			RemoteFailureReason.TerminalRefused => "The server did not open a terminal",
			RemoteFailureReason.TunnelFailed => "The connection through the server could not be set up",
			RemoteFailureReason.JumpHostFailed => "The server cannot be reached through the jump host",
			_ => "The server cannot be reached",
		};

		string message = failure.Reason switch
		{
			RemoteFailureReason.HostKeyDeclined => failure.Message + " Open the folder again to be asked once more.",
			RemoteFailureReason.HostKeyChanged => failure.Message + " This can be a server that was rebuilt, or somebody between you and the server. Ask the administrator for the new fingerprint before you trust it.",
			RemoteFailureReason.NoCommonAlgorithm => failure.Message + " The server may need an old algorithm that is switched off because it is weak.",
			RemoteFailureReason.TerminalRefused => failure.Message + " The login worked, so the server may allow files but no terminal for this user, or have no shell for it.",
			RemoteFailureReason.JumpHostFailed => failure.Message + " The login to the jump host worked.",
			RemoteFailureReason.TooManyAttempts => failure.Message + " Edit the login and name the key to use (the file of its public key), so that the agent offers that one only.",
			_ => failure.Message,
		};

		bool aboutKey = failure.Reason is RemoteFailureReason.HostKeyChanged or RemoteFailureReason.HostKeyPinMismatch or RemoteFailureReason.HostKeyDeclined;

		return new RemoteFailureDescription(
			title,
			message,
			aboutKey ? failure.Endpoint : null,
			aboutKey ? failure.HostKeyVerdict : null,
			CanForgetHostKey: failure.Reason is RemoteFailureReason.HostKeyChanged && failure.Endpoint is not null);
	}

	private static RemoteFailureDescription FromOperation(SftpOperationException failure)
	{
		string title = failure.Reason switch
		{
			SftpFailureReason.NotFound or SftpFailureReason.NotADirectory => "The folder was not found",
			SftpFailureReason.PermissionDenied => "Access denied",
			SftpFailureReason.ConnectionLost => "The connection was lost",
			SftpFailureReason.OperationTimedOut => "The server did not answer in time",
			SftpFailureReason.Unsupported => "The server does not support this",
			_ => "The folder cannot be shown",
		};

		return new RemoteFailureDescription(title, failure.Message);
	}

	private static RemoteFailureDescription FileFromOperation(SftpOperationException failure)
	{
		string title = failure.Reason switch
		{
			SftpFailureReason.NotFound => "The file was not found",
			SftpFailureReason.NotAFile or SftpFailureReason.NotADirectory => "This is not a file that can be opened",
			SftpFailureReason.PermissionDenied => "Access denied",
			SftpFailureReason.AlreadyExists => "A file with this name exists already",
			SftpFailureReason.Conflict => "The file changed on the server",
			SftpFailureReason.ConnectionLost => "The connection was lost",
			SftpFailureReason.OperationTimedOut => "The server did not answer in time",
			SftpFailureReason.Unsupported => "The server does not support this",
			_ => "The server could not do this",
		};

		return new RemoteFailureDescription(title, failure.Message);
	}

	private static RemoteFailureDescription PermissionsFromOperation(SftpOperationException failure)
	{
		string title = failure.Reason switch
		{
			SftpFailureReason.NotFound => "The item was not found",
			SftpFailureReason.PermissionDenied => "Not allowed",
			SftpFailureReason.ConnectionLost => "The connection was lost",
			SftpFailureReason.OperationTimedOut => "The server did not answer in time",
			SftpFailureReason.Unsupported => "The server does not support this",
			_ => "The server could not do this",
		};

		// The server's refusal is nearly always the same cause, and the generic words of the library do not say it.
		string message = failure.Reason is SftpFailureReason.PermissionDenied
			? "The server did not let you do this. As a rule only the owner of an item, or an administrator, can change its permissions."
			: failure.Message;

		return new RemoteFailureDescription(title, message);
	}

	private static RemoteFailureDescription KeyInstallFromOperation(SftpOperationException failure)
	{
		string title = failure.Reason switch
		{
			SftpFailureReason.NotFound => "The home folder was not found",
			SftpFailureReason.NotADirectory => "The home folder or .ssh is not a folder",
			SftpFailureReason.NotAFile => "authorized_keys is not a file",
			SftpFailureReason.PermissionDenied => "Not allowed",
			SftpFailureReason.AlreadyExists or SftpFailureReason.Conflict => "The file of keys keeps changing",
			SftpFailureReason.ConnectionLost => "The connection was lost",
			SftpFailureReason.OperationTimedOut => "The server did not answer in time",
			SftpFailureReason.Unsupported => "The server does not support this",
			_ => "The server could not do this",
		};

		string message = failure.Reason switch
		{
			SftpFailureReason.PermissionDenied => "The server did not let this account write the file of keys. The account needs to be allowed to write in its home folder and in the .ssh folder, and in the file if it exists.",
			SftpFailureReason.AlreadyExists or SftpFailureReason.Conflict => "Somebody else changed the file of keys on the server several times while the key was being added. Nothing was lost and nothing was overwritten. Try again in a moment.",
			_ => failure.Message,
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
			_ => "The file cannot be opened",
		};

		return new RemoteFailureDescription(title, failure.Message);
	}
}
