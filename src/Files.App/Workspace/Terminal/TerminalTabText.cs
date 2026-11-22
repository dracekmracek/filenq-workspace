// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace Files.App.Workspace.Terminal
{
	/// <summary>
	/// Every text the terminal tab shows. As with <see cref="Hosts.HostsText"/>, FilenQ's own texts are not in the upstream resource file, so they are English
	/// only for now; this class is the single place to move them from.
	/// </summary>
	/// <remarks>The members are static properties, not constants, because the page binds to some of them with <c>x:Bind</c>.</remarks>
	internal static class TerminalTabText
	{
		public static string TabHeader => "Terminal";

		public static string Cancel => "Cancel";

		public static string Close => "Close";

		public static string Connect => "Connect";

		public static string ConnectAgain => "Connect again";

		public static string Start => "Start";

		public static string StartAgain => "Start again";

		/// <summary>A format: {0} is the name of the shell.</summary>
		public static string Starting => "Starting {0}...";

		/// <summary>A format: {0} is the login, as the list of hosts shows it.</summary>
		public static string Connecting => "Connecting to {0}...";

		public static string NotConnectedTitle => "This terminal is not connected";

		public static string NotStartedTitle => "This terminal is not started";

		public static string NotConnectedMessage => "A terminal that was restored, duplicated or moved to another window does not connect by itself, because it would ask for host keys and passwords that nobody expected. Connect when you want it.";

		public static string NotStartedMessage => "A terminal that was restored, duplicated or moved to another window does not start a program by itself. Start it when you want it.";

		public static string ShellGoneTitle => "The shell of this terminal was not found";

		public static string ShellGoneMessage => "The program that this terminal ran is not installed any more, or it moved. Open a new local terminal from the Hosts tab.";

		public static string StartFailedTitle => "The terminal could not be started";

		public static string StartFailedMessage => "Windows did not start the program.";

		public static string HostGoneTitle => "The host of this terminal is not in the list";

		public static string HostGoneMessage => "The host or the login that this terminal belonged to was removed or changed. Open a terminal from the Hosts tab.";

		public static string UnknownTitle => "This terminal cannot be opened again";

		public static string UnknownMessage => "The tab does not say which host it belonged to. Open a terminal from the Hosts tab.";

		public static string ConnectionFailedTitle => "The terminal could not be opened";

		public static string ViewFailedTitle => "The terminal view could not be started";

		/// <summary>A format: {0} is what went wrong, in words.</summary>
		public static string ViewFailedMessage => "The page that draws the terminal could not be started ({0}). The Microsoft Edge WebView2 runtime is needed for it.";

		public static string AssetsMissing => "its files are missing from the installation";

		public static string SessionEnded => "The program in the terminal ended.";

		/// <summary>A format: {0} is the exit code of the program.</summary>
		public static string SessionEndedWithCode => "The program in the terminal ended with exit code {0}.";

		/// <summary>A format: {0} is the login.</summary>
		public static string ConnectionLost => "The connection to {0} was lost.";

		public static string SessionFailed => "The terminal stopped because of an error.";

		public static string ViewStopped => "The terminal view stopped working.";

		public static string ViewNotReady => "The terminal view did not start in time.";

		public static string PasteTitle => "Paste several lines?";

		/// <summary>A format: {0} is the number of line breaks in the text.</summary>
		public static string PasteMessage => "The text below has {0:N0} line breaks. A program that reads lines runs each of them as soon as it arrives, so pasted commands start at once. Look at the text before you send it.";

		public static string PasteSend => "Paste";

		/// <summary>A format: {0} is how many characters are shown and {1} how many the text has.</summary>
		public static string PasteShownPart => "Only the first {0:N0} of {1:N0} characters are shown. All of them are sent if you agree.";

		public static string LinkTitle => "Open this link?";

		public static string LinkMessage => "A program in the terminal printed a link. Opening it starts your web browser with this address.";

		public static string LinkOpen => "Open";

		public static string LinkAddress => "Address";

		public static string PasteTooLarge => "The text was too long to be pasted, and nothing was pasted.";

		public static string InputDropped => "Some of what you typed was dropped: the program is not reading what is sent to it.";
	}
}
