// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.RemoteFiles.Tests;

/// <summary>The tree that the folder transfer tests move: a hidden file, a name with a space and one with letters of other scripts, an empty file, a file of several blocks, a deep leaf and an empty folder.</summary>
internal static class FolderTree
{
	public const int FileCount = 7;

	/// <summary>Folders below the root of the tree: <c>deep</c>, <c>deep/er</c>, <c>deep/er/est</c> and <c>empty</c>.</summary>
	public const int FolderCount = 4;

	public const long Bytes = 4 + 120 + 7 + 33 + 0 + 5000 + 11;

	/// <summary>The files as paths relative to the root of the tree (with <c>/</c>) and their sizes.</summary>
	public static IReadOnlyList<(string Path, int Length)> Files { get; } =
	[
		(".hidden", 4),
		("readme.txt", 120),
		("with space.txt", 7),
		("ünïcode-日本語.txt", 33),
		("zero.bin", 0),
		("deep/big.bin", 5000),
		("deep/er/est/leaf.bin", 11),
	];

	public static FakeRemoteSession CreateRemote(string root = "/src")
	{
		FakeRemoteSession remote = new();
		_ = remote.AddDirectory(root);

		foreach ((string path, int length) in Files)
			_ = remote.AddFile(root + "/" + path, length);

		_ = remote.AddDirectory(root + "/empty");

		return remote;
	}

	public static void CreateLocal(string root)
	{
		_ = Directory.CreateDirectory(root);

		foreach ((string path, int length) in Files)
		{
			string full = Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
			_ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
			File.WriteAllBytes(full, FakeRemoteSession.Pattern(path, length));
		}

		_ = Directory.CreateDirectory(Path.Combine(root, "empty"));
	}

	/// <summary>Asserts that <paramref name="root"/> holds the tree as <see cref="CreateRemote"/> made it, down to the bytes.</summary>
	public static void AssertLocalTreeIs(string root, string remoteRoot = "/src")
	{
		foreach ((string path, int length) in Files)
		{
			string full = Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
			Assert.IsTrue(File.Exists(full), $"{path} did not arrive");
			CollectionAssert.AreEqual(FakeRemoteSession.Pattern(remoteRoot + "/" + path, length), File.ReadAllBytes(full), $"{path} arrived changed");
		}

		Assert.IsTrue(Directory.Exists(Path.Combine(root, "empty")), "the empty folder did not arrive");
	}

	/// <summary>Asserts that the remote side holds the tree as <see cref="CreateLocal"/> made it.</summary>
	public static void AssertRemoteTreeIs(FakeRemoteSession remote, string remoteRoot)
	{
		foreach ((string path, int length) in Files)
			CollectionAssert.AreEqual(FakeRemoteSession.Pattern(path, length), remote.ContentOf(remoteRoot + "/" + path), $"{path} did not arrive or arrived changed");

		Assert.IsTrue(remote.IsFolder(remoteRoot + "/empty"), "the empty folder did not arrive");
	}

	/// <summary>Makes a link to a folder; the test is inconclusive where the system does not let the user make one (Windows without the privilege).</summary>
	public static void CreateFolderLink(string link, string target)
	{
		try
		{
			_ = Directory.CreateSymbolicLink(link, target);
		}
		catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
		{
			Assert.Inconclusive($"This system does not let the test make a link to a folder: {ex.Message}");
		}
	}

	public static void CreateFileLink(string link, string target)
	{
		try
		{
			_ = File.CreateSymbolicLink(link, target);
		}
		catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
		{
			Assert.Inconclusive($"This system does not let the test make a link to a file: {ex.Message}");
		}
	}
}

/// <summary>Takes down what a transfer reports, and may cancel at a report. A plain <see cref="IProgress{T}"/> (not <see cref="Progress{T}"/>, which posts to another thread), so that a report is in before the call that made it returns.</summary>
internal sealed class RecordedProgress(Func<RemoteFolderTransferProgress, bool>? cancelWhen = null, CancellationTokenSource? source = null) : IProgress<RemoteFolderTransferProgress>
{
	private readonly Lock _gate = new();
	private readonly List<RemoteFolderTransferProgress> _reports = [];

	public IReadOnlyList<RemoteFolderTransferProgress> Reports
	{
		get
		{
			lock (_gate)
				return [.. _reports];
		}
	}

	public void Report(RemoteFolderTransferProgress value)
	{
		lock (_gate)
			_reports.Add(value);

		if (cancelWhen?.Invoke(value) is true)
			source?.Cancel();
	}
}
