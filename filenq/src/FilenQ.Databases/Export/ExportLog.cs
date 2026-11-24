// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Microsoft.Extensions.Logging;

namespace FilenQ.Databases.Export;

/// <summary>
/// Log messages of an export. Never logged: the path or the name of a file, the name of a schema, a table or a column, SQL text, a value, what the server says in its error messages. What was
/// exported (a table or a statement), how it ended, how many rows and bytes were written, how many values were guarded, how long it took and, for a failure of the file system, the type of
/// the exception and the error number are.
/// </summary>
internal static partial class ExportLog
{
	[LoggerMessage(EventId = 521, Level = LogLevel.Information, Message = "An export of a {Source} started.")]
	public static partial void Started(ILogger logger, ExportSourceKind source);

	[LoggerMessage(EventId = 522, Level = LogLevel.Information, Message = "An export of a {Source} ended: {Outcome}, {Rows} row(s), {Bytes} byte(s), {GuardedCells} value(s) guarded, {ElapsedMilliseconds} ms.")]
	public static partial void Ended(ILogger logger, ExportSourceKind source, ExportOutcome outcome, long rows, long bytes, long guardedCells, long elapsedMilliseconds);

	[LoggerMessage(EventId = 523, Level = LogLevel.Warning, Message = "An export of a {Source} failed: {Kind}.")]
	public static partial void Failed(ILogger logger, ExportSourceKind source, ExportFailureKind kind);

	[LoggerMessage(EventId = 524, Level = LogLevel.Warning, Message = "The file system failed an export with {ErrorType}, error number {ErrorNumber}.")]
	public static partial void FileFailed(ILogger logger, Type errorType, int errorNumber);

	[LoggerMessage(EventId = 525, Level = LogLevel.Error, Message = "{What} failed with {ErrorType}; the details are not logged.")]
	public static partial void Unexpected(ILogger logger, string what, Type errorType);

	[LoggerMessage(EventId = 526, Level = LogLevel.Warning, Message = "An export was asked for and not started: {Kind}.")]
	public static partial void Rejected(ILogger logger, ExportFailureKind kind);
}
