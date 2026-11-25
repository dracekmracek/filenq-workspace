// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Sftp;

namespace FilenQ.Remote;

/// <summary>
/// Says a failure of a remote operation in the words of the failures of a local drive, which is what a file manager's storage layer knows how to read: a
/// path that is not there is a <see cref="FileNotFoundException"/>, a refusal is an <see cref="UnauthorizedAccessException"/>, a name that is taken is an
/// <see cref="IOException"/> with the system's "already exists" code (<see cref="AlreadyExistsHResult"/>), and the rest are an <see cref="IOException"/>, a
/// <see cref="TimeoutException"/> or a <see cref="NotSupportedException"/>. What the person is told stays as it is: the message of the original, which is
/// safe to show, and the original as the inner exception.
/// </summary>
public static class RemoteFileSystemErrors
{
	/// <summary>The system's <c>ERROR_ALREADY_EXISTS</c> as an <c>HRESULT</c>, which is how a file manager tells that a name is taken from other failures of <see cref="IOException"/>.</summary>
	public const int AlreadyExistsHResult = unchecked((int)0x800700B7);

	/// <summary>
	/// The exception that stands for <paramref name="failure"/> in a file manager. A failure that is not one of the remote ones (a canceled operation, a
	/// problem of the local disk, a programming error) is returned as it is.
	/// </summary>
	public static Exception Translate(Exception failure)
	{
		ArgumentNullException.ThrowIfNull(failure);

		return failure switch
		{
			SftpOperationException operation => FromOperation(operation),
			RemoteConnectionException connection => FromConnection(connection),
			_ => failure,
		};
	}

	private static Exception FromOperation(SftpOperationException failure)
		=> failure.Reason switch
		{
			SftpFailureReason.NotFound => new FileNotFoundException(failure.Message, failure.Path, failure),
			SftpFailureReason.NotADirectory => new FileNotFoundException(failure.Message, failure.Path, failure),
			SftpFailureReason.PermissionDenied => new UnauthorizedAccessException(failure.Message, failure),
			SftpFailureReason.AlreadyExists => new IOException(failure.Message, failure) { HResult = AlreadyExistsHResult },
			SftpFailureReason.OperationTimedOut => new TimeoutException(failure.Message, failure),
			SftpFailureReason.Unsupported => new NotSupportedException(failure.Message, failure),
			SftpFailureReason.NotAFile => new IOException(failure.Message, failure),
			SftpFailureReason.ConnectionLost => new IOException(failure.Message, failure),
			SftpFailureReason.Conflict => new IOException(failure.Message, failure),
			SftpFailureReason.Failure => new IOException(failure.Message, failure),
			_ => new IOException(failure.Message, failure),
		};

	private static Exception FromConnection(RemoteConnectionException failure)
		=> failure.Reason switch
		{
			RemoteConnectionFailure.HostKeyDeclined => new UnauthorizedAccessException(failure.Message, failure),
			RemoteConnectionFailure.HostKeyChanged => new UnauthorizedAccessException(failure.Message, failure),
			RemoteConnectionFailure.HostKeyPinMismatch => new UnauthorizedAccessException(failure.Message, failure),
			RemoteConnectionFailure.AuthenticationFailed => new UnauthorizedAccessException(failure.Message, failure),
			RemoteConnectionFailure.KeyLoadFailed => new UnauthorizedAccessException(failure.Message, failure),
			RemoteConnectionFailure.AgentUnavailable => new UnauthorizedAccessException(failure.Message, failure),
			RemoteConnectionFailure.TooManyAttempts => new UnauthorizedAccessException(failure.Message, failure),
			RemoteConnectionFailure.ConnectTimeout => new TimeoutException(failure.Message, failure),
			RemoteConnectionFailure.NotSupported => new NotSupportedException(failure.Message, failure),
			RemoteConnectionFailure.NoCommonAlgorithm => new NotSupportedException(failure.Message, failure),
			RemoteConnectionFailure.TerminalRefused => new NotSupportedException(failure.Message, failure),
			RemoteConnectionFailure.InvalidProfile => new IOException(failure.Message, failure),
			RemoteConnectionFailure.HostKeyStoreUnusable => new IOException(failure.Message, failure),
			RemoteConnectionFailure.SecretStoreFailed => new IOException(failure.Message, failure),
			RemoteConnectionFailure.ConnectionFailed => new IOException(failure.Message, failure),
			RemoteConnectionFailure.TunnelFailed => new IOException(failure.Message, failure),
			RemoteConnectionFailure.JumpHostFailed => new IOException(failure.Message, failure),
			_ => new IOException(failure.Message, failure),
		};
}
