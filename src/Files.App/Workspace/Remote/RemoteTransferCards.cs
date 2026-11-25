// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles;

namespace Files.App.Workspace.Remote
{
	/// <summary>
	/// Joins a copy or a move whose card is in the status center with the transfer to or from a server that it ends in: the bytes that were transferred fill the card, and the
	/// cancel button of the card stops the transfer that is under way, not only the items that have not started.
	/// </summary>
	/// <remarks>
	/// The file manager reaches a file of a server through the storage API (<c>CopyAsync</c> of a file, <c>CreateFileAsync</c> of a folder), which has neither a progress nor a token
	/// to hand over. The loops of <c>FilesystemOperations</c> that copy and move the items announce the card and the token they have (<see cref="Begin"/>), and the storage classes of
	/// a server pick that up where the transfer starts (<see cref="Enter"/>). A transfer that is not started by such a loop (a preview, a file opened for editing) finds nothing,
	/// and runs without a progress and with its own token, as it did before.
	/// <para>
	/// Only a loop with one item reports the bytes: for several items the card counts the items, and a bar that went back to zero for each file would say less than that.
	/// The percentage is held below 100 on purpose: a report of 100 makes the model say that the whole operation succeeded, which the file manager says itself when it has finished.
	/// </para>
	/// </remarks>
	internal static partial class RemoteTransferCards
	{
		/// <summary>The highest percentage that a transfer reports while it is under way.</summary>
		private const double MaxPercentage = 99.9;

		private static readonly AsyncLocal<Announcement?> Announced = new();

		/// <summary>
		/// Announces the card and the token of a copy or a move to the transfers that its items start, in the code that this call runs and the code that it starts. Dispose to take the
		/// announcement back, as the end of the method that made it does.
		/// </summary>
		/// <param name="progress">Where the card is told about the progress; <see langword="null"/> for none.</param>
		/// <param name="cancellationToken">The token of the card: it is canceled by its cancel button.</param>
		/// <param name="itemCount">How many items the operation has: only one is reported by the byte.</param>
		public static IDisposable Begin(IProgress<StatusCenterItemProgressModel>? progress, CancellationToken cancellationToken, int itemCount)
		{
			var previous = Announced.Value;

			Announced.Value = new Announcement(itemCount == 1 ? progress : null, cancellationToken);

			return new Withdrawal(previous);
		}

		/// <summary>
		/// Called where the transfer of a file starts. What it gives is for the transfer to use: the progress to hand to it (<see langword="null"/> when nobody is waiting for one) and
		/// the token to run it with (the one that was passed in, joined with the token of the card). Dispose it when the transfer is over.
		/// </summary>
		/// <param name="fileName">The name that the card shows for the file.</param>
		/// <param name="cancellationToken">The token that the storage operation has.</param>
		public static RemoteTransfer Enter(string fileName, CancellationToken cancellationToken)
		{
			if (Announced.Value is not { } announcement)
				return new RemoteTransfer(null, cancellationToken, null);

			CancellationTokenSource? joined = null;
			var token = cancellationToken;

			if (announcement.CancellationToken.CanBeCanceled)
			{
				joined = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, announcement.CancellationToken);
				token = joined.Token;
			}

			return new RemoteTransfer(announcement.Card is { } card ? new CardProgress(card, fileName) : null, token, joined);
		}

		private sealed record Announcement(IProgress<StatusCenterItemProgressModel>? Card, CancellationToken CancellationToken);

		private sealed partial class Withdrawal(Announcement? previous) : IDisposable
		{
			public void Dispose()
				=> Announced.Value = previous;
		}

		/// <summary>Reports the bytes of one transfer to the card, through a model of its own: the card takes the numbers of the model that reported last.</summary>
		private sealed class CardProgress(IProgress<StatusCenterItemProgressModel> card, string fileName) : IProgress<RemoteTransferProgress>
		{
			private readonly StatusCenterItemProgressModel model = new(card, enumerationCompleted: true, FileSystemStatusCode.InProgress) { FileName = fileName };

			public void Report(RemoteTransferProgress value)
			{
				// A transfer of a size that is not known cannot say how far it is: the card goes on counting items.
				if (value.Fraction is not { } fraction)
					return;

				if (value.TotalBytes is { } total)
					model.TotalSize = total;

				model.Report(Math.Min(MaxPercentage, fraction * 100));
			}
		}
	}

	/// <summary>What a transfer of a file uses: the progress to report to (if anybody listens) and the token that also stops it when the card is canceled.</summary>
	internal sealed partial class RemoteTransfer(IProgress<RemoteTransferProgress>? progress, CancellationToken cancellationToken, CancellationTokenSource? joined) : IDisposable
	{
		public IProgress<RemoteTransferProgress>? Progress { get; } = progress;

		public CancellationToken CancellationToken { get; } = cancellationToken;

		public void Dispose()
			=> joined?.Dispose();
	}
}
