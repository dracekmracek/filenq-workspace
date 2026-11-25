// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.RemoteFiles;

/// <summary>
/// What a walk that changes permissions (<see cref="RemotePermissionChanger"/>) asks of a server besides changing: the content of a folder, and the bits of the item that was named when what the server said
/// of it had none. Inside a folder the walk must know a link when it meets one, because it never follows one: a tree must not lead the change out of itself, or round in a circle.
/// </summary>
/// <remarks>
/// The session answers that by itself when its listing tells a link from what it points to and its answer about one item has the bits, and then no source is needed. A protocol whose usual listing follows
/// links and whose answer about an item often has no bits (the machine-readable answers of an FTP server) gives a source that asks in the way that does not.
/// </remarks>
public interface IPermissionWalkSource
{
	/// <summary>Lists a folder. A link is listed as a link, and an entry whose name begins with a dot is listed like any other.</summary>
	/// <exception cref="RemoteFileException">The folder cannot be read, or the connection failed.</exception>
	IAsyncEnumerable<RemoteEntry> ListAsync(string path, CancellationToken cancellationToken);

	/// <summary>
	/// Finds the permission bits of the item that was named, which the walk asks for only when what the server said of it had none and the change needs them. The bits are those of the item itself: of a link
	/// they are not those of what it points to, and it has none to give.
	/// </summary>
	/// <returns>The bits, or <see langword="null"/> when they cannot be found.</returns>
	/// <exception cref="RemoteFileException">The connection failed.</exception>
	Task<int?> FindModeAsync(string path, CancellationToken cancellationToken);
}
