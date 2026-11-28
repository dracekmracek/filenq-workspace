// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.NetworkTools.Tls;
using FilenQ.NetworkTools.Workbench;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Files.App.Workspace.Network
{
	/// <summary>
	/// The TLS tool of the Network tab: the handshake with a server and the certificates that it presents, judged by the rules that FilenQ applies to every server it connects to. The boxes are
	/// read by <see cref="TlsForm"/>, which refuses what is not valid with a sentence; the inspection is run by <see cref="NetworkToolbox"/> on a <see cref="ToolSlot"/>.
	/// </summary>
	public sealed partial class TlsToolView : UserControl, IDisposable
	{
		private readonly NetworkToolbox _toolbox = new();
		private readonly ToolSlot _slot = new(NetworkTool.Tls);

		public TlsToolView()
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
			var protocols = ProtocolsBox.SelectedIndex switch
			{
				1 => TlsProtocolSelection.Tls12,
				2 => TlsProtocolSelection.Tls13,
				_ => TlsProtocolSelection.Modern,
			};

			var form = new TlsForm(TargetBox.Text, ServerNameBox.Text, protocols, AlpnBox.Text, PinBox.Text);

			if (!form.TryBuild(out var request, out var problem))
			{
				_slot.SetProblem(problem);
				return;
			}

			await _slot.RunAsync(token => _toolbox.RunAsync(request, token));
		}
	}
}
