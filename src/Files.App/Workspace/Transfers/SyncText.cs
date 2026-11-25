// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles.Sync;
using System.Globalization;

namespace Files.App.Workspace.Transfers
{
	/// <summary>
	/// Every text of the dialog that synchronizes a folder of a server with a folder of this computer. As with <see cref="TransfersText"/>, FilenQ's own texts are English only for now, and this class is the
	/// single place to move them from.
	/// </summary>
	internal static class SyncText
	{
		public static string Label => "Synchronize with a folder of this computer...";

		public static string Description => "Compare the folder of the server that is open with a folder of this computer, see what would be copied or deleted, and do it after you confirm";

		public static string Title => "Synchronize folders";

		public static string NotStartedTitle => "The synchronization could not be started";

		public static string NotOnServer => "Open a folder of a server first: the synchronization starts from the folder that is open.";

		public static string NotStarted => "Something went wrong while the synchronization was prepared. Try again; if it happens again, the log tells what it was.";

		public static string ThisComputer => "This computer";

		public static string Server => "Server";

		// ---- The options ----

		public static string DirectionHeader => "What to do";

		public static string ToServer => "Copy to the server: what is new or changed on this computer is sent";

		public static string ToComputer => "Copy to this computer: what is new or changed on the server is fetched";

		public static string BothWays => "Both ways: new files go both ways, and of a changed file the newer one wins. Nothing is deleted";

		public static string DeleteOrphansToServer => "Also delete from the server what is not on this computer (a mirror)";

		public static string DeleteOrphansToComputer => "Also delete from this computer what is not on the server (a mirror)";

		public static string OverwriteNewer => "Replace files that are newer at the destination too";

		public static string CompareHeader => "Compare files by";

		public static string CompareSizeAndTime => "Size and modification time";

		public static string CompareSize => "Size only";

		public static string CompareTime => "Modification time only";

		public static string ExcludeHeader => "Leave out (one mask per line)";

		public static string ExcludePlaceholder => "*.tmp\nnode_modules/\n/cache/*.dat";

		public static string ExcludeHelp => "* stands for any characters except /, ? for one character and ** for any characters including /. A mask that ends in / matches folders only; a mask that starts with / starts at the synchronized folder.";

		public static string BadMask => "One of the masks cannot be used. A mask must not be empty or longer than 512 characters, and there can be at most 1,000 of them.";

		public static string DriveRoot => "A mirror that deletes from this computer needs a folder, not the top of a drive. Pick the folder that is to be made like the one on the server.";

		public static string Compare => "Compare";

		public static string CompareAgain => "Compare again";

		public static string Cancel => "Cancel";

		public static string Back => "Back";

		public static string Close => "Close";

		// ---- The comparison ----

		public static string Scanning => "Comparing the folders. Nothing is changed.";

		/// <summary>A format: {0} folders looked at, {1} entries seen, {2} changes planned.</summary>
		public static string ScanProgress => "{0} folders looked at, {1} entries seen, {2} changes planned";

		// ---- The review ----

		public static string Alike => "The two folders are alike. There is nothing to do.";

		public static string NothingToDo => "There is nothing that can be done without a decision of yours.";

		/// <summary>A format: {0} is a count and {1} the size.</summary>
		public static string SummarySend => "{0} files to send ({1})";

		/// <summary>A format: {0} is a count and {1} the size.</summary>
		public static string SummaryFetch => "{0} files to fetch ({1})";

		public static string SummaryFolders => "{0} folders to create";

		public static string SummaryDeleteFiles => "{0} files to DELETE";

		public static string SummaryDeleteFolders => "{0} folders to DELETE";

		public static string SummaryAlike => "{0} files are the same on both sides";

		public static string SummaryExcluded => "{0} entries are left out by your masks";

		public static string SummaryLeftOut => "{0} links and special files are never copied, followed or deleted";

		public static string ProblemsHeader => "{0} items need a decision of yours and are not touched";

		public static string ListedHeader => "What would be done, what removes something first";

		public static string ListedMore => "...and {0} more that are done as well";

		public static string FolderItself => "(the folder itself)";

		public static string TimesNotCompared => "Some files are compared by size only: the server does not give exact times, or cannot keep the time of a file. A file that has the same size but other content will not be found.";

		public static string EmptySource => "The folder that the other side is made to look like is EMPTY. Going on deletes everything that the other side holds in these folders.";

		public static string EmptySourceConfirm => "I understand that everything will be deleted";

		public static string LocalDeletePermanent => "Files that are deleted on this computer are removed for good. They do not go to the Recycle Bin.";

		public static string Synchronize => "Synchronize";

		public static string DeleteAndSynchronize => "Delete and synchronize";

		// ---- The run ----

		public static string Running => "Synchronizing. Closing the window of the application stops it.";

		/// <summary>A format: {0} done and {1} in all.</summary>
		public static string RunProgress => "{0} of {1} done";

		/// <summary>A format: {0} moved and {1} to move.</summary>
		public static string RunBytes => "{0} of {1}";

		/// <summary>A format: {0} is a count.</summary>
		public static string RunFailed => "{0} failed so far";

		// ---- The result ----

		public static string DoneTitle => "Synchronization finished";

		public static string StoppedTitle => "Synchronization stopped";

		public static string StoppedCanceled => "It was stopped on your request. What was done stays as it is. Compare again to see what is left.";

		public static string StoppedFailed => "It was stopped because the connection or the server failed. What was done stays as it is. Compare again to see what is left.";

		public static string DoneNothingFailed => "Everything in the plan was done.";

		/// <summary>A format: {0} is a count.</summary>
		public static string DoneFailures => "{0} changes could not be made. They are listed with the reason; nothing else was touched.";

		/// <summary>A format: {0} is a count.</summary>
		public static string DoneSent => "{0} files sent";

		/// <summary>A format: {0} is a count.</summary>
		public static string DoneFetched => "{0} files fetched";

		/// <summary>A format: {0} is a count.</summary>
		public static string DoneFoldersCreated => "{0} folders created";

		/// <summary>A format: {0} is a count.</summary>
		public static string DoneFilesDeleted => "{0} files deleted";

		/// <summary>A format: {0} is a count.</summary>
		public static string DoneFoldersDeleted => "{0} folders deleted";

		/// <summary>A format: {0} is the size.</summary>
		public static string DoneBytes => "{0} moved";

		public static string FailedHeader => "What could not be done";

		public static string FailedMore => "...and {0} more";

		/// <summary>The line of the review list for one action.</summary>
		public static string Describe(SyncAction action)
		{
			var path = action.RelativePath.Length is 0 ? FolderItself : action.RelativePath;
			var size = action.IsTransfer ? " (" + action.Size.ToSizeString() + ")" : string.Empty;

			var verb = action.Kind switch
			{
				SyncActionKind.CreateRemoteFolder => "Create folder on the server",
				SyncActionKind.CreateLocalFolder => "Create folder on this computer",
				SyncActionKind.Upload => action.Reason switch
				{
					SyncReason.Newer => "Replace on the server (newer here)",
					SyncReason.SizeDiffers => "Replace on the server (other size)",
					SyncReason.ReplacesNewer => "Replace on the server (it is NEWER there)",
					_ => "Send",
				},
				SyncActionKind.Download => action.Reason switch
				{
					SyncReason.Newer => "Replace here (newer on the server)",
					SyncReason.SizeDiffers => "Replace here (other size)",
					SyncReason.ReplacesNewer => "Replace here (it is NEWER here)",
					_ => "Fetch",
				},
				SyncActionKind.DeleteRemoteFile => "DELETE from the server",
				SyncActionKind.DeleteRemoteFolder => "DELETE folder from the server",
				SyncActionKind.DeleteLocalFile => "DELETE from this computer",
				_ => "DELETE folder from this computer",
			};

			return verb + ":  " + path + size;
		}

		/// <summary>The line of the list of what is left alone for one problem.</summary>
		public static string Describe(SyncProblem problem)
		{
			var what = problem.Kind switch
			{
				SyncProblemKind.TypeMismatch => "A file on one side, a folder on the other",
				SyncProblemKind.DestinationNewer => "Newer at the destination, not replaced",
				SyncProblemKind.Conflict => "Changed on both sides",
				SyncProblemKind.NameCollision => "Another name that differs only in case",
				SyncProblemKind.NameNotUsable => "The name cannot be used on the other side",
				SyncProblemKind.Unreadable => "Could not be read",
				_ => "Folders are nested too deeply",
			};

			return what + ":  " + (problem.RelativePath.Length is 0 ? FolderItself : problem.RelativePath);
		}

		public static string Format(string format, params object[] arguments)
			=> string.Format(CultureInfo.CurrentCulture, format, arguments);
	}
}
