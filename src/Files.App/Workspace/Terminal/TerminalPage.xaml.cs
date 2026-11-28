// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Files.App.Workspace.Hosts;
using Files.App.Workspace.Remote;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Remote;
using FilenQ.Terminal;
using FilenQ.Terminal.Bridge;
using FilenQ.Terminal.Windows;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using System.Globalization;
using Windows.ApplicationModel.DataTransfer;

namespace Files.App.Workspace.Terminal
{
	/// <summary>
	/// The content of a terminal tab: a shell on a login of a saved host, over SSH, or a shell of this computer in a pseudo-console, drawn by xterm.js in a WebView2
	/// (<see cref="TerminalWebSurface"/>) and served by a <see cref="TerminalHost"/>. It is not an explorer shell, so it is registered in <see cref="NonShellTabKinds"/>.
	/// </summary>
	/// <remarks>
	/// The tab carries a <see cref="TerminalTarget"/> (which host and which login) or a <see cref="LocalTerminalTarget"/> (which shell), as JSON text. A tab opened from the
	/// Hosts tab connects or starts when it is first shown; a tab that is restored, duplicated or moved to another window does not, because it would ask for host keys and
	/// passwords that nobody expected, or start a program that nobody asked for: it offers to connect or to start.
	/// A connection is made once and kept while the tab is switched away from; the tab closing is the only thing that ends it besides the program or the network.
	/// A terminal that ended or failed is connected or started again as a new run, never reused.
	/// </remarks>
	public sealed partial class TerminalPage : Page, ITabBarItemContent, IHoldsSession
	{
		private TerminalTarget? _target;
		private LocalTerminalTarget? _local;
		private TerminalRun? _run;
		private CancellationTokenSource? _connection;
		private string? _programTitle;
		private bool _loadedOnce;
		private bool _connecting;
		private bool _disposed;

		public TerminalPage()
		{
			InitializeComponent();

			ActualThemeChanged += Page_ActualThemeChanged;
		}

		/// <inheritdoc/>
		public bool IsCurrentInstance { get; set; }

		/// <inheritdoc/>
		public TabBarItemParameter? TabBarItemParameter { get; private set; } = new() { InitialPageType = typeof(TerminalPage) };

		/// <inheritdoc/>
		/// <remarks>The parameter of the tab does not change while it is open, so there is nothing to report.</remarks>
		public event EventHandler<TabBarItemParameter>? ContentChanged
		{
			add { }
			remove { }
		}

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

		/// <inheritdoc/>
		/// <remarks>A terminal that ended or failed has none; one that is being connected has, because closing the page then stops the connection.</remarks>
		bool IHoldsSession.HasSession
			=> !_disposed && (_run is not null || _connecting);

		/// <summary>Called when the tab is closed (and by nothing else: switching tabs does not end a terminal).</summary>
		public void Dispose()
		{
			if (_disposed)
				return;

			_disposed = true;
			ActualThemeChanged -= Page_ActualThemeChanged;

			var run = _run;
			_run = null;
			ReleaseConnection();

			if (run is not null)
				_ = SafetyExtensions.IgnoreExceptions(() => run.DisposeAsync().AsTask(), App.Logger);
		}

		protected override void OnNavigatedTo(NavigationEventArgs e)
		{
			base.OnNavigatedTo(e);

			if (e.Parameter is string text)
			{
				if (LocalTerminalTarget.TryParse(text, out var local))
					_local = local;
				else if (TerminalTarget.TryParse(text, out var target))
					_target = target;
			}

			// The parameter is given back as it came: the tab strip finds the selected tab by it.
			TabBarItemParameter = new() { InitialPageType = typeof(TerminalPage), NavigationParameter = e.Parameter };
		}

		private async void Page_Loaded(object sender, RoutedEventArgs e)
		{
			if (_disposed)
				return;

			ApplyHeader();

			if (_loadedOnce)
			{
				// The tab was switched back to: the connection was kept.
				FocusTerminal();
				return;
			}

			_loadedOnce = true;

			if (_target is null && _local is null)
			{
				ShowStatus(TerminalTabText.UnknownTitle, TerminalTabText.UnknownMessage);
				return;
			}

			if (TerminalLaunchRegistry.Shared.TryConsume(_target?.Launch ?? _local?.Launch))
			{
				await SafetyExtensions.IgnoreExceptions(ConnectAsync, App.Logger);
				return;
			}

			if (_local is not null)
				ShowStatus(TerminalTabText.NotStartedTitle, $"{_local.Title}{Environment.NewLine}{TerminalTabText.NotStartedMessage}".TrimStart(), connectLabel: TerminalTabText.Start);
			else
				ShowStatus(TerminalTabText.NotConnectedTitle, $"{_target?.Title}{Environment.NewLine}{TerminalTabText.NotConnectedMessage}".TrimStart(), connectLabel: TerminalTabText.Connect);
		}

		/// <summary>The name of the login or of the shell that the tab was opened for.</summary>
		private string? TargetTitle
			=> _local?.Title ?? _target?.Title;

		private string ConnectAgainLabel
			=> _local is null ? TerminalTabText.ConnectAgain : TerminalTabText.StartAgain;

		private async void Connect_Click(object sender, RoutedEventArgs e)
			=> await SafetyExtensions.IgnoreExceptions(ConnectAsync, App.Logger);

		private void Page_ActualThemeChanged(FrameworkElement sender, object args)
			=> _run?.Surface.SetDark(IsDark);

		private bool IsDark
			=> ActualTheme == ElementTheme.Dark;

		/// <summary>
		/// Connects (or starts the shell of this computer): the files of the page and a WebView2 runtime are checked first (before anybody is asked for a password that would be
		/// wasted), then the session is made, which asks what it needs, and only then is the page started, with the session already there to serve it.
		/// </summary>
		private async Task ConnectAsync()
		{
			if (_disposed || _connecting || (_target is null && _local is null))
				return;

			_connecting = true;

			try
			{
				await DropRunAsync();

				if (_disposed)
					return;

				var connection = new CancellationTokenSource();
				_connection = connection;
				var token = connection.Token;

				CloseNotice();
				ShowStatus(string.Format(CultureInfo.CurrentCulture, _local is null ? TerminalTabText.Connecting : TerminalTabText.Starting, TargetTitle ?? TerminalTabText.TabHeader), string.Empty, busy: true);

				try
				{
					await TerminalWebSurface.EnsureAvailableAsync();

					var opened = await OpenSessionAsync(token);

					if (opened is null)
						return;

					var (session, windowsBuild) = opened.Value;

					if (_disposed || token.IsCancellationRequested)
					{
						await session.DisposeAsync();
						return;
					}

					await StartRunAsync(session, windowsBuild, token);
				}
				catch (Exception) when (_disposed)
				{
					// The tab was closed while it connected: whatever was being waited for was canceled or disposed, and there is nobody to tell.
				}
				catch (OperationCanceledException)
				{
					// A question of the connection was canceled: nothing is wrong, and nothing to explain.
					ShowStatus(_local is null ? TerminalTabText.NotConnectedTitle : TerminalTabText.NotStartedTitle, string.Empty, connectLabel: _local is null ? TerminalTabText.Connect : TerminalTabText.Start);
				}
				catch (TerminalViewStartException ex)
				{
					ShowStatus(TerminalTabText.ViewFailedTitle, string.Format(CultureInfo.CurrentCulture, TerminalTabText.ViewFailedMessage, ex.Message), connectLabel: ConnectAgainLabel);
				}
				catch (Exception ex)
				{
					App.Logger.LogWarning("A terminal could not be opened: {Type}.", ex.GetType().Name);

					if (_local is not null)
					{
						// The message of a terminal exception is written for people (it names the shell and the error code, never a path); anything else is not shown.
						var message = ex is TerminalException ? ex.Message : TerminalTabText.StartFailedMessage;
						ShowStatus(TerminalTabText.StartFailedTitle, message, connectLabel: ConnectAgainLabel);
					}
					else
					{
						var description = RemoteFailureDescription.DescribeTerminal(ex);
						ShowStatus(description.Title, description.Message, connectLabel: ConnectAgainLabel);
						RemoteFailureDialogs.OfferToForgetTrust(ex);
					}
				}
			}
			finally
			{
				_connecting = false;
			}
		}

		/// <summary>
		/// Makes the session of the tab: a connection to the login of a saved host, or the shell of this computer. When the host, the login or the shell is gone, says so in the
		/// tab and returns <see langword="null"/>.
		/// </summary>
		private async Task<(ITerminalSession Session, int WindowsBuild)?> OpenSessionAsync(CancellationToken token)
		{
			if (_local is { } local)
			{
				var shell = await Task.Run<LocalShell?>(() => LocalShellCatalog.Find(LocalShellCatalog.Discover(), local.ShellId), token);

				if (shell is null)
				{
					ShowStatus(TerminalTabText.ShellGoneTitle, TerminalTabText.ShellGoneMessage);
					return null;
				}

				// The program of a packaged application starts in a folder that means nothing to the person, so the shell starts in their own folder.
				var folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
				var options = new ConPtyOptions { WorkingDirectory = string.IsNullOrWhiteSpace(folder) ? null : folder };
				var started = await LocalTerminal.StartAsync(shell, TerminalSize.Default, options, App.Logger, token);

				return (started, LocalTerminal.WindowsBuildNumber);
			}

			if (_target is not { } target)
				return null;

			var found = await FindLoginAsync(target, token);

			if (found is null)
			{
				ShowStatus(TerminalTabText.HostGoneTitle, TerminalTabText.HostGoneMessage);
				return null;
			}

			var session = await RemoteSessionService.ConnectTerminalAsync(found.Value.Profile, found.Value.Login, TerminalSize.Default, token);

			return (session, 0);
		}

		private static async Task<(HostProfile Profile, SshEndpoint Login)?> FindLoginAsync(TerminalTarget target, CancellationToken cancellationToken)
		{
			var snapshot = await HostProfileStore.Instance.LoadAsync(cancellationToken);
			var profile = snapshot.Profiles.FirstOrDefault(candidate => candidate.Id == target.ProfileId);

			if (profile is null)
				return null;

			var login = SshLogins.Of(profile).FirstOrDefault(candidate => candidate.Id == target.EndpointId);

			return login is null ? null : (profile, login);
		}

		/// <summary>
		/// Puts the session and the page together and starts serving. The run is kept from the first line on, so that closing the tab ends everything that exists, wherever
		/// this is waiting; if starting fails, everything that was made is ended here and the failure is thrown.
		/// </summary>
		private async Task StartRunAsync(ITerminalSession session, int windowsBuild, CancellationToken token)
		{
			TerminalRun? run = null;

			try
			{
				var surface = new TerminalWebSurface(DispatcherQueue, App.Logger);
				var ui = new TerminalHostUi(DispatcherQueue, ProgramTitleChanged, ShowProblem);
				var host = new TerminalHost(session, surface, ui, logger: App.Logger);
				surface.Attach(host);

				var started = new TerminalRun(session, surface, host, DispatcherQueue, App.Logger);
				run = started;
				_run = started;
				surface.Failed += (_, _) => OnViewFailed(started);

				await surface.StartAsync(ViewHost, IsDark, screenReader: false, windowsBuild, token);
			}
			catch
			{
				if (run is null)
				{
					await session.DisposeAsync();
				}
				else
				{
					if (ReferenceEquals(_run, run))
						_run = null;

					await run.DisposeAsync();
				}

				throw;
			}

			StatusPanel.Visibility = Visibility.Collapsed;
			BusyRing.IsActive = false;
			FocusTerminal();

			_ = ServeAsync(run, token);
		}

		/// <summary>Serves the page from the session until one of them ends, then says so.</summary>
		private async Task ServeAsync(TerminalRun run, CancellationToken token)
		{
			TerminalHostEnd? end = null;

			try
			{
				end = await run.Host.RunAsync(token);
			}
			catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
			{
				return;
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning("The host of a terminal failed: {Type}.", ex.GetType().Name);
			}

			if (_disposed || !ReferenceEquals(_run, run))
				return;

			ShowEnd(end);
		}

		/// <summary>Tells how a run ended, with the way to connect again. A host that was disposed ended because this page ended it, which needs no telling.</summary>
		private void ShowEnd(TerminalHostEnd? end)
		{
			var (message, severity) = DescribeEnd(end, TargetTitle ?? TerminalTabText.TabHeader);

			if (message is not null)
				ShowNotice(message, severity, canConnect: true);
		}

		private static (string? Message, InfoBarSeverity Severity) DescribeEnd(TerminalHostEnd? end, string login)
		{
			switch (end)
			{
				case { Reason: TerminalHostEndReason.Disposed }:
					return (null, InfoBarSeverity.Informational);

				case { Reason: TerminalHostEndReason.SessionEnded, Session.Reason: TerminalEndReason.ConnectionLost }:
					return (string.Format(CultureInfo.CurrentCulture, TerminalTabText.ConnectionLost, login), InfoBarSeverity.Warning);

				case { Reason: TerminalHostEndReason.SessionEnded, Session.Reason: TerminalEndReason.Failed }:
					return (TerminalTabText.SessionFailed, InfoBarSeverity.Error);

				case { Reason: TerminalHostEndReason.SessionEnded, Session: { Reason: TerminalEndReason.Exited, ExitCode: { } code and not 0 } }:
					return (string.Format(CultureInfo.CurrentCulture, TerminalTabText.SessionEndedWithCode, code), InfoBarSeverity.Informational);

				case { Reason: TerminalHostEndReason.SessionEnded }:
					return (TerminalTabText.SessionEnded, InfoBarSeverity.Informational);

				case { Reason: TerminalHostEndReason.PageNotReady }:
					return (TerminalTabText.ViewNotReady, InfoBarSeverity.Error);

				case { Reason: TerminalHostEndReason.PageVersionNotSupported or TerminalHostEndReason.SurfaceFailed }:
					return (TerminalTabText.ViewStopped, InfoBarSeverity.Error);

				default:
					// The host failed on something of its own (logged by type): the terminal stopped, and a connection is the way out.
					return (TerminalTabText.SessionFailed, InfoBarSeverity.Error);
			}
		}

		/// <summary>The page of the terminal was lost with its web process; the session it showed cannot be shown again, so it is ended.</summary>
		private async void OnViewFailed(TerminalRun run)
		{
			if (_disposed || !ReferenceEquals(_run, run))
				return;

			_run = null;
			ReleaseConnection();
			await SafetyExtensions.IgnoreExceptions(() => run.DisposeAsync().AsTask(), App.Logger);

			if (!_disposed)
				ShowStatus(TerminalTabText.ViewStopped, string.Empty, connectLabel: ConnectAgainLabel);
		}

		/// <summary>Ends the run of an earlier connection, if there is one, and what it was waiting for.</summary>
		private async Task DropRunAsync()
		{
			var run = _run;
			_run = null;
			ReleaseConnection();

			if (run is not null)
				await run.DisposeAsync();
		}

		private void ReleaseConnection()
		{
			var connection = _connection;
			_connection = null;

			if (connection is null)
				return;

			try
			{
				connection.Cancel();
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning("A terminal's connection could not be canceled cleanly: {Type}.", ex.GetType().Name);
			}

			connection.Dispose();
		}

		private void ProgramTitleChanged(string? title)
		{
			if (_disposed)
				return;

			_programTitle = title;
			ApplyHeader();
		}

		/// <summary>Names the tab, and the window while the tab is selected, after the program's title, or the login when the program has set none.</summary>
		private void ApplyHeader()
		{
			var header = _programTitle ?? TargetTitle ?? TerminalTabText.TabHeader;
			var tab = MainPageViewModel.AppInstances.FirstOrDefault(item => ReferenceEquals(item.TabItemContent, this));

			if (tab is null)
				return;

			tab.Header = header;
			tab.Description = header;
			tab.ToolTipText = header;

			if (ReferenceEquals(Ioc.Default.GetRequiredService<MainPageViewModel>().SelectedTabItem, tab))
				MainWindow.Instance.AppWindow.Title = $"{header} - Files";
		}

		private void ShowProblem(TerminalHostProblem problem)
		{
			if (_disposed)
				return;

			var message = problem switch
			{
				TerminalHostProblem.PasteTooLarge => TerminalTabText.PasteTooLarge,
				TerminalHostProblem.InputDropped => TerminalTabText.InputDropped,
				_ => null,
			};

			if (message is not null)
				ShowNotice(message, InfoBarSeverity.Warning, canConnect: false);
		}

		private void FocusTerminal()
			=> _ = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => _run?.Surface.FocusPage());

		private void ShowNotice(string message, InfoBarSeverity severity, bool canConnect)
		{
			Notice.Severity = severity;
			Notice.Message = message;
			NoticeButton.Content = ConnectAgainLabel;
			NoticeButton.Visibility = canConnect ? Visibility.Visible : Visibility.Collapsed;
			Notice.IsOpen = true;
		}

		private void CloseNotice()
			=> Notice.IsOpen = false;

		/// <summary>Shows what the tab is doing or why it shows no terminal, over the place where the terminal would be.</summary>
		private void ShowStatus(string title, string message, bool busy = false, string? connectLabel = null)
		{
			StatusTitle.Text = title;
			StatusMessage.Text = message;
			StatusMessage.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
			BusyRing.IsActive = busy;
			BusyRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
			ConnectButton.Content = connectLabel;
			ConnectButton.Visibility = connectLabel is null ? Visibility.Collapsed : Visibility.Visible;
			StatusPanel.Visibility = Visibility.Visible;
		}
	}
}
