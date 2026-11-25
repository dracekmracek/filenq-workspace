// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Microsoft.Extensions.Logging;

namespace FilenQ.Ftp;

/// <summary>
/// Source-generated log messages. Paths and file names are user data and are never logged; credentials never; what a server wrote never (it can write anything).
/// Parameters are limited to endpoints, counts, sizes, fingerprints (a fingerprint names a public certificate) and failure reasons.
/// </summary>
internal static partial class FtpLog
{
	[LoggerMessage(EventId = 601, Level = LogLevel.Information, Message = "FTP session to {Endpoint} is open (encrypted: {Encrypted}, data connections: {DataConnection}).")]
	public static partial void Opened(ILogger logger, string endpoint, bool encrypted, string dataConnection);

	[LoggerMessage(EventId = 602, Level = LogLevel.Warning, Message = "FTP session to {Endpoint} lost its connection: {ErrorType}.")]
	public static partial void Faulted(ILogger logger, string endpoint, Type errorType);

	[LoggerMessage(EventId = 603, Level = LogLevel.Information, Message = "FTP session to {Endpoint} closed.")]
	public static partial void Closed(ILogger logger, string endpoint);

	[LoggerMessage(EventId = 604, Level = LogLevel.Warning, Message = "An FTP operation on {Endpoint} failed: {Reason}.")]
	public static partial void OperationFailed(ILogger logger, string endpoint, FtpFailureReason reason);

	[LoggerMessage(EventId = 605, Level = LogLevel.Warning, Message = "The certificate of {Endpoint} was refused ({Fingerprint}): {Problems}.")]
	public static partial void CertificateRefused(ILogger logger, string endpoint, string fingerprint, FtpCertificateProblems problems);

	[LoggerMessage(EventId = 606, Level = LogLevel.Warning, Message = "The server {Endpoint} does not offer encryption; the connection was refused before anything secret was sent.")]
	public static partial void EncryptionNotOffered(ILogger logger, string endpoint);

	[LoggerMessage(EventId = 607, Level = LogLevel.Warning, Message = "Skipped {Count} entries of a folder on {Endpoint} whose names are not valid file names.")]
	public static partial void SkippedInvalidNames(ILogger logger, string endpoint, int count);

	[LoggerMessage(EventId = 608, Level = LogLevel.Warning, Message = "A folder on {Endpoint} has more than {Limit} entries; the listing was cut there.")]
	public static partial void ListingTruncated(ILogger logger, string endpoint, int limit);

	[LoggerMessage(EventId = 609, Level = LogLevel.Debug, Message = "Cleaning up the {Step} on {Endpoint} failed and was ignored: {ErrorType}.")]
	public static partial void CleanupFailed(ILogger logger, string endpoint, string step, Type errorType);

	[LoggerMessage(EventId = 610, Level = LogLevel.Error, Message = "A subscriber of the Faulted event of the FTP session to {Endpoint} threw {ErrorType}.")]
	public static partial void FaultHandlerFailed(ILogger logger, string endpoint, Type errorType);

	[LoggerMessage(EventId = 611, Level = LogLevel.Warning, Message = "Closing the FTP session to {Endpoint} takes long (the connection is stuck); it finishes in the background.")]
	public static partial void CloseTimedOut(ILogger logger, string endpoint);

	[LoggerMessage(EventId = 612, Level = LogLevel.Warning, Message = "The server {Endpoint} does not replace a file by renaming over it; the old file is removed first, so the path does not exist for a moment.")]
	public static partial void NoAtomicReplace(ILogger logger, string endpoint);

	[LoggerMessage(EventId = 613, Level = LogLevel.Warning, Message = "The server {Endpoint} did not take the listing option for hidden files; the folder was listed again without it.")]
	public static partial void HiddenFilesOptionNotUnderstood(ILogger logger, string endpoint);

	[LoggerMessage(EventId = 614, Level = LogLevel.Debug, Message = "A rename replaced an existing file on {Endpoint}; whether that is one step is up to the server.")]
	public static partial void ReplacedByRename(ILogger logger, string endpoint);

	[LoggerMessage(EventId = 615, Level = LogLevel.Information, Message = "Downloaded {Bytes} bytes from {Endpoint} ({ResumedFrom} of them were there from an earlier attempt).")]
	public static partial void Downloaded(ILogger logger, string endpoint, long bytes, long resumedFrom);

	[LoggerMessage(EventId = 616, Level = LogLevel.Information, Message = "Uploaded {Bytes} bytes to {Endpoint}.")]
	public static partial void Uploaded(ILogger logger, string endpoint, long bytes);

	[LoggerMessage(EventId = 617, Level = LogLevel.Warning, Message = "A transfer on {Endpoint} was interrupted ({ErrorType}); the session was closed because the conversation with the server cannot be continued.")]
	public static partial void TransferInterrupted(ILogger logger, string endpoint, Type errorType);

	[LoggerMessage(EventId = 618, Level = LogLevel.Warning, Message = "A transfer on {Endpoint} moved no data for too long and was given up; the session was closed.")]
	public static partial void TransferStalled(ILogger logger, string endpoint);

	[LoggerMessage(EventId = 619, Level = LogLevel.Information, Message = "The server {Endpoint} did not set the modification time of an uploaded file; it has the time of the upload.")]
	public static partial void ModifiedTimeNotSet(ILogger logger, string endpoint);

	[LoggerMessage(EventId = 620, Level = LogLevel.Warning, Message = "A request on {Endpoint} that its caller had given up was still going on after the time limit of the operations; the session was closed.")]
	public static partial void GivenUpRequestEnded(ILogger logger, string endpoint);

	[LoggerMessage(EventId = 621, Level = LogLevel.Information, Message = "The certificate of {Endpoint} ({Fingerprint}) was checked and accepted without a login.")]
	public static partial void CertificateChecked(ILogger logger, string endpoint, string fingerprint);

	[LoggerMessage(EventId = 622, Level = LogLevel.Information, Message = "Change of permissions on {Endpoint} finished: {Changed} changed, {Unchanged} as wanted already, {Skipped} left out, {Failed} failed.")]
	public static partial void PermissionsChanged(ILogger logger, string endpoint, int changed, int unchanged, int skipped, int failed);
}
