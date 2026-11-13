// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Runtime.InteropServices;
using FilenQ.Secrets.Windows.Credentials;

namespace FilenQ.Secrets.Windows.Tests;

/// <summary>
/// A wrong field order or type in the declaration of CREDENTIALW would corrupt memory only on Windows, where nobody has run it. This test compares
/// the declared structure, on whatever platform the tests run, with the layout that follows from the field list in Microsoft's reference page
/// (wincred.h) and the C alignment rules. It cannot show that the page and the real header agree; it shows that the declaration agrees with the page.
/// </summary>
[TestClass]
public sealed class NativeCredentialLayoutTests
{
	[TestMethod]
	public void The_declared_structure_has_the_size_and_offsets_that_the_documented_fields_imply()
	{
		int pointer = IntPtr.Size;

		// Field list of CREDENTIALW: DWORD Flags; DWORD Type; LPWSTR TargetName; LPWSTR Comment; FILETIME LastWritten (two DWORDs, alignment 4);
		// DWORD CredentialBlobSize; LPBYTE CredentialBlob; DWORD Persist; DWORD AttributeCount; PCREDENTIAL_ATTRIBUTEW Attributes;
		// LPWSTR TargetAlias; LPWSTR UserName.
		int flags = 0;
		int type = flags + 4;
		int targetName = Align(type + 4, pointer);
		int comment = targetName + pointer;
		int lastWrittenLow = comment + pointer;
		int lastWrittenHigh = lastWrittenLow + 4;
		int blobSize = lastWrittenHigh + 4;
		int blob = Align(blobSize + 4, pointer);
		int persist = blob + pointer;
		int attributeCount = persist + 4;
		int attributes = Align(attributeCount + 4, pointer);
		int targetAlias = attributes + pointer;
		int userName = targetAlias + pointer;
		int size = Align(userName + pointer, pointer);

		Assert.AreEqual(size, Marshal.SizeOf<NativeCredential>(), "size");
		AssertOffset(nameof(NativeCredential.Flags), flags);
		AssertOffset(nameof(NativeCredential.Type), type);
		AssertOffset(nameof(NativeCredential.TargetName), targetName);
		AssertOffset(nameof(NativeCredential.Comment), comment);
		AssertOffset(nameof(NativeCredential.LastWrittenLow), lastWrittenLow);
		AssertOffset(nameof(NativeCredential.LastWrittenHigh), lastWrittenHigh);
		AssertOffset(nameof(NativeCredential.CredentialBlobSize), blobSize);
		AssertOffset(nameof(NativeCredential.CredentialBlob), blob);
		AssertOffset(nameof(NativeCredential.Persist), persist);
		AssertOffset(nameof(NativeCredential.AttributeCount), attributeCount);
		AssertOffset(nameof(NativeCredential.Attributes), attributes);
		AssertOffset(nameof(NativeCredential.TargetAlias), targetAlias);
		AssertOffset(nameof(NativeCredential.UserName), userName);
	}

	[TestMethod]
	public void On_a_64_bit_process_the_structure_is_80_bytes_with_the_numbers_of_the_c_header()
	{
		// The same layout, written out as literals so that an error in the arithmetic above cannot hide an error in the declaration.
		if (IntPtr.Size != 8)
		{
			Assert.Inconclusive("The literal 64-bit layout applies to a 64-bit process; FilenQ targets x64 and ARM64 only.");
			return;
		}

		Assert.AreEqual(80, Marshal.SizeOf<NativeCredential>());
		AssertOffset(nameof(NativeCredential.Flags), 0);
		AssertOffset(nameof(NativeCredential.Type), 4);
		AssertOffset(nameof(NativeCredential.TargetName), 8);
		AssertOffset(nameof(NativeCredential.Comment), 16);
		AssertOffset(nameof(NativeCredential.LastWrittenLow), 24);
		AssertOffset(nameof(NativeCredential.LastWrittenHigh), 28);
		AssertOffset(nameof(NativeCredential.CredentialBlobSize), 32);
		AssertOffset(nameof(NativeCredential.CredentialBlob), 40);
		AssertOffset(nameof(NativeCredential.Persist), 48);
		AssertOffset(nameof(NativeCredential.AttributeCount), 52);
		AssertOffset(nameof(NativeCredential.Attributes), 56);
		AssertOffset(nameof(NativeCredential.TargetAlias), 64);
		AssertOffset(nameof(NativeCredential.UserName), 72);
	}

	[TestMethod]
	public void The_constants_are_the_ones_of_the_reference_pages()
	{
		// CRED_TYPE_GENERIC = 1 and CRED_PERSIST_LOCAL_MACHINE = 2 (the reference page of CREDENTIALW), CRED_MAX_CREDENTIAL_BLOB_SIZE = 5 * 512.
		Assert.AreEqual(1u, NativeMethods.CredTypeGeneric);
		Assert.AreEqual(2u, NativeMethods.CredPersistLocalMachine);
		Assert.AreEqual(2560, NativeMethods.MaxCredentialBlobSize);

		// The error codes of Microsoft's "System Error Codes" lists.
		Assert.AreEqual(5, Win32Errors.AccessDenied);
		Assert.AreEqual(87, Win32Errors.InvalidParameter);
		Assert.AreEqual(1004, Win32Errors.InvalidFlags);
		Assert.AreEqual(1168, Win32Errors.NotFound);
		Assert.AreEqual(1312, Win32Errors.NoSuchLogonSession);
		Assert.AreEqual(2202, Win32Errors.BadUserName);
	}

	private static void AssertOffset(string field, int expected)
		=> Assert.AreEqual(expected, (int)Marshal.OffsetOf<NativeCredential>(field), field);

	private static int Align(int offset, int alignment)
		=> (offset + alignment - 1) / alignment * alignment;
}
