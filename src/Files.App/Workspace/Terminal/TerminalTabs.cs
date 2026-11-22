// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Remote;
using FilenQ.Terminal;

namespace Files.App.Workspace.Terminal
{
	/// <summary>Opens terminal tabs, and says how a tab of this kind is named.</summary>
	internal static class TerminalTabs
	{
		/// <summary>
		/// Opens a terminal tab for a login of a saved host and selects it. The tab connects when it is shown for the first time: the target it is given carries a token of this
		/// run of the application that the page spends once (<see cref="TerminalLaunchRegistry"/>), so that a tab that is restored, duplicated or moved to another window never
		/// connects by itself.
		/// </summary>
		public static void Open(HostProfile profile, SshEndpoint login)
		{
			ArgumentNullException.ThrowIfNull(profile);
			ArgumentNullException.ThrowIfNull(login);

			if (!NonShellTabKinds.TryFind(typeof(TerminalPage), out var kind))
				return;

			var target = new TerminalTarget(profile.Id, login.Id, SshLogins.Label(profile, login), TerminalLaunchRegistry.Shared.Register());

			NonShellTabKinds.AddTab(kind, target.Serialize(), -1, switchToNewTab: true);
		}

		/// <summary>
		/// Opens a terminal tab for a shell of this computer and selects it. As for a login, the tab starts the program when it is shown for the first time, because the target
		/// carries a token of this run that the page spends once.
		/// </summary>
		public static void OpenLocal(LocalShell shell)
		{
			ArgumentNullException.ThrowIfNull(shell);

			if (!NonShellTabKinds.TryFind(typeof(TerminalPage), out var kind))
				return;

			var target = new LocalTerminalTarget(shell.Id, shell.Name, TerminalLaunchRegistry.Shared.Register());

			NonShellTabKinds.AddTab(kind, target.Serialize(), -1, switchToNewTab: true);
		}

		/// <summary>The header of a terminal tab that is made from its saved parameter: the name that the login or the shell had when the terminal was opened. Null when it says none.</summary>
		public static string? HeaderOf(object? navigationParameter)
		{
			if (navigationParameter is not string text)
				return null;

			if (LocalTerminalTarget.TryParse(text, out var local))
				return local.Title;

			return TerminalTarget.TryParse(text, out var target) ? target.Title : null;
		}
	}
}
