// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.TestSupport;

namespace FilenQ.RemoteFiles.Tests;

/// <summary>
/// The plan of a folder transfer: the stream of steps that the sequential transfer follows and that a transfer of several files at once would be built on. What the order is (a folder is there before
/// its files are handed out), that it is made while it is read, and that no name leads out of the destination.
/// </summary>
[TestClass]
public sealed class RemoteFolderPlanTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	private static RemoteEntry Listed(string folder, string name, RemoteEntryKind kind = RemoteEntryKind.File)
		=> new() { Name = name, FullPath = folder.TrimEnd('/') + "/" + name, Kind = kind, Size = 1, Modified = FakeRemoteSession.Epoch, IsModifiedExact = true };

	[TestMethod]
	public async Task A_download_plan_creates_each_folder_before_it_hands_out_files_for_it_and_transfers_nothing()
	{
		FakeRemoteSession remote = FolderTree.CreateRemote();
		using TempDirectory local = new("filenq-plan");
		string destination = local.Combine("dest");
		int folders = 0;
		List<string> files = [];

		await foreach (FolderStep step in RemoteFolderPlanner.PlanDownloadAsync(remote, "/src", destination, new RemoteFolderTransferOptions(), Token))
		{
			switch (step)
			{
				case FolderCreated created:
					Assert.IsTrue(Directory.Exists(created.Path), "a folder that is announced is there");
					folders++;
					break;

				case FileToTransfer file:
					Assert.IsTrue(Directory.Exists(Path.GetDirectoryName(file.Destination)), "the folder is there when its file is handed out");
					Assert.IsFalse(File.Exists(file.Destination), "planning transfers nothing");
					Assert.AreEqual(file.Source[(file.Source.LastIndexOf('/') + 1)..], Path.GetFileName(file.Destination), "these names need no mapping");
					Assert.IsNotNull(file.Size, "the size that the listing gave is passed on");
					files.Add(Path.GetRelativePath(destination, file.Destination).Replace('\\', '/'));
					break;

				default:
					Assert.Fail($"There is nothing to skip or to fail in this tree, and the plan said {step}.");
					break;
			}
		}

		Assert.AreEqual(FolderTree.FolderCount + 1, folders);
		CollectionAssert.AreEquivalent(FolderTree.Files.Select(static f => f.Path).ToArray(), files);
	}

	[TestMethod]
	public async Task A_download_plan_is_made_as_it_is_read_and_not_ahead_of_the_reader()
	{
		FakeRemoteSession remote = FolderTree.CreateRemote();
		using TempDirectory local = new("filenq-plan");
		string destination = local.Combine("dest");
		FileToTransfer? first = null;

		await foreach (FolderStep step in RemoteFolderPlanner.PlanDownloadAsync(remote, "/src", destination, new RemoteFolderTransferOptions(), Token))
		{
			if (step is FileToTransfer file)
			{
				first = file;
				break;
			}
		}

		// The names of the folder are handled in order, and ".hidden" comes before "deep": its folder was not made yet, and not even listed.
		Assert.IsNotNull(first);
		Assert.AreEqual(Path.Combine(destination, ".hidden"), first.Destination);
		Assert.IsFalse(Directory.Exists(Path.Combine(destination, "deep")));
		Assert.DoesNotContain("list /src/deep", remote.Calls);
	}

	[TestMethod]
	public async Task An_upload_plan_creates_each_remote_folder_before_it_hands_out_files_for_it_and_transfers_nothing()
	{
		FakeRemoteSession remote = new();
		using TempDirectory local = new("filenq-plan");
		FolderTree.CreateLocal(local.Combine("src"));
		int folders = 0;
		List<string> files = [];

		await foreach (FolderStep step in RemoteFolderPlanner.PlanUploadAsync(remote, local.Combine("src"), "/dest", new RemoteFolderTransferOptions(), Token))
		{
			switch (step)
			{
				case FolderCreated created:
					Assert.IsTrue(remote.IsFolder(created.Path), "a folder that is announced is there");
					folders++;
					break;

				case FileToTransfer file:
					Assert.IsTrue(remote.IsFolder(file.Destination[..file.Destination.LastIndexOf('/')]), "the folder is there when its file is handed out");
					Assert.IsFalse(remote.Exists(file.Destination), "planning transfers nothing");
					files.Add(file.Destination["/dest/".Length..]);
					break;

				default:
					Assert.Fail($"There is nothing to skip or to fail in this tree, and the plan said {step}.");
					break;
			}
		}

		Assert.AreEqual(FolderTree.FolderCount + 1, folders);
		CollectionAssert.AreEquivalent(FolderTree.Files.Select(static f => f.Path).ToArray(), files);
	}

	[TestMethod]
	public async Task An_upload_plan_is_made_as_it_is_read_and_not_ahead_of_the_reader()
	{
		FakeRemoteSession remote = new();
		using TempDirectory local = new("filenq-plan");
		FolderTree.CreateLocal(local.Combine("src"));
		FileToTransfer? first = null;

		await foreach (FolderStep step in RemoteFolderPlanner.PlanUploadAsync(remote, local.Combine("src"), "/dest", new RemoteFolderTransferOptions(), Token))
		{
			if (step is FileToTransfer file)
			{
				first = file;
				break;
			}
		}

		Assert.IsNotNull(first);
		Assert.AreEqual("/dest/.hidden", first.Destination);
		Assert.IsFalse(remote.Exists("/dest/deep"));
		Assert.AreEqual(4L, first.Size, "the size of the local file is passed on");
	}

	[TestMethod]
	public async Task Hostile_and_colliding_remote_names_become_distinct_safe_names_directly_inside_the_destination()
	{
		// Odd but legal on a server: the listing of this folder has them all.
		string[] names = ["Readme.txt", "README.TXT", "a:b", "a_b", "CON", "x\\y", "nul.txt", "trailing.", "bad|name?.txt", "ok.txt"];
		FakeRemoteSession remote = new();

		foreach (string name in names)
			_ = remote.AddFile("/src/" + name, 1);

		using TempDirectory local = new("filenq-plan");
		string destination = local.Combine("dest");
		List<FileToTransfer> planned = [];

		await foreach (FolderStep step in RemoteFolderPlanner.PlanDownloadAsync(remote, "/src", destination, new RemoteFolderTransferOptions(), Token))
		{
			if (step is FileToTransfer file)
				planned.Add(file);
		}

		Assert.HasCount(10, planned);
		bool caseInsensitive = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();
		string inside = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;

		foreach (FileToTransfer file in planned)
		{
			Assert.StartsWith(inside, Path.GetFullPath(file.Destination), StringComparison.Ordinal);
			Assert.AreEqual(destination, Path.GetDirectoryName(file.Destination), "directly inside the destination, never in a folder of its own making");
			Assert.IsTrue(LocalFileName.IsSafe(Path.GetFileName(file.Destination)), file.Destination);
		}

		Dictionary<string, string> localName = planned.ToDictionary(static f => f.Source[(f.Source.LastIndexOf('/') + 1)..], static f => Path.GetFileName(f.Destination), StringComparer.Ordinal);
		Assert.AreEqual(planned.Count, localName.Values.Distinct(caseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).Count(), "no two entries share a local name");

		// Sorted by name, "a:b" comes before "a_b"; both come out as "a_b" and the later one is numbered.
		Assert.AreEqual("a_b", localName["a:b"]);
		Assert.AreEqual("a_b (2)", localName["a_b"]);
		Assert.AreEqual(LocalFileName.Map("CON").Name, localName["CON"]);
		Assert.AreEqual(LocalFileName.Map("trailing.").Name, localName["trailing."]);
		Assert.AreEqual("ok.txt", localName["ok.txt"]);

		// Names that differ only in case are one name on Windows and macOS.
		Assert.AreEqual("README.TXT", localName["README.TXT"]);
		Assert.AreEqual(caseInsensitive ? "Readme (2).txt" : "Readme.txt", localName["Readme.txt"]);
	}

	[TestMethod]
	public async Task A_name_that_a_session_lists_although_it_is_no_name_fails_its_entry_and_never_becomes_a_path()
	{
		string[] garbage = ["..", ".", "a/b", "../escape", string.Empty, "/etc/passwd", "nul\0byte", new string('x', 300)];
		FakeRemoteSession remote = new FakeRemoteSession().AddDirectory("/src");
		remote.ListingOverride = path => path is "/src" ? [.. garbage.Select(static n => Listed("/src", n)), Listed("/src", "ok.txt")] : null;
		using TempDirectory local = new("filenq-plan");
		string destination = local.Combine("dest");
		List<FolderStep> steps = [];

		await foreach (FolderStep step in RemoteFolderPlanner.PlanDownloadAsync(remote, "/src", destination, new RemoteFolderTransferOptions(), Token))
			steps.Add(step);

		Assert.HasCount(garbage.Length, steps.OfType<EntryFailed>());
		FileToTransfer only = Assert.ContainsSingle(steps.OfType<FileToTransfer>());
		Assert.AreEqual(Path.Combine(destination, "ok.txt"), only.Destination);
		Assert.IsEmpty(Directory.GetFileSystemEntries(Path.GetDirectoryName(destination)!).Where(static p => !p.EndsWith("dest", StringComparison.Ordinal)), "nothing was made next to the destination");
	}

	[TestMethod]
	[DataRow("/a/b", "/a/b/c", StringComparison.Ordinal, true)]
	[DataRow("/a/b", "/a/b/c/d", StringComparison.Ordinal, true)]
	[DataRow("/a/b/", "/a/b/c", StringComparison.Ordinal, true)]
	[DataRow("/a/b", "/a/b", StringComparison.Ordinal, false)]
	[DataRow("/a/b", "/a/b/", StringComparison.Ordinal, false)]
	[DataRow("/a/b", "/a/bc/d", StringComparison.Ordinal, false)]
	[DataRow("/a/b", "/a/b/../x", StringComparison.Ordinal, false)]
	[DataRow("/a/b", "/a/b/c/../../x", StringComparison.Ordinal, false)]
	[DataRow("/a/b", "/a/b/c/../d", StringComparison.Ordinal, true)]
	[DataRow("/a/b", "/x/b/c", StringComparison.Ordinal, false)]
	[DataRow("/a/B", "/a/b/c", StringComparison.Ordinal, false)]
	[DataRow("/a/B", "/a/b/c", StringComparison.OrdinalIgnoreCase, true)]
	[DataRow("/a/x/../b", "/a/b/c", StringComparison.Ordinal, true)]
	[DataRow("/a/x/../b", "/a/x/c", StringComparison.Ordinal, false)]
	[DataRow("/a/./b", "/a/b/c", StringComparison.Ordinal, true)]
	public void A_path_is_below_a_folder_only_when_it_is_inside_it(string folder, string path, StringComparison comparison, bool expected)
	{
		// On Windows both sides get the same drive, so that the answer does not depend on it.
		Assert.AreEqual(expected, RemoteFolderPlanner.IsBelow(folder, path, comparison));
	}

	[TestMethod]
	public void The_defaults_of_the_options_are_the_careful_ones()
	{
		RemoteFolderTransferOptions options = new();

		Assert.AreEqual(RemoteExistingFilePolicy.Fail, options.ExistingFiles, "nothing is replaced unless asked");
		Assert.IsFalse(options.StopOnError);
		Assert.AreEqual(100, options.MaxDepth);
		Assert.AreEqual(100_000, options.MaxFolders);
		Assert.IsTrue(options.PreserveModifiedTime);
		Assert.AreEqual(TimeSpan.FromMilliseconds(100), options.ProgressInterval);
	}

	[TestMethod]
	public async Task A_plan_that_is_cancelled_stops_with_an_exception()
	{
		FakeRemoteSession remote = FolderTree.CreateRemote();
		using TempDirectory local = new("filenq-plan");
		using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
		int steps = 0;

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () =>
		{
			await foreach (FolderStep step in RemoteFolderPlanner.PlanDownloadAsync(remote, "/src", local.Combine("dest"), new RemoteFolderTransferOptions(), stop.Token))
			{
				steps++;
				await stop.CancelAsync();
			}
		});

		Assert.IsLessThan(FolderTree.FileCount + FolderTree.FolderCount, steps, "the plan did not run to its end");
	}

	[TestMethod]
	public async Task An_upload_plan_of_an_empty_folder_notices_that_it_was_cancelled_after_the_remote_folder_was_made()
	{
		FakeRemoteSession remote = new();
		using TempDirectory local = new("filenq-plan");
		string source = local.Combine("src");
		_ = Directory.CreateDirectory(source);
		using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(Token);

		// The remote folder is made before the walk begins and nothing in an empty folder asks for the token again: only a look at the start of the walk can notice.
		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () =>
		{
			await foreach (FolderStep step in RemoteFolderPlanner.PlanUploadAsync(remote, source, "/dest", new RemoteFolderTransferOptions(), stop.Token))
			{
				Assert.IsInstanceOfType<FolderCreated>(step);
				await stop.CancelAsync();
			}
		});
	}
}
