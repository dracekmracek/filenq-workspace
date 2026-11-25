// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote;
using FilenQ.RemoteFiles;
using Microsoft.Extensions.Logging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Search;

namespace Files.App.Workspace.Remote
{
	/// <summary>
	/// A folder on an SFTP or FTP server, in the shape the file manager reads storage items. It takes the place of a local folder in the file list: the listing is read
	/// page after page from one server listing (see <see cref="RemoteFolderListing"/>), the entries carry their size and time so that no item costs a request of
	/// its own, and nothing is asked of the server until something is read or changed.
	/// </summary>
	public sealed partial class RemoteStorageFolder : BaseStorageFolder, ICreateFileWithStream
	{
		/// <summary>The most entries that a read of the whole folder holds in memory; a folder with more is refused instead of exhausting the memory.</summary>
		private const int MaxFullListing = 250_000;

		private const int ReadChunk = 1_000;

		private const int LinkResolveParallelism = 8;

		/// <summary>The system's <c>ERROR_NOT_FOUND</c> as an <c>HRESULT</c>, another failure that the file manager answers by trying the entries one by one.</summary>
		private const uint NotFoundHResult = 0x80070490;

		/// <summary>How long a failed read answers every further read of the same folder object: the file manager retries entry by entry after one.</summary>
		private static readonly TimeSpan FailureMemory = TimeSpan.FromSeconds(3);

		private readonly Lock gate = new();

		private volatile RemoteItemState state;

		private RemoteFolderListing? listing;

		private RecordedFailure? failure;

		public RemoteStorageFolder(RemoteUrl location, RemoteEntry? entry = null)
		{
			state = RemoteItemState.Create(location, entry);
		}

		public override string Path
			=> state.ExplorerPath;

		public override string Name
			=> state.Name;

		public override string DisplayName
			=> state.Name;

		public override string DisplayType
			=> Strings.Folder.GetLocalizedResource();

		public override string FolderRelativeId
			=> $"0\\{state.Name}";

		/// <summary>The protocol has no creation time.</summary>
		public override DateTimeOffset DateCreated
			=> DateTimeOffset.MinValue;

		public override Windows.Storage.FileAttributes Attributes
			=> Windows.Storage.FileAttributes.Directory;

		public override IStorageItemExtraProperties Properties
			=> new BaseBasicStorageItemExtraProperties(this);

		/// <summary>The address of the folder.</summary>
		public RemoteUrl Location
			=> state.Location;

		/// <summary>Why the last read of the folder failed, or <see langword="null"/>. Kept so that the view of the folder can say why it is empty.</summary>
		internal Exception? ListingFailure
			=> Volatile.Read(ref failure)?.Error;

		public static IAsyncOperation<BaseStorageFolder?> FromPathAsync(string path)
			=> Task.FromResult<BaseStorageFolder?>(RemoteExplorerPaths.TryParse(path, out var location) ? new RemoteStorageFolder(location) : null).AsAsyncOperation();

		/// <summary>True when something is at <paramref name="path"/> (a file or a folder). Never throws: a path that cannot be asked about does not conflict with anything.</summary>
		internal static async Task<bool> ExistsAsync(string path)
		{
			try
			{
				if (!RemoteExplorerPaths.TryParse(path, out var location))
					return false;

				var remotePath = location.Path ?? RemotePaths.Root;

				return await RemoteAccess.RunAsync(location, (session, token) => session.ExistsAsync(remotePath, token), CancellationToken.None);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				App.Logger.LogDebug(ex, "The existence of a remote item could not be checked.");

				return false;
			}
		}

		/// <summary>The text of the view that replaces an empty list when the folder could not be read, or <see langword="null"/> when it could.</summary>
		internal (string Title, string Message)? DescribeListingFailure()
		{
			var error = ListingFailure;

			if (error is null)
				return null;

			if (error is OperationCanceledException)
				return (RemoteText.DeclinedTitle, RemoteText.DeclinedMessage);

			var description = RemoteFailureDescription.Describe(RemoteAccess.Original(error));

			return (description.Title, description.Message);
		}

		public override IAsyncOperation<StorageFolder> ToStorageFolderAsync()
			=> throw new NotSupportedException();

		public override bool IsEqual(IStorageItem item)
			=> item?.Path == Path;

		public override bool IsOfType(StorageItemTypes type)
			=> type is StorageItemTypes.Folder;

		public override IAsyncOperation<IndexedState> GetIndexedStateAsync()
			=> Task.FromResult(IndexedState.NotIndexed).AsAsyncOperation();

		public override IAsyncOperation<BaseStorageFolder?> GetParentAsync()
			=> Task.FromResult<BaseStorageFolder?>(state.ParentLocation() is { } parent ? new RemoteStorageFolder(parent) : null).AsAsyncOperation();

		public override IAsyncOperation<BaseBasicProperties> GetBasicPropertiesAsync()
			=> Task.FromResult<BaseBasicProperties>(new RemoteBasicProperties(state.Entry)).AsAsyncOperation();

		// ------------------------------------------------------------------ reading

		public override IAsyncOperation<IStorageItem?> GetItemAsync(string name)
			=> AsyncInfo.Run<IStorageItem?>(cancellationToken => GetChildAsync(name, cancellationToken));

		public override IAsyncOperation<IStorageItem?> TryGetItemAsync(string name)
			=> AsyncInfo.Run<IStorageItem?>(async cancellationToken =>
			{
				try
				{
					return await GetChildAsync(name, cancellationToken);
				}
				catch (Exception ex) when (ex is not OperationCanceledException)
				{
					return null;
				}
			});

		public override IAsyncOperation<IReadOnlyList<IStorageItem>?> GetItemsAsync()
			=> AsyncInfo.Run<IReadOnlyList<IStorageItem>?>(async cancellationToken => await ReadAllAsync(cancellationToken));

		public override IAsyncOperation<IReadOnlyList<IStorageItem>?> GetItemsAsync(uint startIndex, uint maxItemsToRetrieve)
			=> AsyncInfo.Run<IReadOnlyList<IStorageItem>?>(async cancellationToken => await GuardPageAsync(
				async () => await ToItemsAsync(await ReadPageAsync(startIndex, maxItemsToRetrieve, cancellationToken), cancellationToken),
				startsListing: startIndex == 0,
				cancellationToken));

		public override IAsyncOperation<BaseStorageFile?> GetFileAsync(string name)
			=> AsyncInfo.Run<BaseStorageFile?>(async cancellationToken => await GetChildAsync(name, cancellationToken) as BaseStorageFile);

		public override IAsyncOperation<IReadOnlyList<BaseStorageFile>?> GetFilesAsync()
			=> AsyncInfo.Run<IReadOnlyList<BaseStorageFile>?>(async cancellationToken => (await ReadAllAsync(cancellationToken)).OfType<BaseStorageFile>().ToList());

		public override IAsyncOperation<IReadOnlyList<BaseStorageFile>?> GetFilesAsync(CommonFileQuery query)
			=> GetFilesAsync();

		public override IAsyncOperation<IReadOnlyList<BaseStorageFile>?> GetFilesAsync(CommonFileQuery query, uint startIndex, uint maxItemsToRetrieve)
			=> AsyncInfo.Run<IReadOnlyList<BaseStorageFile>?>(async cancellationToken =>
				(await ReadAllAsync(cancellationToken)).OfType<BaseStorageFile>().Skip((int)startIndex).Take((int)maxItemsToRetrieve).ToList());

		public override IAsyncOperation<BaseStorageFolder?> GetFolderAsync(string name)
			=> AsyncInfo.Run<BaseStorageFolder?>(async cancellationToken => await GetChildAsync(name, cancellationToken) as BaseStorageFolder);

		public override IAsyncOperation<IReadOnlyList<BaseStorageFolder>?> GetFoldersAsync()
			=> AsyncInfo.Run<IReadOnlyList<BaseStorageFolder>?>(async cancellationToken => (await ReadAllAsync(cancellationToken)).OfType<BaseStorageFolder>().ToList());

		public override IAsyncOperation<IReadOnlyList<BaseStorageFolder>?> GetFoldersAsync(CommonFolderQuery query)
			=> GetFoldersAsync();

		public override IAsyncOperation<IReadOnlyList<BaseStorageFolder>?> GetFoldersAsync(CommonFolderQuery query, uint startIndex, uint maxItemsToRetrieve)
			=> AsyncInfo.Run<IReadOnlyList<BaseStorageFolder>?>(async cancellationToken =>
				(await ReadAllAsync(cancellationToken)).OfType<BaseStorageFolder>().Skip((int)startIndex).Take((int)maxItemsToRetrieve).ToList());

		// ------------------------------------------------------------------ changing

		public override IAsyncOperation<BaseStorageFile?> CreateFileAsync(string desiredName)
			=> CreateFileAsync(desiredName, CreationCollisionOption.FailIfExists);

		public override IAsyncOperation<BaseStorageFile?> CreateFileAsync(string desiredName, CreationCollisionOption options)
			=> AsyncInfo.Run<BaseStorageFile?>(async cancellationToken => (BaseStorageFile)await CreateChildAsync(desiredName, options, isFolder: false, cancellationToken));

		/// <summary>Creates a file from what <paramref name="contents"/> holds: how the file manager copies a file of this computer, or of an archive, into this folder.</summary>
		public IAsyncOperation<BaseStorageFile?> CreateFileAsync(System.IO.Stream contents, string desiredName)
			=> CreateFileAsync(contents, desiredName, CreationCollisionOption.FailIfExists);

		public IAsyncOperation<BaseStorageFile?> CreateFileAsync(System.IO.Stream contents, string desiredName, CreationCollisionOption options)
			=> AsyncInfo.Run<BaseStorageFile?>(async cancellationToken =>
			{
				if (!RemoteItems.IsUsableName(state.Location.Protocol, desiredName))
					throw new ArgumentException(RemoteText.NameNotUsable, nameof(desiredName));

				var current = state;
				var collision = RemoteAccess.ToRemote(options);
				using var transfer = RemoteTransferCards.Enter(desiredName, cancellationToken);

				var entry = await RemoteAccess.RunTransferAsync(
					current.Location,
					async (session, token) => await RemoteCopy.UploadStreamAsync(session, contents, RemoteSessionService.WorkArea, current.RemotePath, desiredName, collision, transfer.Progress, token),
					transfer.CancellationToken);

				return new RemoteStorageFile(current.ChildLocation(entry.Name), entry);
			});

		public override IAsyncOperation<BaseStorageFolder?> CreateFolderAsync(string desiredName)
			=> CreateFolderAsync(desiredName, CreationCollisionOption.FailIfExists);

		public override IAsyncOperation<BaseStorageFolder?> CreateFolderAsync(string desiredName, CreationCollisionOption options)
			=> AsyncInfo.Run<BaseStorageFolder?>(async cancellationToken => (BaseStorageFolder)await CreateChildAsync(desiredName, options, isFolder: true, cancellationToken));

		public override IAsyncOperation<BaseStorageFolder?> MoveAsync(IStorageFolder destinationFolder)
			=> MoveAsync(destinationFolder, NameCollisionOption.FailIfExists);

		public override IAsyncOperation<BaseStorageFolder?> MoveAsync(IStorageFolder destinationFolder, NameCollisionOption option)
			=> AsyncInfo.Run<BaseStorageFolder?>(async cancellationToken =>
			{
				var current = state;

				// A move inside one server is a rename for the server; between servers, or to a local folder, it is a copy and a delete that the file manager makes.
				if (destinationFolder.AsBaseStorageFolder() is not RemoteStorageFolder destination || !RemoteAccess.IsSameLogin(current.Location, destination.Location))
					throw new NotSupportedException(RemoteText.MoveBetweenLoginsNotSupported);

				var moved = await RemoteAccess.MoveAsync(current, destination.Location, current.Name, RemoteAccess.ToRemote(option), cancellationToken);

				state = current.MovedTo(moved);

				return new RemoteStorageFolder(moved, state.Entry);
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

			// The content goes with the folder, as the file manager asked after it was confirmed; links inside are removed, never followed.
			return AsyncInfo.Run(cancellationToken => RemoteAccess.RunAsync(
				current.Location,
				(session, token) => session.DeleteAsync(current.RemotePath, recursive: true, token),
				cancellationToken));
		}

		public override IAsyncAction DeleteAsync(StorageDeleteOption option)
			=> DeleteAsync();

		// ------------------------------------------------------------------ queries and thumbnails: not supported by a server

		public override bool AreQueryOptionsSupported(QueryOptions queryOptions)
			=> false;

		public override bool IsCommonFileQuerySupported(CommonFileQuery query)
			=> false;

		public override bool IsCommonFolderQuerySupported(CommonFolderQuery query)
			=> false;

		public override StorageItemQueryResult CreateItemQuery()
			=> throw new NotSupportedException();

		public override BaseStorageItemQueryResult CreateItemQueryWithOptions(QueryOptions queryOptions)
			=> new(this, queryOptions);

		public override StorageFileQueryResult CreateFileQuery()
			=> throw new NotSupportedException();

		public override StorageFileQueryResult CreateFileQuery(CommonFileQuery query)
			=> throw new NotSupportedException();

		public override BaseStorageFileQueryResult CreateFileQueryWithOptions(QueryOptions queryOptions)
			=> new(this, queryOptions);

		public override StorageFolderQueryResult CreateFolderQuery()
			=> throw new NotSupportedException();

		public override StorageFolderQueryResult CreateFolderQuery(CommonFolderQuery query)
			=> throw new NotSupportedException();

		public override BaseStorageFolderQueryResult CreateFolderQueryWithOptions(QueryOptions queryOptions)
			=> new(this, queryOptions);

		public override IAsyncOperation<StorageItemThumbnail?> GetThumbnailAsync(ThumbnailMode mode)
			=> Task.FromResult<StorageItemThumbnail?>(null).AsAsyncOperation();

		public override IAsyncOperation<StorageItemThumbnail?> GetThumbnailAsync(ThumbnailMode mode, uint requestedSize)
			=> Task.FromResult<StorageItemThumbnail?>(null).AsAsyncOperation();

		public override IAsyncOperation<StorageItemThumbnail?> GetThumbnailAsync(ThumbnailMode mode, uint requestedSize, ThumbnailOptions options)
			=> Task.FromResult<StorageItemThumbnail?>(null).AsAsyncOperation();

		// ------------------------------------------------------------------ implementation

		private async Task<IStorageItem?> GetChildAsync(string name, CancellationToken cancellationToken)
		{
			if (!RemoteItems.IsUsableName(state.Location.Protocol, name))
				return null;

			var location = state.ChildLocation(name);
			var path = location.Path ?? RemotePaths.Root;
			var entry = await RemoteAccess.RunAsync(location, (session, token) => RemoteAccess.TryStatAsync(session, path, token), cancellationToken);

			// What is stat'ed is what a link points to; the item keeps the name and the path it was asked for.
			return entry is null ? null : RemoteItems.Create(location, entry with { Name = name, FullPath = path });
		}

		/// <summary>Creates a file (empty) or a folder named <paramref name="desiredName"/> as the collision rule says.</summary>
		private async Task<IStorageItem> CreateChildAsync(string desiredName, CreationCollisionOption options, bool isFolder, CancellationToken cancellationToken)
		{
			if (!RemoteItems.IsUsableName(state.Location.Protocol, desiredName))
				throw new ArgumentException(RemoteText.NameNotUsable, nameof(desiredName));

			var current = state;
			var collision = RemoteAccess.ToRemote(options);

			return await RemoteAccess.RunAsync<IStorageItem>(current.Location, async (session, token) =>
			{
				// A name that was free a moment ago can be taken before it is created; a generated name is then asked for again.
				for (var attempt = 1; ; attempt++)
				{
					var decision = await RemoteNaming.ResolveAsync(session, current.RemotePath, desiredName, collision, token);
					var location = current.ChildLocation(decision.Name);
					var path = location.Path ?? RemotePaths.Root;

					if (decision.Exists)
					{
						// Open or replace: a folder is never replaced by deleting it and a file is emptied in place, so what is there is what is returned.
						var existing = await RemoteAccess.TryStatAsync(session, path, token);

						if (existing is not null && existing.IsDirectory == isFolder)
						{
							if (!isFolder && collision is RemoteCollision.ReplaceExisting)
								await session.CreateFileAsync(path, overwrite: true, token);

							return RemoteItems.Create(location, existing with { Name = decision.Name, FullPath = path });
						}

						throw new RemoteFileException(RemoteFailureReason.AlreadyExists, RemoteText.OtherKindIsThere, path);
					}

					try
					{
						if (isFolder)
							await session.CreateDirectoryAsync(path, createParents: false, token);
						else
							await session.CreateFileAsync(path, overwrite: false, token);
					}
					catch (RemoteFileException ex) when (ex.Reason is RemoteFailureReason.AlreadyExists && collision is RemoteCollision.GenerateUniqueName && attempt < 3)
					{
						continue;
					}

					return RemoteItems.Create(location, new RemoteEntry
					{
						Name = decision.Name,
						FullPath = path,
						Kind = isFolder ? RemoteEntryKind.Directory : RemoteEntryKind.File,
						Modified = DateTimeOffset.Now,
					});
				}
			}, cancellationToken);
		}

		private RemoteFolderListing CreateListing()
		{
			var current = state;

			return new RemoteFolderListing(token => RemoteSessionService.LeaseBrowsingAsync(current.Location, token), current.RemotePath, RemoteItems.IsListed);
		}

		/// <summary>The listing that pages of this folder object continue; it is created by the first page.</summary>
		private RemoteFolderListing GetListing()
		{
			lock (gate)
				return listing ??= CreateListing();
		}

		private async Task<List<RemoteEntry>> ReadPageAsync(long startIndex, long maxItems, CancellationToken cancellationToken)
		{
			var entries = new List<RemoteEntry>((int)Math.Min(maxItems, 1024));
			var source = GetListing();

			while (entries.Count < maxItems)
			{
				var size = (int)Math.Min(maxItems - entries.Count, RemoteFolderListing.MaxPageSize);
				var page = await source.ReadAsync(startIndex + entries.Count, size, cancellationToken);

				entries.AddRange(page);

				if (page.Count < size)
					break;
			}

			return entries;
		}

		/// <summary>
		/// The whole folder as storage items, read by a listing of its own so that the pages of this object are not disturbed. It is what an operation on the
		/// folder (a copy, a deletion) reads, so a failure is said in the words of a local drive, which that operation knows how to read.
		/// </summary>
		private async Task<IReadOnlyList<IStorageItem>> ReadAllAsync(CancellationToken cancellationToken)
		{
			try
			{
				await RemoteSessionService.ForgetFailureAsync(state.Location, cancellationToken);

				await using var whole = CreateListing();
				var all = new List<RemoteEntry>();

				while (true)
				{
					var page = await whole.ReadAsync(all.Count, ReadChunk, cancellationToken);

					all.AddRange(page);

					if (page.Count < ReadChunk)
						break;

					if (all.Count >= MaxFullListing)
						throw new System.IO.IOException(string.Format(System.Globalization.CultureInfo.CurrentCulture, RemoteText.FolderTooLarge, MaxFullListing));
				}

				return await ToItemsAsync(all, cancellationToken);
			}
			catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
			{
				RemoteFailureDialogs.OfferToForgetTrust(ex);

				throw RemoteFileSystemErrors.Translate(ex);
			}
		}

		/// <summary>
		/// Runs a read of one page of the listing that the view of the folder shows. A page that starts at zero is a new listing and forgets what failed
		/// before; a later page of a listing that failed a moment ago fails again at once, without a request. A failure is kept for the view, which tells why the
		/// folder is empty, and a changed host key is offered for removal.
		/// </summary>
		private async Task<T> GuardPageAsync<T>(Func<Task<T>> read, bool startsListing, CancellationToken cancellationToken)
		{
			if (startsListing)
				Volatile.Write(ref failure, null);
			else if (Volatile.Read(ref failure) is { } recent && Stopwatch.GetElapsedTime(recent.At) < FailureMemory)
				throw SayForReading(recent.Error);

			try
			{
				if (startsListing)
					await RemoteSessionService.ForgetFailureAsync(state.Location, cancellationToken);

				var result = await read();

				Volatile.Write(ref failure, null);

				return result;
			}
			catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
			{
				Volatile.Write(ref failure, new RecordedFailure(ex, Stopwatch.GetTimestamp()));
				RemoteFailureDialogs.OfferToForgetTrust(ex);

				throw SayForReading(ex);
			}
		}

		/// <summary>
		/// A failure of reading a page, in the words of a local drive, except for the two that the file manager answers by trying the entries of the page one by
		/// one and going on with the next page: a refusal and a missing item. A folder that cannot be read does not become readable that way, and the file
		/// manager would go on for good, so these are wrapped in a failure that ends the reading.
		/// </summary>
		private static Exception SayForReading(Exception error)
		{
			var said = RemoteFileSystemErrors.Translate(error);

			return said is UnauthorizedAccessException or System.IO.FileNotFoundException || (uint)said.HResult == NotFoundHResult
				? new System.IO.IOException(said.Message, said)
				: said;
		}

		/// <summary>The storage items of listed entries. A link is shown as what it points to, which costs a request for each, a few at a time.</summary>
		private async Task<IReadOnlyList<IStorageItem>> ToItemsAsync(IReadOnlyList<RemoteEntry> entries, CancellationToken cancellationToken)
		{
			var current = state;
			var items = new IStorageItem?[entries.Count];
			List<int>? links = null;

			for (var i = 0; i < entries.Count; i++)
			{
				if (entries[i].IsSymbolicLink)
					(links ??= []).Add(i);
				else
					items[i] = RemoteItems.Create(current.ChildLocation(entries[i].Name), entries[i]);
			}

			if (links is not null)
			{
				await RemoteAccess.RunAsync(current.Location, async (session, token) =>
				{
					await Parallel.ForEachAsync(links, new ParallelOptions { MaxDegreeOfParallelism = LinkResolveParallelism, CancellationToken = token }, async (index, linkToken) =>
					{
						var link = entries[index];
						RemoteEntry? target = null;

						try
						{
							target = await session.StatAsync(link.FullPath, linkToken);
						}
						catch (RemoteFileException ex) when (ex.Reason is RemoteFailureReason.NotFound or RemoteFailureReason.NotADirectory or RemoteFailureReason.PermissionDenied)
						{
							// A link that points nowhere, or into a place that is not allowed, is shown as a file: it can be seen, renamed and deleted.
						}

						items[index] = RemoteItems.Create(current.ChildLocation(link.Name), RemoteItems.AsShown(link, target));
					});
				}, cancellationToken);
			}

			return items!;
		}

		/// <summary>A failed read of the listing and when it happened.</summary>
		private sealed record RecordedFailure(Exception Error, long At);
	}
}
