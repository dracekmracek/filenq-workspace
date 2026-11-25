// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote.Transfers;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using System.Globalization;

namespace Files.App.Workspace.Transfers
{
	/// <summary>
	/// What the Transfers tab shows and does: the transfers of a <see cref="TransferManager"/> as lines, a summary of them, and the commands that act on one or on all. The manager tells its changes on
	/// whatever thread made them. They are collected here and applied to the lines on the UI thread, everything that arrived since the last time in one go, so that a fast transfer cannot flood the window.
	/// It shows the details of a transfer through an event, so it holds no user interface itself.
	/// </summary>
	internal sealed partial class TransfersViewModel : ObservableObject, IDisposable
	{
		private readonly TransferManager _manager;
		private readonly DispatcherQueue _dispatcher;
		private readonly Lock _gate = new();
		private readonly Dictionary<Guid, TransferSnapshot> _pending = [];
		private readonly HashSet<Guid> _removed = [];
		private readonly Dictionary<Guid, TransferRow> _rowsById = [];
		private bool _flushQueued;
		private bool _attached;
		private bool _disposed;

		public TransfersViewModel(TransferManager manager, DispatcherQueue dispatcher)
		{
			_manager = manager;
			_dispatcher = dispatcher;

			CancelAllCommand = new RelayCommand(() => _manager.CancelAll(), () => CanCancelAll);
			RetryFailedCommand = new RelayCommand(() => _manager.RetryFailed(), () => CanRetryFailed);
			ClearFinishedCommand = new RelayCommand(() => _manager.RemoveFinished(), () => CanClearFinished);
		}

		/// <summary>Raised when the user asks for the details of a transfer: the entries that failed or were left out. The view shows them.</summary>
		public event EventHandler<TransferSnapshot>? DetailsRequested;

		/// <summary>The lines, in the order the transfers were added.</summary>
		public ObservableCollection<TransferRow> Rows { get; } = [];

		public RelayCommand CancelAllCommand { get; }

		public RelayCommand RetryFailedCommand { get; }

		public RelayCommand ClearFinishedCommand { get; }

		private string _summaryText = string.Empty;
		public string SummaryText
		{
			get => _summaryText;
			private set => SetProperty(ref _summaryText, value);
		}

		private bool _canCancelAll;
		public bool CanCancelAll
		{
			get => _canCancelAll;
			private set
			{
				if (SetProperty(ref _canCancelAll, value))
					CancelAllCommand.NotifyCanExecuteChanged();
			}
		}

		private bool _canRetryFailed;
		public bool CanRetryFailed
		{
			get => _canRetryFailed;
			private set
			{
				if (SetProperty(ref _canRetryFailed, value))
					RetryFailedCommand.NotifyCanExecuteChanged();
			}
		}

		private bool _canClearFinished;
		public bool CanClearFinished
		{
			get => _canClearFinished;
			private set
			{
				if (SetProperty(ref _canClearFinished, value))
					ClearFinishedCommand.NotifyCanExecuteChanged();
			}
		}

		private Visibility _emptyVisibility = Visibility.Visible;
		public Visibility EmptyVisibility
		{
			get => _emptyVisibility;
			private set => SetProperty(ref _emptyVisibility, value);
		}

		/// <summary>Starts to follow the manager and shows its transfers as they are now. Called when the page is loaded into the window.</summary>
		public void Attach()
		{
			if (_disposed || _attached)
				return;

			_attached = true;

			// The changes are followed before the transfers are read: a change that happens in between is told after the read, and shows the newer state.
			_manager.Changed += Manager_Changed;

			Resync(_manager.GetTransfers());
		}

		/// <summary>Stops following the manager. Called when the page leaves the window (a tab that is not selected is detached); what changes meanwhile is read again on <see cref="Attach"/>.</summary>
		public void Detach()
		{
			if (!_attached)
				return;

			_manager.Changed -= Manager_Changed;
			_attached = false;

			lock (_gate)
			{
				_pending.Clear();
				_removed.Clear();
			}
		}

		public void Dispose()
		{
			if (_disposed)
				return;

			_disposed = true;
			Detach();
		}

		private void Manager_Changed(object? sender, TransferChangedEventArgs e)
		{
			lock (_gate)
			{
				if (!_attached)
					return;

				var id = e.Transfer.Id;

				if (e.Change is TransferChange.Removed)
				{
					_pending.Remove(id);
					_removed.Add(id);
				}
				else if (!_removed.Contains(id))
				{
					_pending[id] = e.Transfer;
				}

				if (_flushQueued)
					return;

				_flushQueued = true;
			}

			// The queue is told by the thread that made the change, which may be any; the lines belong to the UI thread.
			if (!_dispatcher.TryEnqueue(Flush))
			{
				lock (_gate)
					_flushQueued = false;
			}
		}

		private void Flush()
		{
			Guid[] removed;
			TransferSnapshot[] changed;

			lock (_gate)
			{
				removed = [.. _removed];
				changed = [.. _pending.Values];
				_removed.Clear();
				_pending.Clear();
				_flushQueued = false;
			}

			if (_disposed || !_attached)
				return;

			foreach (var id in removed)
				RemoveRow(id);

			// The ones that are new join the list in the order they were added.
			foreach (var snapshot in changed.OrderBy(static snapshot => snapshot.QueuedAt))
				Upsert(snapshot);

			RefreshSummary();
		}

		private void Resync(IReadOnlyList<TransferSnapshot> all)
		{
			HashSet<Guid> present = [];

			foreach (var snapshot in all)
			{
				present.Add(snapshot.Id);
				Upsert(snapshot);
			}

			foreach (var id in _rowsById.Keys.Where(id => !present.Contains(id)).ToArray())
				RemoveRow(id);

			RefreshSummary();
		}

		private void Upsert(TransferSnapshot snapshot)
		{
			if (_rowsById.TryGetValue(snapshot.Id, out var row))
			{
				row.Update(snapshot);

				return;
			}

			row = CreateRow(snapshot);
			_rowsById[snapshot.Id] = row;
			Rows.Add(row);
		}

		private void RemoveRow(Guid id)
		{
			if (_rowsById.Remove(id, out var row))
				Rows.Remove(row);
		}

		private TransferRow CreateRow(TransferSnapshot snapshot)
		{
			var id = snapshot.Id;

			return new TransferRow(
				snapshot,
				new RelayCommand(() => _manager.Cancel(id)),
				new RelayCommand(() => _manager.Retry(id)),
				new RelayCommand(() => _manager.Remove(id)),
				new RelayCommand(() => ShowDetails(id)));
		}

		private void ShowDetails(Guid id)
		{
			if (_rowsById.TryGetValue(id, out var row))
				DetailsRequested?.Invoke(this, row.Snapshot);
		}

		private void RefreshSummary()
		{
			int running = 0, waiting = 0, failed = 0, done = 0, canceled = 0;
			double speed = 0;

			foreach (var row in Rows)
			{
				var snapshot = row.Snapshot;

				switch (snapshot.State)
				{
					case TransferState.Connecting:
					case TransferState.Running:
						running++;
						speed += snapshot.BytesPerSecond ?? 0;
						break;
					case TransferState.Queued:
						waiting++;
						break;
					case TransferState.Failed:
					case TransferState.CompletedWithErrors:
						failed++;
						break;
					case TransferState.Completed:
						done++;
						break;
					case TransferState.Canceled:
						canceled++;
						break;
				}
			}

			List<string> parts = [];

			if (running > 0)
				parts.Add(string.Format(CultureInfo.CurrentCulture, TransfersText.SummaryRunning, running));

			if (waiting > 0)
				parts.Add(string.Format(CultureInfo.CurrentCulture, TransfersText.SummaryWaiting, waiting));

			if (failed > 0)
				parts.Add(string.Format(CultureInfo.CurrentCulture, TransfersText.SummaryFailed, failed));

			if (done > 0)
				parts.Add(string.Format(CultureInfo.CurrentCulture, TransfersText.SummaryDone, done));

			if (canceled > 0)
				parts.Add(string.Format(CultureInfo.CurrentCulture, TransfersText.SummaryCanceled, canceled));

			if (speed > 0)
				parts.Add(string.Format(CultureInfo.CurrentCulture, TransfersText.SummarySpeed, speed.ToSizeString()));

			SummaryText = string.Join(", ", parts);
			CanCancelAll = running + waiting > 0;
			CanRetryFailed = failed > 0;
			CanClearFinished = failed + done + canceled > 0;
			EmptyVisibility = Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
		}
	}
}
