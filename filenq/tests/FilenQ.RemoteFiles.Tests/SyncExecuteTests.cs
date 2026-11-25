// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles.Sync;

namespace FilenQ.RemoteFiles.Tests;

/// <summary>
/// What a plan does when it is executed against a server in memory and the real local file system: that the two sides end up alike, and, as important, what is not done when the world is not the
/// one that was compared (a file that was saved after the comparison is neither replaced nor deleted).
/// </summary>
[TestClass]
public sealed class SyncExecuteTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	private static readonly DateTimeOffset Later = SyncFixture.T0.AddHours(1);

	// ---- The two sides end up alike ----

	[TestMethod]
	public async Task A_mirror_towards_the_server_makes_it_alike_and_a_second_comparison_finds_nothing()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 10).LocalFile("d/e/f.bin", 5000).LocalFile("changed.txt", 30, Later).LocalFolder("empty");
		_ = fx.RemoteFile("changed.txt", 20).RemoteFile("orphan.txt", 7).RemoteFile("old/x.txt", 3).RemoteFile("old/deep/y.txt", 3);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true));
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.IsTrue(result.Succeeded, string.Join(" | ", result.Failures.Select(static failure => failure.Path + ": " + failure.Error.Message)));
		Assert.AreEqual(3, result.FilesUploaded);
		Assert.AreEqual(0, result.FilesDownloaded);
		Assert.AreEqual(3, result.FoldersCreated, "d, d/e and empty");
		Assert.AreEqual(3, result.FilesDeleted);
		Assert.AreEqual(2, result.FoldersDeleted, "old/deep and old");
		Assert.AreEqual(10 + 5000 + 30, result.BytesTransferred);
		fx.AssertAlike();

		SyncPlan again = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true));

		Assert.IsTrue(again.IsEmpty);
		Assert.AreEqual(0, again.ProblemsTotal, "the times were kept: a file that was sent is not newer on the server");
	}

	[TestMethod]
	public async Task A_mirror_towards_this_computer_makes_it_alike_and_a_second_comparison_finds_nothing()
	{
		using SyncFixture fx = new(Token);
		_ = fx.RemoteFile("a.txt", 10).RemoteFile("d/e/f.bin", 5000).RemoteFile("changed.txt", 30, Later).RemoteFolder("empty");
		_ = fx.LocalFile("changed.txt", 20).LocalFile("orphan.txt", 7).LocalFile("old/x.txt", 3).LocalFile("old/deep/y.txt", 3);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(SyncDirection.RemoteToLocal, deleteOrphans: true));
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.IsTrue(result.Succeeded, string.Join(" | ", result.Failures.Select(static failure => failure.Path + ": " + failure.Error.Message)));
		Assert.AreEqual(0, result.FilesUploaded);
		Assert.AreEqual(3, result.FilesDownloaded);
		Assert.AreEqual(3, result.FoldersCreated);
		Assert.AreEqual(3, result.FilesDeleted);
		Assert.AreEqual(2, result.FoldersDeleted);
		Assert.AreEqual(10 + 5000 + 30, result.BytesTransferred);
		fx.AssertAlike();

		SyncPlan again = await fx.PlanAsync(SyncFixture.Options(SyncDirection.RemoteToLocal, deleteOrphans: true));

		Assert.IsTrue(again.IsEmpty);
		Assert.AreEqual(0, again.ProblemsTotal);
	}

	[TestMethod]
	public async Task A_synchronization_in_both_directions_leaves_both_sides_with_everything_and_the_newer_version()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("here.txt", 5, Later).RemoteFile("here.txt", 6);
		_ = fx.LocalFile("there.txt", 5).RemoteFile("there.txt", 6, Later);
		_ = fx.LocalFile("only-here/x.txt", 3).RemoteFile("only-there/y.txt", 4);
		_ = fx.BothFile("same.txt", 2);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(SyncDirection.Both));
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.IsTrue(result.Succeeded);
		Assert.AreEqual(2, result.FilesUploaded, "here.txt and only-here/x.txt");
		Assert.AreEqual(2, result.FilesDownloaded, "there.txt and only-there/y.txt");
		Assert.AreEqual(2, result.FoldersCreated);
		fx.AssertAlike();
		Assert.AreEqual(5, fx.Remote.ContentOf("/remote/here.txt")!.Length, "the newer version of here.txt is the one of this computer");
		Assert.AreEqual(6, new FileInfo(fx.LocalPath("there.txt")).Length, "the newer version of there.txt is the one of the server");

		SyncPlan again = await fx.PlanAsync(SyncFixture.Options(SyncDirection.Both));

		Assert.IsTrue(again.IsEmpty);
		Assert.AreEqual(0, again.ProblemsTotal);
	}

	[TestMethod]
	public async Task A_server_folder_that_did_not_exist_is_made_with_its_parents_and_filled()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 4).LocalFile("d/b.txt", 5);

		SyncPlan plan = await fx.Remote.PlanSyncAsync(fx.LocalRoot, "/not/yet/there", SyncFixture.Options(), null, Token);
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.IsTrue(result.Succeeded);
		CollectionAssert.AreEqual(fx.LocalTree(), fx.Remote.Tree("/not/yet/there"));
	}

	[TestMethod]
	public async Task A_local_folder_that_did_not_exist_is_made_and_filled()
	{
		using SyncFixture fx = new(Token);
		_ = fx.RemoteFile("a.txt", 4).RemoteFile("d/b.txt", 5);
		string target = fx.LocalPath("not/yet/there");

		SyncPlan plan = await fx.Remote.PlanSyncAsync(target, SyncFixture.RemoteRoot, SyncFixture.Options(SyncDirection.RemoteToLocal), null, Token);
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.IsTrue(result.Succeeded);
		Assert.IsTrue(File.Exists(Path.Combine(target, "d", "b.txt")));
	}

	[TestMethod]
	public async Task An_empty_plan_does_nothing_and_succeeds()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 4).RemoteFile("a.txt", 4);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());
		int callsBefore = fx.Remote.Calls.Count;
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.IsTrue(result.Succeeded);
		Assert.AreEqual(0, result.FilesUploaded + result.FilesDownloaded + result.FoldersCreated + result.FilesDeleted + result.FoldersDeleted);
		Assert.AreEqual(0, result.BytesTransferred);
		Assert.AreEqual(callsBefore, fx.Remote.Calls.Count, "not one call is made for nothing to do");
	}

	[TestMethod]
	public async Task A_problem_of_the_plan_is_not_done_and_not_a_failure_of_the_run()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 10).RemoteFile("a.txt", 11, Later).LocalFile("b.txt", 3);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.IsTrue(result.Succeeded);
		Assert.AreEqual(1, result.FilesUploaded);
		Assert.AreEqual(11, fx.Remote.ContentOf("/remote/a.txt")!.Length, "the newer file of the server stays as it is");
	}

	// ---- The world is not the one that was compared ----

	[TestMethod]
	public async Task A_file_that_was_saved_on_the_server_after_the_comparison_is_not_replaced()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 10, Later).RemoteFile("a.txt", 10).LocalFile("b.txt", 1);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());
		_ = fx.RemoteFile("a.txt", 12, Later.AddMinutes(5));
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual("a.txt", result.Failures[0].Path);
		Assert.AreEqual(RemoteFailureReason.Conflict, ((RemoteFileException)result.Failures[0].Error).Reason);
		Assert.AreEqual(12, fx.Remote.ContentOf("/remote/a.txt")!.Length, "the version that somebody saved is still there");
		Assert.AreEqual(1, result.FilesUploaded, "the rest of the plan is done");
	}

	[TestMethod]
	public async Task A_file_that_appeared_on_the_server_after_the_comparison_is_not_overwritten()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 10);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());
		_ = fx.RemoteFile("a.txt", 3);
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual(RemoteFailureReason.AlreadyExists, ((RemoteFileException)result.Failures[0].Error).Reason);
		Assert.AreEqual(3, fx.Remote.ContentOf("/remote/a.txt")!.Length);
	}

	[TestMethod]
	public async Task A_file_that_was_deleted_on_the_server_after_the_comparison_is_not_made_again_by_a_replacement()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 10, Later).RemoteFile("a.txt", 10);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());
		await fx.Remote.DeleteAsync("/remote/a.txt", cancellationToken: Token);
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual(RemoteFailureReason.Conflict, ((RemoteFileException)result.Failures[0].Error).Reason);
		Assert.IsFalse(fx.Remote.Exists("/remote/a.txt"));
	}

	[TestMethod]
	public async Task A_file_that_was_saved_here_after_the_comparison_is_not_replaced_by_a_download()
	{
		using SyncFixture fx = new(Token);
		_ = fx.RemoteFile("a.txt", 10, Later).LocalFile("a.txt", 5).RemoteFile("b.txt", 2);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(SyncDirection.RemoteToLocal));
		_ = fx.LocalFile("a.txt", 6);
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.AreEqual(1, result.FailuresTotal);
		Assert.IsInstanceOfType<IOException>(result.Failures[0].Error);
		Assert.AreEqual(6, new FileInfo(fx.LocalPath("a.txt")).Length, "the version that was saved is still there");
		Assert.AreEqual(1, result.FilesDownloaded);
	}

	[TestMethod]
	public async Task A_file_that_appeared_here_after_the_comparison_is_not_overwritten_by_a_download()
	{
		using SyncFixture fx = new(Token);
		_ = fx.RemoteFile("a.txt", 10);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(SyncDirection.RemoteToLocal));
		_ = fx.LocalFile("a.txt", 3);
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual(3, new FileInfo(fx.LocalPath("a.txt")).Length, "what somebody saved here is still there");
	}

	[TestMethod]
	public async Task A_file_that_was_deleted_here_after_the_comparison_is_not_made_again_by_a_download_and_the_failure_says_what_happened()
	{
		using SyncFixture fx = new(Token);
		_ = fx.RemoteFile("a.txt", 10, Later).LocalFile("a.txt", 5);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(SyncDirection.RemoteToLocal));
		File.Delete(fx.LocalPath("a.txt"));
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.AreEqual(1, result.FailuresTotal);
		Assert.Contains("changed after the comparison", result.Failures[0].Error.Message, "the person reads that the file changed, and not that a file was not found");
		Assert.IsFalse(File.Exists(fx.LocalPath("a.txt")));
	}

	[TestMethod]
	public async Task A_file_that_became_a_link_here_is_not_replaced_by_a_download()
	{
		using SyncFixture fx = new(Token);
		_ = fx.RemoteFile("a.txt", 5, Later).LocalFile("a.txt", 5).LocalFile("target.txt", 5);
		byte[] target = File.ReadAllBytes(fx.LocalPath("target.txt"));

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(SyncDirection.RemoteToLocal));
		File.Delete(fx.LocalPath("a.txt"));
		FolderTree.CreateFileLink(fx.LocalPath("a.txt"), fx.LocalPath("target.txt"));
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.AreEqual(1, result.FailuresTotal);
		Assert.IsNotNull(new FileInfo(fx.LocalPath("a.txt")).LinkTarget, "the link is still a link");
		CollectionAssert.AreEqual(target, File.ReadAllBytes(fx.LocalPath("target.txt")), "what the link points to was never in danger");
	}

	[TestMethod]
	public async Task A_file_whose_listing_gave_no_version_is_replaced_all_the_same_when_the_plan_says_to_replace_it()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 5).RemoteFile("a.txt", 6);
		fx.Remote.ListingOverride = path => path is SyncFixture.RemoteRoot ? [SyncFixture.Listed("a.txt", 6, null)] : null;

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());
		fx.Remote.ListingOverride = null;
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.IsNull(plan.Actions.Single().RemoteVersion, "the listing gave no time, so there is no version to hold the replacement to");
		Assert.AreEqual(SyncReason.SizeDiffers, plan.Actions.Single().Reason);
		Assert.IsTrue(result.Succeeded);
		Assert.AreEqual(5, fx.Remote.ContentOf("/remote/a.txt")!.Length);
	}

	[TestMethod]
	public async Task A_file_that_became_a_link_on_the_server_is_not_deleted()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("keep.txt", 1).RemoteFile("keep.txt", 1).RemoteFile("orphan.txt", 5);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true));
		await fx.Remote.DeleteAsync("/remote/orphan.txt", cancellationToken: Token);
		_ = fx.Remote.AddLink("/remote/orphan.txt", "/remote/keep.txt");
		fx.Remote.StatReportsLinks = true;
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual(RemoteFailureReason.Conflict, ((RemoteFileException)result.Failures[0].Error).Reason);
		Assert.IsTrue(fx.Remote.Exists("/remote/orphan.txt"));
		Assert.IsTrue(fx.Remote.Exists("/remote/keep.txt"), "what the link points to was never in danger");
	}

	[TestMethod]
	public async Task A_file_that_cannot_even_be_looked_at_is_a_failure_and_not_a_file_that_is_gone()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("keep.txt", 1).RemoteFile("keep.txt", 1).RemoteFile("orphan.txt", 5);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true));
		fx.Remote.Script = (operation, path) =>
		{
			if (operation is "stat" && path is "/remote/orphan.txt")
				throw new RemoteFileException(RemoteFailureReason.PermissionDenied, "Denied.", path);
		};
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual(RemoteFailureReason.PermissionDenied, ((RemoteFileException)result.Failures[0].Error).Reason);
		Assert.IsTrue(fx.Remote.Exists("/remote/orphan.txt"));
	}

	[TestMethod]
	public async Task A_folder_that_the_server_refuses_to_make_is_a_failure_with_the_reason_of_the_server()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("new/x.txt", 3);
		fx.Remote.Script = (operation, path) =>
		{
			if (operation is "mkdir" && path is "/remote/new")
				throw new RemoteFileException(RemoteFailureReason.PermissionDenied, "Denied.", path);
		};

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.AreEqual(2, result.FailuresTotal, "the folder, and the file that was to go in it");
		Assert.AreEqual("new", result.Failures[0].Path);
		Assert.AreEqual(RemoteFailureReason.PermissionDenied, ((RemoteFileException)result.Failures[0].Error).Reason);
		Assert.AreEqual(0, result.FoldersCreated);
	}

	[TestMethod]
	public async Task A_file_that_changed_only_in_its_time_here_is_not_replaced_either()
	{
		using SyncFixture fx = new(Token);
		_ = fx.RemoteFile("a.txt", 10, Later).LocalFile("a.txt", 10);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(SyncDirection.RemoteToLocal));
		File.SetLastWriteTimeUtc(fx.LocalPath("a.txt"), SyncFixture.T0.AddSeconds(30).UtcDateTime);
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual(SyncFixture.T0.AddSeconds(30), new DateTimeOffset(File.GetLastWriteTimeUtc(fx.LocalPath("a.txt")), TimeSpan.Zero));
	}

	[TestMethod]
	public async Task A_file_to_delete_that_was_saved_on_the_server_after_the_comparison_stays()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("keep.txt", 1).RemoteFile("keep.txt", 1).RemoteFile("orphan.txt", 5);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true));
		_ = fx.RemoteFile("orphan.txt", 8, Later);
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual(RemoteFailureReason.Conflict, ((RemoteFileException)result.Failures[0].Error).Reason);
		Assert.AreEqual(8, fx.Remote.ContentOf("/remote/orphan.txt")!.Length);
		Assert.AreEqual(0, result.FilesDeleted);
	}

	[TestMethod]
	public async Task A_file_to_delete_that_was_saved_here_after_the_comparison_stays()
	{
		using SyncFixture fx = new(Token);
		_ = fx.RemoteFile("keep.txt", 1).LocalFile("keep.txt", 1).LocalFile("orphan.txt", 5);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(SyncDirection.RemoteToLocal, deleteOrphans: true));
		_ = fx.LocalFile("orphan.txt", 8);
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.AreEqual(1, result.FailuresTotal);
		Assert.IsInstanceOfType<IOException>(result.Failures[0].Error);
		Assert.AreEqual(8, new FileInfo(fx.LocalPath("orphan.txt")).Length);
	}

	[TestMethod]
	public async Task A_file_that_is_gone_already_counts_as_done_and_not_as_deleted()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("keep.txt", 1).RemoteFile("keep.txt", 1).RemoteFile("gone.txt", 5).RemoteFile("also/gone.txt", 5);
		List<SyncProgress> reports = [];

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true));
		await fx.Remote.DeleteAsync("/remote/also", recursive: true, Token);
		await fx.Remote.DeleteAsync("/remote/gone.txt", cancellationToken: Token);
		SyncResult result = await fx.ExecuteAsync(plan, progress: new SyncRecordedProgress<SyncProgress>(reports.Add));

		Assert.IsTrue(result.Succeeded);
		Assert.AreEqual(0, result.FilesDeleted + result.FoldersDeleted);
		Assert.AreEqual(3, plan.Actions.Count);
		Assert.AreEqual(3, reports[^1].ActionsDone, "an action whose goal was reached is done");
	}

	[TestMethod]
	public async Task A_local_file_and_folder_that_are_gone_already_count_as_done_and_not_as_deleted()
	{
		using SyncFixture fx = new(Token);
		_ = fx.RemoteFile("keep.txt", 1).LocalFile("keep.txt", 1).LocalFile("gone.txt", 5).LocalFile("also/gone.txt", 5);
		List<SyncProgress> reports = [];

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(SyncDirection.RemoteToLocal, deleteOrphans: true));
		Directory.Delete(fx.LocalPath("also"), recursive: true);
		File.Delete(fx.LocalPath("gone.txt"));
		SyncResult result = await fx.ExecuteAsync(plan, progress: new SyncRecordedProgress<SyncProgress>(reports.Add));

		Assert.IsTrue(result.Succeeded);
		Assert.AreEqual(0, result.FilesDeleted + result.FoldersDeleted);
		Assert.AreEqual(3, reports[^1].ActionsDone);
	}

	[TestMethod]
	public async Task A_folder_that_got_a_file_after_the_comparison_is_not_deleted_and_neither_is_the_file()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("keep.txt", 1).RemoteFile("keep.txt", 1).RemoteFile("old/x.txt", 3);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true));
		_ = fx.RemoteFile("old/new.txt", 4);
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.AreEqual(1, result.FilesDeleted, "old/x.txt");
		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual("old", result.Failures[0].Path);
		Assert.IsTrue(fx.Remote.Exists("/remote/old/new.txt"));
		Assert.IsFalse(fx.Remote.Exists("/remote/old/x.txt"));
	}

	[TestMethod]
	public async Task A_local_folder_that_got_a_file_after_the_comparison_is_not_deleted_and_neither_is_the_file()
	{
		using SyncFixture fx = new(Token);
		_ = fx.RemoteFile("keep.txt", 1).LocalFile("keep.txt", 1).LocalFile("old/x.txt", 3);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(SyncDirection.RemoteToLocal, deleteOrphans: true));
		_ = fx.LocalFile("old/new.txt", 4);
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.AreEqual(1, result.FilesDeleted);
		Assert.AreEqual(1, result.FailuresTotal);
		Assert.IsTrue(File.Exists(fx.LocalPath("old/new.txt")));
	}

	[TestMethod]
	public async Task A_folder_that_was_replaced_by_a_file_on_the_server_is_not_deleted()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("keep.txt", 1).RemoteFile("keep.txt", 1).RemoteFile("old/x.txt", 3);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true));
		await fx.Remote.DeleteAsync("/remote/old", recursive: true, Token);
		_ = fx.RemoteFile("old", 9);
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual(RemoteFailureReason.Conflict, ((RemoteFileException)result.Failures[0].Error).Reason);
		Assert.AreEqual(9, fx.Remote.ContentOf("/remote/old")!.Length);
	}

	[TestMethod]
	public async Task A_file_that_became_a_folder_on_the_server_is_not_deleted_as_a_file()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("keep.txt", 1).RemoteFile("keep.txt", 1).RemoteFile("orphan", 3);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true));
		await fx.Remote.DeleteAsync("/remote/orphan", cancellationToken: Token);
		_ = fx.RemoteFile("orphan/inside.txt", 2);
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.AreEqual(1, result.FailuresTotal);
		Assert.IsTrue(fx.Remote.Exists("/remote/orphan/inside.txt"));
	}

	[TestMethod]
	public async Task A_file_that_became_a_link_here_is_not_deleted()
	{
		using SyncFixture fx = new(Token);
		_ = fx.RemoteFile("keep.txt", 1).LocalFile("keep.txt", 1).LocalFile("orphan.txt", 5).LocalFile("target.txt", 2).RemoteFile("target.txt", 2);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(SyncDirection.RemoteToLocal, deleteOrphans: true));
		File.Delete(fx.LocalPath("orphan.txt"));
		FolderTree.CreateFileLink(fx.LocalPath("orphan.txt"), fx.LocalPath("target.txt"));
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.AreEqual(1, result.FailuresTotal);
		Assert.IsNotNull(new FileInfo(fx.LocalPath("orphan.txt")).LinkTarget, "the link is still a link");
		Assert.IsTrue(File.Exists(fx.LocalPath("target.txt")), "what the link points to was never in danger");
	}

	[TestMethod]
	public async Task A_folder_that_became_a_link_here_is_not_deleted()
	{
		using SyncFixture fx = new(Token);
		_ = fx.RemoteFile("keep.txt", 1).LocalFile("keep.txt", 1).LocalFolder("old").LocalFile("elsewhere/inside.txt", 2).RemoteFile("elsewhere/inside.txt", 2);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(SyncDirection.RemoteToLocal, deleteOrphans: true));
		Directory.Delete(fx.LocalPath("old"));
		FolderTree.CreateFolderLink(fx.LocalPath("old"), fx.LocalPath("elsewhere"));
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.IsTrue(result.FailuresTotal > 0);
		Assert.IsTrue(File.Exists(fx.LocalPath("elsewhere/inside.txt")), "what the link points to was never in danger");
		Assert.IsNotNull(new DirectoryInfo(fx.LocalPath("old")).LinkTarget);
	}

	[TestMethod]
	public async Task A_folder_that_appeared_on_the_server_after_the_comparison_is_used_as_it_is()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("d/x.txt", 3);
		List<SyncProgress> reports = [];

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());
		_ = fx.RemoteFolder("d");
		SyncResult result = await fx.ExecuteAsync(plan, progress: new SyncRecordedProgress<SyncProgress>(reports.Add));

		Assert.IsTrue(result.Succeeded);
		Assert.AreEqual(0, result.FoldersCreated, "it was not this run that made it");
		Assert.AreEqual(1, result.FilesUploaded);
		Assert.AreEqual(2, reports[^1].ActionsDone);
		fx.AssertAlike();
	}

	[TestMethod]
	public async Task A_file_that_appeared_on_the_server_where_a_folder_is_to_be_made_fails_the_folder_and_what_is_in_it()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("d/x.txt", 3);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());
		_ = fx.RemoteFile("d", 1);
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.AreEqual(2, result.FailuresTotal);
		Assert.AreEqual("d", result.Failures[0].Path);
		Assert.AreEqual(1, fx.Remote.ContentOf("/remote/d")!.Length);
	}

	[TestMethod]
	public async Task A_plan_that_is_executed_twice_does_not_send_what_it_sent_again()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 10).LocalFile("b.txt", 20);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());
		SyncResult first = await fx.ExecuteAsync(plan);
		byte[] after = fx.Remote.ContentOf("/remote/a.txt")!;
		SyncResult second = await fx.ExecuteAsync(plan);

		Assert.IsTrue(first.Succeeded);
		Assert.AreEqual(2, second.FailuresTotal, "the files are there now: a plan is a statement about the folders as they were");
		Assert.AreEqual(0, second.FilesUploaded);
		CollectionAssert.AreEqual(after, fx.Remote.ContentOf("/remote/a.txt"));
	}

	// ---- Failures ----

	[TestMethod]
	public async Task The_failure_of_one_file_is_recorded_and_the_rest_goes_on()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 1).LocalFile("b.txt", 1).LocalFile("c.txt", 1);
		fx.Remote.Script = (operation, path) =>
		{
			if (operation is "upload" && path is "/remote/b.txt")
				throw new RemoteFileException(RemoteFailureReason.PermissionDenied, "Denied.", path);
		};

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.AreEqual(2, result.FilesUploaded);
		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual("b.txt", result.Failures.Single().Path);
		Assert.IsFalse(result.Succeeded);
		Assert.IsTrue(fx.Remote.Exists("/remote/c.txt"));
	}

	[TestMethod]
	public async Task A_run_that_is_to_stop_on_error_stops_at_the_first_failure_with_that_failure()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 1).LocalFile("b.txt", 1).LocalFile("c.txt", 1);
		fx.Remote.Script = (operation, path) =>
		{
			if (operation is "upload" && path is "/remote/b.txt")
				throw new RemoteFileException(RemoteFailureReason.PermissionDenied, "Denied.", path);
		};

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());
		RemoteFileException error = await Assert.ThrowsAsync<RemoteFileException>(() => fx.ExecuteAsync(plan, stopOnError: true));

		Assert.AreEqual(RemoteFailureReason.PermissionDenied, error.Reason);
		Assert.IsTrue(fx.Remote.Exists("/remote/a.txt"));
		Assert.IsFalse(fx.Remote.Exists("/remote/c.txt"));
	}

	[TestMethod]
	[DataRow(RemoteFailureReason.ConnectionLost)]
	[DataRow(RemoteFailureReason.OperationTimedOut)]
	[DataRow(RemoteFailureReason.ServiceUnavailable)]
	[DataRow(RemoteFailureReason.InsufficientStorage)]
	[DataRow(RemoteFailureReason.LoginFailed)]
	public async Task A_failure_that_would_repeat_for_every_file_ends_the_run(RemoteFailureReason reason)
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 1).LocalFile("b.txt", 1).LocalFile("c.txt", 1);
		fx.Remote.Script = (operation, path) =>
		{
			if (operation is "upload" && path is "/remote/b.txt")
				throw new RemoteFileException(reason, "Gone.", path);
		};

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());
		RemoteFileException error = await Assert.ThrowsAsync<RemoteFileException>(() => fx.ExecuteAsync(plan));

		Assert.AreEqual(reason, error.Reason);
		Assert.IsFalse(fx.Remote.Exists("/remote/c.txt"));
	}

	[TestMethod]
	public async Task A_cancel_ends_the_run_and_leaves_no_half_written_file_on_the_server()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 100).LocalFile("b.txt", 5000).LocalFile("c.txt", 100);
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
		fx.Remote.OnBlock = (path, bytes) =>
		{
			if (path is "/remote/b.txt" && bytes >= 2048)
				cancel.Cancel();
		};

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => fx.ExecuteAsync(plan, token: cancel.Token));

		Assert.IsTrue(fx.Remote.Exists("/remote/a.txt"));
		Assert.IsFalse(fx.Remote.Exists("/remote/b.txt"));
		Assert.IsFalse(fx.Remote.Exists("/remote/c.txt"));
	}

	[TestMethod]
	public async Task A_cancel_between_two_actions_ends_the_run_before_the_next_one()
	{
		using SyncFixture fx = new(Token);
		_ = fx.RemoteFolder("a").RemoteFolder("b");
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(SyncDirection.RemoteToLocal));
		SyncRecordedProgress<SyncProgress> progress = new(report =>
		{
			if (report.ActionsDone >= 1)
				cancel.Cancel();
		});

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => fx.ExecuteAsync(plan, progress: progress, token: cancel.Token));

		Assert.IsTrue(Directory.Exists(fx.LocalPath("a")));
		Assert.IsFalse(Directory.Exists(fx.LocalPath("b")), "a local folder is made without a look at the token, so only the check between the actions can stop it");
	}

	[TestMethod]
	public async Task An_empty_plan_with_a_token_that_is_canceled_is_a_cancel_and_not_a_success()
	{
		using SyncFixture fx = new(Token);
		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => fx.ExecuteAsync(plan, token: canceled.Token));

		Assert.IsTrue(plan.IsEmpty);
	}

	[TestMethod]
	public async Task A_token_that_is_canceled_before_the_run_does_nothing()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 1);
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => fx.ExecuteAsync(plan, token: canceled.Token));

		Assert.IsFalse(fx.Remote.Exists("/remote/a.txt"));
	}

	[TestMethod]
	public async Task A_session_that_was_closed_ends_the_run()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 1);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());
		await fx.Remote.DisposeAsync();

		_ = await Assert.ThrowsAsync<ObjectDisposedException>(() => fx.ExecuteAsync(plan));
	}

	[TestMethod]
	public async Task The_failures_that_a_result_lists_are_limited_and_the_total_is_not()
	{
		using SyncFixture fx = new(Token);

		for (int i = 0; i < SyncOptions.MaxProblemsKept + 5; i++)
			_ = fx.LocalFile($"f{i}.txt", 1);

		fx.Remote.Script = (operation, path) =>
		{
			if (operation is "upload")
				throw new RemoteFileException(RemoteFailureReason.PermissionDenied, "Denied.", path);
		};

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.AreEqual(SyncOptions.MaxProblemsKept + 5, result.FailuresTotal);
		Assert.HasCount(SyncOptions.MaxProblemsKept, result.Failures);
	}

	// ---- Progress ----

	[TestMethod]
	public async Task The_progress_of_a_run_counts_actions_and_bytes_up_to_the_totals()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 3000).LocalFile("d/b.txt", 2000).RemoteFile("orphan.txt", 1);
		List<SyncProgress> reports = [];

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true));
		SyncResult result = await fx.ExecuteAsync(plan, progress: new SyncRecordedProgress<SyncProgress>(reports.Add));

		Assert.IsTrue(result.Succeeded);
		SyncProgress last = reports[^1];
		Assert.AreEqual(4, last.ActionsTotal, "a folder, two files and a delete");
		Assert.AreEqual(4, last.ActionsDone);
		Assert.AreEqual(0, last.ActionsFailed);
		Assert.AreEqual(5000, last.BytesTotal);
		Assert.AreEqual(5000, last.BytesDone);

		for (int i = 1; i < reports.Count; i++)
		{
			Assert.IsGreaterThanOrEqualTo(reports[i - 1].ActionsDone, reports[i].ActionsDone, "the counts only grow");
			Assert.IsGreaterThanOrEqualTo(reports[i - 1].BytesDone, reports[i].BytesDone, "the counts only grow");
		}

		Assert.IsTrue(reports.Any(static report => report.BytesDone is > 0 and < 3000), "a file in progress shows what it has moved");
		Assert.IsTrue(reports.Select(static report => report.Current).Contains("d/b.txt"));
	}

	[TestMethod]
	public async Task The_bytes_that_a_run_moved_are_those_that_moved_and_not_those_that_were_planned()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("up.txt", 10).RemoteFile("down.txt", 20);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(SyncDirection.Both));
		_ = fx.LocalFile("up.txt", 15);
		_ = fx.RemoteFile("down.txt", 25);
		SyncResult result = await fx.ExecuteAsync(plan);

		Assert.IsTrue(result.Succeeded);
		Assert.AreEqual(15 + 25, result.BytesTransferred, "a file that grew after the comparison is sent and fetched as it is now");
	}

	[TestMethod]
	public async Task The_total_of_a_synchronization_in_both_directions_is_what_is_sent_and_what_is_fetched()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("up.txt", 30).RemoteFile("down.txt", 12);
		List<SyncProgress> reports = [];

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(SyncDirection.Both));
		SyncResult result = await fx.ExecuteAsync(plan, progress: new SyncRecordedProgress<SyncProgress>(reports.Add));

		Assert.AreEqual(42, plan.BytesToUpload + plan.BytesToDownload);
		Assert.AreEqual(42, reports[^1].BytesTotal);
		Assert.AreEqual(42, reports[^1].BytesDone);
		Assert.AreEqual(42, result.BytesTransferred);
		Assert.AreEqual(1, result.FilesUploaded);
		Assert.AreEqual(1, result.FilesDownloaded);
	}

	[TestMethod]
	public async Task The_bytes_of_a_file_that_failed_half_way_are_not_counted_as_moved()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 3000).LocalFile("b.txt", 10);
		fx.Remote.OnBlock = (path, bytes) =>
		{
			if (path is "/remote/a.txt" && bytes >= 2048)
				throw new RemoteFileException(RemoteFailureReason.PermissionDenied, "Denied.", path);
		};
		List<SyncProgress> reports = [];

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());
		SyncResult result = await fx.ExecuteAsync(plan, progress: new SyncRecordedProgress<SyncProgress>(reports.Add));

		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual(10, result.BytesTransferred);
		Assert.IsGreaterThanOrEqualTo(2048, reports.Where(static report => report.ActionsFailed is 0).Max(static report => report.BytesDone), "the file did move bytes before it failed");
		Assert.AreEqual(0, reports.First(static report => report.ActionsFailed is 1).BytesDone, "and they are not counted once it failed");
		Assert.AreEqual(10, reports[^1].BytesDone);
	}

	[TestMethod]
	public async Task A_failed_action_is_counted_as_done_and_as_failed()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 10).LocalFile("b.txt", 10);
		fx.Remote.Script = (operation, path) =>
		{
			if (operation is "upload" && path is "/remote/a.txt")
				throw new RemoteFileException(RemoteFailureReason.PermissionDenied, "Denied.", path);
		};
		List<SyncProgress> reports = [];

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());
		_ = await fx.ExecuteAsync(plan, progress: new SyncRecordedProgress<SyncProgress>(reports.Add));

		SyncProgress last = reports[^1];
		Assert.AreEqual(2, last.ActionsDone);
		Assert.AreEqual(1, last.ActionsFailed);
		Assert.AreEqual(10, last.BytesDone, "the bytes of a file that was not sent are not counted");
	}

	[TestMethod]
	public async Task Progress_is_reported_at_most_once_in_an_interval_and_once_at_the_end()
	{
		using SyncFixture fx = new(Token);

		for (int i = 0; i < 10; i++)
			_ = fx.LocalFile($"f{i}.txt", 3000);

		List<SyncProgress> reports = [];
		SyncOptions options = new() { ProgressInterval = TimeSpan.FromHours(1) };

		SyncPlan plan = await fx.Remote.PlanSyncAsync(fx.LocalRoot, SyncFixture.RemoteRoot, options, null, Token);
		_ = await fx.ExecuteAsync(plan, progress: new SyncRecordedProgress<SyncProgress>(reports.Add));

		Assert.HasCount(2, reports, "the first action and the end");
		Assert.AreEqual(10, reports[^1].ActionsDone);
	}

	// ---- The arguments ----

	[TestMethod]
	public void A_plan_or_a_session_that_is_not_there_is_refused()
	{
		using SyncFixture fx = new(Token);

		_ = Assert.Throws<ArgumentNullException>(() => fx.Remote.ExecuteSyncAsync(null!, null, false, Token));
		_ = Assert.Throws<ArgumentNullException>(() => RemoteFolderSync.PlanSyncAsync(null!, fx.LocalRoot, "/remote", new SyncOptions(), null, Token));
		_ = Assert.Throws<ArgumentNullException>(() => RemoteFolderSync.ExecuteSyncAsync(null!, null!, null, false, Token));
	}
}
