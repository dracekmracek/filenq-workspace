// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Microsoft.Extensions.Logging;

namespace FilenQ.Connections.Certificates;

/// <summary>
/// Source-generated (AOT-safe) log messages of <see cref="FileCertificateStore"/>. Host names, subjects and the path of the file are user data and are never logged; only counts
/// and failure types are.
/// </summary>
internal static partial class FileCertificateStoreLog
{
	[LoggerMessage(EventId = 121, Level = LogLevel.Information, Message = "The file of trusted certificates was written: {Certificates} certificates.")]
	public static partial void Written(ILogger logger, int certificates);

	[LoggerMessage(EventId = 122, Level = LogLevel.Warning, Message = "The backup of the file of trusted certificates could not be made and was skipped: {ErrorType}.")]
	public static partial void BackupFailed(ILogger logger, Type errorType);

	[LoggerMessage(EventId = 123, Level = LogLevel.Debug, Message = "Replacing the file of trusted certificates failed on attempt {Attempt} and is retried: {ErrorType}.")]
	public static partial void ReplaceRetried(ILogger logger, int attempt, Type errorType);

	[LoggerMessage(EventId = 124, Level = LogLevel.Debug, Message = "The file of trusted certificates was in use on attempt {Attempt} and is read again: {ErrorType}.")]
	public static partial void ReadRetried(ILogger logger, int attempt, Type errorType);

	[LoggerMessage(EventId = 125, Level = LogLevel.Warning, Message = "The file of trusted certificates could not be used: {ErrorType}.")]
	public static partial void Unusable(ILogger logger, Type errorType);
}
