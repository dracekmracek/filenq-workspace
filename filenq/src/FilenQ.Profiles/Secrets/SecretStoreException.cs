// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Profiles.Secrets;

/// <summary>Why an <see cref="ISecretStore"/> could not do what it was asked.</summary>
public enum SecretStoreFailure
{
	/// <summary>The store failed for a reason that fits none of the other values; <see cref="SecretStoreException.NativeError"/> may say more.</summary>
	Failed = 0,

	/// <summary>The store cannot be used in this session, for example because the operating system has no credential set for the logon session.</summary>
	Unavailable = 1,

	/// <summary>The operating system refused access to the store.</summary>
	AccessDenied = 2,

	/// <summary>A stored value cannot be interpreted: something other than this application changed or wrote it.</summary>
	InvalidData = 3,
}

/// <summary>
/// An <see cref="ISecretStore"/> failed. The message names the operation and the kind of failure and never contains a secret, a key or a
/// reference, so it can be shown to the user and logged.
/// </summary>
public sealed class SecretStoreException(SecretStoreFailure failure, string message, int nativeError = 0)
	: InvalidOperationException(message)
{
	public SecretStoreFailure Failure { get; } = failure;

	/// <summary>The error code of the operating system (a Win32 error on Windows), or 0 when the failure has none.</summary>
	public int NativeError { get; } = nativeError;
}
