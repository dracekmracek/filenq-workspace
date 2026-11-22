// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles.Secrets;
using Microsoft.Extensions.Logging;

namespace FilenQ.Profiles.Storage;

/// <summary>
/// Log messages. Host profiles describe the infrastructure, so nothing about a profile is logged: no name, address, label, note,
/// path or user name, and never a secret. Only counts, versions and the status of the file are recorded.
/// </summary>
internal static partial class ProfileStoreLog
{
	[LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "Profile file read: status {Status}, revision {Revision}, {Count} profile(s)")]
	public static partial void Read(ILogger logger, ProfileStoreStatus status, long revision, int count);

	[LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Profile file written: revision {Revision}, {Count} profile(s)")]
	public static partial void Written(ILogger logger, long revision, int count);

	[LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Profile file refused: {Status}")]
	public static partial void Refused(ILogger logger, ProfileStoreStatus status);

	[LoggerMessage(EventId = 4, Level = LogLevel.Information, Message = "Profile file migrated in memory from schema {From} to {To}")]
	public static partial void Migrated(ILogger logger, int from, int to);

	[LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "A secret of a removed profile could not be deleted")]
	public static partial void SecretNotDeleted(ILogger logger, Exception exception);

	[LoggerMessage(EventId = 6, Level = LogLevel.Information, Message = "Profile file moved aside so that the store can start empty (status was {Status})")]
	public static partial void MovedAside(ILogger logger, ProfileStoreStatus status);

	[LoggerMessage(EventId = 7, Level = LogLevel.Information, Message = "Profile file restored from the backup: revision {Revision}, {Count} profile(s)")]
	public static partial void Restored(ILogger logger, long revision, int count);

	[LoggerMessage(EventId = 8, Level = LogLevel.Warning, Message = "A handler of the Changed event threw an exception; the change was written")]
	public static partial void ChangedHandlerFailed(ILogger logger, Exception exception);

	[LoggerMessage(EventId = 9, Level = LogLevel.Warning, Message = "The {Purpose} that a failed save had stored could not be put back ({ErrorType}); it stays in the secret store.")]
	public static partial void SecretNotRestored(ILogger logger, SecretPurpose purpose, Type errorType);
}
