// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using Microsoft.Extensions.Logging;

namespace FilenQ.Sftp;

/// <summary>
/// Source-generated (AOT-safe) log messages. Paths and file names are user data and are never logged above Debug level; credentials never.
/// Parameters are limited to endpoints, counts, sizes and failure reasons.
/// </summary>
internal static partial class SftpLog
{
	[LoggerMessage(EventId = 201, Level = LogLevel.Information, Message = "SFTP session to {Endpoint} is open.")]
	public static partial void Opened(ILogger logger, HostEndpoint endpoint);

	[LoggerMessage(EventId = 202, Level = LogLevel.Warning, Message = "SFTP session to {Endpoint} lost its connection: {ErrorType}.")]
	public static partial void Faulted(ILogger logger, HostEndpoint endpoint, Type errorType);

	[LoggerMessage(EventId = 203, Level = LogLevel.Information, Message = "SFTP session to {Endpoint} closed.")]
	public static partial void Closed(ILogger logger, HostEndpoint endpoint);

	[LoggerMessage(EventId = 204, Level = LogLevel.Information, Message = "Downloaded {Bytes} bytes from {Endpoint} (resumed from {ResumedFrom}).")]
	public static partial void Downloaded(ILogger logger, HostEndpoint endpoint, long bytes, long resumedFrom);

	[LoggerMessage(EventId = 205, Level = LogLevel.Information, Message = "Uploaded {Bytes} bytes to {Endpoint}.")]
	public static partial void Uploaded(ILogger logger, HostEndpoint endpoint, long bytes);

	[LoggerMessage(EventId = 206, Level = LogLevel.Warning, Message = "An SFTP operation on {Endpoint} failed: {Reason}.")]
	public static partial void OperationFailed(ILogger logger, HostEndpoint endpoint, SftpFailureReason reason);

	[LoggerMessage(EventId = 207, Level = LogLevel.Debug, Message = "Cleaning up the {Step} on {Endpoint} failed and was ignored: {ErrorType}.")]
	public static partial void CleanupFailed(ILogger logger, HostEndpoint endpoint, CleanupStep step, Type errorType);

	[LoggerMessage(EventId = 208, Level = LogLevel.Warning, Message = "The server {Endpoint} has no atomic replace (posix-rename); a replacing upload falls back to remove and rename.")]
	public static partial void NoAtomicReplace(ILogger logger, HostEndpoint endpoint);

	[LoggerMessage(EventId = 209, Level = LogLevel.Warning, Message = "Skipped {Count} entries of a folder on {Endpoint} whose names are not valid file names.")]
	public static partial void SkippedInvalidNames(ILogger logger, HostEndpoint endpoint, int count);

	[LoggerMessage(EventId = 210, Level = LogLevel.Warning, Message = "A transfer on {Endpoint} was given up ({Reason}) and its connection is closed: the server does not answer.")]
	internal static partial void Abandoned(ILogger logger, HostEndpoint endpoint, TransferAbandonReason reason);

	[LoggerMessage(EventId = 211, Level = LogLevel.Warning, Message = "Closing the SFTP session to {Endpoint} takes long (the connection is stuck); it finishes in the background.")]
	public static partial void CloseTimedOut(ILogger logger, HostEndpoint endpoint);

	[LoggerMessage(EventId = 212, Level = LogLevel.Error, Message = "A subscriber of the Faulted event of the SFTP session to {Endpoint} threw {ErrorType}.")]
	public static partial void FaultHandlerFailed(ILogger logger, HostEndpoint endpoint, Type errorType);

	[LoggerMessage(EventId = 213, Level = LogLevel.Information, Message = "Folder transfer on {Endpoint} finished: {Files} files, {Folders} folders, {Bytes} bytes, {Skipped} skipped, {Failed} failed.")]
	public static partial void FolderTransferred(ILogger logger, HostEndpoint endpoint, int files, int folders, long bytes, int skipped, int failed);

	[LoggerMessage(EventId = 214, Level = LogLevel.Information, Message = "Change of permissions on {Endpoint} finished: {Changed} changed, {Unchanged} as wanted already, {Skipped} left out, {Failed} failed.")]
	public static partial void PermissionsChanged(ILogger logger, HostEndpoint endpoint, int changed, int unchanged, int skipped, int failed);

	[LoggerMessage(EventId = 215, Level = LogLevel.Information, Message = "Installing a public key on {Endpoint} finished: {Outcome}.")]
	public static partial void PublicKeyInstalled(ILogger logger, HostEndpoint endpoint, SftpKeyInstallOutcome outcome);
}
