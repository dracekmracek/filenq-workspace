// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Microsoft.Extensions.Logging;

namespace FilenQ.Workspace.Storage;

/// <summary>
/// Log messages. A workspace holds places that tiles start in, and its name is the person's own, so nothing about a workspace is logged: no name, place or host. Only counts, revisions and the status
/// of the file are recorded.
/// </summary>
internal static partial class WorkspaceStoreLog
{
	[LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "Workspace file read: status {Status}, revision {Revision}, {Count} workspace(s)")]
	public static partial void Read(ILogger logger, WorkspaceStoreStatus status, long revision, int count);

	[LoggerMessage(EventId = 2, Level = LogLevel.Debug, Message = "Workspace file written: revision {Revision}, {Count} workspace(s)")]
	public static partial void Written(ILogger logger, long revision, int count);

	[LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Workspace file refused: {Status}")]
	public static partial void Refused(ILogger logger, WorkspaceStoreStatus status);

	[LoggerMessage(EventId = 4, Level = LogLevel.Information, Message = "Workspace file moved aside so that the store can start empty (status was {Status})")]
	public static partial void MovedAside(ILogger logger, WorkspaceStoreStatus status);

	[LoggerMessage(EventId = 5, Level = LogLevel.Information, Message = "Workspace file restored from the backup: revision {Revision}, {Count} workspace(s)")]
	public static partial void Restored(ILogger logger, long revision, int count);

	[LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "A handler of the Changed event threw an exception; the change was written")]
	public static partial void ChangedHandlerFailed(ILogger logger, Exception exception);
}
