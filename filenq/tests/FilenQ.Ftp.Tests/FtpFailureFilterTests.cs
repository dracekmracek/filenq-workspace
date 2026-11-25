// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net.Sockets;
using System.Security.Authentication;
using FluentFTP.Exceptions;

namespace FilenQ.Ftp.Tests;

/// <summary>
/// Which exceptions of an operation are a failure of the server or of the connection (and end up as an <see cref="FtpOperationException"/>, and the session may end with them) and which pass through as they
/// are: the filter that decides it runs inside an exception filter and is therefore pure.
/// </summary>
[TestClass]
public sealed class FtpFailureFilterTests
{
	[TestMethod]
	public void What_the_library_throws_when_the_server_or_the_connection_fails_is_a_failure_of_them()
	{
		Exception[] failures =
		[
			new FtpException("The library failed."),
			new TimeoutException(),
			new IOException("The connection was reset."),
			new SocketException(),
			new AuthenticationException("The handshake failed."),

			// What a call in flight gets when its client is disposed under it.
			new ObjectDisposedException("the client"),
#pragma warning disable CA2201 // The library's client throws it when it is disposed under a call; the filter has to take it for what it is.
			new NullReferenceException(),
#pragma warning restore CA2201
			new InvalidOperationException("The stream is closed."),
		];

		foreach (Exception failure in failures)
			Assert.IsTrue(FtpSession.IsFailureOfServerOrConnection(failure), failure.GetType().Name);
	}

	[TestMethod]
	public void Cancellations_the_exceptions_of_the_session_and_everything_else_pass_through()
	{
		Exception[] others =
		[
			new OperationCanceledException(),
			new TaskCanceledException(),
			new FtpOperationException(FtpFailureReason.ConnectionLost, "The connection was lost."),
			new ObjectDisposedException(nameof(FtpSession)),
			new ArgumentException("The caller's mistake."),
			new NotSupportedException(),
			new UnauthorizedAccessException(),
		];

		foreach (Exception other in others)
			Assert.IsFalse(FtpSession.IsFailureOfServerOrConnection(other), other.GetType().Name);
	}
}
