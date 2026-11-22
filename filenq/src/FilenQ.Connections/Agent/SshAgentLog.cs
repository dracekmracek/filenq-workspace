// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Microsoft.Extensions.Logging;

namespace FilenQ.Connections.Agent;

/// <summary>
/// Source-generated (AOT-safe) log messages of the SSH agent client. Parameters are limited to public, non-secret values: counts, key types, key fingerprints and
/// failure reasons. Never add the address of the agent, a signature, the data that was signed or the comment of a key (it can be a name that a person chose).
/// </summary>
internal static partial class SshAgentLog
{
	[LoggerMessage(EventId = 116, Level = LogLevel.Information, Message = "The SSH agent lists {Count} usable keys and {Skipped} other entries.")]
	public static partial void Listed(ILogger logger, int count, int skipped);

	[LoggerMessage(EventId = 117, Level = LogLevel.Debug, Message = "The SSH agent holds the key {KeyType} {Fingerprint}.")]
	public static partial void Holds(ILogger logger, string keyType, string fingerprint);

	[LoggerMessage(EventId = 118, Level = LogLevel.Information, Message = "Asking the SSH agent to sign with {KeyType} {Fingerprint} ({SignatureAlgorithm}).")]
	public static partial void Signing(ILogger logger, string keyType, string fingerprint, string signatureAlgorithm);

	[LoggerMessage(EventId = 119, Level = LogLevel.Warning, Message = "The SSH agent could not be used: {Reason}.")]
	public static partial void Failed(ILogger logger, SshAgentFailureReason reason);

	[LoggerMessage(EventId = 120, Level = LogLevel.Information, Message = "Offering {Offered} keys of the SSH agent to the server; {NotOffered} are not offered ({Why}).")]
	public static partial void Offering(ILogger logger, int offered, int notOffered, string why);
}
