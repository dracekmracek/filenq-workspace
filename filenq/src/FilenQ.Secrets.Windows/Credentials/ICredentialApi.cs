// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Secrets.Windows.Credentials;

/// <summary>
/// The three operations the secret store needs from the Windows credential API, with Win32 error codes as results. The seam exists so that the
/// store's own logic (names, encoding, limits, error mapping, clearing of buffers) is tested on every operating system with a fake, while the
/// native implementation is tested only on Windows.
/// </summary>
internal interface ICredentialApi
{
	/// <summary>Reads the data of the credential with this target name.</summary>
	CredentialReadResult Read(string targetName);

	/// <summary>Creates the credential or replaces the existing one. Returns 0 or a Win32 error code. The caller clears <paramref name="data"/> afterwards.</summary>
	int Write(string targetName, byte[] data);

	/// <summary>Deletes the credential. Returns 0 or a Win32 error code; <see cref="Win32Errors.NotFound"/> when there was none.</summary>
	int Delete(string targetName);
}

/// <summary>The outcome of a read: a Win32 error code (0 for success) and, on success, the data of the credential.</summary>
internal readonly record struct CredentialReadResult(int Error, byte[]? Data);

/// <summary>The Win32 error codes the store reacts to. Values from Microsoft's "System Error Codes" lists, checked on 2026-11-13.</summary>
internal static class Win32Errors
{
	public const int Success = 0;

	public const int AccessDenied = 5;

	public const int InvalidParameter = 87;

	public const int InvalidFlags = 1004;

	public const int NotFound = 1168;

	public const int NoSuchLogonSession = 1312;

	public const int BadUserName = 2202;
}
