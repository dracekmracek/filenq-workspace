// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Sql.PostgreSql;

/// <summary>Why a PostgreSQL operation failed, in terms an application can act on.</summary>
public enum PostgreSqlFailureReason
{
	/// <summary>The TCP connection could not be made, was refused, or was closed unexpectedly (including a destination an SSH tunnel could not reach).</summary>
	ConnectionFailed,

	/// <summary>The server's TLS certificate failed verification (untrusted authority, wrong name, expired) or the TLS handshake failed.</summary>
	TlsVerificationFailed,

	/// <summary>The server rejected the user name or password.</summary>
	AuthenticationFailed,

	/// <summary>The operation exceeded its connect or command timeout.</summary>
	Timeout,

	/// <summary>The server executed the request and reported an error, for example a syntax error or a permission problem. <see cref="PostgreSqlException.SqlState"/> identifies it.</summary>
	ServerError,

	/// <summary>
	/// The connection that a session keeps for itself (<see cref="PostgreSqlConnectionOptions.DedicatedConnection"/>) was lost: the server closed it, the network dropped it, or it was
	/// stopped. The session cannot run anything any more, and a transaction that was open on it is gone, because the server rolls back what was not committed when a connection
	/// ends. <see cref="PostgreSqlException.SqlState"/> is what the server said when it closed the connection, if it said.
	/// </summary>
	ConnectionLost,
}

/// <summary>
/// A failure of a PostgreSQL operation. The message never contains the password or a connection string.
/// <see cref="PostgreSqlFailureReason.ServerError"/> carries the server's own message text, which can quote the user's SQL.
/// <see cref="PostgreSqlFailureReason.ConnectionLost"/> carries what the server said when it closed the connection (the text of a FATAL error, which names the cause and does not quote
/// SQL), in words that are meant to be shown as they are.
/// </summary>
public sealed class PostgreSqlException : Exception
{
	public PostgreSqlException(PostgreSqlFailureReason reason, string message, string? sqlState = null, Exception? innerException = null)
		: base(message, innerException)
	{
		Reason = reason;
		SqlState = sqlState;
	}

	public PostgreSqlFailureReason Reason { get; }

	/// <summary>The five-character SQLSTATE reported by the server, if the failure came from the server.</summary>
	public string? SqlState { get; }
}
