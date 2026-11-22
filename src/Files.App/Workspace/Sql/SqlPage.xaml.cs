// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Files.App.Workspace.Hosts;
using Files.App.Workspace.Remote;
using FilenQ.Databases;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Storage;
using FilenQ.Sql.PostgreSql;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using System.Globalization;
using Windows.ApplicationModel.DataTransfer;

namespace Files.App.Workspace.Sql
{
	/// <summary>
	/// The content of a SQL tab: statements typed into an editor, run on a PostgreSQL database of a saved host, and what the server returned in a grid. It is not an explorer
	/// shell, so it is registered in <see cref="NonShellTabKinds"/>.
	/// </summary>
	/// <remarks>
	/// The page holds no rules of its own: what may be pressed, what a failure is called and what is shown with a result are all decided by <see cref="SqlWorkbench"/> and the
	/// helpers of <c>FilenQ.Databases</c>, which have tests; the page draws one <see cref="SqlWorkbenchSnapshot"/> after another. The tab carries a <see cref="SqlTabTarget"/>
	/// (which host and which database) as JSON text. A tab opened from the Hosts tab connects when it is first shown; a tab that is restored, duplicated or moved to another
	/// window does not, because it would ask for host keys and passwords that nobody expected: it offers to connect.
	/// A connection is made once and kept while the tab is switched away from; closing the tab ends it. Every connection starts read-only: changes are allowed per connection,
	/// after a question, and are forgotten with the connection (<see cref="SqlWritePolicy"/>).
	/// </remarks>
	public sealed partial class SqlPage : Page, ITabBarItemContent
	{
		/// <summary>How many characters of a value a cell of the grid previews; the cell shows what fits of it, and the details show the value.</summary>
		private const int PreviewChars = SqlCellText.DefaultMaxChars;

		/// <summary>The width of one character in the grid, in pixels: columns are laid out from their estimated width in characters, without measuring cells.</summary>
		private const double CharacterWidth = 8;

		/// <summary>The room around the text of a cell, in pixels.</summary>
		private const double CellPadding = 24;

		/// <summary>How faint a NULL is drawn, so that it cannot be taken for the text "NULL".</summary>
		private const double NullOpacity = 0.55;

		private readonly SqlWorkbenchOptions _options = new();
		private readonly CancellationTokenSource _lifetime = new();
		private readonly DispatcherQueue _dispatcher;

		private SqlTabTarget? _target;
		private SqlWorkbench? _workbench;
		private SqlWorkbenchSnapshot? _snapshot;
		private long _renderedRevision = -1;
		private SqlRun? _shownRun;
		private CancellationTokenSource? _attempt;

		private QueryExecutionResult? _result;
		private QueryResultSet? _shownSet;
		private bool _resultAllowedWrites;
		private bool _selectingSet;
		private double[] _columnWidths = [];
		private int _gridGeneration;

		private bool _loadedOnce;
		private bool _connecting;
		private bool _disposed;

		public SqlPage()
		{
			InitializeComponent();

			_dispatcher = DispatcherQueue;
		}

		/// <inheritdoc/>
		public bool IsCurrentInstance { get; set; }

		/// <inheritdoc/>
		public TabBarItemParameter? TabBarItemParameter { get; private set; } = new() { InitialPageType = typeof(SqlPage) };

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

		/// <summary>Called when the tab is closed (and by nothing else: switching tabs does not end a connection).</summary>
		public void Dispose()
		{
			if (_disposed)
				return;

			_disposed = true;

			// A connection that is being made, a question that is being asked and a statement that runs all end with the token.
			try
			{
				_lifetime.Cancel();
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning("A SQL window could not cancel what it was doing when it was closed: {Type}.", ex.GetType().Name);
			}

			ReleaseAttempt();

			var workbench = _workbench;
			_workbench = null;

			if (workbench is not null)
			{
				workbench.Changed -= Workbench_Changed;
				_ = SafetyExtensions.IgnoreExceptions(() => workbench.DisposeAsync().AsTask(), App.Logger);
			}
		}

		protected override void OnNavigatedTo(NavigationEventArgs e)
		{
			base.OnNavigatedTo(e);

			if (e.Parameter is string text && SqlTabTarget.TryParse(text, out var target))
				_target = target;

			// The parameter is given back as it came: the tab strip finds the selected tab by it.
			TabBarItemParameter = new() { InitialPageType = typeof(SqlPage), NavigationParameter = e.Parameter };
		}

		private async void Page_Loaded(object sender, RoutedEventArgs e)
		{
			if (_disposed)
				return;

			ApplyHeader();

			if (_loadedOnce)
				return;

			_loadedOnce = true;

			TargetText.Text = TargetTitle;

			if (_target is null)
			{
				ShowStatus(SqlTabText.UnknownTitle, SqlTabText.UnknownMessage);
				return;
			}

			// The token was made when the tab was opened from the Hosts tab and is spent here: a restored, duplicated or moved tab has none, or one that was spent already.
			if (SqlLaunchRegistry.Shared.TryConsume(_target.Launch))
			{
				await SafetyExtensions.IgnoreExceptions(() => ConnectAsync(allowWrites: false), App.Logger);
				return;
			}

			ShowStatus(SqlTabText.NotConnectedTitle, SqlTabText.NotConnectedMessage, connectLabel: SqlTabText.Connect);
		}

		/// <summary>The name that the tab was opened with: the database and the host.</summary>
		private string TargetTitle
			=> _target?.Title ?? SqlTabText.TabHeader;

		// ---- Connecting ----

		private async void Connect_Click(object sender, RoutedEventArgs e)
			=> await SafetyExtensions.IgnoreExceptions(() => ConnectAsync(allowWrites: false), App.Logger);

		private async void WriteToggle_Click(object sender, RoutedEventArgs e)
		{
			// The click has already turned the button; what it asks for is what it shows now.
			var allowWrites = WriteToggle.IsChecked == true;

			await SafetyExtensions.IgnoreExceptions(() => ConnectAsync(allowWrites), App.Logger);

			// Whatever came of it (the question was declined, the connection failed), the button shows what the connection is.
			ShowMode(_workbench?.Snapshot);
		}

		private void StopConnecting_Click(object sender, RoutedEventArgs e)
		{
			_attempt?.Cancel();
			_workbench?.Cancel();
		}

		/// <summary>
		/// Connects to the database of the tab, read-only or, after the question that the host calls for, able to change data. Every connection is a new <see cref="SqlWorkbench"/>
		/// made from the host as it is saved now, so that an endpoint that was edited since is connected as it is now. The old one is closed only after the question has been
		/// answered: declining leaves the connection as it was.
		/// </summary>
		private async Task ConnectAsync(bool allowWrites)
		{
			if (_disposed || _connecting || _target is null)
				return;

			// A new connection ends the old one, and with it a transaction that is open. The buttons that lead here are off while one is; this is for any way that is not.
			if (_workbench is { Snapshot.Transaction: not PostgreSqlTransactionState.Idle })
			{
				ShowNotice(string.Empty, SqlTabText.NoticeTransactionOpen, InfoBarSeverity.Informational, canConnect: false);
				return;
			}

			_connecting = true;

			var attempt = new CancellationTokenSource();
			_attempt = attempt;

			try
			{
				var token = attempt.Token;

				if (_workbench is null)
					ShowStatus(string.Format(CultureInfo.CurrentCulture, SqlTabText.Connecting, TargetTitle), string.Empty, busy: true, cancelable: true);

				var found = await FindTargetAsync(token);

				if (found is null)
					return;

				SqlWriteConsent? consent = null;

				if (allowWrites)
				{
					var typed = await RemoteInteraction.Instance.RequestWriteConsentAsync(SqlWritePolicy.Question(found.Profile), token);

					if (typed is null || !SqlWritePolicy.TryConsent(found.Profile, typed, out consent))
					{
						if (_workbench is null)
							ShowNotConnected();

						return;
					}
				}

				ShowStatus(string.Format(CultureInfo.CurrentCulture, SqlTabText.Connecting, TargetTitle), string.Empty, busy: true, cancelable: true);

				await DropWorkbenchAsync();

				if (_disposed)
					return;

				var workbench = CreateWorkbench(found);
				_workbench = workbench;

				var outcome = await workbench.ConnectAsync(consent, token);

				if (_disposed || !ReferenceEquals(workbench, _workbench))
					return;

				// The change events were queued to this thread; this makes sure that the state the call ended in is drawn.
				Render(workbench.Snapshot);

				if (outcome == SqlConnectOutcome.Connected)
					_ = Editor.Focus(FocusState.Programmatic);
			}
			catch (OperationCanceledException)
			{
				// The person canceled, or the tab was closed: nothing is wrong, and nothing to explain.
				if (!_disposed && _workbench is null)
					ShowNotConnected();
			}
			catch (Exception) when (_disposed)
			{
				// The tab was closed while it connected: whatever was being waited for was canceled or disposed, and there is nobody to tell.
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning("A SQL window could not be connected: {Type}.", ex.GetType().Name);

				var description = DatabaseFailureDescription.Describe(ex);
				ShowStatus(description.Title, description.Message, connectLabel: SqlTabText.ConnectAgain);
			}
			finally
			{
				_connecting = false;

				if (ReferenceEquals(_attempt, attempt))
					ReleaseAttempt();
				else
					attempt.Dispose();
			}
		}

		/// <summary>Finds the host and the database of the tab among the saved hosts. When they are not there, says so in the tab and returns <see langword="null"/>.</summary>
		private async Task<OpenTarget?> FindTargetAsync(CancellationToken token)
		{
			var snapshot = await HostProfileStore.Instance.LoadAsync(token);

			if (snapshot.Status is ProfileStoreStatus.Unreadable or ProfileStoreStatus.NewerVersion)
			{
				ShowStatus(SqlTabText.HostsUnreadableTitle, SqlTabText.HostsUnreadableMessage, connectLabel: SqlTabText.ConnectAgain);
				return null;
			}

			if (_target is null || !SqlTargetLookup.TryFind(snapshot.Profiles, _target, out var found, out _))
			{
				ShowStatus(SqlTabText.HostGoneTitle, SqlTabText.HostGoneMessage);
				return null;
			}

			return new OpenTarget(found.Profile, found.Endpoint, snapshot.Profiles);
		}

		private SqlWorkbench CreateWorkbench(OpenTarget target)
		{
			var profiles = target.Profiles;
			var connector = new DatabaseConnector(
				RemoteSessionService.Connector,
				HostProfileStore.Secrets,
				SqlInteraction.Instance,
				id => profiles.FirstOrDefault(profile => profile.Id == id),
				App.Logger);

			var workbench = new SqlWorkbench(connector, target.Profile, target.Endpoint, _options, App.Logger);
			workbench.Changed += Workbench_Changed;

			return workbench;
		}

		/// <summary>Ends the connection of the tab, if there is one, and forgets what it showed: a result belongs to the connection that returned it.</summary>
		private async Task DropWorkbenchAsync()
		{
			var workbench = _workbench;
			_workbench = null;
			_snapshot = null;
			_shownRun = null;
			_renderedRevision = -1;

			ClearResult();

			if (workbench is null)
				return;

			workbench.Changed -= Workbench_Changed;
			await SafetyExtensions.IgnoreExceptions(() => workbench.DisposeAsync().AsTask(), App.Logger);
		}

		private void ReleaseAttempt()
		{
			var attempt = _attempt;
			_attempt = null;

			if (attempt is null)
				return;

			try
			{
				attempt.Cancel();
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning("The connection of a SQL window could not be canceled cleanly: {Type}.", ex.GetType().Name);
			}

			attempt.Dispose();
		}

		// ---- Running ----

		private async void Run_Click(object sender, RoutedEventArgs e)
			=> await SafetyExtensions.IgnoreExceptions(RunAsync, App.Logger);

		private async void Editor_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
		{
			var control = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

			if (e.Key != Windows.System.VirtualKey.F5 && !(e.Key == Windows.System.VirtualKey.Enter && control))
				return;

			e.Handled = true;

			await SafetyExtensions.IgnoreExceptions(RunAsync, App.Logger);
		}

		private void Cancel_Click(object sender, RoutedEventArgs e)
			=> _workbench?.Cancel();

		private async void Begin_Click(object sender, RoutedEventArgs e)
			=> await SafetyExtensions.IgnoreExceptions(() => ControlTransactionAsync(static (workbench, token) => workbench.BeginAsync(token)), App.Logger);

		private async void Commit_Click(object sender, RoutedEventArgs e)
			=> await SafetyExtensions.IgnoreExceptions(() => ControlTransactionAsync(static (workbench, token) => workbench.CommitAsync(token)), App.Logger);

		private async void Rollback_Click(object sender, RoutedEventArgs e)
			=> await SafetyExtensions.IgnoreExceptions(() => ControlTransactionAsync(static (workbench, token) => workbench.RollbackAsync(token)), App.Logger);

		/// <summary>Begins, commits or rolls back the transaction of the window. A statement that was not sent changes nothing in the workbench, so only this call knows about it, as in <see cref="RunAsync"/>.</summary>
		private async Task ControlTransactionAsync(Func<SqlWorkbench, CancellationToken, Task<SqlRun>> control)
		{
			var workbench = _workbench;

			if (_disposed || workbench is null)
				return;

			var run = await control(workbench, _lifetime.Token);

			if (_disposed || !ReferenceEquals(workbench, _workbench))
				return;

			if (run.Outcome == SqlRunOutcome.Rejected)
				ShowRunNotice(run, workbench.Snapshot);
			else
				Render(workbench.Snapshot);
		}

		/// <summary>Runs the selected text, or all of it when nothing is selected. A statement that is already running, or a connection that is not ready, is not sent: the window says so.</summary>
		private async Task RunAsync()
		{
			var workbench = _workbench;

			if (_disposed || workbench is null || !workbench.Snapshot.CanRun)
				return;

			var text = Editor.SelectedText.Length > 0 ? Editor.SelectedText : Editor.Text;

			// A text box ends its lines with a carriage return; the server is given line feeds, which is what a string literal that spans lines then holds.
			var sql = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

			var run = await workbench.RunAsync(sql, _lifetime.Token);

			if (_disposed || !ReferenceEquals(workbench, _workbench))
				return;

			// A statement that was not sent changes nothing in the workbench, so only this call knows about it.
			if (run.Outcome == SqlRunOutcome.Rejected)
				ShowRunNotice(run, workbench.Snapshot);
			else
				Render(workbench.Snapshot);
		}

		// ---- Drawing the state ----

		private void Workbench_Changed(object? sender, SqlWorkbenchChangedEventArgs e)
		{
			var snapshot = e.Snapshot;

			// Raised on whichever thread made the change.
			_ = _dispatcher.TryEnqueue(() =>
			{
				if (!_disposed && ReferenceEquals(sender, _workbench))
					Render(snapshot);
			});
		}

		/// <summary>Draws a snapshot. A snapshot that is not newer than the one that was drawn is dropped: changes are announced from several threads and can arrive out of order.</summary>
		private void Render(SqlWorkbenchSnapshot snapshot)
		{
			if (_disposed || snapshot.Revision <= _renderedRevision)
				return;

			var previous = _snapshot;
			_renderedRevision = snapshot.Revision;
			_snapshot = snapshot;

			RenderHeader(snapshot);
			RenderButtons(snapshot);
			RenderState(snapshot, previous);
			RenderStatusLine(snapshot);
		}

		private void RenderHeader(SqlWorkbenchSnapshot snapshot)
		{
			EnvironmentBadge.Visibility = _workbench?.Environment == HostEnvironment.Production ? Visibility.Visible : Visibility.Collapsed;

			if (snapshot.Target is { } target)
			{
				var text = string.Format(CultureInfo.CurrentCulture, SqlTabText.Target, target.Database, target.Host, target.Port, target.UserName);

				if (target.SshHost is { Length: > 0 } ssh)
					text = $"{text} ({string.Format(CultureInfo.CurrentCulture, SqlTabText.ThroughSsh, ssh)})";

				TargetText.Text = text;
			}
			else
			{
				TargetText.Text = TargetTitle;
			}

			ServerText.Text = snapshot.Server is { } server ? DescribeServer(server) : string.Empty;

			ShowMode(snapshot);
		}

		/// <summary>Shows whether the connection can change data, on the badge and on the button that turns that on, and whether a transaction is open.</summary>
		private void ShowMode(SqlWorkbenchSnapshot? snapshot)
		{
			var connected = snapshot is { State: SqlWorkbenchState.Ready or SqlWorkbenchState.Running or SqlWorkbenchState.Canceling };
			var writes = connected && snapshot!.AllowsWrites;
			var transaction = connected ? snapshot!.Transaction : PostgreSqlTransactionState.Idle;

			ReadOnlyBadge.Visibility = connected && !writes ? Visibility.Visible : Visibility.Collapsed;
			WriteBadge.Visibility = writes ? Visibility.Visible : Visibility.Collapsed;
			WriteToggle.IsChecked = writes;
			TransactionBadge.Visibility = transaction == PostgreSqlTransactionState.InTransaction ? Visibility.Visible : Visibility.Collapsed;
			FailedTransactionBadge.Visibility = transaction == PostgreSqlTransactionState.InFailedTransaction ? Visibility.Visible : Visibility.Collapsed;
		}

		private static string DescribeServer(PostgreSqlServerInfo server)
		{
			var tls = string.Join(", ", new[] { server.TlsProtocol, server.TlsCipher }.Where(part => !string.IsNullOrWhiteSpace(part)));

			return string.Join(
				" \u00B7 ",
				string.Format(CultureInfo.CurrentCulture, SqlTabText.Server, server.ServerVersion),
				tls.Length > 0 ? string.Format(CultureInfo.CurrentCulture, SqlTabText.Encrypted, tls) : SqlTabText.EncryptedUnknown);
		}

		private void RenderButtons(SqlWorkbenchSnapshot snapshot)
		{
			RunButton.IsEnabled = snapshot.CanRun;

			var running = snapshot.State is SqlWorkbenchState.Running or SqlWorkbenchState.Canceling;
			CancelButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
			CancelButton.IsEnabled = snapshot.State == SqlWorkbenchState.Running;
			CancelButton.Content = snapshot.State == SqlWorkbenchState.Canceling ? SqlTabText.Stopping : SqlTabText.Stop;

			BeginButton.IsEnabled = snapshot.CanBegin;
			CommitButton.IsEnabled = snapshot.CanCommit;
			RollbackButton.IsEnabled = snapshot.CanRollback;

			// A new connection takes an open transaction with it, so the mode cannot be changed before the transaction has ended.
			WriteToggle.IsEnabled = snapshot.State == SqlWorkbenchState.Ready && snapshot.CanConnect;
		}

		/// <summary>Draws what the state asks for besides the buttons: the panel of a connection that is not there, the notices, and the result of a statement that ended.</summary>
		private void RenderState(SqlWorkbenchSnapshot snapshot, SqlWorkbenchSnapshot? previous)
		{
			switch (snapshot.State)
			{
				case SqlWorkbenchState.Connecting:
					ShowStatus(string.Format(CultureInfo.CurrentCulture, SqlTabText.Connecting, TargetTitle), string.Empty, busy: true, cancelable: true);
					CloseNotice();
					return;

				case SqlWorkbenchState.Disconnected:
					if (snapshot.ConnectionFailure is { } failure)
						ShowStatus(failure.Title, failure.Message, connectLabel: SqlTabText.ConnectAgain);
					else
						ShowNotConnected();

					return;

				default:
					HideStatus();
					break;
			}

			var run = snapshot.LastRun;
			var runChanged = run is not null && !ReferenceEquals(run, _shownRun);

			if (runChanged)
			{
				_shownRun = run;
				ShowRun(run!, snapshot);
			}

			if (snapshot.State == SqlWorkbenchState.Lost)
			{
				if (previous?.State != SqlWorkbenchState.Lost || runChanged)
					ShowLostNotice(snapshot, runChanged ? run : null);
			}
			else if (snapshot.State is SqlWorkbenchState.Running or SqlWorkbenchState.Canceling)
			{
				CloseNotice();
			}
			else if (runChanged)
			{
				ShowRunNotice(run!, snapshot);
			}

			if (previous?.State == SqlWorkbenchState.Connecting && snapshot.State == SqlWorkbenchState.Ready)
				CloseNotice();
		}

		private void RenderStatusLine(SqlWorkbenchSnapshot snapshot)
			=> StatusLine.Text = snapshot.State switch
			{
				SqlWorkbenchState.Connecting => SqlTabText.StatusConnecting,
				SqlWorkbenchState.Running => SqlTabText.StatusRunning,
				SqlWorkbenchState.Canceling => SqlTabText.StatusStopping,
				SqlWorkbenchState.Lost => SqlTabText.StatusLost,
				SqlWorkbenchState.Ready => SummarizeRun(snapshot.LastRun) ?? SqlTabText.StatusReady,
				_ => SqlTabText.StatusNotConnected,
			};

		/// <summary>One line about the statement that ended last; <see langword="null"/> when there is none that ran (a statement that was not sent says so in a notice).</summary>
		private static string? SummarizeRun(SqlRun? run)
		{
			if (run is null)
				return null;

			var elapsed = FormatElapsed(run.Elapsed);

			switch (run.Outcome)
			{
				case SqlRunOutcome.Succeeded when run.IsTransactionControl:
					return string.Format(CultureInfo.CurrentCulture, SqlTabText.StatusRan, run.Number, elapsed);

				case SqlRunOutcome.Succeeded when run.Result is { } result:
					var ran = string.Format(CultureInfo.CurrentCulture, SqlTabText.StatusRan, run.Number, elapsed);

					if (result.ResultSets.Count > 1)
						return $"{ran} {string.Format(CultureInfo.CurrentCulture, SqlTabText.StatusResults, result.ResultSets.Count)}";

					if (result.ResultSets.Count == 1)
					{
						var rows = result.ResultSets[0].Rows.Count;

						return $"{ran} {(rows == 1 ? SqlTabText.StatusOneRow : string.Format(CultureInfo.CurrentCulture, SqlTabText.StatusRows, rows))}";
					}

					return $"{ran} {(result.RowsAffected is { } changed ? string.Format(CultureInfo.CurrentCulture, SqlTabText.StatusChanged, changed) : SqlTabText.StatusNoRows)}";

				case SqlRunOutcome.Failed:
					return string.Format(CultureInfo.CurrentCulture, SqlTabText.StatusFailed, run.Number, elapsed);

				case SqlRunOutcome.Canceled:
					return string.Format(CultureInfo.CurrentCulture, SqlTabText.StatusStopped, run.Number, elapsed);

				default:
					return null;
			}
		}

		private static string FormatElapsed(TimeSpan elapsed)
			=> elapsed.TotalSeconds < 1
				? string.Format(CultureInfo.CurrentCulture, SqlTabText.Milliseconds, elapsed.TotalMilliseconds)
				: elapsed.TotalMinutes < 1
					? string.Format(CultureInfo.CurrentCulture, SqlTabText.Seconds, elapsed.TotalSeconds)
					: string.Format(CultureInfo.CurrentCulture, SqlTabText.Minutes, Math.Floor(elapsed.TotalMinutes), elapsed.Seconds);

		// ---- Notices and the panel of a connection that is not there ----

		private void ShowRunNotice(SqlRun run, SqlWorkbenchSnapshot snapshot)
		{
			switch (run.Outcome)
			{
				case SqlRunOutcome.Failed when run.Failure is { } failure:
					ShowNotice(failure.Title, failure.Message, InfoBarSeverity.Error, canConnect: false);
					break;

				case SqlRunOutcome.Canceled:
					var stopped = string.Format(CultureInfo.CurrentCulture, SqlTabText.NoticeStopped, run.Number);
					ShowNotice(string.Empty, snapshot.AllowsWrites ? stopped + SqlTabText.NoticeStoppedWritable : stopped, InfoBarSeverity.Informational, canConnect: false);
					break;

				case SqlRunOutcome.Rejected:
					var message = run.Rejection switch
					{
						SqlRejection.NothingToRun => SqlTabText.NoticeNothingToRun,
						SqlRejection.TooLong => string.Format(CultureInfo.CurrentCulture, SqlTabText.NoticeTooLong, _options.MaxStatementChars),
						SqlRejection.AlreadyInTransaction => SqlTabText.NoticeAlreadyInTransaction,
						SqlRejection.NoTransaction => SqlTabText.NoticeNoTransaction,
						SqlRejection.TransactionFailed => SqlTabText.NoticeTransactionFailed,
						_ => SqlTabText.NoticeNotReady,
					};
					ShowNotice(string.Empty, message, InfoBarSeverity.Informational, canConnect: false);
					break;

				default:
					CloseNotice();
					break;
			}
		}

		/// <summary>Tells that the connection is gone and offers a new one. When a statement was running, says what became of it as well: it may or may not have been carried out.</summary>
		private void ShowLostNotice(SqlWorkbenchSnapshot snapshot, SqlRun? run)
		{
			var title = snapshot.ConnectionFailure?.Title ?? SqlTabText.StatusLost;

			ShowNotice(title, SqlLostNotice.MessageFor(snapshot, run), InfoBarSeverity.Warning, canConnect: true);
		}

		private void ShowNotice(string title, string message, InfoBarSeverity severity, bool canConnect)
		{
			Notice.Title = title;
			Notice.Message = message;
			Notice.Severity = severity;
			NoticeButton.Visibility = canConnect ? Visibility.Visible : Visibility.Collapsed;
			Notice.IsOpen = true;
		}

		private void CloseNotice()
			=> Notice.IsOpen = false;

		private void ShowNotConnected()
			=> ShowStatus(SqlTabText.NotConnectedShort, string.Empty, connectLabel: SqlTabText.Connect);

		/// <summary>Shows what the tab is doing or why it shows no editor, in place of the editor and the result.</summary>
		private void ShowStatus(string title, string message, bool busy = false, string? connectLabel = null, bool cancelable = false)
		{
			StatusTitle.Text = title;
			StatusMessage.Text = message;
			StatusMessage.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
			BusyRing.IsActive = busy;
			BusyRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
			ConnectButton.Content = connectLabel;
			ConnectButton.Visibility = connectLabel is null ? Visibility.Collapsed : Visibility.Visible;
			StopConnectingButton.Visibility = cancelable ? Visibility.Visible : Visibility.Collapsed;
			StatusPanel.Visibility = Visibility.Visible;
			WorkArea.Visibility = Visibility.Collapsed;
		}

		private void HideStatus()
		{
			StatusPanel.Visibility = Visibility.Collapsed;
			BusyRing.IsActive = false;
			WorkArea.Visibility = Visibility.Visible;
		}

		/// <summary>Names the tab, and the window while the tab is selected, after the database and the host.</summary>
		private void ApplyHeader()
		{
			var header = TargetTitle;
			var tab = MainPageViewModel.AppInstances.FirstOrDefault(item => ReferenceEquals(item.TabItemContent, this));

			if (tab is null)
				return;

			tab.Header = header;
			tab.Description = header;
			tab.ToolTipText = header;

			if (ReferenceEquals(Ioc.Default.GetRequiredService<MainPageViewModel>().SelectedTabItem, tab))
				MainWindow.Instance.AppWindow.Title = $"{header} - Files";
		}

		// ---- The result ----

		/// <summary>
		/// Draws a statement that ended: the result sets of one that ran, nothing for one that failed or was stopped (the notice says why), the old result for one that was not sent.
		/// A begin, a commit or a rollback that a button made leaves what is shown as it is: it returned nothing that could replace it.
		/// </summary>
		private void ShowRun(SqlRun run, SqlWorkbenchSnapshot snapshot)
		{
			if (run.IsTransactionControl)
				return;

			switch (run.Outcome)
			{
				case SqlRunOutcome.Succeeded when run.Result is { } result:
					ShowResult(result, snapshot.AllowsWrites);
					break;

				case SqlRunOutcome.Failed or SqlRunOutcome.Canceled:
					ClearResult();
					break;
			}
		}

		private void ShowResult(QueryExecutionResult result, bool allowsWrites)
		{
			_result = result;
			_resultAllowedWrites = allowsWrites;

			_selectingSet = true;

			try
			{
				ResultSelector.Items.Clear();

				for (var index = 0; index < result.ResultSets.Count; index++)
				{
					var rows = result.ResultSets[index].Rows.Count;
					ResultSelector.Items.Add(rows == 1
						? string.Format(CultureInfo.CurrentCulture, SqlTabText.ResultItemOneRow, index + 1)
						: string.Format(CultureInfo.CurrentCulture, SqlTabText.ResultItem, index + 1, rows));
				}

				ResultSelector.Visibility = result.ResultSets.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
				ResultSelector.SelectedIndex = result.ResultSets.Count > 0 ? 0 : -1;
			}
			finally
			{
				_selectingSet = false;
			}

			ShowSet(result.ResultSets.Count > 0 ? 0 : -1);
		}

		private void ResultSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
		{
			if (!_selectingSet)
				ShowSet(ResultSelector.SelectedIndex);
		}

		/// <summary>Shows one result set in the grid, with the notes that go with it. A negative index shows no set: only the notes.</summary>
		private void ShowSet(int index)
		{
			CloseDetails();

			var result = _result;

			if (result is null || (uint)index >= (uint)result.ResultSets.Count)
			{
				ClearGrid();
				ShowNotes(result, -1);
				return;
			}

			var set = result.ResultSets[index];

			_shownSet = set;
			_gridGeneration++;
			_columnWidths = [.. SqlColumnWidths.Estimate(set).Select(chars => (chars * CharacterWidth) + CellPadding)];

			BuildHeader(set);

			var total = _columnWidths.Sum();
			ResultList.Width = total;
			HeaderRow.Width = total;

			// The rows are at most the limit of the library, so the copy is small; a list is what the control virtualizes best.
			ResultList.ItemsSource = null;
			ResultList.ItemsSource = new List<IReadOnlyList<QueryCell>>(set.Rows);

			ShowNotes(result, index);
		}

		private void BuildHeader(QueryResultSet set)
		{
			HeaderRow.Children.Clear();
			HeaderRow.ColumnDefinitions.Clear();

			for (var column = 0; column < set.Columns.Count; column++)
			{
				HeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(_columnWidths[column]) });

				// The name comes from the server, so it is shown the way a value is: what cannot be seen is written out.
				var name = SqlCellText.Preview(new QueryCell(set.Columns[column].Name, IsTruncated: false)).Text;
				var header = new TextBlock
				{
					Text = name,
					FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
					Margin = new Thickness(8, 0, 8, 0),
					VerticalAlignment = VerticalAlignment.Center,
					MaxLines = 1,
					TextTrimming = TextTrimming.CharacterEllipsis,
				};
				ToolTipService.SetToolTip(header, string.Format(CultureInfo.CurrentCulture, SqlTabText.ValueOf, name, set.Columns[column].DataTypeName));
				Grid.SetColumn(header, column);
				HeaderRow.Children.Add(header);
			}
		}

		private void ClearResult()
		{
			_result = null;
			_resultAllowedWrites = false;

			_selectingSet = true;

			try
			{
				ResultSelector.Items.Clear();
				ResultSelector.Visibility = Visibility.Collapsed;
			}
			finally
			{
				_selectingSet = false;
			}

			ClearGrid();
			ResultNotes.IsOpen = false;
			CloseDetails();
		}

		private void ClearGrid()
		{
			_shownSet = null;
			_columnWidths = [];
			_gridGeneration++;

			ResultList.ItemsSource = null;
			HeaderRow.Children.Clear();
			HeaderRow.ColumnDefinitions.Clear();
			HeaderRow.Width = 0;
			ResultList.Width = 0;
		}

		/// <summary>Tells what a person must know about a result besides its rows: that it was cut, and where, and that no rows came back.</summary>
		private void ShowNotes(QueryExecutionResult? result, int shownSet)
		{
			if (result is null)
			{
				ResultNotes.IsOpen = false;
				return;
			}

			var notes = SqlResultNotes.For(result, shownSet, _resultAllowedWrites);
			var lines = new List<string>();

			if (notes.HasFlag(SqlResultNote.RowsCut))
				lines.Add(string.Format(CultureInfo.CurrentCulture, SqlTabText.NoteRowsCut, _shownSet?.Rows.Count ?? 0));

			if (notes.HasFlag(SqlResultNote.ValuesCut))
				lines.Add(string.Format(CultureInfo.CurrentCulture, SqlTabText.NoteValuesCut, _options.Limits.MaxCellLength));

			if (notes.HasFlag(SqlResultNote.ResultSetsCut))
				lines.Add(string.Format(CultureInfo.CurrentCulture, SqlTabText.NoteResultSetsCut, _options.Limits.MaxResultSets));

			if (notes.HasFlag(SqlResultNote.StoppedAfterLimitWhileWritable))
				lines.Add(SqlTabText.NoteStoppedWritable);

			var cut = lines.Count > 0;

			if (notes.HasFlag(SqlResultNote.NoRowsReturned))
				lines.Add(SqlTabText.NoteNoRows);

			ResultNotes.Severity = cut ? InfoBarSeverity.Warning : InfoBarSeverity.Informational;
			ResultNotes.Message = string.Join(Environment.NewLine, lines);
			ResultNotes.IsOpen = lines.Count > 0;
		}

		/// <summary>Fills the row of the grid for an item: the cells are made once for a result and set again for each row that the list shows, because the list recycles its rows.</summary>
		[WinRT.DynamicWindowsRuntimeCast(typeof(Grid))]
		[WinRT.DynamicWindowsRuntimeCast(typeof(TextBlock))]
		private void ResultList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
		{
			if (args.InRecycleQueue || args.ItemContainer.ContentTemplateRoot is not Grid row || args.Item is not IReadOnlyList<QueryCell> cells)
				return;

			var widths = _columnWidths;

			if (row.Tag is not int generation || generation != _gridGeneration)
			{
				row.Children.Clear();
				row.ColumnDefinitions.Clear();

				for (var column = 0; column < widths.Length; column++)
				{
					row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(widths[column]) });

					var cell = new TextBlock
					{
						Margin = new Thickness(8, 0, 8, 0),
						VerticalAlignment = VerticalAlignment.Center,
						MaxLines = 1,
						TextTrimming = TextTrimming.CharacterEllipsis,
						Tag = column,
					};
					cell.Tapped += Cell_Tapped;
					Grid.SetColumn(cell, column);
					row.Children.Add(cell);
				}

				row.Tag = _gridGeneration;
			}

			row.DataContext = cells;

			for (var column = 0; column < widths.Length && column < row.Children.Count; column++)
			{
				var cell = (TextBlock)row.Children[column];

				if (column < cells.Count)
				{
					var view = SqlCellText.Preview(cells[column], PreviewChars);
					cell.Text = view.Text;
					cell.Opacity = view.Kind == SqlCellKind.Null ? NullOpacity : 1;
				}
				else
				{
					cell.Text = string.Empty;
				}
			}
		}

		// ---- The value of a cell ----

		[WinRT.DynamicWindowsRuntimeCast(typeof(Grid))]
		[WinRT.DynamicWindowsRuntimeCast(typeof(TextBlock))]
		private void Cell_Tapped(object sender, TappedRoutedEventArgs e)
		{
			if (sender is not TextBlock { Tag: int column, Parent: Grid { DataContext: IReadOnlyList<QueryCell> cells } } || _shownSet is not { } set)
				return;

			if (column >= cells.Count || column >= set.Columns.Count)
				return;

			var name = SqlCellText.Preview(new QueryCell(set.Columns[column].Name, IsTruncated: false)).Text;
			var header = string.Format(CultureInfo.CurrentCulture, SqlTabText.ValueOf, name, set.Columns[column].DataTypeName);

			DetailsHeader.Text = cells[column].IsTruncated ? $"{header} - {SqlTabText.ValueCut}" : header;
			DetailsBox.Text = cells[column].Text ?? SqlCellText.NullText;
			DetailsArea.Visibility = Visibility.Visible;
		}

		private void CloseDetails_Click(object sender, RoutedEventArgs e)
			=> CloseDetails();

		private void CloseDetails()
		{
			DetailsArea.Visibility = Visibility.Collapsed;
			DetailsBox.Text = string.Empty;
		}

		// ---- Copying rows ----

		private void CopyRows_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
		{
			args.Handled = true;
			CopyRows(includeHeader: false);
		}

		private void CopyRows_Click(object sender, RoutedEventArgs e)
			=> CopyRows(includeHeader: false);

		private void CopyRowsWithHeader_Click(object sender, RoutedEventArgs e)
			=> CopyRows(includeHeader: true);

		/// <summary>
		/// Puts the selected rows on the clipboard as tab-separated text: the values themselves, not what the grid shows of them. What a database returned can be sensitive, so the
		/// text is kept out of the clipboard history and is not synchronized to the person's other devices.
		/// </summary>
		private void CopyRows(bool includeHeader)
		{
			if (_shownSet is not { } set)
				return;

			var indexes = new List<int>();

			foreach (var range in ResultList.SelectedRanges)
			{
				for (var index = range.FirstIndex; index <= range.LastIndex && index < set.Rows.Count; index++)
					indexes.Add(index);
			}

			if (indexes.Count == 0)
			{
				ShowNotice(string.Empty, SqlTabText.NothingSelected, InfoBarSeverity.Informational, canConnect: false);
				return;
			}

			try
			{
				var data = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
				data.SetText(SqlResultExport.ToTabSeparated(set, indexes, includeHeader));
				Clipboard.SetContentWithOptions(data, new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false });

				ShowNotice(string.Empty, string.Format(CultureInfo.CurrentCulture, SqlTabText.Copied, indexes.Count), InfoBarSeverity.Success, canConnect: false);
			}
			catch (Exception ex)
			{
				// The clipboard can be held by another program for a moment.
				App.Logger.LogWarning("Rows of a result could not be put on the clipboard: {Type}.", ex.GetType().Name);
				ShowNotice(string.Empty, SqlTabText.CopyFailed, InfoBarSeverity.Warning, canConnect: false);
			}
		}

		/// <summary>The host, the database and every saved host, as they were when a connection was started.</summary>
		private sealed record OpenTarget(HostProfile Profile, PostgreSqlEndpoint Endpoint, IReadOnlyList<HostProfile> Profiles);
	}
}
