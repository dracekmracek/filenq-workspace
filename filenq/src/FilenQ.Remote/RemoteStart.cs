// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles;

namespace FilenQ.Remote;

/// <summary>Where the file view of a login starts, and whether the folder that was asked for had to be given up.</summary>
/// <param name="Path">The folder on the server.</param>
/// <param name="FellBack"><see langword="true"/> when a folder was asked for and the server cannot show it, so that <paramref name="Path"/> is the folder the server starts in.</param>
public readonly record struct RemoteStartFolder(string Path, bool FellBack);

/// <summary>Works out where the file view of a login starts, once the session of the login is open.</summary>
public static class RemoteStart
{
	/// <summary>
	/// The folder to show first: <paramref name="requested"/> (the "start in folder" of a login, or the path of an address) when the server can show it, otherwise the
	/// folder that the server starts in. A relative folder is taken from the folder the server starts in, and <c>~</c> is that folder.
	/// </summary>
	/// <param name="session">An open session of the login.</param>
	/// <param name="requested">The folder that was asked for, or <see langword="null"/> or blank for none.</param>
	/// <exception cref="RemoteFileException">The connection was lost, or the server stopped answering, while the folder was looked at. A folder that cannot be shown is not a failure.</exception>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
	public static async Task<RemoteStartFolder> ResolveAsync(IRemoteFileSession session, string? requested, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(session);

		string initial = session.InitialDirectory;

		if (string.IsNullOrWhiteSpace(requested))
			return new RemoteStartFolder(initial, FellBack: false);

		string folder = RemoteConnector.ResolveRequestedFolder(requested, initial);

		try
		{
			RemoteEntry entry = await session.StatAsync(folder, cancellationToken).ConfigureAwait(false);

			if (entry.Kind is RemoteEntryKind.Directory)
				return new RemoteStartFolder(folder, FellBack: false);
		}
		catch (Exception ex) when (RemoteConnector.IsFolderProblem(ex))
		{
			// The folder cannot be shown (it is not there, not allowed, or no path a server could take); the session itself is fine.
		}

		return new RemoteStartFolder(initial, FellBack: true);
	}
}
