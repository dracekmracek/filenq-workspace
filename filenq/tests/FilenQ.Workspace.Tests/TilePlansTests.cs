// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Databases;
using FilenQ.Profiles;
using FilenQ.Remote;
using FilenQ.Terminal;
using FilenQ.Workspace.Binding;
using FilenQ.Workspace.Plans;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

[TestClass]
public sealed class TilePlansTests
{
	private static readonly ImmutableArray<LocalShell> Shells =
	[
		new("pwsh", "PowerShell 7", @"C:\Program Files\PowerShell\7\pwsh.exe"),
		new("cmd", "Command Prompt", @"C:\Windows\System32\cmd.exe"),
	];

	private static readonly TileId Tile = new(1);

	private static TileTarget Target(TileKind kind, TargetState state, Guid profile = default, Guid endpoint = default)
		=> new(Tile, kind, state, profile, endpoint, string.Empty, HostEnvironment.Unspecified, 0);

	private static TileTarget Resolved(TileContent content, Guid linked, HostDirectory hosts)
		=> TileTargets.Resolve(TilePresets.OneTile(content), linked, hosts)[0];

	private static TilePlan Plan(TileContent content, Guid linked, HostDirectory hosts)
		=> TilePlans.For(content, Resolved(content, linked, hosts), hosts, Shells);

	private static void AssertPage(TilePlan plan, string key, TilePage page)
	{
		Assert.AreEqual(key, plan.Key);
		Assert.AreEqual(page, plan.Page);
		Assert.AreEqual(TileCard.None, plan.Card);
		Assert.AreEqual(TileCardAction.None, plan.Action);
		Assert.IsFalse(plan.IsChooser);
	}

	private static void AssertCard(TilePlan plan, TileCard card, TileCardAction action)
	{
		Assert.AreEqual("card|" + card, plan.Key);
		Assert.AreEqual(TilePage.None, plan.Page);
		Assert.IsNull(plan.Parameter);
		Assert.AreEqual(card, plan.Card);
		Assert.AreEqual(action, plan.Action);
		Assert.IsFalse(plan.IsChooser);
	}

	[TestMethod]
	public void A_tile_that_has_no_tool_offers_the_tools_whatever_it_works_on()
	{
		HostDirectory hosts = ControllerFixture.Hosts(1);

		foreach (TileTarget? target in new TileTarget?[] { null, Target(TileKind.Empty, TargetState.NoHost), Target(TileKind.Terminal, TargetState.Local) })
		{
			TilePlan plan = TilePlans.For(TileContent.Empty, target, hosts, Shells);

			Assert.AreEqual("chooser", plan.Key);
			Assert.IsTrue(plan.IsChooser);
			Assert.AreEqual(TilePage.None, plan.Page);
			Assert.IsNull(plan.Parameter);
			Assert.AreEqual(TileCard.None, plan.Card);
			Assert.AreEqual(TileCardAction.None, plan.Action);
		}
	}

	[TestMethod]
	public void The_hosts_and_the_transfers_are_pages_with_no_parameter_whatever_the_target_is()
	{
		HostDirectory hosts = ControllerFixture.Hosts(1);
		TileTarget?[] targets = [null, Target(TileKind.Hosts, TargetState.NoHost), Target(TileKind.Sql, TargetState.Ready, H.G(1), H.G(11))];

		foreach (TileTarget? target in targets)
		{
			TilePlan list = TilePlans.For(TileContent.Of(TileKind.Hosts), target, hosts, Shells);
			TilePlan transfers = TilePlans.For(TileContent.Of(TileKind.Transfers), target, hosts, Shells);

			AssertPage(list, "hosts", TilePage.Hosts);
			Assert.IsNull(list.Parameter);
			AssertPage(transfers, "transfers", TilePage.Transfers);
			Assert.IsNull(transfers.Parameter);
		}
	}

	[TestMethod]
	public void A_files_tile_is_a_card_that_opens_an_explorer_tab_and_never_a_page()
	{
		HostDirectory hosts = ControllerFixture.Hosts(1);

		foreach (HostBinding binding in new[] { HostBinding.None, HostBinding.Linked, HostBinding.Pinned(H.G(1), H.G(10)) })
		{
			TileContent content = TileContent.Of(TileKind.Files, binding);

			AssertCard(TilePlans.For(content, Resolved(content, H.G(1), hosts), hosts, Shells), TileCard.FilesInTab, TileCardAction.OpenExplorerTab);
			AssertCard(TilePlans.For(content, null, hosts, Shells), TileCard.FilesInTab, TileCardAction.OpenExplorerTab);
		}
	}

	[TestMethod]
	public void A_terminal_on_this_computer_runs_the_first_shell_and_names_it_by_its_key_and_not_by_its_name()
	{
		HostDirectory hosts = ControllerFixture.Hosts(1);

		foreach (Guid linked in new[] { Guid.Empty, H.G(9) })
		{
			TileContent content = TileContent.Of(TileKind.Terminal, HostBinding.None);
			TilePlan plan = Plan(content, linked, hosts);

			AssertPage(plan, "terminal|local|pwsh", TilePage.Terminal);
			Assert.IsTrue(LocalTerminalTarget.TryParse(plan.Parameter, out LocalTerminalTarget? parsed));
			Assert.IsNotNull(parsed);
			Assert.AreEqual("pwsh", parsed.ShellId);
			Assert.AreEqual("PowerShell 7", parsed.Title);
			Assert.IsNull(parsed.Launch, "A tile never carries the token that starts a session: the page asks the person.");
		}
	}

	[TestMethod]
	public void A_terminal_that_follows_a_workspace_that_is_on_no_host_runs_on_this_computer()
	{
		HostDirectory hosts = ControllerFixture.Hosts(1);
		TileContent content = TileContent.Of(TileKind.Terminal, HostBinding.Linked);

		AssertPage(Plan(content, Guid.Empty, hosts), "terminal|local|pwsh", TilePage.Terminal);
	}

	[TestMethod]
	public void A_terminal_without_a_shell_to_run_is_a_card_that_says_so_and_a_shell_that_is_found_later_makes_it_a_page()
	{
		HostDirectory hosts = ControllerFixture.Hosts(1);
		TileContent content = TileContent.Of(TileKind.Terminal, HostBinding.None);
		TileTarget target = Resolved(content, Guid.Empty, hosts);

		AssertCard(TilePlans.For(content, target, hosts, default), TileCard.NoShell, TileCardAction.None);
		AssertCard(TilePlans.For(content, target, hosts, []), TileCard.NoShell, TileCardAction.None);
		AssertPage(TilePlans.For(content, target, hosts, Shells.RemoveAt(0)), "terminal|local|cmd", TilePage.Terminal);
	}

	[TestMethod]
	public void A_terminal_on_a_host_runs_the_login_that_the_tile_works_on()
	{
		HostProfile host = H.Host(1, HostEnvironment.Unspecified, H.Ssh(11), H.Ssh(12) with { Name = "root", UserName = "root" });
		HostDirectory hosts = H.Directory(host);
		TileContent content = TileContent.Of(TileKind.Terminal, HostBinding.Pinned(H.G(1), H.G(12)));
		TilePlan plan = Plan(content, Guid.Empty, hosts);

		AssertPage(plan, "terminal|" + H.G(1).ToString("N") + "|" + H.G(12).ToString("N"), TilePage.Terminal);
		Assert.IsTrue(TerminalTarget.TryParse(plan.Parameter, out TerminalTarget? parsed));
		Assert.IsNotNull(parsed);
		Assert.AreEqual(H.G(1), parsed.ProfileId);
		Assert.AreEqual(H.G(12), parsed.EndpointId);
		Assert.AreEqual(SshLogins.Label(host, SshLogins.Of(host)[1]), parsed.Title);
		Assert.IsNull(parsed.Launch, "A tile never carries the token that starts a session: the page asks the person.");
	}

	[TestMethod]
	public void A_terminal_that_follows_the_host_of_the_workspace_runs_the_login_that_the_binding_chose()
	{
		HostDirectory hosts = H.Directory(H.Host(1, HostEnvironment.Unspecified, H.Ssh(11)), H.Host(2, HostEnvironment.Unspecified, H.Ssh(21)));
		TileContent content = TileContent.Of(TileKind.Terminal, HostBinding.Linked);

		AssertPage(Plan(content, H.G(2), hosts), "terminal|" + H.G(2).ToString("N") + "|" + H.G(21).ToString("N"), TilePage.Terminal);
		AssertPage(Plan(content, H.G(1), hosts), "terminal|" + H.G(1).ToString("N") + "|" + H.G(11).ToString("N"), TilePage.Terminal);
	}

	[TestMethod]
	public void A_new_name_for_a_host_or_a_login_changes_what_the_page_is_given_and_not_which_session_it_is()
	{
		HostProfile before = H.Host(1, HostEnvironment.Unspecified, H.Ssh(11));
		HostProfile after = before with { Name = "renamed", Endpoints = [H.Ssh(11) with { Name = "also renamed" }] };
		TileContent terminal = TileContent.Of(TileKind.Terminal, HostBinding.Pinned(H.G(1), H.G(11)));
		TileContent sql = TileContent.Of(TileKind.Sql, HostBinding.Pinned(H.G(1), H.G(12)));
		HostProfile withDatabase = before with { Endpoints = [H.Ssh(11), H.Postgres(12, "app")] };
		HostProfile renamedWithDatabase = withDatabase with { Name = "renamed", Endpoints = [H.Ssh(11), H.Postgres(12, "app") with { Name = "reports" }] };

		TilePlan terminalBefore = Plan(terminal, Guid.Empty, H.Directory(before));
		TilePlan terminalAfter = Plan(terminal, Guid.Empty, H.Directory(after));
		TilePlan sqlBefore = Plan(sql, Guid.Empty, H.Directory(withDatabase));
		TilePlan sqlAfter = Plan(sql, Guid.Empty, H.Directory(renamedWithDatabase));

		Assert.AreEqual(terminalBefore.Key, terminalAfter.Key);
		Assert.AreNotEqual(terminalBefore.Parameter, terminalAfter.Parameter, "The title that the tab would carry follows the new name.");
		Assert.AreEqual(sqlBefore.Key, sqlAfter.Key);
		Assert.AreNotEqual(sqlBefore.Parameter, sqlAfter.Parameter);
	}

	[TestMethod]
	public void Another_login_another_host_this_computer_and_another_tool_are_other_sessions()
	{
		HostDirectory hosts = H.Directory(
			H.Host(1, HostEnvironment.Unspecified, H.Ssh(11), H.Ssh(12), H.Postgres(13)),
			H.Host(2, HostEnvironment.Unspecified, H.Ssh(21), H.Postgres(23)));
		TileContent onFirst = TileContent.Of(TileKind.Terminal, HostBinding.Pinned(H.G(1), H.G(11)));
		TileContent onSecondLogin = TileContent.Of(TileKind.Terminal, HostBinding.Pinned(H.G(1), H.G(12)));
		TileContent onOtherHost = TileContent.Of(TileKind.Terminal, HostBinding.Pinned(H.G(2), H.G(21)));
		TileContent local = TileContent.Of(TileKind.Terminal, HostBinding.None);
		TileContent sqlOnFirst = TileContent.Of(TileKind.Sql, HostBinding.Pinned(H.G(1), H.G(13)));
		TileContent sqlOnOther = TileContent.Of(TileKind.Sql, HostBinding.Pinned(H.G(2), H.G(23)));

		string[] keys =
		[
			Plan(onFirst, Guid.Empty, hosts).Key,
			Plan(onSecondLogin, Guid.Empty, hosts).Key,
			Plan(onOtherHost, Guid.Empty, hosts).Key,
			Plan(local, Guid.Empty, hosts).Key,
			Plan(sqlOnFirst, Guid.Empty, hosts).Key,
			Plan(sqlOnOther, Guid.Empty, hosts).Key,
		];

		Assert.HasCount(keys.Length, keys.Distinct(), "Every one of them is a session of its own.");
	}

	[TestMethod]
	public void A_tile_that_follows_the_host_is_the_same_session_as_a_tile_that_is_pinned_to_what_it_follows()
	{
		HostDirectory hosts = H.Directory(H.Host(1, HostEnvironment.Unspecified, H.Ssh(11), H.Ssh(12), H.Postgres(13)));

		Assert.AreEqual(
			Plan(TileContent.Of(TileKind.Terminal, HostBinding.Pinned(H.G(1), H.G(11))), Guid.Empty, hosts),
			Plan(TileContent.Of(TileKind.Terminal, HostBinding.Linked), H.G(1), hosts));
		Assert.AreEqual(
			Plan(TileContent.Of(TileKind.Sql, HostBinding.Pinned(H.G(1), H.G(13))), Guid.Empty, hosts),
			Plan(TileContent.Of(TileKind.Sql, HostBinding.Linked), H.G(1), hosts));
	}

	[TestMethod]
	public void A_terminal_whose_login_is_not_on_the_host_any_more_is_a_card_that_shows_the_hosts()
	{
		HostDirectory hosts = H.Directory(H.Host(1, HostEnvironment.Unspecified, H.Ssh(11)));

		AssertCard(TilePlans.For(TileContent.Of(TileKind.Terminal, HostBinding.Linked), Target(TileKind.Terminal, TargetState.Ready, H.G(1), H.G(99)), hosts, Shells), TileCard.EndpointMissing, TileCardAction.ShowHosts);
		AssertCard(TilePlans.For(TileContent.Of(TileKind.Terminal, HostBinding.Linked), Target(TileKind.Terminal, TargetState.Ready, H.G(7), H.G(11)), hosts, Shells), TileCard.EndpointMissing, TileCardAction.ShowHosts);
		AssertCard(TilePlans.For(TileContent.Of(TileKind.Terminal, HostBinding.Linked), Target(TileKind.Terminal, TargetState.Ready, H.G(1), Guid.Empty), hosts, Shells), TileCard.EndpointMissing, TileCardAction.ShowHosts);
	}

	[TestMethod]
	[DataRow(TargetState.NeedsHost, TileCard.NeedsHost, TileCardAction.ChooseHost)]
	[DataRow(TargetState.HostMissing, TileCard.HostMissing, TileCardAction.ChooseHost)]
	[DataRow(TargetState.NoEndpoint, TileCard.NoLogin, TileCardAction.ShowHosts)]
	[DataRow(TargetState.EndpointMissing, TileCard.EndpointMissing, TileCardAction.ShowHosts)]
	[DataRow(TargetState.NoHost, TileCard.UnknownTool, TileCardAction.None)]
	public void A_terminal_that_cannot_start_says_why_and_what_can_be_done(TargetState state, TileCard card, TileCardAction action)
	{
		HostDirectory hosts = H.Directory(H.Host(1, HostEnvironment.Unspecified, H.Ssh(11)));

		AssertCard(TilePlans.For(TileContent.Of(TileKind.Terminal, HostBinding.Linked), Target(TileKind.Terminal, state, H.G(1), H.G(11)), hosts, Shells), card, action);
	}

	[TestMethod]
	public void A_database_works_on_the_endpoint_of_its_target_and_the_page_is_given_its_title()
	{
		HostProfile host = H.Host(1, HostEnvironment.Unspecified, H.Ssh(11), H.Postgres(12, "app"), H.Postgres(13, "reports"));
		HostDirectory hosts = H.Directory(host);
		TileContent content = TileContent.Of(TileKind.Sql, HostBinding.Pinned(H.G(1), H.G(13)));
		TilePlan plan = Plan(content, Guid.Empty, hosts);

		AssertPage(plan, "sql|" + H.G(1).ToString("N") + "|" + H.G(13).ToString("N"), TilePage.Sql);
		Assert.IsTrue(SqlTabTarget.TryParse(plan.Parameter, out SqlTabTarget? parsed));
		Assert.IsNotNull(parsed);
		Assert.AreEqual(H.G(1), parsed.ProfileId);
		Assert.AreEqual(H.G(13), parsed.EndpointId);
		Assert.AreEqual("reports @ host-1", parsed.Title);
		Assert.IsNull(parsed.Launch, "A tile never carries the token that starts a session: the page asks the person.");
	}

	[TestMethod]
	public void A_database_that_follows_the_host_of_the_workspace_works_on_the_one_that_the_binding_chose()
	{
		HostDirectory hosts = H.Directory(H.Host(1, HostEnvironment.Unspecified, H.Ssh(11), H.Postgres(12, "app")));
		TileContent content = TileContent.Of(TileKind.Sql, HostBinding.Linked);

		AssertPage(Plan(content, H.G(1), hosts), "sql|" + H.G(1).ToString("N") + "|" + H.G(12).ToString("N"), TilePage.Sql);
	}

	[TestMethod]
	[DataRow(TargetState.NeedsHost, TileCard.NeedsHost, TileCardAction.ChooseHost)]
	[DataRow(TargetState.HostMissing, TileCard.HostMissing, TileCardAction.ChooseHost)]
	[DataRow(TargetState.NoEndpoint, TileCard.NoDatabase, TileCardAction.ShowHosts)]
	[DataRow(TargetState.EndpointMissing, TileCard.EndpointMissing, TileCardAction.ShowHosts)]
	[DataRow(TargetState.Local, TileCard.UnknownTool, TileCardAction.None)]
	[DataRow(TargetState.NoHost, TileCard.UnknownTool, TileCardAction.None)]
	public void A_database_that_cannot_start_says_why_and_what_can_be_done(TargetState state, TileCard card, TileCardAction action)
	{
		HostDirectory hosts = H.Directory(H.Host(1, HostEnvironment.Unspecified, H.Postgres(12)));

		AssertCard(TilePlans.For(TileContent.Of(TileKind.Sql, HostBinding.Linked), Target(TileKind.Sql, state, H.G(1), H.G(12)), hosts, Shells), card, action);
	}

	[TestMethod]
	public void A_database_that_is_not_on_the_host_any_more_is_a_card_that_shows_the_hosts()
	{
		HostDirectory hosts = H.Directory(H.Host(1, HostEnvironment.Unspecified, H.Postgres(12)));
		TileContent content = TileContent.Of(TileKind.Sql, HostBinding.Linked);

		AssertCard(TilePlans.For(content, Target(TileKind.Sql, TargetState.Ready, H.G(1), H.G(99)), hosts, Shells), TileCard.EndpointMissing, TileCardAction.ShowHosts);
		AssertCard(TilePlans.For(content, Target(TileKind.Sql, TargetState.Ready, H.G(7), H.G(12)), hosts, Shells), TileCard.EndpointMissing, TileCardAction.ShowHosts);
		AssertCard(TilePlans.For(content, Target(TileKind.Sql, TargetState.Ready, H.G(1), Guid.Empty), hosts, Shells), TileCard.EndpointMissing, TileCardAction.ShowHosts);
	}

	[TestMethod]
	[DataRow(TargetState.Ready, TileCard.RemoteDesktopNotBuilt, TileCardAction.None)]
	[DataRow(TargetState.NeedsHost, TileCard.NeedsHost, TileCardAction.ChooseHost)]
	[DataRow(TargetState.HostMissing, TileCard.HostMissing, TileCardAction.ChooseHost)]
	[DataRow(TargetState.NoEndpoint, TileCard.NoDesktop, TileCardAction.ShowHosts)]
	[DataRow(TargetState.EndpointMissing, TileCard.EndpointMissing, TileCardAction.ShowHosts)]
	[DataRow(TargetState.Local, TileCard.UnknownTool, TileCardAction.None)]
	public void A_remote_desktop_is_a_card_that_says_it_is_not_there_yet_or_why_it_cannot_start(TargetState state, TileCard card, TileCardAction action)
	{
		HostDirectory hosts = H.Directory(H.Host(1, HostEnvironment.Unspecified, H.Rdp(13)));

		AssertCard(TilePlans.For(TileContent.Of(TileKind.RemoteDesktop, HostBinding.Linked), Target(TileKind.RemoteDesktop, state, H.G(1), H.G(13)), hosts, Shells), card, action);
	}

	[TestMethod]
	[DataRow(TileKind.Terminal)]
	[DataRow(TileKind.Sql)]
	[DataRow(TileKind.RemoteDesktop)]
	public void A_tool_that_works_on_something_and_is_not_told_what_is_a_card_that_says_it_is_not_known(TileKind kind)
	{
		HostDirectory hosts = ControllerFixture.Hosts(1);

		AssertCard(TilePlans.For(TileContent.Of(kind, HostBinding.Linked), null, hosts, Shells), TileCard.UnknownTool, TileCardAction.None);
	}

	[TestMethod]
	[DataRow(TileKind.Terminal, TileKind.Sql)]
	[DataRow(TileKind.Sql, TileKind.Terminal)]
	[DataRow(TileKind.RemoteDesktop, TileKind.Sql)]
	[DataRow(TileKind.Terminal, TileKind.Empty)]
	public void The_target_of_another_tool_is_not_the_target_of_the_tile(TileKind kind, TileKind other)
	{
		HostDirectory hosts = ControllerFixture.Hosts(1);
		TileTarget foreign = Target(other, TargetState.Ready, H.G(1), H.G(11));

		AssertCard(TilePlans.For(TileContent.Of(kind, HostBinding.Linked), foreign, hosts, Shells), TileCard.UnknownTool, TileCardAction.None);
	}

	[TestMethod]
	public void A_tool_that_this_version_does_not_know_is_a_card_that_says_so_and_nothing_throws()
	{
		HostDirectory hosts = ControllerFixture.Hosts(1);
		TileContent unknown = TileContent.Of((TileKind)99);

		AssertCard(TilePlans.For(unknown, null, hosts, Shells), TileCard.UnknownTool, TileCardAction.None);
		AssertCard(TilePlans.For(unknown, Target((TileKind)99, TargetState.Ready, H.G(1), H.G(11)), hosts, Shells), TileCard.UnknownTool, TileCardAction.None);
	}

	[TestMethod]
	public void A_missing_argument_is_refused_before_anything_is_worked_out()
	{
		Assert.Throws<ArgumentNullException>(() => TilePlans.For(null!, null, HostDirectory.Empty, Shells));
		Assert.Throws<ArgumentNullException>(() => TilePlans.For(TileContent.Empty, null, null!, Shells));
		Assert.Throws<ArgumentNullException>(() => TilePlans.Place(null, null!));
	}

	[TestMethod]
	public void A_plan_is_a_page_or_a_card_or_the_choice_of_a_tool_and_never_two_of_them()
	{
		TilePlan page = TilePlan.OfPage("a", TilePage.Terminal, "text");
		TilePlan card = TilePlan.OfCard(TileCard.NoShell, TileCardAction.ChooseHost);

		Assert.AreEqual(new TilePlan("a", TilePage.Terminal, "text", TileCard.None, TileCardAction.None, false), page);
		Assert.AreEqual(new TilePlan("card|NoShell", TilePage.None, null, TileCard.NoShell, TileCardAction.ChooseHost, false), card);
		Assert.AreEqual(new TilePlan("chooser", TilePage.None, null, TileCard.None, TileCardAction.None, true), TilePlan.Chooser);
		Assert.AreEqual(TileCardAction.None, TilePlan.OfCard(TileCard.NoShell).Action, "A card has no button unless it is given one.");
	}

	[TestMethod]
	public void Two_cards_for_the_same_reason_are_one_plan_and_two_reasons_are_two()
	{
		string[] keys = [.. Enum.GetValues<TileCard>().Where(card => card != TileCard.None).Select(card => TilePlan.OfCard(card).Key)];

		Assert.HasCount(keys.Length, keys.Distinct());
		Assert.AreEqual(TilePlan.OfCard(TileCard.NoLogin, TileCardAction.ShowHosts).Key, TilePlan.OfCard(TileCard.NoLogin).Key);
	}
}
