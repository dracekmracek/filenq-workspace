// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Renci.SshNet.Sftp;

namespace FilenQ.Sftp.Tests;

/// <summary>
/// A listing entry the way a server could describe it, for the cases no real server can produce (a name with a slash, a name that is
/// <c>..</c>). It takes the attributes object from a real file, because the library offers no way to make one.
/// </summary>
internal sealed class FakeSftpFile(string name, string directory, SftpFileAttributes attributes, List<string> deleted, bool isDirectory = false) : ISftpFile
{
	public SftpFileAttributes Attributes { get; } = attributes;

	public string Name { get; } = name;

	public string FullName { get; } = directory.TrimEnd('/') + "/" + name;

	public bool IsDirectory { get; } = isDirectory;

	public bool IsRegularFile
		=> !IsDirectory;

	public bool IsSymbolicLink
		=> false;

	public long Length
		=> 7;

	public int UserId { get; set; } = 1000;

	public int GroupId { get; set; } = 1000;

	public DateTime LastAccessTime { get; set; } = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

	public DateTime LastWriteTime { get; set; } = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

	public DateTime LastAccessTimeUtc { get; set; } = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

	public DateTime LastWriteTimeUtc { get; set; } = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

	public bool IsSocket => false;

	public bool IsBlockDevice => false;

	public bool IsCharacterDevice => false;

	public bool IsNamedPipe => false;

	public bool OwnerCanRead { get; set; } = true;

	public bool OwnerCanWrite { get; set; } = true;

	public bool OwnerCanExecute { get; set; }

	public bool GroupCanRead { get; set; } = true;

	public bool GroupCanWrite { get; set; }

	public bool GroupCanExecute { get; set; }

	public bool OthersCanRead { get; set; } = true;

	public bool OthersCanWrite { get; set; }

	public bool OthersCanExecute { get; set; }

	public void SetPermissions(short mode)
		=> throw new NotSupportedException();

	public void Delete()
		=> deleted.Add(Name);

	public Task DeleteAsync(CancellationToken cancellationToken)
	{
		deleted.Add(Name);
		return Task.CompletedTask;
	}

	public void MoveTo(string destFileName)
		=> throw new NotSupportedException();

	public void UpdateStatus()
		=> throw new NotSupportedException();
}
