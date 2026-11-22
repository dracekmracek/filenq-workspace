// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Databases;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Remote;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Globalization;

namespace Files.App.Workspace.Hosts
{
	/// <summary>
	/// The dialog in which a PostgreSQL database of a host is added or changed: the database and the account, the server when it is not the host itself, whether the
	/// connection goes through an SSH login of the host, and the two optional entries about the certificate of the server.
	/// </summary>
	/// <remarks>
	/// The dialog only collects entries; what they mean and what is checked is <see cref="PostgreSqlEndpointEditor"/>, which has tests. There is no entry for a password: it is
	/// asked for when a connection is made and is not saved (the dialog says so), so that nothing about it can be left in the boxes of a window or in a file.
	/// </remarks>
	internal static class PostgreSqlEndpointDialog
	{
		/// <summary>Shows the dialog and returns whether a database was saved.</summary>
		/// <param name="profile">The host that the database belongs to.</param>
		/// <param name="existing">The database to change, or <see langword="null"/> to add one.</param>
		/// <param name="save">
		/// Called when the person confirms. It returns <see langword="null"/> when the database was saved, otherwise the text to show; the dialog then
		/// stays open so that the entries are not lost.
		/// </param>
		public static async Task<bool> ShowAsync(HostProfile profile, PostgreSqlEndpoint? existing, Func<PostgreSqlEndpointInput, Task<string?>> save)
		{
			var start = existing is null ? new PostgreSqlEndpointInput() : PostgreSqlEndpointInput.From(profile, existing);

			var databaseBox = new TextBox
			{
				Header = HostsText.DatabaseHeader,
				PlaceholderText = HostsText.DatabasePlaceholder,
				Text = start.Database ?? string.Empty,
				IsSpellCheckEnabled = false,
				MaxLength = ProfileLimits.MaxDatabaseNameLength,
			};

			var userBox = new TextBox
			{
				Header = HostsText.DatabaseUserHeader,
				PlaceholderText = HostsText.DatabaseUserPlaceholder,
				Text = start.UserName ?? string.Empty,
				IsSpellCheckEnabled = false,
				MaxLength = ProfileLimits.MaxUserNameLength,
			};

			var tunnelChoices = new List<PostgreSqlTunnelInput> { PostgreSqlTunnelInput.None };
			var tunnelBox = new ComboBox
			{
				Header = HostsText.DatabaseTunnelHeader,
				HorizontalAlignment = HorizontalAlignment.Stretch,
			};
			tunnelBox.Items.Add(HostsText.DatabaseDirect);

			foreach (var login in SshLogins.Of(profile))
			{
				tunnelChoices.Add(PostgreSqlTunnelInput.Through(login.Id));
				tunnelBox.Items.Add(string.Format(CultureInfo.CurrentCulture, HostsText.DatabaseThrough, SshLogins.Label(profile, login)));
			}

			// A tunnel through a login of another host cannot be chosen here, but it stays what it is unless the person chooses another way.
			if (start.Tunnel.Kind == PostgreSqlTunnelKind.Keep && existing?.Tunnel is not null)
			{
				tunnelChoices.Add(PostgreSqlTunnelInput.Keep);
				tunnelBox.Items.Add(HostsText.DatabaseThroughKept);
			}

			var selectedTunnel = tunnelChoices.IndexOf(start.Tunnel);
			tunnelBox.SelectedIndex = selectedTunnel < 0 ? 0 : selectedTunnel;

			var hostBox = new TextBox
			{
				Header = HostsText.DatabaseServerHeader,
				PlaceholderText = string.Format(CultureInfo.CurrentCulture, HostsText.DatabaseServerPlaceholder, profile.Address),
				Text = start.Host ?? string.Empty,
				IsSpellCheckEnabled = false,
				MaxLength = 255,
			};

			var portBox = new NumberBox
			{
				Header = HostsText.DatabasePortHeader,
				Minimum = 1,
				Maximum = 65535,
				Value = start.Port,
				SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden,
				HorizontalAlignment = HorizontalAlignment.Stretch,
			};

			var nameBox = new TextBox
			{
				Header = HostsText.DatabaseNameHeader,
				PlaceholderText = HostsText.DatabaseNamePlaceholder,
				Text = start.Name ?? string.Empty,
				MaxLength = ProfileLimits.MaxEndpointNameLength,
			};

			var serverNameBox = new TextBox
			{
				Header = HostsText.DatabaseServerNameHeader,
				PlaceholderText = HostsText.DatabaseServerNamePlaceholder,
				Text = start.ServerName ?? string.Empty,
				IsSpellCheckEnabled = false,
				MaxLength = 255,
			};

			var rootBox = new TextBox
			{
				Header = HostsText.DatabaseRootCertificateHeader,
				PlaceholderText = HostsText.DatabaseRootCertificatePlaceholder,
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

			var certificatePanel = new StackPanel { Spacing = 12 };
			certificatePanel.Children.Add(new TextBlock
			{
				Text = HostsText.DatabaseCertificateNote,
				TextWrapping = TextWrapping.Wrap,
				Opacity = 0.8,
			});
			certificatePanel.Children.Add(serverNameBox);
			certificatePanel.Children.Add(rootRow);

			var certificateExpander = new Expander
			{
				Header = HostsText.DatabaseCertificateHeader,
				Content = certificatePanel,
				IsExpanded = !string.IsNullOrWhiteSpace(start.ServerName) || !string.IsNullOrWhiteSpace(start.RootCertificatePath),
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
			form.Children.Add(databaseBox);
			form.Children.Add(userBox);
			form.Children.Add(tunnelBox);
			form.Children.Add(hostBox);
			form.Children.Add(portBox);
			form.Children.Add(new TextBlock
			{
				Text = $"{HostsText.DatabaseTunnelNote} {HostsText.DatabasePasswordNote}",
				TextWrapping = TextWrapping.Wrap,
				Opacity = 0.8,
			});
			form.Children.Add(nameBox);
			form.Children.Add(certificateExpander);

			var dialog = new ContentDialog
			{
				Title = existing is null ? HostsText.AddDatabaseTitle : HostsText.EditDatabaseTitle,
				Content = form,
				PrimaryButtonText = HostsText.Save,
				CloseButtonText = HostsText.Cancel,
				DefaultButton = ContentDialogButton.Primary,
			};

			dialog.Opened += (_, _) => databaseBox.Focus(FocusState.Programmatic);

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
					App.Logger.LogError(ex, "Saving a PostgreSQL database failed unexpectedly.");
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

			PostgreSqlEndpointInput Build()
				=> new()
				{
					Name = nameBox.Text,
					Host = hostBox.Text,
					Port = double.IsNaN(portBox.Value) ? 0 : (int)portBox.Value,
					UserName = userBox.Text,
					Database = databaseBox.Text,
					ServerName = serverNameBox.Text,
					RootCertificatePath = rootBox.Text,
					Tunnel = tunnelBox.SelectedIndex >= 0 && tunnelBox.SelectedIndex < tunnelChoices.Count ? tunnelChoices[tunnelBox.SelectedIndex] : PostgreSqlTunnelInput.Keep,
				};
		}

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
