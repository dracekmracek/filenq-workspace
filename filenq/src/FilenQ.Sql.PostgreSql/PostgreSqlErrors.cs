// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net.Sockets;
using System.Security.Authentication;
using Npgsql;

namespace FilenQ.Sql.PostgreSql;

internal static class PostgreSqlErrors
{
	/// <summary>Translates a driver exception into a <see cref="PostgreSqlException"/>, or returns <see langword="null"/> for exceptions that are not database failures (programming errors, cancellation).</summary>
	public static PostgreSqlException? Map(Exception exception)
	{
		switch (exception)
		{
			case PostgreSqlException already:
				return already;

			case PostgresException { SqlState: PostgresErrorCodes.InvalidPassword or PostgresErrorCodes.InvalidAuthorizationSpecification } auth:
				return new PostgreSqlException(PostgreSqlFailureReason.AuthenticationFailed, "The server rejected the user name or password.", auth.SqlState, auth);

			case PostgresException server:
				return new PostgreSqlException(PostgreSqlFailureReason.ServerError, server.MessageText, server.SqlState, server);

			// Npgsql wraps any failure while negotiating TLS in "Exception while performing SSL handshake". Certificate
			// verification failures surface as AuthenticationException; a connection that dies mid-handshake does not.
			case NpgsqlException { InnerException: AuthenticationException } tls:
				return new PostgreSqlException(PostgreSqlFailureReason.TlsVerificationFailed, "The server's TLS certificate could not be verified, or the TLS handshake failed.", innerException: tls);

			case NpgsqlException { InnerException: TimeoutException } timeout:
				return new PostgreSqlException(PostgreSqlFailureReason.Timeout, "The operation timed out.", innerException: timeout);

			case TimeoutException:
				return new PostgreSqlException(PostgreSqlFailureReason.Timeout, "The operation timed out.", innerException: exception);

			case NpgsqlException or SocketException or IOException:
				return new PostgreSqlException(PostgreSqlFailureReason.ConnectionFailed, "The connection to the database failed or was closed by the other side.", innerException: exception);

			default:
				return null;
		}
	}
}
