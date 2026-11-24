// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote;
using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases;

/// <summary>
/// What a person is told when a database cannot be connected or a statement fails: a title and a message. A failure of this layer or of the PostgreSQL library
/// is explained with its own words, which never hold a password, a connection string or key material; a failure that is not one of theirs is not (its words are meant
/// for programmers and may name internals), and is reported in general terms, so that what it was belongs in the log.
/// </summary>
/// <param name="Title">A short statement of what went wrong.</param>
/// <param name="Message">What happened and what can be done about it.</param>
/// <param name="Tunnel">For a failure of the SSH connection that the database is reached through: what the person is told about it, including the keys when the server's key was the matter.</param>
public sealed record DatabaseFailureDescription(string Title, string Message, RemoteFailureDescription? Tunnel = null)
{
	/// <summary>What a person is told about a transaction that was open when its connection was lost: it is gone, and nothing of it was kept.</summary>
	private const string TransactionGone = " The transaction that was open is gone with it: the server rolls back what was not committed as soon as it notices that the connection has ended.";

	/// <summary>Describes why a database could not be connected.</summary>
	public static DatabaseFailureDescription Describe(Exception failure)
	{
		ArgumentNullException.ThrowIfNull(failure);

		if (failure is not DatabaseConnectionException connection)
			return new DatabaseFailureDescription("The database cannot be connected", "Something went wrong while the database was connected. Try again; if it happens again, the log tells what it was.");

		if (connection is { Reason: DatabaseFailureReason.TunnelFailed, TunnelFailure: { } tunnel })
		{
			RemoteFailureDescription remote = RemoteFailureDescription.DescribeTunnel(tunnel);

			return new DatabaseFailureDescription(remote.Title, remote.Message, remote);
		}

		string title = connection.Reason switch
		{
			DatabaseFailureReason.InvalidProfile => "The database is not set up correctly",
			DatabaseFailureReason.TunnelFailed => "The connection through the server could not be set up",
			DatabaseFailureReason.SecretStoreFailed => "A saved password could not be read",
			DatabaseFailureReason.RootCertificateUnusable => "The file with the certificate authority cannot be used",
			DatabaseFailureReason.TlsVerificationFailed => "The server could not prove who it is",
			DatabaseFailureReason.AuthenticationFailed => "The server refused the login",
			DatabaseFailureReason.ConnectTimeout => "The server did not answer in time",
			DatabaseFailureReason.ServerError => "The database server reported an error",
			_ => "The database cannot be reached",
		};

		return new DatabaseFailureDescription(title, connection.Message);
	}

	/// <summary>Describes a connection that was lost for good, with what the connection said about it.</summary>
	/// <param name="detail">What the connection said about its loss.</param>
	/// <param name="transactionWasOpen">A transaction was open: the person is told that it is gone.</param>
	public static DatabaseFailureDescription DescribeLost(string detail, bool transactionWasOpen = false)
	{
		ArgumentNullException.ThrowIfNull(detail);

		return new DatabaseFailureDescription("The connection was lost", $"{detail}{(transactionWasOpen ? TransactionGone : string.Empty)} Connect again to go on.");
	}

	/// <summary>Describes a connection that was lost while a statement ran: the statement may or may not have been carried out, and the person must not assume either.</summary>
	/// <param name="detail">What the connection said about its loss.</param>
	/// <param name="transactionWasOpen">A transaction was open: the person is told that it is gone.</param>
	public static DatabaseFailureDescription DescribeLostDuringStatement(string detail, bool transactionWasOpen = false)
	{
		ArgumentNullException.ThrowIfNull(detail);

		return new DatabaseFailureDescription(
			"The connection was lost",
			$"{detail} The statement may or may not have been carried out. Before it is run again, look at the data if it changes any.{(transactionWasOpen ? TransactionGone : string.Empty)} Connect again to go on.");
	}

	/// <summary>
	/// Describes why the catalog of a database could not be read. The request only reads, so unlike a statement it never says that something may have been carried out. A failure of
	/// the server is its own text, which can name the relation; every other failure of the library is told in the words of this layer, never in the message of the library.
	/// </summary>
	public static DatabaseFailureDescription DescribeCatalog(Exception failure)
		=> DescribeRead(failure, "The objects could not be read", "Something went wrong while the objects of the database were read. Try again; if it happens again, the log tells what it was.");

	/// <summary>
	/// Describes why a page of the rows of a table could not be read. The request only reads, so like the catalog it never says that something may have been carried out, and it is told in
	/// the same words: a failure of the server is its own text, which can name the table and the missing privilege; every other failure of the library is told in the words of this layer.
	/// </summary>
	public static DatabaseFailureDescription DescribeTablePage(Exception failure)
		=> DescribeRead(failure, "The rows could not be read", "Something went wrong while the rows of the table were read. Try again; if it happens again, the log tells what it was.");

	/// <summary>
	/// Describes why the rows of a table or a statement could not be read for an export. Like a page of a table the request only reads, so it is told in the same words: a failure of the server is
	/// its own text, which can name the table and the missing privilege; every other failure of the library is told in the words of this layer.
	/// </summary>
	public static DatabaseFailureDescription DescribeExport(Exception failure)
		=> DescribeRead(failure, "The rows could not be exported", "Something went wrong while the rows were read for the export. Try again; if it happens again, the log tells what it was.");

	private static DatabaseFailureDescription DescribeRead(Exception failure, string otherTitle, string otherMessage)
	{
		ArgumentNullException.ThrowIfNull(failure);

		return failure switch
		{
			PostgreSqlException { Reason: PostgreSqlFailureReason.ServerError } server => new DatabaseFailureDescription(
				"The database rejected the request",
				server.SqlState is { Length: > 0 } state ? $"{server.Message} (SQLSTATE {state})" : server.Message),
			PostgreSqlException { Reason: PostgreSqlFailureReason.Timeout } => new DatabaseFailureDescription(
				"The server did not answer in time",
				"The server did not finish within the time limit, and the request was stopped. Try again when the server is less busy."),
			PostgreSqlException { Reason: PostgreSqlFailureReason.AuthenticationFailed } => new DatabaseFailureDescription(
				"The server refused the login",
				"The connection to the database was closed and the server did not accept the login when it was opened again. Connect again."),
			PostgreSqlException { Reason: PostgreSqlFailureReason.TlsVerificationFailed } => new DatabaseFailureDescription(
				"The server could not prove who it is",
				"The connection to the database was closed and the certificate of the server was not accepted when it was opened again. Nothing was sent. Connect again."),
			PostgreSqlException { Reason: PostgreSqlFailureReason.ConnectionFailed } => new DatabaseFailureDescription(
				"The database cannot be reached",
				"The connection to the database failed or was closed by the other side. Try again; if it keeps happening, the administrator of the server can tell why."),
			_ => new DatabaseFailureDescription(otherTitle, otherMessage),
		};
	}

	/// <summary>
	/// Describes why a statement failed. A failure of the server is its own text, because it is about the person's statement and the person needs it; a lost connection says
	/// that a statement that changes data may or may not have been applied, because that is the one thing the person must not assume.
	/// </summary>
	public static DatabaseFailureDescription DescribeStatement(Exception failure)
	{
		ArgumentNullException.ThrowIfNull(failure);

		return failure switch
		{
			PostgreSqlException { Reason: PostgreSqlFailureReason.ServerError } server => new DatabaseFailureDescription(
				"The database rejected the statement",
				server.SqlState is { Length: > 0 } state ? $"{server.Message} (SQLSTATE {state})" : server.Message),
			PostgreSqlException { Reason: PostgreSqlFailureReason.Timeout } => new DatabaseFailureDescription(
				"The statement took too long",
				"The server did not finish within the time limit, and the statement was stopped. Narrow it down, or ask the administrator whether the query can be made cheaper."),
			PostgreSqlException { Reason: PostgreSqlFailureReason.AuthenticationFailed } => new DatabaseFailureDescription(
				"The server refused the login",
				"The connection to the database was closed and the server did not accept the login when it was opened again. Connect again."),
			PostgreSqlException { Reason: PostgreSqlFailureReason.TlsVerificationFailed } => new DatabaseFailureDescription(
				"The server could not prove who it is",
				"The connection to the database was closed and the certificate of the server was not accepted when it was opened again. Nothing was sent. Connect again."),
			PostgreSqlException { Reason: PostgreSqlFailureReason.ConnectionLost } lost => DescribeLostDuringStatement(lost.Message),
			PostgreSqlException => new DatabaseFailureDescription(
				"The connection to the database was lost",
				"The statement may or may not have been carried out. Before it is run again, look at the data if it changes any."),
			_ => new DatabaseFailureDescription("The statement could not be run", "Something went wrong while the statement was run. Try again; if it happens again, the log tells what it was."),
		};
	}
}
