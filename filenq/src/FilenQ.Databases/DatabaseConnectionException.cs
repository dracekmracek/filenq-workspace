// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote;

namespace FilenQ.Databases;

/// <summary>Why a connection to a database could not be made. What a person does about it differs for every one of them.</summary>
public enum DatabaseFailureReason
{
	/// <summary>What was asked for cannot be connected as it is: the endpoint does not belong to the profile, it names no user, or the SSH login that it is forwarded through is gone or is not an SSH login.</summary>
	InvalidProfile,

	/// <summary>The forward through the SSH server could not be made. <see cref="DatabaseConnectionException.TunnelFailure"/> says why, in the words of every other SSH connection.</summary>
	TunnelFailed,

	/// <summary>A saved password could not be read from the secret store.</summary>
	SecretStoreFailed,

	/// <summary>The file with the certificate authority that the endpoint names is missing, unreadable, too large or not a PEM file with certificates. Nothing was connected.</summary>
	RootCertificateUnusable,

	/// <summary>The server could not prove who it is: its certificate is not signed by a trusted authority, is not valid for the name that is checked, or has expired. No password was sent.</summary>
	TlsVerificationFailed,

	/// <summary>The server refused the user name or the password, or none was supplied after the allowed number of tries.</summary>
	AuthenticationFailed,

	/// <summary>The server could not be reached, closed the connection, or (through a forward) could not be reached from the SSH server.</summary>
	ConnectionFailed,

	/// <summary>The server did not answer in time.</summary>
	ConnectTimeout,

	/// <summary>The server answered with an error, for example that the database does not exist or that it has no more connections to give. <see cref="DatabaseConnectionException.SqlState"/> identifies it.</summary>
	ServerError,
}

/// <summary>
/// A connection to a database could not be made. The message is safe to show and to log: it never holds a password, a connection string or key
/// material. A person who cancels a question gets an <see cref="OperationCanceledException"/> instead, not this.
/// </summary>
public sealed class DatabaseConnectionException : Exception
{
	public DatabaseConnectionException(DatabaseFailureReason reason, string message, string? sqlState = null, Exception? innerException = null)
		: base(message, innerException)
	{
		Reason = reason;
		SqlState = sqlState;
	}

	public DatabaseFailureReason Reason { get; }

	/// <summary>The five-character SQLSTATE that the server reported, when the failure came from the server's answer.</summary>
	public string? SqlState { get; }

	/// <summary>For <see cref="DatabaseFailureReason.TunnelFailed"/>: the failure of the SSH connection, with its reason and the host key that was refused, when that was why.</summary>
	public RemoteConnectionException? TunnelFailure
		=> InnerException as RemoteConnectionException;
}
