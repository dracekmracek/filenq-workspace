// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace FilenQ.Secrets.Windows.Credentials;

/// <summary>
/// <see cref="ICredentialApi"/> over the Windows Credential Manager (generic credentials, persisted for this user on this computer only).
/// Nothing in it was ever executed: it is compiled on macOS and its tests run only on Windows
/// (<c>docs/DECISIONS/ADR-002-windows-secret-storage.md</c>).
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class NativeCredentialApi : ICredentialApi
{
	/// <summary>
	/// The user name written to every credential. Microsoft's documentation says the Credential Manager ignores it for generic credentials; it is
	/// there so that the entry is recognizable in the Windows credential list.
	/// </summary>
	private const string UserName = "FilenQ";

	public CredentialReadResult Read(string targetName)
	{
		if (!NativeMethods.CredRead(targetName, NativeMethods.CredTypeGeneric, 0, out nint handle))
			return new CredentialReadResult(Marshal.GetLastPInvokeError(), null);

		try
		{
			NativeCredential* credential = (NativeCredential*)handle;
			int size = checked((int)credential->CredentialBlobSize);
			if (size == 0 || credential->CredentialBlob is null)
				return new CredentialReadResult(Win32Errors.Success, []);

			Span<byte> native = new(credential->CredentialBlob, size);
			byte[] data = native.ToArray();

			// The block belongs to this call until CredFree; do not leave the secret in memory that the allocator hands out again.
			native.Clear();
			return new CredentialReadResult(Win32Errors.Success, data);
		}
		finally
		{
			NativeMethods.CredFree(handle);
		}
	}

	public int Write(string targetName, byte[] data)
	{
		fixed (char* target = targetName)
		fixed (char* user = UserName)
		fixed (byte* blob = data)
		{
			NativeCredential credential = default;
			credential.Type = NativeMethods.CredTypeGeneric;
			credential.TargetName = target;
			credential.CredentialBlobSize = (uint)data.Length;
			credential.CredentialBlob = blob;
			credential.Persist = NativeMethods.CredPersistLocalMachine;
			credential.UserName = user;

			return NativeMethods.CredWrite(&credential, 0) ? Win32Errors.Success : Marshal.GetLastPInvokeError();
		}
	}

	public int Delete(string targetName)
		=> NativeMethods.CredDelete(targetName, NativeMethods.CredTypeGeneric, 0) ? Win32Errors.Success : Marshal.GetLastPInvokeError();
}
