// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using FluentFTP;
using FluentFTP.Exceptions;

namespace FilenQ.Ftp;

/// <summary>What the client library's failures and the replies of a server mean for the caller. Pure: nothing here touches a session.</summary>
internal static class FtpErrors
{
	/// <summary>The text of a server as it is shown: control characters gone, runs of white space made one space, cut at <see cref="FtpOperationException.MaxServerMessageLength"/> characters.</summary>
	public static string? CleanServerMessage(string? text)
	{
		if (string.IsNullOrWhiteSpace(text))
			return null;

		StringBuilder builder = new(Math.Min(text.Length, FtpOperationException.MaxServerMessageLength));
		bool pendingSpace = false;

		foreach (char c in text)
		{
			if (char.IsControl(c) || char.IsWhiteSpace(c))
			{
				pendingSpace = builder.Length > 0;
				continue;
			}

			if (pendingSpace)
			{
				builder.Append(' ');
				pendingSpace = false;
			}

			builder.Append(c);

			if (builder.Length >= FtpOperationException.MaxServerMessageLength)
				break;
		}

		return builder.Length is 0 ? null : builder.ToString();
	}

	/// <summary>The reason a reply code stands for when nothing else is known. A 550 is the code for "not found" and for "not allowed" alike: the caller that knows the path tells them apart.</summary>
	public static FtpFailureReason ReasonOf(int code)
		=> code switch
		{
			421 => FtpFailureReason.ServiceUnavailable,
			530 or 532 => FtpFailureReason.LoginFailed,
			534 or 535 or 536 => FtpFailureReason.EncryptionNotAvailable,
			500 or 502 or 504 => FtpFailureReason.Unsupported,
			550 or 553 => FtpFailureReason.PermissionDenied,
			452 or 552 => FtpFailureReason.InsufficientStorage,
			_ => FtpFailureReason.Failure,
		};

	public static FtpOperationException FromReply(FtpReply reply, string endpoint, string? path, FtpFailureReason? reason = null)
		=> FromCode(ParseCode(reply.Code), reply.Message, endpoint, path, reason);

	/// <summary>A refusal that is known by its code and the server's words, whether it came as a reply or as the library's exception for one.</summary>
	public static FtpOperationException FromCode(int code, string? serverMessage, string endpoint, string? path, FtpFailureReason? reason = null)
		=> Create(reason ?? ReasonOf(code), endpoint, path, code, serverMessage, null);

	/// <summary>The code and the words of the server in a command failure of the library (whose message is "Code: 550 Message: text").</summary>
	public static (int Code, string? ServerMessage) Describe(FtpCommandException exception)
	{
		ArgumentNullException.ThrowIfNull(exception);

		return (ParseCode(exception.CompletionCode), StripCode(exception.Message));
	}

	/// <summary>What caused a failure of the client library: the library wraps what went wrong on the way in an exception of its own ("Error while downloading the file"), and the reply of a server is not wrapped further.</summary>
	public static Exception CauseOf(Exception exception)
	{
		ArgumentNullException.ThrowIfNull(exception);

		Exception current = exception;

		while (current is FtpException { InnerException: { } inner } and not (FtpCommandException or FtpMissingObjectException or FtpAuthenticationException or FtpSecurityNotAvailableException))
			current = inner;

		return current;
	}

	/// <summary>What a failure that the client library threw means. Cancellation and local problems are not for this method: the caller lets them pass.</summary>
	/// <param name="libraryConnected">
	/// Whether the library still has its connection. When it has not, a failure that says nothing else is the loss of the connection: the library fails every request with the same plain
	/// exception once its keep-alive has found the server gone and disconnected, and nothing in that exception says what happened.
	/// </param>
	public static FtpOperationException FromException(Exception exception, string endpoint, string? path, bool libraryConnected = true)
	{
		ArgumentNullException.ThrowIfNull(exception);

		switch (exception)
		{
			case FtpMissingObjectException:
				return Create(FtpFailureReason.NotFound, endpoint, path, null, null, exception);

			case FtpAuthenticationException authentication:
				return Create(FtpFailureReason.LoginFailed, endpoint, path, ParseCode(authentication.CompletionCode), authentication.Message, exception);

			case FtpSecurityNotAvailableException:
				return Create(FtpFailureReason.EncryptionNotAvailable, endpoint, path, null, null, exception);

			case FtpCommandException command:
				{
					int code = ParseCode(command.CompletionCode);
					return Create(ReasonOf(code), endpoint, path, code, StripCode(command.Message), exception);
				}

			case TimeoutException:
				return Create(FtpFailureReason.OperationTimedOut, endpoint, path, null, null, exception);

			// The library wraps what went wrong on the way in an exception of its own ("Error while uploading the file"): the cause is what counts.
			case FtpException { InnerException: { } inner }:
				return FromException(inner, endpoint, path, libraryConnected);

			case IOException or SocketException or ObjectDisposedException or AuthenticationException or NullReferenceException or InvalidOperationException:
				return Create(FtpFailureReason.ConnectionLost, endpoint, path, null, null, exception);

			default:
				return Create(libraryConnected ? FtpFailureReason.Failure : FtpFailureReason.ConnectionLost, endpoint, path, null, null, exception);
		}
	}

	public static int ParseCode(string? code)
		=> int.TryParse(code, NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : 0;

	private static FtpOperationException Create(FtpFailureReason reason, string endpoint, string? path, int? code, string? serverMessage, Exception? inner)
	{
		string message = reason switch
		{
			FtpFailureReason.NotFound => "The path does not exist on the server.",
			FtpFailureReason.PermissionDenied => "The server denied access to the path.",
			FtpFailureReason.AlreadyExists => "The path exists already.",
			FtpFailureReason.ConnectionLost => $"The connection to FTP server {endpoint} was lost.",
			FtpFailureReason.OperationTimedOut => $"FTP server {endpoint} did not answer in time.",
			FtpFailureReason.Unsupported => $"FTP server {endpoint} does not support the operation.",
			FtpFailureReason.EncryptionNotAvailable => $"FTP server {endpoint} does not offer the encryption that was asked for.",
			FtpFailureReason.LoginFailed => $"FTP server {endpoint} refused the user name or the password.",
			FtpFailureReason.ServiceUnavailable => $"FTP server {endpoint} is not available now.",
			FtpFailureReason.InsufficientStorage => $"FTP server {endpoint} has no room for the data.",
			_ => code is { } number and > 0 ? $"FTP server {endpoint} reported a failure ({number})." : $"FTP server {endpoint} reported a failure.",
		};

		return new FtpOperationException(reason, message, path, inner, code is > 0 ? code : null, CleanServerMessage(serverMessage));
	}

	/// <summary>The library's message of a command failure is "Code: 550 Message: text"; the server's own text is what follows.</summary>
	private static string? StripCode(string? message)
	{
		if (message is null)
			return null;

		int marker = message.IndexOf("Message:", StringComparison.Ordinal);

		return marker >= 0 ? message[(marker + "Message:".Length)..] : message;
	}
}
