// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote;

namespace Files.App.Workspace.Remote
{
	/// <summary>
	/// The texts of the permission editor of the details pane. As with <see cref="RemoteText"/>, FilenQ's own texts are not in the upstream resource file, so they are English
	/// only for now; this class is the single place to move them from.
	/// </summary>
	internal static class PermissionText
	{
		public static string Title => "Permissions";

		public static string Reading => "Reading the permissions…";

		public static string NotConnected => "The permissions are read from the server. Connect to show them.";

		public static string ConnectAndShow => "Show permissions";

		public static string Retry => "Try again";

		public static string ReadHeader => "Read";

		public static string WriteHeader => "Write";

		public static string ExecuteHeader => "Execute";

		public static string OwnerLabel => "Owner";

		public static string GroupLabel => "Group";

		public static string OthersLabel => "Others";

		public static string SpecialHeader => "Special";

		public static string SetUserIdLabel => "Run as the owner (setuid)";

		public static string SetGroupIdLabel => "Run as the group (setgid)";

		public static string StickyLabel => "Sticky: only the owner can remove";

		public static string OctalHeader => "Octal";

		public static string OctalInvalid => "Use one to four digits from 0 to 7.";

		/// <summary>A format: {0} is the owner and {1} the group, as the server names them.</summary>
		public static string Identity => "Owner {0}, group {1}.";

		/// <summary>A format: {0} is the number of the owner and {1} the number of the group.</summary>
		public static string IdentityNumbers => "Owner {0}, group {1}. The server tells numbers only.";

		public static string NotReported => "The server does not say which permissions this item has, so there is nothing to show or to change here.";

		public static string Recursive => "Apply to everything inside";

		public static string TargetsHeader => "Change";

		public static string TargetsAll => "Files and folders";

		public static string TargetsFiles => "Files only";

		public static string TargetsFolders => "Folders only";

		public static string RecursionHeader => "How";

		public static string RecursionChangedOnly => "Only the permissions I changed";

		public static string RecursionExactly => "Exactly these permissions";

		public static string ExecuteWhereUseful => "Execute only for folders and for files that are executable already";

		public static string RecursiveNote => "The folder itself is changed as well. Links inside it are not followed.";

		public static string Apply => "Apply";

		public static string Revert => "Revert";

		public static string Cancel => "Cancel";

		/// <summary>A format: {0} is the name of the folder.</summary>
		public static string ConfirmTitle => "Change the permissions inside {0}?";

		public static string ConfirmMessage => "The permissions of everything inside the folder are changed, at every level. What was changed cannot be changed back automatically.";

		public static string ConfirmButton => "Change";

		public static string Changing => "Changing the permissions…";

		/// <summary>A format: {0} is how many items were looked at and {1} how many were changed.</summary>
		public static string Progress => "{0} items checked, {1} changed";

		public static string Changed => "The permissions were changed.";

		public static string AlreadyAsWanted => "The item had these permissions already.";

		/// <summary>A format: {0} is how many items were changed and {1} how many had the permissions already.</summary>
		public static string ChangedMany => "Changed {0} items; {1} had the permissions already.";

		/// <summary>A format: {0} is how many items were not changed because they are links or special files.</summary>
		public static string Skipped => "{0} links or special files were left alone.";

		/// <summary>A format: {0} is how many items could not be changed.</summary>
		public static string SomeFailed => "{0} items could not be changed:";

		/// <summary>A format: {0} is how many items are not listed.</summary>
		public static string MoreFailures => "… and {0} more.";

		/// <summary>A format: {0} is the path of the item and {1} why it failed.</summary>
		public static string FailureLine => "{0}: {1}";

		/// <summary>A format: {0} is how many items were looked at, {1} how many were changed.</summary>
		public static string Stopped => "Stopped after {0} items. The {1} that were changed stay changed.";

		public static string Declined => "A question was cancelled, so nothing was sent to the server.";

		public static string Warning(PermissionWarning warning)
			=> warning switch
			{
				PermissionWarning.WritableByEveryone => "Everyone with an account on the server can change this.",
				PermissionWarning.OwnerLockedOut => "The owner cannot open this any more. The owner can still change the permissions back.",
				PermissionWarning.RunsWithOtherRights => "This runs with the rights of its owner or group, whoever starts it. Do this only for a program you trust.",
				_ => string.Empty,
			};

		public static string AccessName(PermissionClass who, PermissionAccess what)
			=> $"{Who(who)} - {What(what)}";

		private static string Who(PermissionClass who)
			=> who switch
			{
				PermissionClass.Owner => OwnerLabel,
				PermissionClass.Group => GroupLabel,
				_ => OthersLabel,
			};

		private static string What(PermissionAccess what)
			=> what switch
			{
				PermissionAccess.Read => ReadHeader,
				PermissionAccess.Write => WriteHeader,
				_ => ExecuteHeader,
			};
	}
}
