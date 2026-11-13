// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Runtime.InteropServices;

namespace FilenQ.Secrets.Windows.Credentials;

/// <summary>
/// The credential functions of advapi32.dll. Signatures follow Microsoft's reference pages of CredReadW, CredWriteW, CredDeleteW and
/// CredFree (wincred.h), read on 2026-11-13. The functions are declared with <see cref="LibraryImportAttribute"/> so that the marshalling
/// is generated at build time (no runtime code generation, NativeAOT friendly), and the library is looked up in the system directory only.
/// </summary>
internal static unsafe partial class NativeMethods
{
	private const string Library = "advapi32.dll";

	/// <summary>CRED_TYPE_GENERIC: a credential that no authentication package uses; the data is whatever the application stores.</summary>
	internal const uint CredTypeGeneric = 1;

	/// <summary>
	/// CRED_PERSIST_LOCAL_MACHINE: kept for later logon sessions of this user on this computer and not visible to logon sessions of the user on
	/// other computers. CRED_PERSIST_ENTERPRISE would be visible on other computers, and is not used.
	/// </summary>
	internal const uint CredPersistLocalMachine = 2;

	/// <summary>CRED_MAX_CREDENTIAL_BLOB_SIZE: the most bytes of data one credential may carry (5 * 512).</summary>
	internal const int MaxCredentialBlobSize = 5 * 512;

	[LibraryImport(Library, EntryPoint = "CredReadW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
	[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
	[return: MarshalAs(UnmanagedType.Bool)]
	internal static partial bool CredRead(string targetName, uint type, uint flags, out nint credential);

	[LibraryImport(Library, EntryPoint = "CredWriteW", SetLastError = true)]
	[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
	[return: MarshalAs(UnmanagedType.Bool)]
	internal static partial bool CredWrite(NativeCredential* credential, uint flags);

	[LibraryImport(Library, EntryPoint = "CredDeleteW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
	[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
	[return: MarshalAs(UnmanagedType.Bool)]
	internal static partial bool CredDelete(string targetName, uint type, uint flags);

	[LibraryImport(Library, EntryPoint = "CredFree")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
	internal static partial void CredFree(nint buffer);
}

/// <summary>
/// CREDENTIALW. The field order and types are those of the structure in wincred.h; the compiler adds the same padding the C compiler does
/// (the pointer fields are aligned to their size). FILETIME is two 32-bit values here because its alignment in C is 4, not 8, which matters
/// on a 32-bit process. A test compares the size and every offset with the layout derived from the documentation.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct NativeCredential
{
	public uint Flags;

	public uint Type;

	public char* TargetName;

	public char* Comment;

	public uint LastWrittenLow;

	public uint LastWrittenHigh;

	public uint CredentialBlobSize;

	public byte* CredentialBlob;

	public uint Persist;

	public uint AttributeCount;

	public void* Attributes;

	public char* TargetAlias;

	public char* UserName;
}
