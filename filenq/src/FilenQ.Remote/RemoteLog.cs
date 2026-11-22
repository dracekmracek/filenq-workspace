// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.Profiles.Secrets;
using Microsoft.Extensions.Logging;

namespace FilenQ.Remote;

/// <summary>
/// Source-generated (AOT-safe) log messages. Parameters are limited to endpoints, key types, fingerprints, counts and failure reasons; user names,
/// passwords, passphrases, paths and profile names never appear.
/// </summary>
internal static partial class RemoteLog
{
	[LoggerMessage(EventId = 301, Level = LogLevel.Information, Message = "Connecting to {Endpoint} over SFTP.")]
	public static partial void Connecting(ILogger logger, HostEndpoint endpoint);

	[LoggerMessage(EventId = 302, Level = LogLevel.Information, Message = "The user trusted the host key of {Endpoint} ({KeyType} {Fingerprint}).")]
	public static partial void HostKeyTrusted(ILogger logger, HostEndpoint endpoint, string keyType, string fingerprint);

	[LoggerMessage(EventId = 303, Level = LogLevel.Information, Message = "The user did not trust the host key of {Endpoint} ({KeyType} {Fingerprint}).")]
	public static partial void HostKeyDeclined(ILogger logger, HostEndpoint endpoint, string keyType, string fingerprint);

	[LoggerMessage(EventId = 304, Level = LogLevel.Warning, Message = "The host key of {Endpoint} is not the trusted one ({Trust}); the connection was refused.")]
	public static partial void HostKeyRefused(ILogger logger, HostEndpoint endpoint, HostKeyTrust trust);

	[LoggerMessage(EventId = 305, Level = LogLevel.Information, Message = "The server {Endpoint} refused the password on attempt {Attempt}.")]
	public static partial void PasswordRefused(ILogger logger, HostEndpoint endpoint, int attempt);

	[LoggerMessage(EventId = 306, Level = LogLevel.Warning, Message = "Connecting to {Endpoint} failed: {Reason}.")]
	public static partial void Failed(ILogger logger, HostEndpoint endpoint, RemoteFailureReason reason);

	[LoggerMessage(EventId = 307, Level = LogLevel.Information, Message = "Connected to {Endpoint}; the folder that was asked for cannot be shown, so the folder the server starts in is.")]
	public static partial void StartFolderFellBack(ILogger logger, HostEndpoint endpoint);

	[LoggerMessage(EventId = 308, Level = LogLevel.Information, Message = "The user canceled the question for the {Credential} of {Endpoint}.")]
	public static partial void CredentialCanceled(ILogger logger, HostEndpoint endpoint, string credential);

	[LoggerMessage(EventId = 309, Level = LogLevel.Information, Message = "Opened a {Kind} SFTP session to {Endpoint}.")]
	public static partial void SessionOpened(ILogger logger, HostEndpoint endpoint, string kind);

	[LoggerMessage(EventId = 310, Level = LogLevel.Warning, Message = "The {Kind} SFTP session to {Endpoint} lost its connection.")]
	public static partial void SessionLost(ILogger logger, HostEndpoint endpoint, string kind);

	[LoggerMessage(EventId = 311, Level = LogLevel.Information, Message = "Closed {Count} SFTP session(s) to {Endpoint} on request.")]
	public static partial void LoginClosed(ILogger logger, HostEndpoint endpoint, int count);

	[LoggerMessage(EventId = 312, Level = LogLevel.Error, Message = "A handler of the session-lost event for {Endpoint} threw {ErrorType}; it was ignored.")]
	public static partial void SessionLostHandlerFailed(ILogger logger, HostEndpoint endpoint, Type errorType);

	[LoggerMessage(EventId = 313, Level = LogLevel.Information, Message = "The changes of a remote file that is edited were saved to the server.")]
	public static partial void EditSaved(ILogger logger);

	[LoggerMessage(EventId = 314, Level = LogLevel.Warning, Message = "A remote file that is edited changed on the server too; its save waits for a decision.")]
	public static partial void EditConflict(ILogger logger);

	[LoggerMessage(EventId = 315, Level = LogLevel.Warning, Message = "Saving the changes of a remote file that is edited failed ({ErrorType}); failure {Failures} in a row, the next try is in {Delay}.")]
	public static partial void EditSaveFailed(ILogger logger, Type errorType, int failures, TimeSpan delay);

	[LoggerMessage(EventId = 316, Level = LogLevel.Warning, Message = "Looking at the working copies of remote files failed ({ErrorType}); the next look is made as usual.")]
	public static partial void EditLookFailed(ILogger logger, Type errorType);

	[LoggerMessage(EventId = 317, Level = LogLevel.Error, Message = "A handler of the remote-edit event threw {ErrorType}; it was ignored.")]
	public static partial void EditHandlerFailed(ILogger logger, Type errorType);

	[LoggerMessage(EventId = 318, Level = LogLevel.Information, Message = "A remote file that is opened again could not be brought up to date ({ErrorType}); the copy that was opened before is used.")]
	public static partial void ReopenKeptCopy(ILogger logger, Type errorType);

	[LoggerMessage(EventId = 319, Level = LogLevel.Warning, Message = "The {Purpose} that a failed save of a login had stored could not be put back ({ErrorType}); it stays in the secret store.")]
	public static partial void SecretNotRestored(ILogger logger, SecretPurpose purpose, Type errorType);

	[LoggerMessage(EventId = 320, Level = LogLevel.Warning, Message = "The person allowed the changes of a remote file that is edited to be written into the file on the server, because a new file cannot be created next to it.")]
	public static partial void EditWritesInPlace(ILogger logger);

	[LoggerMessage(EventId = 321, Level = LogLevel.Warning, Message = "The server refused to let the file be written into either; the edit goes back to replacing the file.")]
	public static partial void EditWriteInPlaceRefused(ILogger logger);

	[LoggerMessage(EventId = 322, Level = LogLevel.Information, Message = "Connecting to {Endpoint} for a terminal.")]
	public static partial void ConnectingTerminal(ILogger logger, HostEndpoint endpoint);

	[LoggerMessage(EventId = 323, Level = LogLevel.Information, Message = "Connecting to {Endpoint} for a forward to {RemoteHost}:{RemotePort}.")]
	public static partial void ConnectingTunnel(ILogger logger, HostEndpoint endpoint, string remoteHost, int remotePort);

	[LoggerMessage(EventId = 324, Level = LogLevel.Information, Message = "Connecting to {Endpoint}, a jump host.")]
	public static partial void ConnectingJumpHost(ILogger logger, HostEndpoint endpoint);
}
