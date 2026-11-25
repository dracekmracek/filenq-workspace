// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote;
using FilenQ.Remote.Transfers;
using FilenQ.RemoteFiles;
using Files.App.Workspace.Remote;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Files.App.Workspace.Transfers
{
	/// <summary>
	/// What happens when a person asks to download items of a server or to upload an item of this computer: the other side is picked, a question is asked when something is there already, and the
	/// transfers are put into the list of <see cref="TransferService"/>, which runs them. Nothing here moves data. It is used on the UI thread, from the commands.
	/// </summary>
	internal static class TransferStarter
	{
		/// <summary>The dialogs remember the folder that was picked last, each under its own identity.</summary>
		private static readonly Guid DownloadFolderPickerId = new("e63d3135-4847-48d8-80ea-93f85158bb5a");

		private static readonly Guid UploadFilePickerId = new("fd60f7cb-e48f-4517-a83f-dfe88abae5b4");

		private static readonly Guid UploadFolderPickerId = new("50467f9b-ad79-460f-be91-92c7bcd059ce");

		/// <summary>True when the folder that is open in the pane is a folder of a server.</summary>
		public static bool IsInServerFolder(IContentPageContext context)
			=> RemoteExplorerPaths.IsRemotePath(context.ShellPage?.ShellViewModel?.WorkingDirectory);

		/// <summary>Downloads the items that are selected in a folder of a server into a folder of this computer that the person picks.</summary>
		public static async Task DownloadAsync(IReadOnlyList<ListedItem> items)
		{
			try
			{
				await DownloadCoreAsync(items);
			}
			catch (Exception ex)
			{
				App.Logger.LogError(ex, "Downloads could not be started.");
				await TellAsync(TransfersText.NotStarted);
			}
		}

		/// <summary>Uploads a file or a folder of this computer that the person picks into the folder of a server that is open.</summary>
		/// <param name="serverFolder">The path of the folder of the server, as the file manager writes it.</param>
		/// <param name="folder">Whether a folder is picked and not a file.</param>
		public static async Task UploadAsync(string? serverFolder, bool folder)
		{
			try
			{
				await UploadCoreAsync(serverFolder, folder);
			}
			catch (Exception ex)
			{
				App.Logger.LogError(ex, "An upload could not be started.");
				await TellAsync(TransfersText.NotStarted);
			}
		}

		private static async Task DownloadCoreAsync(IReadOnlyList<ListedItem> items)
		{
			List<(RemoteUrl Url, TransferItemKind Kind)> sources = [];

			foreach (var item in items)
			{
				// The top folder of a server has no name to download under.
				if (RemoteExplorerPaths.TryParse(item.ItemPath, out var url) && url.Path is { Length: > 0 } path && path != "/")
					sources.Add((url, item.IsFolder ? TransferItemKind.Folder : TransferItemKind.File));
			}

			if (sources.Count == 0)
			{
				await TellAsync(TransfersText.NotOnServer);

				return;
			}

			if (!TryPick(folder: true, DownloadFolderPickerId, out var destination))
				return;

			List<TransferRequest> requests = [];
			var unnamed = 0;

			foreach (var (url, kind) in sources)
			{
				var target = await RemoteSessionService.ResolveAsync(url, CancellationToken.None);

				try
				{
					requests.Add(TransferRequest.DownloadInto(target, url.Path!, kind, destination));
				}
				catch (ArgumentException)
				{
					unnamed++;
				}
			}

			// A name that is in the folder already is asked about once, before anything is added; what is inside a folder that is there is found out while it is transferred.
			var existing = await Task.Run(() => requests.Count(request => SystemIO.File.Exists(request.LocalPath) || SystemIO.Directory.Exists(request.LocalPath)));

			await EnqueueAsync(requests, existing > 0, unnamed);
		}

		private static async Task UploadCoreAsync(string? serverFolder, bool folder)
		{
			if (!RemoteExplorerPaths.TryParse(serverFolder, out var url))
			{
				await TellAsync(TransfersText.NotOnServer);

				return;
			}

			if (!TryPick(folder, folder ? UploadFolderPickerId : UploadFilePickerId, out var local))
				return;

			var target = await RemoteSessionService.ResolveAsync(url, CancellationToken.None);
			TransferRequest request;

			try
			{
				request = TransferRequest.UploadInto(target, local, folder ? TransferItemKind.Folder : TransferItemKind.File, url.Path is { Length: > 0 } path ? path : "/");
			}
			catch (ArgumentException)
			{
				await TellAsync(TransfersText.NoName);

				return;
			}

			await EnqueueAsync(new[] { request }, await ExistsOnServerAsync(url, request.RemotePath), unnamed: 0);
		}

		/// <summary>Asks the question about what is there already when <paramref name="askAboutExisting"/> is set, then puts the requests into the list and makes sure that the list can be seen.</summary>
		private static async Task EnqueueAsync(IReadOnlyList<TransferRequest> requests, bool askAboutExisting, int unnamed)
		{
			var policy = RemoteExistingFilePolicy.Fail;

			if (requests.Count > 0 && askAboutExisting)
			{
				if (await AskAboutExistingAsync() is not { } chosen)
					return;

				policy = chosen;
			}

			var manager = TransferService.Manager;
			var added = 0;
			string? problem = unnamed > 0 ? TransfersText.NoName : null;

			foreach (var request in requests)
			{
				try
				{
					manager.Enqueue(request with { ExistingFiles = policy });
					added++;
				}
				catch (ObjectDisposedException)
				{
					// The program is closing.
					return;
				}
				catch (InvalidOperationException)
				{
					problem = TransfersText.QueueFull;
					break;
				}
				catch (ArgumentException)
				{
					problem = TransfersText.NoName;
				}
			}

			if (added > 0)
				await ShowListAsync();

			if (problem is not null)
				await TellAsync(problem);
		}

		/// <summary>Whether the item is on the server already. A server that cannot be asked says no: the transfer meets the same trouble and tells it on its own line.</summary>
		private static async Task<bool> ExistsOnServerAsync(RemoteUrl url, string path)
		{
			try
			{
				return await RemoteAccess.RunAsync(url, (session, token) => session.ExistsAsync(path, token), CancellationToken.None);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				App.Logger.LogInformation(ex, "Whether an item is on the server already could not be found out.");

				return false;
			}
		}

		/// <summary>Asks what happens to the files that are there already: left alone (the first answer, the one that loses nothing) or replaced. <see langword="null"/> when the person gave up.</summary>
		private static async Task<RemoteExistingFilePolicy?> AskAboutExistingAsync()
		{
			var dialog = new ContentDialog
			{
				Title = TransfersText.ConflictTitle,
				Content = new TextBlock { Text = TransfersText.ConflictMessage, TextWrapping = TextWrapping.Wrap },
				PrimaryButtonText = TransfersText.ConflictSkip,
				SecondaryButtonText = TransfersText.ConflictReplace,
				CloseButtonText = TransfersText.Cancel,
				DefaultButton = ContentDialogButton.Primary,
			};

			return await dialog.TryShowAsync() switch
			{
				ContentDialogResult.Primary => RemoteExistingFilePolicy.Skip,
				ContentDialogResult.Secondary => RemoteExistingFilePolicy.Overwrite,
				_ => null,
			};
		}

		/// <summary>Makes sure that the Transfers tab is there, without taking the person away from the folder they work in.</summary>
		private static async Task ShowListAsync()
		{
			if (NonShellTabKinds.TryFind(typeof(TransfersPage), out var kind) && !NonShellTabKinds.IsOpen(kind))
				await NavigationHelpers.AddNewTabByParamAsync(typeof(TransfersPage), null, switchToNewTab: false);
		}

		/// <summary>Lets the person pick a file or a folder of this computer; false when they gave up.</summary>
		internal static bool TryPick(bool folder, Guid pickerId, out string path)
			=> Ioc.Default.GetRequiredService<ICommonDialogService>().Open_FileOpenDialog(
				MainWindow.Instance.WindowHandle,
				folder,
				[],
				Environment.SpecialFolder.MyDocuments,
				out path,
				pickerId) && !string.IsNullOrWhiteSpace(path);

		private static Task TellAsync(string message)
			=> DialogDisplayHelper.ShowDialogAsync(TransfersText.NotStartedTitle, message);
	}
}
