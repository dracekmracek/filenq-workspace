// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote;
using FilenQ.Sftp;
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

		private static readonly Lazy<RemoteEditHost> Shared = new(Create, LazyThreadSafetyMode.ExecutionAndPublication);

		/// <summary>The edits that the person was told were saved: a notice for every save of a file would be one for every Ctrl+S.</summary>
		private static readonly ConditionalWeakTable<RemoteEdit, object> SavedTold = new();

		private static readonly object Marker = new();

		/// <summary>The edits that a question about a conflict is open for: the same question is not asked twice.</summary>
		private static readonly HashSet<RemoteEdit> Deciding = [];

		private static string WorkFolder
			=> SystemIO.Path.Combine(ApplicationData.Current.LocalFolder.Path, FolderName, WorkFolderName);

		/// <summary>
		/// Fetches the file at <paramref name="path"/> and returns what the rest of the opening goes on with, or <see langword="null"/> when there is nothing more to do:
		/// the file was refused or could not be fetched (the person was told), a conflict was not decided, or the file was opened here (a script in an editor).
		/// Nothing here throws.
		/// </summary>
		/// <param name="path">The <c>sftp://</c> path of the file.</param>
		/// <param name="openViaApplicationPicker">The person asked to choose the program.</param>
		public static async Task<RemoteOpening?> PrepareAsync(string path, bool openViaApplicationPicker)
		{
			try
			{
				if (!SftpPaths.TryParse(path, out var address) || address.Path is not { Length: > 0 } remotePath)
				{
					await RemoteFailureDialogs.TellOpeningNotAvailableAsync();

					return null;
				}

				var name = SftpPath.GetName(remotePath);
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
			catch (Exception ex) when (ex is RemoteConnectionException or SftpOperationException or RemoteEditException or SystemIO.IOException or UnauthorizedAccessException)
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
						ShowToast(RemoteText.EditSavedTitle, string.Format(CultureInfo.CurrentCulture, RemoteText.EditSavedMessage, SftpPath.GetName(edit.RemotePath)));

					break;

				case RemoteEditChange.SaveFailed:
					{
						var reason = args.Error is null ? string.Empty : RemoteFailureDescription.DescribeFile(args.Error).Title + ".";

						ShowToast(
							RemoteText.EditSaveFailedTitle,
							string.Format(CultureInfo.CurrentCulture, RemoteText.EditSaveFailedMessage, SftpPath.GetName(edit.RemotePath), reason));

						break;
					}

				case RemoteEditChange.Conflict:
					_ = DecideConflictAsync(edit);

					break;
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
				var choice = await RemoteInteraction.Instance.AskConflictAsync(SftpPath.GetName(edit.RemotePath), serverNow, CancellationToken.None);

				switch (choice)
				{
					case RemoteConflictChoice.KeepServersAndSaveMine:
						{
							var copy = await edit.SaveCopyBesideAsync(RemoteText.ConflictCopyLabel, CancellationToken.None);
							_ = await edit.ResolveConflictAsync(RemoteEditResolution.TakeRemote, CancellationToken.None);

							await RemoteInteraction.Instance.TellAsync(
								RemoteText.ConflictCopySavedTitle,
								string.Format(CultureInfo.CurrentCulture, RemoteText.ConflictCopySavedMessage, SftpPath.GetName(copy)),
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
			catch (Exception ex) when (ex is RemoteConnectionException or SftpOperationException or RemoteEditException or SystemIO.IOException or UnauthorizedAccessException or ArgumentException)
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
				RemoteFailureDialogs.OfferToForgetHostKey(failure);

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
