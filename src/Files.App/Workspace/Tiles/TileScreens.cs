// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Files.App.Workspace.Hosts;
using Files.App.Workspace.Sql;
using Files.App.Workspace.Terminal;
using Files.App.Workspace.Transfers;
using FilenQ.Workspace.Plans;

namespace Files.App.Workspace.Tiles
{
	/// <summary>
	/// What the window puts in one tile: the page of a tool with the text of its target, a card that says why there is no page and what can be done about it, or the choice of a tool. It is
	/// a <see cref="TilePlan"/> with the words and the page type that only the window has. It starts nothing: a terminal or a database page made from it has no launch token, so it connects when
	/// the person asks the page to (see <see cref="TerminalPage"/>).
	/// </summary>
	/// <param name="Key">The key of the plan: two screens with the same key are the same session, and the page that is shown is kept.</param>
	/// <param name="PageType">The page of the tool, or null for a card or the choice of a tool.</param>
	/// <param name="PageParameter">What the page is given: the text of its target, or null for none.</param>
	/// <param name="Heading">The title of a card, empty for a page.</param>
	/// <param name="Message">The text of a card, empty for a page.</param>
	/// <param name="Action">What the button of a card does.</param>
	/// <param name="IsChooser">Whether the tile offers the tools to put in it.</param>
	internal sealed record TileScreen(string Key, Type? PageType, string? PageParameter, string Heading, string Message, TileCardAction Action, bool IsChooser);

	/// <summary>Puts the pages and the words of the window on the plans of the tiles, which are worked out without a window (<see cref="TilePlans"/>).</summary>
	internal static class TileScreens
	{
		/// <summary>The screen of a plan.</summary>
		public static TileScreen Of(TilePlan plan)
		{
			ArgumentNullException.ThrowIfNull(plan);

			if (plan.IsChooser)
				return new TileScreen(plan.Key, null, null, string.Empty, string.Empty, TileCardAction.None, true);

			if (plan.Page != TilePage.None)
				return new TileScreen(plan.Key, PageOf(plan.Page), plan.Parameter, string.Empty, string.Empty, TileCardAction.None, false);

			return new TileScreen(plan.Key, null, null, HeadingOf(plan.Card), MessageOf(plan.Card), plan.Action, false);
		}

		/// <summary>Where a tile works, in a few words for its title bar: the host, this computer, or nothing.</summary>
		public static string PlaceText(TilePlace place)
			=> place.Kind switch
			{
				TilePlaceKind.ThisComputer => WorkspaceText.ThisComputer,
				TilePlaceKind.Host => place.Name,
				TilePlaceKind.MissingHost => WorkspaceText.HostNotFound,
				TilePlaceKind.NoHostYet => WorkspaceText.NoHostYet,
				_ => string.Empty,
			};

		private static Type PageOf(TilePage page)
			=> page switch
			{
				TilePage.Hosts => typeof(HostsPage),
				TilePage.Transfers => typeof(TransfersPage),
				TilePage.Terminal => typeof(TerminalPage),
				TilePage.Sql => typeof(SqlPage),
				_ => throw new ArgumentOutOfRangeException(nameof(page), page, null),
			};

		private static string HeadingOf(TileCard card)
			=> card switch
			{
				TileCard.FilesInTab => WorkspaceText.FilesCardHeading,
				TileCard.NoShell => WorkspaceText.NoShellHeading,
				TileCard.EndpointMissing => WorkspaceText.EndpointMissingHeading,
				TileCard.NoLogin => WorkspaceText.NoLoginHeading,
				TileCard.NoDatabase => WorkspaceText.NoDatabaseHeading,
				TileCard.NoDesktop => WorkspaceText.NoDesktopHeading,
				TileCard.NeedsHost => WorkspaceText.NeedsHostHeading,
				TileCard.HostMissing => WorkspaceText.HostMissingHeading,
				TileCard.RemoteDesktopNotBuilt => WorkspaceText.RemoteDesktopHeading,
				_ => WorkspaceText.UnknownToolHeading,
			};

		private static string MessageOf(TileCard card)
			=> card switch
			{
				TileCard.FilesInTab => WorkspaceText.FilesCardMessage,
				TileCard.NoShell => WorkspaceText.NoShellMessage,
				TileCard.EndpointMissing => WorkspaceText.EndpointMissingMessage,
				TileCard.NoLogin => WorkspaceText.NoLoginMessage,
				TileCard.NoDatabase => WorkspaceText.NoDatabaseMessage,
				TileCard.NoDesktop => WorkspaceText.NoDesktopMessage,
				TileCard.NeedsHost => WorkspaceText.NeedsHostMessage,
				TileCard.HostMissing => WorkspaceText.HostMissingMessage,
				TileCard.RemoteDesktopNotBuilt => WorkspaceText.RemoteDesktopMessage,
				_ => WorkspaceText.UnknownToolMessage,
			};
	}
}
