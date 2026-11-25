// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote;
using FilenQ.Remote.Transfers;
using Microsoft.UI.Xaml;
using System.Globalization;
using System.Windows.Input;

namespace Files.App.Workspace.Transfers
{
	/// <summary>
	/// One line of the list of transfers: the texts and numbers it shows, worked out from the snapshot of the transfer each time the queue tells that it changed, and the commands of its buttons.
	/// It changes in place, so that the list does not rebuild its lines for every report of progress. Used on the UI thread only.
	/// </summary>
	internal sealed partial class TransferRow : ObservableObject
	{
		private const string DownloadGlyph = "\uE896";

		private const string UploadGlyph = "\uE898";

		public TransferRow(TransferSnapshot snapshot, ICommand cancelCommand, ICommand retryCommand, ICommand removeCommand, ICommand detailsCommand)
		{
			Snapshot = snapshot;
			Id = snapshot.Id;
			Name = snapshot.Request.Name;
			DirectionGlyph = snapshot.Request.Direction is TransferDirection.Download ? DownloadGlyph : UploadGlyph;
			Route = DescribeRoute(snapshot.Request);
			CancelCommand = cancelCommand;
			RetryCommand = retryCommand;
			RemoveCommand = removeCommand;
			DetailsCommand = detailsCommand;

			Update(snapshot);
		}

		public Guid Id { get; }

		/// <summary>The transfer as the queue told it last.</summary>
		public TransferSnapshot Snapshot { get; private set; }

		public string Name { get; }

		public string DirectionGlyph { get; }

		/// <summary>Where the data comes from and where it goes.</summary>
		public string Route { get; }

		public ICommand CancelCommand { get; }

		public ICommand RetryCommand { get; }

		public ICommand RemoveCommand { get; }

		public ICommand DetailsCommand { get; }

		private string _stateText = string.Empty;
		public string StateText
		{
			get => _stateText;
			private set => SetProperty(ref _stateText, value);
		}

		private string _detailText = string.Empty;
		public string DetailText
		{
			get => _detailText;
			private set => SetProperty(ref _detailText, value);
		}

		private string _currentText = string.Empty;
		public string CurrentText
		{
			get => _currentText;
			private set
			{
				if (SetProperty(ref _currentText, value))
					OnPropertyChanged(nameof(CurrentVisibility));
			}
		}

		public Visibility CurrentVisibility
			=> CurrentText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

		private string _issueText = string.Empty;
		public string IssueText
		{
			get => _issueText;
			private set
			{
				if (SetProperty(ref _issueText, value))
					OnPropertyChanged(nameof(IssueVisibility));
			}
		}

		public Visibility IssueVisibility
			=> IssueText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

		private double _progressValue;
		/// <summary>How far the transfer is, from 0 to 100; meaningful when <see cref="IsIndeterminate"/> is false.</summary>
		public double ProgressValue
		{
			get => _progressValue;
			private set => SetProperty(ref _progressValue, value);
		}

		private bool _isIndeterminate;
		/// <summary>True while the end cannot be told: a connection that is being made, or a folder (it is planned while it is moved).</summary>
		public bool IsIndeterminate
		{
			get => _isIndeterminate;
			private set => SetProperty(ref _isIndeterminate, value);
		}

		private Visibility _progressVisibility = Visibility.Collapsed;
		public Visibility ProgressVisibility
		{
			get => _progressVisibility;
			private set => SetProperty(ref _progressVisibility, value);
		}

		private Visibility _cancelVisibility = Visibility.Collapsed;
		public Visibility CancelVisibility
		{
			get => _cancelVisibility;
			private set => SetProperty(ref _cancelVisibility, value);
		}

		private Visibility _retryVisibility = Visibility.Collapsed;
		public Visibility RetryVisibility
		{
			get => _retryVisibility;
			private set => SetProperty(ref _retryVisibility, value);
		}

		private Visibility _removeVisibility = Visibility.Collapsed;
		public Visibility RemoveVisibility
		{
			get => _removeVisibility;
			private set => SetProperty(ref _removeVisibility, value);
		}

		private Visibility _detailsVisibility = Visibility.Collapsed;
		public Visibility DetailsVisibility
		{
			get => _detailsVisibility;
			private set => SetProperty(ref _detailsVisibility, value);
		}

		/// <summary>Takes what the queue told about the transfer now.</summary>
		public void Update(TransferSnapshot snapshot)
		{
			Snapshot = snapshot;

			var state = snapshot.State;
			var running = state is TransferState.Connecting or TransferState.Running;
			var fraction = snapshot.Progress.Fraction;

			StateText = DescribeState(snapshot);
			DetailText = DescribeDetail(snapshot);
			CurrentText = running && snapshot.Request.Kind is TransferItemKind.Folder && snapshot.Progress.CurrentFile is { Length: > 0 } current
				? SystemIO.Path.GetFileName(current)
				: string.Empty;
			IssueText = DescribeIssue(snapshot);
			ProgressValue = fraction is { } done ? done * 100 : 0;
			IsIndeterminate = state is TransferState.Connecting || (state is TransferState.Running && fraction is null);
			ProgressVisibility = running ? Visibility.Visible : Visibility.Collapsed;
			CancelVisibility = snapshot.CanCancel ? Visibility.Visible : Visibility.Collapsed;
			RetryVisibility = snapshot.CanRetry ? Visibility.Visible : Visibility.Collapsed;
			RemoveVisibility = snapshot.IsFinished ? Visibility.Visible : Visibility.Collapsed;
			DetailsVisibility = snapshot.Outcome is { } outcome && (outcome.FailuresTotal > 0 || outcome.SkippedTotal > 0) ? Visibility.Visible : Visibility.Collapsed;
		}

		/// <summary>
		/// A list item that is not a control is announced from its text; without this a screen reader would read the name of the type.
		/// </summary>
		public override string ToString()
			=> $"{Name}, {StateText}";

		private static string DescribeRoute(TransferRequest request)
		{
			var remote = Format(TransfersText.OnServer, request.Target.DisplayName, request.RemotePath);

			return request.Direction is TransferDirection.Download
				? Format(TransfersText.FromTo, remote, request.LocalPath)
				: Format(TransfersText.FromTo, request.LocalPath, remote);
		}

		private static string DescribeState(TransferSnapshot snapshot)
			=> snapshot.State switch
			{
				TransferState.Queued when snapshot.RetryAt is { } at => Format(TransfersText.StateRetrying, at.ToLocalTime().ToString("T", CultureInfo.CurrentCulture)),
				TransferState.Queued => TransfersText.StateWaiting,
				TransferState.Connecting => TransfersText.StateConnecting,
				TransferState.Running => TransfersText.StateRunning,
				TransferState.Completed => TransfersText.StateCompleted,
				TransferState.CompletedWithErrors => TransfersText.StateCompletedWithErrors,
				TransferState.Failed => TransfersText.StateFailed,
				TransferState.Canceled => TransfersText.StateCanceled,
				_ => string.Empty,
			};

		private static string DescribeDetail(TransferSnapshot snapshot)
		{
			List<string> parts = [];
			var isFolder = snapshot.Request.Kind is TransferItemKind.Folder;

			if (snapshot.Outcome is { } outcome)
			{
				if (outcome.BytesTransferred > 0)
					parts.Add(outcome.BytesTransferred.ToSizeString());

				if (isFolder)
				{
					parts.Add(Format(TransfersText.FilesDone, outcome.FilesTransferred));

					if (outcome.FoldersCreated > 0)
						parts.Add(Format(TransfersText.FoldersCreated, outcome.FoldersCreated));
				}

				if (outcome.SkippedTotal > 0)
					parts.Add(Format(TransfersText.FilesSkipped, outcome.SkippedTotal));

				if (outcome.FailuresTotal > 0)
					parts.Add(Format(TransfersText.FilesFailed, outcome.FailuresTotal));

				if (outcome.ResumedFromBytes > 0)
					parts.Add(Format(TransfersText.Resumed, outcome.ResumedFromBytes.ToSizeString()));
			}
			else
			{
				var progress = snapshot.Progress;

				if (progress.TotalBytes is { } total)
					parts.Add(Format(TransfersText.BytesOfTotal, progress.BytesTransferred.ToSizeString(), total.ToSizeString()));
				else if (progress.BytesTransferred > 0)
					parts.Add(progress.BytesTransferred.ToSizeString());

				if (snapshot.BytesPerSecond is { } speed)
					parts.Add(Format(TransfersText.PerSecond, speed.ToSizeString()));

				if (TransferEstimate.RemainingTime(progress, snapshot.BytesPerSecond) is { } left)
					parts.Add(Format(TransfersText.TimeLeft, FormatDuration(left)));

				if (isFolder)
				{
					if (progress.FilesCompleted > 0)
						parts.Add(Format(TransfersText.FilesDone, progress.FilesCompleted));

					if (progress.FilesSkipped > 0)
						parts.Add(Format(TransfersText.FilesSkipped, progress.FilesSkipped));

					if (progress.FilesFailed > 0)
						parts.Add(Format(TransfersText.FilesFailed, progress.FilesFailed));
				}
			}

			return string.Join(", ", parts);
		}

		/// <summary>Why the transfer failed, or why its last try did while it waits for the next one. Only the words of <see cref="RemoteFailureDescription"/> are shown, never those of an exception.</summary>
		private static string DescribeIssue(TransferSnapshot snapshot)
		{
			if (snapshot.Failure is not { } failure)
				return string.Empty;

			var description = RemoteFailureDescription.DescribeTransfer(failure);

			return snapshot.State is TransferState.Failed
				? $"{description.Title}: {description.Message}"
				: Format(TransfersText.LastFailure, description.Title);
		}

		private static string FormatDuration(TimeSpan time)
			=> string.Create(CultureInfo.InvariantCulture, $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}");

		private static string Format(string format, params object[] arguments)
			=> string.Format(CultureInfo.CurrentCulture, format, arguments);
	}
}
