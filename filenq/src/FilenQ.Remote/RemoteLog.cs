// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using FilenQ.Connections.HostKeys;
using FilenQ.Ftp;
using FilenQ.Remote.Transfers;
using FilenQ.RemoteFiles;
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
	public static partial void Failed(ILogger logger, HostEndpoint endpoint, RemoteConnectionFailure reason);

	[LoggerMessage(EventId = 307, Level = LogLevel.Information, Message = "Connected to {Endpoint}; the folder that was asked for cannot be shown, so the folder the server starts in is.")]
	public static partial void StartFolderFellBack(ILogger logger, HostEndpoint endpoint);

	[LoggerMessage(EventId = 308, Level = LogLevel.Information, Message = "The user canceled the question for the {Credential} of {Endpoint}.")]
	public static partial void CredentialCanceled(ILogger logger, HostEndpoint endpoint, string credential);

	/// <summary>The protocol as the person knows it, for a log line.</summary>
	public static string Name(RemoteProtocol protocol)
		=> protocol is RemoteProtocol.Sftp ? "SFTP" : "FTP";

	[LoggerMessage(EventId = 309, Level = LogLevel.Information, Message = "Opened a {Kind} {Protocol} session to {Endpoint}.")]
	public static partial void SessionOpened(ILogger logger, string endpoint, string protocol, string kind);

	[LoggerMessage(EventId = 310, Level = LogLevel.Warning, Message = "The {Kind} {Protocol} session to {Endpoint} lost its connection.")]
	public static partial void SessionLost(ILogger logger, string endpoint, string protocol, string kind);

	[LoggerMessage(EventId = 311, Level = LogLevel.Information, Message = "Closed {Count} {Protocol} session(s) to {Endpoint} on request.")]
	public static partial void LoginClosed(ILogger logger, string endpoint, string protocol, int count);

	[LoggerMessage(EventId = 312, Level = LogLevel.Error, Message = "A handler of the session-lost event for {Endpoint} threw {ErrorType}; it was ignored.")]
	public static partial void SessionLostHandlerFailed(ILogger logger, string endpoint, Type errorType);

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

	/// <summary>How an FTP login protects the connection, for a log line.</summary>
	public static string Name(FtpEncryption encryption)
		=> encryption switch
		{
			FtpEncryption.Explicit => "explicit TLS",
			FtpEncryption.Implicit => "implicit TLS",
			_ => "no encryption",
		};

	[LoggerMessage(EventId = 325, Level = LogLevel.Information, Message = "Connecting to {Endpoint} over FTP ({Security}).")]
	public static partial void ConnectingFtp(ILogger logger, HostEndpoint endpoint, string security);

	[LoggerMessage(EventId = 326, Level = LogLevel.Information, Message = "The user trusted the certificate of {Endpoint} ({Fingerprint}).")]
	public static partial void CertificateTrusted(ILogger logger, HostEndpoint endpoint, string fingerprint);

	[LoggerMessage(EventId = 327, Level = LogLevel.Information, Message = "The user did not trust the certificate of {Endpoint} ({Fingerprint}).")]
	public static partial void CertificateDeclined(ILogger logger, HostEndpoint endpoint, string fingerprint);

	[LoggerMessage(EventId = 328, Level = LogLevel.Warning, Message = "The certificate of {Endpoint} is not the trusted one ({Reason}); the connection was refused.")]
	public static partial void CertificateRefused(ILogger logger, HostEndpoint endpoint, RemoteConnectionFailure reason);

	[LoggerMessage(EventId = 329, Level = LogLevel.Warning, Message = "The login to {Endpoint} has no encryption, as its endpoint says: the password and every file cross the network in the clear.")]
	public static partial void PlainFtp(ILogger logger, HostEndpoint endpoint);

	[LoggerMessage(EventId = 330, Level = LogLevel.Information, Message = "Read {Candidates} host(s) to import from {Kind}, with {Notes} remark(s).")]
	public static partial void ImportScanned(ILogger logger, HostImportKind kind, int candidates, int notes);

	[LoggerMessage(EventId = 331, Level = LogLevel.Information, Message = "Imported {Added} of {Planned} planned host(s).")]
	public static partial void ImportApplied(ILogger logger, int added, int planned);

	[LoggerMessage(EventId = 332, Level = LogLevel.Warning, Message = "The import of hosts stopped after {Added} of {Planned} planned host(s): {Failure}.")]
	public static partial void ImportStopped(ILogger logger, int added, int planned, string failure);

	[LoggerMessage(EventId = 333, Level = LogLevel.Information, Message = "Took over {Added} host key(s) from a known_hosts file; {Conflicts} key(s) were left out because a different key was trusted meanwhile.")]
	public static partial void HostKeysImported(ILogger logger, int added, int conflicts);

	[LoggerMessage(EventId = 334, Level = LogLevel.Warning, Message = "The import of hosts was not written: {PlainFtp} login(s) without encryption were not agreed to.")]
	public static partial void ImportRefused(ILogger logger, int plainFtp);

	[LoggerMessage(EventId = 335, Level = LogLevel.Debug, Message = "A {Direction} of a {Kind} was queued ({Unfinished} not finished).")]
	public static partial void TransferQueued(ILogger logger, TransferDirection direction, TransferItemKind kind, int unfinished);

	[LoggerMessage(EventId = 336, Level = LogLevel.Debug, Message = "A {Direction} of a {Kind} started (attempt {Attempt}).")]
	public static partial void TransferStarted(ILogger logger, TransferDirection direction, TransferItemKind kind, int attempt);

	[LoggerMessage(EventId = 337, Level = LogLevel.Information, Message = "A {Direction} of a {Kind} ended as {State} after attempt {Attempt}: {Files} file(s), {Bytes} byte(s), {Failed} failed, {Skipped} left out.")]
	public static partial void TransferEnded(ILogger logger, TransferDirection direction, TransferItemKind kind, TransferState state, int attempt, int files, long bytes, int failed, int skipped);

	[LoggerMessage(EventId = 338, Level = LogLevel.Warning, Message = "A {Direction} of a {Kind} failed on attempt {Attempt}: {Failure}.")]
	public static partial void TransferFailed(ILogger logger, TransferDirection direction, TransferItemKind kind, int attempt, string failure);

	[LoggerMessage(EventId = 339, Level = LogLevel.Information, Message = "A {Direction} of a {Kind} will be tried again in {Seconds} s (automatic retry {Retry} of {MaxRetries}, after {Failure}).")]
	public static partial void TransferRetryScheduled(ILogger logger, TransferDirection direction, TransferItemKind kind, double seconds, int retry, int maxRetries, string failure);

	[LoggerMessage(EventId = 340, Level = LogLevel.Warning, Message = "A login could not be opened ({Failure}); {Count} queued transfer(s) of it were ended.")]
	public static partial void TransferLoginFailed(ILogger logger, string failure, int count);

	[LoggerMessage(EventId = 341, Level = LogLevel.Error, Message = "A handler of a change of the transfer queue threw {ErrorType}; it was ignored.")]
	public static partial void TransferHandlerFailed(ILogger logger, Type errorType);

	[LoggerMessage(EventId = 342, Level = LogLevel.Error, Message = "A lane of the transfer queue stopped because of {ErrorType}; the transfer it had was ended as failed.")]
	public static partial void TransferLaneFailed(ILogger logger, Type errorType);

	[LoggerMessage(EventId = 343, Level = LogLevel.Information, Message = "The tunnel to {Target} through {Server} listens on {Local}.")]
	public static partial void TunnelStarted(ILogger logger, string target, string server, IPEndPoint local);

	[LoggerMessage(EventId = 344, Level = LogLevel.Information, Message = "The tunnel to {Target} through {Server} was stopped.")]
	public static partial void TunnelStopped(ILogger logger, string target, string server);

	[LoggerMessage(EventId = 345, Level = LogLevel.Warning, Message = "The tunnel to {Target} through {Server} was lost with its connection; nothing listens any more.")]
	public static partial void TunnelLost(ILogger logger, string target, string server);

	[LoggerMessage(EventId = 346, Level = LogLevel.Warning, Message = "The tunnel to {Target} through {Server} could not be started: {Reason}.")]
	public static partial void TunnelNotStarted(ILogger logger, string target, string server, RemoteConnectionFailure reason);

	[LoggerMessage(EventId = 347, Level = LogLevel.Error, Message = "A handler of a change of the tunnels threw {ErrorType}; it was ignored.")]
	public static partial void TunnelHandlerFailed(ILogger logger, Type errorType);
}
