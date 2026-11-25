// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.RemoteFiles;

public enum RemoteProtocol
{
	Sftp,
	Ftp,
}

public enum RemoteSessionState
{
	/// <summary>The session is usable.</summary>
	Connected,

	/// <summary>The connection was lost, or a call left it in a state that cannot be continued. Every operation fails with <see cref="RemoteFailureReason.ConnectionLost"/>; open a new session to continue.</summary>
	Faulted,

	Closed,
}

/// <summary>What a screen may offer for a session. A flag that is not set means that the protocol or the server cannot do it; a flag that is set does not promise that this server will (see each member).</summary>
[Flags]
public enum RemoteFeatures
{
	None = 0,

	/// <summary>
	/// Permission bits can be shown and changed. A protocol that has no standard for it (FTP's <c>SITE CHMOD</c>) sets the flag and leaves it to the server to refuse with
	/// <see cref="RemoteFailureReason.Unsupported"/>.
	/// </summary>
	Permissions = 1,

	/// <summary>The modification time of a remote file can be set.</summary>
	SetModifiedTime = 2,

	/// <summary>An interrupted download can be continued from where it stopped. It also needs a modification time that is exact (<see cref="RemoteEntry.IsModifiedExact"/>).</summary>
	ResumeDownload = 4,

	/// <summary>Every entry that the server lists has an exact modification time (<see cref="RemoteEntry.IsModifiedExact"/>).</summary>
	ExactModifiedTimes = 8,
}

public sealed class RemoteSessionFaultedEventArgs(RemoteFileException exception) : EventArgs
{
	public RemoteFileException Exception { get; } = exception;
}

/// <summary>
/// A connection to a server's file system, protocol aside. A session does one thing at a time over one connection (the protocols have one conversation per connection, or serialize
/// it), so a long transfer holds the browsing of the same session; use another session for it. Paths are absolute remote paths with <c>/</c> separators. A call that fails on the server's side or
/// on the way throws <see cref="RemoteFileException"/>; one that fails on the local file system throws the usual <see cref="IOException"/>; a path that no server could use throws
/// <see cref="ArgumentException"/>; a canceled call throws <see cref="OperationCanceledException"/>.
/// </summary>
public interface IRemoteFileSession : IAsyncDisposable
{
	RemoteProtocol Protocol { get; }

	/// <summary>The server as <c>host:port</c>, for messages and logs. Holds no user name and no secret.</summary>
	string Endpoint { get; }

	RemoteSessionState State { get; }

	RemoteFeatures Features { get; }

	/// <summary>The folder the server starts in, usually the user's home folder (an absolute path).</summary>
	string InitialDirectory { get; }

	/// <summary>Raised at most once, when an open session loses its connection or ends in a state that cannot be continued.</summary>
	event EventHandler<RemoteSessionFaultedEventArgs>? Faulted;

	/// <summary>True for a name that can be one segment of a path on this protocol: not empty, not <c>.</c> or <c>..</c>, and without what the protocol cannot carry in a name. A name from a server that is not valid is never listed.</summary>
	bool IsValidName(string? name);

	/// <summary>Lists a folder. The names of the entries are valid (<see cref="IsValidName"/>); the order is the server's.</summary>
	/// <exception cref="RemoteFileException"><see cref="RemoteFailureReason.NotFound"/> or <see cref="RemoteFailureReason.NotADirectory"/> for the folder, or the connection failed.</exception>
	IAsyncEnumerable<RemoteEntry> ListAsync(string path, CancellationToken cancellationToken = default);

	/// <exception cref="RemoteFileException"><see cref="RemoteFailureReason.NotFound"/> when nothing is there.</exception>
	Task<RemoteEntry> StatAsync(string path, CancellationToken cancellationToken = default);

	Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default);

	/// <summary>Makes a folder, with its parents when <paramref name="createParents"/> is set (then a folder that exists is not a failure).</summary>
	Task CreateDirectoryAsync(string path, bool createParents = false, CancellationToken cancellationToken = default);

	/// <summary>Makes an empty file. A file that exists is refused with <see cref="RemoteFailureReason.AlreadyExists"/>, or emptied when <paramref name="overwrite"/> is set.</summary>
	Task CreateFileAsync(string path, bool overwrite = false, CancellationToken cancellationToken = default);

	/// <summary>Deletes a file, a link (never what it points to) or a folder. A folder that is not empty is deleted with everything in it only when <paramref name="recursive"/> is set.</summary>
	Task DeleteAsync(string path, bool recursive = false, CancellationToken cancellationToken = default);

	/// <summary>Renames or moves within the server. A target that exists is refused with <see cref="RemoteFailureReason.AlreadyExists"/>, or replaced when <paramref name="overwrite"/> is set.</summary>
	Task RenameAsync(string oldPath, string newPath, bool overwrite = false, CancellationToken cancellationToken = default);

	/// <param name="mode">The permission bits as in <c>chmod</c> (<c>0o755</c> is 493), setuid, setgid and sticky included.</param>
	Task SetPermissionsAsync(string path, int mode, CancellationToken cancellationToken = default);

	Task SetModifiedTimeAsync(string path, DateTimeOffset modified, CancellationToken cancellationToken = default);

	/// <summary>
	/// Downloads a file through a part file next to the target, so that the target is never half written. Progress is reported at most every 100 milliseconds and never backwards. A canceled download
	/// returns at once and keeps what arrived in the part file for the next call to continue from. A protocol that has to close the connection to stop a transfer (FTP) ends the session with it
	/// (<see cref="State"/> becomes <see cref="RemoteSessionState.Faulted"/>): a caller that goes on after a cancellation gives every transfer a session of its own.
	/// </summary>
	Task<RemoteDownloadResult> DownloadFileAsync(
		string remotePath,
		string localPath,
		RemoteDownloadOptions? options = null,
		IProgress<RemoteTransferProgress>? progress = null,
		CancellationToken cancellationToken = default);

	/// <summary>
	/// Uploads a file, by default through a temporary file that replaces the target only when it is complete. Returns the entry of the file as the server lists it afterwards. A canceled upload leaves
	/// the file that it was to replace as it was and removes its temporary file; the session goes on.
	/// </summary>
	Task<RemoteEntry> UploadFileAsync(
		string localPath,
		string remotePath,
		RemoteUploadOptions? options = null,
		IProgress<RemoteTransferProgress>? progress = null,
		CancellationToken cancellationToken = default);
}
