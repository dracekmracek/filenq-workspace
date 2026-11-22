// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Databases;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;

namespace Files.App.Workspace.Sql
{
	/// <summary>Opens SQL tabs, and says how a tab of this kind is named.</summary>
	internal static class SqlTabs
	{
		/// <summary>
		/// Opens a SQL tab for a PostgreSQL database of a saved host and selects it. The tab connects when it is shown for the first time: the target it is given carries a token of
		/// this run of the application that the page spends once (<see cref="SqlLaunchRegistry"/>), so that a tab that is restored, duplicated or moved to another window never
		/// connects by itself.
		/// </summary>
		public static void Open(HostProfile profile, PostgreSqlEndpoint endpoint)
		{
			ArgumentNullException.ThrowIfNull(profile);
			ArgumentNullException.ThrowIfNull(endpoint);

			if (!NonShellTabKinds.TryFind(typeof(SqlPage), out var kind))
				return;

			var target = new SqlTabTarget(profile.Id, endpoint.Id, PostgreSqlEndpoints.TabTitle(profile, endpoint), SqlLaunchRegistry.Shared.Register());

			NonShellTabKinds.AddTab(kind, target.Serialize(), -1, switchToNewTab: true);
		}

		/// <summary>The header of a SQL tab that is made from its saved parameter: the database and the host as they were named when the tab was opened. Null when it says none.</summary>
		public static string? HeaderOf(object? navigationParameter)
			=> navigationParameter is string text && SqlTabTarget.TryParse(text, out var target) ? target.Title : null;
	}
}
