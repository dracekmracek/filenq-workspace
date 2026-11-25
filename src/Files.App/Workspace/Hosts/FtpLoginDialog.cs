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
	/// The dialog in which an FTP login of a host is added or changed: the account and whether its password is kept in the Windows Credential Manager, the server when it
	/// is not the host itself, how the connection is protected (TLS, or nothing, which has to be confirmed), the optional entries about the certificate of the server and the
	/// folder to open first.
	/// </summary>
	/// <remarks>
	/// The dialog only collects entries; what they mean and what is checked is <see cref="FtpLoginEditor"/>, which has tests. TLS is what a new login has, and a login without
	/// encryption is a choice that is made out loud: the warning and the confirmation are shown when it is chosen, and the editor refuses it without the confirmation. A
	/// password that was typed is read from its box once, when the person confirms, and the box is emptied when the dialog closes. The box has no button to reveal what
	/// was typed: a screen that is shared must not show a password.
	/// </remarks>
	internal static class FtpLoginDialog
	{
		private const int ProtectionExplicit = 0;
		private const int ProtectionImplicit = 1;
		private const int ProtectionNone = 2;

		/// <summary>Shows the dialog and returns whether a login was saved.</summary>
		/// <param name="profile">The host that the login belongs to.</param>
		/// <param name="existing">The login to change, or <see langword="null"/> to add one.</param>
		/// <param name="save">
		/// Called when the person confirms. It returns <see langword="null"/> when the login was saved, otherwise the text to show; the dialog then
		/// stays open so that the entries are not lost.
		/// </param>
		public static async Task<bool> ShowAsync(HostProfile profile, FtpEndpoint? existing, Func<FtpLoginInput, Task<string?>> save)
		{
			var start = existing is null ? new FtpLoginInput() : FtpLoginInput.From(existing);
			var startSecurity = start.Security ?? FtpSecurity.ExplicitTls;

			var userBox = new TextBox
			{
				Header = HostsText.LoginUserHeader,
				PlaceholderText = HostsText.FtpUserPlaceholder,
				Text = start.UserName ?? string.Empty,
				IsSpellCheckEnabled = false,
				MaxLength = ProfileLimits.MaxUserNameLength,
			};

			var passwordMode = HostSecretControls.CreateMode(start.Password.Save);
			var passwordBox = HostSecretControls.CreateBox(HostsText.PasswordHeader, start.Password.Save ? HostsText.PasswordSavedPlaceholder : HostsText.PasswordPlaceholder);
			passwordMode.SelectionChanged += (_, _) => passwordBox.IsEnabled = passwordMode.SelectedIndex == HostSecretControls.Save;
			passwordBox.IsEnabled = passwordMode.SelectedIndex == HostSecretControls.Save;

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

			var securityBox = new ComboBox
			{
				Header = HostsText.FtpSecurityHeader,
				HorizontalAlignment = HorizontalAlignment.Stretch,
			};
			securityBox.Items.Add(HostsText.FtpSecurityExplicit);
			securityBox.Items.Add(HostsText.FtpSecurityImplicit);
			securityBox.Items.Add(HostsText.FtpSecurityNone);
			securityBox.SelectedIndex = IndexOf(startSecurity);

			var securityPanel = new StackPanel { Spacing = 4 };
			securityPanel.Children.Add(securityBox);
			securityPanel.Children.Add(new TextBlock
			{
				Text = HostsText.FtpSecurityNote,
				TextWrapping = TextWrapping.Wrap,
				Opacity = 0.8,
			});

			// A login that uses no encryption already has been confirmed once, so its box starts checked; a login that is being given up its encryption starts unchecked.
			var noEncryptionBox = new CheckBox
			{
				Content = HostsText.FtpNoEncryptionConfirm,
				IsChecked = existing is not null && startSecurity == FtpSecurity.None,
			};

			var noEncryptionPanel = new StackPanel { Spacing = 8 };
			noEncryptionPanel.Children.Add(new InfoBar
			{
				Severity = InfoBarSeverity.Warning,
				IsClosable = false,
				IsOpen = true,
				Message = HostsText.FtpNoEncryptionWarning,
			});
			noEncryptionPanel.Children.Add(noEncryptionBox);

			var serverNameBox = new TextBox
			{
				Header = HostsText.FtpServerNameHeader,
				PlaceholderText = HostsText.FtpServerNamePlaceholder,
				Text = start.ServerName ?? string.Empty,
				IsSpellCheckEnabled = false,
				MaxLength = 255,
			};

			var rootBox = new TextBox
			{
				Header = HostsText.FtpRootCertificateHeader,
				PlaceholderText = HostsText.FtpRootCertificatePlaceholder,
				Text = start.RootCertificatePath ?? string.Empty,
				IsSpellCheckEnabled = false,
				MaxLength = ProfileLimits.MaxPathLength,
				HorizontalAlignment = HorizontalAlignment.Stretch,
			};

			var browseButton = new Button
			{
				Content = HostsText.Browse,
				VerticalAlignment = VerticalAlignment.Bottom,
			};
			browseButton.Click += (_, _) => BrowseForCertificate(rootBox);

			var rootRow = new Grid { ColumnSpacing = 8 };
			rootRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			rootRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			rootRow.Children.Add(rootBox);
			rootRow.Children.Add(browseButton);
			Grid.SetColumn(browseButton, 1);

			var pinBox = new TextBox
			{
				Header = HostsText.FtpPinHeader,
				PlaceholderText = HostsText.FtpPinPlaceholder,
				Text = start.CertificatePin ?? string.Empty,
				IsSpellCheckEnabled = false,
				MaxLength = 80,
			};

			var certificatePanel = new StackPanel { Spacing = 12 };
			certificatePanel.Children.Add(new TextBlock
			{
				Text = HostsText.FtpCertificateNote,
				TextWrapping = TextWrapping.Wrap,
				Opacity = 0.8,
			});
			certificatePanel.Children.Add(serverNameBox);
			certificatePanel.Children.Add(rootRow);
			certificatePanel.Children.Add(pinBox);

			var certificateExpander = new Expander
			{
				Header = HostsText.FtpCertificateHeader,
				Content = certificatePanel,
				IsExpanded = !string.IsNullOrWhiteSpace(start.ServerName) || !string.IsNullOrWhiteSpace(start.RootCertificatePath) || !string.IsNullOrWhiteSpace(start.CertificatePin),
				HorizontalAlignment = HorizontalAlignment.Stretch,
				HorizontalContentAlignment = HorizontalAlignment.Stretch,
			};

			// What the choice of protection changes: the port that is the usual one of the protection, the warning of plain FTP, and whether there is a certificate to speak of.
			var shownSecurity = startSecurity;

			void ShowProtection()
			{
				var security = SecurityAt(securityBox.SelectedIndex) ?? shownSecurity;

				if (security != shownSecurity)
				{
					// A port that is the usual one of the protection that was chosen before follows the choice. A port that was typed stays what it is.
					if (!double.IsNaN(portBox.Value) && (int)portBox.Value == FtpLoginEditor.DefaultPortOf(shownSecurity))
						portBox.Value = FtpLoginEditor.DefaultPortOf(security);

					shownSecurity = security;
				}

				var encrypted = security != FtpSecurity.None;
				noEncryptionPanel.Visibility = encrypted ? Visibility.Collapsed : Visibility.Visible;
				certificateExpander.Visibility = encrypted ? Visibility.Visible : Visibility.Collapsed;
			}

			securityBox.SelectionChanged += (_, _) => ShowProtection();
			ShowProtection();

			var folderBox = new TextBox
			{
				Header = HostsText.StartFolderHeader,
				PlaceholderText = HostsText.FtpStartFolderPlaceholder,
				Text = start.DefaultRemoteFolder ?? string.Empty,
				IsSpellCheckEnabled = false,
				MaxLength = ProfileLimits.MaxPathLength,
			};

			var nameBox = new TextBox
			{
				Header = HostsText.LoginNameHeader,
				PlaceholderText = HostsText.LoginNamePlaceholder,
				Text = start.Name ?? string.Empty,
				MaxLength = ProfileLimits.MaxEndpointNameLength,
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
			form.Children.Add(passwordMode);
			form.Children.Add(passwordBox);
			form.Children.Add(hostBox);
			form.Children.Add(portBox);
			form.Children.Add(securityPanel);
			form.Children.Add(noEncryptionPanel);
			form.Children.Add(folderBox);
			form.Children.Add(nameBox);
			form.Children.Add(certificateExpander);

			var dialog = new ContentDialog
			{
				Title = existing is null ? HostsText.AddFtpLoginTitle : HostsText.EditFtpLoginTitle,
				Content = form,
				PrimaryButtonText = HostsText.Save,
				CloseButtonText = HostsText.Cancel,
				DefaultButton = ContentDialogButton.Primary,
			};

			dialog.Opened += (_, _) => userBox.Focus(FocusState.Programmatic);

			// Whatever was typed for the password does not stay in the box of a window that is closed.
			dialog.Closed += (_, _) => passwordBox.Password = string.Empty;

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
					App.Logger.LogError(ex, "Saving an FTP login failed unexpectedly.");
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

			FtpLoginInput Build()
				=> new()
				{
					Name = nameBox.Text,
					Host = hostBox.Text,
					Port = double.IsNaN(portBox.Value) ? 0 : (int)portBox.Value,
					UserName = userBox.Text,
					Security = SecurityAt(securityBox.SelectedIndex),
					NoEncryptionConfirmed = noEncryptionBox.IsChecked == true,
					Password = new SecretInput(passwordMode.SelectedIndex == HostSecretControls.Save, passwordBox.Password),
					ServerName = serverNameBox.Text,
					RootCertificatePath = rootBox.Text,
					CertificatePin = pinBox.Text,
					DefaultRemoteFolder = folderBox.Text,
				};
		}

		private static int IndexOf(FtpSecurity security)
			=> security switch
			{
				FtpSecurity.ImplicitTls => ProtectionImplicit,
				FtpSecurity.None => ProtectionNone,
				_ => ProtectionExplicit,
			};

		/// <summary>The protection that the choice at an index of the list means, or <see langword="null"/> when nothing is chosen (the editor then keeps what the login has).</summary>
		private static FtpSecurity? SecurityAt(int index)
			=> index switch
			{
				ProtectionExplicit => FtpSecurity.ExplicitTls,
				ProtectionImplicit => FtpSecurity.ImplicitTls,
				ProtectionNone => FtpSecurity.None,
				_ => null,
			};

		private static void BrowseForCertificate(TextBox rootBox)
		{
			var picked = Ioc.Default.GetRequiredService<ICommonDialogService>().Open_FileOpenDialog(
				MainWindow.Instance.WindowHandle,
				false,
				[HostsText.AllFiles, "*.*"],
				Environment.SpecialFolder.UserProfile,
				out var path);

			if (picked)
				rootBox.Text = path;
		}
	}
}
