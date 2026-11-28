// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Globalization;
using FilenQ.Databases;
using FilenQ.Profiles;
using FilenQ.Remote;
using FilenQ.Terminal;
using FilenQ.Workspace.Binding;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Plans;

/// <summary>
/// Works out what a tile shows from the tool of the tile and what the tile works on. Pure: it reads the hosts and the shells that it is given and nothing else, and it starts nothing, so that a
/// layout that is restored, or a host that is changed, never connects by itself.
/// </summary>
public static class TilePlans
{
	/// <summary>The plan of a tile.</summary>
	/// <param name="content">The tool of the tile.</param>
	/// <param name="target">What the tile works on, from the controller; null when the controller does not know the tile. A target of another tool than <paramref name="content"/> is not the target of this tile.</param>
	/// <param name="hosts">The hosts that exist.</param>
	/// <param name="shells">The shells of this computer; the first is the one that a terminal on this computer runs.</param>
	public static TilePlan For(TileContent content, TileTarget? target, HostDirectory hosts, ImmutableArray<LocalShell> shells)
	{
		ArgumentNullException.ThrowIfNull(content);
		ArgumentNullException.ThrowIfNull(hosts);

		TileTarget? own = target is not null && target.Kind == content.Kind ? target : null;

		return content.Kind switch
		{
			TileKind.Empty => TilePlan.Chooser,
			TileKind.Hosts => TilePlan.OfPage("hosts", TilePage.Hosts, null),
			TileKind.Transfers => TilePlan.OfPage("transfers", TilePage.Transfers, null),
			TileKind.Files => TilePlan.OfCard(TileCard.FilesInTab, TileCardAction.OpenExplorerTab),
			TileKind.Terminal => ForTerminal(own, hosts, shells),
			TileKind.Sql => ForSql(own, hosts),
			TileKind.RemoteDesktop => ForRemoteDesktop(own),
			_ => TilePlan.OfCard(TileCard.UnknownTool),
		};
	}

	/// <summary>Where a tile works, for its title bar: the host, this computer, or nothing when the tool has no host.</summary>
	/// <param name="target">What the tile works on, or null when the controller does not know the tile.</param>
	/// <param name="hosts">The hosts that exist.</param>
	public static TilePlace Place(TileTarget? target, HostDirectory hosts)
	{
		ArgumentNullException.ThrowIfNull(hosts);

		if (target is null)
			return TilePlace.None;

		return target.State switch
		{
			TargetState.Local => TilePlace.ThisComputer,
			TargetState.Ready or TargetState.NoEndpoint or TargetState.EndpointMissing => hosts.TryGet(target.Profile, out HostProfile? profile) ? TilePlace.OnHost(profile.Name) : TilePlace.MissingHost,
			TargetState.HostMissing => TilePlace.MissingHost,
			TargetState.NeedsHost => TilePlace.NoHostYet,
			_ => TilePlace.None,
		};
	}

	private static TilePlan ForTerminal(TileTarget? target, HostDirectory hosts, ImmutableArray<LocalShell> shells)
	{
		if (target is null)
			return TilePlan.OfCard(TileCard.UnknownTool);

		switch (target.State)
		{
			case TargetState.Local:
				if (shells.IsDefaultOrEmpty)
					return TilePlan.OfCard(TileCard.NoShell);

				LocalShell shell = shells[0];

				return TilePlan.OfPage("terminal|local|" + shell.Id, TilePage.Terminal, new LocalTerminalTarget(shell.Id, shell.Name).Serialize());

			case TargetState.Ready:
				if (!hosts.TryGet(target.Profile, out HostProfile? profile) || SshLogins.Of(profile).FirstOrDefault(login => login.Id == target.Endpoint) is not { } ssh)
					return TilePlan.OfCard(TileCard.EndpointMissing, TileCardAction.ShowHosts);

				string key = string.Create(CultureInfo.InvariantCulture, $"terminal|{profile.Id:N}|{ssh.Id:N}");

				return TilePlan.OfPage(key, TilePage.Terminal, new TerminalTarget(profile.Id, ssh.Id, SshLogins.Label(profile, ssh)).Serialize());

			default:
				return NotReady(target, TileCard.NoLogin);
		}
	}

	private static TilePlan ForSql(TileTarget? target, HostDirectory hosts)
	{
		if (target is null)
			return TilePlan.OfCard(TileCard.UnknownTool);

		if (target.State != TargetState.Ready)
			return NotReady(target, TileCard.NoDatabase);

		if (!hosts.TryGet(target.Profile, out HostProfile? profile) || PostgreSqlEndpoints.Of(profile).FirstOrDefault(database => database.Id == target.Endpoint) is not { } endpoint)
			return TilePlan.OfCard(TileCard.EndpointMissing, TileCardAction.ShowHosts);

		string key = string.Create(CultureInfo.InvariantCulture, $"sql|{profile.Id:N}|{endpoint.Id:N}");

		return TilePlan.OfPage(key, TilePage.Sql, new SqlTabTarget(profile.Id, endpoint.Id, PostgreSqlEndpoints.TabTitle(profile, endpoint)).Serialize());
	}

	private static TilePlan ForRemoteDesktop(TileTarget? target)
	{
		if (target is null)
			return TilePlan.OfCard(TileCard.UnknownTool);

		if (target.State != TargetState.Ready)
			return NotReady(target, TileCard.NoDesktop);

		return TilePlan.OfCard(TileCard.RemoteDesktopNotBuilt);
	}

	/// <summary>The card for a tile that works on nothing yet, and says why.</summary>
	/// <param name="target">The target that cannot start a tool.</param>
	/// <param name="noEndpoint">The card for a host that has none of what the tool works on.</param>
	private static TilePlan NotReady(TileTarget target, TileCard noEndpoint)
		=> target.State switch
		{
			TargetState.NeedsHost => TilePlan.OfCard(TileCard.NeedsHost, TileCardAction.ChooseHost),
			TargetState.HostMissing => TilePlan.OfCard(TileCard.HostMissing, TileCardAction.ChooseHost),
			TargetState.NoEndpoint => TilePlan.OfCard(noEndpoint, TileCardAction.ShowHosts),
			TargetState.EndpointMissing => TilePlan.OfCard(TileCard.EndpointMissing, TileCardAction.ShowHosts),
			_ => TilePlan.OfCard(TileCard.UnknownTool),
		};
}
