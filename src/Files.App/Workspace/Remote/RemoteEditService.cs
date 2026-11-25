// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote;
using FilenQ.RemoteFiles;
using Microsoft.Extensions.Logging;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using System.Globalization;
using System.Runtime.CompilerServices;
using Windows.Storage;

namespace Files.App.Workspace.Remote
{
	/// <summary>Where opening a file of a server leads on: the file to give to the rest of the opening, and whether the person chooses the program.</summary>
	/// <param name="Path">The working copy on this computer.</param>
	/// <param name="UsePicker">True when the program is not the registered one but one that the person picks.</param>
	internal sealed record RemoteOpening(string Path, bool UsePicker);

	/// <summary>
	/// Opens a file of a server in the program that is registered for it: the file is fetched into a working copy on this computer, the rest of the opening goes on with
	/// that copy as with any local file, and what a program saves in it is sent back to the server by itself (see <see cref="RemoteEditHost"/>). A change that the server
	/// received from somebody else meanwhile is never overwritten without asking; a save that fails is told, and tried again.
	/// </summary>
	/// <remarks>
	/// Files that would run when opened are not opened: a program, an installer or a shortcut is refused, and a script is shown in an editor and not run (see
	/// <see cref="RemoteOpenPolicy"/>). The working copy is marked as coming from the Internet, so that Windows and Office treat it with the care they take for a download.
	/// </remarks>
	internal static class RemoteEditService
	{
		private const string FolderName = "FilenQ";

		private const string WorkFolderName = "edits";

		/// <summary>How long the application waits at its end for the changes that have not been sent.</summary>
		private static readonly TimeSpan FlushTimeout = TimeSpan.FromSeconds(10);

		/// <summary>How long the end of the process waits for the host to remove the working copies that have no changes.</summary>
		private static readonly TimeSpan CleanUpTimeout = TimeSpan.FromSeconds(3);

		/// <summary>How long after the start the application waits before it looks at what an earlier run left behind: the window and the shell come first.</summary>
		private static readonly TimeSpan RecoveryDelay = TimeSpan.FromSeconds(3);

		/// <summary>The most files with changes that were not sent that are asked about at one start; the others are asked about at the next.</summary>
		private const int MaxQuestions = 5;

		private static int recoveryStarted;

		private static readonly Lazy<RemoteEditHost> Shared = new(Create, LazyThreadSafetyMode.ExecutionAndPublication);

		/// <summary>The edits that the person was told were saved: a notice for every save of a file would be one for every Ctrl+S.</summary>
		private static readonly ConditionalWeakTable<RemoteEdit, object> SavedTold = new();

		private static readonly object Marker = new();

		/// <summary>The edits that the person was asked about writing into the file: they are asked once, whatever the answer was.</summary>
		private static readonly ConditionalWeakTable<RemoteEdit, object> InPlaceAsked = new();

		/// <summary>The edits that a question about a conflict is open for: the same question is not asked twice.</summary>
		private static readonly HashSet<RemoteEdit> Deciding = [];

		private static string WorkFolder
			=> SystemIO.Path.Combine(ApplicationData.Current.LocalFolder.Path, FolderName, WorkFolderName);

		/// <summary>
		/// Fetches the file at <paramref name="path"/> and returns what the rest of the opening goes on with, or <see langword="null"/> when there is nothing more to do:
		/// the file was refused or could not be fetched (the person was told), a conflict was not decided, or the file was opened here (a script in an editor).
		/// Nothing here throws.
		/// </summary>
		/// <param name="path">The explorer path of the file: <c>sftp://</c>, <c>ftpes://</c>, <c>ftps://</c> or <c>ftp-insecure://</c> and the address of the server.</param>
		/// <param name="openViaApplicationPicker">The person asked to choose the program.</param>
		public static async Task<RemoteOpening?> PrepareAsync(string path, bool openViaApplicationPicker)
		{
			try
			{
				if (!RemoteExplorerPaths.TryParse(path, out var address) || address.Path is not { Length: > 0 } remotePath)
				{
					await RemoteFailureDialogs.TellOpeningNotAvailableAsync();

					return null;
				}

				var name = RemotePaths.GetName(remotePath);
				var kind = RemoteOpenPolicy.Classify(name);

				if (kind is RemoteOpenKind.Program)
				{
					await RemoteInteraction.Instance.TellOnceAsync(
						RemoteText.ProgramNotOpenedTitle,
						string.Format(CultureInfo.CurrentCulture, RemoteText.ProgramNotOpenedMessage, name),
						CancellationToken.None);

					return null;
				}

				var target = await RemoteSessionService.ResolveAsync(address, CancellationToken.None);
				var edit = await Shared.Value.OpenAsync(target, remotePath, progress: null, CancellationToken.None);

				// Opened again while a conflict waits for a decision: the question is asked again, because "decide later" was the answer before.
				if (edit.State is RemoteEditState.Conflict && !await DecideConflictAsync(edit))
					return null;

				if (kind is RemoteOpenKind.Script && !openViaApplicationPicker)
				{
					// A script is shown in an editor and never run. The "edit" verb says which editor the system has for this kind of file; where there is none, the person chooses.
					return await Utils.Shell.ContextMenu.InvokeVerb("edit", edit.LocalPath) ? null : new RemoteOpening(edit.LocalPath, UsePicker: true);
				}

				return new RemoteOpening(edit.LocalPath, openViaApplicationPicker);
			}
			catch (OperationCanceledException)
			{
				// A question of the connection was declined: the person chose not to connect.
				return null;
			}
			catch (Exception ex) when (ex is RemoteConnectionException or RemoteFileException or RemoteEditException or SystemIO.IOException or UnauthorizedAccessException)
			{
				App.Logger.LogWarning(ex, "A file of a server could not be fetched to be opened.");

				await TellFailureAsync(RemoteText.OpenFailedTitle, ex);

				return null;
			}
			catch (Exception ex)
			{
				App.Logger.LogError(ex, "Opening a file of a server failed unexpectedly.");

				return null;
			}
		}

		/// <summary>
		/// Sends the changes of every open file now, for the moment before the application ends, and tells the person about those that could not be sent (they are kept).
		/// Does nothing when no file of a server was opened. Nothing here throws.
		/// </summary>
		public static async Task FlushAsync()
		{
			if (!Shared.IsValueCreated)
				return;

			try
			{
				using var timeout = new CancellationTokenSource(FlushTimeout);
				var left = await Shared.Value.FlushAsync(timeout.Token);

				if (left.Count > 0)
					ShowToast(RemoteText.EditsKeptTitle, string.Format(CultureInfo.CurrentCulture, RemoteText.EditsKeptMessage, left.Count, WorkFolder));
			}
			catch (OperationCanceledException)
			{
				ShowToast(RemoteText.EditsKeptTitle, string.Format(CultureInfo.CurrentCulture, RemoteText.EditsMayBeKeptMessage, WorkFolder));
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "The changes of remote files could not be sent before the application ended.");
			}
		}

		/// <summary>
		/// Sees to the working copies that an earlier run of the application left behind (it crashed, or ended while a save could not be made). Changes that were not sent are
		/// offered to be sent and are never thrown away unless the person says so twice; a copy without changes that a program may still have open is taken up again, so that
		/// what the program saves into it is sent; a folder that holds nothing of value is removed. Called once, a moment after the start. Nothing here throws.
		/// </summary>
		public static async Task RecoverAsync()
		{
			if (Interlocked.Exchange(ref recoveryStarted, 1) is 1)
				return;

			try
			{
				await Task.Delay(RecoveryDelay);

				var leftovers = await RemoteEditRecovery.FindAsync(WorkFolder, CancellationToken.None);
				var unsent = new List<RemoteEditLeftover>();
				var unreadable = new List<RemoteEditLeftover>();

				foreach (var leftover in leftovers)
				{
					switch (leftover.Kind)
					{
						case RemoteEditLeftoverKind.Unchanged:
							await TakeUpUnchangedAsync(leftover);

							break;

						case RemoteEditLeftoverKind.CopyMissing:
						case RemoteEditLeftoverKind.Unfinished:
							// Nothing of value is in them, and nobody holds them.
							_ = await RemoteEditRecovery.DiscardAsync(leftover, WorkFolder, cancellationToken: CancellationToken.None);

							break;

						case RemoteEditLeftoverKind.Unsent:
							unsent.Add(leftover);

							break;

						case RemoteEditLeftoverKind.Unreadable:
							unreadable.Add(leftover);

							break;
					}
				}

				if (unreadable.Count > 0)
				{
					App.Logger.LogWarning("{Count} working folders of remote files cannot be read or trusted: {Problem}", unreadable.Count, unreadable[0].Problem);

					await RemoteInteraction.Instance.TellAsync(
						RemoteText.LeftoverUnreadableTitle,
						string.Format(CultureInfo.CurrentCulture, RemoteText.LeftoverUnreadableMessage, unreadable.Count, WorkFolder, unreadable[0].Problem),
						CancellationToken.None);
				}

				await OfferUnsentAsync(unsent);
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "The working copies that an earlier run of the application left behind could not be looked at.");
			}
		}

		/// <summary>
		/// A copy that is what the server has: taken up again when its login is known, so that a program that was open before the application ended can still save into it;
		/// else removed. Removing looks at the folder again and does not remove what has changed or cannot be read since.
		/// </summary>
		private static async Task TakeUpUnchangedAsync(RemoteEditLeftover leftover)
		{
			try
			{
				if (await ResolveLoginAsync(leftover) is { } target)
					_ = await Shared.Value.RecoverAsync(leftover, target, CancellationToken.None);
				else
					_ = await RemoteEditRecovery.DiscardAsync(leftover, WorkFolder, cancellationToken: CancellationToken.None);
			}
			catch (RemoteEditException ex) when (ex.Reason is RemoteEditFailure.AlreadyOpen or RemoteEditFailure.FolderInUse)
			{
				// The file is open in this run already, or another run has the folder: it is theirs.
				App.Logger.LogInformation("A working copy of a file of a server that had no changes is in use already.");
			}
			catch (Exception ex)
			{
				App.Logger.LogInformation(ex, "A working copy of a file of a server that had no changes could not be taken up again.");

				try
				{
					_ = await RemoteEditRecovery.DiscardAsync(leftover, WorkFolder, cancellationToken: CancellationToken.None);
				}
				catch (Exception removing)
				{
					App.Logger.LogInformation(removing, "A working copy of a file of a server that had no changes could not be removed.");
				}
			}
		}

		/// <summary>Asks about the files with changes that were not sent, one after the other; a few at a time, so that a long list is not a wall of questions.</summary>
		private static async Task OfferUnsentAsync(List<RemoteEditLeftover> unsent)
		{
			for (var index = 0; index < unsent.Count; index++)
			{
				if (index == MaxQuestions)
				{
					await RemoteInteraction.Instance.TellAsync(
						RemoteText.UnsentTitle,
						string.Format(CultureInfo.CurrentCulture, RemoteText.UnsentMoreMessage, unsent.Count - index, WorkFolder),
						CancellationToken.None);

					return;
				}

				await OfferAsync(unsent[index]);
			}
		}

		private static async Task OfferAsync(RemoteEditLeftover leftover)
		{
			var name = RemotePaths.GetName(leftover.RemotePath ?? string.Empty);

			try
			{
				if (await ResolveLoginAsync(leftover) is not { } target)
				{
					// Not sent to a server that is guessed: the folder stays, and the person is told where it is.
					await RemoteInteraction.Instance.TellAsync(
						RemoteText.UnsentUnknownServerTitle,
						string.Format(CultureInfo.CurrentCulture, RemoteText.UnsentUnknownServerMessage, name, leftover.Folder),
						CancellationToken.None);

					return;
				}

				switch (await RemoteInteraction.Instance.AskUnsentAsync(leftover, target.DisplayName, CancellationToken.None))
				{
					case RemoteUnsentChoice.SendNow:
						await SendAsync(leftover, target, name);

						break;

					case RemoteUnsentChoice.Discard:
						if (await RemoteInteraction.Instance.ConfirmDiscardAsync(name, CancellationToken.None)
							&& !await RemoteEditRecovery.DiscardAsync(leftover, WorkFolder, discardChanges: true, CancellationToken.None))
						{
							await RemoteInteraction.Instance.TellAsync(
								RemoteText.UnsentDiscardFailedTitle,
								string.Format(CultureInfo.CurrentCulture, RemoteText.UnsentDiscardFailedMessage, name, leftover.Folder),
								CancellationToken.None);
						}

						break;
				}
			}
			catch (OperationCanceledException)
			{
				// The window is closing: the question comes back at the next start.
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "Changes to a file of a server that were not sent could not be offered.");
			}
		}

		/// <summary>
		/// Takes the changes up as an edit again and sends them. That the changes are on the server, that they are not because the server is away, and that the file was
		/// changed there meanwhile is told by the events of the host, as for any edit.
		/// </summary>
		private static async Task SendAsync(RemoteEditLeftover leftover, RemoteTarget target, string name)
		{
			RemoteEdit edit;

			try
			{
				edit = await Shared.Value.RecoverAsync(leftover, target, CancellationToken.None);
			}
			catch (Exception ex) when (ex is RemoteEditException or ArgumentException)
			{
				App.Logger.LogWarning(ex, "Changes to a file of a server that were not sent could not be taken up.");

				await RemoteInteraction.Instance.TellAsync(
					RemoteText.UnsentNotTakenUpTitle,
					string.Format(CultureInfo.CurrentCulture, RemoteText.UnsentNotTakenUpMessage, name, leftover.Folder),
					CancellationToken.None);

				return;
			}

			try
			{
				_ = await edit.SaveAsync(CancellationToken.None);
			}
			catch (OperationCanceledException)
			{
				// A question of the connection was declined: the changes stay, and they are sent again by themselves.
			}
			catch (Exception ex) when (ex is RemoteConnectionException or RemoteFileException or RemoteEditException or SystemIO.IOException or UnauthorizedAccessException)
			{
				App.Logger.LogWarning(ex, "Changes to a file of a server that an earlier run did not send could not be sent now either.");
			}
		}

		/// <summary>The login that the note of a working folder names, or <see langword="null"/> when it names none (it is empty, or is no address).</summary>
		private static async Task<RemoteTarget?> ResolveLoginAsync(RemoteEditLeftover leftover)
			=> leftover.Context is { Length: > 0 } context && RemoteUrl.TryParse(context, out var address, out _)
				? await RemoteSessionService.ResolveAsync(address, CancellationToken.None)
				: null;

		private static RemoteEditHost Create()
		{
			var host = new RemoteEditHost(
				(target, token) => RemoteSessionService.LeaseTransferAsync(target, token),
				new RemoteEditHostOptions { WorkFolder = WorkFolder },
				logger: App.Logger);

			host.Changed += OnChanged;

			// The working copies without changes hold the content of server files, so they do not outlive the process; those with changes stay.
			AppDomain.CurrentDomain.ProcessExit += (_, _) => CleanUp(host);

			return host;
		}

		private static void CleanUp(RemoteEditHost host)
		{
			try
			{
				_ = host.DisposeAsync().AsTask().Wait(CleanUpTimeout);
			}
			catch (Exception ex) when (ex is AggregateException or ObjectDisposedException)
			{
				// The process ends; what is left is what a crash would have left, and the next run does not depend on it.
			}
		}

		/// <summary>Runs on whatever thread made the change; the work that needs the person goes to the background.</summary>
		private static void OnChanged(object? sender, RemoteEditChangedEventArgs args)
		{
			var edit = args.Edit;

			switch (args.Change)
			{
				case RemoteEditChange.Opened:
					MarkAsDownloaded(edit.LocalPath);

					break;

				case RemoteEditChange.Saved:
					if (SavedTold.TryAdd(edit, Marker))
						ShowToast(RemoteText.EditSavedTitle, string.Format(CultureInfo.CurrentCulture, RemoteText.EditSavedMessage, RemotePaths.GetName(edit.RemotePath)));

					break;

				case RemoteEditChange.SaveFailed:
					// A server that does not let the user create a file in the folder cannot take the usual save, which replaces the file. Writing into the file is possible and has a cost, so the person decides.
					if (edit.CanWriteInPlace && InPlaceAsked.TryAdd(edit, Marker))
						_ = OfferWriteInPlaceAsync(edit, args.Error);
					else
						ShowSaveFailedToast(edit, args.Error);

					break;

				case RemoteEditChange.Conflict:
					_ = DecideConflictAsync(edit);

					break;
			}
		}

		private static void ShowSaveFailedToast(RemoteEdit edit, Exception? error)
		{
			var reason = error is null ? string.Empty : RemoteFailureDescription.DescribeFile(error).Title + ".";

			ShowToast(
				RemoteText.EditSaveFailedTitle,
				string.Format(CultureInfo.CurrentCulture, RemoteText.EditSaveFailedMessage, RemotePaths.GetName(edit.RemotePath), reason));
		}

		/// <summary>
		/// Explains why the changes could not be saved and what writing into the file means, and does it when the person agrees. When the person does not, the usual toast says that the
		/// changes are not on the server yet. What a save that the person agreed to ends in (saved, conflict, failed again) is told by the events of the host, as for any save; what
		/// is not (the file refuses to be written too) is told here. Nothing here throws.
		/// </summary>
		private static async Task OfferWriteInPlaceAsync(RemoteEdit edit, Exception? error)
		{
			try
			{
				if (!await RemoteInteraction.Instance.AskWriteInPlaceAsync(RemotePaths.GetName(edit.RemotePath), edit.Target.DisplayName, CancellationToken.None))
				{
					ShowSaveFailedToast(edit, error);

					return;
				}

				_ = await edit.AllowWriteInPlaceAsync(CancellationToken.None);
			}
			catch (InvalidOperationException)
			{
				// Nothing is held back any more: the usual save worked again while the question was open, or the file was closed.
				App.Logger.LogInformation("Writing into a file of a server was not needed any more when the person agreed to it.");
			}
			catch (OperationCanceledException)
			{
				// The window is closing, or a question of the connection was declined: the changes stay, and they are sent again by themselves.
			}
			catch (RemoteFileException ex) when (ex.Reason is RemoteFailureReason.PermissionDenied)
			{
				App.Logger.LogWarning("The server does not let the changes to a file be written into the file either.");

				await RemoteInteraction.Instance.TellAsync(
					RemoteText.WriteInPlaceFailedTitle,
					string.Format(CultureInfo.CurrentCulture, RemoteText.WriteInPlaceRefusedMessage, RemotePaths.GetName(edit.RemotePath)),
					CancellationToken.None);
			}
			catch (Exception ex) when (ex is RemoteConnectionException or RemoteFileException or RemoteEditException or SystemIO.IOException or UnauthorizedAccessException)
			{
				App.Logger.LogWarning(ex, "The changes to a file of a server could not be written into the file.");

				await TellFailureAsync(RemoteText.WriteInPlaceFailedTitle, ex);
			}
			catch (Exception ex)
			{
				App.Logger.LogError(ex, "Writing the changes into a file of a server failed unexpectedly.");
			}
		}

		/// <summary>
		/// Asks what to do with the conflict of <paramref name="edit"/> and does it. Returns <see langword="true"/> when the conflict is decided; the question is open
		/// once for each file, and what goes wrong is told. Nothing here throws.
		/// </summary>
		private static async Task<bool> DecideConflictAsync(RemoteEdit edit)
		{
			lock (Deciding)
			{
				if (!Deciding.Add(edit))
					return false;
			}

			try
			{
				var serverNow = await edit.InspectRemoteAsync(CancellationToken.None);
				var choice = await RemoteInteraction.Instance.AskConflictAsync(RemotePaths.GetName(edit.RemotePath), serverNow, CancellationToken.None);

				switch (choice)
				{
					case RemoteConflictChoice.KeepServersAndSaveMine:
						{
							var copy = await edit.SaveCopyBesideAsync(RemoteText.ConflictCopyLabel, CancellationToken.None);
							_ = await edit.ResolveConflictAsync(RemoteEditResolution.TakeRemote, CancellationToken.None);

							await RemoteInteraction.Instance.TellAsync(
								RemoteText.ConflictCopySavedTitle,
								string.Format(CultureInfo.CurrentCulture, RemoteText.ConflictCopySavedMessage, RemotePaths.GetName(copy)),
								CancellationToken.None);

							break;
						}

					case RemoteConflictChoice.ReplaceServers:
						_ = await edit.ResolveConflictAsync(RemoteEditResolution.OverwriteRemote, CancellationToken.None);

						break;

					default:
						return false;
				}

				// The server can have changed once more while the person decided: that is another conflict, and another question.
				return edit.State is not RemoteEditState.Conflict;
			}
			catch (OperationCanceledException)
			{
				return false;
			}
			catch (Exception ex) when (ex is RemoteConnectionException or RemoteFileException or RemoteEditException or SystemIO.IOException or UnauthorizedAccessException or ArgumentException)
			{
				App.Logger.LogWarning(ex, "The decision about a file that changed on the server could not be carried out.");

				await TellFailureAsync(RemoteText.ConflictDecisionFailedTitle, ex);

				return false;
			}
			finally
			{
				lock (Deciding)
					_ = Deciding.Remove(edit);
			}
		}

		/// <summary>Tells the person why something went wrong with a file: in the words of the remote layer for what it knows, in those of the system for a local file.</summary>
		private static async Task TellFailureAsync(string title, Exception failure)
		{
			try
			{
				RemoteFailureDialogs.OfferToForgetTrust(failure);

				if (failure is SystemIO.IOException or UnauthorizedAccessException)
				{
					await RemoteInteraction.Instance.TellAsync(title, failure.Message, CancellationToken.None);

					return;
				}

				var description = RemoteFailureDescription.DescribeFile(failure);

				await RemoteInteraction.Instance.TellAsync(description.Title, description.Message, CancellationToken.None);
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "The reason why a file of a server could not be handled could not be shown.");
			}
		}

		/// <summary>
		/// Marks the working copy as coming from the Internet (zone 3, as a browser does): Windows and Office then ask before they run or fully trust it. Where the file
		/// system has no streams, or the stream cannot be written, nothing is lost but that care.
		/// </summary>
		private static void MarkAsDownloaded(string workingCopy)
		{
			if (!Win32Helper.WriteStringToFile($"{workingCopy}:Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n"))
				App.Logger.LogInformation("A working copy of a file of a server could not be marked as coming from the Internet.");
		}

		/// <summary>A notice that does not stop what the person is doing; nothing here throws.</summary>
		private static void ShowToast(string title, string message)
		{
			try
			{
				var toast = new AppNotificationBuilder()
					.AddText(title)
					.AddText(message)
					.BuildNotification();

				AppNotificationManager.Default.Show(toast);
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "A notice about a file of a server could not be shown.");
			}
		}
	}
}
