// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.Keys;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Remote;
using Files.App.Workspace.Hosts;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace Files.App.Workspace.Remote
{
	/// <summary>
	/// The SSH key section of the details pane: a form that makes a key pair and saves it (<see cref="SshKeyForm"/> decides what is acceptable, <see cref="SshKeyGenerator"/> and
	/// <see cref="SshKeyFiles"/> do the work), a view of a public key (the one that was just made, or the <c>.pub</c> file that is selected), and "Install on a server", which
	/// adds the public key to the <c>authorized_keys</c> file of a saved login after the person has seen the file that will change.
	/// </summary>
	/// <remarks>
	/// Everything here runs on the UI thread. A private key is never shown, copied or logged; the passphrase lives in the boxes of the form and in the call that saves the key, and
	/// is cleared from the boxes when the key was saved. An install that is under way is not stopped when the pane goes away: it finishes, because a half-told outcome is worse than
	/// none.
	/// </remarks>
	internal sealed partial class SshKeyView : IDisposable
	{
		/// <summary>How long a selection must stay before a <c>.pub</c> file is read: a list that is scrolled through selects an item every moment.</summary>
		private static readonly TimeSpan SelectionDelay = TimeSpan.FromMilliseconds(250);

		private static readonly SshKeyKind[] Kinds =
		[
			SshKeyKind.Ed25519,
			SshKeyKind.Rsa3072,
			SshKeyKind.Rsa4096,
			SshKeyKind.EcdsaP256,
			SshKeyKind.EcdsaP384,
			SshKeyKind.EcdsaP521,
		];

		private enum ResultSource
		{
			None,

			/// <summary>The key that was just made and saved.</summary>
			Generated,

			/// <summary>The public key file that is selected in the file list.</summary>
			SelectedFile,
		}

		/// <summary>The style of the button that does what the pane is for; a button without it is an ordinary one, which is better than a pane that cannot be built.</summary>
		[WinRT.DynamicWindowsRuntimeCast(typeof(Style))]
		private static Style? GetAccentButtonStyle()
			=> Application.Current.Resources.TryGetValue("AccentButtonStyle", out var style) ? style as Style : null;

		private readonly InfoPaneViewModel viewModel;
		private readonly SshKeyForm form = new();

		private readonly StackPanel root = new() { Spacing = 8 };
		private readonly InfoBar status = new() { IsOpen = false, IsClosable = true };
		private readonly Expander generator = new() { Header = SshKeyText.CreateHeader, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
		private readonly StackPanel generatorPanel = new() { Spacing = 8 };
		private readonly ComboBox kindBox = new() { Header = SshKeyText.KindHeader, HorizontalAlignment = HorizontalAlignment.Stretch };
		private readonly TextBox commentBox = new() { Header = SshKeyText.CommentHeader, MaxLength = SshKeyGenerator.MaxCommentLength, IsSpellCheckEnabled = false, IsTextPredictionEnabled = false };
		private readonly PasswordBox passphraseBox = new() { Header = SshKeyText.PassphraseHeader, PasswordRevealMode = PasswordRevealMode.Hidden };
		private readonly PasswordBox repeatBox = new() { Header = SshKeyText.PassphraseRepeatHeader, PasswordRevealMode = PasswordRevealMode.Hidden };
		private readonly TextBox folderBox = new() { Header = SshKeyText.FolderHeader, IsSpellCheckEnabled = false, IsTextPredictionEnabled = false };
		private readonly Button browseButton = new() { Content = SshKeyText.Browse, HorizontalAlignment = HorizontalAlignment.Left };
		private readonly TextBox fileNameBox = new() { Header = SshKeyText.FileNameHeader, IsSpellCheckEnabled = false, IsTextPredictionEnabled = false };
		private readonly InfoBar problem = new() { Severity = InfoBarSeverity.Warning, IsOpen = false, IsClosable = false };
		private readonly Button generateButton = new() { Content = SshKeyText.Generate, Style = GetAccentButtonStyle() };

		private readonly StackPanel busyRow = new() { Orientation = Orientation.Horizontal, Spacing = 8, Visibility = Visibility.Collapsed };
		private readonly TextBlock busyText = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
		private readonly Button stopButton = new() { Content = SshKeyText.Stop };

		private readonly StackPanel resultPanel = new() { Spacing = 4, Visibility = Visibility.Collapsed };
		private readonly TextBlock resultTitle = new() { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
		private readonly TextBlock fingerprintText = new() { FontFamily = new FontFamily("Consolas"), FontSize = 12, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap };
		private readonly TextBlock descriptionText = new() { FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
		private readonly TextBlock filesText = new() { FontSize = 12, Opacity = 0.7, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap };
		private readonly TextBlock noPassphraseWarning = new() { Text = SshKeyText.NoPassphraseWarning, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
		private readonly TextBox publicKeyBox = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Consolas"), FontSize = 12, MaxHeight = 140 };
		private readonly Button copyButton = new() { Content = SshKeyText.CopyPublicKey };
		private readonly Button installButton = new() { Content = SshKeyText.InstallOnServer };
		private readonly Button showFolderButton = new() { Content = SshKeyText.ShowFolder };

		private ResultSource resultSource;
		private SshPublicKey? shownKey;
		private string? shownFolder;

		private bool disposed;
		private bool generating;

		/// <summary>True when the text of <see cref="status"/> is about the selected file and goes away when another item is selected.</summary>
		private bool statusIsAboutSelection;

		private int proposalVersion;

		/// <summary>The name that the program put into the name box last; a box with other text has a name that the person typed, which is left alone.</summary>
		private string proposedName = string.Empty;
		private CancellationTokenSource? reading;
		private CancellationTokenSource? installing;

		public SshKeyView(InfoPaneViewModel viewModel)
		{
			ArgumentNullException.ThrowIfNull(viewModel);

			this.viewModel = viewModel;

			Build();

			viewModel.PropertyChanged += ViewModel_PropertyChanged;
			OnSelectionChanged();
		}

		/// <summary>What to put into the pane.</summary>
		public FrameworkElement Root
			=> root;

		public void Dispose()
		{
			if (disposed)
				return;

			disposed = true;
			viewModel.PropertyChanged -= ViewModel_PropertyChanged;

			// What is being read is of no use to anybody now; what is being installed is not stopped (see the remarks of the class).
			CancelReading();
		}

		// ---------------------------------------------------------------------------------------------------- building

		private void Build()
		{
			foreach (var kind in Kinds)
				kindBox.Items.Add(SshKeyText.KindName(kind));

			kindBox.SelectedIndex = 0;
			commentBox.Text = SshKeyForm.DefaultComment();
			folderBox.Text = DefaultFolder();
			form.Folder = folderBox.Text;

			var busyRing = new ProgressRing { IsActive = true, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
			busyRow.Children.Add(busyRing);
			busyRow.Children.Add(busyText);
			busyRow.Children.Add(stopButton);

			generatorPanel.Children.Add(kindBox);
			generatorPanel.Children.Add(commentBox);
			generatorPanel.Children.Add(passphraseBox);
			generatorPanel.Children.Add(repeatBox);
			generatorPanel.Children.Add(folderBox);
			generatorPanel.Children.Add(browseButton);
			generatorPanel.Children.Add(fileNameBox);
			generatorPanel.Children.Add(problem);
			generatorPanel.Children.Add(generateButton);
			generator.Content = generatorPanel;

			AutomationProperties.SetName(publicKeyBox, SshKeyText.PublicFileLabel);

			var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
			buttons.Children.Add(copyButton);
			buttons.Children.Add(installButton);
			buttons.Children.Add(showFolderButton);

			resultPanel.Children.Add(resultTitle);
			resultPanel.Children.Add(descriptionText);
			resultPanel.Children.Add(fingerprintText);
			resultPanel.Children.Add(filesText);
			resultPanel.Children.Add(noPassphraseWarning);
			resultPanel.Children.Add(publicKeyBox);
			resultPanel.Children.Add(buttons);

			root.Children.Add(new TextBlock { Text = SshKeyText.Title, FontWeight = FontWeights.SemiBold });
			root.Children.Add(status);
			root.Children.Add(generator);
			root.Children.Add(busyRow);
			root.Children.Add(resultPanel);

			kindBox.SelectionChanged += (_, _) =>
			{
				form.Kind = Kinds[Math.Clamp(kindBox.SelectedIndex, 0, Kinds.Length - 1)];
				_ = RefreshProposedNameAsync();
			};

			folderBox.LostFocus += (_, _) =>
			{
				form.Folder = folderBox.Text.Trim();
				_ = RefreshProposedNameAsync();
			};

			browseButton.Click += (_, _) => Browse();
			generateButton.Click += (_, _) => _ = GenerateAsync();
			stopButton.Click += (_, _) => installing?.Cancel();
			copyButton.Click += (_, _) => CopyPublicKey();
			installButton.Click += (_, _) => _ = ChooseLoginAsync();
			showFolderButton.Click += (_, _) => _ = ShowFolderAsync();

			_ = RefreshProposedNameAsync();
			UpdateEnabled();
		}

		private static string DefaultFolder()
			=> SystemIO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");

		// ---------------------------------------------------------------------------------------------------- the form

		private void Browse()
		{
			var picked = Ioc.Default.GetRequiredService<ICommonDialogService>().Open_FileOpenDialog(
				MainWindow.Instance.WindowHandle,
				true,
				[],
				Environment.SpecialFolder.UserProfile,
				out var path);

			if (!picked)
				return;

			folderBox.Text = path;
			form.Folder = path;
			_ = RefreshProposedNameAsync();
		}

		/// <summary>
		/// Shows in the name box the name that <c>ssh-keygen</c> proposes for the kind, or the first of its variants (<c>_2</c>, <c>_3</c>) that no file of the folder has, so that the
		/// person sees before they press the button that a key of that name is there already. A name that was typed is left alone. The folder is looked at off the UI thread: it can be on a network.
		/// </summary>
		private async Task RefreshProposedNameAsync()
		{
			if (disposed || NameIsTyped())
				return;

			var version = ++proposalVersion;
			var kind = form.Kind;
			var folder = form.Folder;
			string name;

			try
			{
				name = await Task.Run(() => ProposeName(kind, folder));
			}
			catch (Exception ex) when (ex is SystemIO.IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
			{
				name = SshKeyGenerator.DefaultFileName(kind);
			}

			// The person typed a name, picked another kind or folder, or the pane went away, while the folder was looked at.
			if (disposed || version != proposalVersion || NameIsTyped())
				return;

			proposedName = name;
			fileNameBox.Text = name;
		}

		/// <summary>True when the name box holds a name that the person typed: anything but the empty box at the start and the name that the program put there.</summary>
		private bool NameIsTyped()
			=> fileNameBox.Text.Length > 0 && !string.Equals(fileNameBox.Text, proposedName, StringComparison.Ordinal);

		private static string ProposeName(SshKeyKind kind, string? folder)
		{
			var probe = new SshKeyForm { Kind = kind };

			if (string.IsNullOrWhiteSpace(folder) || !SystemIO.Path.IsPathFullyQualified(folder))
				return probe.FileName;

			return probe.FreeFileName(name => SystemIO.Path.Exists(SystemIO.Path.Combine(folder, name)));
		}

		private void ReadForm()
		{
			form.FileName = fileNameBox.Text;
			form.Kind = Kinds[Math.Clamp(kindBox.SelectedIndex, 0, Kinds.Length - 1)];
			form.Comment = commentBox.Text;
			form.Passphrase = passphraseBox.Password;
			form.PassphraseRepeat = repeatBox.Password;
			form.Folder = folderBox.Text.Trim();
		}

		private void ShowFormProblem(string text)
		{
			problem.Message = text;
			problem.IsOpen = true;
			generator.IsExpanded = true;
		}

		private void ClearPassphrases()
		{
			passphraseBox.Password = string.Empty;
			repeatBox.Password = string.Empty;
		}

		private void UpdateEnabled()
		{
			var idle = !generating && installing is null;

			// The expander holds the whole form, the button included; a panel has no IsEnabled of its own.
			generator.IsEnabled = !generating;
			copyButton.IsEnabled = shownKey is not null;
			installButton.IsEnabled = shownKey is not null && installing is null;
			showFolderButton.IsEnabled = shownFolder is not null;
			stopButton.Visibility = installing is not null ? Visibility.Visible : Visibility.Collapsed;
			busyRow.Visibility = idle ? Visibility.Collapsed : Visibility.Visible;
		}

		// ---------------------------------------------------------------------------------------------------- making a key

		private async Task GenerateAsync()
		{
			if (disposed || generating)
				return;

			ReadForm();

			var found = form.Check();

			if (found is not SshKeyFormProblem.None)
			{
				ShowFormProblem(SshKeyText.Problem(found, form.FileNameProblem));
				return;
			}

			problem.IsOpen = false;
			status.IsOpen = false;

			// What the form holds is read before the first await: the person may change the boxes while the key is made.
			var kind = form.Kind;
			var comment = form.Comment;
			var folder = form.Folder!;
			var fileName = form.FileName;
			var passphrase = form.ChosenPassphrase;

			generating = true;
			busyText.Text = SshKeyText.Generating;
			UpdateEnabled();

			try
			{
				using var key = await SshKeyGenerator.GenerateAsync(kind, comment, CancellationToken.None);
				var saved = await SshKeyFiles.SaveAsync(key, folder, fileName, passphrase, cancellationToken: CancellationToken.None);
				var publicKey = SshPublicKey.Parse(key.PublicKeyLine);

				if (disposed)
					return;

				ClearPassphrases();
				ShowResult(ResultSource.Generated, SshKeyText.SavedTitle, publicKey, saved.PrivateKeyPath, saved.PublicKeyPath, passphrase is null);
				_ = RefreshProposedNameAsync();
			}
			catch (SshKeyFileExistsException)
			{
				ShowFormProblem(SshKeyText.FileExists(fileName));
				_ = RefreshProposedNameAsync();
			}
			catch (Exception ex) when (ex is SystemIO.IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
			{
				App.Logger.LogWarning(ex, "An SSH key could not be saved.");
				ShowFormProblem($"{SshKeyText.SaveFailed} {ex.Message}");
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "An SSH key could not be made.");
				ShowFormProblem(SshKeyText.MakeFailed);
			}
			finally
			{
				generating = false;

				if (!disposed)
					UpdateEnabled();
			}
		}

		// ---------------------------------------------------------------------------------------------------- the key that is shown

		private void ShowResult(ResultSource source, string title, SshPublicKey key, string? privatePath, string? publicPath, bool withoutPassphrase)
		{
			resultSource = source;
			shownKey = key;
			shownFolder = publicPath is null ? null : SystemIO.Path.GetDirectoryName(publicPath);

			resultTitle.Text = title;
			descriptionText.Text = $"{key.TypeLabel}, {key.Bits} bits";
			fingerprintText.Text = key.FingerprintSha256;
			publicKeyBox.Text = key.PublicKeyLine;

			filesText.Text = privatePath is null
				? publicPath ?? string.Empty
				: $"{SshKeyText.PrivateFileLabel}: {privatePath}{Environment.NewLine}{SshKeyText.PublicFileLabel}: {publicPath}{Environment.NewLine}{SshKeyText.PrivateStaysHere}";

			filesText.Visibility = filesText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
			noPassphraseWarning.Visibility = withoutPassphrase ? Visibility.Visible : Visibility.Collapsed;
			resultPanel.Visibility = Visibility.Visible;

			UpdateEnabled();
		}

		private void ClearResult()
		{
			resultSource = ResultSource.None;
			shownKey = null;
			shownFolder = null;
			resultPanel.Visibility = Visibility.Collapsed;

			UpdateEnabled();
		}

		private void CopyPublicKey()
		{
			if (shownKey is not { } key)
				return;

			try
			{
				var data = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
				data.SetText(key.PublicKeyLine);
				Clipboard.SetContent(data);

				ShowStatus(InfoBarSeverity.Success, SshKeyText.Title, SshKeyText.Copied, aboutSelection: false);
			}
			catch (Exception ex)
			{
				// The clipboard can be held by another program for a moment.
				App.Logger.LogWarning(ex, "The public key could not be put on the clipboard.");
				ShowStatus(InfoBarSeverity.Warning, SshKeyText.Title, SshKeyText.CopyFailed, aboutSelection: false);
			}
		}

		private async Task ShowFolderAsync()
		{
			if (shownFolder is not { Length: > 0 } folder)
				return;

			await SafetyExtensions.IgnoreExceptions(() => NavigationHelpers.OpenPathInNewTab(folder, true), App.Logger);
		}

		private void ShowStatus(InfoBarSeverity severity, string title, string message, bool aboutSelection)
		{
			status.Severity = severity;
			status.Title = title;
			status.Message = message;
			status.IsOpen = true;
			statusIsAboutSelection = aboutSelection;
		}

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

			CancelReading();

			if (statusIsAboutSelection)
			{
				status.IsOpen = false;
				statusIsAboutSelection = false;
			}

			var path = viewModel.SelectedItem?.ItemPath;

			if (!IsLocalPublicKeyFile(path))
			{
				// The key that was just made stays; the view of a file goes away with the selection of it.
				if (resultSource is ResultSource.SelectedFile)
					ClearResult();

				return;
			}

			var source = new CancellationTokenSource();
			reading = source;

			_ = ReadSelectedAsync(path, source);
		}

		private static bool IsLocalPublicKeyFile([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? path)
			=> !string.IsNullOrEmpty(path)
				&& !RemoteExplorerPaths.IsRemotePath(path)
				&& SystemIO.Path.IsPathFullyQualified(path)
				&& string.Equals(SystemIO.Path.GetExtension(path), ".pub", StringComparison.OrdinalIgnoreCase);

		private void CancelReading()
		{
			var source = reading;
			reading = null;

			if (source is null)
				return;

			source.Cancel();
			source.Dispose();
		}

		private async Task ReadSelectedAsync(string path, CancellationTokenSource source)
		{
			var token = source.Token;
			var name = SystemIO.Path.GetFileName(path);

			try
			{
				await Task.Delay(SelectionDelay, token);

				var content = await SshPublicKeyFile.ReadAsync(path, token);

				token.ThrowIfCancellationRequested();

				if (content.Key is { } key)
				{
					ShowResult(ResultSource.SelectedFile, SshKeyText.PublicKeyTitle(name), key, privatePath: null, publicPath: path, withoutPassphrase: false);
					return;
				}

				ClearSelectedResult();
				ShowStatus(InfoBarSeverity.Informational, SshKeyText.Title, SshKeyText.PublicKeyProblem(name, content.Problem ?? string.Empty), aboutSelection: true);
			}
			catch (OperationCanceledException)
			{
				// Another item was selected, or the pane went away.
			}
			catch (Exception ex)
			{
				// A read that was given up has nobody to tell what became of it.
				if (token.IsCancellationRequested)
					return;

				App.Logger.LogWarning(ex, "A public key file could not be read.");

				ClearSelectedResult();
				ShowStatus(InfoBarSeverity.Informational, SshKeyText.Title, SshKeyText.PublicKeyUnreadable(name), aboutSelection: true);
			}
		}

		private void ClearSelectedResult()
		{
			if (resultSource is ResultSource.SelectedFile)
				ClearResult();
		}

		// ---------------------------------------------------------------------------------------------------- installing

		private async Task ChooseLoginAsync()
		{
			if (disposed || shownKey is null || installing is not null)
				return;

			List<(HostProfile Profile, SshEndpoint Login)> logins = [];

			try
			{
				var document = await HostProfileStore.Instance.LoadAsync(CancellationToken.None);

				foreach (var profile in document.Profiles)
				{
					foreach (var login in SshLogins.Of(profile))
					{
						if (SshLogins.LimitOf(login) == SshLoginLimit.None)
							logins.Add((profile, login));
					}
				}
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "The saved hosts could not be read to choose a server for a key.");
				ShowStatus(InfoBarSeverity.Error, SshKeyText.Title, SshKeyText.InstallFailedAddress, aboutSelection: false);
				return;
			}

			if (disposed)
				return;

			if (logins.Count == 0)
			{
				await RemoteInteraction.Instance.TellAsync(SshKeyText.NoServerTitle, SshKeyText.NoServerMessage, CancellationToken.None);
				return;
			}

			var menu = new MenuFlyout();

			foreach (var (profile, login) in logins)
			{
				var item = new MenuFlyoutItem { Text = Describe(profile, login) };
				item.Click += (_, _) => _ = InstallAsync(profile, login);
				menu.Items.Add(item);
			}

			menu.ShowAt(installButton);
		}

		private static string Describe(HostProfile profile, SshEndpoint login)
			=> $"{profile.Name}: {SshLogins.Label(profile, login)}";

		private async Task InstallAsync(HostProfile profile, SshEndpoint login)
		{
			if (disposed || installing is not null || shownKey is not { } key)
				return;

			RemoteUrl address;

			try
			{
				address = RemoteTargets.ToUrl(profile, login);
			}
			catch (ArgumentException)
			{
				ShowStatus(InfoBarSeverity.Error, SshKeyText.Title, SshKeyText.InstallFailedAddress, aboutSelection: false);
				return;
			}

			var target = $"{profile.Name} ({SshLogins.Address(profile, login)})";
			var source = new CancellationTokenSource();

			installing = source;
			busyText.Text = SshKeyText.Connecting(target);
			status.IsOpen = false;
			UpdateEnabled();

			try
			{
				// Connecting comes first, so that the person is told which file will change on this very server before they agree.
				var path = await RemoteAccess.RunSftpAsync(address, (session, _) => Task.FromResult(session.GetAuthorizedKeysPath()), source.Token);

				if (!await RemoteInteraction.Instance.ConfirmAsync(SshKeyText.ConfirmTitle(target), SshKeyText.ConfirmMessage(key.FingerprintSha256, path), SshKeyText.ConfirmButton, CancellationToken.None))
					return;

				busyText.Text = SshKeyText.Installing;

				var result = await RemoteAccess.RunSftpAsync(address, (session, token) => session.InstallPublicKeyAsync(key, null, token), source.Token);
				var report = KeyInstallReport.Describe(result);

				if (!disposed)
					ShowStatus(ToInfoBar(report.Severity), report.Title, report.Message, aboutSelection: false);
			}
			catch (OperationCanceledException) when (source.IsCancellationRequested)
			{
				ShowStatus(InfoBarSeverity.Warning, SshKeyText.Title, SshKeyText.InstallStopped, aboutSelection: false);
			}
			catch (OperationCanceledException)
			{
				// A question was declined: the person said no to a connection that this needed.
				ShowStatus(InfoBarSeverity.Informational, SshKeyText.Title, SshKeyText.Declined, aboutSelection: false);
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "A public key could not be installed on a server.");
				RemoteFailureDialogs.OfferToForgetTrust(ex);

				var description = RemoteFailureDescription.DescribeKeyInstall(RemoteAccess.Original(ex));
				ShowStatus(InfoBarSeverity.Error, description.Title, description.Message, aboutSelection: false);
			}
			finally
			{
				installing = null;
				source.Dispose();

				if (!disposed)
					UpdateEnabled();
			}
		}

		private static InfoBarSeverity ToInfoBar(KeyInstallSeverity severity)
			=> severity switch
			{
				KeyInstallSeverity.Success => InfoBarSeverity.Success,
				KeyInstallSeverity.Warning => InfoBarSeverity.Warning,
				_ => InfoBarSeverity.Informational,
			};
	}
}
