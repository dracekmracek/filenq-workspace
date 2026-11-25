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
