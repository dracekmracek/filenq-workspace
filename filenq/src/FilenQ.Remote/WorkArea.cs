// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Remote;

/// <summary>
/// A private local folder under which the copy of a server's file that waits for something (a program that reads it, an upload that sends it on) gets a folder
/// of its own. What is in it came from a server or is on its way to one, and may be a configuration with a password, so the folder is the user's alone, its
/// contents are removed as soon as their owner is done (<see cref="WorkFolder.Dispose"/>), and what a crash or a program that held a file open leaves behind is
/// removed later by <see cref="Sweep"/>.
/// </summary>
/// <remarks>
/// The root must be a folder for this purpose only (a folder of the application's local data): <see cref="Sweep"/> removes only folders whose names are those that
/// <see cref="CreateFolder"/> gives, but nothing else about the root is checked.
/// </remarks>
public sealed class WorkArea
{
	private const int FolderNameLength = 12;
	private const int MaxFolderNameAttempts = 10;

	private readonly TimeProvider _time;

	public WorkArea(string root, TimeProvider? timeProvider = null)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(root);

		Root = Path.GetFullPath(root);
		_time = timeProvider ?? TimeProvider.System;
	}

	/// <summary>The folder that holds the work folders.</summary>
	public string Root { get; }

	/// <summary>Creates a new, empty work folder. Its owner disposes it.</summary>
	/// <exception cref="IOException">The root or the folder cannot be created.</exception>
	public WorkFolder CreateFolder()
	{
		CreatePrivateDirectory(Root);

		for (int attempt = 0; attempt < MaxFolderNameAttempts; attempt++)
		{
			string folder = Path.Combine(Root, Guid.NewGuid().ToString("N")[..FolderNameLength]);

			if (Directory.Exists(folder) || File.Exists(folder))
				continue;

			CreatePrivateDirectory(folder);

			return new WorkFolder(folder);
		}

		throw new IOException("No unused folder name was found.");
	}

	/// <summary>
	/// Removes the work folders that nothing was written to for <paramref name="olderThan"/>: what a crash left, or what a program that held a file open
	/// when the folder was disposed. A folder in use is young, because it was created (and its files written) a short time ago. Returns how many were removed.
	/// </summary>
	/// <remarks>Only a real folder directly in the root with the name of a work folder is touched; nothing else in the root is, and no link is followed.</remarks>
	public int Sweep(TimeSpan olderThan)
	{
		if (olderThan < TimeSpan.Zero)
			throw new ArgumentOutOfRangeException(nameof(olderThan), "The age cannot be negative.");

		if (!Directory.Exists(Root))
			return 0;

		DateTime limit = _time.GetUtcNow().UtcDateTime - olderThan;
		int removed = 0;

		foreach (string folder in Directory.EnumerateDirectories(Root))
		{
			if (!IsWorkFolderName(Path.GetFileName(folder)) || new DirectoryInfo(folder).LinkTarget is not null)
				continue;

			try
			{
				if (NewestWrite(folder) >= limit)
					continue;

				Directory.Delete(folder, recursive: true);
				removed++;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				// A program still holds a file of it; the next sweep tries again.
			}
		}

		return removed;
	}

	internal static void MakePrivate(string file)
	{
		// On Windows a file in the user's local application data is private already.
		if (!OperatingSystem.IsWindows())
			File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
	}

	private static void CreatePrivateDirectory(string path)
	{
		if (OperatingSystem.IsWindows())
			_ = Directory.CreateDirectory(path);
		else
			_ = Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
	}

	private static bool IsWorkFolderName(string name)
	{
		if (name.Length != FolderNameLength)
			return false;

		foreach (char c in name)
		{
			if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
				return false;
		}

		return true;
	}

	/// <summary>The latest time that the folder or one of its direct entries was written.</summary>
	private static DateTime NewestWrite(string folder)
	{
		DateTime newest = Directory.GetLastWriteTimeUtc(folder);

		foreach (string entry in Directory.EnumerateFileSystemEntries(folder))
		{
			DateTime written = File.GetLastWriteTimeUtc(entry);

			if (written > newest)
				newest = written;
		}

		return newest;
	}
}

/// <summary>A folder of a <see cref="WorkArea"/> that one owner uses; disposing removes it with everything in it.</summary>
public sealed class WorkFolder : IDisposable
{
	private int _disposed;

	internal WorkFolder(string path)
	{
		Path = path;
	}

	/// <summary>The full path of the folder.</summary>
	public string Path { get; }

	/// <summary>The path of a file with <paramref name="fileName"/> in the folder.</summary>
	/// <exception cref="ArgumentException"><paramref name="fileName"/> is not a plain file name (it names a path, or is empty).</exception>
	public string FilePath(string fileName)
	{
		ArgumentException.ThrowIfNullOrEmpty(fileName);

		if (!string.Equals(System.IO.Path.GetFileName(fileName), fileName, StringComparison.Ordinal) || fileName is "." or "..")
			throw new ArgumentException("The name must be a plain file name.", nameof(fileName));

		return System.IO.Path.Combine(Path, fileName);
	}

	/// <summary>Removes the folder. A file that a program still holds open is left to <see cref="WorkArea.Sweep"/>; this does not throw for it.</summary>
	public void Dispose()
	{
		if (Interlocked.Exchange(ref _disposed, 1) != 0)
			return;

		try
		{
			Directory.Delete(Path, recursive: true);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			// A program still holds a file of it, or somebody removed the folder already.
		}
	}
}
