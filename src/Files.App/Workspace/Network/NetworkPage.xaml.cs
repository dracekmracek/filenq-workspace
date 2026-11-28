// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace Files.App.Workspace.Network
{
	/// <summary>
	/// The Network tab: four tools that answer the questions of a person who administers servers before a session is opened (does the port answer, is the certificate good, what does the web server
	/// say, what does the name server say). Each check is one request that the person starts; nothing is saved, so a tab that is restored is empty. The tab is not an explorer shell, so it is
	/// registered in <see cref="NonShellTabKinds"/>, which is how the tab strip and the session restore know how to create it again.
	/// </summary>
	public sealed partial class NetworkPage : Page, ITabBarItemContent
	{
		private readonly bool _ready;

		public NetworkPage()
		{
			InitializeComponent();

			// The selector raises its event while the page is being built, before the four views exist; the XAML already shows the first one.
			_ready = true;
		}

		/// <inheritdoc/>
		public bool IsCurrentInstance { get; set; }

		/// <inheritdoc/>
		public TabBarItemParameter? TabBarItemParameter { get; } = new() { InitialPageType = typeof(NetworkPage) };

		/// <inheritdoc/>
		/// <remarks>This tab never navigates to another place, so it has nothing to report.</remarks>
		public event EventHandler<TabBarItemParameter>? ContentChanged
		{
			add { }
			remove { }
		}

		/// <inheritdoc/>
		/// <remarks>Nothing can be dropped onto this tab; the tab item does not allow drops either (see <see cref="NonShellTabKinds.AddTab"/>).</remarks>
		public Task TabItemDragOver(object sender, DragEventArgs e)
		{
			e.AcceptedOperation = DataPackageOperation.None;
			return Task.CompletedTask;
		}

		/// <inheritdoc/>
		public Task TabItemDrop(object sender, DragEventArgs e)
			=> Task.CompletedTask;

		/// <summary>Stops the checks that are running: a tab that is closed leaves no connection behind.</summary>
		public void Dispose()
		{
			TcpView.Dispose();
			TlsView.Dispose();
			HttpView.Dispose();
			DnsView.Dispose();
		}

		private void ToolSelector_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
		{
			if (!_ready)
				return;

			var selected = sender.SelectedItem;

			TcpView.Visibility = selected == TcpItem ? Visibility.Visible : Visibility.Collapsed;
			TlsView.Visibility = selected == TlsItem ? Visibility.Visible : Visibility.Collapsed;
			HttpView.Visibility = selected == HttpItem ? Visibility.Visible : Visibility.Collapsed;
			DnsView.Visibility = selected == DnsItem ? Visibility.Visible : Visibility.Collapsed;
		}
	}
}
