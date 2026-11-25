// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.Profiles.Import;

namespace FilenQ.Profiles.Tests;

/// <summary>Files in memory, for the importers: nothing of the real disk is read.</summary>
internal sealed class FakeImportFileSystem : IImportFileSystem
{
	private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);

	public static string Root { get; } = OperatingSystem.IsWindows() ? @"C:\" : "/";

	public static string Home { get; } = Path.Combine(Root, "home", "tester");

	public static string SshFolder { get; } = Path.Combine(Home, ".ssh");

	public static string ConfigPath { get; } = Path.Combine(SshFolder, "config");

	/// <summary>Reads that were asked for, in order, so that a test can see what an importer opened.</summary>
	public List<string> Reads { get; } = [];

	public FakeImportFileSystem Add(string path, string text)
		=> AddBytes(path, Encoding.UTF8.GetBytes(text));

	public FakeImportFileSystem AddBytes(string path, byte[] bytes)
	{
		_files[path] = bytes;

		return this;
	}

	public byte[]? ReadFile(string path)
	{
		Reads.Add(path);

		return _files.TryGetValue(path, out byte[]? bytes) ? bytes : null;
	}

	public IReadOnlyList<string> ListEntries(string folder)
	{
		string prefix = folder.EndsWith(Path.DirectorySeparatorChar) ? folder : folder + Path.DirectorySeparatorChar;
		HashSet<string> names = new(StringComparer.Ordinal);

		foreach (string path in _files.Keys)
		{
			if (!path.StartsWith(prefix, StringComparison.Ordinal))
				continue;

			string rest = path[prefix.Length..];
			int separator = rest.IndexOf(Path.DirectorySeparatorChar, StringComparison.Ordinal);

			_ = names.Add(separator < 0 ? rest : rest[..separator]);
		}

		return [.. names];
	}

	public bool FileExists(string path)
		=> _files.ContainsKey(path);

	public bool FolderExists(string path)
	{
		string prefix = path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;

		return _files.Keys.Any(file => file.StartsWith(prefix, StringComparison.Ordinal));
	}

	/// <summary>A path under the home folder of the test person.</summary>
	public static string UnderHome(params string[] parts)
		=> Path.Combine([Home, .. parts]);
}
