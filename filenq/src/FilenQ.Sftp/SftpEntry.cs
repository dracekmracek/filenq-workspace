// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Sftp;

public enum SftpEntryKind
{
	File,
	Directory,
	SymbolicLink,

	/// <summary>A socket, a device or a named pipe. Never opened or transferred by the library.</summary>
	Other,
}

/// <summary>
/// A file, folder or link on the server, as the server reports it. Times have the resolution of the protocol (one second). The permission bits
/// are what the server says; the numeric owner is shown as is because the protocol version in use carries no names.
/// </summary>
public sealed record SftpEntry
{
	/// <summary>The name within its folder. Always a valid single path segment (<see cref="SftpPath.IsValidName"/>), except for the root, whose name is empty.</summary>
	public required string Name { get; init; }

	public required string FullPath { get; init; }

	public required SftpEntryKind Kind { get; init; }

	/// <summary>Size in bytes. Meaningful for files; servers report anything for folders.</summary>
	public long Size { get; init; }

	public DateTimeOffset Modified { get; init; }

	public DateTimeOffset Accessed { get; init; }

	/// <summary>The permission bits including setuid, setgid and sticky, as in <c>chmod</c> (<c>0o755</c> is 493). Never has the file type bits.</summary>
	public int Mode { get; init; }

	public int OwnerId { get; init; }

	public int GroupId { get; init; }

	public bool IsDirectory
		=> Kind is SftpEntryKind.Directory;

	public bool IsFile
		=> Kind is SftpEntryKind.File;

	public bool IsSymbolicLink
		=> Kind is SftpEntryKind.SymbolicLink;
}

/// <summary>What identifies one version of a remote file for a conflict check: its size and modification time (to the second).</summary>
public readonly record struct SftpFileVersion(long Size, DateTimeOffset Modified)
{
	public static SftpFileVersion Of(SftpEntry entry)
	{
		ArgumentNullException.ThrowIfNull(entry);

		return new SftpFileVersion(entry.Size, TruncateToSeconds(entry.Modified));
	}

	/// <summary>True when <paramref name="other"/> is the same version, comparing times at the resolution of the protocol.</summary>
	public bool Matches(SftpFileVersion other)
		=> Size == other.Size && TruncateToSeconds(Modified) == TruncateToSeconds(other.Modified);

	private static DateTimeOffset TruncateToSeconds(DateTimeOffset value)
		=> DateTimeOffset.FromUnixTimeSeconds(value.ToUnixTimeSeconds());
}
