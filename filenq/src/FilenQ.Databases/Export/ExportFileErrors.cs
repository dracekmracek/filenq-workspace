// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Databases.Export;

/// <summary>Tells what kind of failure of the file system an exception is, by what the runtime reports on Windows and on systems that report an error number.</summary>
internal static class ExportFileErrors
{
	// HRESULT_FROM_WIN32 of ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION, ERROR_HANDLE_DISK_FULL, ERROR_DISK_FULL, ERROR_INVALID_NAME, ERROR_BAD_PATHNAME, ERROR_FILENAME_EXCED_RANGE and ERROR_DIRECTORY.
	private const int SharingViolation = unchecked((int)0x80070020);
	private const int LockViolation = unchecked((int)0x80070021);
	private const int HandleDiskFull = unchecked((int)0x80070027);
	private const int DiskFull = unchecked((int)0x80070070);
	private const int InvalidName = unchecked((int)0x8007007B);
	private const int BadPathName = unchecked((int)0x800700A1);
	private const int NameTooLong = unchecked((int)0x800700CE);
	private const int NotADirectory = unchecked((int)0x8007010B);

	// The error numbers of ENOSPC and of EDQUOT (the number differs between Linux and macOS), which is what an exception holds on those systems.
	private const int NoSpace = 28;
	private const int QuotaOnLinux = 122;
	private const int QuotaOnMac = 69;

	/// <summary>The kind of failure an exception is; null when it is not a failure of the file system, which is not for this class to name.</summary>
	public static ExportFailureKind? Classify(Exception failure)
	{
		ArgumentNullException.ThrowIfNull(failure);

		return failure switch
		{
			ExportFileException file => file.Kind,
			UnauthorizedAccessException => ExportFailureKind.AccessDenied,
			DirectoryNotFoundException => ExportFailureKind.FolderMissing,
			PathTooLongException => ExportFailureKind.InvalidPath,
			FileNotFoundException => ExportFailureKind.FileError,
			IOException io => ClassifyInputOutput(io.HResult),
			_ => null,
		};
	}

	private static ExportFailureKind ClassifyInputOutput(int hresult) => hresult switch
	{
		DiskFull or HandleDiskFull or NoSpace or QuotaOnLinux or QuotaOnMac => ExportFailureKind.DiskFull,
		SharingViolation or LockViolation => ExportFailureKind.FileLocked,
		InvalidName or BadPathName or NameTooLong or NotADirectory => ExportFailureKind.InvalidPath,
		_ => ExportFailureKind.FileError,
	};
}
