// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Databases.Export;
using FilenQ.Profiles;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Files.App.Workspace.Sql
{
	/// <summary>What the person chose in <see cref="SqlExportDialog"/>.</summary>
	/// <param name="Path">The full path of the file to write.</param>
	/// <param name="Overwrite">Whether a file that is there may be replaced. Set only when the person was told that one is there and agreed.</param>
	/// <param name="Format">How the file is written.</param>
	internal sealed record SqlExportChoice(string Path, bool Overwrite, CsvFormat Format);

	/// <summary>
	/// The dialog in which the file of an export is chosen and the CSV format is set. It only collects entries: what a name is made of, whether a path can be written and what an export does
	/// is <see cref="ExportPaths"/> and <see cref="DataExporter"/>, which have tests. A file that is there is replaced only after the person was told that it is there and agreed, and the
	/// export itself keeps it whole until the new file is complete.
	/// </summary>
	internal static class SqlExportDialog
	{
		/// <summary>Makes the dialog that chooses a folder open where it was left the last time.</summary>
		private static readonly Guid FolderPickerId = new("5b1d2c0e-6a41-4c69-9b7e-3f6a1f0f6b21");

		private static CsvFormat lastFormat = new();
		private static string? lastFolder;

		/// <summary>Shows the dialog and returns what the person chose, or <see langword="null"/> when the person gave up.</summary>
		/// <param name="source">What is exported, in a sentence.</param>
		/// <param name="suggestedName">The name that the file is offered under; see <see cref="ExportPaths"/>.</param>
		/// <param name="production">Whether the database is a production one, which the dialog says.</param>
		public static async Task<SqlExportChoice?> ShowAsync(string source, string suggestedName, bool production)
		{
			var folder = lastFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
			var format = lastFormat;

			var pathBox = new TextBox
			{
				Header = SqlTabText.ExportFileHeader,
				PlaceholderText = SqlTabText.ExportFilePlaceholder,
				Text = SystemIO.Path.Combine(folder, suggestedName),
				IsSpellCheckEnabled = false,
				MaxLength = ProfileLimits.MaxPathLength,
				HorizontalAlignment = HorizontalAlignment.Stretch,
			};

			var browseButton = new Button
			{
				Content = SqlTabText.ExportChooseFolder,
				VerticalAlignment = VerticalAlignment.Bottom,
			};

			var pathRow = new Grid { ColumnSpacing = 8 };
			pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			pathRow.Children.Add(pathBox);
			pathRow.Children.Add(browseButton);
			Grid.SetColumn(browseButton, 1);

			var delimiterBox = new ComboBox
			{
				Header = SqlTabText.ExportSeparatorHeader,
				HorizontalAlignment = HorizontalAlignment.Stretch,
			};
			delimiterBox.Items.Add(SqlTabText.ExportSeparatorComma);
			delimiterBox.Items.Add(SqlTabText.ExportSeparatorSemicolon);
			delimiterBox.Items.Add(SqlTabText.ExportSeparatorTab);
			delimiterBox.SelectedIndex = format.Delimiter switch
			{
				CsvDelimiter.Semicolon => 1,
				CsvDelimiter.Tab => 2,
				_ => 0,
			};

			var lineEndBox = new ComboBox
			{
				Header = SqlTabText.ExportLineEndHeader,
				HorizontalAlignment = HorizontalAlignment.Stretch,
			};
			lineEndBox.Items.Add(SqlTabText.ExportLineEndWindows);
			lineEndBox.Items.Add(SqlTabText.ExportLineEndUnix);
			lineEndBox.SelectedIndex = format.LineEnding is CsvLineEnding.Lf ? 1 : 0;

			var choices = new Grid { ColumnSpacing = 12 };
			choices.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			choices.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			choices.Children.Add(delimiterBox);
			choices.Children.Add(lineEndBox);
			Grid.SetColumn(lineEndBox, 1);

			var headerBox = new CheckBox { Content = SqlTabText.ExportHeaderRow, IsChecked = format.IncludeHeader };
			var markBox = new CheckBox { Content = SqlTabText.ExportByteOrderMark, IsChecked = format.ByteOrderMark };
			var guardBox = new CheckBox { Content = SqlTabText.ExportGuard, IsChecked = format.GuardFormulas };

			var replaceBox = new CheckBox
			{
				Content = SqlTabText.ExportReplace,
				Visibility = Visibility.Collapsed,
			};

			var existsBar = new InfoBar
			{
				Severity = InfoBarSeverity.Warning,
				Message = SqlTabText.ExportExists,
				IsClosable = false,
				IsOpen = false,
			};

			var errorBar = new InfoBar
			{
				Severity = InfoBarSeverity.Error,
				IsClosable = false,
				IsOpen = false,
			};

			// What the person was told about a file that is there belongs to the path that it was told about.
			pathBox.TextChanged += (_, _) =>
			{
				errorBar.IsOpen = false;
				existsBar.IsOpen = false;
				replaceBox.IsChecked = false;
				replaceBox.Visibility = Visibility.Collapsed;
			};

			browseButton.Click += (_, _) =>
			{
				var picked = Ioc.Default.GetRequiredService<ICommonDialogService>().Open_FileOpenDialog(
					MainWindow.Instance.WindowHandle,
					true,
					[],
					Environment.SpecialFolder.MyDocuments,
					out var chosenFolder,
					FolderPickerId);

				if (!picked || string.IsNullOrWhiteSpace(chosenFolder))
					return;

				// The name that was typed or suggested stays; only the folder changes.
				var typed = ExportPaths.Clean(pathBox.Text);
				var name = typed.Length > 0 ? SystemIO.Path.GetFileName(typed) : string.Empty;

				pathBox.Text = SystemIO.Path.Combine(chosenFolder, name.Length > 0 ? name : suggestedName);
			};

			var form = new StackPanel { Spacing = 12, MinWidth = 440 };

			form.Children.Add(errorBar);
			form.Children.Add(new TextBlock { Text = source, TextWrapping = TextWrapping.Wrap });

			if (production)
			{
				form.Children.Add(new InfoBar
				{
					Severity = InfoBarSeverity.Warning,
					Message = SqlTabText.ExportProductionNote,
					IsClosable = false,
					IsOpen = true,
				});
			}

			form.Children.Add(pathRow);
			form.Children.Add(existsBar);
			form.Children.Add(replaceBox);
			form.Children.Add(choices);
			form.Children.Add(headerBox);
			form.Children.Add(markBox);
			form.Children.Add(new TextBlock
			{
				Text = SqlTabText.ExportByteOrderMarkNote,
				TextWrapping = TextWrapping.Wrap,
				Opacity = 0.8,
			});
			form.Children.Add(guardBox);
			form.Children.Add(new TextBlock
			{
				Text = SqlTabText.ExportGuardNote,
				TextWrapping = TextWrapping.Wrap,
				Opacity = 0.8,
			});

			var dialog = new ContentDialog
			{
				Title = SqlTabText.ExportTitle,
				Content = new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
				PrimaryButtonText = SqlTabText.ExportStart,
				CloseButtonText = SqlTabText.Cancel,
				DefaultButton = ContentDialogButton.Primary,
			};

			dialog.Opened += (_, _) => pathBox.Focus(FocusState.Programmatic);

			SqlExportChoice? choice = null;
			var checking = false;

			dialog.PrimaryButtonClick += async (_, args) =>
			{
				if (checking)
				{
					args.Cancel = true;
					return;
				}

				checking = true;
				var deferral = args.GetDeferral();

				try
				{
					var path = ExportPaths.Clean(pathBox.Text);

					if (path.Length is 0)
					{
						Reject(SqlTabText.ExportPathEmpty);
						return;
					}

					if (!SystemIO.Path.IsPathFullyQualified(path))
					{
						Reject(SqlTabText.ExportPathNotFull);
						return;
					}

					var replace = replaceBox.IsChecked is true;

					// A file that is there is not replaced before the person said so; the check is made off the thread of the window because the folder can be on a network share.
					if (!replace && await Task.Run(() => SystemIO.File.Exists(path)))
					{
						existsBar.IsOpen = true;
						replaceBox.Visibility = Visibility.Visible;
						args.Cancel = true;
						return;
					}

					var chosen = new CsvFormat
					{
						Delimiter = delimiterBox.SelectedIndex switch
						{
							1 => CsvDelimiter.Semicolon,
							2 => CsvDelimiter.Tab,
							_ => CsvDelimiter.Comma,
						},
						LineEnding = lineEndBox.SelectedIndex is 1 ? CsvLineEnding.Lf : CsvLineEnding.CrLf,
						IncludeHeader = headerBox.IsChecked is true,
						ByteOrderMark = markBox.IsChecked is true,
						GuardFormulas = guardBox.IsChecked is true,
					};

					choice = new SqlExportChoice(path, replace, chosen);
					lastFormat = chosen;
					lastFolder = SystemIO.Path.GetDirectoryName(path) is { Length: > 0 } directory ? directory : lastFolder;
				}
				catch (Exception ex)
				{
					// What the person entered is not lost to a failure of the dialog; the exception is logged without it.
					App.Logger.LogError(ex, "The dialog of an export failed unexpectedly.");
					Reject(SqlTabText.ExportDialogFailed);
				}
				finally
				{
					checking = false;
					deferral.Complete();
				}

				void Reject(string message)
				{
					errorBar.Message = message;
					errorBar.IsOpen = true;
					args.Cancel = true;
				}
			};

			await dialog.TryShowAsync();

			return choice;
		}
	}
}
