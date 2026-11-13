// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Globalization;
using Windows.ApplicationModel.DataTransfer;

namespace Files.App.Workspace.Hosts
{
	/// <summary>
	/// The Hosts tab: the hosts that the user saved, which every later connection (files, terminal, desktop, database) is attached to.
	/// It is not an explorer shell, so it is registered in <see cref="NonShellTabKinds"/>, which is how the tab strip and the session
	/// restore know how to create it again.
	/// </summary>
	public sealed partial class HostsPage : Page, ITabBarItemContent
	{
		internal HostsViewModel ViewModel { get; }

		public HostsPage()
		{
			ViewModel = new HostsViewModel(HostProfileStore.Instance, DispatcherQueue);
			ViewModel.EditRequested += ViewModel_EditRequested;
			ViewModel.RemoveRequested += ViewModel_RemoveRequested;

			InitializeComponent();
		}

		/// <inheritdoc/>
		public bool IsCurrentInstance { get; set; }

		/// <inheritdoc/>
		public TabBarItemParameter? TabBarItemParameter { get; } = new() { InitialPageType = typeof(HostsPage) };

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
			ViewModel.EditRequested -= ViewModel_EditRequested;
			ViewModel.RemoveRequested -= ViewModel_RemoveRequested;
			ViewModel.Dispose();
		}

		private async void Page_Loaded(object sender, RoutedEventArgs e)
		{
			await SafetyExtensions.IgnoreExceptions(() => ViewModel.AttachAsync(), App.Logger);
		}

		private void Page_Unloaded(object sender, RoutedEventArgs e)
		{
			ViewModel.Detach();
		}

		private async void AddHost_Click(object sender, RoutedEventArgs e)
		{
			await SafetyExtensions.IgnoreExceptions(() => EditAsync(null), App.Logger);
		}

		private async void ViewModel_EditRequested(object? sender, HostProfile profile)
		{
			await SafetyExtensions.IgnoreExceptions(() => EditAsync(profile), App.Logger);
		}

		private async void ViewModel_RemoveRequested(object? sender, HostProfile profile)
		{
			await SafetyExtensions.IgnoreExceptions(() => RemoveAsync(profile), App.Logger);
		}

		private async void RestoreBackup_Click(object sender, RoutedEventArgs e)
		{
			await SafetyExtensions.IgnoreExceptions(
				() => ConfirmAndChangeAsync(HostsText.RestoreBackupTitle, HostsText.RestoreBackupMessage, HostsText.RestoreBackup, ViewModel.RestoreBackupAsync),
				App.Logger);
		}

		private async void StartFresh_Click(object sender, RoutedEventArgs e)
		{
			await SafetyExtensions.IgnoreExceptions(
				() => ConfirmAndChangeAsync(HostsText.StartFreshTitle, HostsText.StartFreshMessage, HostsText.StartFresh, ViewModel.StartFreshAsync),
				App.Logger);
		}

		private Task EditAsync(HostProfile? existing)
			=> HostEditorDialog.ShowAsync(existing, profile => ViewModel.SaveAsync(profile, isNew: existing is null));

		private async Task RemoveAsync(HostProfile profile)
		{
			var confirmed = await DialogDisplayHelper.ShowDialogAsync(
				HostsText.RemoveTitle,
				string.Format(CultureInfo.CurrentCulture, HostsText.RemoveMessage, profile.Name),
				HostsText.Remove,
				HostsText.Cancel);

			if (!confirmed)
				return;

			var problem = await ViewModel.RemoveAsync(profile);
			if (problem is not null)
				await DialogDisplayHelper.ShowDialogAsync(HostsText.RemoveFailedTitle, problem);
		}

		private static async Task ConfirmAndChangeAsync(string title, string message, string confirmText, Func<Task<string?>> change)
		{
			if (!await DialogDisplayHelper.ShowDialogAsync(title, message, confirmText, HostsText.Cancel))
				return;

			var problem = await change();
			if (problem is not null)
				await DialogDisplayHelper.ShowDialogAsync(HostsText.ActionFailedTitle, problem);
		}
	}
}
