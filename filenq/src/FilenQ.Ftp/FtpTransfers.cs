// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Ftp;

/// <summary>Progress of one transfer. <see cref="TotalBytes"/> is <see langword="null"/> when the size is not known.</summary>
public readonly record struct FtpTransferProgress(long BytesTransferred, long? TotalBytes)
{
	/// <summary>The fraction that is done (0 to 1), or <see langword="null"/> when the size is not known.</summary>
	public double? Fraction
		=> TotalBytes is > 0 ? Math.Min(1.0, (double)BytesTransferred / TotalBytes.Value) : (TotalBytes is 0 ? 1.0 : null);
}

/// <summary>What a finished download did.</summary>
/// <param name="Bytes">Size of the downloaded file.</param>
/// <param name="ResumedFromBytes">How much of the file was already there from an interrupted attempt and was not transferred again (0 for a fresh download).</param>
public readonly record struct FtpDownloadResult(long Bytes, long ResumedFromBytes);

/// <summary>
/// What a caller knows of one state of a remote file: how big it was and when it was changed. A file that is not the same version afterwards was changed by somebody. The protocol has no
/// version of a file, so this is the best that the listing gives; see <see cref="IsExact"/> for how far it can be trusted.
/// </summary>
/// <param name="IsExact">The modification time is in UTC to the second (<see cref="FtpEntry.IsModifiedExact"/>). A time of the other kind is the server's local time to the minute, and a file that was changed within the same minute to the same size looks unchanged.</param>
public readonly record struct FtpFileVersion(long Size, DateTimeOffset Modified, bool IsExact)
{
	/// <summary>The version that a listing shows, or <see langword="null"/> when it shows no size or no time.</summary>
	public static FtpFileVersion? Of(FtpEntry entry)
	{
		ArgumentNullException.ThrowIfNull(entry);

		return entry is { Size: { } size, Modified: { } modified } ? new FtpFileVersion(size, modified, entry.IsModifiedExact) : null;
	}

	/// <summary>True when both are the same size, the same time and of the same kind: a time that is exact is never compared to one that is not.</summary>
	public bool Matches(FtpFileVersion other)
		=> Size == other.Size && IsExact == other.IsExact && Modified == other.Modified;
}

public sealed class FtpDownloadOptions
{
	/// <summary>Replace an existing local file. Off: the download is refused (<see cref="IOException"/>) before anything is transferred.</summary>
	public bool Overwrite { get; init; }

	/// <summary>
	/// Continue an interrupted download of the same remote file version. The partial data lives next to the target in a file whose name holds the size and modification time of the remote file, so a remote
	/// file that changed is downloaded again from the start. It needs a server that continues transfers (<see cref="FtpServerFeatures.Resume"/>) and a modification time that is exact
	/// (<see cref="FtpEntry.IsModifiedExact"/>): the time of a listing in the style of <c>ls -l</c> is to the minute, which cannot tell a changed file from an unchanged one. Without either, the download starts over.
	/// </summary>
	public bool Resume { get; init; } = true;

	/// <summary>Give the local file the modification time of the remote file, when the server gave it exactly (<see cref="FtpEntry.IsModifiedExact"/>).</summary>
	public bool PreserveModifiedTime { get; init; } = true;
}

public sealed class FtpUploadOptions
{
	/// <summary>Replace an existing remote file. Off: the upload is refused with <see cref="FtpFailureReason.AlreadyExists"/>.</summary>
	public bool Overwrite { get; init; }

	/// <summary>Give the remote file the modification time of the local file, when the server can set it (<see cref="FtpServerFeatures.SetModifiedTime"/>). A server that cannot gives it the time of the upload.</summary>
	public bool PreserveModifiedTime { get; init; } = true;

	/// <summary>
	/// Permission bits for the remote file, applied before it receives its final name; the server must understand <c>SITE CHMOD</c>, or the upload fails with <see cref="FtpFailureReason.Unsupported"/>.
	/// <see langword="null"/>: a replaced file keeps the permissions it had, as far as the server lists them (an upload that replaces such a file fails rather than lets it lose them), and a new file gets what the server gives a new file.
	/// </summary>
	public int? Permissions { get; init; }

	/// <summary>
	/// Write the data straight into the final file instead of into a temporary file that is renamed when complete. It saves requests and keeps the permissions and the owner of a file that is
	/// replaced, but an interrupted upload leaves a damaged or half-written file. A path that is a symbolic link is always written this way: a rename would replace the link itself. Off by default.
	/// </summary>
	public bool WriteDirectly { get; init; }

	/// <summary>
	/// The version of the remote file that the caller started from. When the remote file is now another version, nothing is replaced and the upload fails with <see cref="FtpFailureReason.Conflict"/>; this is what
	/// a remote-edit save uses to avoid overwriting somebody else's change. A file of that version is the one that may be replaced, so <see cref="Overwrite"/> is not looked at when this is set. The check and
	/// the replacement are separate requests, so a change in between is not caught.
	/// </summary>
	public FtpFileVersion? ExpectedRemoteVersion { get; init; }
}
