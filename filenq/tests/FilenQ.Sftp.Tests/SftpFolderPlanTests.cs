// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles;
using FilenQ.TestSupport;
using Renci.SshNet.Sftp;

namespace FilenQ.Sftp.Tests;

/// <summary>
/// The plan of a folder transfer: the stream of steps that the sequential transfer follows and that a transfer of several files at once would be built on. What matters is
/// the order (a folder is there before its files are handed out), that it is made while it is read, and that no name leads out of the destination.
/// </summary>
[TestClass]
public sealed class SftpFolderPlanTests
{
	public TestContext TestContext { get; set; } = null!;

	private static async IAsyncEnumerable<ISftpFile> AsAsync(IEnumerable<ISftpFile> files)
	{
		foreach (ISftpFile file in files)
		{
			await Task.Yield();
			yield return file;
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_download_plan_creates_each_folder_before_it_hands_out_files_for_it_and_transfers_nothing()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = server.Path("src");
		Directory.CreateDirectory(source);
		_ = FolderTree.CreateStandardTree(source);
		string destination = local.Combine("dest");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		int folders = 0;
		List<string> files = [];

		await foreach (SftpSession.FolderStep step in session.PlanDownloadAsync(server.Remote("src"), destination, new SftpFolderTransferOptions(), TestContext.CancellationToken))
		{
			switch (step)
			{
				case SftpSession.FolderCreated created:
					Assert.IsTrue(Directory.Exists(created.Path), "a folder that is announced is there");
					folders++;
					break;

				case SftpSession.FileToTransfer file:
					Assert.IsTrue(Directory.Exists(Path.GetDirectoryName(file.Destination)), "the folder is there when its file is handed out");
					Assert.IsFalse(File.Exists(file.Destination), "planning transfers nothing");
					Assert.AreEqual(SftpPath.GetName(file.Source), Path.GetFileName(file.Destination), "these names need no mapping");
					files.Add(Path.GetRelativePath(destination, file.Destination).Replace('\\', '/'));
					break;

				default:
					Assert.Fail($"There is nothing to skip or to fail in this tree, and the plan said {step}.");
					break;
			}
		}

		Assert.AreEqual(FolderTree.StandardFolderCount + 1, folders);
		CollectionAssert.AreEquivalent(
			new[] { ".hidden", "readme.txt", "with space.txt", "ünïcode-日本語.txt", "zero.bin", "deep/big.bin", "deep/er/est/leaf.bin" },
			files);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_download_plan_is_made_as_it_is_read_and_not_ahead_of_the_reader()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = server.Path("src");
		Directory.CreateDirectory(source);
		_ = FolderTree.CreateStandardTree(source);
		string destination = local.Combine("dest");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		SftpSession.FileToTransfer? first = null;

		await foreach (SftpSession.FolderStep step in session.PlanDownloadAsync(server.Remote("src"), destination, new SftpFolderTransferOptions(), TestContext.CancellationToken))
		{
			if (step is SftpSession.FileToTransfer file)
			{
				first = file;
				break;
			}
		}

		// The names of the folder are handled in order, and ".hidden" comes before "deep": its folder was not made yet.
		Assert.IsNotNull(first);
		Assert.AreEqual(Path.Combine(destination, ".hidden"), first.Destination);
		Assert.IsFalse(Directory.Exists(Path.Combine(destination, "deep")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_upload_plan_creates_each_remote_folder_before_it_hands_out_files_for_it_and_transfers_nothing()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = local.Combine("src");
		Directory.CreateDirectory(source);
		_ = FolderTree.CreateStandardTree(source);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		int folders = 0;
		List<string> files = [];

		await foreach (SftpSession.FolderStep step in session.PlanUploadAsync(source, server.Remote("dest"), new SftpFolderTransferOptions(), TestContext.CancellationToken))
		{
			switch (step)
			{
				case SftpSession.FolderCreated created:
					Assert.IsTrue(Directory.Exists(created.Path), "a folder that is announced is there");
					folders++;
					break;

				case SftpSession.FileToTransfer file:
					Assert.IsTrue(Directory.Exists(Path.GetDirectoryName(file.Destination)), "the folder is there when its file is handed out");
					Assert.IsFalse(File.Exists(file.Destination), "planning transfers nothing");
					files.Add(Path.GetRelativePath(source, file.Source).Replace('\\', '/'));
					break;

				default:
					Assert.Fail($"There is nothing to skip or to fail in this tree, and the plan said {step}.");
					break;
			}
		}

		Assert.AreEqual(FolderTree.StandardFolderCount + 1, folders);
		CollectionAssert.AreEquivalent(
			new[] { ".hidden", "readme.txt", "with space.txt", "ünïcode-日本語.txt", "zero.bin", "deep/big.bin", "deep/er/est/leaf.bin" },
			files);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_upload_plan_is_made_as_it_is_read_and_not_ahead_of_the_reader()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = local.Combine("src");
		Directory.CreateDirectory(source);
		_ = FolderTree.CreateStandardTree(source);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		SftpSession.FileToTransfer? first = null;

		await foreach (SftpSession.FolderStep step in session.PlanUploadAsync(source, server.Remote("dest"), new SftpFolderTransferOptions(), TestContext.CancellationToken))
		{
			if (step is SftpSession.FileToTransfer file)
			{
				first = file;
				break;
			}
		}

		Assert.IsNotNull(first);
		Assert.AreEqual(server.Remote("dest/.hidden"), first.Destination);
		Assert.IsFalse(Directory.Exists(server.Path("dest/deep")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Hostile_and_colliding_remote_names_become_distinct_safe_names_directly_inside_the_destination()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		await File.WriteAllTextAsync(server.Path("real.txt"), "x", TestContext.CancellationToken);
		string destination = local.Combine("dest");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		SftpFileAttributes real = session.RawClient.Get(server.Remote("real.txt")).Attributes;

		// The names that no honest server sends (traversal, slash, absolute, empty) never get as far as the plan; the others are odd but legal on the server.
		string[] names = ["Readme.txt", "README.TXT", "a:b", "a_b", "CON", "x\\y", "nul.txt", "trailing.", "bad|name?.txt", "ok.txt", "..", "a/b", "../escape", "", "/etc/passwd"];
		session.ListingSource = (directory, _) => AsAsync(names.Select(n => new FakeSftpFile(n, directory, real, [])));
		List<SftpSession.FileToTransfer> planned = [];

		await foreach (SftpSession.FolderStep step in session.PlanDownloadAsync(server.Remote(""), destination, new SftpFolderTransferOptions(), TestContext.CancellationToken))
		{
			if (step is SftpSession.FileToTransfer file)
				planned.Add(file);
		}

		Assert.HasCount(10, planned);
		bool caseInsensitive = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();
		string inside = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;

		foreach (SftpSession.FileToTransfer file in planned)
		{
			Assert.StartsWith(inside, Path.GetFullPath(file.Destination), StringComparison.Ordinal);
			Assert.AreEqual(destination, Path.GetDirectoryName(file.Destination), "directly inside the destination, never in a folder of its own making");
			Assert.IsTrue(LocalFileName.IsSafe(Path.GetFileName(file.Destination)), file.Destination);
		}

		Dictionary<string, string> localName = planned.ToDictionary(static f => SftpPath.GetName(f.Source), static f => Path.GetFileName(f.Destination), StringComparer.Ordinal);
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
		Assert.AreEqual(expected, SftpSession.IsBelow(folder, path, comparison));
	}

	[TestMethod]
	public void The_defaults_of_the_options_are_the_careful_ones()
	{
		SftpFolderTransferOptions options = new();

		Assert.AreEqual(SftpExistingFilePolicy.Fail, options.ExistingFiles, "nothing is replaced unless asked");
		Assert.IsFalse(options.StopOnError);
		Assert.AreEqual(100, options.MaxDepth);
		Assert.IsTrue(options.PreserveModifiedTime);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_that_vanishes_between_the_listing_of_its_parent_and_its_own_is_one_failed_entry_and_the_rest_goes_on()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		await File.WriteAllTextAsync(server.Path("real.txt"), "x", TestContext.CancellationToken);
		string root = server.Remote("");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		SftpFileAttributes real = session.RawClient.Get(server.Remote("real.txt")).Attributes;
		session.ListingSource = (directory, _) => directory == root
			? AsAsync([new FakeSftpFile("gone", directory, real, [], isDirectory: true), new FakeSftpFile("ok.txt", directory, real, [])])
			: throw new SftpOperationException(SftpFailureReason.NotFound, "The folder is gone.", directory);
		List<SftpSession.FolderStep> steps = [];

		await foreach (SftpSession.FolderStep step in session.PlanDownloadAsync(root, local.Combine("dest"), new SftpFolderTransferOptions(), TestContext.CancellationToken))
			steps.Add(step);

		SftpSession.EntryFailed failed = Assert.ContainsSingle(steps.OfType<SftpSession.EntryFailed>());
		Assert.AreEqual(root + "/gone", failed.Path);
		Assert.IsTrue(failed.Error is SftpOperationException { Reason: SftpFailureReason.NotFound });
		Assert.IsTrue(steps.OfType<SftpSession.FileToTransfer>().Any(static f => SftpPath.GetName(f.Source) == "ok.txt"), "the file next to the folder that vanished is still planned");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_plan_that_is_cancelled_stops_with_an_exception()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = server.Path("src");
		Directory.CreateDirectory(source);
		_ = FolderTree.CreateStandardTree(source);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		int steps = 0;

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () =>
		{
			await foreach (SftpSession.FolderStep step in session.PlanDownloadAsync(server.Remote("src"), local.Combine("dest"), new SftpFolderTransferOptions(), stop.Token))
			{
				steps++;
				stop.Cancel();
			}
		});

		Assert.IsLessThan(FolderTree.StandardFileCount + FolderTree.StandardFolderCount, steps, "the plan did not run to its end");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_upload_plan_of_an_empty_folder_notices_that_it_was_cancelled_after_the_remote_folder_was_made()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = local.Combine("src");
		Directory.CreateDirectory(source);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);

		// The remote folder is made before the walk begins and nothing in an empty folder asks for the token again: only a look at the start of the walk can notice.
		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () =>
		{
			await foreach (SftpSession.FolderStep step in session.PlanUploadAsync(source, server.Remote("dest"), new SftpFolderTransferOptions(), stop.Token))
			{
				Assert.IsInstanceOfType<SftpSession.FolderCreated>(step);
				await stop.CancelAsync();
			}
		});
	}
}
