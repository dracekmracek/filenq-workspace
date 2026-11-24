// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Microsoft.Extensions.Logging;

namespace FilenQ.Sql.PostgreSql;

/// <summary>
/// Log messages. Never logged: passwords, connection strings, SQL text, parameter values and server error messages,
/// all of which can contain secrets or user data. Only identifiers, counts and SQLSTATE codes are recorded.
/// </summary>
internal static partial class PostgreSqlLog
{
	[LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "PostgreSQL session created for {Target} (TLS verify-full, writes allowed: {WritesAllowed})")]
	public static partial void SessionCreated(ILogger logger, PostgreSqlConnectionOptions target, bool writesAllowed);

	[LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "PostgreSQL connection established to {Target} (server {ServerVersion}, TLS {TlsProtocol})")]
	public static partial void Connected(ILogger logger, PostgreSqlConnectionOptions target, string serverVersion, string? tlsProtocol);

	[LoggerMessage(EventId = 3, Level = LogLevel.Debug, Message = "Query finished: {ResultSets} result set(s), {Rows} row(s) kept, truncated: {Truncated}, {ElapsedMilliseconds} ms")]
	public static partial void QueryFinished(ILogger logger, int resultSets, long rows, bool truncated, long elapsedMilliseconds);

	[LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "PostgreSQL operation failed: {Reason}, SQLSTATE {SqlState}")]
	public static partial void OperationFailed(ILogger logger, PostgreSqlFailureReason reason, string? sqlState);

	[LoggerMessage(EventId = 5, Level = LogLevel.Debug, Message = "Row limit reached; canceling the rest of the query instead of downloading it")]
	public static partial void TruncatedAndCanceled(ILogger logger);

	[LoggerMessage(EventId = 6, Level = LogLevel.Information, Message = "PostgreSQL session closed")]
	public static partial void SessionClosed(ILogger logger);

	/// <summary>Raised after the reader is open and before its first row is read. Tests rely on this exact position and on the event name.</summary>
	[LoggerMessage(EventId = 7, Level = LogLevel.Debug, Message = "Reading result set {Index}")]
	public static partial void ReadingResultSet(ILogger logger, int index);

	[LoggerMessage(EventId = 8, Level = LogLevel.Debug, Message = "The transaction of the session is now {State}")]
	public static partial void TransactionChanged(ILogger logger, PostgreSqlTransactionState state);

	[LoggerMessage(EventId = 9, Level = LogLevel.Warning, Message = "The connection of the session was lost (a transaction was open: {HadTransaction}); the session refuses every request from now on")]
	public static partial void ConnectionLost(ILogger logger, bool hadTransaction);

	[LoggerMessage(EventId = 10, Level = LogLevel.Warning, Message = "The server could not be asked where the transaction stands ({ErrorType}); it is taken to be failed, so that a rollback is what is offered")]
	public static partial void TransactionUnknown(ILogger logger, Type errorType);

	[LoggerMessage(EventId = 11, Level = LogLevel.Information, Message = "The session was closed while a transaction was open; the server rolls it back")]
	public static partial void ClosedInTransaction(ILogger logger);

	/// <summary>What was read from the catalog, never the names of what was found.</summary>
	[LoggerMessage(EventId = 12, Level = LogLevel.Debug, Message = "Catalog read: {What}, {ElapsedMilliseconds} ms")]
	public static partial void CatalogRead(ILogger logger, string what, long elapsedMilliseconds);

	/// <summary>What was streamed and how many rows the caller read, never a name or a value.</summary>
	[LoggerMessage(EventId = 13, Level = LogLevel.Debug, Message = "Rows streamed: {What}, {Rows} row(s) read, {ElapsedMilliseconds} ms")]
	public static partial void RowsStreamed(ILogger logger, string what, long rows, long elapsedMilliseconds);
}
