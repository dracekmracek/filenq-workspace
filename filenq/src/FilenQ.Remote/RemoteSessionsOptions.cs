// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Ftp;
using FilenQ.Sftp;

namespace FilenQ.Remote;

/// <summary>Limits and settings of <see cref="RemoteSessions"/>.</summary>
public sealed class RemoteSessionsOptions
{
	/// <summary>The most sessions of their own that transfers of one login may hold at the same time. A transfer that finds all of them in use waits.</summary>
	public int MaxTransferSessions { get; init; } = RemoteSessions.DefaultMaxTransferSessions;

	/// <summary>Settings of every session that is opened (time limits, buffer size); the defaults of <see cref="SftpOptions"/> when <see langword="null"/>.</summary>
	public SftpOptions? Sftp { get; init; }

	/// <summary>Settings of every FTP session that is opened (time limits, buffer size, the size of a folder); the defaults of <see cref="FtpOptions"/> when <see langword="null"/>.</summary>
	public FtpOptions? Ftp { get; init; }

	internal void Validate()
	{
		if (MaxTransferSessions is < 1 or > RemoteSessions.MaxTransferSessionsLimit)
			throw new ArgumentOutOfRangeException(nameof(MaxTransferSessions), MaxTransferSessions, $"The number of transfer sessions must be between 1 and {RemoteSessions.MaxTransferSessionsLimit}.");
	}
}
