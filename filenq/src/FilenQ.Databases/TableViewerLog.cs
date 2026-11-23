// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Microsoft.Extensions.Logging;

namespace FilenQ.Databases;

/// <summary>
/// Log messages of a table viewer. Never logged: the name of a schema, a table or a column, a value, what the server says in its error messages. How a request ended, how many rows it
/// returned, whether more follow and how long it took are.
/// </summary>
internal static partial class TableViewerLog
{
	[LoggerMessage(EventId = 519, Level = LogLevel.Debug, Message = "The table viewer read a page: {Outcome}, result used: {Used}, {Rows} row(s), more: {HasMore}, {ElapsedMilliseconds} ms.")]
	public static partial void PageEnded(ILogger logger, ObjectRequestOutcome outcome, bool used, int rows, bool hasMore, long elapsedMilliseconds);

	[LoggerMessage(EventId = 520, Level = LogLevel.Error, Message = "{What} failed with {ErrorType}; the details are not logged.")]
	public static partial void Unexpected(ILogger logger, string what, Type errorType);
}
