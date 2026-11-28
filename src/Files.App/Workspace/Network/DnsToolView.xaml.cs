// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.NetworkTools.Dns;
using FilenQ.NetworkTools.Workbench;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Files.App.Workspace.Network
{
	/// <summary>
	/// The DNS tool of the Network tab: one question to a name server, with the answer in the words of <c>dig</c>, and the exchanges that it took. The boxes are read by
	/// <see cref="DnsForm"/>, which refuses what is not valid with a sentence; the question is asked by <see cref="NetworkToolbox"/> on a <see cref="ToolSlot"/>.
	/// </summary>
	public sealed partial class DnsToolView : UserControl, IDisposable
	{
		private readonly NetworkToolbox _toolbox = new();
		private readonly ToolSlot _slot = new(NetworkTool.Dns);

		public DnsToolView()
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
			// The items of the box are in the order of the enumeration, but the choice is spelled out so that a new item cannot change what an old one means.
			var mode = ModeBox.SelectedIndex switch
			{
				1 => DnsTransportMode.UdpOnly,
				2 => DnsTransportMode.TcpOnly,
				_ => DnsTransportMode.UdpThenTcp,
			};

			var form = new DnsForm(NameBox.Text, TypeBox.Text, ServerBox.Text, mode, RecursionBox.IsChecked == true, DnssecBox.IsChecked == true);

			if (!form.TryBuild(out var request, out var problem))
			{
				_slot.SetProblem(problem);
				return;
			}

			await _slot.RunAsync(token => _toolbox.RunAsync(request, token));
		}
	}
}
