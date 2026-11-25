// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote;
using FilenQ.Remote.Transfers;
using FilenQ.RemoteFiles;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Globalization;

namespace Files.App.Workspace.Transfers
{
	/// <summary>
	/// The dialog that lists what a transfer of a folder did not move: the entries that failed, each with what went wrong, and the entries that were left out, each with why. The transfer keeps the first
	/// thousand of each; the dialog shows fewer, because every line is a control of the window.
	/// </summary>
	internal static class TransferDetailsDialog
	{
		/// <summary>The most entries of one kind that the dialog lists.</summary>
		private const int MaxShown = 200;

		public static async Task ShowAsync(TransferSnapshot snapshot)
		{
			if (snapshot.Outcome is not { } outcome)
				return;

			var list = new StackPanel { Spacing = 8, MinWidth = 480 };

			if (outcome.FailuresTotal > 0)
			{
				list.Children.Add(Header(string.Format(CultureInfo.CurrentCulture, TransfersText.DetailsFailedHeader, outcome.FailuresTotal)));

				foreach (var failure in outcome.Failures.Take(MaxShown))
					list.Children.Add(Entry(failure.Path, RemoteFailureDescription.DescribeTransfer(failure.Error).Title));

				AddRemainder(list, outcome.FailuresTotal, Math.Min(outcome.Failures.Count, MaxShown));
			}

			if (outcome.SkippedTotal > 0)
			{
				list.Children.Add(Header(string.Format(CultureInfo.CurrentCulture, TransfersText.DetailsSkippedHeader, outcome.SkippedTotal)));

				foreach (var skipped in outcome.Skipped.Take(MaxShown))
					list.Children.Add(Entry(skipped.Path, DescribeSkip(skipped.Reason)));

				AddRemainder(list, outcome.SkippedTotal, Math.Min(outcome.Skipped.Count, MaxShown));
			}

			var dialog = new ContentDialog
			{
				Title = string.Format(CultureInfo.CurrentCulture, TransfersText.DetailsTitle, snapshot.Request.Name),
				Content = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 480 },
				CloseButtonText = TransfersText.Close,
				DefaultButton = ContentDialogButton.Close,
			};

			await dialog.TryShowAsync();
		}

		private static string DescribeSkip(RemoteSkipReason reason)
			=> reason switch
			{
				RemoteSkipReason.SymbolicLink => TransfersText.SkippedSymbolicLink,
				RemoteSkipReason.SpecialFile => TransfersText.SkippedSpecialFile,
				RemoteSkipReason.ExistingFile => TransfersText.SkippedExistingFile,
				_ => string.Empty,
			};

		private static void AddRemainder(StackPanel list, int total, int shown)
		{
			if (total > shown)
				list.Children.Add(new TextBlock { Text = string.Format(CultureInfo.CurrentCulture, TransfersText.DetailsMore, total - shown), Opacity = 0.8, TextWrapping = TextWrapping.Wrap });
		}

		private static TextBlock Header(string text)
			=> new() { Text = text, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 0) };

		private static StackPanel Entry(string path, string reason)
		{
			var entry = new StackPanel { Spacing = 0 };

			entry.Children.Add(new TextBlock { Text = path, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.WrapWholeWords });
			entry.Children.Add(new TextBlock { Text = reason, Opacity = 0.8, TextWrapping = TextWrapping.Wrap });

			return entry;
		}
	}
}
