// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Workspace.Plans;
using FilenQ.Workspace.Tiles;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;

namespace Files.App.Workspace.Tiles
{
	/// <summary>
	/// One tile of a workspace: a title bar with the tool, where it works and the menu of the tile, and below it the page of the tool, or a card that says why there is none. The tile holds the
	/// page for as long as <see cref="TileScreen.Key"/> stays the same, and ends it (the page is disposed, which closes a terminal or a database connection) when the screen changes or the tile goes.
	/// </summary>
	/// <remarks>
	/// A page is made in a <see cref="Frame"/> the way the tab bar makes the content of a tab (no cache, no navigation stack), so the pages that are tabs are used here as they are. A page made
	/// here has no launch token, so a terminal or a database page offers to connect instead of connecting.
	/// </remarks>
	internal sealed partial class TileView : UserControl
	{
		private Frame? _pageFrame;
		private string? _shownKey;

		public TileView(TileId id)
		{
			InitializeComponent();

			Id = id;
			ProductionText.Text = WorkspaceText.Production;
			AutomationProperties.SetName(MenuButton, WorkspaceText.TileMenu);

			// A press inside the tile gives it the focus, also when the content handled the press.
			AddHandler(PointerPressedEvent, new PointerEventHandler(Tile_PointerPressed), handledEventsToo: true);
			GotFocus += Tile_GotFocus;
		}

		/// <summary>The tile that this view shows.</summary>
		public TileId Id { get; }

		/// <summary>Whether the page that is shown has a session open, or is opening one, which closing or replacing the tile ends. A page that offers to connect has none.</summary>
		public bool HasSession
			=> _pageFrame?.Content is IHoldsSession { HasSession: true };

		/// <summary>Raised when the person pressed or focused something in the tile: the tile should have the focus of the workspace.</summary>
		public event EventHandler? Activated;

		/// <summary>Raised when the person asked for the menu of the tile; the argument is the button to show it at.</summary>
		public event EventHandler<FrameworkElement>? MenuRequested;

		/// <summary>Sets the title bar.</summary>
		/// <param name="glyph">The glyph of the tool.</param>
		/// <param name="tool">The name of the tool.</param>
		/// <param name="place">Where the tool works: the host, this computer, or nothing.</param>
		/// <param name="production">Whether the host is a production host, which the tile says.</param>
		public void SetTitle(string glyph, string tool, string place, bool production)
		{
			ToolIcon.Glyph = glyph;
			ToolName.Text = tool;
			PlaceName.Text = place;
			ProductionBadge.Visibility = production ? Visibility.Visible : Visibility.Collapsed;
			ProductionRing.Visibility = production ? Visibility.Visible : Visibility.Collapsed;
		}

		/// <summary>Shows whether the tile is the one that has the focus of the workspace.</summary>
		public void SetFocused(bool focused)
			=> FocusRing.Visibility = focused ? Visibility.Visible : Visibility.Collapsed;

		/// <summary>
		/// Shows what the screen says, and does nothing when the screen is the one that is shown already. Another screen ends the page that is shown first.
		/// </summary>
		/// <param name="screen">What to show.</param>
		/// <param name="tools">The tools that a tile that has none offers.</param>
		/// <param name="chooseTool">Called with the tool that the person picked in a tile that has none.</param>
		/// <param name="cardAction">Called with what the button of a card does, when the person pressed it.</param>
		public void Show(TileScreen screen, IReadOnlyList<ToolChoice> tools, Action<TileKind> chooseTool, Action<TileCardAction> cardAction)
		{
			ArgumentNullException.ThrowIfNull(screen);
			ArgumentNullException.ThrowIfNull(tools);
			ArgumentNullException.ThrowIfNull(chooseTool);
			ArgumentNullException.ThrowIfNull(cardAction);

			if (string.Equals(_shownKey, screen.Key, StringComparison.Ordinal))
				return;

			EndSession();
			_shownKey = screen.Key;

			if (screen.IsChooser)
				Body.Children.Add(BuildChooser(tools, chooseTool));
			else if (screen.PageType is null)
				Body.Children.Add(BuildCard(screen.Heading, screen.Message, screen.Action, cardAction));
			else
				HostPage(screen);
		}

		/// <summary>Ends the page that is shown, if there is one, and leaves the tile empty. The tile can be given another screen afterwards.</summary>
		public void EndSession()
		{
			_shownKey = null;

			var frame = _pageFrame;
			_pageFrame = null;

			if (frame is not null)
			{
				try
				{
					(frame.Content as ITabBarItemContent)?.Dispose();
				}
				catch (Exception ex)
				{
					// A page that does not close cleanly is not allowed to keep the tile, and the workspace, from closing. Only the type is logged: what the page held is not.
					App.Logger.LogWarning("A tool of a tile did not close cleanly: {ExceptionType}", ex.GetType().Name);
				}

				frame.Content = null;
			}

			Body.Children.Clear();
		}

		private void HostPage(TileScreen screen)
		{
			var frame = new Frame
			{
				CacheSize = 0,
				IsNavigationStackEnabled = false,
			};

			Body.Children.Add(frame);
			_pageFrame = frame;

			try
			{
				frame.Navigate(screen.PageType!, screen.PageParameter, new SuppressNavigationTransitionInfo());
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning("A tool could not be shown in a tile: {ExceptionType}", ex.GetType().Name);

				EndSession();
				_shownKey = screen.Key;
				Body.Children.Add(BuildCard(WorkspaceText.ToolFailedHeading, WorkspaceText.ToolFailedMessage, TileCardAction.None, static _ => { }));
			}
		}

		private static ScrollViewer BuildCard(string heading, string message, TileCardAction action, Action<TileCardAction> cardAction)
		{
			var panel = new StackPanel
			{
				MaxWidth = 420,
				Padding = new Thickness(16),
				HorizontalAlignment = HorizontalAlignment.Center,
				VerticalAlignment = VerticalAlignment.Center,
				Spacing = 8,
			};

			panel.Children.Add(new TextBlock
			{
				Text = heading,
				FontSize = 16,
				FontWeight = FontWeights.SemiBold,
				TextAlignment = TextAlignment.Center,
				TextWrapping = TextWrapping.Wrap,
			});

			panel.Children.Add(new TextBlock
			{
				Text = message,
				Opacity = 0.8,
				TextAlignment = TextAlignment.Center,
				TextWrapping = TextWrapping.Wrap,
			});

			if (action != TileCardAction.None)
			{
				var button = new Button
				{
					Content = ActionText(action),
					HorizontalAlignment = HorizontalAlignment.Center,
				};

				button.Click += (_, _) => cardAction(action);
				panel.Children.Add(button);
			}

			return new ScrollViewer
			{
				Content = panel,
				VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			};
		}

		private static ScrollViewer BuildChooser(IReadOnlyList<ToolChoice> tools, Action<TileKind> chooseTool)
		{
			var panel = new StackPanel
			{
				MaxWidth = 280,
				Padding = new Thickness(16),
				HorizontalAlignment = HorizontalAlignment.Center,
				VerticalAlignment = VerticalAlignment.Center,
				Spacing = 6,
			};

			panel.Children.Add(new TextBlock
			{
				Text = WorkspaceText.ChooserHeading,
				FontWeight = FontWeights.SemiBold,
				TextAlignment = TextAlignment.Center,
				TextWrapping = TextWrapping.Wrap,
			});

			foreach (var tool in tools)
			{
				var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
				row.Children.Add(new FontIcon { Glyph = tool.Glyph, FontSize = 16 });
				row.Children.Add(new TextBlock { Text = tool.Name });

				var button = new Button
				{
					Content = row,
					HorizontalAlignment = HorizontalAlignment.Stretch,
					HorizontalContentAlignment = HorizontalAlignment.Left,
				};

				var kind = tool.Kind;
				button.Click += (_, _) => chooseTool(kind);
				panel.Children.Add(button);
			}

			return new ScrollViewer
			{
				Content = panel,
				VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			};
		}

		private static string ActionText(TileCardAction action)
			=> action switch
			{
				TileCardAction.ChooseHost => WorkspaceText.ChooseHost,
				TileCardAction.ShowHosts => WorkspaceText.OpenHostsTab,
				TileCardAction.OpenExplorerTab => WorkspaceText.OpenExplorerTab,
				_ => string.Empty,
			};

		private void Tile_PointerPressed(object sender, PointerRoutedEventArgs e)
			=> Activated?.Invoke(this, EventArgs.Empty);

		private void Tile_GotFocus(object sender, RoutedEventArgs e)
			=> Activated?.Invoke(this, EventArgs.Empty);

		private void Menu_Click(object sender, RoutedEventArgs e)
			=> MenuRequested?.Invoke(this, MenuButton);
	}
}
