// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;
using FilenQ.Profiles.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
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
		private readonly DispatcherQueue _dispatcher;
		private readonly CancellationTokenSource _lifetime = new();
		private ProfileStoreSnapshot? _snapshot;
		private string? _readFailure;
		private bool _attached;
		private bool _disposed;

		public HostsViewModel(ProfileStore store, DispatcherQueue dispatcher)
		{
			_store = store;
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
	}
}
