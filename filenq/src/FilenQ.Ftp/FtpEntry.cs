// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Ftp;

public enum FtpEntryKind
{
	File,
	Directory,

	/// <summary>
	/// A symbolic link. Only a listing in the style of <c>ls -l</c> says so: the machine-readable listing (<c>MLSD</c>) of most servers shows what a link points to instead. A socket, a device or a named
	/// pipe is not told apart from a file: the client library does not tell them apart, and neither does a listing that does not name the type.
	/// </summary>
	SymbolicLink,
}

/// <summary>
/// A file, folder or link on the server, as the server reports it. What the protocol does not give is <see langword="null"/>, not a guess: a size that the listing
/// does not carry, the permission bits of a server that lists no <c>ls -l</c> style line.
/// </summary>
public sealed record FtpEntry
{
	/// <summary>The name within its folder. Always a valid single path segment (<see cref="FtpPath.IsValidName"/>), except for the root, whose name is empty.</summary>
	public required string Name { get; init; }

	public required string FullPath { get; init; }

	public required FtpEntryKind Kind { get; init; }

	/// <summary>Size in bytes, or <see langword="null"/> when the listing did not say. Meaningful for files; servers report anything for folders.</summary>
	public long? Size { get; init; }

	/// <summary>When the entry was last changed, or <see langword="null"/> when the listing did not say. See <see cref="IsModifiedExact"/> for how far to trust it.</summary>
	public DateTimeOffset? Modified { get; init; }

	/// <summary>
	/// True when <see cref="Modified"/> is in UTC to the second, as a machine-readable listing and <c>MDTM</c> give it. False when it came from a listing in the style of
	/// <c>ls -l</c>, which has the server's local time to the minute (or the day, for old files) and no time zone: it is shown, and it is not used to tell whether a file changed.
	/// </summary>
	public bool IsModifiedExact { get; init; }

	/// <summary>The permission bits including setuid, setgid and sticky, as in <c>chmod</c> (<c>0o755</c> is 493), or <see langword="null"/> when the listing carries none. Never has the file type bits.</summary>
	public int? Mode { get; init; }

	/// <summary>The owner as the listing names it, when it does.</summary>
	public string? Owner { get; init; }

	/// <summary>The group as the listing names it, when it does.</summary>
	public string? Group { get; init; }

	/// <summary>Where a symbolic link points, when the listing says.</summary>
	public string? LinkTarget { get; init; }

	public bool IsDirectory
		=> Kind is FtpEntryKind.Directory;

	public bool IsFile
		=> Kind is FtpEntryKind.File;

	public bool IsSymbolicLink
		=> Kind is FtpEntryKind.SymbolicLink;
}
