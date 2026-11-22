// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Sql.PostgreSql;
using Microsoft.Extensions.Logging;

namespace FilenQ.Databases;

/// <summary>
/// Log messages of a SQL window's logic. Never logged: SQL text, what a statement returned, what the server says in its error messages, passwords. Counts, durations,
/// outcomes and reasons are.
/// </summary>
internal static partial class SqlWorkbenchLog
{
	[LoggerMessage(EventId = 510, Level = LogLevel.Information, Message = "Statement {Number} started ({Characters} characters, writes allowed: {WritesAllowed}).")]
	public static partial void RunStarted(ILogger logger, long number, int characters, bool writesAllowed);

	[LoggerMessage(EventId = 511, Level = LogLevel.Information, Message = "Statement {Number} finished: {Outcome}, {ResultSets} result set(s), {ElapsedMilliseconds} ms.")]
	public static partial void RunFinished(ILogger logger, long number, SqlRunOutcome outcome, int resultSets, long elapsedMilliseconds);

	[LoggerMessage(EventId = 512, Level = LogLevel.Information, Message = "A statement was not run: {Reason}.")]
	public static partial void RunRejected(ILogger logger, SqlRejection reason);

	[LoggerMessage(EventId = 513, Level = LogLevel.Information, Message = "The person asked to cancel while the window was {State}.")]
	public static partial void CancelRequested(ILogger logger, SqlWorkbenchState state);

	[LoggerMessage(EventId = 514, Level = LogLevel.Information, Message = "Connecting ended: {Outcome}.")]
	public static partial void ConnectEnded(ILogger logger, SqlConnectOutcome outcome);

	[LoggerMessage(EventId = 515, Level = LogLevel.Error, Message = "{What} failed with {ErrorType}; the details are not logged.")]
	public static partial void Unexpected(ILogger logger, string what, Type errorType);

	[LoggerMessage(EventId = 516, Level = LogLevel.Information, Message = "The transaction of the window is now {State}.")]
	public static partial void TransactionChanged(ILogger logger, PostgreSqlTransactionState state);
}
