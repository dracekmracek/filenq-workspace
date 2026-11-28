// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Workspace.Plans;

/// <summary>The page of a tool that a tile shows.</summary>
public enum TilePage
{
	/// <summary>No page: the tile shows a card, or offers the tools to put in it.</summary>
	None = 0,

	/// <summary>The list of hosts.</summary>
	Hosts = 1,

	/// <summary>The transfers.</summary>
	Transfers = 2,

	/// <summary>A terminal, on this computer or on a login of a host.</summary>
	Terminal = 3,

	/// <summary>A SQL window on a database of a host.</summary>
	Sql = 4,
}

/// <summary>Why a tile shows a card and not a page: what it says, and so which words the window puts on it.</summary>
public enum TileCard
{
	/// <summary>The tile shows no card.</summary>
	None = 0,

	/// <summary>The file explorer is not part of a tile: it opens in a tab.</summary>
	FilesInTab = 1,

	/// <summary>The tool of the tile, or what it works on, is not known to this version.</summary>
	UnknownTool = 2,

	/// <summary>No shell was found on this computer.</summary>
	NoShell = 3,

	/// <summary>The login or the database that the tile worked on is not on the host any more.</summary>
	EndpointMissing = 4,

	/// <summary>The host has no SSH login.</summary>
	NoLogin = 5,

	/// <summary>The host has no PostgreSQL database.</summary>
	NoDatabase = 6,

	/// <summary>The host has no remote desktop.</summary>
	NoDesktop = 7,

	/// <summary>The tool works on a host and the tile has none yet.</summary>
	NeedsHost = 8,

	/// <summary>The host that the tile worked on does not exist any more.</summary>
	HostMissing = 9,

	/// <summary>A remote desktop could be shown here, and nothing shows it yet.</summary>
	RemoteDesktopNotBuilt = 10,
}

/// <summary>What the button of a card does. The tile that shows the card is the tile that it is done for.</summary>
public enum TileCardAction
{
	/// <summary>The card has no button.</summary>
	None = 0,

	/// <summary>Asks which host the tile works on: the host menu of the workspace.</summary>
	ChooseHost = 1,

	/// <summary>Opens the list of hosts, where a login or a database can be added.</summary>
	ShowHosts = 2,

	/// <summary>Opens an explorer tab, which is where files are shown for now.</summary>
	OpenExplorerTab = 3,
}

/// <summary>
/// What one tile shows: a page of a tool, a card that says why there is no page and what can be done about it, or the choice of a tool for a tile that has none. It says only what to show and starts
/// nothing: a page made from a plan is given the text of its target and connects when the person asks it to.
/// </summary>
/// <param name="Key">
/// What the plan is the plan of, without the names that a person can change: two plans with the same key are the same session, and the page that is shown is kept. A login that is renamed gives
/// another <paramref name="Parameter"/> and the same key, so it does not end a terminal.
/// </param>
/// <param name="Page">The page of the tool, or <see cref="TilePage.None"/> for a card or the choice of a tool.</param>
/// <param name="Parameter">What the page is given: the text of its target, or null for none.</param>
/// <param name="Card">Why the tile shows a card, or <see cref="TileCard.None"/> for a page and for the choice of a tool.</param>
/// <param name="Action">What the button of the card does.</param>
/// <param name="IsChooser">Whether the tile offers the tools to put in it.</param>
public sealed record TilePlan(string Key, TilePage Page, string? Parameter, TileCard Card, TileCardAction Action, bool IsChooser)
{
	/// <summary>The tile that has no tool yet.</summary>
	public static TilePlan Chooser { get; } = new("chooser", TilePage.None, null, TileCard.None, TileCardAction.None, true);

	/// <summary>A page of a tool.</summary>
	public static TilePlan OfPage(string key, TilePage page, string? parameter)
		=> new(key, page, parameter, TileCard.None, TileCardAction.None, false);

	/// <summary>A card. The key says why, and nothing else: two cards for the same reason are one plan.</summary>
	public static TilePlan OfCard(TileCard card, TileCardAction action = TileCardAction.None)
		=> new("card|" + card, TilePage.None, null, card, action, false);
}

/// <summary>What a tile is on, in a word that the window turns into text.</summary>
public enum TilePlaceKind
{
	/// <summary>Nothing to say: the tool has no host, or the tile is not known.</summary>
	None = 0,

	/// <summary>This computer.</summary>
	ThisComputer = 1,

	/// <summary>A host, by its name.</summary>
	Host = 2,

	/// <summary>A host that does not exist any more.</summary>
	MissingHost = 3,

	/// <summary>No host chosen yet.</summary>
	NoHostYet = 4,
}

/// <summary>Where a tile works, for its title bar. It holds a name only when it is on a host; every other word is the window's.</summary>
/// <param name="Kind">What the tile is on.</param>
/// <param name="Name">The name of the host when <paramref name="Kind"/> is <see cref="TilePlaceKind.Host"/>, otherwise the empty text.</param>
public readonly record struct TilePlace(TilePlaceKind Kind, string Name)
{
	/// <summary>Nothing to say.</summary>
	public static TilePlace None { get; } = new(TilePlaceKind.None, string.Empty);

	/// <summary>This computer.</summary>
	public static TilePlace ThisComputer { get; } = new(TilePlaceKind.ThisComputer, string.Empty);

	/// <summary>A host that does not exist any more.</summary>
	public static TilePlace MissingHost { get; } = new(TilePlaceKind.MissingHost, string.Empty);

	/// <summary>No host chosen yet.</summary>
	public static TilePlace NoHostYet { get; } = new(TilePlaceKind.NoHostYet, string.Empty);

	/// <summary>A host, by its name.</summary>
	public static TilePlace OnHost(string name)
		=> new(TilePlaceKind.Host, name);
}
