// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Databases.Export;

/// <summary>
/// What a person is told for each kind of failure of an export, in one place. Each message says what happened and what can be done about it, and where a file would have been kept it says that
/// nothing was: an export is never half done under the name that was chosen.
/// </summary>
internal static class ExportFailures
{
	private const string NothingKept = " Nothing was kept.";

	/// <summary>The words for a failure that is not the database's: those of the file and of the request. A failure of the database is told by <see cref="FromSource"/>.</summary>
	public static ExportFailure For(ExportFailureKind kind) => kind switch
	{
		ExportFailureKind.NotConnected => new(kind, "There is no database connection", "Connect to the database before exporting."),
		ExportFailureKind.Busy => new(kind, "An export is already running", "Wait until it is done, or stop it, before starting another."),
		ExportFailureKind.ConnectionEnded => new(kind, "The connection ended", "The connection to the database ended while the rows were being written, and the export was stopped." + NothingKept + " Connect again and export again."),
		ExportFailureKind.InvalidPath => new(kind, "The file name cannot be used", "That is not a name that a file can have here. Choose the folder and the name again."),
		ExportFailureKind.FolderMissing => new(kind, "The folder does not exist", "An export does not make folders. Make the folder, or choose another one."),
		ExportFailureKind.TargetIsFolder => new(kind, "That is a folder, not a file", "Choose a name for the file inside it."),
		ExportFailureKind.TargetExists => new(kind, "The file already exists", "Choose another name, or say that the file may be replaced."),
		ExportFailureKind.AccessDenied => new(kind, "The file cannot be written there", "This account may not write in that folder, or the file is marked read-only. Choose another folder." + NothingKept),
		ExportFailureKind.FileLocked => new(kind, "The file is in use", "Another program has the file open; a spreadsheet does that. Close it there, or choose another name." + NothingKept),
		ExportFailureKind.DiskFull => new(kind, "The disk is full", "There is not enough room for the file. Free some space, or choose another disk." + NothingKept),
		ExportFailureKind.FileError => new(kind, "The file could not be written", "The file system reported an error while the file was written. Try another folder; if it happens again, the log tells what kind of error it was." + NothingKept),
		ExportFailureKind.TableMissing => new(kind, "The table is not there any more", "The schema has no such table or view; it may have been dropped or renamed. Refresh the list of objects."),
		ExportFailureKind.InvalidStatement => new(kind, "Only one statement can be exported", "The text must be exactly one statement, and must not hold a NUL character. Select the one to export, or take the others away."),
		ExportFailureKind.NoColumns => new(kind, "There is nothing to write", "The result has no columns, so a file would be empty." + NothingKept),
		ExportFailureKind.Unexpected => new(kind, "The export failed", "Something went wrong while the rows were exported." + NothingKept + " If it happens again, the log tells what it was."),
		_ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "A failure of the database is told by FromSource."),
	};

	/// <summary>The words for a failure of the database or of the server: those of <see cref="DatabaseFailureDescription.DescribeExport"/>.</summary>
	public static ExportFailure FromSource(Exception failure)
	{
		DatabaseFailureDescription description = DatabaseFailureDescription.DescribeExport(failure);

		return new ExportFailure(ExportFailureKind.SourceFailed, description.Title, description.Message + NothingKept);
	}
}
