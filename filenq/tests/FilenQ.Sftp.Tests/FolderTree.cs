// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.TestSupport;

namespace FilenQ.Sftp.Tests;

/// <summary>Trees for the folder transfer tests, and the witness that compares them: ordinary file APIs, independent of the library.</summary>
internal static class FolderTree
{
	/// <summary>Files in the tree that <see cref="CreateStandardTree"/> makes.</summary>
	public const int StandardFileCount = 7;

	/// <summary>Folders in it (the folder it is made in does not count).</summary>
	public const int StandardFolderCount = 4;

	/// <summary>
	/// The tree below <paramref name="root"/> as text, one line per entry in a fixed order: folders end in a slash, files carry their length and SHA-256, a link is only
	/// named and never followed. Two trees that are the same give the same lines.
	/// </summary>
	public static List<string> Snapshot(string root)
	{
		List<string> lines = [];
		Walk(root, string.Empty, lines);

		return lines;
	}

	/// <summary>Fails with the two trees side by side when they differ.</summary>
	public static void AssertSame(string expectedRoot, string actualRoot)
	{
		string expected = string.Join('\n', Snapshot(expectedRoot));
		string actual = string.Join('\n', Snapshot(actualRoot));

		Assert.AreEqual(expected, actual);
	}

	/// <summary>
	/// Nesting, an empty folder, an empty file, a hidden file, a name with a space and one with non-ASCII letters, a file bigger than one block and one that is not a multiple
	/// of any block size. Returns the number of bytes in all files.
	/// </summary>
	public static long CreateStandardTree(string root)
	{
		Directory.CreateDirectory(Path.Combine(root, "deep", "er", "est"));
		Directory.CreateDirectory(Path.Combine(root, "empty"));

		long bytes = 0;
		bytes += WriteText(Path.Combine(root, "readme.txt"), "hello");
		bytes += WriteText(Path.Combine(root, ".hidden"), "dot");
		bytes += WriteText(Path.Combine(root, "with space.txt"), "space");
		bytes += WriteText(Path.Combine(root, "ünïcode-日本語.txt"), "unicode");
		File.WriteAllBytes(Path.Combine(root, "zero.bin"), []);

		const long BigLength = (3 * 1024 * 1024) + 5;
		SftpServer.WriteRandomFile(Path.Combine(root, "deep", "big.bin"), BigLength, seed: 5);
		bytes += BigLength;

		const long LeafLength = 100_001;
		SftpServer.WriteRandomFile(Path.Combine(root, "deep", "er", "est", "leaf.bin"), LeafLength, seed: 6);
		bytes += LeafLength;

		return bytes;
	}

	/// <summary>Writes a file of a given size and returns that size.</summary>
	public static long WriteRandom(string path, long length, int seed)
	{
		_ = SftpServer.WriteRandomFile(path, length, seed);

		return length;
	}

	/// <summary>Makes a symbolic link; where the system does not allow it (Windows without the privilege) the test is inconclusive, not failed.</summary>
	public static void CreateLink(string path, string target, bool toFolder = false)
	{
		try
		{
			if (toFolder)
				_ = Directory.CreateSymbolicLink(path, target);
			else
				_ = File.CreateSymbolicLink(path, target);
		}
		catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
		{
			Assert.Inconclusive($"Symbolic links cannot be created here: {ex.Message}");
		}
	}

	public static async Task CreateFifoAsync(string path)
	{
		if (OperatingSystem.IsWindows())
			Assert.Inconclusive("There are no named pipes in a Windows folder.");

		_ = await ManagedProcess.RunAsync("/usr/bin/mkfifo", [path], TimeSpan.FromSeconds(10));
	}

	/// <summary>
	/// Sets the permissions of a path so that the current user is kept out of it (a folder that is not listable or not writable, a file that cannot be read). The test must call
	/// <see cref="Allow"/> in a <c>finally</c> or the folder cannot be cleaned up. Inconclusive where permissions do not stop the user (root) or do not exist (Windows).
	/// </summary>
	public static void Deny(string path, UnixFileMode mode)
	{
		if (OperatingSystem.IsWindows())
			Assert.Inconclusive("Unix permissions are needed.");

		File.SetUnixFileMode(path, mode);

		if (IsKeptOut(path))
			return;

		Allow(path);
		Assert.Inconclusive("The permissions do not keep this user out (running as root?).");
	}

	public static void Allow(string path)
	{
		if (OperatingSystem.IsWindows() || !(Directory.Exists(path) || File.Exists(path)))
			return;

		File.SetUnixFileMode(path, Directory.Exists(path) ? UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute : UnixFileMode.UserRead | UnixFileMode.UserWrite);
	}

	private static bool IsKeptOut(string path)
	{
		try
		{
			if (!Directory.Exists(path))
			{
				File.OpenRead(path).Dispose();

				return false;
			}

			_ = Directory.GetFileSystemEntries(path);

			string probe = Path.Combine(path, ".probe-" + Guid.NewGuid().ToString("N"));
			File.WriteAllBytes(probe, []);
			File.Delete(probe);

			return false;
		}
		catch (UnauthorizedAccessException)
		{
			return true;
		}
	}

	private static long WriteText(string path, string text)
	{
		File.WriteAllText(path, text);

		return new FileInfo(path).Length;
	}

	private static void Walk(string directory, string prefix, List<string> lines)
	{
		foreach (FileSystemInfo info in new DirectoryInfo(directory).EnumerateFileSystemInfos().OrderBy(static i => i.Name, StringComparer.Ordinal))
		{
			string relative = prefix + info.Name;

			if (info.LinkTarget is not null)
			{
				lines.Add(relative + " -> link");
			}
			else if (info is DirectoryInfo)
			{
				lines.Add(relative + "/");
				Walk(info.FullName, relative + "/", lines);
			}
			else
			{
				lines.Add($"{relative} {((FileInfo)info).Length} {Convert.ToHexStringLower(SftpServer.Sha256(info.FullName))}");
			}
		}
	}
}
