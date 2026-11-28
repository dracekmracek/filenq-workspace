// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.NetworkTools.Workbench;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Files.App.Workspace.Network
{
	/// <summary>
	/// The HTTP tool of the Network tab: one request and its answer, redirects included, with the time of every step and the certificate of a secure connection. The boxes are read by
	/// <see cref="HttpForm"/>, which refuses what is not valid with a sentence; the request is sent by <see cref="NetworkToolbox"/> on a <see cref="ToolSlot"/>. What a person types as a header is
	/// sent as it is and is held by the box alone: nothing is saved, and the copy of a report replaces the values of headers that may be secrets.
	/// </summary>
	public sealed partial class HttpToolView : UserControl, IDisposable
	{
		private readonly NetworkToolbox _toolbox = new();
		private readonly ToolSlot _slot = new(NetworkTool.Http);

		public HttpToolView()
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
			var method = MethodBox.SelectedItem is ComboBoxItem { Content: string name } ? name : "GET";

			var form = new HttpForm(
				UrlBox.Text,
				method,
				HeadersBox.Text,
				BodyBox.Text,
				RedirectsBox.Text,
				TimeoutBox.Text,
				BodyKiBBox.Text,
				LocalRedirectsBox.IsChecked == true,
				PinBox.Text);

			if (!form.TryBuild(out var request, out var problem))
			{
				_slot.SetProblem(problem);
				return;
			}

			await _slot.RunAsync(token => _toolbox.RunAsync(request, token));
		}
	}
}
