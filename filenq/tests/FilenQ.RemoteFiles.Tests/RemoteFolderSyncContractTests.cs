// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles.Sync;
using FilenQ.TestSupport;

namespace FilenQ.RemoteFiles.Tests;

/// <summary>
/// The synchronization of folders against a real server of each protocol: a real OpenSSH server and a real FTP server over explicit TLS, as the current user. The decisions of the comparison are tested
/// against a server in memory (<see cref="SyncPlanTests"/>, <see cref="SyncExecuteTests"/>); these tests show that what the sessions of the two protocols report (times, sizes, kinds) and do (replace
/// a file only of the version that was compared, delete, keep a time) is what the synchronization relies on: two folders that were synchronized are found alike by the next comparison.
/// </summary>
[TestClass]
public abstract class RemoteFolderSyncContractTests
{
	private static readonly DateTime Base = new(2022, 1, 2, 3, 4, 5, DateTimeKind.Utc);

	public TestContext TestContext { get; set; } = null!;

	/// <summary>Whether the server tells a link from what it points to in a listing. SFTP does; the machine-readable listing of the FTP server used here follows links.</summary>
	protected abstract bool ListingsShowLinks { get; }

	private CancellationToken Token => TestContext.CancellationToken;

	protected abstract Task<ContractServer> StartServerAsync();

	private static SyncOptions Options(SyncDirection direction = SyncDirection.LocalToRemote, bool deleteOrphans = false, bool overwriteNewer = false)
		=> new() { Direction = direction, DeleteOrphans = deleteOrphans, OverwriteNewer = overwriteNewer, ProgressInterval = TimeSpan.Zero };

	private static void Write(string root, string relative, int length, DateTime? modified = null, string? salt = null)
	{
		string full = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
		_ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
		File.WriteAllBytes(full, FakeRemoteSession.Pattern(salt + relative, length));
		File.SetLastWriteTimeUtc(full, modified ?? Base);
	}

	private static void WriteTree(string root, string? salt = null, DateTime? modified = null)
	{
		_ = Directory.CreateDirectory(root);

		foreach ((string path, int length) in FolderTree.Files)
			Write(root, path, length, modified, salt);

		_ = Directory.CreateDirectory(Path.Combine(root, "empty"));
	}

	private static string Describe(SyncResult result)
		=> string.Join("; ", result.Failures.Select(static failure => failure.Path + ": " + failure.Error.Message));

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_mirror_towards_the_server_and_back_leaves_the_same_tree_and_the_next_comparison_finds_nothing()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory local = new("filenq-sync-contract");
		string source = local.Combine("source");
		WriteTree(source);
		Write(source, "changed.txt", 40, Base.AddHours(2));
		WriteTree(server.Local("mirror"), salt: "stale/", modified: Base.AddHours(-5));
		Write(server.Local("mirror"), "orphan.txt", 9);
		Write(server.Local("mirror"), "old/deep/orphan.bin", 3000);
		Write(server.Local("mirror"), "changed.txt", 30, Base);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		SyncPlan plan = await session.PlanSyncAsync(source, server.Remote("mirror"), Options(deleteOrphans: true), null, Token);

		Assert.AreEqual(0, plan.ProblemsTotal, string.Join("; ", plan.Problems.Select(static problem => $"{problem.Kind} {problem.RelativePath}")));
		Assert.IsGreaterThan(0, plan.UploadCount);
		Assert.AreEqual(2, plan.FilesToDelete, "orphan.txt and old/deep/orphan.bin");

		SyncResult up = await session.ExecuteSyncAsync(plan, null, false, Token);

		Assert.IsTrue(up.Succeeded, Describe(up));
		Assert.AreEqual(SyncTrees.Text(source), SyncTrees.Text(server.Local("mirror")), "the server holds what the folder holds, down to the bytes and the times");
		Assert.IsEmpty(Directory.GetFiles(server.LocalRoot, "*.tmp", SearchOption.AllDirectories), "temporary files were left on the server");

		SyncPlan again = await session.PlanSyncAsync(source, server.Remote("mirror"), Options(deleteOrphans: true), null, Token);

		Assert.IsTrue(again.IsEmpty, string.Join("; ", again.Actions.Select(static action => $"{action.Kind} {action.RelativePath}")));
		Assert.AreEqual(0, again.ProblemsTotal);

		// A change on this side: a file is replaced by a newer one of another size, one is gone, one is new.
		Write(source, "readme.txt", 77, Base.AddDays(1));
		File.Delete(Path.Combine(source, "zero.bin"));
		Write(source, "brand/new.txt", 5, Base.AddDays(1));

		SyncPlan second = await session.PlanSyncAsync(source, server.Remote("mirror"), Options(deleteOrphans: true), null, Token);
		SyncResult secondResult = await session.ExecuteSyncAsync(second, null, false, Token);

		Assert.IsTrue(secondResult.Succeeded, Describe(secondResult));
		Assert.AreEqual(2, secondResult.FilesUploaded);
		Assert.AreEqual(1, secondResult.FilesDeleted);
		Assert.AreEqual(SyncTrees.Text(source), SyncTrees.Text(server.Local("mirror")));

		// And down again, into a folder that holds something else.
		string copy = local.Combine("copy");
		Write(copy, "mine-only.txt", 4);
		Write(copy, "readme.txt", 11, Base.AddDays(3));

		SyncPlan downPlan = await session.PlanSyncAsync(copy, server.Remote("mirror"), Options(SyncDirection.RemoteToLocal, deleteOrphans: true, overwriteNewer: true), null, Token);
		SyncResult down = await session.ExecuteSyncAsync(downPlan, null, false, Token);

		Assert.IsTrue(down.Succeeded, Describe(down));
		Assert.AreEqual(SyncTrees.Text(server.Local("mirror")), SyncTrees.Text(copy));

		SyncPlan downAgain = await session.PlanSyncAsync(copy, server.Remote("mirror"), Options(SyncDirection.RemoteToLocal, deleteOrphans: true), null, Token);

		Assert.IsTrue(downAgain.IsEmpty);
		Assert.AreEqual(0, downAgain.ProblemsTotal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_synchronization_in_both_directions_exchanges_the_newer_files_and_the_next_comparison_finds_nothing()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory local = new("filenq-sync-contract");
		string mine = local.Combine("mine");
		string theirs = server.Local("both");
		Write(mine, "here-newer.txt", 20, Base.AddHours(3));
		Write(theirs, "here-newer.txt", 10, Base);
		Write(mine, "there-newer.txt", 10, Base);
		Write(theirs, "there-newer.txt", 25, Base.AddHours(3));
		Write(mine, "same.txt", 8, Base);
		Write(theirs, "same.txt", 8, Base);
		Write(mine, "only-here/x.bin", 3000);
		Write(theirs, "only-there/y.bin", 4000);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		SyncPlan plan = await session.PlanSyncAsync(mine, server.Remote("both"), Options(SyncDirection.Both), null, Token);

		Assert.AreEqual(0, plan.ProblemsTotal, string.Join("; ", plan.Problems.Select(static problem => $"{problem.Kind} {problem.RelativePath}")));
		Assert.AreEqual(2, plan.UploadCount);
		Assert.AreEqual(2, plan.DownloadCount);

		SyncResult result = await session.ExecuteSyncAsync(plan, null, false, Token);

		Assert.IsTrue(result.Succeeded, Describe(result));
		Assert.AreEqual(SyncTrees.Text(mine), SyncTrees.Text(theirs));
		Assert.AreEqual(20, new FileInfo(Path.Combine(theirs, "here-newer.txt")).Length);
		Assert.AreEqual(25, new FileInfo(Path.Combine(mine, "there-newer.txt")).Length);

		SyncPlan again = await session.PlanSyncAsync(mine, server.Remote("both"), Options(SyncDirection.Both), null, Token);

		Assert.IsTrue(again.IsEmpty);
		Assert.AreEqual(0, again.ProblemsTotal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_was_saved_on_the_server_after_the_comparison_is_not_replaced_and_one_that_is_to_be_deleted_stays()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory local = new("filenq-sync-contract");
		string source = local.Combine("source");
		Write(source, "replace.txt", 20, Base.AddHours(2));
		Write(server.Local("target"), "replace.txt", 10, Base);
		Write(server.Local("target"), "delete.txt", 10, Base);
		Write(source, "fresh.txt", 4, Base);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		SyncPlan plan = await session.PlanSyncAsync(source, server.Remote("target"), Options(deleteOrphans: true), null, Token);

		// Somebody saves both files on the server after the comparison.
		Write(server.Local("target"), "replace.txt", 31, Base.AddHours(4));
		Write(server.Local("target"), "delete.txt", 12, Base.AddHours(4));

		SyncResult result = await session.ExecuteSyncAsync(plan, null, false, Token);

		Assert.AreEqual(2, result.FailuresTotal, Describe(result));
		Assert.IsTrue(result.Failures.All(static failure => failure.Error is RemoteFileException { Reason: RemoteFailureReason.Conflict }), Describe(result));
		Assert.AreEqual(31, new FileInfo(server.Local("target/replace.txt")).Length, "the version that somebody saved is still there");
		Assert.AreEqual(12, new FileInfo(server.Local("target/delete.txt")).Length, "the file that was saved is still there");
		Assert.AreEqual(1, result.FilesUploaded, "the rest of the plan is done");
		Assert.IsTrue(File.Exists(server.Local("target/fresh.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_appeared_on_the_server_after_the_comparison_is_not_overwritten()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory local = new("filenq-sync-contract");
		string source = local.Combine("source");
		Write(source, "new.txt", 20);
		_ = Directory.CreateDirectory(server.Local("target"));
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		SyncPlan plan = await session.PlanSyncAsync(source, server.Remote("target"), Options(), null, Token);
		Write(server.Local("target"), "new.txt", 7, Base.AddDays(1));
		SyncResult result = await session.ExecuteSyncAsync(plan, null, false, Token);

		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual(7, new FileInfo(server.Local("target/new.txt")).Length);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_folder_that_does_not_exist_yet_is_made_with_its_parents()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory local = new("filenq-sync-contract");
		string source = local.Combine("source");
		WriteTree(source);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		SyncPlan plan = await session.PlanSyncAsync(source, server.Remote("not/yet/there"), Options(), null, Token);
		SyncResult result = await session.ExecuteSyncAsync(plan, null, false, Token);

		Assert.IsTrue(result.Succeeded, Describe(result));
		Assert.AreEqual(SyncTrees.Text(source), SyncTrees.Text(server.Local("not/yet/there")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_of_the_server_that_is_not_there_is_not_a_folder_to_pull_from()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory local = new("filenq-sync-contract");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		RemoteFileException error = await Assert.ThrowsAsync<RemoteFileException>(() => session.PlanSyncAsync(local.Combine("target"), server.Remote("nowhere"), Options(SyncDirection.RemoteToLocal), null, Token));

		Assert.AreEqual(RemoteFailureReason.NotFound, error.Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_comparison_is_a_dry_run_on_a_real_server_too()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory local = new("filenq-sync-contract");
		string source = local.Combine("source");
		WriteTree(source);
		Write(source, "new.txt", 5, Base.AddDays(1));
		WriteTree(server.Local("target"), salt: "stale/");
		Write(server.Local("target"), "orphan.txt", 5);
		string before = SyncTrees.Text(server.Local("target"));
		string mine = SyncTrees.Text(source);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		SyncPlan plan = await session.PlanSyncAsync(source, server.Remote("target"), Options(deleteOrphans: true), null, Token);

		Assert.IsFalse(plan.IsEmpty);
		Assert.AreEqual(before, SyncTrees.Text(server.Local("target")));
		Assert.AreEqual(mine, SyncTrees.Text(source));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_link_on_the_server_is_left_alone_where_the_listing_shows_it_and_is_what_it_points_to_where_it_does_not()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory local = new("filenq-sync-contract");
		string source = local.Combine("source");
		Write(source, "keep.txt", 5);
		Write(server.Local("target"), "keep.txt", 5);
		Write(server.Local("outside"), "precious.txt", 50);
		FolderTree.CreateFolderLink(server.Local("target/folder-link"), server.Local("outside"));
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		SyncPlan plan = await session.PlanSyncAsync(source, server.Remote("target"), Options(deleteOrphans: true), null, Token);

		if (ListingsShowLinks)
		{
			Assert.IsTrue(plan.IsEmpty, string.Join("; ", plan.Actions.Select(static action => $"{action.Kind} {action.RelativePath}")));
			Assert.AreEqual(1, plan.LeftOut, "a link is neither copied nor followed nor deleted");

			SyncResult result = await session.ExecuteSyncAsync(plan, null, false, Token);

			Assert.IsTrue(result.Succeeded);
			Assert.IsTrue(File.Exists(server.Local("outside/precious.txt")));
			Assert.IsNotNull(new DirectoryInfo(server.Local("target/folder-link")).LinkTarget);
		}
		else
		{
			// The limit that KNOWN_LIMITATIONS records: a listing that follows links cannot tell the link from a folder, so what is behind it is listed as orphans. The plan shows it, a confirmation that lists the
			// deletions is the protection, and nothing is deleted here because nothing is executed.
			CollectionAssert.Contains(SyncFixture.Lines(plan), "DeleteRemoteFile folder-link/precious.txt");
			Assert.IsTrue(File.Exists(server.Local("outside/precious.txt")));
		}
	}
}

[TestClass]
public sealed class SftpRemoteFolderSyncContractTests : RemoteFolderSyncContractTests
{
	protected override bool ListingsShowLinks => true;

	protected override async Task<ContractServer> StartServerAsync()
		=> await SftpContractServer.StartAsync();
}

[TestClass]
public sealed class FtpRemoteFolderSyncContractTests : RemoteFolderSyncContractTests
{
	protected override bool ListingsShowLinks => false;

	protected override async Task<ContractServer> StartServerAsync()
		=> await FtpContractServer.StartAsync();
}
