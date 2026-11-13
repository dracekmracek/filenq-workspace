// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace Files.App.Workspace.Hosts
{
	/// <summary>
	/// Every text the Hosts tab shows. FilenQ's own texts are not in the upstream resource file (that file is upstream-owned and
	/// localized by its community), so they are English only for now; this class is the single place to move them from.
	/// </summary>
	/// <remarks>
	/// The members are static properties, not constants, because the page binds to them with <c>x:Bind</c>; binding to a static property
	/// is a form that upstream XAML already uses (<c>root:App.AppModel</c>), binding to a constant is not.
	/// </remarks>
	internal static class HostsText
	{
		public static string TabHeader => "Hosts";

		public static string ActionDescription => "Open the list of saved hosts";

		public static string AddHost => "Add host";

		public static string EditHost => "Edit host";

		public static string RemoveHost => "Remove host";

		public static string FilterPlaceholder => "Filter by name, address or label";

		public static string Loading => "Loading hosts...";

		public static string NoHosts => "No hosts yet. Add one to keep its connections together.";

		public static string NoMatch => "No host matches the filter.";

		/// <summary>A format: {0} hosts are shown of {1} that match.</summary>
		public static string ShowingFirst => "Showing the first {0:N0} of {1:N0} hosts. Type in the filter to find the others.";

		/// <summary>A format: {0} hosts match the filter of {1} hosts.</summary>
		public static string MatchCount => "{0:N0} of {1:N0} hosts match.";

		public static string NoConnections => "No connections yet";

		public static string Production => "PRODUCTION";

		public static string Save => "Save";

		public static string Cancel => "Cancel";

		public static string Remove => "Remove";

		public static string RemoveTitle => "Remove host?";

		public static string RemoveMessage => "\"{0}\" and its saved connections are removed from the list. Nothing on the server changes.";

		public static string RemoveFailedTitle => "The host was not removed";

		public static string RestoreBackup => "Restore the previous version";

		public static string RestoreBackupTitle => "Restore the previous version?";

		public static string RestoreBackupMessage => "The host list is replaced by the version that was saved before the last change. The current file is kept under another name.";

		public static string StartFresh => "Start with an empty list";

		public static string StartFreshTitle => "Start with an empty list?";

		public static string StartFreshMessage => "The current host list file is kept under another name and is not used any more. You can add your hosts again.";

		public static string ActionFailedTitle => "The host list was not changed";

		public static string UnreadableTitle => "The host list cannot be used";

		public static string NewerVersionTitle => "The host list was saved by a newer version";

		public static string NewerVersionMessage => "Update the application to use it. Starting with an empty list keeps the newer file under another name.";

		public static string ReadFailedTitle => "The host list could not be read";

		public static string ReadFailedMessage => "The file could not be opened. Check that you have access to the application data folder, then reopen this tab.";

		public static string ChangedElsewhere => "This host was changed in another window after it was opened here. Close this dialog and open the host again.";

		public static string Missing => "This host no longer exists. Close this dialog; the list shows what is saved.";

		public static string Busy => "The host list is in use by another window. Try again in a moment.";

		public static string SaveFailed => "The host list could not be saved. Check that you have access to the application data folder.";

		public static string UsedByOthers => "Other hosts connect through this one: {0}. Change those first.";

		public static string NameHeader => "Name";

		public static string NamePlaceholder => "For example web-01";

		public static string AddressHeader => "Address";

		public static string AddressPlaceholder => "DNS name or IP address, without port";

		public static string EnvironmentHeader => "Environment";

		public static string LabelsHeader => "Labels";

		public static string LabelsPlaceholder => "Separated by commas, for example web, europe";

		public static string FolderHeader => "Local folder to open";

		public static string FolderPlaceholder => "Optional";

		public static string NotesHeader => "Notes";

		public static string EnvironmentUnspecified => "Not specified";

		public static string EnvironmentDevelopment => "Development";

		public static string EnvironmentTest => "Test";

		public static string EnvironmentProduction => "Production";
	}
}
