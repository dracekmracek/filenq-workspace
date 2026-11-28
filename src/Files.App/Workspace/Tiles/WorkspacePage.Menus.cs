// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Files.App.Workspace.Hosts;
using FilenQ.Profiles;
using FilenQ.Workspace.Controller;
using FilenQ.Workspace.Plans;
using FilenQ.Workspace.Tiles;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Globalization;

namespace Files.App.Workspace.Tiles
{
	// The menus of the workspace page: the workspace, the layout, the host, and the menu of a tile. Every change goes through the controller; what ends a session is asked about first.
	public sealed partial class WorkspacePage
	{
		private const string WorkspaceGroup = "FilenQ.Workspaces";
		private const string ToolGroup = "FilenQ.Tools";
		private const string HostGroup = "FilenQ.Hosts";

		private void Workspace_Click(object sender, RoutedEventArgs e)
			=> ShowWorkspaceMenu();

		private void Layout_Click(object sender, RoutedEventArgs e)
			=> ShowLayoutMenu();

		private void Host_Click(object sender, RoutedEventArgs e)
			=> ShowHostMenu();

		private async void Save_Click(object sender, RoutedEventArgs e)
			=> await SafetyExtensions.IgnoreExceptions(FlushAsync, App.Logger);

		private void ShowWorkspaceMenu()
		{
			if (_controller is not { } controller)
				return;

			var snapshot = controller.Snapshot;
			var menu = new MenuFlyout();

			foreach (var listed in snapshot.Workspaces)
			{
				var id = listed.Id;
				var item = new RadioMenuFlyoutItem
				{
					Text = listed.Name,
					GroupName = WorkspaceGroup,
					IsChecked = id == snapshot.Workspace?.Id,
				};

				item.Click += async (_, _) => await SafetyExtensions.IgnoreExceptions(() => SwitchAsync(id), App.Logger);
				menu.Items.Add(item);
			}

			if (menu.Items.Count > 0)
				menu.Items.Add(new MenuFlyoutSeparator());

			var create = new MenuFlyoutSubItem { Text = WorkspaceText.NewWorkspace };

			foreach (var key in BuiltInLayouts.Keys)
			{
				var layoutKey = key;
				create.Items.Add(CreateItem(WorkspaceText.LayoutName(layoutKey), () => CreateWorkspaceAsync(layoutKey)));
			}

			menu.Items.Add(create);

			if (snapshot.Workspace is not null)
			{
				menu.Items.Add(CreateItem(WorkspaceText.RenameWorkspace, RenameWorkspaceAsync));
				menu.Items.Add(CreateItem(WorkspaceText.DeleteWorkspace, DeleteWorkspaceAsync));
			}

			menu.ShowAt(WorkspaceButton);
		}

		private void ShowLayoutMenu()
		{
			if (_controller is not { } controller || controller.Snapshot.Workspace is not { } workspace)
				return;

			var layout = workspace.Layout;
			var menu = new MenuFlyout();

			foreach (var key in BuiltInLayouts.Keys)
			{
				var layoutKey = key;
				menu.Items.Add(CreateItem(WorkspaceText.LayoutName(layoutKey), () => ApplyLayoutAsync(layoutKey)));
			}

			if (layout.TileCount > 1 || layout.Zoomed is not null)
				menu.Items.Add(new MenuFlyoutSeparator());

			if (layout.TileCount > 1)
				menu.Items.Add(CreateAction(WorkspaceText.EvenOutTiles, () => Report(controller.Edit(static current => current.Equalize()))));

			if (layout.Zoomed is not null)
				menu.Items.Add(CreateAction(WorkspaceText.ShowAllTiles, () => Report(controller.Edit(static current => current.Unzoom()))));

			menu.ShowAt(LayoutButton);
		}

		private void ShowHostMenu()
		{
			if (_controller is not { } controller || controller.Snapshot.Workspace is not { } workspace)
				return;

			var linked = workspace.LinkedHost;
			var menu = new MenuFlyout();

			menu.Items.Add(HostItem(WorkspaceText.HostNone, Guid.Empty, linked == Guid.Empty));

			foreach (var profile in _profiles)
			{
				var label = profile.Environment == HostEnvironment.Production
					? string.Format(CultureInfo.CurrentCulture, WorkspaceText.ProductionHostFormat, profile.Name)
					: profile.Name;

				menu.Items.Add(HostItem(label, profile.Id, linked == profile.Id));
			}

			menu.Items.Add(new MenuFlyoutSeparator());
			menu.Items.Add(CreateItem(WorkspaceText.OpenHostsTab, OpenHostsTabAsync));
			menu.ShowAt(HostButton);
		}

		private RadioMenuFlyoutItem HostItem(string text, Guid host, bool isChecked)
		{
			var item = new RadioMenuFlyoutItem
			{
				Text = text,
				GroupName = HostGroup,
				IsChecked = isChecked,
			};

			item.Click += async (_, _) => await SafetyExtensions.IgnoreExceptions(() => ChangeHostAsync(host), App.Logger);

			return item;
		}

		private void Tile_MenuRequested(object? sender, FrameworkElement anchor)
		{
			if (sender is not TileView view || _controller is not { } controller || controller.Snapshot.Workspace is not { } workspace)
				return;

			var id = view.Id;

			if (workspace.Layout.Find(id) is not { } tile)
				return;

			var layout = workspace.Layout;
			var menu = new MenuFlyout();

			var tools = new MenuFlyoutSubItem { Text = WorkspaceText.ChangeTool };

			foreach (var tool in WorkspaceTools.All)
			{
				var kind = tool.Kind;
				var item = new RadioMenuFlyoutItem
				{
					Text = tool.Name,
					GroupName = ToolGroup,
					IsChecked = tile.Content.Kind == kind,
				};

				item.Click += async (_, _) => await SafetyExtensions.IgnoreExceptions(() => ChangeToolAsync(id, kind), App.Logger);
				tools.Items.Add(item);
			}

			tools.Items.Add(new MenuFlyoutSeparator());
			tools.Items.Add(CreateItem(WorkspaceText.EmptyTheTile, () => ChangeToolAsync(id, TileKind.Empty)));
			menu.Items.Add(tools);

			menu.Items.Add(new MenuFlyoutSeparator());
			menu.Items.Add(CreateAction(WorkspaceText.SplitRight, () => Report(controller.Edit(current => current.Split(id, SplitDirection.Columns, TileContent.Empty)))));
			menu.Items.Add(CreateAction(WorkspaceText.SplitBelow, () => Report(controller.Edit(current => current.Split(id, SplitDirection.Rows, TileContent.Empty)))));

			if (layout.TileCount > 1)
			{
				menu.Items.Add(new MenuFlyoutSeparator());

				menu.Items.Add(layout.Zoomed == id
					? CreateAction(WorkspaceText.ShowAllTiles, () => Report(controller.Edit(static current => current.Unzoom())))
					: CreateAction(WorkspaceText.ZoomTile, () => Report(controller.Edit(current => current.Zoom(id)))));

				menu.Items.Add(CreateItem(WorkspaceText.CloseTile, () => CloseTileAsync(id)));
			}

			menu.ShowAt(anchor);
		}

		private void Tile_Activated(object? sender, EventArgs e)
		{
			if (sender is not TileView view || _controller is not { } controller)
				return;

			var id = view.Id;

			if (controller.Snapshot.Workspace?.Layout.Focused == id)
				return;

			// Where the focus is does not need a write of its own: it is written with the next change, and when the tab is closed.
			_ = controller.Edit(current => current.Focus(id), persist: false);
		}

		private void ChooseTool(TileId tile, TileKind kind)
		{
			if (_controller is not { } controller)
				return;

			Report(controller.Edit(current => current.SetContent(tile, TileTools.ContentOf(kind))));
		}

		private void RunCardAction(TileCardAction action)
			=> _ = SafetyExtensions.IgnoreExceptions(() => RunCardActionAsync(action), App.Logger);

		private Task RunCardActionAsync(TileCardAction action)
		{
			switch (action)
			{
				case TileCardAction.ChooseHost:
					ShowHostMenu();
					return Task.CompletedTask;

				case TileCardAction.ShowHosts:
					return OpenHostsTabAsync();

				case TileCardAction.OpenExplorerTab:
					return NavigationHelpers.AddNewTabAsync();

				default:
					return Task.CompletedTask;
			}
		}

		private static Task OpenHostsTabAsync()
		{
			// The tab is not made twice: the one that is open is selected, and the workspace keeps what it shows, which follows the hosts when they are changed there.
			if (NonShellTabKinds.TryFind(typeof(HostsPage), out var kind) && NonShellTabKinds.TrySelectExisting(kind))
				return Task.CompletedTask;

			return NavigationHelpers.AddNewTabByParamAsync(typeof(HostsPage), null);
		}

		private async Task SwitchAsync(Guid workspace)
		{
			if (_controller is not { } controller || controller.Snapshot.Workspace?.Id == workspace)
				return;

			if (HasSessions() && !await ConfirmAsync(WorkspaceText.SwitchTitle, WorkspaceText.EndsSessionsOnLeave, WorkspaceText.Switch))
				return;

			if (!await controller.SwitchToAsync(workspace, _lifetime.Token))
				ShowMessage(WorkspaceText.SwitchRefused);
		}

		private async Task CreateWorkspaceAsync(string layoutKey)
		{
			if (_controller is not { } controller)
				return;

			var name = await WorkspaceDialogs.AskNameAsync(
				WorkspaceText.NewWorkspaceTitle,
				WorkspaceText.NameHeader,
				WorkspaceText.Create,
				WorkspaceText.NewWorkspaceName,
				HasSessions() ? WorkspaceText.EndsSessionsOnLeave : null);

			if (name is null)
				return;

			if (!await controller.CreateAsync(name, layoutKey, _lifetime.Token))
				ShowMessage(WorkspaceText.CreateRefused);
		}

		private async Task RenameWorkspaceAsync()
		{
			if (_controller is not { } controller || controller.Snapshot.Workspace is not { } workspace)
				return;

			var name = await WorkspaceDialogs.AskNameAsync(WorkspaceText.RenameTitle, WorkspaceText.NameHeader, WorkspaceText.Rename, workspace.Name, null);

			if (name is null)
				return;

			if (!controller.Rename(name))
				ShowMessage(WorkspaceText.RenameRefused);
		}

		private async Task DeleteWorkspaceAsync()
		{
			if (_controller is not { } controller || controller.Snapshot.Workspace is not { } workspace)
				return;

			var message = string.Format(CultureInfo.CurrentCulture, WorkspaceText.DeleteMessageFormat, workspace.Name);

			if (HasSessions())
				message += " " + WorkspaceText.EndsSessionsOnLeave;

			if (!await ConfirmAsync(WorkspaceText.DeleteTitle, message, WorkspaceText.Delete))
				return;

			if (!await controller.DeleteAsync(workspace.Id, _lifetime.Token))
				ShowMessage(WorkspaceText.DeleteRefused);
		}

		private async Task ApplyLayoutAsync(string layoutKey)
		{
			if (_controller is not { } controller)
				return;

			if (HasSessions() && !await ConfirmAsync(WorkspaceText.LayoutTitle, WorkspaceText.EndsSessionsOnLayout, WorkspaceText.ChangeLayout))
				return;

			Report(controller.ReplaceLayout(layoutKey));
		}

		private async Task ChangeHostAsync(Guid host)
		{
			if (_controller is not { } controller || controller.Snapshot.Workspace is null)
				return;

			var changes = controller.PreviewLinkedHost(host);
			var ending = changes.Any(change => change.EndsSession && _tiles.TryGetValue(change.Tile, out var view) && view.HasSession);
			var production = changes.Any(static change => change.EntersProduction);

			if (ending || production)
			{
				var message = string.Join(
					" ",
					new[]
					{
						ending ? WorkspaceText.EndsSessionsOnHost : null,
						production ? WorkspaceText.EntersProduction : null,
					}.Where(static part => part is not null));

				if (!await ConfirmAsync(WorkspaceText.ChangeHostTitle, message, WorkspaceText.ChangeHost))
					return;
			}

			var result = controller.SetLinkedHost(host);

			if (result.Outcome == WorkspaceEditOutcome.UnknownHost)
				ShowMessage(WorkspaceText.HostGone);
		}

		private async Task ChangeToolAsync(TileId tile, TileKind kind)
		{
			if (_controller is not { } controller || controller.Snapshot.Workspace?.Layout.Find(tile) is not { } node || node.Content.Kind == kind)
				return;

			if (_tiles.TryGetValue(tile, out var view) && view.HasSession && !await ConfirmAsync(WorkspaceText.ChangeToolTitle, WorkspaceText.EndsSessionOnTool, WorkspaceText.ChangeTool))
				return;

			var content = kind == TileKind.Empty ? TileContent.Empty : TileTools.ContentOf(kind);

			Report(controller.Edit(current => current.SetContent(tile, content)));
		}

		private async Task CloseTileAsync(TileId tile)
		{
			if (_controller is not { } controller)
				return;

			if (_tiles.TryGetValue(tile, out var view) && view.HasSession && !await ConfirmAsync(WorkspaceText.CloseTileTitle, WorkspaceText.EndsSessionOnClose, WorkspaceText.CloseTile))
				return;

			Report(controller.Edit(current => current.Close(tile)));
		}

		/// <summary>Whether a tile holds a session that leaving, replacing or closing it would end.</summary>
		private bool HasSessions()
			=> _tiles.Values.Any(static view => view.HasSession);

		private static Task<bool> ConfirmAsync(string title, string message, string primary)
			=> DialogDisplayHelper.ShowDialogAsync(title, message, primary, WorkspaceText.Cancel);

		/// <summary>Tells the person why an edit did nothing, when it was refused. A change that was made, or that found nothing to change, needs no word.</summary>
		private void Report(WorkspaceEditResult result)
		{
			if (result.Outcome != WorkspaceEditOutcome.Refused)
				return;

			ShowMessage(result.Refusal switch
			{
				LayoutRefusal.TileLimit => string.Format(CultureInfo.CurrentCulture, WorkspaceText.TileLimitFormat, TileLimits.MaxTiles),
				LayoutRefusal.DepthLimit => string.Format(CultureInfo.CurrentCulture, WorkspaceText.DepthLimitFormat, TileLimits.MaxDepth),
				LayoutRefusal.OnlyOneTile => WorkspaceText.OnlyOneTile,
				_ => WorkspaceText.EditRefused,
			});
		}

		private static MenuFlyoutItem CreateItem(string text, Func<Task> action)
		{
			var item = new MenuFlyoutItem { Text = text };
			item.Click += async (_, _) => await SafetyExtensions.IgnoreExceptions(action, App.Logger);

			return item;
		}

		private static MenuFlyoutItem CreateAction(string text, Action action)
		{
			var item = new MenuFlyoutItem { Text = text };
			item.Click += (_, _) => action();

			return item;
		}
	}
}
