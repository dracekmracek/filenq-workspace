// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote;
using FilenQ.RemoteFiles;
using FilenQ.RemoteFiles.Sync;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Files.App.Workspace.Transfers
{
	/// <summary>
	/// The one dialog of a synchronization, which changes what it shows as the work goes on: the options, the comparison (a dry run that changes nothing), the review of what would be done, the run, and its
	/// result. The person confirms once, after seeing the list, and the dialog cannot be closed by accident while the folders are compared or the changes are made: closing then stops the work, which is
	/// what a stop is. It works on a session that the caller leased for it (a dialog that is open cannot ask for a password or a key, so the connecting is done first), and is used on the UI thread only.
	/// </summary>
	internal sealed class SyncDialog
	{
		/// <summary>The most lines that the review lists; the plan is cut short for the screen with what removes something first, and the totals count all of it.</summary>
		private const int MaxListed = 5000;

		private const int MaxProblemsShown = 100;

		private const int MaxFailuresShown = 200;

		private readonly IRemoteFileSession _session;
		private readonly string _serverFolder;
		private readonly string _remoteFolder;
		private readonly string _localFolder;
		private readonly ContentDialog _dialog;
		private readonly CancellationTokenSource _closed = new();

		private readonly StackPanel _options = new() { Spacing = 12, MinWidth = 520 };
		private readonly InfoBar _optionsError = new() { Severity = InfoBarSeverity.Error, IsClosable = false, IsOpen = false };
		private readonly RadioButtons _direction = new() { Header = SyncText.DirectionHeader };
		private readonly CheckBox _delete = new();
		private readonly CheckBox _overwriteNewer = new() { Content = SyncText.OverwriteNewer };
		private readonly ComboBox _compare = new() { Header = SyncText.CompareHeader, HorizontalAlignment = HorizontalAlignment.Stretch };
		private readonly TextBox _exclude = new()
		{
			Header = SyncText.ExcludeHeader,
			PlaceholderText = SyncText.ExcludePlaceholder,
			AcceptsReturn = true,
			TextWrapping = TextWrapping.NoWrap,
			MinHeight = 72,
			MaxHeight = 140,
		};

		private readonly ScrollViewer _optionsView;
		private readonly StackPanel _scanView = new() { Spacing = 12, MinWidth = 520 };
		private readonly TextBlock _scanText = new() { TextWrapping = TextWrapping.Wrap };
		private readonly StackPanel _runView = new() { Spacing = 12, MinWidth = 520 };
		private readonly ProgressBar _runBar = new() { Minimum = 0, Maximum = 1 };
		private readonly TextBlock _runText = new() { TextWrapping = TextWrapping.Wrap };
		private readonly TextBlock _runPath = new() { TextWrapping = TextWrapping.WrapWholeWords, Opacity = 0.8 };

		private Stage _stage;
		private Task? _workTask;
		private CancellationTokenSource? _work;
		private SyncPlan? _plan;
		private SyncProgress? _lastProgress;
		private CheckBox? _emptyConfirm;

		private SyncDialog(IRemoteFileSession session, string serverFolder, string remoteFolder, string localFolder)
		{
			_session = session;
			_serverFolder = serverFolder;
			_remoteFolder = remoteFolder;
			_localFolder = localFolder;

			_direction.Items.Add(SyncText.ToServer);
			_direction.Items.Add(SyncText.ToComputer);
			_direction.Items.Add(SyncText.BothWays);
			_direction.SelectedIndex = 0;
			_direction.SelectionChanged += (_, _) => UpdateOptionStates();

			_compare.Items.Add(SyncText.CompareSizeAndTime);
			_compare.Items.Add(SyncText.CompareSize);
			_compare.Items.Add(SyncText.CompareTime);
			_compare.SelectedIndex = 0;

			_options.Children.Add(_optionsError);
			_options.Children.Add(Row(SyncText.ThisComputer, localFolder));
			_options.Children.Add(Row(SyncText.Server, serverFolder));
			_options.Children.Add(_direction);
			_options.Children.Add(_delete);
			_options.Children.Add(_overwriteNewer);
			_options.Children.Add(_compare);
			_options.Children.Add(_exclude);
			_options.Children.Add(new TextBlock { Text = SyncText.ExcludeHelp, TextWrapping = TextWrapping.Wrap, Opacity = 0.8 });
			UpdateOptionStates();
			_optionsView = new ScrollViewer { Content = _options, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 560 };

			// The views of the comparison and of the run are built once and shown again for each comparison and run: a control has one parent only.
			_scanView.Children.Add(new ProgressBar { IsIndeterminate = true });
			_scanView.Children.Add(_scanText);
			_runView.Children.Add(new TextBlock { Text = SyncText.Running, TextWrapping = TextWrapping.Wrap });
			_runView.Children.Add(_runBar);
			_runView.Children.Add(_runText);
			_runView.Children.Add(_runPath);

			_dialog = new ContentDialog { Title = SyncText.Title };
			_dialog.PrimaryButtonClick += OnPrimaryClick;
			_dialog.SecondaryButtonClick += OnSecondaryClick;
			_dialog.Closing += OnClosing;
		}

		private enum Stage
		{
			Options,
			Scanning,
			Review,
			Running,
			Done,
		}

		/// <summary>Shows the dialog and returns when it was closed and the work it started has ended.</summary>
		/// <param name="session">A session that the caller leased and keeps until this returns.</param>
		/// <param name="serverFolder">The synchronized folder of the server as an address, for the person to read.</param>
		/// <param name="remoteFolder">The path of that folder on the server.</param>
		public static async Task ShowAsync(IRemoteFileSession session, string serverFolder, string remoteFolder, string localFolder)
		{
			var dialog = new SyncDialog(session, serverFolder, remoteFolder, localFolder);

			await dialog.RunAsync();
		}

		private async Task RunAsync()
		{
			ShowOptions(error: null);

			try
			{
				await _dialog.TryShowAsync();
			}
			finally
			{
				// The work stops, and the session stays in use until it has: the caller gives it back when this returns.
				await _closed.CancelAsync();

				// How the work ended was shown by the stage that started it; waiting here must not throw it again.
				if (_workTask is { } running)
					await Task.WhenAny(running);
			}
		}

		// ---- The stages ----

		private void ShowOptions(string? error)
		{
			_stage = Stage.Options;
			_optionsError.Message = error ?? string.Empty;
			_optionsError.IsOpen = error is not null;

			_dialog.Title = SyncText.Title;
			_dialog.Content = _optionsView;
			_dialog.PrimaryButtonText = SyncText.Compare;
			_dialog.SecondaryButtonText = string.Empty;
			_dialog.CloseButtonText = SyncText.Cancel;
			_dialog.IsPrimaryButtonEnabled = true;
			_dialog.DefaultButton = ContentDialogButton.Primary;
		}

		private void ShowScanning()
		{
			_stage = Stage.Scanning;
			_scanText.Text = SyncText.Scanning;

			_dialog.Title = SyncText.Title;
			_dialog.Content = _scanView;
			_dialog.PrimaryButtonText = string.Empty;
			_dialog.SecondaryButtonText = string.Empty;
			_dialog.CloseButtonText = SyncText.Cancel;
			_dialog.DefaultButton = ContentDialogButton.Close;
		}

		private void ShowReview(SyncPlan plan)
		{
			_stage = Stage.Review;
			_emptyConfirm = null;

			var panel = new StackPanel { Spacing = 10, MinWidth = 520 };
			var removes = plan.FilesToDelete + plan.FoldersToDelete > 0;

			if (plan.IsEmpty)
			{
				panel.Children.Add(new TextBlock { Text = plan.ProblemsTotal > 0 ? SyncText.NothingToDo : SyncText.Alike, TextWrapping = TextWrapping.Wrap });
			}
			else
			{
				var summary = new StackPanel { Spacing = 2 };

				if (plan.UploadCount > 0)
					summary.Children.Add(Line(SyncText.Format(SyncText.SummarySend, plan.UploadCount, plan.BytesToUpload.ToSizeString())));

				if (plan.DownloadCount > 0)
					summary.Children.Add(Line(SyncText.Format(SyncText.SummaryFetch, plan.DownloadCount, plan.BytesToDownload.ToSizeString())));

				if (plan.FoldersToCreate > 0)
					summary.Children.Add(Line(SyncText.Format(SyncText.SummaryFolders, plan.FoldersToCreate)));

				if (plan.FilesToDelete > 0)
					summary.Children.Add(Line(SyncText.Format(SyncText.SummaryDeleteFiles, plan.FilesToDelete), bold: true));

				if (plan.FoldersToDelete > 0)
					summary.Children.Add(Line(SyncText.Format(SyncText.SummaryDeleteFolders, plan.FoldersToDelete), bold: true));

				panel.Children.Add(summary);
			}

			var alike = new StackPanel { Spacing = 2, Opacity = 0.8 };

			if (plan.UpToDate > 0)
				alike.Children.Add(Line(SyncText.Format(SyncText.SummaryAlike, plan.UpToDate)));

			if (plan.Excluded > 0)
				alike.Children.Add(Line(SyncText.Format(SyncText.SummaryExcluded, plan.Excluded)));

			if (plan.LeftOut > 0)
				alike.Children.Add(Line(SyncText.Format(SyncText.SummaryLeftOut, plan.LeftOut)));

			if (alike.Children.Count > 0)
				panel.Children.Add(alike);

			if (plan.TimesNotCompared)
				panel.Children.Add(Notice(SyncText.TimesNotCompared, InfoBarSeverity.Informational));

			if (removes && plan.Options.Direction is SyncDirection.RemoteToLocal)
				panel.Children.Add(Notice(SyncText.LocalDeletePermanent, InfoBarSeverity.Warning));

			if (plan.SourceFolderIsEmpty)
			{
				panel.Children.Add(Notice(SyncText.EmptySource, InfoBarSeverity.Error));

				_emptyConfirm = new CheckBox { Content = SyncText.EmptySourceConfirm };
				_emptyConfirm.Checked += (_, _) => UpdateReviewButtons(plan);
				_emptyConfirm.Unchecked += (_, _) => UpdateReviewButtons(plan);
				panel.Children.Add(_emptyConfirm);
			}

			if (plan.ProblemsTotal > 0)
			{
				panel.Children.Add(Header(SyncText.Format(SyncText.ProblemsHeader, plan.ProblemsTotal)));

				var problems = plan.Problems.Take(MaxProblemsShown).Select(static problem => SyncText.Describe(problem)).ToList();

				if (plan.ProblemsTotal > problems.Count)
					problems.Add(SyncText.Format(SyncText.ListedMore, plan.ProblemsTotal - problems.Count));

				panel.Children.Add(new ListView { ItemsSource = problems, SelectionMode = ListViewSelectionMode.None, MaxHeight = 140 });
			}

			if (!plan.IsEmpty)
			{
				panel.Children.Add(Header(SyncText.ListedHeader));

				var lines = plan.ByRisk().Take(MaxListed).Select(static action => SyncText.Describe(action)).ToList();

				if (plan.Actions.Count > lines.Count)
					lines.Add(SyncText.Format(SyncText.ListedMore, plan.Actions.Count - lines.Count));

				panel.Children.Add(new ListView { ItemsSource = lines, SelectionMode = ListViewSelectionMode.None, MaxHeight = 260 });
			}

			_dialog.Title = SyncText.Title;
			_dialog.Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 560 };
			_dialog.PrimaryButtonText = removes ? SyncText.DeleteAndSynchronize : SyncText.Synchronize;
			_dialog.SecondaryButtonText = SyncText.Back;
			_dialog.CloseButtonText = SyncText.Cancel;

			// A review that deletes is confirmed with a click on its own button: Enter takes the way out.
			_dialog.DefaultButton = removes ? ContentDialogButton.Close : ContentDialogButton.Primary;
			UpdateReviewButtons(plan);
		}

		private void UpdateReviewButtons(SyncPlan plan)
			=> _dialog.IsPrimaryButtonEnabled = !plan.IsEmpty && (_emptyConfirm is null || _emptyConfirm.IsChecked == true);

		private void ShowRunning(SyncPlan plan)
		{
			_stage = Stage.Running;
			_lastProgress = null;
			_runBar.Maximum = Math.Max(1, plan.Actions.Count);
			_runBar.Value = 0;
			_runText.Text = SyncText.Format(SyncText.RunProgress, 0, plan.Actions.Count);
			_runPath.Text = string.Empty;

			_dialog.Title = SyncText.Title;
			_dialog.Content = _runView;
			_dialog.PrimaryButtonText = string.Empty;
			_dialog.SecondaryButtonText = string.Empty;
			_dialog.CloseButtonText = SyncText.Cancel;
			_dialog.DefaultButton = ContentDialogButton.Close;
		}

		/// <summary>Shows how the run ended: with its result, or, when it did not end by itself (<paramref name="result"/> is <see langword="null"/>), because the person stopped it or because of <paramref name="error"/>.</summary>
		private void ShowDone(SyncResult? result, Exception? error)
		{
			_stage = Stage.Done;

			var panel = new StackPanel { Spacing = 10, MinWidth = 520 };

			if (result is null)
			{
				panel.Children.Add(Notice(error is null ? SyncText.StoppedCanceled : SyncText.StoppedFailed, error is null ? InfoBarSeverity.Informational : InfoBarSeverity.Error));

				if (error is not null)
				{
					var description = RemoteFailureDescription.DescribeTransfer(error);
					panel.Children.Add(Line(description.Title, bold: true));
					panel.Children.Add(Line(description.Message));
				}

				if (_lastProgress is { } last)
					panel.Children.Add(Line(SyncText.Format(SyncText.RunProgress, last.ActionsDone, last.ActionsTotal)));
			}
			else
			{
				var counts = new StackPanel { Spacing = 2 };

				if (result.FilesUploaded > 0)
					counts.Children.Add(Line(SyncText.Format(SyncText.DoneSent, result.FilesUploaded)));

				if (result.FilesDownloaded > 0)
					counts.Children.Add(Line(SyncText.Format(SyncText.DoneFetched, result.FilesDownloaded)));

				if (result.FoldersCreated > 0)
					counts.Children.Add(Line(SyncText.Format(SyncText.DoneFoldersCreated, result.FoldersCreated)));

				if (result.FilesDeleted > 0)
					counts.Children.Add(Line(SyncText.Format(SyncText.DoneFilesDeleted, result.FilesDeleted)));

				if (result.FoldersDeleted > 0)
					counts.Children.Add(Line(SyncText.Format(SyncText.DoneFoldersDeleted, result.FoldersDeleted)));

				if (result.BytesTransferred > 0)
					counts.Children.Add(Line(SyncText.Format(SyncText.DoneBytes, result.BytesTransferred.ToSizeString())));

				if (counts.Children.Count > 0)
					panel.Children.Add(counts);

				panel.Children.Add(result.Succeeded
					? Notice(SyncText.DoneNothingFailed, InfoBarSeverity.Success)
					: Notice(SyncText.Format(SyncText.DoneFailures, result.FailuresTotal), InfoBarSeverity.Warning));

				if (!result.Succeeded)
				{
					panel.Children.Add(Header(SyncText.FailedHeader));

					var failed = result.Failures.Take(MaxFailuresShown)
						.Select(failure => (failure.Path.Length is 0 ? SyncText.FolderItself : failure.Path) + ":  " + RemoteFailureDescription.DescribeTransfer(failure.Error).Title)
						.ToList();

					if (result.FailuresTotal > failed.Count)
						failed.Add(SyncText.Format(SyncText.FailedMore, result.FailuresTotal - failed.Count));

					panel.Children.Add(new ListView { ItemsSource = failed, SelectionMode = ListViewSelectionMode.None, MaxHeight = 220 });
				}
			}

			_dialog.Title = result is null ? SyncText.StoppedTitle : SyncText.DoneTitle;
			_dialog.Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 560 };
			_dialog.PrimaryButtonText = SyncText.CompareAgain;
			_dialog.SecondaryButtonText = string.Empty;
			_dialog.CloseButtonText = SyncText.Close;
			_dialog.IsPrimaryButtonEnabled = true;
			_dialog.DefaultButton = ContentDialogButton.Close;
		}

		// ---- The work ----

		private async void OnPrimaryClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
		{
			// The dialog stays open and changes what it shows. This is set before anything is awaited, so that the dialog does not close while the work begins.
			args.Cancel = true;

			try
			{
				switch (_stage)
				{
					case Stage.Options:
					case Stage.Done:
						await ScanAsync();
						break;
					case Stage.Review:
						await ExecuteAsync();
						break;
				}
			}
			catch (Exception ex)
			{
				App.Logger.LogError(ex, "The synchronization dialog failed unexpectedly.");
				ShowOptions(SyncText.NotStarted);
			}
		}

		private void OnSecondaryClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
		{
			// "Back" from the review.
			args.Cancel = true;

			if (_stage is Stage.Review)
				ShowOptions(error: null);
		}

		private void OnClosing(ContentDialog sender, ContentDialogClosingEventArgs args)
		{
			// While the folders are compared or the changes are made, closing the dialog (the button or the Escape key) stops the work, and the dialog goes on to say how it ended.
			if (_stage is Stage.Scanning or Stage.Running)
			{
				args.Cancel = true;
				_work?.Cancel();
			}
		}

		private async Task ScanAsync()
		{
			if (!TryReadOptions(out var options))
				return;

			ShowScanning();

			var work = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
			_work = work;
			var progress = new Progress<SyncScanProgress>(report => _scanText.Text = SyncText.Format(SyncText.ScanProgress, report.FoldersScanned, report.EntriesSeen, report.ActionsPlanned));
			var session = _session;
			var local = _localFolder;
			var remote = _remoteFolder;

			var task = Task.Run(() => session.PlanSyncAsync(local, remote, options, progress, work.Token), work.Token);
			_workTask = task;

			try
			{
				var plan = await task;
				_plan = plan;
				ShowReview(plan);
			}
			catch (OperationCanceledException)
			{
				// The person stopped the comparison, or declined a question of the connection: back to the options, where nothing was lost.
				if (!_closed.IsCancellationRequested)
					ShowOptions(error: null);
			}
			catch (ArgumentException ex)
			{
				App.Logger.LogInformation(ex, "The options of a synchronization were refused.");
				ShowOptions(SyncText.BadMask);
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "The folders could not be compared.");
				ShowOptions(DescribeFailure(ex));
			}
			finally
			{
				_work = null;
				work.Dispose();
			}
		}

		private async Task ExecuteAsync()
		{
			if (_plan is not { } plan)
				return;

			ShowRunning(plan);

			var work = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
			_work = work;
			var progress = new Progress<SyncProgress>(OnRunProgress);
			var session = _session;

			var task = Task.Run(() => session.ExecuteSyncAsync(plan, progress, stopOnError: false, work.Token), work.Token);
			_workTask = task;

			try
			{
				ShowDone(await task, error: null);
			}
			catch (OperationCanceledException)
			{
				if (!_closed.IsCancellationRequested)
					ShowDone(result: null, error: null);
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "A synchronization was stopped by a failure.");
				ShowDone(result: null, ex);
			}
			finally
			{
				_work = null;
				work.Dispose();
			}
		}

		private void OnRunProgress(SyncProgress report)
		{
			_lastProgress = report;
			_runBar.Value = Math.Min(report.ActionsDone, _runBar.Maximum);
			_runText.Text = SyncText.Format(SyncText.RunProgress, report.ActionsDone, report.ActionsTotal)
				+ (report.BytesTotal > 0 ? " - " + SyncText.Format(SyncText.RunBytes, report.BytesDone.ToSizeString(), report.BytesTotal.ToSizeString()) : string.Empty)
				+ (report.ActionsFailed > 0 ? " - " + SyncText.Format(SyncText.RunFailed, report.ActionsFailed) : string.Empty);
			_runPath.Text = report.Current is { Length: > 0 } current ? current : string.Empty;
		}

		/// <summary>Reads the options from the controls. False, with the reason shown, when they cannot be used.</summary>
		private bool TryReadOptions(out SyncOptions options)
		{
			var direction = _direction.SelectedIndex switch
			{
				1 => SyncDirection.RemoteToLocal,
				2 => SyncDirection.Both,
				_ => SyncDirection.LocalToRemote,
			};

			var compare = _compare.SelectedIndex switch
			{
				1 => SyncCompare.Size,
				2 => SyncCompare.Time,
				_ => SyncCompare.Size | SyncCompare.Time,
			};

			var deleteOrphans = direction is not SyncDirection.Both && _delete.IsChecked == true;

			options = new SyncOptions
			{
				Direction = direction,
				DeleteOrphans = deleteOrphans,
				OverwriteNewer = direction is not SyncDirection.Both && _overwriteNewer.IsChecked == true,
				Compare = compare,
				Exclude = _exclude.Text.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
			};

			// A mirror that deletes from this computer is made for a folder: pointed at the top of a drive, it would plan to delete everything the server does not hold.
			if (deleteOrphans && direction is SyncDirection.RemoteToLocal && IsTopOfDrive(_localFolder))
			{
				ShowOptions(SyncText.DriveRoot);

				return false;
			}

			return true;
		}

		private static bool IsTopOfDrive(string path)
		{
			var full = SystemIO.Path.GetFullPath(path);

			return SystemIO.Path.GetPathRoot(full) is { Length: > 0 } root && root.Length == full.Length;
		}

		private static string DescribeFailure(Exception ex)
		{
			var description = RemoteFailureDescription.DescribeTransfer(ex);

			return description.Title + ". " + description.Message;
		}

		private void UpdateOptionStates()
		{
			var both = _direction.SelectedIndex is 2;

			_delete.Content = _direction.SelectedIndex is 1 ? SyncText.DeleteOrphansToComputer : SyncText.DeleteOrphansToServer;
			_delete.IsEnabled = !both;
			_overwriteNewer.IsEnabled = !both;

			if (both)
			{
				_delete.IsChecked = false;
				_overwriteNewer.IsChecked = false;
			}
		}

		// ---- Small controls ----

		private static StackPanel Row(string label, string value)
		{
			var row = new StackPanel { Spacing = 0 };
			row.Children.Add(new TextBlock { Text = label, Opacity = 0.8 });
			row.Children.Add(new TextBlock { Text = value, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.WrapWholeWords });

			return row;
		}

		private static TextBlock Line(string text, bool bold = false)
			=> new() { Text = text, TextWrapping = TextWrapping.Wrap, FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal };

		private static TextBlock Header(string text)
			=> new() { Text = text, TextWrapping = TextWrapping.Wrap, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 0) };

		private static InfoBar Notice(string message, InfoBarSeverity severity)
			=> new() { Message = message, Severity = severity, IsOpen = true, IsClosable = false };
	}
}
