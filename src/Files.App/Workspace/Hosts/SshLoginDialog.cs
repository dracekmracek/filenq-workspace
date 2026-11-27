// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Secrets;
using FilenQ.Remote;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Globalization;

namespace Files.App.Workspace.Hosts
{
	/// <summary>
	/// The dialog in which an SSH login of a host is added or changed: the account, the way to sign in (a password, a private key file, an SSH agent or the
	/// questions of the server), whether the password (or the passphrase of the key file) is kept in the Windows Credential Manager, the folder to open first,
	/// the login to connect through first (a jump host) and the old algorithms that a server may need.
	/// </summary>
	/// <remarks>
	/// The dialog only collects entries; what they mean and what is checked is <see cref="SshLoginEditor"/>, which has tests. A secret that was typed is
	/// read from its box once, when the person confirms, and the boxes are emptied when the dialog closes. The boxes have no button to reveal what was
	/// typed: a screen that is shared must not show a password.
	/// </remarks>
	internal static class SshLoginDialog
	{
		private const int MethodPassword = 0;
		private const int MethodKey = 1;
		private const int MethodAgent = 2;
		private const int MethodQuestions = 3;

		private static readonly (LegacySshAlgorithms Flag, Func<string> Text)[] LegacyFlags =
		[
			(LegacySshAlgorithms.DiffieHellmanSha1, () => HostsText.LegacyKeyExchange),
			(LegacySshAlgorithms.CbcCiphers, () => HostsText.LegacyCbc),
			(LegacySshAlgorithms.TripleDesCbc, () => HostsText.LegacyTripleDes),
			(LegacySshAlgorithms.HmacSha1, () => HostsText.LegacyHmacSha1),
			(LegacySshAlgorithms.RsaSha1HostKey, () => HostsText.LegacyRsaSha1),
		];

		/// <summary>Shows the dialog and returns whether a login was saved.</summary>
		/// <param name="profile">The host that the login belongs to.</param>
		/// <param name="existing">The login to change, or <see langword="null"/> to add one.</param>
		/// <param name="jumpHosts">The logins that this login may go through, as <see cref="JumpHostChoices.Menu"/> lists them.</param>
		/// <param name="save">
		/// Called when the person confirms. It returns <see langword="null"/> when the login was saved, otherwise the text to show; the dialog then
		/// stays open so that the entries are not lost.
		/// </param>
		public static async Task<bool> ShowAsync(HostProfile profile, SshEndpoint? existing, JumpHostMenu jumpHosts, Func<SshLoginInput, Task<string?>> save)
		{
			var start = existing is null ? new SshLoginInput() : SshLoginInput.From(existing);

			var nameBox = new TextBox
			{
				Header = HostsText.LoginNameHeader,
				PlaceholderText = HostsText.LoginNamePlaceholder,
				Text = start.Name ?? string.Empty,
				MaxLength = ProfileLimits.MaxEndpointNameLength,
			};

			var hostBox = new TextBox
			{
				Header = HostsText.LoginAddressHeader,
				PlaceholderText = string.Format(CultureInfo.CurrentCulture, HostsText.LoginAddressPlaceholder, profile.Address),
				Text = start.Host ?? string.Empty,
				IsSpellCheckEnabled = false,
				MaxLength = 255,
			};

			var portBox = new NumberBox
			{
				Header = HostsText.LoginPortHeader,
				Minimum = 1,
				Maximum = 65535,
				Value = start.Port,
				SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden,
				HorizontalAlignment = HorizontalAlignment.Stretch,
			};

			var userBox = new TextBox
			{
				Header = HostsText.LoginUserHeader,
				PlaceholderText = HostsText.LoginUserPlaceholder,
				Text = start.UserName ?? string.Empty,
				IsSpellCheckEnabled = false,
				MaxLength = ProfileLimits.MaxUserNameLength,
			};

			var methodBox = new ComboBox
			{
				Header = HostsText.LoginMethodHeader,
				HorizontalAlignment = HorizontalAlignment.Stretch,
			};
			methodBox.Items.Add(HostsText.LoginMethodPassword);
			methodBox.Items.Add(HostsText.LoginMethodKey);
			methodBox.Items.Add(HostsText.MethodAgent);
			methodBox.Items.Add(HostsText.MethodKeyboardInteractive);

			methodBox.SelectedIndex = existing?.Authentication switch
			{
				SshAuthMethod.PrivateKey => MethodKey,
				SshAuthMethod.Agent => MethodAgent,
				SshAuthMethod.KeyboardInteractive => MethodQuestions,
				_ => MethodPassword,
			};

			var passwordMode = HostSecretControls.CreateMode(start.Password.Save);
			var passwordBox = HostSecretControls.CreateBox(HostsText.PasswordHeader, start.Password.Save ? HostsText.PasswordSavedPlaceholder : HostsText.PasswordPlaceholder);
			passwordMode.SelectionChanged += (_, _) => passwordBox.IsEnabled = passwordMode.SelectedIndex == HostSecretControls.Save;
			passwordBox.IsEnabled = passwordMode.SelectedIndex == HostSecretControls.Save;

			var passwordPanel = new StackPanel { Spacing = 12 };
			passwordPanel.Children.Add(passwordMode);
			passwordPanel.Children.Add(passwordBox);

			// The file of an agent login names the key of the agent to use; it is not the file of a private key, and each has its own box.
			var startsWithAgent = start.Method == SshAuthMethod.Agent;

			var keyPathBox = new TextBox
			{
				Header = HostsText.KeyFileHeader,
				PlaceholderText = HostsText.KeyFilePlaceholder,
				Text = startsWithAgent ? string.Empty : start.PrivateKeyPath ?? string.Empty,
				IsSpellCheckEnabled = false,
				MaxLength = ProfileLimits.MaxPathLength,
				HorizontalAlignment = HorizontalAlignment.Stretch,
			};

			var browseButton = new Button
			{
				Content = HostsText.Browse,
				VerticalAlignment = VerticalAlignment.Bottom,
			};
			browseButton.Click += (_, _) => BrowseForKey(keyPathBox);

			var keyRow = new Grid { ColumnSpacing = 8 };
			keyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			keyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			keyRow.Children.Add(keyPathBox);
			keyRow.Children.Add(browseButton);
			Grid.SetColumn(browseButton, 1);

			var passphraseMode = HostSecretControls.CreateMode(start.KeyPassphrase.Save);
			var passphraseBox = HostSecretControls.CreateBox(HostsText.PassphraseHeader, start.KeyPassphrase.Save ? HostsText.PassphraseSavedPlaceholder : HostsText.PassphrasePlaceholder);
			passphraseMode.SelectionChanged += (_, _) => passphraseBox.IsEnabled = passphraseMode.SelectedIndex == HostSecretControls.Save;
			passphraseBox.IsEnabled = passphraseMode.SelectedIndex == HostSecretControls.Save;

			var keyPanel = new StackPanel { Spacing = 12 };
			keyPanel.Children.Add(keyRow);
			keyPanel.Children.Add(passphraseMode);
			keyPanel.Children.Add(passphraseBox);

			var agentKeyBox = new TextBox
			{
				Header = HostsText.AgentKeyHeader,
				PlaceholderText = HostsText.AgentKeyPlaceholder,
				Text = startsWithAgent ? start.PrivateKeyPath ?? string.Empty : string.Empty,
				IsSpellCheckEnabled = false,
				MaxLength = ProfileLimits.MaxPathLength,
				HorizontalAlignment = HorizontalAlignment.Stretch,
			};

			var agentBrowseButton = new Button
			{
				Content = HostsText.Browse,
				VerticalAlignment = VerticalAlignment.Bottom,
			};
			agentBrowseButton.Click += (_, _) => BrowseForKey(agentKeyBox);

			var agentKeyRow = new Grid { ColumnSpacing = 8 };
			agentKeyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			agentKeyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			agentKeyRow.Children.Add(agentKeyBox);
			agentKeyRow.Children.Add(agentBrowseButton);
			Grid.SetColumn(agentBrowseButton, 1);

			var agentPanel = new StackPanel { Spacing = 12 };
			agentPanel.Children.Add(new TextBlock
			{
				Text = HostsText.AgentNote,
				TextWrapping = TextWrapping.Wrap,
				Opacity = 0.8,
			});
			agentPanel.Children.Add(agentKeyRow);
			agentPanel.Children.Add(new TextBlock
			{
				Text = HostsText.AgentKeyNote,
				TextWrapping = TextWrapping.Wrap,
				Opacity = 0.8,
			});

			// A login that answers the questions of the server has nothing to enter here: what it is asked is shown when it connects.
			var questionsPanel = new StackPanel { Spacing = 4 };
			questionsPanel.Children.Add(new TextBlock
			{
				Text = HostsText.QuestionsNote,
				TextWrapping = TextWrapping.Wrap,
				Opacity = 0.8,
			});

			// A password, a key or an agent may be followed by a code that the server asks for; a login that is the questions has none to add.
			var thenQuestionsBox = new CheckBox
			{
				Content = HostsText.ThenQuestions,
				IsChecked = start.ThenQuestions,
			};

			var thenQuestionsPanel = new StackPanel { Spacing = 4 };
			thenQuestionsPanel.Children.Add(thenQuestionsBox);
			thenQuestionsPanel.Children.Add(new TextBlock
			{
				Text = HostsText.ThenQuestionsNote,
				TextWrapping = TextWrapping.Wrap,
				Opacity = 0.8,
			});

			void ShowMethodPanels()
			{
				passwordPanel.Visibility = methodBox.SelectedIndex == MethodPassword ? Visibility.Visible : Visibility.Collapsed;
				keyPanel.Visibility = methodBox.SelectedIndex == MethodKey ? Visibility.Visible : Visibility.Collapsed;
				agentPanel.Visibility = methodBox.SelectedIndex == MethodAgent ? Visibility.Visible : Visibility.Collapsed;
				questionsPanel.Visibility = methodBox.SelectedIndex == MethodQuestions ? Visibility.Visible : Visibility.Collapsed;
				thenQuestionsPanel.Visibility = methodBox.SelectedIndex == MethodQuestions ? Visibility.Collapsed : Visibility.Visible;
			}

			methodBox.SelectionChanged += (_, _) => ShowMethodPanels();
			ShowMethodPanels();

			var folderBox = new TextBox
			{
				Header = HostsText.StartFolderHeader,
				PlaceholderText = HostsText.StartFolderPlaceholder,
				Text = start.DefaultRemoteFolder ?? string.Empty,
				IsSpellCheckEnabled = false,
				MaxLength = ProfileLimits.MaxPathLength,
			};

			var jumpHostBox = new ComboBox
			{
				Header = HostsText.LoginJumpHostHeader,
				HorizontalAlignment = HorizontalAlignment.Stretch,
			};

			foreach (var item in jumpHosts.Items)
				jumpHostBox.Items.Add(DescribeJumpHost(item));

			jumpHostBox.SelectedIndex = jumpHosts.Selected;

			// With no other login to choose there is nothing to pick: the list says so and stays on "directly".
			var hasChoice = jumpHosts.Items.Length > 1;
			jumpHostBox.IsEnabled = hasChoice;

			var jumpHostPanel = new StackPanel { Spacing = 4 };
			jumpHostPanel.Children.Add(jumpHostBox);
			jumpHostPanel.Children.Add(new TextBlock
			{
				Text = hasChoice ? HostsText.LoginJumpHostNote : HostsText.LoginJumpHostNoChoice,
				TextWrapping = TextWrapping.Wrap,
				Opacity = 0.8,
			});

			var legacyBoxes = new List<(LegacySshAlgorithms Flag, CheckBox Box)>();
			var legacyPanel = new StackPanel { Spacing = 4 };
			legacyPanel.Children.Add(new TextBlock
			{
				Text = HostsText.LegacyWarning,
				TextWrapping = TextWrapping.Wrap,
				Opacity = 0.8,
			});

			foreach (var (flag, text) in LegacyFlags)
			{
				var box = new CheckBox { Content = text(), IsChecked = (start.LegacyAlgorithms & flag) != 0 };
				legacyBoxes.Add((flag, box));
				legacyPanel.Children.Add(box);
			}

			var legacyExpander = new Expander
			{
				Header = HostsText.LegacyHeader,
				Content = legacyPanel,
				IsExpanded = start.LegacyAlgorithms != LegacySshAlgorithms.None,
				HorizontalAlignment = HorizontalAlignment.Stretch,
				HorizontalContentAlignment = HorizontalAlignment.Stretch,
			};

			var errorBar = new InfoBar
			{
				Severity = InfoBarSeverity.Error,
				IsClosable = false,
				IsOpen = false,
			};

			var form = new StackPanel { Spacing = 12, MinWidth = 380 };
			form.Children.Add(errorBar);
			form.Children.Add(userBox);
			form.Children.Add(hostBox);
			form.Children.Add(portBox);
			form.Children.Add(methodBox);
			form.Children.Add(passwordPanel);
			form.Children.Add(keyPanel);
			form.Children.Add(agentPanel);
			form.Children.Add(questionsPanel);
			form.Children.Add(thenQuestionsPanel);
			form.Children.Add(folderBox);
			form.Children.Add(jumpHostPanel);
			form.Children.Add(nameBox);
			form.Children.Add(legacyExpander);

			var dialog = new ContentDialog
			{
				Title = existing is null ? HostsText.AddLoginTitle : HostsText.EditLoginTitle,
				Content = form,
				PrimaryButtonText = HostsText.Save,
				CloseButtonText = HostsText.Cancel,
				DefaultButton = ContentDialogButton.Primary,
			};

			dialog.Opened += (_, _) => userBox.Focus(FocusState.Programmatic);

			// Whatever was typed for a secret does not stay in the boxes of a window that is closed.
			dialog.Closed += (_, _) =>
			{
				passwordBox.Password = string.Empty;
				passphraseBox.Password = string.Empty;
			};

			var saved = false;
			var saving = false;

			dialog.PrimaryButtonClick += async (_, args) =>
			{
				if (saving)
				{
					args.Cancel = true;
					return;
				}

				saving = true;
				var deferral = args.GetDeferral();

				try
				{
					errorBar.IsOpen = false;

					var problem = await save(Build());
					if (problem is null)
					{
						saved = true;
					}
					else
					{
						errorBar.Message = problem;
						errorBar.IsOpen = true;
						args.Cancel = true;
					}
				}
				catch (Exception ex)
				{
					// An entry that the dialog is meant to keep must not be lost to a crash of the window. The exception is logged without the entries.
					App.Logger.LogError(ex, "Saving an SSH login failed unexpectedly.");
					errorBar.Message = HostsText.SaveFailed;
					errorBar.IsOpen = true;
					args.Cancel = true;
				}
				finally
				{
					saving = false;
					deferral.Complete();
				}
			};

			await dialog.TryShowAsync();
			return saved;

			SshLoginInput Build()
			{
				var legacy = LegacySshAlgorithms.None;
				foreach (var (flag, box) in legacyBoxes)
				{
					if (box.IsChecked == true)
						legacy |= flag;
				}

				return new SshLoginInput
				{
					Name = nameBox.Text,
					Host = hostBox.Text,
					Port = double.IsNaN(portBox.Value) ? 0 : (int)portBox.Value,
					UserName = userBox.Text,
					Method = methodBox.SelectedIndex switch
					{
						MethodPassword => SshAuthMethod.Password,
						MethodKey => SshAuthMethod.PrivateKey,
						MethodAgent => SshAuthMethod.Agent,
						MethodQuestions => SshAuthMethod.KeyboardInteractive,
						_ => null,
					},
					Password = new SecretInput(passwordMode.SelectedIndex == HostSecretControls.Save, passwordBox.Password),
					PrivateKeyPath = methodBox.SelectedIndex == MethodAgent ? agentKeyBox.Text : keyPathBox.Text,
					KeyPassphrase = new SecretInput(passphraseMode.SelectedIndex == HostSecretControls.Save, passphraseBox.Password),
					ThenQuestions = methodBox.SelectedIndex != MethodQuestions && thenQuestionsBox.IsChecked == true,
					LegacyAlgorithms = legacy,
					DefaultRemoteFolder = folderBox.Text,
					JumpHost = jumpHostBox.SelectedIndex >= 0 && jumpHostBox.SelectedIndex < jumpHosts.Items.Length
						? jumpHosts.Items[jumpHostBox.SelectedIndex].Input
						: SshJumpHostInput.Keep,
				};
			}
		}

		private static string DescribeJumpHost(JumpHostItem item)
			=> item.Kind switch
			{
				JumpHostItemKind.Direct => HostsText.LoginJumpHostDirect,
				JumpHostItemKind.Kept => string.Format(CultureInfo.CurrentCulture, HostsText.LoginJumpHostKept, item.Label ?? HostsText.LoginJumpHostUnsaved),
				_ => item.Label ?? string.Empty,
			};

		private static void BrowseForKey(TextBox keyPathBox)
		{
			var picked = Ioc.Default.GetRequiredService<ICommonDialogService>().Open_FileOpenDialog(
				MainWindow.Instance.WindowHandle,
				false,
				[HostsText.AllFiles, "*.*"],
				Environment.SpecialFolder.UserProfile,
				out var path);

			if (picked)
				keyPathBox.Text = path;
		}
	}
}
