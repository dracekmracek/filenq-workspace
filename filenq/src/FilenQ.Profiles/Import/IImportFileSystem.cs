// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Profiles.Import;

/// <summary>
/// The files that an import reads. An import reads files that were written by other programs and may be anything, so a read is bounded and never throws; tests give a file system in memory.
/// </summary>
public interface IImportFileSystem
{
	/// <summary>The bytes of a file, or <see langword="null"/> when there is no such file, it cannot be read or it is larger than the import takes.</summary>
	byte[]? ReadFile(string path);

	/// <summary>The names (not the paths) of what is in a folder; empty when there is no such folder or it cannot be read.</summary>
	IReadOnlyList<string> ListEntries(string folder);

	bool FileExists(string path);

	bool FolderExists(string path);
}

/// <summary>The files of this computer.</summary>
public sealed class LocalImportFileSystem : IImportFileSystem
{
	/// <summary>The largest file that an import reads. A file of settings is a few kilobytes; anything near this is not one.</summary>
	public const long MaxFileBytes = 4L * 1024 * 1024;

	public byte[]? ReadFile(string path)
	{
		try
		{
			FileInfo info = new(path);

			if (!info.Exists || info.Length > MaxFileBytes)
				return null;

			using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

			// The size may have changed since it was looked at: read at most one byte more than allowed and refuse a file that has it.
			using MemoryStream buffer = new();
			byte[] block = new byte[16 * 1024];
			int read;

			while ((read = stream.Read(block, 0, block.Length)) > 0)
			{
				buffer.Write(block, 0, read);

				if (buffer.Length > MaxFileBytes)
					return null;
			}

			return buffer.ToArray();
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
		{
			return null;
		}
	}

	public IReadOnlyList<string> ListEntries(string folder)
	{
		try
		{
			return [.. Directory.EnumerateFileSystemEntries(folder).Select(static path => Path.GetFileName(path))];
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
		{
			return [];
		}
	}

	public bool FileExists(string path)
	{
		try
		{
			return File.Exists(path);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
		{
			return false;
		}
	}

	public bool FolderExists(string path)
	{
		try
		{
			return Directory.Exists(path);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
		{
			return false;
		}
	}
}
