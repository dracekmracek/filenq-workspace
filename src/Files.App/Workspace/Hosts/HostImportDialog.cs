// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Import;
using FilenQ.Remote;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace Files.App.Workspace.Hosts
{
	/// <summary>
	/// The dialog in which hosts are imported from an OpenSSH configuration, PuTTY or WinSCP: the source, the hosts to take, a review of exactly what would be added, and then the
	/// keys that a known_hosts file has for the SSH hosts that were added, each with its fingerprint, which are trusted only after the person has seen them.
	/// </summary>
	/// <remarks>
	/// The dialog only shows the steps and hands on what was chosen; what is read, planned and written is <see cref="HostImports"/>, which has tests. Nothing is written before the
	/// review is confirmed, and no key is trusted before its own review is. Every step goes on in this dialog, so the buttons of a step never close it; the close button does.
	/// </remarks>
	internal sealed class HostImportDialog
	{
		/// <summary>The most lines that a list shows; the rest is counted, so that a very long list does not make a very long dialog.</summary>
		private const int MaxLines = 200;

		private static readonly (HostImportKind Kind, string Label)[] Sources =
		[
			(HostImportKind.OpenSshConfig, HostsText.ImportSourceOpenSsh),
			(HostImportKind.PuttyRegistry, HostsText.ImportSourcePuttyRegistry),
			(HostImportKind.PuttyRegFile, HostsText.ImportSourcePuttyFile),
			(HostImportKind.WinScpIni, HostsText.ImportSourceWinScpIni),
			(HostImportKind.WinScpRegistry, HostsText.ImportSourceWinScpRegistry),
			(HostImportKind.WinScpRegFile, HostsText.ImportSourceWinScpFile),
		];

		private readonly HostsViewModel _viewModel;
		private readonly ContentDialog _dialog;
		private readonly InfoBar _messageBar = new() { IsClosable = false, IsOpen = false };
		private readonly ProgressBar _progress = new() { IsIndeterminate = true, Visibility = Visibility.Collapsed };
		private readonly ContentControl _page = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };

		private Step _step;
		private bool _busy;

		// What a step hands on to the next.
		private HostImportKind _kind;
		private string? _path;
		private ImportScan _scan = ImportScan.Empty;
		private HashSet<ImportCandidate>? _remembered;
		private ImportPlan _plan = ImportPlan.Empty;
		private ImmutableArray<HostProfile> _added = ImmutableArray<HostProfile>.Empty;
		private string _summary = string.Empty;
		private KnownHostsImportPlan? _keyPlan;

		// The controls of the steps that take an entry, for as long as their step is shown.
		private ComboBox? _sourceBox;
		private TextBox? _fileBox;
		private ListView? _hostList;
		private CheckBox? _plainFtpBox;
		private TextBox? _keysFileBox;

		private enum Step
		{
			Source,
			Choose,
			Review,
			KeysSource,
			KeysReview,
			Finished,
		}

		private HostImportDialog(HostsViewModel viewModel)
		{
			_viewModel = viewModel;

			var layout = new StackPanel { Spacing = 12, MinWidth = 520 };
			layout.Children.Add(_messageBar);
			layout.Children.Add(_progress);
			layout.Children.Add(_page);

			_dialog = new ContentDialog
			{
				Title = HostsText.ImportTitle,
				Content = layout,
			};

			// The lists of this dialog are wider than a dialog is by default.
			_dialog.Resources["ContentDialogMaxWidth"] = 760.0;
			_dialog.PrimaryButtonClick += Primary_Click;
			_dialog.SecondaryButtonClick += Secondary_Click;
		}

		/// <summary>Shows the dialog and returns when it was closed. The Hosts list shows what was added by itself: the host list tells the tab when it changes.</summary>
		public static async Task ShowAsync(HostsViewModel viewModel)
		{
			var import = new HostImportDialog(viewModel);
			import.ShowSource();

			await import._dialog.TryShowAsync();
		}

		private async void Primary_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args)
		{
			args.Cancel = true;

			await RunAsync(OnPrimaryAsync);
		}

		private async void Secondary_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args)
		{
			args.Cancel = true;

			await RunAsync(OnSecondaryAsync);
		}

		private async Task RunAsync(Func<Task> action)
		{
			if (_busy)
				return;

			_busy = true;
			_progress.Visibility = Visibility.Visible;
			_dialog.IsPrimaryButtonEnabled = false;
			_dialog.IsSecondaryButtonEnabled = false;

			try
			{
				await action();
			}
			catch (Exception ex)
			{
				// What was chosen is not lost to a failure of the dialog; the exception is logged without it.
				App.Logger.LogError(ex, "A step of the import of hosts failed unexpectedly.");
				ShowMessage(InfoBarSeverity.Error, HostsText.ImportFailed);
			}
			finally
			{
				_busy = false;
				_progress.Visibility = Visibility.Collapsed;
				ApplyButtons();
			}
		}

		private async Task OnPrimaryAsync()
		{
			switch (_step)
			{
				case Step.Source:
					await ReadSourceAsync();
					break;
				case Step.Choose:
					await ReviewAsync();
					break;
				case Step.Review:
					await ApplyAsync();
					break;
				case Step.KeysSource:
					await FindKeysAsync();
					break;
				case Step.KeysReview:
					await TrustKeysAsync();
					break;
			}
		}

		private Task OnSecondaryAsync()
		{
			switch (_step)
			{
				case Step.Choose:
					ShowSource();
					break;
				case Step.Review:
					ShowChoose();
					break;
				case Step.KeysReview:
					ShowKeysSource();
					break;
			}

			return Task.CompletedTask;
		}

		/// <summary>The buttons that the current step has, and which of them can be used now.</summary>
		private void ApplyButtons()
		{
			string? primary = null;
			string? secondary = null;
			var close = HostsText.Cancel;
			var primaryEnabled = true;

			switch (_step)
			{
				case Step.Source:
					primary = HostsText.ImportRead;
					break;
				case Step.Choose:
					primary = HostsText.ImportReview;
					secondary = HostsText.ImportBack;
					primaryEnabled = _hostList is not null && _hostList.SelectedItems.Count > 0;
					break;
				case Step.Review:
					primary = string.Format(CultureInfo.CurrentCulture, HostsText.ImportApply, _plan.Profiles.Length);
					secondary = HostsText.ImportBack;
					primaryEnabled = _plan.Profiles.Length > 0 && _plan.Problems.IsDefaultOrEmpty && (_plan.RequiredConsent & ~GivenConsent) == ImportConsent.None;
					break;
				case Step.KeysSource:
					primary = HostsText.ImportKeysFind;
					close = HostsText.ImportDoneButton;
					break;
				case Step.KeysReview:
					primary = string.Format(CultureInfo.CurrentCulture, HostsText.ImportKeysTrust, _keyPlan?.KeysToAdd ?? 0);
					secondary = HostsText.ImportBack;
					close = HostsText.ImportDoneButton;
					primaryEnabled = _keyPlan is not null && _keyPlan.KeysToAdd > 0;
					break;
				case Step.Finished:
					close = HostsText.ImportDoneButton;
					break;
			}

			_dialog.PrimaryButtonText = primary ?? string.Empty;
			_dialog.SecondaryButtonText = secondary ?? string.Empty;
			_dialog.CloseButtonText = close;
			_dialog.IsPrimaryButtonEnabled = primary is not null && primaryEnabled;
			_dialog.IsSecondaryButtonEnabled = secondary is not null;
			_dialog.DefaultButton = primary is null ? ContentDialogButton.Close : ContentDialogButton.Primary;
		}

		private void ShowMessage(InfoBarSeverity severity, string text)
		{
			_messageBar.Severity = severity;
			_messageBar.Message = text;
			_messageBar.IsOpen = true;
		}

		private void ClearMessage()
			=> _messageBar.IsOpen = false;

		private void ShowSource()
		{
			_step = Step.Source;
			ClearMessage();

			var sourceBox = new ComboBox
			{
				Header = HostsText.ImportSourceHeader,
				HorizontalAlignment = HorizontalAlignment.Stretch,
			};

			foreach (var (_, label) in Sources)
				sourceBox.Items.Add(label);

			var selected = Array.FindIndex(Sources, source => source.Kind == _kind);
			sourceBox.SelectedIndex = selected < 0 ? 0 : selected;

			var fileBox = new TextBox
			{
				Header = HostsText.ImportFileHeader,
				Text = _path ?? string.Empty,
				IsSpellCheckEnabled = false,
				MaxLength = ProfileLimits.MaxPathLength,
			};

			var browseButton = new Button
			{
				Content = HostsText.Browse,
				VerticalAlignment = VerticalAlignment.Bottom,
			};
			browseButton.Click += (_, _) => Browse(fileBox);

			var fileRow = new Grid { ColumnSpacing = 8 };
			fileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			fileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			fileRow.Children.Add(fileBox);
			fileRow.Children.Add(browseButton);
			Grid.SetColumn(browseButton, 1);

			// A registry has no file to name, and an OpenSSH configuration has a file that is read when none is named.
			void ShowFileForSource()
			{
				var kind = Sources[Math.Max(sourceBox.SelectedIndex, 0)].Kind;

				fileRow.Visibility = HostImports.NeedsFile(kind) || kind == HostImportKind.OpenSshConfig ? Visibility.Visible : Visibility.Collapsed;
				fileBox.PlaceholderText = kind == HostImportKind.OpenSshConfig
					? string.Format(CultureInfo.CurrentCulture, HostsText.ImportFileDefault, _viewModel.DefaultOpenSshConfigPath)
					: HostsText.ImportFilePlaceholder;
			}

			sourceBox.SelectionChanged += (_, _) => ShowFileForSource();
			ShowFileForSource();

			var panel = new StackPanel { Spacing = 12 };
			panel.Children.Add(sourceBox);
			panel.Children.Add(fileRow);
			panel.Children.Add(new TextBlock
			{
				Text = HostsText.ImportSourceNote,
				TextWrapping = TextWrapping.Wrap,
				Opacity = 0.8,
			});

			_sourceBox = sourceBox;
			_fileBox = fileBox;
			_hostList = null;
			_keysFileBox = null;
			_page.Content = panel;
			ApplyButtons();
		}

		private async Task ReadSourceAsync()
		{
			ClearMessage();

			if (_sourceBox is null || _fileBox is null)
				return;

			var kind = Sources[Math.Max(_sourceBox.SelectedIndex, 0)].Kind;
			var path = HostImports.NeedsFile(kind) || kind == HostImportKind.OpenSshConfig ? _fileBox.Text.Trim() : string.Empty;

			if (path.Length == 0 && HostImports.NeedsFile(kind))
			{
				ShowMessage(InfoBarSeverity.Error, HostsText.ImportFileNeeded);
				return;
			}

			var outcome = await _viewModel.ReadImportSourceAsync(kind, path.Length == 0 ? null : path);

			if (outcome.Problem is { } problem)
			{
				ShowMessage(InfoBarSeverity.Error, problem);
				return;
			}

			if (outcome.Scan is not { } scan)
			{
				// The tab was closed while the source was read.
				_dialog.Hide();
				return;
			}

			_kind = kind;
			_path = path.Length == 0 ? null : path;
			_scan = scan;
			_remembered = null;
			ShowChoose();
		}

		private void ShowChoose()
		{
			_step = Step.Choose;
			ClearMessage();

			var panel = new StackPanel { Spacing = 8 };

			if (_scan.Candidates.IsDefaultOrEmpty)
			{
				panel.Children.Add(new TextBlock { Text = HostsText.ImportNoneFound, TextWrapping = TextWrapping.Wrap });
				AddRemarks(panel, _scan.Notes);

				_hostList = null;
				_page.Content = panel;
				ApplyButtons();

				return;
			}

			panel.Children.Add(new TextBlock
			{
				Text = string.Format(CultureInfo.CurrentCulture, HostsText.ImportFound, _scan.Candidates.Length),
				TextWrapping = TextWrapping.Wrap,
			});

			var list = new ListView
			{
				SelectionMode = ListViewSelectionMode.Multiple,
				MaxHeight = 280,
			};
			AutomationProperties.SetName(list, HostsText.ImportTitle);

			foreach (var candidate in _scan.Candidates)
				list.Items.Add(Describe(candidate));

			SelectChosen(list);

			var chosenText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Opacity = 0.8 };

			void ShowChosen()
				=> chosenText.Text = string.Format(CultureInfo.CurrentCulture, HostsText.ImportChosen, list.SelectedItems.Count, _scan.Candidates.Length);

			ShowChosen();
			list.SelectionChanged += (_, _) =>
			{
				ShowChosen();
				ApplyButtons();
			};

			var selectAll = new Button { Content = HostsText.ImportSelectAll };
			selectAll.Click += (_, _) => list.SelectAll();

			var selectNone = new Button { Content = HostsText.ImportSelectNone };
			selectNone.Click += (_, _) => list.SelectedItems.Clear();

			var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
			tools.Children.Add(selectAll);
			tools.Children.Add(selectNone);
			tools.Children.Add(chosenText);

			panel.Children.Add(tools);
			panel.Children.Add(list);
			AddRemarks(panel, _scan.Notes);

			_hostList = list;
			_page.Content = panel;
			ApplyButtons();
		}

		/// <summary>Selects the hosts that were chosen before the person went back to this list, or every host the first time.</summary>
		private void SelectChosen(ListView list)
		{
			if (_remembered is not { } remembered)
			{
				list.SelectAll();
				return;
			}

			var candidates = _scan.Candidates;

			for (var index = 0; index < candidates.Length; index++)
			{
				if (!remembered.Contains(candidates[index]))
					continue;

				var last = index;

				while (last + 1 < candidates.Length && remembered.Contains(candidates[last + 1]))
					last++;

				list.SelectRange(new ItemIndexRange(index, (uint)(last - index + 1)));
				index = last;
			}
		}

		private async Task ReviewAsync()
		{
			ClearMessage();

			var chosen = ChosenCandidates();

			if (chosen.Count == 0)
				return;

			_remembered = [.. chosen];

			var outcome = await _viewModel.PlanImportAsync(_kind, _path, _scan, chosen);

			if (outcome.Problem is { } problem)
			{
				ShowMessage(InfoBarSeverity.Error, problem);
				return;
			}

			if (outcome.Plan is not { } plan)
			{
				_dialog.Hide();
				return;
			}

			_plan = plan;
			ShowReview();
		}

		private List<ImportCandidate> ChosenCandidates()
		{
			var chosen = new List<ImportCandidate>();

			if (_hostList is null)
				return chosen;

			foreach (var range in _hostList.SelectedRanges)
			{
				for (var index = range.FirstIndex; index <= range.LastIndex && index < _scan.Candidates.Length; index++)
					chosen.Add(_scan.Candidates[index]);
			}

			return chosen;
		}

		private void ShowReview()
		{
			_step = Step.Review;
			ClearMessage();

			var review = new ListText();

			if (!_plan.Problems.IsDefaultOrEmpty)
			{
				review.Add(HostsText.ImportProblems);

				foreach (var problem in _plan.Problems)
					review.Add("  " + problem.Message);

				review.Add(string.Empty);
			}

			if (_plan.Profiles.IsDefaultOrEmpty)
			{
				if (_plan.Problems.IsDefaultOrEmpty)
					review.Add(HostsText.ImportNothingToAdd);
			}
			else
			{
				review.Add(string.Format(CultureInfo.CurrentCulture, HostsText.ImportWillAdd, _plan.Profiles.Length));

				foreach (var planned in _plan.Profiles)
				{
					review.Add("  " + Describe(planned.Candidate) + (planned.PulledIn ? $" - {HostsText.ImportPulledIn}" : string.Empty));

					foreach (var note in planned.Candidate.Notes)
						review.Add("      " + Describe(note));
				}
			}

			if (!_plan.Skipped.IsDefaultOrEmpty)
			{
				review.Add(string.Empty);
				review.Add(string.Format(CultureInfo.CurrentCulture, HostsText.ImportWillSkip, _plan.Skipped.Length));

				foreach (var skipped in _plan.Skipped)
					review.Add($"  {skipped.Candidate.Name}: {skipped.Reason}");
			}

			var page = new StackPanel { Spacing = 12 };

			_plainFtpBox = null;

			// A plan that adds logins without encryption is applied only after the person has read the warning and ticked the box; the list of hosts alone could hide them among its lines.
			if ((_plan.RequiredConsent & ImportConsent.PlainFtp) != ImportConsent.None)
			{
				page.Children.Add(new InfoBar { Severity = InfoBarSeverity.Warning, IsClosable = false, IsOpen = true, Message = HostsText.ImportPlainFtpWarning });
				page.Children.Add(CreateScrolledText(ListPlainFtp(), 100));

				_plainFtpBox = new CheckBox { Content = HostsText.FtpNoEncryptionConfirm };
				_plainFtpBox.Checked += (_, _) => OnConsentChanged();
				_plainFtpBox.Unchecked += (_, _) => OnConsentChanged();
				page.Children.Add(_plainFtpBox);
			}

			page.Children.Add(CreateScrolledText(review.ToString()));

			_page.Content = page;
			_hostList = null;
			ApplyButtons();
		}

		/// <summary>What the person has agreed to in the review: nothing that the review asks for is agreed to before its box is ticked.</summary>
		private ImportConsent GivenConsent
			=> _plainFtpBox?.IsChecked == true ? ImportConsent.PlainFtp : ImportConsent.None;

		private void OnConsentChanged()
		{
			// While a step runs, the buttons stay off; the step turns them on again when it ends.
			if (!_busy)
				ApplyButtons();
		}

		/// <summary>The first few hosts that would be added without encryption, and how many more there are.</summary>
		private string ListPlainFtp()
		{
			const int Shown = 5;

			var plain = _plan.PlainFtpProfiles;
			var list = new ListText();

			foreach (var planned in plain.Take(Shown))
				list.Add(Describe(planned.Candidate));

			if (plain.Length > Shown)
				list.Add(string.Format(CultureInfo.CurrentCulture, HostsText.ImportPlainFtpMore, plain.Length - Shown));

			return list.ToString();
		}

		private async Task ApplyAsync()
		{
			ClearMessage();

			var consent = GivenConsent;

			// The button cannot be used without the agreement; a plan is still never handed on without it.
			if ((_plan.RequiredConsent & ~consent) != ImportConsent.None)
			{
				ShowMessage(InfoBarSeverity.Error, HostsText.ImportConsentMissing);
				return;
			}

			var outcome = await _viewModel.ApplyImportAsync(_plan, consent);
			_added = outcome.Added;

			if (outcome.Problem is { } problem)
			{
				_summary = string.Format(CultureInfo.CurrentCulture, HostsText.ImportStopped, outcome.Added.Length, _plan.Profiles.Length, problem);
				ShowFinished(_summary);
				return;
			}

			_summary = string.Format(CultureInfo.CurrentCulture, HostsText.ImportAdded, outcome.Added.Length);

			// The host keys of the hosts that were added can be taken over only for hosts that have an SSH login.
			if (_added.Any(profile => !SshLogins.Of(profile).IsEmpty))
			{
				ShowKeysSource();
				ShowMessage(InfoBarSeverity.Success, _summary);
			}
			else
				ShowFinished(_summary);
		}

		private void ShowKeysSource()
		{
			_step = Step.KeysSource;
			ClearMessage();

			var fileBox = new TextBox
			{
				Header = HostsText.ImportKeysFileHeader,
				Text = _keysFileBox?.Text ?? string.Empty,
				PlaceholderText = string.Format(CultureInfo.CurrentCulture, HostsText.ImportFileDefault, _viewModel.DefaultKnownHostsPath),
				IsSpellCheckEnabled = false,
				MaxLength = ProfileLimits.MaxPathLength,
			};

			var browseButton = new Button
			{
				Content = HostsText.Browse,
				VerticalAlignment = VerticalAlignment.Bottom,
			};
			browseButton.Click += (_, _) => Browse(fileBox);

			var fileRow = new Grid { ColumnSpacing = 8 };
			fileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			fileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			fileRow.Children.Add(fileBox);
			fileRow.Children.Add(browseButton);
			Grid.SetColumn(browseButton, 1);

			var panel = new StackPanel { Spacing = 12 };
			panel.Children.Add(new TextBlock
			{
				Text = HostsText.ImportKeysIntro,
				TextWrapping = TextWrapping.Wrap,
			});
			panel.Children.Add(fileRow);

			_keysFileBox = fileBox;
			_page.Content = panel;
			ApplyButtons();
		}

		private async Task FindKeysAsync()
		{
			ClearMessage();

			if (_keysFileBox is null)
				return;

			var typed = _keysFileBox.Text.Trim();
			var path = typed.Length == 0 ? _viewModel.DefaultKnownHostsPath : typed;

			var outcome = await _viewModel.PlanImportedHostKeysAsync(_added, path);

			if (outcome.Problem is { } problem)
			{
				ShowMessage(InfoBarSeverity.Error, problem);
				return;
			}

			if (outcome.Preview is not { } preview)
			{
				_dialog.Hide();
				return;
			}

			if (preview.Plan is not { } plan)
			{
				ShowMessage(InfoBarSeverity.Warning, HostsText.ImportKeysUnreadable);
				return;
			}

			if (plan.Items.IsDefaultOrEmpty)
			{
				ShowMessage(InfoBarSeverity.Informational, HostsText.ImportKeysNone);
				return;
			}

			_keyPlan = plan;
			ShowKeysReview(plan, preview.UnreadableLines);
		}

		private void ShowKeysReview(KnownHostsImportPlan plan, int unreadableLines)
		{
			_step = Step.KeysReview;
			ClearMessage();

			var review = new ListText();

			foreach (var item in plan.Items)
			{
				review.Add(item.Host.ToString());

				if (!item.ToAdd.IsEmpty)
				{
					review.Add("  " + HostsText.ImportKeysToTrust);

					foreach (var key in item.ToAdd)
						review.Add("    " + Describe(key));
				}

				if (!item.AlreadyTrusted.IsEmpty)
				{
					review.Add("  " + HostsText.ImportKeysAlready);

					foreach (var key in item.AlreadyTrusted)
						review.Add("    " + Describe(key));
				}

				foreach (var conflict in item.Conflicts)
				{
					review.Add("  " + string.Format(CultureInfo.CurrentCulture, HostsText.ImportKeysConflict, conflict.KeyType));

					foreach (var key in conflict.InFile)
						review.Add("    " + Describe(key));

					if (conflict.Trusted is { } trusted)
						review.Add("    " + Describe(trusted));
				}

				if (!item.Revoked.IsEmpty)
				{
					review.Add("  " + HostsText.ImportKeysRevoked);

					foreach (var key in item.Revoked)
						review.Add("    " + Describe(key));
				}

				if (item.HasCertificateAuthority)
					review.Add("  " + HostsText.ImportKeysAuthority);

				review.Add(string.Empty);
			}

			if (!plan.NotInFile.IsDefaultOrEmpty)
				review.Add(string.Format(CultureInfo.CurrentCulture, HostsText.ImportKeysNotInFile, plan.NotInFile.Length));

			if (unreadableLines > 0)
				review.Add(string.Format(CultureInfo.CurrentCulture, HostsText.ImportKeysUnreadableLines, unreadableLines));

			_page.Content = CreateScrolledText(review.ToString());
			ApplyButtons();
		}

		private async Task TrustKeysAsync()
		{
			ClearMessage();

			if (_keyPlan is not { } plan)
				return;

			var outcome = await _viewModel.TrustImportedHostKeysAsync(plan);

			if (outcome.Problem is { } problem)
			{
				ShowMessage(InfoBarSeverity.Error, problem);
				return;
			}

			if (outcome.Result is not { } result)
			{
				_dialog.Hide();
				return;
			}

			var text = _summary + Environment.NewLine + string.Format(CultureInfo.CurrentCulture, HostsText.ImportKeysDone, result.Added);

			if (!result.Conflicts.IsDefaultOrEmpty)
				text += Environment.NewLine + string.Format(CultureInfo.CurrentCulture, HostsText.ImportKeysDoneConflicts, result.Conflicts.Length);

			ShowFinished(text);
		}

		private void ShowFinished(string text)
		{
			_step = Step.Finished;
			ClearMessage();

			_keyPlan = null;
			_page.Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
			ApplyButtons();
		}

		private static void AddRemarks(StackPanel panel, ImmutableArray<ImportNote> notes)
		{
			if (notes.IsDefaultOrEmpty)
				return;

			var remarks = new ListText();

			foreach (var note in notes)
				remarks.Add(Describe(note));

			panel.Children.Add(new TextBlock { Text = HostsText.ImportSourceRemarks, FontWeight = FontWeights.SemiBold });
			panel.Children.Add(CreateScrolledText(remarks.ToString(), 120));
		}

		private static ScrollViewer CreateScrolledText(string text, double maxHeight = 320)
			=> new()
			{
				MaxHeight = maxHeight,
				VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
				Content = new TextBlock
				{
					Text = text,
					TextWrapping = TextWrapping.Wrap,
					IsTextSelectionEnabled = true,
				},
			};

		private static string Describe(ImportNote note)
			=> (note.Kind == ImportNoteKind.Warning ? HostsText.ImportRemarkWarning : HostsText.ImportRemarkInformation) + ": " + note.Message;

		/// <summary>A host of another program as a line of a list: its name, where it logs in, and the kind of login that it becomes.</summary>
		private static string Describe(ImportCandidate candidate)
		{
			var host = candidate.Address.Contains(':', StringComparison.Ordinal) ? $"[{candidate.Address}]" : candidate.Address;
			var address = candidate.Port is { } port ? $"{host}:{port.ToString(CultureInfo.InvariantCulture)}" : host;
			var login = string.IsNullOrEmpty(candidate.UserName) ? address : $"{candidate.UserName}@{address}";

			return $"{candidate.Name}  -  {login}  -  {DescribeKind(candidate)}";
		}

		private static string DescribeKind(ImportCandidate candidate)
		{
			if (candidate.Protocol == ImportProtocol.Ssh)
				return HostsText.ImportKindSsh;

			return candidate.FtpSecurity switch
			{
				FtpSecurity.ExplicitTls => HostsText.KindFtpExplicit,
				FtpSecurity.ImplicitTls => HostsText.KindFtpImplicit,
				_ => HostsText.KindFtpPlain,
			};
		}

		/// <summary>A key as the person compares it with another place: its type and its SHA-256 fingerprint.</summary>
		private static string Describe(HostPublicKey key)
			=> $"{key.KeyType}  {key.FingerprintSha256}";

		private static void Browse(TextBox box)
		{
			var picked = Ioc.Default.GetRequiredService<ICommonDialogService>().Open_FileOpenDialog(
				MainWindow.Instance.WindowHandle,
				false,
				[HostsText.AllFiles, "*.*"],
				Environment.SpecialFolder.UserProfile,
				out var path);

			if (picked)
				box.Text = path;
		}

		/// <summary>The lines of a list: the first <see cref="MaxLines"/> are kept, and the rest is counted.</summary>
		private sealed class ListText
		{
			private readonly StringBuilder _text = new();
			private int _lines;
			private int _hidden;

			public void Add(string line)
			{
				if (_lines < MaxLines)
				{
					_ = _text.AppendLine(line);
					_lines++;
				}
				else
				{
					_hidden++;
				}
			}

			public override string ToString()
				=> _hidden == 0
					? _text.ToString()
					: _text.ToString() + string.Format(CultureInfo.CurrentCulture, HostsText.ImportMoreLines, _hidden);
		}
	}
}
