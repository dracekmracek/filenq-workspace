// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.TestSupport;

/// <summary>A private, uniquely named temporary directory that is deleted on dispose.</summary>
public sealed class TempDirectory : IDisposable
{
	public TempDirectory(string prefix)
	{
		Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}");
		Directory.CreateDirectory(Path);

		// Keys and database files must not be readable by other local users.
		if (!OperatingSystem.IsWindows())
			File.SetUnixFileMode(Path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
	}

	public string Path { get; }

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
}
