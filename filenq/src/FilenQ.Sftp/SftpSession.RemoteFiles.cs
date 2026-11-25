// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Runtime.CompilerServices;
using FilenQ.RemoteFiles;

namespace FilenQ.Sftp;

// The session as the interface that every protocol shares. Each member does what the member of the same name does and says its result in the shared types: an entry, a failure and a progress report. Nothing here
// changes what the session does, and whatever the session throws that is not a failure of the server (a path that no server can use, a local file, a cancel) is thrown as it is.
public sealed partial class SftpSession : IRemoteFileSession
{
	private readonly List<(EventHandler<RemoteSessionFaultedEventArgs> Shared, EventHandler<SftpSessionFaultedEventArgs> Own)> _sharedFaultedHandlers = [];

	RemoteProtocol IRemoteFileSession.Protocol
		=> RemoteProtocol.Sftp;

	string IRemoteFileSession.Endpoint
		=> string.Create(CultureInfo.InvariantCulture, $"{_endpoint.Host}:{_endpoint.Port}");

	RemoteSessionState IRemoteFileSession.State
		=> State switch
		{
			SftpSessionState.Connected => RemoteSessionState.Connected,
			SftpSessionState.Faulted => RemoteSessionState.Faulted,
			SftpSessionState.Closed => RemoteSessionState.Closed,
			_ => throw new InvalidOperationException("Unknown state of a session."),
		};

	// Everything the protocol offers: permission bits, times, resuming and exact times in every listing.
	RemoteFeatures IRemoteFileSession.Features
		=> RemoteFeatures.Permissions | RemoteFeatures.SetModifiedTime | RemoteFeatures.ResumeDownload | RemoteFeatures.ExactModifiedTimes;

	event EventHandler<RemoteSessionFaultedEventArgs>? IRemoteFileSession.Faulted
	{
		add
		{
			if (value is null)
				return;

			EventHandler<SftpSessionFaultedEventArgs> own = (sender, e) => value(sender, new RemoteSessionFaultedEventArgs(SftpRemoteMapping.ToNeutral(e.Exception)));

			lock (_sharedFaultedHandlers)
				_sharedFaultedHandlers.Add((value, own));

			Faulted += own;
		}

		remove
		{
			if (value is null)
				return;

			EventHandler<SftpSessionFaultedEventArgs>? own = null;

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
		=> SftpPath.IsValidName(name);

	async IAsyncEnumerable<RemoteEntry> IRemoteFileSession.ListAsync(string path, [EnumeratorCancellation] CancellationToken cancellationToken)
	{
		IAsyncEnumerator<SftpEntry> entries = ListAsync(path, cancellationToken).GetAsyncEnumerator(cancellationToken);

		try
		{
			while (true)
			{
				bool more;

				try
				{
					more = await entries.MoveNextAsync().ConfigureAwait(false);
				}
				catch (SftpOperationException ex)
				{
					throw await ExplainListingFailureAsync(ex, path, cancellationToken).ConfigureAwait(false);
				}

				if (!more)
					yield break;

				yield return SftpRemoteMapping.ToNeutral(entries.Current);
			}
		}
		finally
		{
			await entries.DisposeAsync().ConfigureAwait(false);
		}
	}

	/// <summary>
	/// A server of OpenSSH answers "no such file" when a file is opened as a folder (its error for "not a directory" is mapped to that one), so a folder that is missing and a file look alike. One more
	/// request, made only after this failure, tells them apart: the interface promises <see cref="RemoteFailureReason.NotADirectory"/> for a file, as FTP gives it.
	/// </summary>
	private async Task<RemoteFileException> ExplainListingFailureAsync(SftpOperationException failure, string path, CancellationToken cancellationToken)
	{
		if (failure.Reason is SftpFailureReason.NotFound)
		{
			try
			{
				SftpEntry entry = await StatAsync(path, cancellationToken).ConfigureAwait(false);

				if (entry.Kind is not SftpEntryKind.Directory)
					return new RemoteFileException(RemoteFailureReason.NotADirectory, "The path is not a folder.", failure.Path, failure);
			}
			catch (SftpOperationException)
			{
				// Gone, or not to be asked about: the first answer stands.
			}
		}

		return SftpRemoteMapping.ToNeutral(failure);
	}

	async Task<RemoteEntry> IRemoteFileSession.StatAsync(string path, CancellationToken cancellationToken)
		=> SftpRemoteMapping.ToNeutral(await MapFailuresAsync(() => StatAsync(path, cancellationToken)).ConfigureAwait(false));

	/// <summary>The answer of every SFTP server about an item has its bits.</summary>
	Task<RemoteEntry> IRemoteFileSession.StatWithPermissionsAsync(string path, CancellationToken cancellationToken)
		=> ((IRemoteFileSession)this).StatAsync(path, cancellationToken);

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

	Task<PermissionChangeResult> IRemoteFileSession.ChangePermissionsAsync(
		string path,
		PermissionChange change,
		PermissionChangeOptions? options,
		IProgress<PermissionChangeProgress>? progress,
		CancellationToken cancellationToken)
		=> MapFailuresAsync(async () => SftpRemoteMapping.ToNeutral(await ChangePermissionsAsync(path, change, options, progress, cancellationToken).ConfigureAwait(false)));

	Task IRemoteFileSession.SetModifiedTimeAsync(string path, DateTimeOffset modified, CancellationToken cancellationToken)
		=> MapFailuresAsync(() => SetModifiedTimeAsync(path, modified, cancellationToken));

	async Task<RemoteDownloadResult> IRemoteFileSession.DownloadFileAsync(
		string remotePath,
		string localPath,
		RemoteDownloadOptions? options,
		IProgress<RemoteTransferProgress>? progress,
		CancellationToken cancellationToken)
		=> SftpRemoteMapping.ToNeutral(await MapFailuresAsync(() => DownloadFileAsync(remotePath, localPath, SftpRemoteMapping.ToSftp(options), SftpRemoteMapping.ToSftp(progress), cancellationToken)).ConfigureAwait(false));

	async Task<RemoteEntry> IRemoteFileSession.UploadFileAsync(
		string localPath,
		string remotePath,
		RemoteUploadOptions? options,
		IProgress<RemoteTransferProgress>? progress,
		CancellationToken cancellationToken)
		=> SftpRemoteMapping.ToNeutral(await MapFailuresAsync(() => UploadFileAsync(localPath, remotePath, SftpRemoteMapping.ToSftp(options), SftpRemoteMapping.ToSftp(progress), cancellationToken)).ConfigureAwait(false));

	private static async Task<T> MapFailuresAsync<T>(Func<Task<T>> call)
	{
		try
		{
			return await call().ConfigureAwait(false);
		}
		catch (SftpOperationException ex)
		{
			throw SftpRemoteMapping.ToNeutral(ex);
		}
	}

	private static async Task MapFailuresAsync(Func<Task> call)
	{
		try
		{
			await call().ConfigureAwait(false);
		}
		catch (SftpOperationException ex)
		{
			throw SftpRemoteMapping.ToNeutral(ex);
		}
	}
}
