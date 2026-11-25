// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote;
using FilenQ.RemoteFiles;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Globalization;

namespace Files.App.Workspace.Remote
{
	/// <summary>
	/// The permission editor in the details pane: for the one item of a server that is selected, the boxes for read, write and execute of the owner, the group and the others, the
	/// special bits, an octal field, and for a folder a way to change what is inside it too. It reads the permissions from the server when the selection changes (after a short
	/// moment, so that scrolling through a list asks nothing) and only when the login is open already, so that selecting an item never asks for a password. What the boxes mean
	/// and what applying asks of the server is <see cref="PermissionEditor"/>; this class shows it.
	/// </summary>
	/// <remarks>
	/// Everything here runs on the UI thread. A change that is under way is not cancelled when the pane goes away: it finishes, because half of a recursive change that nobody
	/// sees would be worse than all of it. The pane then shows the outcome of the change for the item it was made for.
	/// </remarks>
	internal sealed partial class RemotePermissionsView : IDisposable
	{
		/// <summary>How long a selection must stay before the permissions are read: a list that is scrolled through selects an item every moment.</summary>
		private static readonly TimeSpan SelectionDelay = TimeSpan.FromMilliseconds(250);

		/// <summary>How many failed items are named in the outcome of a change; the rest is counted.</summary>
		private const int NamedFailures = 5;

		private enum ViewState
		{
			/// <summary>Nothing of a server is selected.</summary>
			Hidden,

			/// <summary>The permissions are being read.</summary>
			Reading,

			/// <summary>The login is not open, and the person has not asked to connect.</summary>
			NotConnected,

			/// <summary>The permissions could not be read.</summary>
			Failed,

			/// <summary>The permissions are shown and can be edited.</summary>
			Editing,

			/// <summary>A change is under way.</summary>
			Applying,
		}

		/// <summary>The style of the button that does what the pane is for; a button without it is an ordinary one, which is better than a pane that cannot be built.</summary>
		[WinRT.DynamicWindowsRuntimeCast(typeof(Style))]
		private static Style? GetAccentButtonStyle()
			=> Application.Current.Resources.TryGetValue("AccentButtonStyle", out var style) ? style as Style : null;

		private readonly InfoPaneViewModel viewModel;

		private readonly StackPanel root = new() { Spacing = 8 };
		private readonly TextBlock summary = new() { FontFamily = new FontFamily("Consolas"), IsTextSelectionEnabled = true };
		private readonly InfoBar status = new() { IsOpen = false, IsClosable = true };
		private readonly StackPanel busyRow = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
		private readonly TextBlock busyText = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
		private readonly Button cancelButton = new() { Content = PermissionText.Cancel };
		private readonly StackPanel connectPanel = new() { Spacing = 8 };
		private readonly Button connectButton = new() { Content = PermissionText.ConnectAndShow };
		private readonly Button retryButton = new() { Content = PermissionText.Retry };
		private readonly StackPanel editorPanel = new() { Spacing = 8 };
		private readonly Dictionary<(PermissionClass Who, PermissionAccess What), CheckBox> accessBoxes = [];
		private readonly Dictionary<PermissionSpecialBit, CheckBox> specialBoxes = [];
		private readonly TextBox octalBox = new() { MaxLength = 4, Width = 72, FontFamily = new FontFamily("Consolas"), HorizontalAlignment = HorizontalAlignment.Left };
		private readonly TextBlock octalError = new() { Text = PermissionText.OctalInvalid, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
		private readonly TextBlock identity = new() { FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
		private readonly TextBlock warnings = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
		private readonly CheckBox recursiveBox = new() { Content = PermissionText.Recursive };
		private readonly StackPanel recursionOptions = new() { Spacing = 8, Margin = new Thickness(24, 0, 0, 0) };
		private readonly ComboBox targetsBox = new() { Header = PermissionText.TargetsHeader, HorizontalAlignment = HorizontalAlignment.Stretch };
		private readonly ComboBox recursionBox = new() { Header = PermissionText.RecursionHeader, HorizontalAlignment = HorizontalAlignment.Stretch };
		private readonly CheckBox executeBox = new() { Content = PermissionText.ExecuteWhereUseful };
		private readonly Button applyButton = new() { Content = PermissionText.Apply, Style = GetAccentButtonStyle() };
		private readonly Button revertButton = new() { Content = PermissionText.Revert };

		private ViewState state = ViewState.Hidden;
		private PermissionEditor? editor;
		private RemoteUrl? location;
		private string itemName = string.Empty;

		/// <summary>Whether the text of the octal field is a mode. While it is not, the boxes keep what they showed and nothing can be applied.</summary>
		private bool octalIsValid = true;

		/// <summary>True while the controls are set from the editor, so that the events this causes are not taken for the person's.</summary>
		private bool updating;

		private bool disposed;
		private bool selectionChangedWhileApplying;
		private bool applyingRecursively;
		private CancellationTokenSource? reading;
		private CancellationTokenSource? applying;
		private PermissionChangeProgress lastProgress;

		public RemotePermissionsView(InfoPaneViewModel viewModel)
		{
			ArgumentNullException.ThrowIfNull(viewModel);

			this.viewModel = viewModel;

			Build();

			viewModel.PropertyChanged += ViewModel_PropertyChanged;
			OnSelectionChanged();
		}

		/// <summary>What to put into the pane. It shows nothing at all while no item of a server is selected.</summary>
		public FrameworkElement Root
			=> root;

		public void Dispose()
		{
			if (disposed)
				return;

			disposed = true;
			viewModel.PropertyChanged -= ViewModel_PropertyChanged;

			// What is being read is of no use to anybody now; what is being changed is not stopped (see the remarks of the class).
			CancelReading();
		}

		// ---------------------------------------------------------------------------------------------------- building

		private void Build()
		{
			root.Visibility = Visibility.Collapsed;

			var heading = new TextBlock { Text = PermissionText.Title, FontWeight = FontWeights.SemiBold };

			var busyRing = new ProgressRing { IsActive = true, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
			busyRow.Children.Add(busyRing);
			busyRow.Children.Add(busyText);
			busyRow.Children.Add(cancelButton);

			connectPanel.Children.Add(new TextBlock { Text = PermissionText.NotConnected, TextWrapping = TextWrapping.Wrap });
			connectPanel.Children.Add(connectButton);

			editorPanel.Children.Add(summary);
			editorPanel.Children.Add(BuildAccessGrid());
			editorPanel.Children.Add(BuildSpecialBits());
			editorPanel.Children.Add(BuildOctalRow());
			editorPanel.Children.Add(identity);
			editorPanel.Children.Add(warnings);
			editorPanel.Children.Add(BuildRecursion());
			editorPanel.Children.Add(BuildButtons());

			root.Children.Add(heading);
			root.Children.Add(status);
			root.Children.Add(busyRow);
			root.Children.Add(connectPanel);
			root.Children.Add(retryButton);
			root.Children.Add(editorPanel);

			connectButton.Click += (_, _) => StartReading(delay: false, keepStatus: false);
			retryButton.Click += (_, _) => StartReading(delay: false, keepStatus: false);
			cancelButton.Click += (_, _) => applying?.Cancel();
			applyButton.Click += (_, _) => _ = ApplyAsync();
			revertButton.Click += (_, _) => Revert();
		}

		private Grid BuildAccessGrid()
		{
			var grid = new Grid { ColumnSpacing = 8 };
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

			for (var column = 0; column < 3; column++)
				grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

			for (var row = 0; row < 4; row++)
				grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

			PermissionAccess[] accesses = [PermissionAccess.Read, PermissionAccess.Write, PermissionAccess.Execute];
			PermissionClass[] classes = [PermissionClass.Owner, PermissionClass.Group, PermissionClass.Others];
			string[] accessNames = [PermissionText.ReadHeader, PermissionText.WriteHeader, PermissionText.ExecuteHeader];
			string[] classNames = [PermissionText.OwnerLabel, PermissionText.GroupLabel, PermissionText.OthersLabel];

			for (var column = 0; column < accesses.Length; column++)
				Place(grid, new TextBlock { Text = accessNames[column], FontSize = 12, Opacity = 0.7, HorizontalAlignment = HorizontalAlignment.Center }, 0, column + 1);

			for (var row = 0; row < classes.Length; row++)
			{
				Place(grid, new TextBlock { Text = classNames[row], VerticalAlignment = VerticalAlignment.Center }, row + 1, 0);

				for (var column = 0; column < accesses.Length; column++)
				{
					var who = classes[row];
					var what = accesses[column];
					var box = new CheckBox { MinWidth = 0, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Center };

					AutomationProperties.SetName(box, PermissionText.AccessName(who, what));
					box.Click += (_, _) => Edit(e => e.SetAllowed(who, what, box.IsChecked == true));

					accessBoxes[(who, what)] = box;
					Place(grid, box, row + 1, column + 1);
				}
			}

			return grid;
		}

		private StackPanel BuildSpecialBits()
		{
			var panel = new StackPanel { Spacing = 0 };
			panel.Children.Add(new TextBlock { Text = PermissionText.SpecialHeader, FontSize = 12, Opacity = 0.7 });

			(PermissionSpecialBit Bit, string Label)[] bits =
			[
				(PermissionSpecialBit.SetUserId, PermissionText.SetUserIdLabel),
				(PermissionSpecialBit.SetGroupId, PermissionText.SetGroupIdLabel),
				(PermissionSpecialBit.Sticky, PermissionText.StickyLabel),
			];

			foreach (var (bit, label) in bits)
			{
				var box = new CheckBox { Content = label };
				box.Click += (_, _) => Edit(e => e.SetSpecial(bit, box.IsChecked == true));

				specialBoxes[bit] = box;
				panel.Children.Add(box);
			}

			return panel;
		}

		private StackPanel BuildOctalRow()
		{
			octalBox.Header = PermissionText.OctalHeader;

			octalBox.TextChanged += (_, _) =>
			{
				if (updating || editor is not { } current)
					return;

				octalIsValid = current.TrySetOctal(octalBox.Text);

				// The boxes follow what is typed, but the field itself is left alone while it is typed in.
				Sync(rewriteOctal: false);
			};

			octalBox.LostFocus += (_, _) =>
			{
				octalIsValid = true;
				Sync(rewriteOctal: true);
			};

			var panel = new StackPanel { Spacing = 4 };
			panel.Children.Add(octalBox);
			panel.Children.Add(octalError);

			return panel;
		}

		private StackPanel BuildRecursion()
		{
			targetsBox.Items.Add(PermissionText.TargetsAll);
			targetsBox.Items.Add(PermissionText.TargetsFiles);
			targetsBox.Items.Add(PermissionText.TargetsFolders);

			recursionBox.Items.Add(PermissionText.RecursionChangedOnly);
			recursionBox.Items.Add(PermissionText.RecursionExactly);

			recursiveBox.Click += (_, _) => Edit(e => e.Recursive = recursiveBox.IsChecked == true);

			targetsBox.SelectionChanged += (_, _) =>
			{
				if (!updating)
					Edit(e => e.Targets = TargetsAt(targetsBox.SelectedIndex));
			};

			recursionBox.SelectionChanged += (_, _) =>
			{
				if (!updating)
					Edit(e => e.Recursion = recursionBox.SelectedIndex == 1 ? PermissionRecursion.ExactlyThese : PermissionRecursion.ChangedOnly);
			};

			executeBox.Click += (_, _) => Edit(e => e.ExecuteOnlyWhereUseful = executeBox.IsChecked == true);

			recursionOptions.Children.Add(targetsBox);
			recursionOptions.Children.Add(recursionBox);
			recursionOptions.Children.Add(executeBox);
			recursionOptions.Children.Add(new TextBlock { Text = PermissionText.RecursiveNote, FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });

			var panel = new StackPanel { Spacing = 4 };
			panel.Children.Add(recursiveBox);
			panel.Children.Add(recursionOptions);

			return panel;
		}

		private StackPanel BuildButtons()
		{
			var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
			panel.Children.Add(applyButton);
			panel.Children.Add(revertButton);

			return panel;
		}

		private static void Place(Grid grid, FrameworkElement element, int row, int column)
		{
			Grid.SetRow(element, row);
			Grid.SetColumn(element, column);
			grid.Children.Add(element);
		}

		private static PermissionTargets TargetsAt(int index)
			=> index switch
			{
				1 => PermissionTargets.Files,
				2 => PermissionTargets.Folders,
				_ => PermissionTargets.All,
			};

		private static int IndexOf(PermissionTargets targets)
			=> targets switch
			{
				PermissionTargets.Files => 1,
				PermissionTargets.Folders => 2,
				_ => 0,
			};

		// ---------------------------------------------------------------------------------------------------- selection

		private void ViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
		{
			if (e.PropertyName == nameof(InfoPaneViewModel.SelectedItem))
				OnSelectionChanged();
		}

		private void OnSelectionChanged()
		{
			if (disposed)
				return;

			// What is being changed goes on with its own item; the pane follows the selection when it is done.
			if (applying is not null)
			{
				selectionChangedWhileApplying = true;
				return;
			}

			CancelReading();
			ClearItem();

			var path = viewModel.SelectedItem?.ItemPath;

			// The root of a server has no permissions to show or change. Every other item of a server does, whatever the protocol: the walk of a change of a folder and the way to read the bits
			// are those of the interface that every protocol shares; a server that takes no change says so when it is asked (an FTP server without SITE CHMOD).
			if (!RemoteExplorerPaths.TryParse(path, out var url) || url.Path is null or RemotePaths.Root)
			{
				SetState(ViewState.Hidden);
				return;
			}

			location = url;
			itemName = RemotePaths.GetName(url.Path);
			StartReading(delay: true, keepStatus: false);
		}

		private void ClearItem()
		{
			editor = null;
			location = null;
			itemName = string.Empty;
			octalIsValid = true;
			status.IsOpen = false;
		}

		private void CancelReading()
		{
			var source = reading;
			reading = null;

			if (source is null)
				return;

			source.Cancel();
			source.Dispose();
		}

		// ---------------------------------------------------------------------------------------------------- reading

		private void StartReading(bool delay, bool keepStatus)
		{
			if (location is not { } url)
				return;

			CancelReading();

			if (!keepStatus)
				status.IsOpen = false;

			var source = new CancellationTokenSource();
			reading = source;

			busyText.Text = PermissionText.Reading;
			SetState(ViewState.Reading);

			_ = ReadAsync(url, delay, source);
		}

		private async Task ReadAsync(RemoteUrl url, bool delay, CancellationTokenSource source)
		{
			var token = source.Token;

			try
			{
				if (delay)
					await Task.Delay(SelectionDelay, token);

				if (!await RemoteSessionService.IsOpenAsync(url, token))
				{
					SetState(ViewState.NotConnected);
					return;
				}

				var path = url.Path ?? RemotePaths.Root;
				var entry = await RemoteAccess.RunAsync<RemoteEntry?>(url, async (session, inner) => session.Features.HasFlag(RemoteFeatures.Permissions) ? await session.StatWithPermissionsAsync(path, inner) : null, token);

				token.ThrowIfCancellationRequested();

				if (entry is null)
				{
					SetState(ViewState.Hidden);
					return;
				}

				Show(url, entry);
			}
			catch (OperationCanceledException) when (token.IsCancellationRequested)
			{
				// Another item was selected, or the pane went away.
			}
			catch (OperationCanceledException)
			{
				// A question was declined: the person said no to a connection that this needed.
				ShowProblem(InfoBarSeverity.Informational, PermissionText.Title, PermissionText.Declined);
			}
			catch (Exception ex) when (!token.IsCancellationRequested)
			{
				ShowProblem(ex);
			}
		}

		private void Show(RemoteUrl url, RemoteEntry entry)
		{
			location = url;
			itemName = entry.Name;

			// A server that does not say which bits an item has, and a link (whose own bits are not those of what it points to), give nothing that would not be a guess.
			if (entry.Mode is not { } mode || entry.IsSymbolicLink)
			{
				ShowProblem(InfoBarSeverity.Informational, PermissionText.Title, PermissionText.NotReported);
				return;
			}

			editor = new PermissionEditor(mode, entry.Kind);
			octalIsValid = true;
			identity.Text = Describe(entry.Owner, entry.Group);

			SetState(ViewState.Editing);
		}

		/// <summary>Who owns the item, in the words of the server: names, or numbers when that is all the server tells (and then the pane says so).</summary>
		private static string Describe(string? owner, string? group)
		{
			if (owner is null && group is null)
				return string.Empty;

			var unknown = "?";

			return IsNumber(owner) && IsNumber(group)
				? string.Format(CultureInfo.CurrentCulture, PermissionText.IdentityNumbers, owner, group)
				: string.Format(CultureInfo.CurrentCulture, PermissionText.Identity, owner ?? unknown, group ?? unknown);
		}

		private static bool IsNumber(string? value)
			=> value is { Length: > 0 } && value.All(char.IsAsciiDigit);

		// ---------------------------------------------------------------------------------------------------- editing

		private void Edit(Action<PermissionEditor> change)
		{
			if (editor is not { } current || state is not ViewState.Editing)
				return;

			change(current);
			octalIsValid = true;
			Sync(rewriteOctal: true);
		}

		private void Revert()
		{
			if (editor is not { } current)
				return;

			current.Reset();
			octalIsValid = true;
			Sync(rewriteOctal: true);
		}

		/// <summary>Shows the editor in the controls.</summary>
		private void Sync(bool rewriteOctal)
		{
			if (editor is not { } current)
				return;

			updating = true;

			try
			{
				foreach (var ((who, what), box) in accessBoxes)
					box.IsChecked = current.IsAllowed(who, what);

				foreach (var (bit, box) in specialBoxes)
					box.IsChecked = current.IsSet(bit);

				if (rewriteOctal)
					octalBox.Text = current.Octal;

				summary.Text = $"{current.Symbolic}   {current.Octal}";
				octalError.Visibility = octalIsValid ? Visibility.Collapsed : Visibility.Visible;

				var warning = string.Join(Environment.NewLine, current.Warnings.Select(PermissionText.Warning));
				warnings.Text = warning;
				warnings.Visibility = warning.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

				recursiveBox.Visibility = current.CanRecurse ? Visibility.Visible : Visibility.Collapsed;
				recursiveBox.IsChecked = current.Recursive;
				recursionOptions.Visibility = current.Recursive ? Visibility.Visible : Visibility.Collapsed;
				targetsBox.SelectedIndex = IndexOf(current.Targets);
				recursionBox.SelectedIndex = current.Recursion is PermissionRecursion.ExactlyThese ? 1 : 0;
				executeBox.Visibility = current.Recursion is PermissionRecursion.ExactlyThese ? Visibility.Visible : Visibility.Collapsed;
				executeBox.IsChecked = current.ExecuteOnlyWhereUseful;
			}
			finally
			{
				updating = false;
			}

			UpdateEnabled();
		}

		private void UpdateEnabled()
		{
			var editing = state is ViewState.Editing;

			foreach (var box in accessBoxes.Values)
				box.IsEnabled = editing;

			foreach (var box in specialBoxes.Values)
				box.IsEnabled = editing;

			octalBox.IsEnabled = editing;
			recursiveBox.IsEnabled = editing;
			targetsBox.IsEnabled = editing;
			recursionBox.IsEnabled = editing;
			executeBox.IsEnabled = editing;
			applyButton.IsEnabled = editing && octalIsValid && editor is { CanApply: true };
			revertButton.IsEnabled = editing && (!octalIsValid || editor is { IsEdited: true });
		}

		private void SetState(ViewState next)
		{
			state = next;

			root.Visibility = next is ViewState.Hidden ? Visibility.Collapsed : Visibility.Visible;
			busyRow.Visibility = next is ViewState.Reading or ViewState.Applying ? Visibility.Visible : Visibility.Collapsed;
			cancelButton.Visibility = next is ViewState.Applying && applyingRecursively ? Visibility.Visible : Visibility.Collapsed;
			connectPanel.Visibility = next is ViewState.NotConnected ? Visibility.Visible : Visibility.Collapsed;
			retryButton.Visibility = next is ViewState.Failed ? Visibility.Visible : Visibility.Collapsed;
			editorPanel.Visibility = next is ViewState.Editing or ViewState.Applying ? Visibility.Visible : Visibility.Collapsed;

			if (next is ViewState.Editing or ViewState.Applying)
				Sync(rewriteOctal: true);
			else
				UpdateEnabled();
		}

		// ---------------------------------------------------------------------------------------------------- applying

		private async Task ApplyAsync()
		{
			if (editor is not { CanApply: true } current || location is not { } url || applying is not null || !octalIsValid || state is not ViewState.Editing)
				return;

			var source = new CancellationTokenSource();
			var name = itemName;
			var recursive = current.Recursive;

			try
			{
				if (recursive && !await RemoteInteraction.Instance.ConfirmAsync(
					string.Format(CultureInfo.CurrentCulture, PermissionText.ConfirmTitle, name),
					PermissionText.ConfirmMessage,
					PermissionText.ConfirmButton,
					CancellationToken.None))
				{
					return;
				}

				// The selection may have moved on while the question was open.
				if (disposed || !ReferenceEquals(editor, current) || applying is not null)
					return;

				var request = current.CreateRequest();
				var path = url.Path ?? RemotePaths.Root;

				applying = source;
				applyingRecursively = recursive;
				selectionChangedWhileApplying = false;
				lastProgress = default;
				busyText.Text = PermissionText.Changing;
				status.IsOpen = false;
				SetState(ViewState.Applying);

				var progress = new Progress<PermissionChangeProgress>(report =>
				{
					lastProgress = report;

					if (!disposed && ReferenceEquals(applying, source))
						busyText.Text = string.Format(CultureInfo.CurrentCulture, PermissionText.Progress, report.Visited, report.Changed);
				});

				// A change of a whole folder can take minutes: it has a session of its own, like a transfer, so that browsing the same server goes on.
				var result = recursive
					? await RemoteAccess.RunTransferAsync(url, (session, token) => session.ChangePermissionsAsync(path, request.Change, request.Options, progress, token), source.Token)
					: await RemoteAccess.RunAsync(url, (session, token) => session.ChangePermissionsAsync(path, request.Change, request.Options, progress, token), source.Token);

				Finish(name, recursive, Summarize(result, recursive));
			}
			catch (OperationCanceledException) when (source.IsCancellationRequested)
			{
				Finish(name, recursive, (InfoBarSeverity.Warning, string.Format(CultureInfo.CurrentCulture, PermissionText.Stopped, lastProgress.Visited, lastProgress.Changed)));
			}
			catch (OperationCanceledException)
			{
				Finish(name, recursive, (InfoBarSeverity.Informational, PermissionText.Declined));
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "The permissions of a remote item could not be changed.");

				var description = RemoteFailureDescription.DescribePermissions(RemoteAccess.Original(ex));
				Finish(name, recursive, (InfoBarSeverity.Error, $"{description.Title}. {description.Message}"));
			}
			finally
			{
				if (ReferenceEquals(applying, source))
					applying = null;

				source.Dispose();
			}
		}

		/// <summary>Tells how a change went, and shows what the item has now (or follows the selection, when it moved on).</summary>
		private void Finish(string name, bool recursive, (InfoBarSeverity Severity, string Message) outcome)
		{
			applying = null;
			applyingRecursively = false;

			if (disposed)
				return;

			var message = selectionChangedWhileApplying ? $"{name}: {outcome.Message}" : outcome.Message;

			if (selectionChangedWhileApplying)
			{
				selectionChangedWhileApplying = false;
				OnSelectionChanged();
			}
			else
			{
				StartReading(delay: false, keepStatus: true);
			}

			status.Severity = outcome.Severity;
			status.Title = PermissionText.Title;
			status.Message = message;
			status.IsOpen = true;
		}

		private static (InfoBarSeverity Severity, string Message) Summarize(PermissionChangeResult result, bool recursive)
		{
			List<string> lines = [];

			if (!recursive && result.Visited <= 1)
			{
				if (result.FailuresTotal == 0)
					return (InfoBarSeverity.Success, result.Changed > 0 ? PermissionText.Changed : PermissionText.AlreadyAsWanted);

				var reason = RemoteFailureDescription.DescribePermissions(result.Failures[0].Error);

				return (InfoBarSeverity.Error, $"{reason.Title}. {reason.Message}");
			}

			lines.Add(string.Format(CultureInfo.CurrentCulture, PermissionText.ChangedMany, result.Changed, result.Unchanged));

			if (result.LinksSkipped + result.OthersSkipped > 0)
				lines.Add(string.Format(CultureInfo.CurrentCulture, PermissionText.Skipped, result.LinksSkipped + result.OthersSkipped));

			if (result.FailuresTotal > 0)
			{
				lines.Add(string.Format(CultureInfo.CurrentCulture, PermissionText.SomeFailed, result.FailuresTotal));

				foreach (var failure in result.Failures.Take(NamedFailures))
					lines.Add(string.Format(CultureInfo.CurrentCulture, PermissionText.FailureLine, failure.Path, RemoteFailureDescription.DescribePermissions(failure.Error).Title));

				if (result.FailuresTotal > NamedFailures)
					lines.Add(string.Format(CultureInfo.CurrentCulture, PermissionText.MoreFailures, result.FailuresTotal - NamedFailures));
			}

			var severity = result.FailuresTotal == 0 ? InfoBarSeverity.Success : result.Changed > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Error;

			return (severity, string.Join(Environment.NewLine, lines));
		}

		// ---------------------------------------------------------------------------------------------------- problems

		private void ShowProblem(Exception failure)
		{
			App.Logger.LogWarning(failure, "The permissions of a remote item could not be read.");

			var description = RemoteFailureDescription.DescribePermissions(RemoteAccess.Original(failure));
			ShowProblem(InfoBarSeverity.Error, description.Title, description.Message);
		}

		private void ShowProblem(InfoBarSeverity severity, string title, string message)
		{
			status.Severity = severity;
			status.Title = title;
			status.Message = message;
			status.IsOpen = true;

			SetState(ViewState.Failed);
		}
	}
}
