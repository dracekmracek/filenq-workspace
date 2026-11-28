// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.NetworkTools.Workbench;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Files.App.Workspace.Network
{
	/// <summary>
	/// The TCP tool of the Network tab: whether a port accepts a connection, which address answered and how fast, and the greeting that a server sends first. The boxes are read by
	/// <see cref="TcpForm"/>, which refuses what is not valid with a sentence; the check is run by <see cref="NetworkToolbox"/> on a <see cref="ToolSlot"/>.
	/// </summary>
	public sealed partial class TcpToolView : UserControl, IDisposable
	{
		private readonly NetworkToolbox _toolbox = new();
		private readonly ToolSlot _slot = new(NetworkTool.Tcp);

		public TcpToolView()
		{
			InitializeComponent();

			Report.Attach(_slot);
		}

		public void Dispose()
		{
			Report.Detach();
			_slot.Dispose();
		}

		private void Box_KeyDown(object sender, KeyRoutedEventArgs e)
		{
			if (e.Key != VirtualKey.Enter)
				return;

			e.Handled = true;
			Report_RunRequested(sender, EventArgs.Empty);
		}

		private async void Report_RunRequested(object? sender, EventArgs e)
		{
			var form = new TcpForm(TargetBox.Text, SecondsBox.Text, BannerBox.IsChecked == true);

			if (!form.TryBuild(out var request, out var problem))
			{
				_slot.SetProblem(problem);
				return;
			}

			// A run that is under way is not replaced: the button is off while it runs, and Enter in a box does nothing then.
			await _slot.RunAsync(token => _toolbox.RunAsync(request, token));
		}
	}
}
