// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace Files.App.Workspace.Transfers
{
	/// <summary>
	/// Every text the Transfers tab and the commands that start transfers show. FilenQ's own texts are not in the upstream resource file (that file is upstream-owned and
	/// localized by its community), so they are English only for now; this class is the single place to move them from.
	/// </summary>
	/// <remarks>
	/// The members are static properties, not constants, because the page binds to them with <c>x:Bind</c>; binding to a static property is a form that upstream XAML already uses.
	/// </remarks>
	internal static class TransfersText
	{
		public static string TabHeader => "Transfers";

		public static string ActionDescription => "Open the list of transfers between this computer and servers";

		public static string DownloadLabel => "Download from server...";

		public static string DownloadDescription => "Download the selected items of a server to a folder of this computer";

		public static string UploadFileLabel => "Upload a file to server...";

		public static string UploadFileDescription => "Upload a file of this computer to the folder of the server that is open";

		public static string UploadFolderLabel => "Upload a folder to server...";

		public static string UploadFolderDescription => "Upload a folder of this computer, with everything in it, to the folder of the server that is open";

		public static string CancelAll => "Cancel all";

		public static string CancelAllTip => "Stop every transfer that has not finished";

		public static string RetryFailed => "Retry failed";

		public static string RetryFailedTip => "Start the transfers that failed or ended with errors again";

		public static string ClearFinished => "Clear finished";

		public static string ClearFinishedTip => "Take the transfers that ended out of the list";

		public static string Cancel => "Cancel";

		public static string Retry => "Retry";

		public static string RemoveFromList => "Remove from the list";

		public static string Details => "Details";

		public static string Close => "Close";

		public static string Empty => "No transfers yet. In a folder of a server, use the commands Download from server and Upload to server (the command palette finds them).";

		public static string Loading => "Loading transfers...";

		// ---- The line of a transfer ----

		/// <summary>A format: {0} is the source and {1} the destination.</summary>
		public static string FromTo => "From {0} to {1}";

		/// <summary>A format: {0} is the name of the server's login and {1} the path on it.</summary>
		public static string OnServer => "{0}:{1}";

		public static string StateWaiting => "Waiting";

		public static string StateConnecting => "Connecting...";

		public static string StateRunning => "Transferring";

		public static string StateCompleted => "Done";

		public static string StateCompletedWithErrors => "Done, but some items failed";

		public static string StateFailed => "Failed";

		public static string StateCanceled => "Canceled";

		/// <summary>A format: {0} is the time of day at which the next try starts.</summary>
		public static string StateRetrying => "Will try again at {0}";

		/// <summary>A format: {0} is how much was moved and {1} how big it is.</summary>
		public static string BytesOfTotal => "{0} of {1}";

		/// <summary>A format: {0} is the speed, as a size.</summary>
		public static string PerSecond => "{0}/s";

		/// <summary>A format: {0} is the time that is left, as hours:minutes:seconds.</summary>
		public static string TimeLeft => "{0} left";

		/// <summary>A format: {0} is a number of files that are done.</summary>
		public static string FilesDone => "{0:N0} files done";

		/// <summary>A format: {0} is a number of entries that were left out.</summary>
		public static string FilesSkipped => "{0:N0} left out";

		/// <summary>A format: {0} is a number of entries that failed.</summary>
		public static string FilesFailed => "{0:N0} failed";

		/// <summary>A format: {0} is a number of folders that were created.</summary>
		public static string FoldersCreated => "{0:N0} folders created";

		/// <summary>A format: {0} is how many bytes were already there from an interrupted try and were not sent again.</summary>
		public static string Resumed => "continued after {0}";

		/// <summary>A format: {0} is the title of the last failure.</summary>
		public static string LastFailure => "Last failure: {0}";

		// ---- The summary above the list ----

		/// <summary>A format: {0} is a number of transfers that run.</summary>
		public static string SummaryRunning => "{0:N0} running";

		/// <summary>A format: {0} is a number of transfers that wait.</summary>
		public static string SummaryWaiting => "{0:N0} waiting";

		/// <summary>A format: {0} is a number of transfers that failed or ended with errors.</summary>
		public static string SummaryFailed => "{0:N0} failed";

		/// <summary>A format: {0} is a number of transfers that are done.</summary>
		public static string SummaryDone => "{0:N0} done";

		/// <summary>A format: {0} is a number of transfers that were canceled.</summary>
		public static string SummaryCanceled => "{0:N0} canceled";

		/// <summary>A format: {0} is the speed of everything that runs, as a size.</summary>
		public static string SummarySpeed => "{0}/s in all";

		// ---- Starting transfers ----

		public static string ConflictTitle => "Some items are there already";

		public static string ConflictMessage => "What should happen to the files that exist at the destination already? Folders are merged either way.";

		public static string ConflictSkip => "Skip existing";

		public static string ConflictReplace => "Replace";

		public static string NotStartedTitle => "Some transfers were not started";

		public static string NotOnServer => "The selected items are not in a folder of a server.";

		public static string NoName => "An item has no name that can be used on the other side, so it cannot be transferred.";

		public static string QueueFull => "The list holds as many transfers as it takes. Wait until some have finished, or clear the finished ones.";

		public static string NotStarted => "The transfer could not be started. Open the folder again and try once more; if it happens again, the log tells what it was.";

		// ---- Details of a transfer ----

		/// <summary>A format: {0} is the name of the transfer.</summary>
		public static string DetailsTitle => "Details of {0}";

		/// <summary>A format: {0} is the number of entries that failed.</summary>
		public static string DetailsFailedHeader => "Failed ({0:N0})";

		/// <summary>A format: {0} is the number of entries that were left out.</summary>
		public static string DetailsSkippedHeader => "Left out ({0:N0})";

		/// <summary>A format: {0} is how many entries are not in the list that is shown.</summary>
		public static string DetailsMore => "and {0:N0} more that are not listed";

		public static string SkippedSymbolicLink => "a link: links are not followed";

		public static string SkippedSpecialFile => "not a regular file";

		public static string SkippedExistingFile => "it is there already";
	}
}
