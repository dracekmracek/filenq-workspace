// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote;
using FilenQ.RemoteFiles;
using Microsoft.Extensions.Logging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;
using IO = System.IO;

namespace Files.App.Workspace.Remote
{
	/// <summary>
	/// A file on an SFTP or FTP server, in the shape the file manager reads storage items. It can be seen, renamed, moved, deleted, copied to this computer and to other
	/// servers, and read (a preview, a stream for a program): the content is fetched into a private work folder first, because the protocol cannot seek for a reader and
	/// everything that reads a file expects one. It is opened in a program through a working copy that <see cref="RemoteEditService"/> makes before the opening gets
	/// here; the item itself cannot become a local <see cref="StorageFile"/> or be written in place, and says so instead of pretending.
	/// </summary>
	public sealed partial class RemoteStorageFile : BaseStorageFile
	{
		/// <summary>
		/// The largest file that is fetched to be read (a preview, a stream for a program): reading is started by selecting a file, so it must not download a
		/// disc image. A copy that the person asked for has no limit.
		/// </summary>
		private const long MaxReadBytes = 64L * 1024 * 1024;

		private volatile RemoteItemState state;

		public RemoteStorageFile(RemoteUrl location, RemoteEntry? entry = null)
		{
			state = RemoteItemState.Create(location, entry);
		}

		public override string Path
			=> state.ExplorerPath;

		public override string Name
			=> state.Name;

		public override string DisplayName
			=> state.Name;

		public override string ContentType
			=> "application/octet-stream";

		public override string FileType
			=> IO.Path.GetExtension(state.Name);

		public override string FolderRelativeId
			=> $"0\\{state.Name}";

		public override string DisplayType
		{
			get
			{
				var name = state.Name;
				var itemType = Strings.File.GetLocalizedResource();

				return name.Contains('.', StringComparison.Ordinal)
					? IO.Path.GetExtension(name).Trim('.') + " " + itemType
					: itemType;
			}
		}

		/// <summary>The protocol has no creation time.</summary>
		public override DateTimeOffset DateCreated
			=> DateTimeOffset.MinValue;

		public override Windows.Storage.FileAttributes Attributes
			=> Windows.Storage.FileAttributes.Normal;

		public override IStorageItemExtraProperties Properties
			=> new BaseBasicStorageItemExtraProperties(this);

		/// <summary>The address of the file.</summary>
		public RemoteUrl Location
			=> state.Location;

		public static IAsyncOperation<BaseStorageFile?> FromPathAsync(string path)
			=> Task.FromResult<BaseStorageFile?>(RemoteExplorerPaths.TryParse(path, out var location) ? new RemoteStorageFile(location) : null).AsAsyncOperation();

		public override IAsyncOperation<StorageFile> ToStorageFileAsync()
			=> NotAvailable<StorageFile>();

		public override bool IsEqual(IStorageItem item)
			=> item?.Path == Path;

		public override bool IsOfType(StorageItemTypes type)
			=> type is StorageItemTypes.File;

		public override IAsyncOperation<BaseStorageFolder?> GetParentAsync()
			=> Task.FromResult<BaseStorageFolder?>(state.ParentLocation() is { } parent ? new RemoteStorageFolder(parent) : null).AsAsyncOperation();

		public override IAsyncOperation<BaseBasicProperties> GetBasicPropertiesAsync()
			=> AsyncInfo.Run<BaseBasicProperties>(async cancellationToken =>
			{
				var current = state;

				if (current.Entry is not null)
					return new RemoteBasicProperties(current.Entry);

				// A file that was opened by its address has no listing behind it; its properties are asked for once, and a failure leaves them empty.
				try
				{
					var entry = await RemoteAccess.RunAsync(current.Location, (session, token) => RemoteAccess.TryStatAsync(session, current.RemotePath, token), cancellationToken);

					return new RemoteBasicProperties(entry);
				}
				catch (Exception ex) when (ex is not OperationCanceledException)
				{
					return new RemoteBasicProperties(null);
				}
			});

		// ------------------------------------------------------------------ content: read and copy

		public override IAsyncOperation<IRandomAccessStream?> OpenAsync(FileAccessMode accessMode)
			=> accessMode is FileAccessMode.Read
				? AsyncInfo.Run<IRandomAccessStream?>(async cancellationToken => await OpenStagedAsync(cancellationToken))
				: Task.FromException<IRandomAccessStream?>(new NotSupportedException(RemoteText.WritingNotAvailable)).AsAsyncOperation();

		public override IAsyncOperation<IRandomAccessStream?> OpenAsync(FileAccessMode accessMode, StorageOpenOptions options)
			=> OpenAsync(accessMode);

		public override IAsyncOperation<IRandomAccessStreamWithContentType?> OpenReadAsync()
			=> AsyncInfo.Run<IRandomAccessStreamWithContentType?>(async cancellationToken => await OpenStagedAsync(cancellationToken));

		public override IAsyncOperation<IInputStream?> OpenSequentialReadAsync()
			=> AsyncInfo.Run<IInputStream?>(async cancellationToken =>
				IO.WindowsRuntimeStreamExtensions.AsInputStream(await StageForReadingAsync(MaxReadBytes, cancellationToken)));

		public override IAsyncOperation<StorageStreamTransaction> OpenTransactedWriteAsync()
			=> NotWritable<StorageStreamTransaction>();

		public override IAsyncOperation<StorageStreamTransaction> OpenTransactedWriteAsync(StorageOpenOptions options)
			=> NotWritable<StorageStreamTransaction>();

		public override IAsyncOperation<BaseStorageFile?> CopyAsync(IStorageFolder destinationFolder)
			=> CopyAsync(destinationFolder, Name, NameCollisionOption.FailIfExists);

		public override IAsyncOperation<BaseStorageFile?> CopyAsync(IStorageFolder destinationFolder, string desiredNewName)
			=> CopyAsync(destinationFolder, desiredNewName, NameCollisionOption.FailIfExists);

		public override IAsyncOperation<BaseStorageFile?> CopyAsync(IStorageFolder destinationFolder, string desiredNewName, NameCollisionOption option)
			=> AsyncInfo.Run<BaseStorageFile?>(async cancellationToken => await CopyToAsync(destinationFolder.AsBaseStorageFolder(), desiredNewName, option, cancellationToken));

		public override IAsyncAction CopyAndReplaceAsync(IStorageFile fileToReplace)
			=> NotWritable();

		public override IAsyncAction MoveAndReplaceAsync(IStorageFile fileToReplace)
			=> NotWritable();

		// ------------------------------------------------------------------ changing

		public override IAsyncAction MoveAsync(IStorageFolder destinationFolder)
			=> MoveAsync(destinationFolder, Name, NameCollisionOption.FailIfExists);

		public override IAsyncAction MoveAsync(IStorageFolder destinationFolder, string desiredNewName)
			=> MoveAsync(destinationFolder, desiredNewName, NameCollisionOption.FailIfExists);

		public override IAsyncAction MoveAsync(IStorageFolder destinationFolder, string desiredNewName, NameCollisionOption option)
			=> AsyncInfo.Run(async cancellationToken =>
			{
				var current = state;
				var destination = destinationFolder.AsBaseStorageFolder();

				if (!RemoteItems.IsUsableName(state.Location.Protocol, desiredNewName))
					throw new ArgumentException(RemoteText.NameNotUsable, nameof(desiredNewName));

				// Inside one server the server moves it. Anywhere else the content is copied, and the original goes only when the copy is there.
				if (destination is RemoteStorageFolder server && RemoteAccess.IsSameLogin(current.Location, server.Location))
				{
					state = current.MovedTo(await RemoteAccess.MoveAsync(current, server.Location, desiredNewName, RemoteAccess.ToRemote(option), cancellationToken));

					return;
				}

				_ = await CopyToAsync(destination, desiredNewName, option, cancellationToken);

				await RemoteAccess.RunAsync(
					current.Location,
					(session, token) => session.DeleteAsync(current.RemotePath, recursive: false, token),
					cancellationToken);
			});

		public override IAsyncAction RenameAsync(string desiredName)
			=> RenameAsync(desiredName, NameCollisionOption.FailIfExists);

		public override IAsyncAction RenameAsync(string desiredName, NameCollisionOption option)
			=> AsyncInfo.Run(async cancellationToken =>
			{
				var current = state;

				if (!RemoteItems.IsUsableName(state.Location.Protocol, desiredName))
					throw new ArgumentException(RemoteText.NameNotUsable, nameof(desiredName));

				var parent = current.ParentLocation()
					?? throw new NotSupportedException(RemoteText.RootCannotBeChanged);

				state = current.MovedTo(await RemoteAccess.MoveAsync(current, parent, desiredName, RemoteAccess.ToRemote(option), cancellationToken));
			});

		public override IAsyncAction DeleteAsync()
		{
			var current = state;

			return AsyncInfo.Run(cancellationToken => RemoteAccess.RunAsync(
				current.Location,
				(session, token) => session.DeleteAsync(current.RemotePath, recursive: false, token),
				cancellationToken));
		}

		public override IAsyncAction DeleteAsync(StorageDeleteOption option)
			=> DeleteAsync();

		public override IAsyncOperation<StorageItemThumbnail?> GetThumbnailAsync(ThumbnailMode mode)
			=> Task.FromResult<StorageItemThumbnail?>(null).AsAsyncOperation();

		public override IAsyncOperation<StorageItemThumbnail?> GetThumbnailAsync(ThumbnailMode mode, uint requestedSize)
			=> Task.FromResult<StorageItemThumbnail?>(null).AsAsyncOperation();

		public override IAsyncOperation<StorageItemThumbnail?> GetThumbnailAsync(ThumbnailMode mode, uint requestedSize, ThumbnailOptions options)
			=> Task.FromResult<StorageItemThumbnail?>(null).AsAsyncOperation();

		/// <summary>
		/// A copy of the content in a private work folder, opened for reading; closing the stream removes the copy. Refused before anything is downloaded when the file is
		/// larger than <paramref name="maxBytes"/>.
		/// </summary>
		private async Task<IO.Stream> StageForReadingAsync(long maxBytes, CancellationToken cancellationToken)
		{
			var current = state;
			using var transfer = RemoteTransferCards.Enter(current.Name, cancellationToken);

			return await RemoteAccess.RunTransferAsync(current.Location, async (session, token) =>
			{
				var staged = await RemoteCopy.StageAsync(session, current.RemotePath, RemoteSessionService.WorkArea, maxBytes, transfer.Progress, token);

				try
				{
					return (IO.Stream)staged.OpenRead();
				}
				catch
				{
					staged.Dispose();

					throw;
				}
			}, transfer.CancellationToken);
		}

		private async Task<StreamWithContentType> OpenStagedAsync(CancellationToken cancellationToken)
			=> new(IO.WindowsRuntimeStreamExtensions.AsRandomAccessStream(await StageForReadingAsync(MaxReadBytes, cancellationToken))) { ContentType = ContentType };

		/// <summary>
		/// Copies the content to <paramref name="destination"/> under <paramref name="desiredName"/> and returns the new file; the original stays. A folder of a server gets it
		/// from the server (the same one or another), a folder of this computer from a download, an archive or any other folder from a stream.
		/// </summary>
		private async Task<BaseStorageFile> CopyToAsync(BaseStorageFolder? destination, string desiredName, NameCollisionOption option, CancellationToken cancellationToken)
		{
			if (destination is null)
				throw new NotSupportedException(RemoteText.DestinationNotSupported);

			if (!RemoteItems.IsUsableName(state.Location.Protocol, desiredName))
				throw new ArgumentException(RemoteText.NameNotUsable, nameof(desiredName));

			var current = state;
			var collision = RemoteAccess.ToRemote(option);

			if (destination is RemoteStorageFolder server)
			{
				var folder = server.Location.Path ?? RemotePaths.Root;
				using var transfer = RemoteTransferCards.Enter(current.Name, cancellationToken);

				var entry = await RemoteAccess.RunTransferAsync(
					current.Location,
					server.Location,
					(sourceSession, targetSession, token) => RemoteCopy.CopyAsync(sourceSession, current.RemotePath, targetSession, RemoteSessionService.WorkArea, folder, desiredName, collision, transfer.Progress, token).AsTask(),
					transfer.CancellationToken);

				return new RemoteStorageFile(server.Location.WithPath(RemotePaths.Combine(folder, entry.Name)), entry);
			}

			if (destination is ICreateFileWithStream archive)
			{
				await using var content = await StageForReadingAsync(long.MaxValue, cancellationToken);

				return await archive.CreateFileAsync(content, desiredName, option.Convert())
					?? throw new IO.IOException(RemoteText.CopyNotCreated);
			}

			var localFolder = destination.Path;

			if (IO.Path.IsPathRooted(localFolder))
			{
				using var transfer = RemoteTransferCards.Enter(current.Name, cancellationToken);

				var path = await RemoteAccess.RunTransferAsync(
					current.Location,
					async (session, token) => await RemoteCopy.DownloadToFolderAsync(session, current.RemotePath, localFolder, desiredName, collision, transfer.Progress, token),
					transfer.CancellationToken);

				return await GetFileFromPathAsync(path)
					?? throw new IO.IOException(RemoteText.CopyNotCreated);
			}

			return await CopyThroughStreamAsync(destination, desiredName, option, cancellationToken);
		}

		/// <summary>The way into a folder that offers nothing but a file to write to (another kind of server, a device): the file is created and the content is written to it.</summary>
		private async Task<BaseStorageFile> CopyThroughStreamAsync(BaseStorageFolder destination, string desiredName, NameCollisionOption option, CancellationToken cancellationToken)
		{
			var file = await destination.CreateFileAsync(desiredName, option.Convert())
				?? throw new IO.IOException(RemoteText.CopyNotCreated);

			try
			{
				await using var content = await StageForReadingAsync(long.MaxValue, cancellationToken);
				await using var output = await IO.WindowsRuntimeStorageExtensions.OpenStreamForWriteAsync(file);

				await content.CopyToAsync(output, cancellationToken);
				await output.FlushAsync(cancellationToken);

				return file;
			}
			catch
			{
				await RemoveIncompleteAsync(file);

				throw;
			}
		}

		/// <summary>Removes a file that was created for a copy that failed; what failed is what is reported, so a failure here is not.</summary>
		private static async Task RemoveIncompleteAsync(BaseStorageFile file)
		{
#pragma warning disable CA1031 // Best effort: the failure of the copy is the one that is reported.
			try
			{
				await file.DeleteAsync();
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "A file that was created for a failed copy could not be removed.");
			}
#pragma warning restore CA1031
		}

		/// <summary>An operation that fails as soon as it is awaited, with the message that a file on a server is opened through a working copy and not as a local file.</summary>
		private static IAsyncOperation<T> NotAvailable<T>()
			=> Task.FromException<T>(new NotSupportedException(RemoteText.OpeningNotAvailableMessage)).AsAsyncOperation();

		/// <summary>An operation that fails as soon as it is awaited, with the message that a file on a server cannot be changed in place yet.</summary>
		private static IAsyncOperation<T> NotWritable<T>()
			=> Task.FromException<T>(new NotSupportedException(RemoteText.WritingNotAvailable)).AsAsyncOperation();

		private static IAsyncAction NotWritable()
			=> Task.FromException(new NotSupportedException(RemoteText.WritingNotAvailable)).AsAsyncAction();
	}
}
