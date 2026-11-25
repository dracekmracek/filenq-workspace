// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote;
using Files.App.Workspace.Remote;
using Microsoft.Extensions.Logging;

namespace Files.App.Workspace.Transfers
{
	/// <summary>
	/// What happens when a person asks to synchronize the folder of a server that is open: a folder of this computer is picked, a session of its own is connected (asking what the connection needs, which a
	/// dialog that is open could not), and the dialog of <see cref="SyncDialog"/> takes over. Nothing is read or changed here. It is used on the UI thread, from the command.
	/// </summary>
	internal static class SyncStarter
	{
		/// <summary>The dialog remembers the folder that was picked last, under its own identity.</summary>
		private static readonly Guid LocalFolderPickerId = new("6a0c1f6e-3f0b-4d6a-9a54-0a0e5d7b8c31");

		/// <param name="serverFolder">The path of the folder of the server that is open, as the file manager writes it.</param>
		public static async Task SynchronizeAsync(string? serverFolder)
		{
			try
			{
				if (!RemoteExplorerPaths.TryParse(serverFolder, out var url))
				{
					await DialogDisplayHelper.ShowDialogAsync(SyncText.NotStartedTitle, SyncText.NotOnServer);

					return;
				}

				if (!TransferStarter.TryPick(folder: true, LocalFolderPickerId, out var local))
					return;

				await using var lease = await RemoteSessionService.LeaseTransferAsync(url, CancellationToken.None);

				await SyncDialog.ShowAsync(lease.Session, url.ToString(), url.Path is { Length: > 0 } path ? path : "/", local);
			}
			catch (OperationCanceledException)
			{
				// The person declined a question of the connection (a key, a password): they have answered.
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "A synchronization could not be started.");

				var description = RemoteFailureDescription.DescribeTransfer(ex);
				await DialogDisplayHelper.ShowDialogAsync(SyncText.NotStartedTitle, description.Title + ". " + description.Message);
			}
		}
	}
}
