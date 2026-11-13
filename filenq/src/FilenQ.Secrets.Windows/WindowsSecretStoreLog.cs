// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Microsoft.Extensions.Logging;

namespace FilenQ.Secrets.Windows;

/// <summary>
/// Log messages. A secret, a reference and a credential target name are never logged: the target names carry the identities of a profile and
/// an endpoint. Only the operation and the Windows error code are recorded.
/// </summary>
internal static partial class WindowsSecretStoreLog
{
	[LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The Windows credential store failed to {Operation}: error {NativeError}")]
	public static partial void OperationFailed(ILogger logger, string operation, int nativeError);

	[LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "A value in the Windows credential store is not text that this application wrote: {Problem}")]
	public static partial void InvalidData(ILogger logger, string problem);
}
