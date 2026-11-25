// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Runtime.CompilerServices;
using FilenQ.RemoteFiles;

namespace FilenQ.Ftp;

// The session as the interface that every protocol shares. Each member does what the member of the same name does and says its result in the shared types: an entry, a failure and a progress report. Nothing here
// changes what the session does, and whatever the session throws that is not a failure of the server (a path that no server can use, a local file, a cancel) is thrown as it is.
public sealed partial class FtpSession : IRemoteFileSession
{
	private readonly List<(EventHandler<RemoteSessionFaultedEventArgs> Shared, EventHandler<FtpSessionFaultedEventArgs> Own)> _sharedFaultedHandlers = [];

	RemoteProtocol IRemoteFileSession.Protocol
		=> RemoteProtocol.Ftp;

	string IRemoteFileSession.Endpoint
		=> Endpoint;

	RemoteSessionState IRemoteFileSession.State
		=> State switch
		{
			FtpSessionState.Connected => RemoteSessionState.Connected,
			FtpSessionState.Faulted => RemoteSessionState.Faulted,
			FtpSessionState.Closed => RemoteSessionState.Closed,
			_ => throw new InvalidOperationException("Unknown state of a session."),
		};

	RemoteFeatures IRemoteFileSession.Features
		=> FtpRemoteMapping.ToNeutral(Features);

	event EventHandler<RemoteSessionFaultedEventArgs>? IRemoteFileSession.Faulted
	{
		add
		{
			if (value is null)
				return;

			EventHandler<FtpSessionFaultedEventArgs> own = (sender, e) => value(sender, new RemoteSessionFaultedEventArgs(FtpRemoteMapping.ToNeutral(e.Exception)));

			lock (_sharedFaultedHandlers)
				_sharedFaultedHandlers.Add((value, own));

			Faulted += own;
		}

		remove
		{
			if (value is null)
				return;

			EventHandler<FtpSessionFaultedEventArgs>? own = null;

			lock (_sharedFaultedHandlers)
			{
				int index = _sharedFaultedHandlers.FindLastIndex(pair => pair.Shared == value);

				if (index >= 0)
				{
					own = _sharedFaultedHandlers[index].Own;
					_sharedFaultedHandlers.RemoveAt(index);
				}
			}

			if (own is not null)
				Faulted -= own;
		}
	}

	bool IRemoteFileSession.IsValidName(string? name)
		=> FtpPath.IsValidName(name);

	async IAsyncEnumerable<RemoteEntry> IRemoteFileSession.ListAsync(string path, [EnumeratorCancellation] CancellationToken cancellationToken)
	{
		IAsyncEnumerator<FtpEntry> entries = ListAsync(path, cancellationToken).GetAsyncEnumerator(cancellationToken);

		try
		{
			while (true)
			{
				bool more;

				try
				{
					more = await entries.MoveNextAsync().ConfigureAwait(false);
				}
				catch (FtpOperationException ex)
				{
					throw FtpRemoteMapping.ToNeutral(ex);
				}

				if (!more)
					yield break;

				yield return FtpRemoteMapping.ToNeutral(entries.Current);
			}
		}
		finally
		{
			await entries.DisposeAsync().ConfigureAwait(false);
		}
	}

	async Task<RemoteEntry> IRemoteFileSession.StatAsync(string path, CancellationToken cancellationToken)
		=> FtpRemoteMapping.ToNeutral(await MapFailuresAsync(() => StatAsync(path, cancellationToken)).ConfigureAwait(false));

	/// <summary>The machine-readable answer about one item often has no bits, and then the listing of the folder above, in the style of <c>ls -l</c>, is asked for them: one more request.</summary>
	Task<RemoteEntry> IRemoteFileSession.StatWithPermissionsAsync(string path, CancellationToken cancellationToken)
		=> MapFailuresAsync(async () =>
		{
			FtpEntry entry = await StatAsync(path, cancellationToken).ConfigureAwait(false);

			// A link has bits of its own that are not those of what it points to, and the answer may be about what it points to: it gets none.
			if (entry.Mode is null && !entry.IsSymbolicLink && await FindListedAsync(path, cancellationToken).ConfigureAwait(false) is { IsSymbolicLink: false, Mode: not null } listed)
				entry = entry with { Mode = listed.Mode, Owner = entry.Owner ?? listed.Owner, Group = entry.Group ?? listed.Group };

			return FtpRemoteMapping.ToNeutral(entry);
		});

	Task<bool> IRemoteFileSession.ExistsAsync(string path, CancellationToken cancellationToken)
		=> MapFailuresAsync(() => ExistsAsync(path, cancellationToken));

	Task IRemoteFileSession.CreateDirectoryAsync(string path, bool createParents, CancellationToken cancellationToken)
		=> MapFailuresAsync(() => CreateDirectoryAsync(path, createParents, cancellationToken));

	Task IRemoteFileSession.CreateFileAsync(string path, bool overwrite, CancellationToken cancellationToken)
		=> MapFailuresAsync(() => CreateFileAsync(path, overwrite, cancellationToken));

	Task IRemoteFileSession.DeleteAsync(string path, bool recursive, CancellationToken cancellationToken)
		=> MapFailuresAsync(() => DeleteAsync(path, recursive, cancellationToken));

	Task IRemoteFileSession.RenameAsync(string oldPath, string newPath, bool overwrite, CancellationToken cancellationToken)
		=> MapFailuresAsync(() => RenameAsync(oldPath, newPath, overwrite, cancellationToken));

	Task IRemoteFileSession.SetPermissionsAsync(string path, int mode, CancellationToken cancellationToken)
		=> MapFailuresAsync(() => SetPermissionsAsync(path, mode, cancellationToken));

	/// <summary>The protocol has no change of a whole tree: the walk of the neutral layer lists the folders and sends one <c>SITE CHMOD</c> for every item whose bits are to change.</summary>
	async Task<PermissionChangeResult> IRemoteFileSession.ChangePermissionsAsync(
		string path,
		PermissionChange change,
		PermissionChangeOptions? options,
		IProgress<PermissionChangeProgress>? progress,
		CancellationToken cancellationToken)
	{
		PermissionChangeResult result = await RemotePermissionChanger.ChangeAsync(this, path, change, options, progress, new LinkAwareSource(this), cancellationToken).ConfigureAwait(false);

		FtpLog.PermissionsChanged(_logger, _endpoint, result.Changed, result.Unchanged, result.LinksSkipped + result.OthersSkipped, result.FailuresTotal);

		return result;
	}

	Task IRemoteFileSession.SetModifiedTimeAsync(string path, DateTimeOffset modified, CancellationToken cancellationToken)
		=> MapFailuresAsync(() => SetModifiedTimeAsync(path, modified, cancellationToken));

	async Task<RemoteDownloadResult> IRemoteFileSession.DownloadFileAsync(
		string remotePath,
		string localPath,
		RemoteDownloadOptions? options,
		IProgress<RemoteTransferProgress>? progress,
		CancellationToken cancellationToken)
		=> FtpRemoteMapping.ToNeutral(await MapFailuresAsync(() => DownloadFileAsync(remotePath, localPath, FtpRemoteMapping.ToFtp(options), FtpRemoteMapping.ToFtp(progress), cancellationToken)).ConfigureAwait(false));

	async Task<RemoteEntry> IRemoteFileSession.UploadFileAsync(
		string localPath,
		string remotePath,
		RemoteUploadOptions? options,
		IProgress<RemoteTransferProgress>? progress,
		CancellationToken cancellationToken)
		=> FtpRemoteMapping.ToNeutral(await MapFailuresAsync(() => UploadFileAsync(localPath, remotePath, FtpRemoteMapping.ToFtp(options), FtpRemoteMapping.ToFtp(progress), cancellationToken)).ConfigureAwait(false));

	/// <summary>
	/// What the walk of a change of permissions needs besides the session: listings in the style of <c>ls -l</c>, because they are the only ones that tell a link from what it points to, and a tree must not
	/// lead the change out of itself; and the bits of the item that was named from the listing of the folder above, because the machine-readable answer about it often has none. The listing that the session
	/// usually gives is machine-readable where the server has one, and many servers follow links in it.
	/// </summary>
	private sealed class LinkAwareSource(FtpSession session) : IPermissionWalkSource
	{
		public async IAsyncEnumerable<RemoteEntry> ListAsync(string path, [EnumeratorCancellation] CancellationToken cancellationToken)
		{
			FtpPath.ThrowIfInvalid(path, nameof(path));

			string directory = FtpPath.Normalize(path);
			FolderListing listing;

			try
			{
				listing = await session.RunAsync(directory, (client, token) => session.ReadFolderAsync(client, directory, forceList: true, includeHidden: true, token), cancellationToken).ConfigureAwait(false);
			}
			catch (FtpOperationException ex)
			{
				throw FtpRemoteMapping.ToNeutral(ex);
			}

			foreach (FtpEntry entry in listing.Entries)
				yield return FtpRemoteMapping.ToNeutral(entry);

			if (listing.Truncated)
				throw FtpRemoteMapping.ToNeutral(new FtpOperationException(FtpFailureReason.FolderTooLarge, $"The folder holds more than {session._options.MaxEntriesPerFolder} entries; the first ones were listed.", directory));
		}

		/// <summary>The bits of the item itself as the listing of the folder above says them. A link has bits of its own that are not those of what it points to, and gives none.</summary>
		public async Task<int?> FindModeAsync(string path, CancellationToken cancellationToken)
		{
			try
			{
				return await session.FindListedAsync(path, cancellationToken).ConfigureAwait(false) is { IsSymbolicLink: false, Mode: { } mode } ? mode : null;
			}
			catch (FtpOperationException ex)
			{
				throw FtpRemoteMapping.ToNeutral(ex);
			}
		}
	}

	/// <summary>
	/// What the listing of the folder above, in the style of <c>ls -l</c>, says of an item: the only listing that says what the item is itself and not what it points to, and the one that has the bits when the
	/// machine-readable answer has none. <see langword="null"/> when the folder cannot be read (a folder that may be passed through and not listed) or does not hold the item.
	/// </summary>
	private async Task<FtpEntry?> FindListedAsync(string path, CancellationToken cancellationToken)
	{
		string normalized = FtpPath.Normalize(path);
		string parent = FtpPath.GetParent(normalized) ?? FtpPath.Root;
		string name = FtpPath.GetName(normalized);

		try
		{
			return await RunAsync(parent, (client, token) => FindInFolderAsync(client, parent, name, token), cancellationToken).ConfigureAwait(false);
		}
		catch (FtpOperationException ex) when (ex.Reason is FtpFailureReason.PermissionDenied or FtpFailureReason.NotFound or FtpFailureReason.NotADirectory)
		{
			return null;
		}
	}

	private static async Task<T> MapFailuresAsync<T>(Func<Task<T>> call)
	{
		try
		{
			return await call().ConfigureAwait(false);
		}
		catch (FtpOperationException ex)
		{
			throw FtpRemoteMapping.ToNeutral(ex);
		}
	}

	private static async Task MapFailuresAsync(Func<Task> call)
	{
		try
		{
			await call().ConfigureAwait(false);
		}
		catch (FtpOperationException ex)
		{
			throw FtpRemoteMapping.ToNeutral(ex);
		}
	}
}
