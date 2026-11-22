// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Microsoft.Extensions.Logging;

namespace FilenQ.Databases;

/// <summary>
/// Log messages of the connection to a database. Never logged: passwords, connection strings, the paths of files, SQL text and what the server says in
/// its error messages. Host names, ports, database and user names (they identify the target and are not secrets), reasons and counts are.
/// </summary>
internal static partial class DatabaseLog
{
	[LoggerMessage(EventId = 501, Level = LogLevel.Information, Message = "Connecting to database {Database} on {Host}:{Port} as {UserName} (through an SSH server: {Tunneled}, writes allowed: {WritesAllowed}).")]
	public static partial void Connecting(ILogger logger, string host, int port, string database, string userName, bool tunneled, bool writesAllowed);

	[LoggerMessage(EventId = 502, Level = LogLevel.Information, Message = "Connected to database {Database} on {Host}:{Port} (server {ServerVersion}, TLS {TlsProtocol}).")]
	public static partial void Connected(ILogger logger, string host, int port, string database, string serverVersion, string? tlsProtocol);

	[LoggerMessage(EventId = 503, Level = LogLevel.Warning, Message = "Connecting to database {Database} on {Host}:{Port} failed: {Reason}, SQLSTATE {SqlState}.")]
	public static partial void Failed(ILogger logger, string host, int port, string database, DatabaseFailureReason reason, string? sqlState);

	[LoggerMessage(EventId = 504, Level = LogLevel.Information, Message = "The server {Host}:{Port} refused the password on attempt {Attempt}.")]
	public static partial void PasswordRefused(ILogger logger, string host, int port, int attempt);

	[LoggerMessage(EventId = 505, Level = LogLevel.Information, Message = "The user declined to give the password for {Host}:{Port}.")]
	public static partial void PasswordDeclined(ILogger logger, string host, int port);

	[LoggerMessage(EventId = 506, Level = LogLevel.Warning, Message = "The SSH connection that carries the database connection to {Host}:{Port} was lost.")]
	public static partial void TunnelLost(ILogger logger, string host, int port);

	[LoggerMessage(EventId = 507, Level = LogLevel.Information, Message = "Closed the connection to database {Database} on {Host}:{Port}.")]
	public static partial void Closed(ILogger logger, string host, int port, string database);

	[LoggerMessage(EventId = 508, Level = LogLevel.Error, Message = "A handler of the lost-connection event for {Host}:{Port} threw {ErrorType}; it was ignored.")]
	public static partial void LostHandlerFailed(ILogger logger, string host, int port, Type errorType);

	[LoggerMessage(EventId = 509, Level = LogLevel.Information, Message = "The certificate authority of the endpoint was loaded ({Certificates} certificate(s)).")]
	public static partial void RootCertificatesLoaded(ILogger logger, int certificates);
}
