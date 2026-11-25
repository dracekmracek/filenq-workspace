// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles.Sync;
using FilenQ.TestSupport;

namespace FilenQ.RemoteFiles.Tests;

/// <summary>A folder of this computer and a server in memory, with helpers that make files of a size and a time on either side, for the tests of the synchronization.</summary>
internal sealed class SyncFixture : IDisposable
{
	public const string RemoteRoot = "/remote";

	private readonly TempDirectory _directory = new("filenq-sync");

	public SyncFixture(CancellationToken token)
	{
		Token = token;
		_ = Directory.CreateDirectory(LocalRoot);
		_ = Remote.AddDirectory(RemoteRoot);
	}

	/// <summary>The time that files get unless a test says otherwise. Whole seconds, as a server gives them.</summary>
	public static DateTimeOffset T0 { get; } = new(2024, 5, 6, 7, 8, 9, TimeSpan.Zero);

	public CancellationToken Token { get; }

	public FakeRemoteSession Remote { get; } = new();

	public string LocalRoot
		=> _directory.Combine("local");

	public string LocalPath(string relative)
		=> Path.Combine(LocalRoot, relative.Replace('/', Path.DirectorySeparatorChar));

	/// <summary>A file as a listing of the synchronized folder on the server gives it; without a time when <paramref name="modified"/> is <see langword="null"/>, as a listing does that has none.</summary>
	public static RemoteEntry Listed(string name, long size, DateTimeOffset? modified)
		=> new() { Name = name, FullPath = RemoteRoot + "/" + name, Kind = RemoteEntryKind.File, Size = size, Modified = modified, IsModifiedExact = modified is not null };

	public static string RemotePath(string relative)
		=> relative.Length is 0 ? RemoteRoot : RemoteRoot + "/" + relative;

	public SyncFixture LocalFile(string relative, int length, DateTimeOffset? modified = null)
		=> LocalFile(relative, FakeRemoteSession.Pattern("local/" + relative, length), modified);

	public SyncFixture LocalFile(string relative, byte[] content, DateTimeOffset? modified = null)
	{
		string path = LocalPath(relative);
		_ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllBytes(path, content);
		File.SetLastWriteTimeUtc(path, (modified ?? T0).UtcDateTime);

		return this;
	}

	/// <summary>A file with the same bytes and the same time on both sides, which is what a synchronized file is.</summary>
	public SyncFixture BothFile(string relative, int length, DateTimeOffset? modified = null)
	{
		byte[] content = FakeRemoteSession.Pattern("both/" + relative, length);

		return LocalFile(relative, content, modified).RemoteFile(relative, content, modified);
	}

	public SyncFixture LocalFolder(string relative)
	{
		_ = Directory.CreateDirectory(LocalPath(relative));

		return this;
	}

	public SyncFixture RemoteFile(string relative, int length, DateTimeOffset? modified = null)
	{
		_ = Remote.AddFile(RemotePath(relative), length, modified ?? T0);

		return this;
	}

	public SyncFixture RemoteFile(string relative, byte[] content, DateTimeOffset? modified = null)
	{
		_ = Remote.AddFile(RemotePath(relative), content, modified ?? T0);

		return this;
	}

	public SyncFixture RemoteFolder(string relative)
	{
		_ = Remote.AddDirectory(RemotePath(relative));

		return this;
	}

	public Task<SyncPlan> PlanAsync(SyncOptions options, IProgress<SyncScanProgress>? progress = null, CancellationToken? token = null)
		=> Remote.PlanSyncAsync(LocalRoot, RemoteRoot, options, progress, token ?? Token);

	public Task<SyncResult> ExecuteAsync(SyncPlan plan, bool stopOnError = false, IProgress<SyncProgress>? progress = null, CancellationToken? token = null)
		=> Remote.ExecuteSyncAsync(plan, progress, stopOnError, token ?? Token);

	/// <summary>Every file and folder below the local root as <c>path/</c> for a folder and <c>path:size:seconds:hash</c> for a file, so that two trees can be compared as text; <see cref="RemoteTree"/> gives the same for the server.</summary>
	public string[] LocalTree()
		=> SyncTrees.Describe(LocalRoot);

	public string[] RemoteTree()
		=> Remote.Tree(RemoteRoot);

	/// <summary>Asserts that the two sides hold the same folders and files: the same bytes and the same times.</summary>
	public void AssertAlike()
	{
		string local = string.Join(Environment.NewLine, LocalTree());
		string remote = string.Join(Environment.NewLine, RemoteTree());

		Assert.AreEqual(local, remote, "The two sides are not alike.");
	}

	public void Dispose()
		=> _directory.Dispose();

	public static SyncOptions Options(
		SyncDirection direction = SyncDirection.LocalToRemote,
		bool deleteOrphans = false,
		bool overwriteNewer = false,
		SyncCompare compare = SyncCompare.Size | SyncCompare.Time,
		IReadOnlyList<string>? exclude = null,
		int maxActions = 200_000,
		int maxFolders = 100_000,
		int maxDepth = 100)
		=> new()
		{
			Direction = direction,
			DeleteOrphans = deleteOrphans,
			OverwriteNewer = overwriteNewer,
			Compare = compare,
			Exclude = exclude ?? [],
			MaxActions = maxActions,
			MaxFolders = maxFolders,
			MaxDepth = maxDepth,
			ProgressInterval = TimeSpan.Zero,
		};

	/// <summary>The actions of a plan as <c>Kind path</c>, in the order of the plan.</summary>
	public static string[] Lines(SyncPlan plan)
		=> [.. plan.Actions.Select(static action => $"{action.Kind} {action.RelativePath}")];

	/// <summary>The problems of a plan as <c>Kind path</c>, sorted.</summary>
	public static string[] Problems(SyncPlan plan)
		=> [.. plan.Problems.Select(static problem => $"{problem.Kind} {problem.RelativePath}").Order(StringComparer.Ordinal)];

	public static string[] Sorted(IEnumerable<string> lines)
		=> [.. lines.Order(StringComparer.Ordinal)];

	/// <summary>Asserts that <paramref name="first"/> comes before <paramref name="second"/> in the plan.</summary>
	public static void AssertBefore(string[] lines, string first, string second)
	{
		int one = Array.IndexOf(lines, first);
		int two = Array.IndexOf(lines, second);

		Assert.IsGreaterThanOrEqualTo(0, one, $"{first} is not in the plan: {string.Join(" | ", lines)}");
		Assert.IsGreaterThanOrEqualTo(0, two, $"{second} is not in the plan: {string.Join(" | ", lines)}");
		Assert.IsLessThan(two, one, $"{first} must come before {second}: {string.Join(" | ", lines)}");
	}
}

/// <summary>The text that two folders of the real file system are compared by in the tests of the synchronization.</summary>
internal static class SyncTrees
{
	/// <summary>Every file and folder below <paramref name="root"/> as <c>path/</c> for a folder and <c>path:size:seconds:hash</c> for a file, sorted.</summary>
	public static string[] Describe(string root)
		=> [.. Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
			.Select(path => (Full: path, Relative: Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/')))
			.Select(entry => File.Exists(entry.Full)
				? $"{entry.Relative}:{new FileInfo(entry.Full).Length}:{new DateTimeOffset(File.GetLastWriteTimeUtc(entry.Full), TimeSpan.Zero).ToUnixTimeSeconds()}:{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(entry.Full)))[..8]}"
				: entry.Relative + "/")
			.Order(StringComparer.Ordinal)];

	public static string Text(string root)
		=> string.Join(Environment.NewLine, Describe(root));
}
