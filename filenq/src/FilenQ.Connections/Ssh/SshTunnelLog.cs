// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using FilenQ.Connections.HostKeys;
using Microsoft.Extensions.Logging;

namespace FilenQ.Connections.Ssh;

/// <summary>
/// Source-generated (AOT-safe) log messages. Parameters are limited to public, non-secret values:
/// endpoints, user names and key fingerprints. Never add passwords, passphrases or key bytes here.
/// </summary>
internal static partial class SshTunnelLog
{
	[LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Opening SSH tunnel to {Endpoint} as {UserName}, forwarding to {RemoteHost}:{RemotePort}.")]
	public static partial void Connecting(ILogger logger, HostEndpoint endpoint, string userName, string remoteHost, int remotePort);

	[LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "SSH host key of {Endpoint}: {Verdict} ({KeyType} {Fingerprint}).")]
	public static partial void HostKeyDecision(ILogger logger, HostEndpoint endpoint, HostKeyTrust verdict, string keyType, string fingerprint);

	[LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "SSH tunnel to {Endpoint} is running on {LocalEndPoint}.")]
	public static partial void Running(ILogger logger, HostEndpoint endpoint, IPEndPoint localEndPoint);

	[LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "SSH tunnel to {Endpoint} failed: {Reason}.")]
	public static partial void Failed(ILogger logger, HostEndpoint endpoint, SshTunnelFailureReason reason);

	[LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "SSH tunnel to {Endpoint} faulted: {ErrorType}.")]
	public static partial void Faulted(ILogger logger, HostEndpoint endpoint, Type errorType);

	[LoggerMessage(EventId = 6, Level = LogLevel.Debug, Message = "A forwarded connection through the SSH tunnel to {Endpoint} failed: {ErrorType}.")]
	public static partial void ForwardedConnectionFailed(ILogger logger, HostEndpoint endpoint, Type errorType);

	[LoggerMessage(EventId = 7, Level = LogLevel.Information, Message = "SSH tunnel to {Endpoint} closed.")]
	public static partial void Closed(ILogger logger, HostEndpoint endpoint);
}
