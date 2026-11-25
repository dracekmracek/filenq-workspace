// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote.Transfers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace Files.App.Workspace.Transfers
{
	/// <summary>
	/// The Transfers tab: the downloads and uploads between this computer and servers, which run on sessions of their own while the folders of the same servers stay usable. It is not an explorer shell, so it
	/// is registered in <see cref="NonShellTabKinds"/>, which is how the tab strip and the session restore know how to create it again. The list is not saved: a tab that is restored shows what is under
	/// way in this run of the program.
	/// </summary>
	public sealed partial class TransfersPage : Page, ITabBarItemContent
	{
		internal TransfersViewModel ViewModel { get; }

		public TransfersPage()
		{
			ViewModel = new TransfersViewModel(TransferService.Manager, DispatcherQueue);
			ViewModel.DetailsRequested += ViewModel_DetailsRequested;

			InitializeComponent();
		}

		/// <inheritdoc/>
		public bool IsCurrentInstance { get; set; }

		/// <inheritdoc/>
		public TabBarItemParameter? TabBarItemParameter { get; } = new() { InitialPageType = typeof(TransfersPage) };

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

		public void Dispose()
		{
			ViewModel.DetailsRequested -= ViewModel_DetailsRequested;
			ViewModel.Dispose();
		}

		private void Page_Loaded(object sender, RoutedEventArgs e)
		{
			ViewModel.Attach();
		}

		private void Page_Unloaded(object sender, RoutedEventArgs e)
		{
			ViewModel.Detach();
		}

		private async void ViewModel_DetailsRequested(object? sender, TransferSnapshot snapshot)
		{
			await SafetyExtensions.IgnoreExceptions(() => TransferDetailsDialog.ShowAsync(snapshot), App.Logger);
		}
	}
}
