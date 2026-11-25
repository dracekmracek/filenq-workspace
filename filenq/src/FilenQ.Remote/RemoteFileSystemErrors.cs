// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles;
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

	/// <summary>The system's <c>ERROR_DISK_FULL</c> as an <c>HRESULT</c>, which is how a file manager tells that the place is full from other failures of <see cref="IOException"/>.</summary>
	public const int DiskFullHResult = unchecked((int)0x80070070);

	/// <summary>
	/// The exception that stands for <paramref name="failure"/> in a file manager. A failure that is not one of the remote ones (a canceled operation, a
	/// problem of the local disk, a programming error) is returned as it is.
	/// </summary>
	public static Exception Translate(Exception failure)
	{
		ArgumentNullException.ThrowIfNull(failure);

		return failure switch
		{
			RemoteFileException operation => FromOperation(operation.Reason, operation.Message, operation.Path, operation),
			SftpOperationException operation => FromOperation(SftpFailures.Neutral(operation.Reason), operation.Message, operation.Path, operation),
			RemoteConnectionException connection => FromConnection(connection),
			_ => failure,
		};
	}

	private static Exception FromOperation(RemoteFailureReason reason, string message, string? path, Exception original)
		=> reason switch
		{
			RemoteFailureReason.NotFound => new FileNotFoundException(message, path, original),
			RemoteFailureReason.NotADirectory => new FileNotFoundException(message, path, original),
			RemoteFailureReason.PermissionDenied => new UnauthorizedAccessException(message, original),
			RemoteFailureReason.LoginFailed => new UnauthorizedAccessException(message, original),
			RemoteFailureReason.CertificateNotTrusted => new UnauthorizedAccessException(message, original),
			RemoteFailureReason.AlreadyExists => new IOException(message, original) { HResult = AlreadyExistsHResult },
			RemoteFailureReason.InsufficientStorage => new IOException(message, original) { HResult = DiskFullHResult },
			RemoteFailureReason.OperationTimedOut => new TimeoutException(message, original),
			RemoteFailureReason.Unsupported => new NotSupportedException(message, original),
			RemoteFailureReason.EncryptionNotAvailable => new NotSupportedException(message, original),
			_ => new IOException(message, original),
		};

	private static Exception FromConnection(RemoteConnectionException failure)
		=> failure.Reason switch
		{
			RemoteConnectionFailure.HostKeyDeclined => new UnauthorizedAccessException(failure.Message, failure),
			RemoteConnectionFailure.HostKeyChanged => new UnauthorizedAccessException(failure.Message, failure),
			RemoteConnectionFailure.HostKeyPinMismatch => new UnauthorizedAccessException(failure.Message, failure),
			RemoteConnectionFailure.CertificateDeclined => new UnauthorizedAccessException(failure.Message, failure),
			RemoteConnectionFailure.CertificateChanged => new UnauthorizedAccessException(failure.Message, failure),
			RemoteConnectionFailure.CertificatePinMismatch => new UnauthorizedAccessException(failure.Message, failure),
			RemoteConnectionFailure.AuthenticationFailed => new UnauthorizedAccessException(failure.Message, failure),
			RemoteConnectionFailure.KeyLoadFailed => new UnauthorizedAccessException(failure.Message, failure),
			RemoteConnectionFailure.AgentUnavailable => new UnauthorizedAccessException(failure.Message, failure),
			RemoteConnectionFailure.TooManyAttempts => new UnauthorizedAccessException(failure.Message, failure),
			RemoteConnectionFailure.ConnectTimeout => new TimeoutException(failure.Message, failure),
			RemoteConnectionFailure.NotSupported => new NotSupportedException(failure.Message, failure),
			RemoteConnectionFailure.NoCommonAlgorithm => new NotSupportedException(failure.Message, failure),
			RemoteConnectionFailure.EncryptionNotAvailable => new NotSupportedException(failure.Message, failure),
			RemoteConnectionFailure.TerminalRefused => new NotSupportedException(failure.Message, failure),
			RemoteConnectionFailure.InvalidProfile => new IOException(failure.Message, failure),
			RemoteConnectionFailure.HostKeyStoreUnusable => new IOException(failure.Message, failure),
			RemoteConnectionFailure.CertificateStoreUnusable => new IOException(failure.Message, failure),
			RemoteConnectionFailure.SecretStoreFailed => new IOException(failure.Message, failure),
			RemoteConnectionFailure.ConnectionFailed => new IOException(failure.Message, failure),
			RemoteConnectionFailure.TunnelFailed => new IOException(failure.Message, failure),
			RemoteConnectionFailure.JumpHostFailed => new IOException(failure.Message, failure),
			_ => new IOException(failure.Message, failure),
		};
}
