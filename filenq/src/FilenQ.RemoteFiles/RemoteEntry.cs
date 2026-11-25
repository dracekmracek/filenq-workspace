// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.RemoteFiles;

public enum RemoteEntryKind
{
	File,
	Directory,

	/// <summary>A symbolic link. A server that does not say so lists a link as what it points to.</summary>
	SymbolicLink,

	/// <summary>A socket, a device or a named pipe. Never opened or transferred. A protocol that cannot tell such an entry from a file never lists one.</summary>
	Other,
}

/// <summary>
/// A file, folder or link on the server, as the server reports it. What a protocol does not give is <see langword="null"/>, not a guess: a size that the
/// listing does not carry, the permission bits of a server that lists none, the owner of a protocol that has only numbers.
/// </summary>
public sealed record RemoteEntry
{
	/// <summary>The name within its folder: one valid path segment, except for the root, whose name is empty.</summary>
	public required string Name { get; init; }

	public required string FullPath { get; init; }

	public required RemoteEntryKind Kind { get; init; }

	/// <summary>Size in bytes, or <see langword="null"/> when the listing did not say. Meaningful for files; servers report anything for folders.</summary>
	public long? Size { get; init; }

	/// <summary>When the entry was last changed, or <see langword="null"/> when the listing did not say. See <see cref="IsModifiedExact"/> for how far to trust it.</summary>
	public DateTimeOffset? Modified { get; init; }

	/// <summary>
	/// True when <see cref="Modified"/> is in UTC to the second, so that two equal times mean that nothing was written in between. False when it is a local time to the minute that a
	/// listing in the style of <c>ls -l</c> gives: it is shown, and it is not used to tell whether a file changed.
	/// </summary>
	public bool IsModifiedExact { get; init; }

	/// <summary>The permission bits including setuid, setgid and sticky, as in <c>chmod</c> (<c>0o755</c> is 493), or <see langword="null"/> when the listing carries none. Never has the file type bits.</summary>
	public int? Mode { get; init; }

	/// <summary>The owner: a name where the protocol has names, the number as text where it has numbers, <see langword="null"/> when the listing carries none.</summary>
	public string? Owner { get; init; }

	/// <summary>The group, in the same way as <see cref="Owner"/>.</summary>
	public string? Group { get; init; }

	/// <summary>Where a symbolic link points, when the listing says.</summary>
	public string? LinkTarget { get; init; }

	public bool IsDirectory
		=> Kind is RemoteEntryKind.Directory;

	public bool IsFile
		=> Kind is RemoteEntryKind.File;

	public bool IsSymbolicLink
		=> Kind is RemoteEntryKind.SymbolicLink;
}

/// <summary>
/// What a caller knows of one state of a remote file: how big it was and when it was changed. A file that is not the same version afterwards was changed by somebody. No protocol has a
/// version of a file, so this is the best that a listing gives; <see cref="IsExact"/> says how far it can be trusted.
/// </summary>
/// <param name="Size">The size in bytes.</param>
/// <param name="Modified">The modification time.</param>
/// <param name="IsExact">The time is in UTC to the second (<see cref="RemoteEntry.IsModifiedExact"/>). A time of the other kind is never equal to one that is exact.</param>
public readonly record struct RemoteFileVersion(long Size, DateTimeOffset Modified, bool IsExact)
{
	/// <summary>The version that a listing shows, or <see langword="null"/> when it shows no size or no time.</summary>
	public static RemoteFileVersion? Of(RemoteEntry entry)
	{
		ArgumentNullException.ThrowIfNull(entry);

		return entry is { Size: { } size, Modified: { } modified } ? new RemoteFileVersion(size, modified, entry.IsModifiedExact) : null;
	}

	/// <summary>True when both have the same size and the same time and are exact alike: a time that is exact is never compared to one that is not.</summary>
	public bool Matches(RemoteFileVersion other)
		=> Size == other.Size && IsExact == other.IsExact && Modified == other.Modified;
}
