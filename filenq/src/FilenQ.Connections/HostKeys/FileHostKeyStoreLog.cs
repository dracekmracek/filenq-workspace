// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Microsoft.Extensions.Logging;

namespace FilenQ.Connections.HostKeys;

/// <summary>
/// Source-generated (AOT-safe) log messages of <see cref="FileHostKeyStore"/>. Host names and the path of the file are user data and are never
/// logged; only counts and failure types are.
/// </summary>
internal static partial class FileHostKeyStoreLog
{
	[LoggerMessage(EventId = 111, Level = LogLevel.Information, Message = "The file of trusted host keys was written: {Hosts} hosts, {Keys} keys.")]
	public static partial void Written(ILogger logger, int hosts, int keys);

	[LoggerMessage(EventId = 112, Level = LogLevel.Warning, Message = "The backup of the file of trusted host keys could not be made and was skipped: {ErrorType}.")]
	public static partial void BackupFailed(ILogger logger, Type errorType);

	[LoggerMessage(EventId = 113, Level = LogLevel.Debug, Message = "Replacing the file of trusted host keys failed on attempt {Attempt} and is retried: {ErrorType}.")]
	public static partial void ReplaceRetried(ILogger logger, int attempt, Type errorType);

	[LoggerMessage(EventId = 114, Level = LogLevel.Debug, Message = "The file of trusted host keys was in use on attempt {Attempt} and is read again: {ErrorType}.")]
	public static partial void ReadRetried(ILogger logger, int attempt, Type errorType);

	[LoggerMessage(EventId = 115, Level = LogLevel.Warning, Message = "The file of trusted host keys could not be used: {ErrorType}.")]
	public static partial void Unusable(ILogger logger, Type errorType);
}
