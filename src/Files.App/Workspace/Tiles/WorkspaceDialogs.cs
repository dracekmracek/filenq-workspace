// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Workspace.Controller;
using FilenQ.Workspace.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Files.App.Workspace.Tiles
{
	/// <summary>The dialogs of a workspace that ask for something. What only needs a yes or a no is asked with the standard dialog of the application.</summary>
	internal static class WorkspaceDialogs
	{
		/// <summary>Asks for the name of a workspace.</summary>
		/// <param name="title">The title of the dialog.</param>
		/// <param name="header">The label of the field.</param>
		/// <param name="primary">The text of the button that accepts the name.</param>
		/// <param name="initial">The name that the field starts with.</param>
		/// <param name="note">A line under the field, or null for none.</param>
		/// <returns>The name, cleaned the way the controller keeps it; null when the person canceled.</returns>
		public static async Task<string?> AskNameAsync(string title, string header, string primary, string initial, string? note)
		{
			var box = new TextBox
			{
				Header = header,
				Text = initial,
				MaxLength = WorkspaceLimits.MaxNameLength,
				MinWidth = 280,
			};

			var form = new StackPanel { Spacing = 8 };
			form.Children.Add(box);

			if (!string.IsNullOrWhiteSpace(note))
			{
				form.Children.Add(new TextBlock
				{
					Text = note,
					Opacity = 0.8,
					TextWrapping = TextWrapping.Wrap,
				});
			}

			var dialog = new ContentDialog
			{
				Title = title,
				Content = form,
				PrimaryButtonText = primary,
				CloseButtonText = WorkspaceText.Cancel,
				DefaultButton = ContentDialogButton.Primary,
				IsPrimaryButtonEnabled = WorkspaceNames.TryClean(initial, out _),
			};

			// A name of nothing is not offered: the button waits for something to be typed.
			box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = WorkspaceNames.TryClean(box.Text, out _);
			dialog.Opened += (_, _) =>
			{
				box.Focus(FocusState.Programmatic);
				box.SelectAll();
			};

			var result = await dialog.TryShowAsync();

			return result == ContentDialogResult.Primary && WorkspaceNames.TryClean(box.Text, out var name) ? name : null;
		}
	}
}
