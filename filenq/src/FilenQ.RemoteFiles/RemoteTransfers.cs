// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.RemoteFiles;

/// <summary>Progress of one transfer. <see cref="TotalBytes"/> is <see langword="null"/> when the size is not known.</summary>
public readonly record struct RemoteTransferProgress(long BytesTransferred, long? TotalBytes)
{
	/// <summary>The fraction that is done (0 to 1), or <see langword="null"/> when the size is not known.</summary>
	public double? Fraction
		=> TotalBytes is > 0 ? Math.Min(1.0, (double)BytesTransferred / TotalBytes.Value) : (TotalBytes is 0 ? 1.0 : null);
}

/// <summary>What a finished download did.</summary>
/// <param name="Bytes">Size of the downloaded file.</param>
/// <param name="ResumedFromBytes">How much of the file was already there from an interrupted attempt and was not transferred again (0 for a fresh download).</param>
public readonly record struct RemoteDownloadResult(long Bytes, long ResumedFromBytes);

public sealed class RemoteDownloadOptions
{
	/// <summary>Replace an existing local file. Off: the download is refused (<see cref="IOException"/>) before anything is transferred.</summary>
	public bool Overwrite { get; init; }

	/// <summary>
	/// Continue an interrupted download of the same remote file version. The partial data lives next to the target in a file whose name holds the size and modification time of the remote file,
	/// so a remote file that changed is downloaded again from the start. A server that cannot continue a transfer, or that gives no exact time, starts it over.
	/// </summary>
	public bool Resume { get; init; } = true;

	/// <summary>Give the local file the modification time of the remote file, when the server gave it exactly.</summary>
	public bool PreserveModifiedTime { get; init; } = true;
}

public sealed class RemoteUploadOptions
{
	/// <summary>Replace an existing remote file. Off: the upload is refused with <see cref="RemoteFailureReason.AlreadyExists"/>.</summary>
	public bool Overwrite { get; init; }

	/// <summary>Give the remote file the modification time of the local file, when the server can set it. A server that cannot gives it the time of the upload.</summary>
	public bool PreserveModifiedTime { get; init; } = true;

	/// <summary>
	/// Permission bits for the remote file, applied before it receives its final name. <see langword="null"/>: a replaced file keeps the permissions it had (a script stays executable) and a new
	/// file gets what the server gives a new file.
	/// </summary>
	public int? Permissions { get; init; }

	/// <summary>
	/// Write the data straight into the final file instead of into a temporary file that is renamed when complete. It saves requests (worth it for many small files) and works in a folder where the
	/// user may change a file but not create one, but an interrupted upload then leaves a damaged or half-written file. Off by default.
	/// </summary>
	public bool WriteDirectly { get; init; }

	/// <summary>
	/// The version of the remote file that the caller started from. When the remote file is now another version, nothing is replaced and the upload fails with
	/// <see cref="RemoteFailureReason.Conflict"/>; this is what a remote-edit save uses to avoid overwriting somebody else's change. A file of that version is the one that may be replaced, so
	/// <see cref="Overwrite"/> is not looked at when this is set. The check and the replacement are separate requests, so a change in between is not caught.
	/// </summary>
	public RemoteFileVersion? ExpectedRemoteVersion { get; init; }
}
