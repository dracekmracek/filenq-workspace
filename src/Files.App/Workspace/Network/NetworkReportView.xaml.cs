// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.NetworkTools.Workbench;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace Files.App.Workspace.Network
{
	/// <summary>
	/// The part of a tool of the Network tab that is the same for all four: the buttons that run, stop and copy, the sentence that says what the result means, and the report. It shows what a
	/// <see cref="ToolSlot"/> holds and follows it; whether a run may start, what a stopped or late run leaves behind and what the text of a report is are decided by <see cref="ToolSlot"/> and
	/// <see cref="ToolReport"/>, which have tests. This control only draws them.
	/// </summary>
	public sealed partial class NetworkReportView : UserControl
	{
		private ToolSlot? _slot;

		public NetworkReportView()
		{
			InitializeComponent();
		}

		/// <summary>Raised when the person asks for the check to run; the page of the tool reads its boxes and starts the run on the slot.</summary>
		public event EventHandler? RunRequested;

		/// <summary>Shows what <paramref name="slot"/> holds, now and whenever it changes. Called once, by the page of the tool.</summary>
		internal void Attach(ToolSlot slot)
		{
			Detach();

			_slot = slot;
			slot.Changed += Slot_Changed;

			Refresh();
		}

		/// <summary>Stops following the slot. The slot itself belongs to the page of the tool.</summary>
		internal void Detach()
		{
			if (_slot is { } slot)
				slot.Changed -= Slot_Changed;

			_slot = null;
		}

		private void Slot_Changed(object? sender, EventArgs e)
		{
			// RunAsync raises Changed where its caller continues (the window's thread); SetProblem and Cancel raise it on the thread that called them.
			if (DispatcherQueue.HasThreadAccess)
				Refresh();
			else
				DispatcherQueue.TryEnqueue(Refresh);
		}

		private void Refresh()
		{
			if (_slot is not { } slot)
				return;

			var running = slot.IsRunning;
			var report = slot.Report;
			var brushes = ResolveBrushes();

			RunButton.IsEnabled = !running;
			StopButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
			Progress.IsActive = running;
			Progress.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
			CopyButton.IsEnabled = report is not null;
			CopyStatus.Text = string.Empty;

			if (report is not null)
			{
				Headline.Severity = SeverityOf(report.Severity);
				Headline.Message = report.Headline;
				Headline.IsOpen = true;
				NetworkReportText.Fill(ReportText, report, brushes);
			}
			else if (slot.Problem is { } problem)
			{
				// A form that is not valid, a check that was stopped or that failed: what to change or what happened, and no facts.
				Headline.Severity = InfoBarSeverity.Warning;
				Headline.Message = problem;
				Headline.IsOpen = true;
				NetworkReportText.Clear(ReportText);
			}
			else
			{
				Headline.IsOpen = false;
				NetworkReportText.FillWithHint(ReportText, running ? NetworkText.Running : NetworkText.NoReport, brushes);
			}
		}

		[WinRT.DynamicWindowsRuntimeCast(typeof(Brush))]
		private NetworkReportText.Brushes ResolveBrushes()
			=> new((Brush)Resources["GoodBrush"], (Brush)Resources["WarningBrush"], (Brush)Resources["BadBrush"], (Brush)Resources["HintBrush"]);

		private static InfoBarSeverity SeverityOf(ReportSeverity severity)
			=> severity switch
			{
				ReportSeverity.Good => InfoBarSeverity.Success,
				ReportSeverity.Warning => InfoBarSeverity.Warning,
				ReportSeverity.Bad => InfoBarSeverity.Error,
				_ => InfoBarSeverity.Informational,
			};

		private void RunButton_Click(object sender, RoutedEventArgs e)
			=> RunRequested?.Invoke(this, EventArgs.Empty);

		private void StopButton_Click(object sender, RoutedEventArgs e)
			=> _slot?.Cancel();

		/// <summary>
		/// Puts the copy of the report on the clipboard: the values that may be secrets are replaced and the body of an answer is left out (see <see cref="ToolReport.ToCopyText"/>). The text is
		/// kept out of the clipboard history and is not synchronized to the person's other devices.
		/// </summary>
		private void CopyButton_Click(object sender, RoutedEventArgs e)
		{
			if (_slot?.Report is not { } report)
				return;

			try
			{
				var data = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
				data.SetText(report.ToCopyText());
				Clipboard.SetContentWithOptions(data, new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false });

				CopyStatus.Text = NetworkText.Copied;
			}
			catch (Exception ex)
			{
				// The clipboard can be held by another program for a moment.
				App.Logger.LogWarning("A network report could not be put on the clipboard: {Type}.", ex.GetType().Name);
				CopyStatus.Text = NetworkText.CopyFailed;
			}
		}
	}
}
