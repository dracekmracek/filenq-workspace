// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Workspace.Storage;
using Microsoft.Extensions.Logging;

namespace FilenQ.Workspace.Controller;

/// <summary>
/// Log messages. A workspace holds the person's own names and the places that tiles start in, and a host is named by the person, so nothing about either is logged: no name, place or host. Only
/// counts, statuses and the types of exceptions are recorded.
/// </summary>
internal static partial class WorkspaceControllerLog
{
	[LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "Workspace opened: {Count} workspace(s) in the file, file status {Status}, made now {IsNew}, notices {Notices}")]
	public static partial void Opened(ILogger logger, int count, WorkspaceStoreStatus status, bool isNew, WorkspaceNotices notices);

	[LoggerMessage(EventId = 2, Level = LogLevel.Debug, Message = "Workspace written: file revision {Revision}")]
	public static partial void Written(ILogger logger, long revision);

	[LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Workspace not written: {Problem}")]
	public static partial void NotWritten(ILogger logger, WorkspaceSaveProblem problem);

	[LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "The workspace file could not be read ({ExceptionType}); nothing is written over it")]
	public static partial void FileNotRead(ILogger logger, Type exceptionType);

	[LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "A handler of the Changed event threw {ExceptionType}")]
	public static partial void HandlerFailed(ILogger logger, Type exceptionType);

	[LoggerMessage(EventId = 6, Level = LogLevel.Error, Message = "An unexpected {ExceptionType} ended a write of the workspace; it is reported as a failed write")]
	public static partial void Unexpected(ILogger logger, Type exceptionType);

	[LoggerMessage(EventId = 7, Level = LogLevel.Debug, Message = "What {Count} tile(s) work on changed")]
	public static partial void Retargeted(ILogger logger, int count);
}
