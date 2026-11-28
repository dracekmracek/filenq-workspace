// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Workspace.Tiles;

namespace Files.App.Workspace.Tiles
{
	/// <summary>
	/// Every text the workspace tab shows. FilenQ's own texts are not in the upstream resource file (that file is upstream-owned and localized by its community), so they are English only for now;
	/// this class is the single place to move them from. Nothing here names a workspace, a host or a place: those come from the person and are put in by the caller.
	/// </summary>
	internal static class WorkspaceText
	{
		// The tab

		public static string TabHeader => "Workspace";

		public static string ActionDescription => "Open a workspace: several tools on one screen";

		public static string DefaultWorkspaceName => "Workspace";

		public static string NewWorkspaceName => "New workspace";

		public static string NoWorkspace => "No workspace";

		public static string Opening => "Opening...";

		// The bar

		public static string Layout => "Layout";

		public static string SaveNow => "Save now";

		public static string NotSaved => "Not saved";

		public static string HostNone => "No host";

		/// <summary>A format: {0} is the name of the host that the workspace is on.</summary>
		public static string HostButtonFormat => "Host: {0}";

		public static string HostNotFound => "missing host";

		public static string HostGone => "That host does not exist any more.";

		// The tiles

		public static string ThisComputer => "This computer";

		public static string NoHostYet => "no host chosen";

		public static string Production => "PRODUCTION";

		/// <summary>A format: {0} is the name of a host that is a production host.</summary>
		public static string ProductionHostFormat => "{0} (production)";

		public static string TileMenu => "Tile menu";

		public static string ChooserHeading => "What should this tile show?";

		public static string ToolFiles => "Files";

		public static string ToolTerminal => "Terminal";

		public static string ToolHosts => "Hosts";

		public static string ToolSql => "SQL";

		public static string ToolTransfers => "Transfers";

		public static string ToolRemoteDesktop => "Remote desktop";

		public static string ToolEmpty => "Empty";

		// The cards of a tile that shows no tool

		public static string FilesCardHeading => "Files open in their own tab";

		public static string FilesCardMessage => "The file explorer is not part of a tile yet. Open it in a tab; the other tiles of this workspace stay here.";

		public static string UnknownToolHeading => "This tile cannot be shown";

		public static string UnknownToolMessage => "This version does not know the tool of this tile. Choose another tool for it in the tile menu.";

		public static string NoShellHeading => "No shell was found on this computer";

		public static string NoShellMessage => "None of the shells that FilenQ can start was found. Choose a host for this workspace to use the SSH login of the host instead.";

		public static string EndpointMissingHeading => "That connection is not there any more";

		public static string EndpointMissingMessage => "The host no longer has the login or the database that this tile worked on. Open the hosts to add it again, or choose another host.";

		public static string NoLoginHeading => "This host has no SSH login";

		public static string NoLoginMessage => "Add an SSH login to the host to open a terminal on it.";

		public static string NoDatabaseHeading => "This host has no database";

		public static string NoDatabaseMessage => "Add a PostgreSQL database to the host to open it here.";

		public static string NoDesktopHeading => "This host has no remote desktop";

		public static string NoDesktopMessage => "The host has no remote desktop connection saved.";

		public static string NeedsHostHeading => "Choose a host";

		public static string NeedsHostMessage => "This tile works on the host of the workspace, and the workspace is not on a host yet.";

		public static string HostMissingHeading => "The host is gone";

		public static string HostMissingMessage => "The host that this workspace was on does not exist any more. Choose another host.";

		public static string RemoteDesktopHeading => "Remote desktop is not available in a tile yet";

		public static string RemoteDesktopMessage => "Showing a remote desktop in a tile is not built yet. The tile keeps its place in the workspace.";

		public static string ToolFailedHeading => "This tool could not be shown";

		public static string ToolFailedMessage => "The tool did not start in this tile. Close the tile, or choose another tool for it in the tile menu.";

		public static string ChooseHost => "Choose host";

		public static string OpenHostsTab => "Open the hosts";

		public static string OpenExplorerTab => "Open an explorer tab";

		// The menus

		public static string NewWorkspace => "New workspace";

		public static string RenameWorkspace => "Rename...";

		public static string DeleteWorkspace => "Delete...";

		public static string EvenOutTiles => "Even out the sizes";

		public static string ShowAllTiles => "Show all tiles";

		public static string ZoomTile => "Zoom this tile";

		public static string ChangeTool => "Change tool";

		public static string EmptyTheTile => "Empty the tile";

		public static string SplitRight => "Split to the right";

		public static string SplitBelow => "Split below";

		public static string CloseTile => "Close tile";

		/// <summary>What a person reads for the key of a built-in layout.</summary>
		public static string LayoutName(string key)
			=> key switch
			{
				BuiltInLayouts.SingleKey => "One tile: files",
				BuiltInLayouts.PairKey => "Two tiles: files and terminal",
				BuiltInLayouts.SysadminKey => "Four tiles: files, terminal, hosts, database",
				_ => key,
			};

		// The dialogs

		public static string Cancel => "Cancel";

		public static string NameHeader => "Name";

		public static string NewWorkspaceTitle => "New workspace";

		public static string Create => "Create";

		public static string RenameTitle => "Rename the workspace";

		public static string Rename => "Rename";

		public static string DeleteTitle => "Delete the workspace";

		/// <summary>A format: {0} is the name of the workspace.</summary>
		public static string DeleteMessageFormat => "Delete the workspace \"{0}\"? Its layout is removed from this computer. The hosts, logins and databases are not touched.";

		public static string Delete => "Delete";

		public static string SwitchTitle => "Switch workspace";

		public static string Switch => "Switch";

		public static string LayoutTitle => "Change the layout";

		public static string ChangeLayout => "Change layout";

		public static string ChangeHostTitle => "Change the host";

		public static string ChangeHost => "Change host";

		public static string ChangeToolTitle => "Change the tool of this tile";

		public static string CloseTileTitle => "Close this tile";

		public static string EndsSessionsOnLeave => "The tools of this workspace are closed, and the sessions that are open in them end.";

		public static string EndsSessionsOnLayout => "A new layout replaces the tiles of this workspace, and the sessions that are open in them end.";

		public static string EndsSessionsOnHost => "The tiles that work on the current host stop doing so, and the sessions that are open in them end.";

		public static string EntersProduction => "Some tiles would work on a production host.";

		public static string EndsSessionOnTool => "The session that is open in this tile ends.";

		public static string EndsSessionOnClose => "The session that is open in this tile ends.";

		// What was refused, and what changed on its own

		public static string SwitchRefused => "The workspace was not switched: the one that is shown could not be saved, or the file of workspaces cannot be read.";

		public static string CreateRefused => "The workspace was not made: the file of workspaces cannot be written.";

		public static string RenameRefused => "The workspace could not be renamed.";

		public static string DeleteRefused => "The workspace was not deleted: the file of workspaces cannot be written.";

		public static string EditRefused => "That change is not possible.";

		public static string OnlyOneTile => "A workspace keeps at least one tile.";

		/// <summary>A format: {0} is the most tiles that a workspace has.</summary>
		public static string TileLimitFormat => "A workspace has at most {0} tiles.";

		/// <summary>A format: {0} is the most splits that a tile can be in.</summary>
		public static string DepthLimitFormat => "A tile cannot be split more than {0} times.";

		/// <summary>A format: {0} is the number of sessions.</summary>
		public static string SessionsEndedFormat => "Sessions that ended because their host changed: {0}.";

		/// <summary>A format: {0} is the number of tiles.</summary>
		public static string EntersProductionFormat => "Tiles that now work on a production host: {0}.";

		public static string WorkspaceNotFoundNotice => "The workspace that this tab was opened for does not exist any more, so another one is shown.";

		public static string HostNotFoundNotice => "The host that this tab was opened for does not exist any more.";

		public static string UnknownLayoutNotice => "The layout that the host prefers is not one that this version knows, so the standard layout is used.";

		// The file of workspaces

		public static string FileUnreadableTitle => "The file of workspaces cannot be used";

		public static string FileUnreadableMessage => "It is left as it is and nothing is written to it. Your changes stay on the screen.";

		public static string FileNewerTitle => "The workspaces were saved by a newer version";

		public static string FileNewerMessage => "This version leaves the file alone, so that nothing in it is lost. Your changes stay on the screen and are not saved.";

		public static string FileNotReadTitle => "The file of workspaces could not be read";

		public static string FileNotReadMessage => "Nothing is written over it until it can be read. Your changes stay on the screen.";

		public static string LimitTitle => "The workspaces do not fit in the file";

		public static string LimitMessage => "Close a tile, or delete a workspace that you do not use.";

		public static string TryAgain => "Try again";

		public static string StartFresh => "Start fresh";

		public static string StartFreshTitle => "Start with a new file of workspaces";

		public static string StartFreshMessage => "The file that cannot be used is kept next to the new one under another name, and the workspace on the screen is written into the new file.";

		public static string StartFreshRefused => "A new file could not be started.";

		public static string RestoreBackup => "Restore the last copy";

		public static string RestoreTitle => "Restore the last copy";

		public static string RestoreMessage => "The version of the file from before the last write comes back. The file that it replaces is kept under another name.";

		public static string RestoreRefused => "The last copy could not be restored.";
	}
}
