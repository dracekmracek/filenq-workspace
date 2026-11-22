// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Microsoft.Extensions.Logging;

namespace FilenQ.Terminal;

/// <summary>
/// Source-generated (AOT-safe) log messages of the terminals on this computer. Like <see cref="TerminalLog"/>, they never carry what is typed or printed, a
/// command line, a path or a window title: a shell is named by its key (<c>pwsh</c>), and everything else is a number or a reason.
/// </summary>
internal static partial class ConPtyLog
{
	[LoggerMessage(EventId = 421, Level = LogLevel.Information, Message = "Terminal {Shell} is open (process {ProcessId}, {Size}).")]
	public static partial void Opened(ILogger logger, string shell, int processId, TerminalSize size);

	[LoggerMessage(EventId = 422, Level = LogLevel.Information, Message = "Terminal {Shell} ended: {Reason}.")]
	public static partial void Ended(ILogger logger, string shell, TerminalEndReason reason);

	[LoggerMessage(EventId = 423, Level = LogLevel.Warning, Message = "Terminal {Shell} could not be started: {ErrorType}.")]
	public static partial void StartFailed(ILogger logger, string shell, Type errorType);

	[LoggerMessage(EventId = 424, Level = LogLevel.Warning, Message = "The output of terminal {Shell} stayed silent after its program ended; the session ended without waiting for the system to close it.")]
	public static partial void OutputDidNotEnd(ILogger logger, string shell);

	[LoggerMessage(EventId = 425, Level = LogLevel.Warning, Message = "The output of terminal {Shell} ended while its program still ran; the program was ended.")]
	public static partial void ProgramOutlivedOutput(ILogger logger, string shell);

	[LoggerMessage(EventId = 426, Level = LogLevel.Warning, Message = "Closing terminal {Shell} takes long (the program or the console does not end); it finishes in the background.")]
	public static partial void CloseTimedOut(ILogger logger, string shell);

	[LoggerMessage(EventId = 427, Level = LogLevel.Debug, Message = "Cleaning up terminal {Shell} failed and was ignored: {ErrorType}.")]
	public static partial void CleanupFailed(ILogger logger, string shell, Type errorType);

	[LoggerMessage(EventId = 428, Level = LogLevel.Error, Message = "Terminal {Shell} failed on an error of its own: {ErrorType}.")]
	public static partial void InternalFailure(ILogger logger, string shell, Type errorType);
}
