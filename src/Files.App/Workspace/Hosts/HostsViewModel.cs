// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.Databases;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Import;
using FilenQ.Profiles.Secrets;
using FilenQ.Profiles.Storage;
using FilenQ.Remote;
using Files.App.Workspace.Remote;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using System.Collections.Immutable;
using System.Globalization;

namespace Files.App.Workspace.Hosts
{
	/// <summary>
	/// What the Hosts tab shows and does: the host profiles of a <see cref="ProfileStore"/>, filtered and bounded, and the changes the user
	/// asks for. It is used on the UI thread only; the store's change event is moved there. It shows dialogs through events, so it holds
	/// no user interface itself.
	/// </summary>
	internal sealed partial class HostsViewModel : ObservableObject, IDisposable
	{
		/// <summary>The list never shows more rows than this. The filter reaches the rest.</summary>
		public const int MaxVisibleRows = 500;

		private readonly ProfileStore _store;
		private readonly ISecretStore _secrets;
		private readonly DispatcherQueue _dispatcher;
		private readonly CancellationTokenSource _lifetime = new();
		private HostImports? _imports;
		private ProfileStoreSnapshot? _snapshot;
		private string? _readFailure;
		private bool _attached;
		private bool _disposed;

		/// <param name="store">The host list.</param>
		/// <param name="secrets">Where the passwords and passphrases of logins are kept; the store that <paramref name="store"/> was given.</param>
		public HostsViewModel(ProfileStore store, ISecretStore secrets, DispatcherQueue dispatcher)
		{
			_store = store;
			_secrets = secrets;
			_dispatcher = dispatcher;
		}

		/// <summary>Raised when the user asks to edit a host. The view shows the editor.</summary>
		public event EventHandler<HostProfile>? EditRequested;

		/// <summary>Raised when the user asks to remove a host. The view confirms, then calls <see cref="RemoveAsync"/>.</summary>
		public event EventHandler<HostProfile>? RemoveRequested;

		private ObservableCollection<HostRow> _rows = [];
		public ObservableCollection<HostRow> Rows
		{
			get => _rows;
			private set => SetProperty(ref _rows, value);
		}

		private string _filterText = string.Empty;
		public string FilterText
		{
			get => _filterText;
			set
			{
				if (SetProperty(ref _filterText, value ?? string.Empty))
					Rebuild();
			}
		}

		private string _titleText = HostsText.TabHeader;
		public string TitleText
		{
			get => _titleText;
			private set => SetProperty(ref _titleText, value);
		}

		private string _summaryText = string.Empty;
		public string SummaryText
		{
			get => _summaryText;
			private set => SetProperty(ref _summaryText, value);
		}

		private string _emptyText = HostsText.Loading;
		public string EmptyText
		{
			get => _emptyText;
			private set
			{
				if (SetProperty(ref _emptyText, value))
					OnPropertyChanged(nameof(EmptyVisibility));
			}
		}

		public Visibility EmptyVisibility
			=> EmptyText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

		private bool _canChange;
		public bool CanChange
		{
			get => _canChange;
			private set => SetProperty(ref _canChange, value);
		}

		private bool _hasProblem;
		public bool HasProblem
		{
			get => _hasProblem;
			private set => SetProperty(ref _hasProblem, value);
		}

		private string _problemTitle = string.Empty;
		public string ProblemTitle
		{
			get => _problemTitle;
			private set => SetProperty(ref _problemTitle, value);
		}

		private string _problemMessage = string.Empty;
		public string ProblemMessage
		{
			get => _problemMessage;
			private set => SetProperty(ref _problemMessage, value);
		}

		private Visibility _restoreBackupVisibility = Visibility.Collapsed;
		public Visibility RestoreBackupVisibility
		{
			get => _restoreBackupVisibility;
			private set => SetProperty(ref _restoreBackupVisibility, value);
		}

		private Visibility _startFreshVisibility = Visibility.Collapsed;
		public Visibility StartFreshVisibility
		{
			get => _startFreshVisibility;
			private set => SetProperty(ref _startFreshVisibility, value);
		}

		private int _openings;
		private string _openingText = string.Empty;

		/// <summary>What is being done while the files of a login are about to be opened (the connection, and the question that it may need), or empty.</summary>
		public string OpeningText
		{
			get => _openingText;
			private set
			{
				if (SetProperty(ref _openingText, value))
					OnPropertyChanged(nameof(OpeningVisibility));
			}
		}

		public Visibility OpeningVisibility
			=> OpeningText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

		/// <summary>Starts to follow the store's changes and shows its current state. Called when the page is loaded into the window.</summary>
		public async Task AttachAsync()
		{
			if (_disposed)
				return;

			if (!_attached)
			{
				_store.Changed += Store_Changed;
				_attached = true;
			}

			await RefreshAsync();
		}

		/// <summary>Stops following the store. Called when the page leaves the window (a tab that is not selected is detached).</summary>
		public void Detach()
		{
			if (!_attached)
				return;

			_store.Changed -= Store_Changed;
			_attached = false;
		}

		public void Dispose()
		{
			if (_disposed)
				return;

			_disposed = true;
			Detach();
			_lifetime.Cancel();
			_lifetime.Dispose();
		}

		/// <summary>Reads the file again and shows what is in it.</summary>
		public async Task RefreshAsync()
		{
			try
			{
				var snapshot = await _store.LoadAsync(_lifetime.Token);
				_readFailure = null;
				Apply(snapshot, isChangeEvent: false);
			}
			catch (OperationCanceledException)
			{
				// The tab was closed while the file was being read.
			}
			catch (Exception ex) when (ex is SystemIO.IOException or UnauthorizedAccessException)
			{
				App.Logger.LogWarning(ex, "The host profile file could not be read.");
				_readFailure = ex.GetType().Name;
				Rebuild();
			}
		}

		/// <summary>Adds (<paramref name="isNew"/>) or replaces a host. Returns the text to show the user when it was not saved, otherwise <see langword="null"/>.</summary>
		public async Task<string?> SaveAsync(HostProfile profile, bool isNew)
		{
			try
			{
				if (isNew)
					await _store.AddAsync(profile, _lifetime.Token);
				else
					await _store.UpdateAsync(profile, _lifetime.Token);

				return null;
			}
			catch (ProfileValidationException ex)
			{
				return string.Join(Environment.NewLine, ex.Problems.Select(Describe).Distinct());
			}
			catch (ProfileConflictException)
			{
				return HostsText.ChangedElsewhere;
			}
			catch (ProfileNotFoundException)
			{
				return HostsText.Missing;
			}
			catch (OperationCanceledException)
			{
				return null;
			}
			catch (Exception ex) when (TryDescribeStoreFailure(ex, out var text))
			{
				return text;
			}
		}

		/// <summary>Removes a host. Returns the text to show the user when it was not removed, otherwise <see langword="null"/>.</summary>
		public async Task<string?> RemoveAsync(HostProfile profile)
		{
			try
			{
				await _store.RemoveAsync(profile.Id, _lifetime.Token);
				return null;
			}
			catch (ProfileInUseException ex)
			{
				return string.Format(CultureInfo.CurrentCulture, HostsText.UsedByOthers, string.Join(", ", ex.DependentProfileNames));
			}
			catch (OperationCanceledException)
			{
				return null;
			}
			catch (Exception ex) when (TryDescribeStoreFailure(ex, out var text))
			{
				return text;
			}
		}

		/// <summary>
		/// What <see cref="PrepareOpenAsync(HostProfile, SshEndpoint)"/> found: the place to open in a new tab, or what to tell the user. Nothing is set when the person declined a question or
		/// the tab was closed meanwhile.
		/// </summary>
		internal readonly record struct OpenOutcome(string? Path, string? FailureTitle, string? FailureMessage);

		/// <summary>
		/// Connects to the server of an SSH login (asking what the connection needs) and works out the folder in which its files are shown first: the "start in folder" of the
		/// login, or the folder that the server starts in. Nothing is opened here; the view opens the tab with the place that is returned.
		/// </summary>
		public Task<OpenOutcome> PrepareOpenAsync(HostProfile profile, SshEndpoint login)
			=> PrepareOpenAsync(profile, () => RemoteTargets.ToUrl(profile, login), login.DefaultRemoteFolder);

		/// <summary>
		/// The same for an FTP login. The address that is opened says how the connection is protected (<c>ftpes://</c>, <c>ftps://</c>, or <c>ftp-insecure://</c> for a login
		/// that was saved without encryption), and a login never connects in another way than the one that it was saved with.
		/// </summary>
		public Task<OpenOutcome> PrepareOpenAsync(HostProfile profile, FtpEndpoint login)
			=> PrepareOpenAsync(profile, () => RemoteTargets.ToUrl(profile, login), login.DefaultRemoteFolder);

		private async Task<OpenOutcome> PrepareOpenAsync(HostProfile profile, Func<RemoteUrl> createAddress, string? defaultFolder)
		{
			RemoteUrl address;

			try
			{
				address = createAddress();
			}
			catch (ArgumentException)
			{
				return new OpenOutcome(null, HostsText.OpenFailedTitle, HostsText.OpenFailedAddress);
			}

			_openings++;
			OpeningText = string.Format(CultureInfo.CurrentCulture, HostsText.Opening, profile.Name);

			try
			{
				var start = await RemoteAccess.ResolveStartAsync(address, defaultFolder, _lifetime.Token);

				return new OpenOutcome(start.ToExplorerPath(), null, null);
			}
			catch (OperationCanceledException)
			{
				// A question that the person declined, or the tab was closed.
				return default;
			}
			catch (Exception ex)
			{
				// The words of the failures of the remote layer never contain a secret (see RemoteFailureDescription); what else went wrong is said in general terms.
				App.Logger.LogWarning(ex, "The files of a login could not be opened.");
				RemoteFailureDialogs.OfferToForgetTrust(ex);

				var description = RemoteFailureDescription.Describe(RemoteAccess.Original(ex));

				return new OpenOutcome(null, description.Title, description.Message);
			}
			finally
			{
				if (--_openings == 0)
					OpeningText = string.Empty;
			}
		}

		/// <summary>
		/// What <see cref="SaveLoginAsync"/> did: the text to show the user when the login was not saved, or the login that was saved. Neither is set when
		/// the tab was closed while the login was being saved.
		/// </summary>
		internal readonly record struct LoginSaveOutcome(string? Problem, SshLoginSaved? Saved);

		/// <summary>Adds (<paramref name="loginId"/> is <see langword="null"/>) or changes an SSH login of a host; see <see cref="SshLoginEditor.SaveAsync"/>.</summary>
		public async Task<LoginSaveOutcome> SaveLoginAsync(HostProfile profile, Guid? loginId, SshLoginInput input)
		{
			try
			{
				return new LoginSaveOutcome(null, await SshLoginEditor.SaveAsync(_store, _secrets, profile, loginId, input, App.Logger, _lifetime.Token));
			}
			catch (ProfileValidationException ex)
			{
				return new LoginSaveOutcome(string.Join(Environment.NewLine, ex.Problems.Select(DescribeLoginProblem).Distinct()), null);
			}
			catch (ProfileConflictException)
			{
				return new LoginSaveOutcome(HostsText.ChangedElsewhere, null);
			}
			catch (ProfileNotFoundException)
			{
				return new LoginSaveOutcome(HostsText.Missing, null);
			}
			catch (OperationCanceledException)
			{
				return default;
			}
			catch (SecretStoreException ex)
			{
				// The message names the operation and the kind of failure and never contains a secret (ISecretStore), so it can be shown and logged.
				App.Logger.LogWarning(ex, "A secret of an SSH login could not be saved.");
				return new LoginSaveOutcome(string.Format(CultureInfo.CurrentCulture, HostsText.SecretNotSaved, ex.Message), null);
			}
			catch (Exception ex) when (TryDescribeStoreFailure(ex, out var text))
			{
				return new LoginSaveOutcome(text, null);
			}
		}

		/// <summary>
		/// The list from which the jump host of a login is chosen, made from the hosts that are saved now (see <see cref="JumpHostChoices.Menu"/>), or <see langword="null"/>
		/// when the tab was closed meanwhile. When the file cannot be read, the list has the logins of this host only; saving says what is wrong with the file.
		/// </summary>
		public async Task<JumpHostMenu?> LoadJumpHostMenuAsync(HostProfile profile, SshEndpoint? existing)
		{
			IReadOnlyList<HostProfile> saved;

			try
			{
				saved = (await _store.LoadAsync(_lifetime.Token)).Profiles;
			}
			catch (OperationCanceledException)
			{
				return null;
			}
			catch (Exception ex) when (ex is SystemIO.IOException or UnauthorizedAccessException)
			{
				App.Logger.LogWarning(ex, "The host profile file could not be read to list the jump hosts.");
				saved = new[] { profile };
			}

			return JumpHostChoices.Menu(saved, profile, existing);
		}

		/// <summary>Removes an SSH login of a host and what is saved for it. Returns the text to show the user when it was not removed, otherwise <see langword="null"/>.</summary>
		public async Task<string?> RemoveLoginAsync(HostProfile profile, SshEndpoint login)
		{
			try
			{
				// The store refuses to remove a login that something goes through; its message names an entry of another host, so the hosts are named here instead.
				var users = SshLogins.HostsGoingThrough((await _store.LoadAsync(_lifetime.Token)).Profiles, profile, login);
				if (!users.IsEmpty)
					return string.Format(CultureInfo.CurrentCulture, HostsText.LoginUsedByOthers, string.Join(", ", users));

				await SshLoginEditor.RemoveAsync(_store, profile, login.Id, _lifetime.Token);
				return null;
			}
			catch (ProfileValidationException ex)
			{
				return string.Join(Environment.NewLine, ex.Problems.Select(DescribeLoginProblem).Distinct());
			}
			catch (ProfileConflictException)
			{
				return HostsText.ChangedElsewhere;
			}
			catch (ProfileNotFoundException)
			{
				return HostsText.Missing;
			}
			catch (OperationCanceledException)
			{
				return null;
			}
			catch (Exception ex) when (TryDescribeStoreFailure(ex, out var text))
			{
				return text;
			}
		}

		/// <summary>
		/// What <see cref="SaveFtpLoginAsync"/> did: the text to show the user when the login was not saved, or the login that was saved. Neither is set when
		/// the tab was closed while the login was being saved.
		/// </summary>
		internal readonly record struct FtpLoginSaveOutcome(string? Problem, FtpLoginSaved? Saved);

		/// <summary>Adds (<paramref name="loginId"/> is <see langword="null"/>) or changes an FTP login of a host; see <see cref="FtpLoginEditor.SaveAsync"/>.</summary>
		public async Task<FtpLoginSaveOutcome> SaveFtpLoginAsync(HostProfile profile, Guid? loginId, FtpLoginInput input)
		{
			try
			{
				return new FtpLoginSaveOutcome(null, await FtpLoginEditor.SaveAsync(_store, _secrets, profile, loginId, input, App.Logger, _lifetime.Token));
			}
			catch (ProfileValidationException ex)
			{
				return new FtpLoginSaveOutcome(string.Join(Environment.NewLine, ex.Problems.Select(DescribeLoginProblem).Distinct()), null);
			}
			catch (ProfileConflictException)
			{
				return new FtpLoginSaveOutcome(HostsText.ChangedElsewhere, null);
			}
			catch (ProfileNotFoundException)
			{
				return new FtpLoginSaveOutcome(HostsText.Missing, null);
			}
			catch (OperationCanceledException)
			{
				return default;
			}
			catch (SecretStoreException ex)
			{
				// The message names the operation and the kind of failure and never contains a secret (ISecretStore), so it can be shown and logged.
				App.Logger.LogWarning(ex, "The password of an FTP login could not be saved.");
				return new FtpLoginSaveOutcome(string.Format(CultureInfo.CurrentCulture, HostsText.SecretNotSaved, ex.Message), null);
			}
			catch (ArgumentException)
			{
				// The host does not have this login any more: it was removed in another window, and the list shows what is saved.
				return new FtpLoginSaveOutcome(HostsText.Missing, null);
			}
			catch (Exception ex) when (TryDescribeStoreFailure(ex, out var text))
			{
				return new FtpLoginSaveOutcome(text, null);
			}
		}

		/// <summary>Removes an FTP login of a host and the password that is saved for it. Returns the text to show the user when it was not removed, otherwise <see langword="null"/>.</summary>
		public async Task<string?> RemoveFtpLoginAsync(HostProfile profile, FtpEndpoint login)
		{
			try
			{
				_ = await FtpLoginEditor.RemoveAsync(_store, profile, login.Id, _lifetime.Token);
				return null;
			}
			catch (ProfileValidationException ex)
			{
				return string.Join(Environment.NewLine, ex.Problems.Select(DescribeLoginProblem).Distinct());
			}
			catch (ProfileConflictException)
			{
				return HostsText.ChangedElsewhere;
			}
			catch (ProfileNotFoundException)
			{
				return HostsText.Missing;
			}
			catch (OperationCanceledException)
			{
				return null;
			}
			catch (ArgumentException)
			{
				// The host does not have this login any more: it was removed in another window, and the list shows what is saved.
				return HostsText.Missing;
			}
			catch (Exception ex) when (TryDescribeStoreFailure(ex, out var text))
			{
				return text;
			}
		}

		/// <summary>
		/// What <see cref="SaveDatabaseAsync"/> did: the text to show the user when the database was not saved, or the endpoint that was saved. Neither is set when the tab was
		/// closed while the endpoint was being saved.
		/// </summary>
		internal readonly record struct DatabaseSaveOutcome(string? Problem, PostgreSqlEndpointSaved? Saved);

		/// <summary>Adds (<paramref name="endpointId"/> is <see langword="null"/>) or changes a PostgreSQL database of a host; see <see cref="PostgreSqlEndpointEditor.SaveAsync"/>.</summary>
		public async Task<DatabaseSaveOutcome> SaveDatabaseAsync(HostProfile profile, Guid? endpointId, PostgreSqlEndpointInput input)
		{
			try
			{
				return new DatabaseSaveOutcome(null, await PostgreSqlEndpointEditor.SaveAsync(_store, _secrets, profile, endpointId, input, App.Logger, _lifetime.Token));
			}
			catch (ProfileValidationException ex)
			{
				return new DatabaseSaveOutcome(string.Join(Environment.NewLine, ex.Problems.Select(DescribeDatabaseProblem).Distinct()), null);
			}
			catch (ProfileConflictException)
			{
				return new DatabaseSaveOutcome(HostsText.ChangedElsewhere, null);
			}
			catch (ProfileNotFoundException)
			{
				return new DatabaseSaveOutcome(HostsText.Missing, null);
			}
			catch (OperationCanceledException)
			{
				return default;
			}
			catch (SecretStoreException ex)
			{
				// The message names the operation and the kind of failure and never contains a secret (ISecretStore), so it can be shown and logged.
				App.Logger.LogWarning(ex, "The password of a PostgreSQL database could not be saved.");
				return new DatabaseSaveOutcome(string.Format(CultureInfo.CurrentCulture, HostsText.SecretNotSaved, ex.Message), null);
			}
			catch (Exception ex) when (TryDescribeStoreFailure(ex, out var text))
			{
				return new DatabaseSaveOutcome(text, null);
			}
		}

		/// <summary>Removes a PostgreSQL database of a host. Returns the text to show the user when it was not removed, otherwise <see langword="null"/>.</summary>
		public async Task<string?> RemoveDatabaseAsync(HostProfile profile, PostgreSqlEndpoint endpoint)
		{
			try
			{
				_ = await PostgreSqlEndpointEditor.RemoveAsync(_store, profile, endpoint.Id, _lifetime.Token);
				return null;
			}
			catch (ProfileValidationException ex)
			{
				return string.Join(Environment.NewLine, ex.Problems.Select(DescribeDatabaseProblem).Distinct());
			}
			catch (ProfileConflictException)
			{
				return HostsText.ChangedElsewhere;
			}
			catch (ProfileNotFoundException)
			{
				return HostsText.Missing;
			}
			catch (OperationCanceledException)
			{
				return null;
			}
			catch (ArgumentException)
			{
				// The host does not have this database any more: it was removed in another window, and the list shows what is saved.
				return HostsText.Missing;
			}
			catch (Exception ex) when (TryDescribeStoreFailure(ex, out var text))
			{
				return text;
			}
		}

		/// <summary>Replaces the host list file with the version before the last change. Returns the text to show the user when that failed.</summary>
		public async Task<string?> RestoreBackupAsync()
		{
			try
			{
				var snapshot = await _store.RestoreBackupAsync(_lifetime.Token);
				Apply(snapshot, isChangeEvent: false);
				return null;
			}
			catch (OperationCanceledException)
			{
				return null;
			}
			catch (Exception ex) when (TryDescribeStoreFailure(ex, out var text))
			{
				return text;
			}
		}

		/// <summary>Moves the unusable host list file aside and starts with an empty list. Returns the text to show the user when that failed.</summary>
		public async Task<string?> StartFreshAsync()
		{
			try
			{
				var snapshot = await _store.StartFreshAsync(_lifetime.Token);
				Apply(snapshot, isChangeEvent: false);
				return null;
			}
			catch (OperationCanceledException)
			{
				return null;
			}
			catch (Exception ex) when (TryDescribeStoreFailure(ex, out var text))
			{
				return text;
			}
		}

		/// <summary>
		/// The import of hosts from other programs. It is made when the first import is asked for: it holds the file of the trusted host keys, which the first connection opens otherwise.
		/// </summary>
		private HostImports Imports
			=> _imports ??= new HostImports(
				_store,
				RemoteSessionService.HostKeys,
				new LocalImportFileSystem(),
				Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
				Environment.UserName,
				logger: App.Logger);

		/// <summary>The file that the OpenSSH configuration is read from when none is named.</summary>
		public string DefaultOpenSshConfigPath
			=> Imports.DefaultOpenSshConfigPath;

		/// <summary>The file that the host keys of OpenSSH are read from when none is named.</summary>
		public string DefaultKnownHostsPath
			=> Imports.DefaultKnownHostsPath;

		/// <summary>What <see cref="ReadImportSourceAsync"/> found. Neither member is set when the tab was closed meanwhile.</summary>
		internal readonly record struct ImportScanOutcome(ImportScan? Scan, string? Problem);

		/// <summary>Reads the hosts that a source offers. Nothing is changed.</summary>
		public async Task<ImportScanOutcome> ReadImportSourceAsync(HostImportKind kind, string? path)
		{
			try
			{
				return new ImportScanOutcome(await Imports.ScanAsync(kind, path, _lifetime.Token), null);
			}
			catch (OperationCanceledException)
			{
				return default;
			}
			catch (Exception ex) when (ex is SystemIO.IOException or UnauthorizedAccessException or System.Security.SecurityException)
			{
				App.Logger.LogWarning("The hosts of another program could not be read ({Kind}, {Failure}).", kind, ex.GetType().Name);

				return new ImportScanOutcome(null, HostsText.ImportReadFailed);
			}
		}

		/// <summary>What <see cref="PlanImportAsync"/> decided. Neither member is set when the tab was closed meanwhile.</summary>
		internal readonly record struct ImportPlanOutcome(ImportPlan? Plan, string? Problem);

		/// <summary>Decides what importing the chosen hosts would add to the host list as it is now. Nothing is changed.</summary>
		public async Task<ImportPlanOutcome> PlanImportAsync(HostImportKind kind, string? path, ImportScan scan, IReadOnlyList<ImportCandidate> chosen)
		{
			try
			{
				return new ImportPlanOutcome(await Imports.PlanAsync(kind, path, scan, chosen, _lifetime.Token), null);
			}
			catch (OperationCanceledException)
			{
				return default;
			}
			catch (Exception ex) when (TryDescribeStoreFailure(ex, out var text))
			{
				return new ImportPlanOutcome(null, text);
			}
		}

		/// <summary>What <see cref="ApplyImportAsync"/> did: the hosts that were added, and why it stopped when it did not reach the end of the plan.</summary>
		internal readonly record struct ImportApplyOutcome(ImmutableArray<HostProfile> Added, string? Problem);

		/// <summary>Adds the hosts of a plan one at a time. What was added before a failure stays. A plan that needs an agreement is added only with it.</summary>
		public async Task<ImportApplyOutcome> ApplyImportAsync(ImportPlan plan, ImportConsent consent)
		{
			var result = await Imports.ApplyAsync(plan, consent, _lifetime.Token);

			return new ImportApplyOutcome(result.Added, result.Failure is null ? null : DescribeImportFailure(result.Failure));
		}

		private string DescribeImportFailure(Exception failure)
		{
			switch (failure)
			{
				case ProfileValidationException validation:
					return string.Join(Environment.NewLine, validation.Problems.Select(Describe).Distinct());
				case ProfileConflictException:
					return HostsText.ChangedElsewhere;
				case ImportConsentMissingException:
					return HostsText.ImportConsentMissing;
				case OperationCanceledException:
					return HostsText.ImportCanceled;
				default:
					return TryDescribeStoreFailure(failure, out var text) ? text : HostsText.SaveFailed;
			}
		}

		/// <summary>What <see cref="PlanImportedHostKeysAsync"/> found. Neither member is set when the tab was closed meanwhile.</summary>
		internal readonly record struct HostKeyPlanOutcome(HostKeyImportPreview? Preview, string? Problem);

		/// <summary>Looks in a known_hosts file for the keys of the SSH hosts that were imported. Nothing is trusted.</summary>
		public async Task<HostKeyPlanOutcome> PlanImportedHostKeysAsync(IReadOnlyList<HostProfile> imported, string path)
		{
			try
			{
				return new HostKeyPlanOutcome(await Imports.PlanHostKeysAsync(imported, path, _lifetime.Token), null);
			}
			catch (OperationCanceledException)
			{
				return default;
			}
			catch (HostKeyStoreException ex)
			{
				App.Logger.LogWarning("The trusted host keys could not be read ({Failure}).", ex.GetType().Name);

				return new HostKeyPlanOutcome(null, HostsText.ImportKeysFailed);
			}
		}

		/// <summary>What <see cref="TrustImportedHostKeysAsync"/> did. Neither member is set when the tab was closed meanwhile.</summary>
		internal readonly record struct HostKeyApplyOutcome(KnownHostsImportResult? Result, string? Problem);

		/// <summary>Trusts the keys of a plan that the person has seen.</summary>
		public async Task<HostKeyApplyOutcome> TrustImportedHostKeysAsync(KnownHostsImportPlan plan)
		{
			try
			{
				return new HostKeyApplyOutcome(await Imports.ApplyHostKeysAsync(plan, _lifetime.Token), null);
			}
			catch (OperationCanceledException)
			{
				return default;
			}
			catch (HostKeyStoreException ex)
			{
				App.Logger.LogWarning("The trusted host keys could not be saved ({Failure}).", ex.GetType().Name);

				return new HostKeyApplyOutcome(null, HostsText.ImportKeysFailed);
			}
		}

		private bool TryDescribeStoreFailure(Exception ex, out string text)
		{
			switch (ex)
			{
				case ProfileStoreUnavailableException unavailable:
					text = unavailable.Message;
					return true;
				case ProfileStoreBusyException:
					text = HostsText.Busy;
					return true;
				case InvalidOperationException invalid:
					// The store's own refusals, such as "the file is readable" or "there is no backup"; they carry no file content.
					App.Logger.LogWarning(ex, "The host profile store refused a change.");
					text = invalid.Message;
					return true;
				case SystemIO.IOException or UnauthorizedAccessException:
					App.Logger.LogWarning(ex, "The host profile file could not be written.");
					text = HostsText.SaveFailed;
					return true;
				default:
					text = string.Empty;
					return false;
			}
		}

		private void Store_Changed(object? sender, ProfilesChangedEventArgs e)
		{
			// The store raises this on the thread that made the change.
			_dispatcher.TryEnqueue(() =>
			{
				if (!_disposed)
					Apply(e.Snapshot, isChangeEvent: true);
			});
		}

		private void Apply(ProfileStoreSnapshot snapshot, bool isChangeEvent)
		{
			// Two writers can raise their change events in the opposite order of their writes; an older state of the same kind must not
			// replace the newer one. What an explicit read or operation returns is the state of the file now and is always shown (so a
			// file that was deleted, or replaced by an older copy, outside the application is shown as it is).
			if (isChangeEvent &&
				_snapshot is { } current &&
				snapshot.Status == current.Status &&
				snapshot.Revision < current.Revision)
			{
				return;
			}

			_snapshot = snapshot;
			Rebuild();
		}

		private void Rebuild()
		{
			var snapshot = _snapshot;

			if (snapshot is null)
			{
				Rows = [];
				TitleText = HostsText.TabHeader;
				SummaryText = string.Empty;
				CanChange = false;
				ShowReadFailureOrNothing();
				return;
			}

			CanChange = snapshot.CanWrite;
			ShowProblem(snapshot);

			var filter = FilterText.Trim();
			var page = HostListQuery.Select(snapshot.Profiles, filter, MaxVisibleRows);

			var shown = page.Shown.Select(profile => new HostRow(
				profile,
				new RelayCommand(() => EditRequested?.Invoke(this, profile)),
				new RelayCommand(() => RemoveRequested?.Invoke(this, profile))));
			Rows = new ObservableCollection<HostRow>(shown);

			TitleText = page.Total == 0 ? HostsText.TabHeader : string.Create(CultureInfo.CurrentCulture, $"{HostsText.TabHeader} ({page.Total:N0})");

			if (page.IsCut)
				SummaryText = string.Format(CultureInfo.CurrentCulture, HostsText.ShowingFirst, page.Shown.Length, page.Matched);
			else if (filter.Length > 0)
				SummaryText = string.Format(CultureInfo.CurrentCulture, HostsText.MatchCount, page.Matched, page.Total);
			else
				SummaryText = string.Empty;

			if (page.Matched > 0 || !snapshot.CanWrite)
				EmptyText = string.Empty;
			else
				EmptyText = filter.Length > 0 ? HostsText.NoMatch : HostsText.NoHosts;
		}

		private void ShowReadFailureOrNothing()
		{
			if (_readFailure is null)
			{
				HasProblem = false;
				EmptyText = HostsText.Loading;
				RestoreBackupVisibility = Visibility.Collapsed;
				StartFreshVisibility = Visibility.Collapsed;
				return;
			}

			EmptyText = string.Empty;
			HasProblem = true;
			ProblemTitle = HostsText.ReadFailedTitle;
			ProblemMessage = HostsText.ReadFailedMessage;
			RestoreBackupVisibility = Visibility.Collapsed;
			StartFreshVisibility = Visibility.Collapsed;
		}

		private void ShowProblem(ProfileStoreSnapshot snapshot)
		{
			switch (snapshot.Status)
			{
				case ProfileStoreStatus.Unreadable:
					HasProblem = true;
					ProblemTitle = HostsText.UnreadableTitle;
					ProblemMessage = snapshot.Problem ?? string.Empty;
					RestoreBackupVisibility = snapshot.BackupAvailable ? Visibility.Visible : Visibility.Collapsed;
					StartFreshVisibility = Visibility.Visible;
					break;

				case ProfileStoreStatus.NewerVersion:
					HasProblem = true;
					ProblemTitle = HostsText.NewerVersionTitle;
					ProblemMessage = HostsText.NewerVersionMessage;
					RestoreBackupVisibility = Visibility.Collapsed;
					StartFreshVisibility = Visibility.Visible;
					break;

				default:
					HasProblem = false;
					ProblemTitle = string.Empty;
					ProblemMessage = string.Empty;
					RestoreBackupVisibility = Visibility.Collapsed;
					StartFreshVisibility = Visibility.Collapsed;
					break;
			}
		}

		/// <summary>Puts the name of the field in front of a validation message, so that the user knows which entry it is about.</summary>
		private static string Describe(ProfileProblem problem)
		{
			// "Profiles[3].Name" is about "Name"; "Labels[2]" is about "Labels".
			var path = problem.Path;
			var field = path[(path.LastIndexOf('.') + 1)..];
			var bracket = field.IndexOf('[');
			if (bracket >= 0)
				field = field[..bracket];

			var header = field switch
			{
				"Name" => HostsText.NameHeader,
				"Address" => HostsText.AddressHeader,
				"Labels" => HostsText.LabelsHeader,
				"Notes" => HostsText.NotesHeader,
				"DefaultLocalFolder" => HostsText.FolderHeader,
				_ => null,
			};

			return header is null ? problem.Message : $"{header}: {problem.Message}";
		}

		/// <summary>Puts the name of the entry of a login in front of a validation message. A problem of the host itself is shown as it is.</summary>
		private static string DescribeLoginProblem(ProfileProblem problem)
		{
			// "Profiles[3].Endpoints[1].UserName" is about "UserName" of a login; "Name" without a login in front of it is the name of the host.
			var path = problem.Path;
			if (!path.Contains("Endpoints[", StringComparison.Ordinal))
				return problem.Message;

			var header = path[(path.LastIndexOf('.') + 1)..] switch
			{
				"Name" => HostsText.LoginNameHeader,
				"Host" => HostsText.LoginAddressHeader,
				"Port" => HostsText.LoginPortHeader,
				"UserName" => HostsText.LoginUserHeader,
				"Password" => HostsText.PasswordHeader,
				"KeyPassphrase" => HostsText.PassphraseHeader,
				"PrivateKeyPath" => HostsText.KeyFileHeader,
				"DefaultRemoteFolder" => HostsText.StartFolderHeader,
				"JumpHost" => HostsText.LoginJumpHostHeader,
				"Security" => HostsText.FtpSecurityHeader,
				"ServerName" => HostsText.FtpServerNameHeader,
				"RootCertificatePath" => HostsText.FtpRootCertificateHeader,
				"CertificatePin" => HostsText.FtpPinHeader,
				_ => null,
			};

			return header is null ? problem.Message : $"{header}: {problem.Message}";
		}

		/// <summary>Puts the name of the entry of a database in front of a validation message. A problem of the host itself is shown as it is.</summary>
		private static string DescribeDatabaseProblem(ProfileProblem problem)
		{
			var path = problem.Path;
			if (!path.Contains("Endpoints[", StringComparison.Ordinal))
				return problem.Message;

			var header = path[(path.LastIndexOf('.') + 1)..] switch
			{
				"Name" => HostsText.DatabaseNameHeader,
				"Host" => HostsText.DatabaseServerHeader,
				"Port" => HostsText.DatabasePortHeader,
				"UserName" => HostsText.DatabaseUserHeader,
				"Database" => HostsText.DatabaseHeader,
				"Password" => HostsText.PasswordHeader,
				"ServerName" => HostsText.DatabaseServerNameHeader,
				"RootCertificatePath" => HostsText.DatabaseRootCertificateHeader,
				"Tunnel" => HostsText.DatabaseTunnelHeader,
				_ => null,
			};

			return header is null ? problem.Message : $"{header}: {problem.Message}";
		}
	}
}
