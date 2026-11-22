// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using Microsoft.Extensions.Logging;

namespace FilenQ.Connections.Ssh;

/// <summary>
/// Source-generated (AOT-safe) log messages of the shared SSH connector. Parameters are limited to public, non-secret values:
/// endpoints, user names, algorithm names and key fingerprints. Never add passwords, passphrases or key bytes here.
/// </summary>
internal static partial class SshConnectionLog
{
	[LoggerMessage(EventId = 101, Level = LogLevel.Information, Message = "Connecting to SSH server {Endpoint} as {UserName}.")]
	public static partial void Connecting(ILogger logger, HostEndpoint endpoint, string userName);

	[LoggerMessage(EventId = 102, Level = LogLevel.Information, Message = "SSH host key of {Endpoint}: {Verdict} ({KeyType} {Fingerprint}).")]
	public static partial void HostKeyDecision(ILogger logger, HostEndpoint endpoint, HostKeyTrust verdict, string keyType, string fingerprint);

	[LoggerMessage(EventId = 103, Level = LogLevel.Warning, Message = "Connecting to SSH server {Endpoint} failed: {Reason}.")]
	public static partial void Failed(ILogger logger, HostEndpoint endpoint, SshConnectionFailureReason reason);

	[LoggerMessage(EventId = 104, Level = LogLevel.Information, Message = "Connected to SSH server {Endpoint}: key exchange {KeyExchange}, ciphers {ClientCipher}/{ServerCipher}, MACs {ClientMac}/{ServerMac}, host key {HostKeyAlgorithm}.")]
	public static partial void Connected(
		ILogger logger,
		HostEndpoint endpoint,
		string keyExchange,
		string clientCipher,
		string serverCipher,
		string clientMac,
		string serverMac,
		string hostKeyAlgorithm);

	[LoggerMessage(EventId = 105, Level = LogLevel.Warning, Message = "The connection to SSH server {Endpoint} uses algorithms that were enabled as legacy for this host: {Algorithms}.")]
	public static partial void LegacyAlgorithmsInUse(ILogger logger, HostEndpoint endpoint, string algorithms);

	[LoggerMessage(EventId = 106, Level = LogLevel.Information, Message = "Reading the host key of SSH server {Endpoint}.")]
	public static partial void ProbingHostKey(ILogger logger, HostEndpoint endpoint);

	[LoggerMessage(EventId = 107, Level = LogLevel.Information, Message = "SSH server {Endpoint} presented the host key {KeyType} {Fingerprint}.")]
	public static partial void HostKeyRead(ILogger logger, HostEndpoint endpoint, string keyType, string fingerprint);

	[LoggerMessage(EventId = 108, Level = LogLevel.Information, Message = "Reaching SSH server {Endpoint} through the jump host {JumpHost}.")]
	public static partial void ThroughJumpHost(ILogger logger, HostEndpoint endpoint, HostEndpoint jumpHost);
}
