// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace FilenQ.Shared;

/// <summary>
/// Puts a finished file in the place of an older one so that a reader gets the old file or the new one, and so that a reader that is still at work does not keep the writer out. This one source
/// file is compiled into each library that saves a file this way (Profiles, Workspace.Storage, Connections): they do not depend on each other, so it is not a library of its own.
/// </summary>
/// <remarks>
/// On Unix a rename over a file that others have open works, and those readers go on with the old file. On Windows <c>File.Move(overwrite: true)</c> fails with "access denied" for as long as
/// any handle is open on the destination, even a handle that allows deleting (a probe on a Windows runner replaced 10 of 100 files with three readers at work), and <c>File.Replace</c> leaves
/// the name without a file for a moment, so that a reader finds none (757 reads in that probe). Windows 10 version 1607 has a rename with the semantics of Unix on NTFS: it replaced 100 of 100
/// without a failure for the writer or for the readers. Where it is not there (an older Windows, another file system) the ordinary move is used, and the caller's retry covers a short hold.
/// </remarks>
internal static unsafe partial class AtomicFile
{
	private const uint Delete = 0x00010000;
	private const uint Synchronize = 0x00100000;
	private const uint ShareAll = 0x00000007;
	private const uint OpenExisting = 3;
	private const uint FileFlagBackupSemantics = 0x02000000;
	private const uint FileFlagOpenReparsePoint = 0x00200000;
	private const int FileRenameInfoEx = 22;
	private const uint RenameReplaceIfExists = 0x1;
	private const uint RenamePosixSemantics = 0x2;

	/// <summary>Moves <paramref name="source"/> to <paramref name="destination"/> and replaces what is there.</summary>
	public static void Replace(string source, string destination)
	{
		ArgumentException.ThrowIfNullOrEmpty(source);
		ArgumentException.ThrowIfNullOrEmpty(destination);

		if (OperatingSystem.IsWindows() && TryRenameLikeUnix(source, destination))
			return;

		File.Move(source, destination, overwrite: true);
	}

	/// <summary>False when the rename did not happen, for whatever reason; the caller then does the ordinary move, which fails the way that its callers already expect.</summary>
	[SupportedOSPlatform("windows")]
	private static bool TryRenameLikeUnix(string source, string destination)
	{
		string target = ToVerbatim(destination);

		using SafeFileHandle handle = NativeMethods.CreateFile(ToVerbatim(source), Delete | Synchronize, ShareAll, 0, OpenExisting, FileFlagBackupSemantics | FileFlagOpenReparsePoint, 0);

		if (handle.IsInvalid)
			return false;

		// FILE_RENAME_INFO: the flags (4 bytes), the root directory (a pointer), the length of the name in bytes (4 bytes), and then the name.
		int nameOffset = IntPtr.Size is 8 ? 20 : 12;
		int lengthOffset = IntPtr.Size is 8 ? 16 : 8;
		byte[] buffer = new byte[nameOffset + (target.Length * sizeof(char)) + sizeof(char)];

		fixed (byte* start = buffer)
		{
			*(uint*)start = RenameReplaceIfExists | RenamePosixSemantics;
			*(int*)(start + lengthOffset) = target.Length * sizeof(char);

			target.AsSpan().CopyTo(new Span<char>(start + nameOffset, target.Length));

			return NativeMethods.SetFileInformationByHandle(handle, FileRenameInfoEx, start, (uint)buffer.Length);
		}
	}

	/// <summary>The path in the form that Windows takes as it stands: no limit of 260 characters and no change of the separators.</summary>
	private static string ToVerbatim(string path)
	{
		string full = Path.GetFullPath(path);

		if (full.StartsWith(@"\\?\", StringComparison.Ordinal))
			return full;

		return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
	}

	private static partial class NativeMethods
	{
		[LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
		[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
		public static partial SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode, nint securityAttributes, uint creationDisposition, uint flagsAndAttributes, nint templateFile);

		[LibraryImport("kernel32.dll", SetLastError = true)]
		[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
		[return: MarshalAs(UnmanagedType.Bool)]
		public static partial bool SetFileInformationByHandle(SafeFileHandle file, int fileInformationClass, byte* information, uint bufferSize);
	}
}
