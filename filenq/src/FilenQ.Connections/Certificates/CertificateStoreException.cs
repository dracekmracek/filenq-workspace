// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Connections.Certificates;

/// <summary>
/// The file of trusted certificates cannot be used. A failure never changes the file and never reads as an empty list: a list of certificates that cannot be read is not the same as
/// a list with none, because that would turn "the certificate of this server has changed" into "this server is new" and ask a person to trust whatever the network offers.
/// </summary>
public class CertificateStoreException(string message, string filePath, Exception? innerException = null) : IOException(message, innerException)
{
	/// <summary>The file of trusted certificates.</summary>
	public string FilePath { get; } = filePath;
}

/// <summary>The file is damaged, or it was edited into something that is not a list of trusted certificates.</summary>
public sealed class CertificateStoreCorruptException(string filePath, string reason, Exception? innerException = null)
	: CertificateStoreException($"The file of trusted certificates is damaged: {reason}. Repair it, restore the backup next to it, or delete it to start with an empty list.", filePath, innerException);

/// <summary>The file was written by a newer version of the application, which this version must not read and overwrite.</summary>
public sealed class CertificateStoreTooNewException(string filePath, int version, int supportedVersion)
	: CertificateStoreException($"The file of trusted certificates has version {version}; this version of the application reads versions up to {supportedVersion}. Update the application.", filePath)
{
	public int Version { get; } = version;

	public int SupportedVersion { get; } = supportedVersion;
}

/// <summary>Another process holds the file of trusted certificates for longer than a change may wait.</summary>
public sealed class CertificateStoreLockedException(string filePath, Exception? innerException = null)
	: CertificateStoreException("The file of trusted certificates is in use by another process. Try again in a moment.", filePath, innerException);
