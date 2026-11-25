// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Databases;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Remote;
using FilenQ.Terminal;
using Files.App.Workspace.Sql;
using Files.App.Workspace.Terminal;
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
			ViewModel = new HostsViewModel(HostProfileStore.Instance, HostProfileStore.Secrets, DispatcherQueue);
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

		private async void ImportHosts_Click(object sender, RoutedEventArgs e)
		{
			await SafetyExtensions.IgnoreExceptions(() => HostImportDialog.ShowAsync(ViewModel), App.Logger);
		}

		private async void LocalTerminal_Click(object sender, RoutedEventArgs e)
		{
			await SafetyExtensions.IgnoreExceptions(() => OpenLocalTerminalAsync(LocalTerminalButton), App.Logger);
		}

		/// <summary>Opens a shell of this computer in a terminal tab: the only one that is installed, or the one that is picked from a menu.</summary>
		private static async Task OpenLocalTerminalAsync(FrameworkElement anchor)
		{
			// The catalog looks at a few files in their usual places, so it is not asked on the UI thread.
			var shells = await Task.Run(LocalShellCatalog.Discover);

			switch (shells.Length)
			{
				case 0:
					await DialogDisplayHelper.ShowDialogAsync(HostsText.NoLocalShellTitle, HostsText.NoLocalShellMessage);
					break;
				case 1:
					TerminalTabs.OpenLocal(shells[0]);
					break;
				default:
					var menu = new MenuFlyout();
					foreach (var shell in shells)
						menu.Items.Add(CreateItem(shell.Name, () =>
						{
							TerminalTabs.OpenLocal(shell);

							return Task.CompletedTask;
						}));

					menu.ShowAt(anchor);
					break;
			}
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

		private async void OpenFiles_Click(object sender, RoutedEventArgs e)
		{
			if (sender is FrameworkElement { Tag: HostProfile profile } anchor)
				await SafetyExtensions.IgnoreExceptions(() => ChooseFilesAsync(profile, anchor), App.Logger);
		}

		private async void OpenTerminal_Click(object sender, RoutedEventArgs e)
		{
			if (sender is FrameworkElement { Tag: HostProfile profile } anchor)
				await SafetyExtensions.IgnoreExceptions(() => ChooseLoginAsync(profile, anchor, OpenTerminal), App.Logger);
		}

		private async void OpenSql_Click(object sender, RoutedEventArgs e)
		{
			if (sender is FrameworkElement { Tag: HostProfile profile } anchor)
				await SafetyExtensions.IgnoreExceptions(() => ChooseDatabaseAsync(profile, anchor, OpenSql), App.Logger);
		}

		private void Logins_Click(object sender, RoutedEventArgs e)
		{
			if (sender is FrameworkElement { Tag: HostProfile profile } anchor)
				ShowLoginsMenu(profile, anchor);
		}

		private void Databases_Click(object sender, RoutedEventArgs e)
		{
			if (sender is FrameworkElement { Tag: HostProfile profile } anchor)
				ShowDatabasesMenu(profile, anchor);
		}

		/// <summary>
		/// Opens the files of a host: on the only login that can show them (an SSH login over SFTP, or an FTP login), or on the one that is picked from a menu. A host without
		/// such a login gets one made first (a menu asks which kind), and the files are opened on it when it was saved.
		/// </summary>
		private async Task ChooseFilesAsync(HostProfile profile, FrameworkElement anchor)
		{
			var sshLogins = SshLogins.Of(profile);
			var ftpLogins = FtpLogins.Of(profile);

			if (sshLogins.IsEmpty && ftpLogins.IsEmpty)
			{
				// There is nothing to open yet: the kind of login is chosen and the login is made first, and the files are opened when it was saved.
				var kinds = new MenuFlyout();

				var addSsh = CreateItem(HostsText.AddSshLoginAndOpen, async () =>
				{
					var added = await EditLoginAsync(profile, existing: null);
					if (added is not null)
						await OpenAsync(added.Profile, added.Login);
				});
				addSsh.IsEnabled = ViewModel.CanChange;
				kinds.Items.Add(addSsh);

				var addFtp = CreateItem(HostsText.AddFtpLoginAndOpen, async () =>
				{
					var added = await EditFtpLoginAsync(profile, existing: null);
					if (added is not null)
						await OpenAsync(added.Profile, added.Login);
				});
				addFtp.IsEnabled = ViewModel.CanChange;
				kinds.Items.Add(addFtp);

				kinds.ShowAt(anchor);
				return;
			}

			// An SSH login that needs a way to sign in that this version has no code for cannot show files; an FTP login always can.
			var choices = new List<(string Label, Func<Task> Open)>();

			foreach (var login in sshLogins.Where(login => SshLogins.LimitOf(login) == SshLoginLimit.None))
				choices.Add((string.Format(CultureInfo.CurrentCulture, HostsText.LoginOfKind, SshLogins.Label(profile, login), HostsText.KindSftp), () => OpenAsync(profile, login)));

			foreach (var login in ftpLogins)
				choices.Add((string.Format(CultureInfo.CurrentCulture, HostsText.LoginOfKind, FtpLogins.Label(profile, login), Describe(login.Security)), () => OpenAsync(profile, login)));

			switch (choices.Count)
			{
				case 0:
					await DialogDisplayHelper.ShowDialogAsync(HostsText.NoUsableLoginTitle, HostsText.NoUsableLoginMessage);
					break;
				case 1:
					await choices[0].Open();
					break;
				default:
					var menu = new MenuFlyout();
					foreach (var (label, open) in choices)
						menu.Items.Add(CreateItem(label, open));

					menu.ShowAt(anchor);
					break;
			}
		}

		/// <summary>
		/// Opens something on an SSH login of a host (a terminal): the only login that can be used, or the one that is picked from a menu. A host without a login gets
		/// one made first, and what was asked for is opened on it when it was saved.
		/// </summary>
		private async Task ChooseLoginAsync(HostProfile profile, FrameworkElement anchor, Func<HostProfile, SshEndpoint, Task> open)
		{
			var logins = SshLogins.Of(profile);

			if (logins.IsEmpty)
			{
				// There is nothing to open yet: the login is made first, and what was asked for is opened when it was saved.
				var added = await EditLoginAsync(profile, existing: null);
				if (added is not null)
					await open(added.Profile, added.Login);

				return;
			}

			var openable = logins.Where(login => SshLogins.LimitOf(login) == SshLoginLimit.None).ToList();

			switch (openable.Count)
			{
				case 0:
					await DialogDisplayHelper.ShowDialogAsync(HostsText.NoUsableLoginTitle, HostsText.NoUsableLoginMessage);
					break;
				case 1:
					await open(profile, openable[0]);
					break;
				default:
					var menu = new MenuFlyout();
					foreach (var login in openable)
						menu.Items.Add(CreateItem(SshLogins.Label(profile, login), () => open(profile, login)));

					menu.ShowAt(anchor);
					break;
			}
		}

		private static Task OpenTerminal(HostProfile profile, SshEndpoint login)
		{
			TerminalTabs.Open(profile, login);

			return Task.CompletedTask;
		}

		/// <summary>
		/// Opens something on a PostgreSQL database of a host (a SQL window): the only database it has, or the one that is picked from a menu. A host without a database gets
		/// one made first, and what was asked for is opened on it when it was saved.
		/// </summary>
		private async Task ChooseDatabaseAsync(HostProfile profile, FrameworkElement anchor, Func<HostProfile, PostgreSqlEndpoint, Task> open)
		{
			var endpoints = PostgreSqlEndpoints.Of(profile);

			switch (endpoints.Length)
			{
				case 0:
					// There is nothing to open yet: the database is made first, and what was asked for is opened when it was saved.
					var added = await EditDatabaseAsync(profile, existing: null);
					if (added is not null)
						await open(added.Profile, added.Endpoint);

					break;
				case 1:
					await open(profile, endpoints[0]);
					break;
				default:
					var menu = new MenuFlyout();
					foreach (var endpoint in endpoints)
						menu.Items.Add(CreateItem(PostgreSqlEndpoints.Label(profile, endpoint), () => open(profile, endpoint)));

					menu.ShowAt(anchor);
					break;
			}
		}

		private static Task OpenSql(HostProfile profile, PostgreSqlEndpoint endpoint)
		{
			SqlTabs.Open(profile, endpoint);

			return Task.CompletedTask;
		}

		private void ShowDatabasesMenu(HostProfile profile, FrameworkElement anchor)
		{
			var menu = new MenuFlyout();

			foreach (var endpoint in PostgreSqlEndpoints.Of(profile))
			{
				var item = new MenuFlyoutSubItem { Text = PostgreSqlEndpoints.Label(profile, endpoint) };
				item.Items.Add(CreateItem(HostsText.OpenSql, () => OpenSql(profile, endpoint)));

				var edit = CreateItem(HostsText.EditDatabase, () => EditDatabaseAsync(profile, endpoint));
				edit.IsEnabled = ViewModel.CanChange;
				item.Items.Add(edit);

				var remove = CreateItem(HostsText.RemoveDatabase, () => RemoveDatabaseAsync(profile, endpoint));
				remove.IsEnabled = ViewModel.CanChange;
				item.Items.Add(remove);

				menu.Items.Add(item);
			}

			if (menu.Items.Count > 0)
				menu.Items.Add(new MenuFlyoutSeparator());

			var add = CreateItem(HostsText.AddDatabase, () => EditDatabaseAsync(profile, existing: null));
			add.IsEnabled = ViewModel.CanChange;
			menu.Items.Add(add);

			menu.ShowAt(anchor);
		}

		/// <summary>Shows the dialog of a database, and returns what was saved, or <see langword="null"/> when nothing was.</summary>
		private async Task<PostgreSqlEndpointSaved?> EditDatabaseAsync(HostProfile profile, PostgreSqlEndpoint? existing)
		{
			PostgreSqlEndpointSaved? saved = null;

			await PostgreSqlEndpointDialog.ShowAsync(profile, existing, async input =>
			{
				var outcome = await ViewModel.SaveDatabaseAsync(profile, existing?.Id, input);
				saved = outcome.Saved;

				return outcome.Problem;
			});

			return saved;
		}

		private async Task RemoveDatabaseAsync(HostProfile profile, PostgreSqlEndpoint endpoint)
		{
			var confirmed = await DialogDisplayHelper.ShowDialogAsync(
				HostsText.RemoveDatabaseTitle,
				string.Format(CultureInfo.CurrentCulture, HostsText.RemoveDatabaseMessage, PostgreSqlEndpoints.Label(profile, endpoint)),
				HostsText.Remove,
				HostsText.Cancel);

			if (!confirmed)
				return;

			var problem = await ViewModel.RemoveDatabaseAsync(profile, endpoint);
			if (problem is not null)
				await DialogDisplayHelper.ShowDialogAsync(HostsText.RemoveDatabaseFailedTitle, problem);
		}

		private async Task OpenAsync(HostProfile profile, SshEndpoint login)
			=> await ShowOpenOutcomeAsync(await ViewModel.PrepareOpenAsync(profile, login));

		private async Task OpenAsync(HostProfile profile, FtpEndpoint login)
			=> await ShowOpenOutcomeAsync(await ViewModel.PrepareOpenAsync(profile, login));

		private static async Task ShowOpenOutcomeAsync(HostsViewModel.OpenOutcome outcome)
		{
			if (outcome.Path is { } path)
				await NavigationHelpers.OpenPathInNewTab(path, true);
			else if (outcome.FailureTitle is { } title)
				await DialogDisplayHelper.ShowDialogAsync(title, outcome.FailureMessage ?? string.Empty);
		}

		private void ShowLoginsMenu(HostProfile profile, FrameworkElement anchor)
		{
			var menu = new MenuFlyout();

			foreach (var login in SshLogins.Of(profile))
			{
				var item = new MenuFlyoutSubItem { Text = SshLogins.Label(profile, login) };
				var limit = SshLogins.LimitOf(login);

				if (limit == SshLoginLimit.None)
				{
					item.Items.Add(CreateItem(HostsText.OpenFiles, () => OpenAsync(profile, login)));
					item.Items.Add(CreateItem(HostsText.OpenTerminal, () => OpenTerminal(profile, login)));
				}
				else
					item.Items.Add(new MenuFlyoutItem { Text = string.Format(CultureInfo.CurrentCulture, HostsText.CannotOpen, Describe(limit)), IsEnabled = false });

				var edit = CreateItem(HostsText.EditLogin, () => EditLoginAsync(profile, login));
				edit.IsEnabled = ViewModel.CanChange;
				item.Items.Add(edit);

				var remove = CreateItem(HostsText.RemoveLogin, () => RemoveLoginAsync(profile, login));
				remove.IsEnabled = ViewModel.CanChange;
				item.Items.Add(remove);

				menu.Items.Add(item);
			}

			foreach (var login in FtpLogins.Of(profile))
			{
				var item = new MenuFlyoutSubItem { Text = string.Format(CultureInfo.CurrentCulture, HostsText.LoginOfKind, FtpLogins.Label(profile, login), Describe(login.Security)) };
				item.Items.Add(CreateItem(HostsText.OpenFiles, () => OpenAsync(profile, login)));

				var edit = CreateItem(HostsText.EditLogin, () => EditFtpLoginAsync(profile, login));
				edit.IsEnabled = ViewModel.CanChange;
				item.Items.Add(edit);

				var remove = CreateItem(HostsText.RemoveLogin, () => RemoveFtpLoginAsync(profile, login));
				remove.IsEnabled = ViewModel.CanChange;
				item.Items.Add(remove);

				menu.Items.Add(item);
			}

			if (menu.Items.Count > 0)
				menu.Items.Add(new MenuFlyoutSeparator());

			var add = CreateItem(HostsText.AddLogin, () => EditLoginAsync(profile, existing: null));
			add.IsEnabled = ViewModel.CanChange;
			menu.Items.Add(add);

			var addFtp = CreateItem(HostsText.AddFtpLogin, () => EditFtpLoginAsync(profile, existing: null));
			addFtp.IsEnabled = ViewModel.CanChange;
			menu.Items.Add(addFtp);

			menu.ShowAt(anchor);
		}

		/// <summary>How an FTP login connects, as the menus say it. A protection that this version does not know is never described as encrypted.</summary>
		private static string Describe(FtpSecurity security)
			=> security switch
			{
				FtpSecurity.ExplicitTls => HostsText.KindFtpExplicit,
				FtpSecurity.ImplicitTls => HostsText.KindFtpImplicit,
				_ => HostsText.KindFtpPlain,
			};

		private static string Describe(SshLoginLimit limit)
			=> limit switch
			{
				SshLoginLimit.KeyboardInteractive => HostsText.LimitKeyboardInteractive,
				_ => throw new ArgumentOutOfRangeException(nameof(limit), limit, "Only a login that cannot be opened has a limit to describe."),
			};

		private static MenuFlyoutItem CreateItem(string text, Func<Task> action)
		{
			var item = new MenuFlyoutItem { Text = text };
			item.Click += async (_, _) => await SafetyExtensions.IgnoreExceptions(action, App.Logger);

			return item;
		}

		/// <summary>Shows the dialog of a login, and returns what was saved, or <see langword="null"/> when nothing was.</summary>
		private async Task<SshLoginSaved?> EditLoginAsync(HostProfile profile, SshEndpoint? existing)
		{
			SshLoginSaved? saved = null;

			// The tab was closed while the saved hosts were read.
			if (await ViewModel.LoadJumpHostMenuAsync(profile, existing) is not { } jumpHosts)
				return null;

			await SshLoginDialog.ShowAsync(profile, existing, jumpHosts, async input =>
			{
				var outcome = await ViewModel.SaveLoginAsync(profile, existing?.Id, input);
				saved = outcome.Saved;

				return outcome.Problem;
			});

			return saved;
		}

		private async Task RemoveLoginAsync(HostProfile profile, SshEndpoint login)
		{
			var confirmed = await DialogDisplayHelper.ShowDialogAsync(
				HostsText.RemoveLoginTitle,
				string.Format(CultureInfo.CurrentCulture, HostsText.RemoveLoginMessage, SshLogins.Label(profile, login)),
				HostsText.Remove,
				HostsText.Cancel);

			if (!confirmed)
				return;

			var problem = await ViewModel.RemoveLoginAsync(profile, login);
			if (problem is not null)
				await DialogDisplayHelper.ShowDialogAsync(HostsText.RemoveLoginFailedTitle, problem);
		}

		/// <summary>Shows the dialog of an FTP login, and returns what was saved, or <see langword="null"/> when nothing was.</summary>
		private async Task<FtpLoginSaved?> EditFtpLoginAsync(HostProfile profile, FtpEndpoint? existing)
		{
			FtpLoginSaved? saved = null;

			await FtpLoginDialog.ShowAsync(profile, existing, async input =>
			{
				var outcome = await ViewModel.SaveFtpLoginAsync(profile, existing?.Id, input);
				saved = outcome.Saved;

				return outcome.Problem;
			});

			return saved;
		}

		private async Task RemoveFtpLoginAsync(HostProfile profile, FtpEndpoint login)
		{
			var confirmed = await DialogDisplayHelper.ShowDialogAsync(
				HostsText.RemoveFtpLoginTitle,
				string.Format(CultureInfo.CurrentCulture, HostsText.RemoveFtpLoginMessage, FtpLogins.Label(profile, login)),
				HostsText.Remove,
				HostsText.Cancel);

			if (!confirmed)
				return;

			var problem = await ViewModel.RemoveFtpLoginAsync(profile, login);
			if (problem is not null)
				await DialogDisplayHelper.ShowDialogAsync(HostsText.RemoveFtpLoginFailedTitle, problem);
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
