// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Connections.HostKeys;

/// <summary>
/// The file of trusted host keys cannot be used. A failure never changes the file and never reads as an empty list: a list of keys that
/// cannot be read is not the same as a list with no keys, because that would turn "the key of this server has changed" into "this server
/// is new" and ask the user to trust whatever the network offers.
/// </summary>
public class HostKeyStoreException(string message, string filePath, Exception? innerException = null) : IOException(message, innerException)
{
	/// <summary>The file of trusted host keys.</summary>
	public string FilePath { get; } = filePath;
}

/// <summary>The file is damaged, or it was edited into something that is not a list of host keys.</summary>
public sealed class HostKeyStoreCorruptException(string filePath, string reason, Exception? innerException = null)
	: HostKeyStoreException($"The file of trusted host keys is damaged: {reason}. Repair it, restore the backup next to it, or delete it to start with an empty list.", filePath, innerException);

/// <summary>The file was written by a newer version of the application, which this version must not read and overwrite.</summary>
public sealed class HostKeyStoreTooNewException(string filePath, int version, int supportedVersion)
	: HostKeyStoreException($"The file of trusted host keys has version {version}; this version of the application reads versions up to {supportedVersion}. Update the application.", filePath)
{
	public int Version { get; } = version;

	public int SupportedVersion { get; } = supportedVersion;
}

/// <summary>Another process holds the file of trusted host keys for longer than a change may wait.</summary>
public sealed class HostKeyStoreLockedException(string filePath, Exception? innerException = null)
	: HostKeyStoreException("The file of trusted host keys is in use by another process. Try again in a moment.", filePath, innerException);
