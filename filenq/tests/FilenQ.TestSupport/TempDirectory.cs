// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.TestSupport;

/// <summary>A private, uniquely named temporary directory that is deleted on dispose.</summary>
public sealed class TempDirectory : IDisposable
{
	public TempDirectory(string prefix)
		: this(Create(System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}")))
	{
	}

	private TempDirectory(DirectoryInfo directory)
	{
		Path = directory.FullName;
	}

	public string Path { get; }

	/// <summary>
	/// A private directory with a short path, for what has to hold a Unix socket: the path of a socket is limited to 104 characters on macOS, and the default temporary folder
	/// there leaves too little room under that. It is made under <c>/tmp</c> where that exists, with a name that is random enough for no two tests to meet.
	/// </summary>
	public static TempDirectory CreateShort(string prefix)
	{
		string root = Directory.Exists("/tmp") ? "/tmp" : System.IO.Path.GetTempPath();

		return new TempDirectory(Create(System.IO.Path.Combine(root, $"{prefix}-{Guid.NewGuid():N}"[..(prefix.Length + 9)])));
	}

	public string Combine(string name)
		=> System.IO.Path.Combine(Path, name);

	public void Dispose()
	{
		// Child processes can hold files for a moment after being killed; retry briefly.
		for (int attempt = 0; attempt < 5; attempt++)
		{
			try
			{
				if (Directory.Exists(Path))
					Directory.Delete(Path, recursive: true);

				return;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				Thread.Sleep(100);
			}
		}
	}

	private static DirectoryInfo Create(string path)
	{
		DirectoryInfo directory = Directory.CreateDirectory(path);

		// Keys and database files must not be readable by other local users.
		if (!OperatingSystem.IsWindows())
			File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

		return directory;
	}
}
