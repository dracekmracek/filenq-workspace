// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Files.App.Workspace.Hosts;
using FilenQ.Profiles;
using FilenQ.Profiles.Storage;
using FilenQ.Terminal;
using FilenQ.Workspace.Binding;
using FilenQ.Workspace.Controller;
using FilenQ.Workspace.Plans;
using FilenQ.Workspace.Tiles;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using System.Collections.Immutable;
using System.Globalization;
using Windows.ApplicationModel.DataTransfer;

namespace Files.App.Workspace.Tiles
{
	/// <summary>
	/// The content of a workspace tab: several tools on one screen as tiles (a file explorer card, the hosts, terminals, databases, the transfers), laid out by a <see cref="TileLayout"/> that is saved
	/// per workspace, and linked to a host so that one choice puts the terminal and the database on it. It is not an explorer shell, so it is registered in <see cref="NonShellTabKinds"/>.
	/// </summary>
	/// <remarks>
	/// <para>
	/// This page draws and asks; what a workspace is, how it is saved and what a change does is the <see cref="WorkspaceController"/>, which has tests that run without a window. Every tile is a
	/// <see cref="TileView"/> that holds the page of one tool as the tab bar holds the page of a tab; a terminal or a database page made here offers to connect and never connects by itself, so a
	/// workspace that is opened, restored or switched to starts no session.
	/// </para>
	/// <para>
	/// The tab keeps the workspace and the host that it showed last as its parameter, so that it comes back to the same workspace. A tab that is restored, duplicated or moved to another window opens
	/// the workspace that it names, and the file decides what it is when that workspace does not exist any more (see <see cref="WorkspaceTabTarget"/>).
	/// </para>
	/// </remarks>
	public sealed partial class WorkspacePage : Page, ITabBarItemContent
	{
		private readonly Dictionary<TileId, TileView> _tiles = [];
		private readonly Dictionary<SplitId, Border> _dividers = [];
		private readonly CancellationTokenSource _lifetime = new();

		private WorkspaceController? _controller;
		private WorkspaceTabTarget _target = WorkspaceTabTarget.Default;
		private HostDirectory _hosts = HostDirectory.Empty;
		private ImmutableArray<HostProfile> _profiles = [];
		private long _profilesRevision = -1;
		private ImmutableArray<LocalShell> _shells = [];
		private Arrangement? _arrangement;
		private SplitId? _dragging;
		private Guid _shownWorkspace;
		private string _bannerKey = string.Empty;
		private string? _message;
		private int _messageSerial;
		private readonly HashSet<string> _dismissedNotices = [];
		private bool _profilesSubscribed;
		private bool _started;
		private bool _disposed;
		private int _renderQueued;

		public WorkspacePage()
		{
			InitializeComponent();

			LayoutButton.Content = WorkspaceText.Layout;
			SaveButton.Content = WorkspaceText.SaveNow;
			WorkspaceButton.Content = WorkspaceText.Opening;
			HostButton.Content = WorkspaceText.HostNone;
			WorkspaceButton.IsEnabled = false;
			LayoutButton.IsEnabled = false;
			HostButton.IsEnabled = false;
		}

		/// <inheritdoc/>
		public bool IsCurrentInstance { get; set; }

		/// <inheritdoc/>
		public TabBarItemParameter? TabBarItemParameter { get; private set; } = new() { InitialPageType = typeof(WorkspacePage) };

		/// <inheritdoc/>
		/// <remarks>Raised when the tab shows another workspace than the one it was opened for, so that the tab is saved with the workspace that it shows.</remarks>
		public event EventHandler<TabBarItemParameter>? ContentChanged;

		/// <inheritdoc/>
		/// <remarks>Nothing can be dropped onto this tab; the tab item does not allow drops either (see <see cref="NonShellTabKinds.AddTab"/>).</remarks>
		public Task TabItemDragOver(object sender, DragEventArgs e)
		{
			e.AcceptedOperation = DataPackageOperation.None;
			return Task.CompletedTask;
		}

		/// <inheritdoc/>
		public Task TabItemDrop(object sender, DragEventArgs e)
			=> Task.CompletedTask;

		/// <summary>Called when the tab is closed (and by nothing else: switching tabs does not end a session). Writes what is not written, ends the sessions of the tiles and closes the controller.</summary>
		public void Dispose()
		{
			if (_disposed)
				return;

			_disposed = true;
			_lifetime.Cancel();

			if (_profilesSubscribed)
			{
				_profilesSubscribed = false;
				HostProfileStore.Instance.Changed -= Profiles_Changed;
			}

			var controller = _controller;
			_controller = null;

			if (controller is not null)
			{
				controller.Changed -= Controller_Changed;

				// The controller writes what the person changed and did not save yet (the focus, the size of a tile) before it closes.
				_ = SafetyExtensions.IgnoreExceptions(() => controller.DisposeAsync().AsTask(), App.Logger);
			}

			RemoveTiles(keep: null);
			Area.Children.Clear();
			_dividers.Clear();
		}

		protected override void OnNavigatedTo(NavigationEventArgs e)
		{
			base.OnNavigatedTo(e);

			if (e.Parameter is string text && WorkspaceTabTarget.TryParse(text, out var target))
				_target = target;

			// The parameter is given back as it came: the tab strip finds the selected tab by it. It is replaced when the workspace that is shown is known.
			TabBarItemParameter = new() { InitialPageType = typeof(WorkspacePage), NavigationParameter = e.Parameter };
		}

		private async void Page_Loaded(object sender, RoutedEventArgs e)
		{
			if (_disposed)
				return;

			if (_started)
			{
				// The tab was switched back to: the workspace and its sessions were kept.
				QueueRender();
				return;
			}

			_started = true;
			OpeningRing.Visibility = Visibility.Visible;
			OpeningRing.IsActive = true;

			await SafetyExtensions.IgnoreExceptions(StartAsync, App.Logger);

			// Whatever happened, the ring does not turn for ever.
			OpeningRing.IsActive = false;
			OpeningRing.Visibility = Visibility.Collapsed;
		}

		private async Task StartAsync()
		{
			var token = _lifetime.Token;

			// The hosts are listened to from the start, so that a change between reading them and listening is not lost.
			HostProfileStore.Instance.Changed += Profiles_Changed;
			_profilesSubscribed = true;

			// The hosts and the shells are known before the workspace is opened: what a tile works on is worked out against them, and they are not read again for every change.
			UseProfiles(await LoadProfilesAsync(token));
			_shells = await Task.Run(LocalShellCatalog.Discover);

			if (_disposed)
				return;

			var controller = new WorkspaceController(WorkspaceStores.Instance, WorkspaceText.DefaultWorkspaceName, App.Logger);
			_controller = controller;
			controller.Changed += Controller_Changed;

			await controller.OpenAsync(_target, _hosts, token);

			// The hosts that the controller worked with are the ones that it was given when it began; a change while the file was read is taken now.
			if (!_disposed)
				ReportRetargeted(controller.UpdateHosts(_hosts));

			QueueRender();
		}

		private static async Task<ProfileStoreSnapshot?> LoadProfilesAsync(CancellationToken cancellationToken)
		{
			try
			{
				return await HostProfileStore.Instance.LoadAsync(cancellationToken);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				// A file of hosts that cannot be read leaves every tile that needs a host without one; the Hosts tab says what is wrong with the file.
				App.Logger.LogWarning("The hosts could not be read for a workspace: {ExceptionType}", ex.GetType().Name);

				return null;
			}
		}

		/// <summary>
		/// Takes the hosts that exist now: the directory that the targets of the tiles are worked out against, and the list that the host menu offers by name. A snapshot that is older than the one
		/// that was taken already is left out: the reading at the start can end after a change that it did not see.
		/// </summary>
		/// <returns>Whether the hosts were taken.</returns>
		private bool UseProfiles(ProfileStoreSnapshot? snapshot)
		{
			if (snapshot is null || snapshot.Revision < _profilesRevision)
				return false;

			_profilesRevision = snapshot.Revision;
			_profiles = [.. snapshot.Profiles.OrderBy(static profile => profile.Name, StringComparer.CurrentCultureIgnoreCase)];
			_hosts = new HostDirectory(_profiles);

			return true;
		}

		/// <summary>Raised on any thread, after any change of the controller: the page draws the latest state once, on its own thread.</summary>
		private void Controller_Changed(object? sender, WorkspaceControllerChangedEventArgs e)
			=> QueueRender();

		/// <summary>Raised on any thread, after the hosts were changed in the Hosts tab or elsewhere.</summary>
		private void Profiles_Changed(object? sender, ProfilesChangedEventArgs e)
		{
			var snapshot = e.Snapshot;

			_ = DispatcherQueue.TryEnqueue(() => OnProfilesChanged(snapshot));
		}

		private void OnProfilesChanged(ProfileStoreSnapshot snapshot)
		{
			if (_disposed || !UseProfiles(snapshot))
				return;

			if (_controller is { } controller)
				ReportRetargeted(controller.UpdateHosts(_hosts));

			// The names that the title bars show may have changed although no target did.
			QueueRender();
		}

		/// <summary>Says what a change of the hosts did to the tiles that work on one: the sessions that ended with it, or the tiles that came to work on a production host.</summary>
		private void ReportRetargeted(ImmutableArray<TargetChange> changes)
		{
			var ended = changes.Count(static change => change.EndsSession);
			var production = changes.Count(static change => change.EntersProduction);

			if (ended > 0)
				ShowMessage(string.Format(CultureInfo.CurrentCulture, WorkspaceText.SessionsEndedFormat, ended));
			else if (production > 0)
				ShowMessage(string.Format(CultureInfo.CurrentCulture, WorkspaceText.EntersProductionFormat, production));
		}

		private void QueueRender()
		{
			if (_disposed || Interlocked.Exchange(ref _renderQueued, 1) == 1)
				return;

			if (!DispatcherQueue.TryEnqueue(Render))
				Volatile.Write(ref _renderQueued, 0);
		}

		private void Render()
		{
			Volatile.Write(ref _renderQueued, 0);

			if (_disposed || _controller is null)
				return;

			var snapshot = _controller.Snapshot;
			var shown = snapshot.Workspace?.Id ?? Guid.Empty;

			if (shown != _shownWorkspace)
			{
				// Another workspace: nothing of the tiles of the one that was shown is kept, however much the tiles look alike.
				_shownWorkspace = shown;
				_dismissedNotices.Clear();
				RemoveTiles(keep: null);
			}

			RenderBar(snapshot);
			RenderBanners(snapshot);
			RenderTiles(snapshot);
			ArrangeTiles();
			RememberInTab(snapshot);
		}

		private void RenderBar(WorkspaceControllerSnapshot snapshot)
		{
			var workspace = snapshot.Workspace;
			var open = workspace is not null;

			WorkspaceButton.IsEnabled = open;
			LayoutButton.IsEnabled = open;
			HostButton.IsEnabled = open;

			WorkspaceButton.Content = workspace?.Name ?? WorkspaceText.NoWorkspace;
			HostButton.Content = HostButtonText(workspace?.LinkedHost ?? Guid.Empty);

			SaveStatus.Text = snapshot.SaveProblem == WorkspaceSaveProblem.None ? string.Empty : WorkspaceText.NotSaved;
			SaveButton.Visibility = snapshot.SaveProblem is WorkspaceSaveProblem.Busy or WorkspaceSaveProblem.Failed ? Visibility.Visible : Visibility.Collapsed;
		}

		private string HostButtonText(Guid linkedHost)
		{
			if (linkedHost == Guid.Empty)
				return WorkspaceText.HostNone;

			var name = _hosts.TryGet(linkedHost, out var profile) ? profile.Name : WorkspaceText.HostNotFound;

			return string.Format(CultureInfo.CurrentCulture, WorkspaceText.HostButtonFormat, name);
		}

		private void RenderTiles(WorkspaceControllerSnapshot snapshot)
		{
			var workspace = snapshot.Workspace;

			if (workspace is null)
			{
				RemoveTiles(keep: null);

				return;
			}

			var layout = workspace.Layout;
			var present = new HashSet<TileId>();

			foreach (var tile in layout.Tiles)
			{
				present.Add(tile.Id);

				if (!_tiles.TryGetValue(tile.Id, out var view))
				{
					view = new TileView(tile.Id);
					view.Activated += Tile_Activated;
					view.MenuRequested += Tile_MenuRequested;

					_tiles[tile.Id] = view;
					Area.Children.Add(view);
				}

				var target = snapshot.TargetOf(tile.Id);
				var screen = TileScreens.Of(TilePlans.For(tile.Content, target, _hosts, _shells));
				var production = target is { State: TargetState.Ready, Environment: HostEnvironment.Production };
				var id = tile.Id;

				view.SetTitle(WorkspaceTools.GlyphOf(tile.Content.Kind), WorkspaceTools.NameOf(tile.Content.Kind), TileScreens.PlaceText(TilePlans.Place(target, _hosts)), production);
				view.SetFocused(layout.TileCount > 1 && layout.Focused == tile.Id);
				view.Show(screen, WorkspaceTools.All, kind => ChooseTool(id, kind), RunCardAction);
			}

			RemoveTiles(keep: present);
		}

		/// <summary>Ends the sessions of the tiles that are not in <paramref name="keep"/> and takes them off the screen; all of them when <paramref name="keep"/> is null.</summary>
		private void RemoveTiles(HashSet<TileId>? keep)
		{
			foreach (var id in _tiles.Keys.Where(id => keep is null || !keep.Contains(id)).ToList())
			{
				var view = _tiles[id];

				view.Activated -= Tile_Activated;
				view.MenuRequested -= Tile_MenuRequested;
				view.EndSession();

				Area.Children.Remove(view);
				_tiles.Remove(id);
			}

			if (keep is null)
				_arrangement = null;
		}

		private void Area_SizeChanged(object sender, SizeChangedEventArgs e)
			=> ArrangeTiles();

		/// <summary>Puts every tile and every divider where the layout says for the size of the area now.</summary>
		private void ArrangeTiles()
		{
			if (_disposed || _controller?.Snapshot.Workspace is not { } workspace)
				return;

			var width = (int)Math.Min(Math.Floor(Area.ActualWidth), ArrangeOptions.MaxMeasure);
			var height = (int)Math.Min(Math.Floor(Area.ActualHeight), ArrangeOptions.MaxMeasure);

			if (width <= 0 || height <= 0)
				return;

			var arrangement = TileArranger.Arrange(workspace.Layout, width, height);
			_arrangement = arrangement;

			foreach (var placement in arrangement.Tiles)
			{
				if (!_tiles.TryGetValue(placement.Id, out var view))
					continue;

				// A tile that is not shown (another is zoomed) stays alive: its session goes on.
				view.Visibility = placement.Visible ? Visibility.Visible : Visibility.Collapsed;

				if (!placement.Visible)
					continue;

				view.Width = placement.Bounds.Width;
				view.Height = placement.Bounds.Height;
				Canvas.SetLeft(view, placement.Bounds.X);
				Canvas.SetTop(view, placement.Bounds.Y);
			}

			ArrangeDividers(arrangement);
		}

		private void ArrangeDividers(Arrangement arrangement)
		{
			var present = new HashSet<SplitId>();

			foreach (var divider in arrangement.Dividers)
			{
				present.Add(divider.Id);

				if (!_dividers.TryGetValue(divider.Id, out var element))
				{
					element = NewDivider(divider);
					_dividers[divider.Id] = element;
					Area.Children.Add(element);
				}

				element.Width = divider.Bounds.Width;
				element.Height = divider.Bounds.Height;
				Canvas.SetLeft(element, divider.Bounds.X);
				Canvas.SetTop(element, divider.Bounds.Y);
			}

			foreach (var id in _dividers.Keys.Where(id => !present.Contains(id)).ToList())
			{
				Area.Children.Remove(_dividers[id]);
				_dividers.Remove(id);
			}
		}

		[WinRT.DynamicWindowsRuntimeCast(typeof(Style))]
		private Border NewDivider(DividerPlacement divider)
		{
			var split = divider.Id;
			var element = new Border
			{
				Style = (Style)Resources["TileDividerStyle"],
			};

			var shape = divider.Direction == SplitDirection.Columns ? InputSystemCursorShape.SizeWestEast : InputSystemCursorShape.SizeNorthSouth;
			global::Files.App.Controls.GlobalHelper.ChangeCursor(element, InputSystemCursor.Create(shape));

			// The divider and the split are captured, so that no handler has to cast its sender back to the control.
			element.PointerPressed += (_, e) => Divider_PointerPressed(element, split, e);
			element.PointerMoved += Divider_PointerMoved;
			element.PointerReleased += (_, e) => Divider_PointerReleased(element, e);
			element.PointerCaptureLost += Divider_PointerCaptureLost;
			element.PointerEntered += (_, _) => Divider_PointerEntered(element);
			element.PointerExited += (_, _) => Divider_PointerExited(element);

			return element;
		}

		private void Divider_PointerEntered(Border divider)
		{
			if (_dragging is null)
				divider.Opacity = 1;
		}

		private void Divider_PointerExited(Border divider)
		{
			if (_dragging is null)
				divider.ClearValue(OpacityProperty);
		}

		private void Divider_PointerPressed(Border divider, SplitId split, PointerRoutedEventArgs e)
		{
			if (!e.GetCurrentPoint(divider).Properties.IsLeftButtonPressed)
				return;

			_dragging = split;
			divider.CapturePointer(e.Pointer);
			e.Handled = true;
		}

		private void Divider_PointerMoved(object sender, PointerRoutedEventArgs e)
		{
			if (_dragging is not { } split || _controller is null || _arrangement?.Find(split) is not { } placement)
				return;

			var position = e.GetCurrentPoint(Area).Position;
			var along = placement.Direction == SplitDirection.Columns ? position.X : position.Y;
			var share = placement.ShareAt((int)Math.Round(along));

			e.Handled = true;

			if (share == placement.FirstShare)
				return;

			// Not written for every pixel: the position is written once, when the divider is let go.
			_ = _controller.Edit(layout => layout.Resize(split, share), persist: false);
		}

		private void Divider_PointerReleased(Border divider, PointerRoutedEventArgs e)
		{
			divider.ReleasePointerCapture(e.Pointer);
			EndDrag();
		}

		private void Divider_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
			=> EndDrag();

		private void EndDrag()
		{
			if (_dragging is null)
				return;

			_dragging = null;

			foreach (var divider in _dividers.Values)
				divider.ClearValue(OpacityProperty);

			_ = FlushAsync();
		}

		private async Task FlushAsync()
		{
			if (_controller is { } controller)
				await SafetyExtensions.IgnoreExceptions(() => controller.FlushAsync(_lifetime.Token).AsTask(), App.Logger);
		}

		/// <summary>Makes the tab keep the workspace that it shows, by its name and the host that it is on, and names the tab after it.</summary>
		private void RememberInTab(WorkspaceControllerSnapshot snapshot)
		{
			if (snapshot.Workspace is not { } workspace)
				return;

			var text = new WorkspaceTabTarget(workspace.Id, workspace.LinkedHost, workspace.Name).Serialize();

			if (TabBarItemParameter?.NavigationParameter is string current && string.Equals(current, text, StringComparison.Ordinal))
				return;

			var parameter = new TabBarItemParameter { InitialPageType = typeof(WorkspacePage), NavigationParameter = text };

			TabBarItemParameter = parameter;
			ContentChanged?.Invoke(this, parameter);
			WorkspaceTabs.Rename(this, workspace.Name);
		}
	}
}
