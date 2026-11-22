// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.Terminal.Bridge;
using Microsoft.Extensions.Logging;

namespace FilenQ.Terminal;

/// <summary>
/// Source-generated (AOT-safe) log messages. What is typed into a terminal and what it prints are user data, and often secrets (a password typed
/// at a prompt is not echoed but is sent; a program may print a key): neither is ever logged, at any level, and neither is a command line or a window
/// title. Parameters are limited to endpoints, sizes, counts and reasons.
/// </summary>
internal static partial class TerminalLog
{
	[LoggerMessage(EventId = 401, Level = LogLevel.Information, Message = "Terminal on {Endpoint} is open ({Size}).")]
	public static partial void Opened(ILogger logger, HostEndpoint endpoint, TerminalSize size);

	[LoggerMessage(EventId = 402, Level = LogLevel.Information, Message = "Terminal on {Endpoint} ended: {Reason}.")]
	public static partial void Ended(ILogger logger, HostEndpoint endpoint, TerminalEndReason reason);

	[LoggerMessage(EventId = 403, Level = LogLevel.Warning, Message = "Terminal on {Endpoint} lost its connection: {ErrorType}.")]
	public static partial void ConnectionLost(ILogger logger, HostEndpoint endpoint, Type errorType);

	[LoggerMessage(EventId = 404, Level = LogLevel.Warning, Message = "The server {Endpoint} did not give a terminal: {ErrorType}.")]
	public static partial void Refused(ILogger logger, HostEndpoint endpoint, Type errorType);

	[LoggerMessage(EventId = 405, Level = LogLevel.Warning, Message = "Closing the terminal on {Endpoint} takes long (the connection is stuck); it finishes in the background.")]
	public static partial void CloseTimedOut(ILogger logger, HostEndpoint endpoint);

	[LoggerMessage(EventId = 406, Level = LogLevel.Debug, Message = "Cleaning up the terminal on {Endpoint} failed and was ignored: {ErrorType}.")]
	public static partial void CleanupFailed(ILogger logger, HostEndpoint endpoint, Type errorType);

	[LoggerMessage(EventId = 407, Level = LogLevel.Error, Message = "Terminal on {Endpoint} failed on an error of its own: {ErrorType}.")]
	public static partial void InternalFailure(ILogger logger, HostEndpoint endpoint, Type errorType);

	[LoggerMessage(EventId = 408, Level = LogLevel.Warning, Message = "A message from the terminal page was refused: {Problem}.")]
	public static partial void PageMessageRefused(ILogger logger, MessageProblem problem);

	[LoggerMessage(EventId = 409, Level = LogLevel.Warning, Message = "A message from the terminal page was ignored: {Violation}.")]
	public static partial void ProtocolViolated(ILogger logger, ProtocolViolation violation);

	[LoggerMessage(EventId = 410, Level = LogLevel.Warning, Message = "The terminal page did not become ready within {Timeout}.")]
	public static partial void PageNotReady(ILogger logger, TimeSpan timeout);

	[LoggerMessage(EventId = 411, Level = LogLevel.Warning, Message = "The terminal page speaks protocol version {Version}; this host speaks {Supported}.")]
	public static partial void PageVersionNotSupported(ILogger logger, int version, int supported);

	[LoggerMessage(EventId = 412, Level = LogLevel.Warning, Message = "The terminal page could not be reached: {ErrorType}.")]
	public static partial void SurfaceFailed(ILogger logger, Type errorType);

	[LoggerMessage(EventId = 413, Level = LogLevel.Warning, Message = "A callback of the terminal window failed and was ignored: {ErrorType}.")]
	public static partial void UiCallbackFailed(ILogger logger, Type errorType);

	[LoggerMessage(EventId = 414, Level = LogLevel.Warning, Message = "Input to the terminal was dropped: more than {Limit} bytes were waiting for the program.")]
	public static partial void InputDropped(ILogger logger, int limit);

	[LoggerMessage(EventId = 415, Level = LogLevel.Information, Message = "A link in the terminal was not offered to the person: it is not a plain web address.")]
	public static partial void LinkNotOffered(ILogger logger);

	[LoggerMessage(EventId = 416, Level = LogLevel.Warning, Message = "Closing the terminal bridge takes long (a callback of the window does not return); it finishes in the background.")]
	public static partial void BridgeCloseTimedOut(ILogger logger);
}
