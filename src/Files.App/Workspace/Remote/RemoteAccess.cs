// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote;
using FilenQ.RemoteFiles;
using FilenQ.Sftp;

namespace Files.App.Workspace.Remote
{
	/// <summary>
	/// How the storage items of a remote location (SFTP or FTP) reach the server: one short operation on the shared session of the login, and the failures of the
	/// remote layer said in the words of a local drive (<see cref="RemoteFileSystemErrors"/>), which is what the rest of the file manager knows how to read.
	/// </summary>
	internal static class RemoteAccess
	{
		/// <summary>Runs <paramref name="operation"/> on the shared session of the login that <paramref name="location"/> names, connecting (and asking) when it is not open.</summary>
		public static Task<T> RunAsync<T>(RemoteUrl location, Func<IRemoteFileSession, CancellationToken, Task<T>> operation, CancellationToken cancellationToken)
			=> RunLeasedAsync(RemoteSessionService.LeaseBrowsingAsync, location, operation, cancellationToken);

		/// <summary>
		/// Runs <paramref name="operation"/> on a session of the login that is kept for transfers, so that a copy that takes minutes does not hold up the browsing of the
		/// same server. For a content that is read or written: staging, downloading, uploading.
		/// </summary>
		public static Task<T> RunTransferAsync<T>(RemoteUrl location, Func<IRemoteFileSession, CancellationToken, Task<T>> operation, CancellationToken cancellationToken)
			=> RunLeasedAsync(RemoteSessionService.LeaseTransferAsync, location, operation, cancellationToken);

		/// <summary>
		/// Runs <paramref name="operation"/> with a transfer session of <paramref name="source"/> and one of <paramref name="destination"/>: the same session twice when both are
		/// the same login, so that a copy inside one server needs one place and not two. Two logins are leased in the order of their addresses, whichever is the source, so that
		/// two copies in opposite directions cannot each hold the last place of one server while waiting for the last place of the other.
		/// </summary>
		public static Task<T> RunTransferAsync<T>(
			RemoteUrl source,
			RemoteUrl destination,
			Func<IRemoteFileSession, IRemoteFileSession, CancellationToken, Task<T>> operation,
			CancellationToken cancellationToken)
		{
			if (IsSameLogin(source, destination))
				return RunTransferAsync(source, (session, token) => operation(session, session, token), cancellationToken);

			return string.CompareOrdinal(source.WithPath(null).ToString(), destination.WithPath(null).ToString()) < 0
				? RunTransferAsync(source, (first, outer) => RunTransferAsync(destination, (second, inner) => operation(first, second, inner), outer), cancellationToken)
				: RunTransferAsync(destination, (first, outer) => RunTransferAsync(source, (second, inner) => operation(second, first, inner), outer), cancellationToken);
		}

		private static async Task<T> RunLeasedAsync<T>(
			Func<RemoteUrl, CancellationToken, ValueTask<RemoteSessionLease>> lease,
			RemoteUrl location,
			Func<IRemoteFileSession, CancellationToken, Task<T>> operation,
			CancellationToken cancellationToken)
		{
			try
			{
				await using var held = await lease(location, cancellationToken);

				return await operation(held.Session, cancellationToken);
			}
			catch (Exception ex) when (ex is RemoteFileException or SftpOperationException or RemoteConnectionException)
			{
				throw RemoteFileSystemErrors.Translate(ex);
			}
		}

		public static Task RunAsync(RemoteUrl location, Func<IRemoteFileSession, CancellationToken, Task> operation, CancellationToken cancellationToken)
			=> RunAsync(location, async (session, token) =>
			{
				await operation(session, token);

				return true;
			}, cancellationToken);

		/// <summary>
		/// Runs <paramref name="operation"/> on the shared session of the login when it is an SFTP one, for what only SFTP offers: permissions with their owners and groups, and the file of
		/// authorized keys. An FTP login is refused with a <see cref="NotSupportedException"/> before the server is asked anything, and without connecting to it.
		/// </summary>
		public static Task<T> RunSftpAsync<T>(RemoteUrl location, Func<SftpSession, CancellationToken, Task<T>> operation, CancellationToken cancellationToken)
			=> location.Protocol is not RemoteProtocol.Sftp
				? Task.FromException<T>(NotSftp())
				: RunAsync(location, (session, token) => operation(AsSftp(session), token), cancellationToken);

		/// <summary>As <see cref="RunSftpAsync{T}"/>, on a session that is kept for transfers: for what takes long, such as a change of permissions through a whole folder.</summary>
		public static Task<T> RunSftpTransferAsync<T>(RemoteUrl location, Func<SftpSession, CancellationToken, Task<T>> operation, CancellationToken cancellationToken)
			=> location.Protocol is not RemoteProtocol.Sftp
				? Task.FromException<T>(NotSftp())
				: RunTransferAsync(location, (session, token) => operation(AsSftp(session), token), cancellationToken);

		private static SftpSession AsSftp(IRemoteFileSession session)
			=> session as SftpSession ?? throw new RemoteFileException(RemoteFailureReason.Unsupported, RemoteText.SftpOnlyMessage);

		private static Exception NotSftp()
			=> RemoteFileSystemErrors.Translate(new RemoteFileException(RemoteFailureReason.Unsupported, RemoteText.SftpOnlyMessage));

		/// <summary>
		/// The place in which the files of the login that <paramref name="address"/> names are shown first: <paramref name="requestedFolder"/> (the "start in folder" of a
		/// saved login) when the server can show it, otherwise the folder that the server starts in. Connects, and asks, when the login has no open session.
		/// </summary>
		public static async Task<RemoteUrl> ResolveStartAsync(RemoteUrl address, string? requestedFolder, CancellationToken cancellationToken)
		{
			var start = await RunAsync(address, (session, token) => RemoteStart.ResolveAsync(session, requestedFolder, token), cancellationToken);

			return address.WithPath(start.Path);
		}

		/// <summary>The entry at <paramref name="path"/> with links followed, or <see langword="null"/> when nothing is there (or the way leads through a file).</summary>
		public static async Task<RemoteEntry?> TryStatAsync(IRemoteFileSession session, string path, CancellationToken cancellationToken)
		{
			try
			{
				return await session.StatAsync(path, cancellationToken);
			}
			catch (RemoteFileException ex) when (ex.Reason is RemoteFailureReason.NotFound or RemoteFailureReason.NotADirectory)
			{
				return null;
			}
		}

		/// <summary>
		/// Renames or moves an item within its server and says where it is afterwards (<see cref="RemoteMove"/>). A name that is taken is handled by
		/// <paramref name="collision"/>; a replacement needs the server's <c>posix-rename</c> extension. A name that differs in case only never replaces anything:
		/// the file manager asks for a replacement then because on Windows it is the same item, but on a server it can be another one.
		/// </summary>
		public static Task<RemoteUrl> MoveAsync(RemoteItemState source, RemoteUrl targetFolder, string targetName, RemoteCollision collision, CancellationToken cancellationToken)
			=> RunAsync(source.Location, async (session, token) =>
			{
				var target = await RemoteMove.MoveAsync(session, source.RemotePath, targetFolder.Path ?? RemotePaths.Root, targetName, collision, token);

				return targetFolder.WithPath(target);
			}, cancellationToken);

		/// <summary>The failure of the remote layer behind <paramref name="error"/>: the error itself, or the inner failure of one that was said in the words of a local drive.</summary>
		public static Exception Original(Exception error)
			=> error is RemoteFileException or SftpOperationException or RemoteConnectionException
				? error
				: error.InnerException is RemoteFileException or SftpOperationException or RemoteConnectionException
					? error.InnerException
					: error;

		/// <summary>True when both locations are on the same server and use the same account (the paths may differ), so that an item can be moved between them by the server.</summary>
		public static bool IsSameLogin(RemoteUrl first, RemoteUrl second)
			=> first.WithPath(null).Equals(second.WithPath(null));

		/// <summary>How the remote layer is asked for a collision rule of the storage API.</summary>
		public static RemoteCollision ToRemote(Windows.Storage.CreationCollisionOption option)
			=> option switch
			{
				Windows.Storage.CreationCollisionOption.GenerateUniqueName => RemoteCollision.GenerateUniqueName,
				Windows.Storage.CreationCollisionOption.ReplaceExisting => RemoteCollision.ReplaceExisting,
				Windows.Storage.CreationCollisionOption.OpenIfExists => RemoteCollision.OpenIfExists,
				_ => RemoteCollision.FailIfExists,
			};

		public static RemoteCollision ToRemote(Windows.Storage.NameCollisionOption option)
			=> option switch
			{
				Windows.Storage.NameCollisionOption.GenerateUniqueName => RemoteCollision.GenerateUniqueName,
				Windows.Storage.NameCollisionOption.ReplaceExisting => RemoteCollision.ReplaceExisting,
				_ => RemoteCollision.FailIfExists,
			};
	}
}
