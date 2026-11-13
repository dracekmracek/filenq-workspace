// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Collections.Immutable;

namespace Files.App.Workspace.Hosts
{
	/// <summary>
	/// The dialog in which the properties of a host itself are entered: name, address, environment, labels, notes and the local folder.
	/// The connections of a host (SFTP, terminal, remote desktop, databases) are not edited here; a host keeps the ones it has.
	/// </summary>
	internal static class HostEditorDialog
	{
		/// <summary>The order of the environment list; the index of the selected entry is the index in this array.</summary>
		private static readonly HostEnvironment[] EnvironmentOrder =
		[
			HostEnvironment.Unspecified,
			HostEnvironment.Development,
			HostEnvironment.Test,
			HostEnvironment.Production,
		];

		private const int MaxAddressLength = 255;

		/// <summary>
		/// Shows the editor and returns whether a host was saved.
		/// </summary>
		/// <param name="existing">The host to change, or <see langword="null"/> to add a new one.</param>
		/// <param name="save">
		/// Called when the user confirms. It returns <see langword="null"/> when the host was saved, otherwise the text to show; the dialog
		/// then stays open so that the entries are not lost.
		/// </param>
		public static async Task<bool> ShowAsync(HostProfile? existing, Func<HostProfile, Task<string?>> save)
		{
			var nameBox = new TextBox
			{
				Header = HostsText.NameHeader,
				PlaceholderText = HostsText.NamePlaceholder,
				Text = existing?.Name ?? string.Empty,
				MaxLength = ProfileLimits.MaxNameLength,
			};

			var addressBox = new TextBox
			{
				Header = HostsText.AddressHeader,
				PlaceholderText = HostsText.AddressPlaceholder,
				Text = existing?.Address ?? string.Empty,
				MaxLength = MaxAddressLength,
			};

			var environmentBox = new ComboBox
			{
				Header = HostsText.EnvironmentHeader,
				HorizontalAlignment = HorizontalAlignment.Stretch,
			};
			environmentBox.Items.Add(HostsText.EnvironmentUnspecified);
			environmentBox.Items.Add(HostsText.EnvironmentDevelopment);
			environmentBox.Items.Add(HostsText.EnvironmentTest);
			environmentBox.Items.Add(HostsText.EnvironmentProduction);
			environmentBox.SelectedIndex = Math.Max(0, Array.IndexOf(EnvironmentOrder, existing?.Environment ?? HostEnvironment.Unspecified));

			var labelsBox = new TextBox
			{
				Header = HostsText.LabelsHeader,
				PlaceholderText = HostsText.LabelsPlaceholder,
				Text = existing is null || existing.Labels.IsDefaultOrEmpty ? string.Empty : string.Join(", ", existing.Labels),
			};

			var folderBox = new TextBox
			{
				Header = HostsText.FolderHeader,
				PlaceholderText = HostsText.FolderPlaceholder,
				Text = existing?.DefaultLocalFolder ?? string.Empty,
				MaxLength = ProfileLimits.MaxPathLength,
			};

			var notesBox = new TextBox
			{
				Header = HostsText.NotesHeader,
				Text = existing?.Notes ?? string.Empty,
				AcceptsReturn = true,
				TextWrapping = TextWrapping.Wrap,
				MinHeight = 80,
				MaxHeight = 160,
				MaxLength = ProfileLimits.MaxNotesLength,
			};

			var errorBar = new InfoBar
			{
				Severity = InfoBarSeverity.Error,
				IsClosable = false,
				IsOpen = false,
			};

			var form = new StackPanel { Spacing = 12 };
			form.Children.Add(errorBar);
			form.Children.Add(nameBox);
			form.Children.Add(addressBox);
			form.Children.Add(environmentBox);
			form.Children.Add(labelsBox);
			form.Children.Add(folderBox);
			form.Children.Add(notesBox);

			var dialog = new ContentDialog
			{
				Title = existing is null ? HostsText.AddHost : HostsText.EditHost,
				Content = form,
				PrimaryButtonText = HostsText.Save,
				CloseButtonText = HostsText.Cancel,
				DefaultButton = ContentDialogButton.Primary,
			};

			dialog.Opened += (_, _) => nameBox.Focus(FocusState.Programmatic);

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
					// An entry that the dialog is meant to keep must not be lost to a crash of the window.
					App.Logger.LogError(ex, "Saving a host failed unexpectedly.");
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

			HostProfile Build()
			{
				var environment = EnvironmentOrder[Math.Clamp(environmentBox.SelectedIndex, 0, EnvironmentOrder.Length - 1)];
				ImmutableArray<string> labels = [.. labelsBox.Text.Split([',', ';', '\n', '\r'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];

				// The text is trimmed, emptied and made canonical by the store, which is the one place that knows the rules.
				return existing is null
					? new HostProfile
					{
						Id = HostProfile.NewId(),
						Name = nameBox.Text,
						Address = addressBox.Text,
						Environment = environment,
						Labels = labels,
						Notes = notesBox.Text,
						DefaultLocalFolder = folderBox.Text,
					}
					: existing with
					{
						Name = nameBox.Text,
						Address = addressBox.Text,
						Environment = environment,
						Labels = labels,
						Notes = notesBox.Text,
						DefaultLocalFolder = folderBox.Text,
					};
			}
		}
	}
}
