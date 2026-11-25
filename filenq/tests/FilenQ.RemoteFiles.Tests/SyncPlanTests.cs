// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles.Sync;

namespace FilenQ.RemoteFiles.Tests;

/// <summary>
/// The comparison of a folder of this computer with a folder of a server in memory: what ends up in the plan and what is left alone. The plan is a dry run, and the tests that look at
/// what a plan does not do are as important as those that look at what it does.
/// </summary>
[TestClass]
public sealed class SyncPlanTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	private static readonly DateTimeOffset Later = SyncFixture.T0.AddHours(1);

	// ---- Towards the server ----

	[TestMethod]
	public async Task Trees_that_are_alike_need_nothing_and_the_plan_counts_them()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 10).RemoteFile("a.txt", 10).LocalFile("d/b.txt", 20).RemoteFile("d/b.txt", 20).LocalFolder("empty").RemoteFolder("empty");

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());

		Assert.IsTrue(plan.IsEmpty);
		Assert.AreEqual(2, plan.UpToDate);
		Assert.AreEqual(0, plan.ProblemsTotal);
		Assert.IsFalse(plan.TimesNotCompared);
		Assert.IsFalse(plan.SourceFolderIsEmpty);
	}

	[TestMethod]
	public async Task A_file_that_only_this_computer_has_is_sent()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 10);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());

		SyncAction action = plan.Actions.Single();

		Assert.AreEqual(SyncActionKind.Upload, action.Kind);
		Assert.AreEqual("a.txt", action.RelativePath);
		Assert.AreEqual(SyncReason.Missing, action.Reason);
		Assert.AreEqual(10, action.Size);
		Assert.AreEqual(fx.LocalPath("a.txt"), action.LocalPath);
		Assert.AreEqual("/remote/a.txt", action.RemotePath);
		Assert.IsNotNull(action.LocalVersion);
		Assert.IsNull(action.RemoteVersion, "nothing is there to be replaced");
		Assert.AreEqual(1, plan.UploadCount);
		Assert.AreEqual(10, plan.BytesToUpload);
	}

	[TestMethod]
	public async Task A_folder_that_only_this_computer_has_is_made_before_what_is_in_it_is_sent()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("d/e/f.txt", 5).LocalFile("d/g.txt", 6).LocalFolder("d/empty");

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());
		string[] lines = SyncFixture.Lines(plan);

		CollectionAssert.AreEquivalent(
			new[] { "CreateRemoteFolder d", "CreateRemoteFolder d/e", "CreateRemoteFolder d/empty", "Upload d/e/f.txt", "Upload d/g.txt" },
			lines);
		SyncFixture.AssertBefore(lines, "CreateRemoteFolder d", "CreateRemoteFolder d/e");
		SyncFixture.AssertBefore(lines, "CreateRemoteFolder d", "Upload d/g.txt");
		SyncFixture.AssertBefore(lines, "CreateRemoteFolder d/e", "Upload d/e/f.txt");
		Assert.AreEqual(3, plan.FoldersToCreate);
		Assert.AreEqual(11, plan.BytesToUpload);
	}

	[TestMethod]
	public async Task A_file_that_is_newer_here_is_sent_with_the_version_it_replaces()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 10, Later).RemoteFile("a.txt", 10);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());

		SyncAction action = plan.Actions.Single();

		Assert.AreEqual(SyncActionKind.Upload, action.Kind);
		Assert.AreEqual(SyncReason.Newer, action.Reason);
		Assert.AreEqual(new RemoteFileVersion(10, SyncFixture.T0, IsExact: true), action.RemoteVersion);
		Assert.AreEqual(new RemoteFileVersion(10, Later, IsExact: true), action.LocalVersion);
		Assert.AreEqual(10, action.Size);
		Assert.AreEqual(10, plan.BytesToUpload, "a file that replaces another counts as well");
	}

	[TestMethod]
	public async Task A_transfer_carries_the_versions_of_the_files_it_was_compared_with()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a-local-only.txt", 3);
		_ = fx.RemoteFile("b-remote-only.txt", 4);
		_ = fx.LocalFile("c-local-newer.txt", 5, Later).RemoteFile("c-local-newer.txt", 5);
		_ = fx.LocalFile("d-remote-newer.txt", 6).RemoteFile("d-remote-newer.txt", 6, Later);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(SyncDirection.Both));

		SyncAction localOnly = plan.Actions.Single(static action => action.RelativePath is "a-local-only.txt");
		SyncAction remoteOnly = plan.Actions.Single(static action => action.RelativePath is "b-remote-only.txt");
		SyncAction localNewer = plan.Actions.Single(static action => action.RelativePath is "c-local-newer.txt");
		SyncAction remoteNewer = plan.Actions.Single(static action => action.RelativePath is "d-remote-newer.txt");

		Assert.AreEqual(new RemoteFileVersion(3, SyncFixture.T0, IsExact: true), localOnly.LocalVersion);
		Assert.IsNull(localOnly.RemoteVersion);
		Assert.IsNull(remoteOnly.LocalVersion);
		Assert.AreEqual(new RemoteFileVersion(4, SyncFixture.T0, IsExact: true), remoteOnly.RemoteVersion);
		Assert.AreEqual(new RemoteFileVersion(5, Later, IsExact: true), localNewer.LocalVersion);
		Assert.AreEqual(new RemoteFileVersion(5, SyncFixture.T0, IsExact: true), localNewer.RemoteVersion);
		Assert.AreEqual(new RemoteFileVersion(6, SyncFixture.T0, IsExact: true), remoteNewer.LocalVersion);
		Assert.AreEqual(new RemoteFileVersion(6, Later, IsExact: true), remoteNewer.RemoteVersion);
	}

	[TestMethod]
	public async Task A_file_of_another_size_is_sent_when_the_times_agree()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 11).RemoteFile("a.txt", 10);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());

		Assert.AreEqual(SyncReason.SizeDiffers, plan.Actions.Single().Reason);
	}

	[TestMethod]
	public async Task A_time_within_the_tolerance_is_the_same_time_and_a_little_more_is_not()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("within.txt", 10, SyncFixture.T0.AddSeconds(2)).RemoteFile("within.txt", 10);
		_ = fx.LocalFile("beyond.txt", 10, SyncFixture.T0.AddMilliseconds(2100)).RemoteFile("beyond.txt", 10);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());

		CollectionAssert.AreEqual(new[] { "Upload beyond.txt" }, SyncFixture.Lines(plan));
		Assert.AreEqual(1, plan.UpToDate);
	}

	[TestMethod]
	public async Task A_newer_file_on_the_server_is_a_problem_and_is_not_replaced()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 10).RemoteFile("a.txt", 10, Later);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());

		Assert.IsTrue(plan.IsEmpty);
		CollectionAssert.AreEqual(new[] { "DestinationNewer a.txt" }, SyncFixture.Problems(plan));
	}

	[TestMethod]
	public async Task A_newer_file_on_the_server_is_replaced_when_the_person_asked_for_it()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 10).RemoteFile("a.txt", 10, Later);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(overwriteNewer: true));

		SyncAction action = plan.Actions.Single();

		Assert.AreEqual(SyncActionKind.Upload, action.Kind);
		Assert.AreEqual(SyncReason.ReplacesNewer, action.Reason);
		Assert.AreEqual(0, plan.ProblemsTotal);
	}

	[TestMethod]
	public async Task What_only_the_server_has_stays_unless_orphans_are_to_be_deleted()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("both.txt", 1).RemoteFile("both.txt", 1).RemoteFile("x.txt", 5).RemoteFile("dir/y.txt", 6);

		SyncPlan keep = await fx.PlanAsync(SyncFixture.Options());

		Assert.IsTrue(keep.IsEmpty);
		Assert.AreEqual(0, keep.ProblemsTotal);

		SyncPlan delete = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true));

		CollectionAssert.AreEqual(new[] { "DeleteRemoteFile x.txt", "DeleteRemoteFile dir/y.txt", "DeleteRemoteFolder dir" }, SyncFixture.Lines(delete));
		Assert.AreEqual(2, delete.FilesToDelete);
		Assert.AreEqual(1, delete.FoldersToDelete);
		Assert.AreEqual(SyncReason.NotOnSource, delete.Actions[0].Reason);
		Assert.AreEqual(5, delete.Actions[0].Size);
		Assert.IsNotNull(delete.Actions[0].RemoteVersion, "the version that is deleted is recorded");
	}

	[TestMethod]
	public async Task Deleted_folders_come_last_and_the_deepest_first()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("keep.txt", 1).RemoteFile("keep.txt", 1).RemoteFile("a/b/c/f.txt", 1).RemoteFile("a/g.txt", 1).RemoteFile("z.txt", 1).RemoteFolder("a/b/empty");

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true));
		string[] lines = SyncFixture.Lines(plan);

		CollectionAssert.AreEquivalent(
			new[] { "DeleteRemoteFile a/b/c/f.txt", "DeleteRemoteFile a/g.txt", "DeleteRemoteFile z.txt", "DeleteRemoteFolder a/b/c", "DeleteRemoteFolder a/b/empty", "DeleteRemoteFolder a/b", "DeleteRemoteFolder a" },
			lines);

		foreach (string file in lines.Where(static line => line.StartsWith("DeleteRemoteFile", StringComparison.Ordinal)))
		{
			foreach (string folder in lines.Where(static line => line.StartsWith("DeleteRemoteFolder", StringComparison.Ordinal)))
				SyncFixture.AssertBefore(lines, file, folder);
		}

		SyncFixture.AssertBefore(lines, "DeleteRemoteFolder a/b/c", "DeleteRemoteFolder a/b");
		SyncFixture.AssertBefore(lines, "DeleteRemoteFolder a/b/empty", "DeleteRemoteFolder a/b");
		SyncFixture.AssertBefore(lines, "DeleteRemoteFolder a/b", "DeleteRemoteFolder a");
	}

	[TestMethod]
	public async Task Folders_on_both_sides_are_compared_all_the_way_down()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a/b/c/new.txt", 3).RemoteFolder("a/b/c").LocalFile("a/b/same.txt", 4).RemoteFile("a/b/same.txt", 4);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());

		CollectionAssert.AreEqual(new[] { "Upload a/b/c/new.txt" }, SyncFixture.Lines(plan));
		Assert.AreEqual(1, plan.UpToDate);
		Assert.AreEqual(0, plan.FoldersToCreate);
	}

	// ---- Towards this computer ----

	[TestMethod]
	public async Task Towards_this_computer_new_and_newer_files_come_and_what_only_this_computer_has_stays()
	{
		using SyncFixture fx = new(Token);
		_ = fx.RemoteFile("new.txt", 10).RemoteFile("d/inside.txt", 3).RemoteFolder("d/empty");
		_ = fx.RemoteFile("newer.txt", 7, Later).LocalFile("newer.txt", 7);
		_ = fx.LocalFile("mine.txt", 2);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(SyncDirection.RemoteToLocal));
		string[] lines = SyncFixture.Lines(plan);

		CollectionAssert.AreEquivalent(
			new[] { "Download new.txt", "Download newer.txt", "CreateLocalFolder d", "CreateLocalFolder d/empty", "Download d/inside.txt" },
			lines);
		SyncFixture.AssertBefore(lines, "CreateLocalFolder d", "Download d/inside.txt");
		Assert.AreEqual(3, plan.DownloadCount);
		Assert.AreEqual(20, plan.BytesToDownload);
		Assert.AreEqual(SyncReason.Newer, plan.Actions.Single(static action => action.RelativePath is "newer.txt").Reason);
		Assert.IsNotNull(plan.Actions.Single(static action => action.RelativePath is "newer.txt").LocalVersion, "the file that is replaced is recorded");
	}

	[TestMethod]
	public async Task Towards_this_computer_a_newer_local_file_is_a_problem_and_orphans_are_deleted_only_when_asked()
	{
		using SyncFixture fx = new(Token);
		_ = fx.RemoteFile("a.txt", 10).LocalFile("a.txt", 10, Later).LocalFile("mine.txt", 2).LocalFile("dir/inner.txt", 3);

		SyncPlan keep = await fx.PlanAsync(SyncFixture.Options(SyncDirection.RemoteToLocal));

		Assert.IsTrue(keep.IsEmpty);
		CollectionAssert.AreEqual(new[] { "DestinationNewer a.txt" }, SyncFixture.Problems(keep));

		SyncPlan delete = await fx.PlanAsync(SyncFixture.Options(SyncDirection.RemoteToLocal, deleteOrphans: true));

		CollectionAssert.AreEqual(new[] { "DeleteLocalFile mine.txt", "DeleteLocalFile dir/inner.txt", "DeleteLocalFolder dir" }, SyncFixture.Lines(delete));
	}

	[TestMethod]
	public async Task Towards_this_computer_a_folder_that_this_computer_lacks_is_made_even_for_the_synchronized_folder_itself()
	{
		using SyncFixture fx = new(Token);
		_ = fx.RemoteFile("a.txt", 1);
		Directory.Delete(fx.LocalRoot);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(SyncDirection.RemoteToLocal));

		CollectionAssert.AreEqual(new[] { "CreateLocalFolder ", "Download a.txt" }, SyncFixture.Lines(plan));
		Assert.AreEqual(fx.LocalRoot, plan.Actions[0].LocalPath);
	}

	// ---- In both directions ----

	[TestMethod]
	public async Task In_both_directions_the_newer_file_goes_each_way_and_what_is_missing_is_copied()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("here-newer.txt", 5, Later).RemoteFile("here-newer.txt", 5);
		_ = fx.LocalFile("there-newer.txt", 5).RemoteFile("there-newer.txt", 5, Later);
		_ = fx.LocalFile("only-here.txt", 1).RemoteFile("only-there.txt", 2);
		_ = fx.LocalFile("dir-here/x.txt", 1).RemoteFile("dir-there/y.txt", 1);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(SyncDirection.Both));

		CollectionAssert.AreEquivalent(
			new[]
			{
				"Upload here-newer.txt",
				"Download there-newer.txt",
				"Upload only-here.txt",
				"Download only-there.txt",
				"CreateRemoteFolder dir-here",
				"Upload dir-here/x.txt",
				"CreateLocalFolder dir-there",
				"Download dir-there/y.txt",
			},
			SyncFixture.Lines(plan));
		Assert.AreEqual(0, plan.FilesToDelete + plan.FoldersToDelete, "nothing is deleted in both directions");
	}

	[TestMethod]
	public async Task In_both_directions_two_different_files_of_one_time_are_a_conflict_and_are_not_touched()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 11).RemoteFile("a.txt", 10);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(SyncDirection.Both));

		Assert.IsTrue(plan.IsEmpty);
		CollectionAssert.AreEqual(new[] { "Conflict a.txt" }, SyncFixture.Problems(plan));
	}

	[TestMethod]
	public async Task In_both_directions_a_server_that_cannot_keep_a_time_is_refused()
	{
		using SyncFixture fx = new(Token);
		fx.Remote.FeaturesValue = RemoteFeatures.None;

		RemoteFileException error = await Assert.ThrowsAsync<RemoteFileException>(() => fx.PlanAsync(SyncFixture.Options(SyncDirection.Both)));

		Assert.AreEqual(RemoteFailureReason.Unsupported, error.Reason);
	}

	[TestMethod]
	public void Deleting_in_both_directions_is_refused_because_it_cannot_be_done_right()
	{
		using SyncFixture fx = new(Token);

		_ = Assert.Throws<ArgumentException>(() => fx.PlanAsync(SyncFixture.Options(SyncDirection.Both, deleteOrphans: true)));
	}

	// ---- What is compared ----

	[TestMethod]
	public async Task A_comparison_by_size_ignores_the_times_and_one_by_time_ignores_the_sizes()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("time.txt", 10, Later).RemoteFile("time.txt", 10);
		_ = fx.LocalFile("size.txt", 11).RemoteFile("size.txt", 10);

		SyncPlan bySize = await fx.PlanAsync(SyncFixture.Options(compare: SyncCompare.Size));
		SyncPlan byTime = await fx.PlanAsync(SyncFixture.Options(compare: SyncCompare.Time));

		CollectionAssert.AreEqual(new[] { "Upload size.txt" }, SyncFixture.Lines(bySize));
		CollectionAssert.AreEqual(new[] { "Upload time.txt" }, SyncFixture.Lines(byTime));
	}

	[TestMethod]
	public async Task The_note_that_some_times_were_not_compared_stays_for_the_whole_plan()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 5).LocalFile("b.txt", 5);
		fx.Remote.ListingOverride = path => path is SyncFixture.RemoteRoot ? [SyncFixture.Listed("a.txt", 5, null), SyncFixture.Listed("b.txt", 5, SyncFixture.T0)] : null;

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());

		Assert.IsTrue(plan.IsEmpty);
		Assert.IsTrue(plan.TimesNotCompared, "a.txt was compared by size alone, and b.txt, which comes after it, was not");
	}

	[TestMethod]
	public async Task A_server_whose_times_are_not_exact_is_compared_by_size_and_the_plan_says_so()
	{
		using SyncFixture fx = new(Token);
		fx.Remote.InexactTimes = true;
		_ = fx.LocalFile("newer.txt", 10, Later).RemoteFile("newer.txt", 10);
		_ = fx.LocalFile("size.txt", 11, Later).RemoteFile("size.txt", 10);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());

		CollectionAssert.AreEqual(new[] { "Upload size.txt" }, SyncFixture.Lines(plan));
		Assert.IsTrue(plan.TimesNotCompared);
		Assert.AreEqual(1, plan.UpToDate);
	}

	[TestMethod]
	public async Task A_server_that_cannot_keep_a_time_is_compared_by_size_towards_it_but_not_from_it()
	{
		using SyncFixture fx = new(Token);
		fx.Remote.FeaturesValue = RemoteFeatures.None;
		_ = fx.LocalFile("a.txt", 10, Later).RemoteFile("a.txt", 10);

		SyncPlan up = await fx.PlanAsync(SyncFixture.Options());
		SyncPlan down = await fx.PlanAsync(SyncFixture.Options(SyncDirection.RemoteToLocal, overwriteNewer: true));

		Assert.IsTrue(up.IsEmpty, "a file that was sent would show up as newer on the server at once");
		Assert.IsTrue(up.TimesNotCompared);
		CollectionAssert.AreEqual(new[] { "Download a.txt" }, SyncFixture.Lines(down));
		Assert.IsFalse(down.TimesNotCompared, "a time of the server is still a time when it is read");
	}

	// ---- What is left alone ----

	[TestMethod]
	public async Task Links_and_special_files_are_neither_copied_nor_followed_nor_deleted()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("target.txt", 3).RemoteFile("target.txt", 3);
		FolderTree.CreateFileLink(fx.LocalPath("local-link"), fx.LocalPath("target.txt"));
		_ = fx.Remote.AddLink("/remote/remote-link", "/remote/target.txt").AddSpecial("/remote/socket");

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true));

		Assert.IsTrue(plan.IsEmpty);
		Assert.AreEqual(3, plan.LeftOut);
		Assert.AreEqual(0, plan.ProblemsTotal);
	}

	[TestMethod]
	public async Task A_link_that_has_a_file_of_the_same_name_on_the_other_side_is_left_alone_as_well()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("target.txt", 3).RemoteFile("target.txt", 3).RemoteFile("x", 9);
		FolderTree.CreateFileLink(fx.LocalPath("x"), fx.LocalPath("target.txt"));

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(SyncDirection.Both));

		Assert.IsTrue(plan.IsEmpty);
		Assert.AreEqual(1, plan.LeftOut);
	}

	[TestMethod]
	public async Task A_folder_that_holds_a_link_is_not_deleted_but_what_else_is_in_it_is()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("keep.txt", 1).RemoteFile("keep.txt", 1);
		_ = fx.RemoteFile("old/gone.txt", 2).RemoteFile("old/deep/gone-too.txt", 2).Remote.AddLink("/remote/old/deep/link", "/remote/keep.txt");

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true));

		CollectionAssert.AreEquivalent(new[] { "DeleteRemoteFile old/gone.txt", "DeleteRemoteFile old/deep/gone-too.txt" }, SyncFixture.Lines(plan));
		Assert.AreEqual(1, plan.LeftOut);
	}

	[TestMethod]
	public async Task A_local_folder_that_holds_a_link_is_not_deleted_but_what_else_is_in_it_is()
	{
		using SyncFixture fx = new(Token);
		_ = fx.BothFile("keep.txt", 1).LocalFile("old/gone.txt", 2).LocalFile("old/deep/gone-too.txt", 2);
		FolderTree.CreateFileLink(fx.LocalPath("old/deep/link"), fx.LocalPath("keep.txt"));

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(SyncDirection.RemoteToLocal, deleteOrphans: true));

		CollectionAssert.AreEquivalent(new[] { "DeleteLocalFile old/gone.txt", "DeleteLocalFile old/deep/gone-too.txt" }, SyncFixture.Lines(plan));
		Assert.AreEqual(1, plan.LeftOut);
	}

	[TestMethod]
	public async Task A_file_and_a_folder_with_one_name_are_a_problem_and_nothing_is_done()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("x", 3).RemoteFile("x/inside.txt", 3).LocalFolder("y/z").RemoteFile("y", 1);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true));

		Assert.IsTrue(plan.IsEmpty);
		CollectionAssert.AreEqual(new[] { "TypeMismatch x", "TypeMismatch y" }, SyncFixture.Problems(plan));
	}

	[TestMethod]
	public async Task Names_that_differ_only_in_case_are_a_collision_and_neither_is_touched()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("Readme.txt", 5).RemoteFile("README.TXT", 6).RemoteFile("x", 1).RemoteFile("X", 1);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true));

		Assert.IsTrue(plan.IsEmpty, "not sent, not deleted: the other side may take them for one file");
		CollectionAssert.AreEqual(new[] { "NameCollision README.TXT", "NameCollision Readme.txt", "NameCollision X", "NameCollision x" }, SyncFixture.Problems(plan));
	}

	[TestMethod]
	public async Task A_name_that_a_listing_gives_twice_is_a_collision()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 1);
		fx.Remote.ListingOverride = path => path is SyncFixture.RemoteRoot ? [SyncFixture.Listed("dup.txt", 1, SyncFixture.T0), SyncFixture.Listed("dup.txt", 1, SyncFixture.T0)] : null;

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true));

		CollectionAssert.AreEqual(new[] { "Upload a.txt" }, SyncFixture.Lines(plan), "the file that is listed twice is not deleted");
		CollectionAssert.AreEqual(new[] { "NameCollision dup.txt" }, SyncFixture.Problems(plan));
	}

	[TestMethod]
	public async Task A_folder_that_holds_a_collision_is_not_deleted()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("keep.txt", 1).RemoteFile("keep.txt", 1).RemoteFile("old/a.txt", 1).RemoteFile("old/A.txt", 1).RemoteFile("old/b.txt", 1);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true));

		CollectionAssert.AreEqual(new[] { "DeleteRemoteFile old/b.txt" }, SyncFixture.Lines(plan));
	}

	[TestMethod]
	[DataRow("a:b.txt")]
	[DataRow("trailing.")]
	[DataRow("con")]
	[DataRow("question?.txt")]
	public async Task A_name_that_this_computer_cannot_have_is_not_brought_here(string name)
	{
		using SyncFixture fx = new(Token);
		_ = fx.RemoteFile(name, 3).RemoteFile("fine.txt", 3);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(SyncDirection.RemoteToLocal));

		CollectionAssert.AreEqual(new[] { "Download fine.txt" }, SyncFixture.Lines(plan));
		CollectionAssert.AreEqual(new[] { "NameNotUsable " + name }, SyncFixture.Problems(plan));
	}

	[TestMethod]
	public async Task A_name_that_the_server_does_not_take_is_not_sent()
	{
		using SyncFixture fx = new(Token);
		fx.Remote.MaxNameBytes = 12;
		_ = fx.LocalFile("short.txt", 3).LocalFile("a-name-that-is-too-long.txt", 3);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());

		CollectionAssert.AreEqual(new[] { "Upload short.txt" }, SyncFixture.Lines(plan));
		CollectionAssert.AreEqual(new[] { "NameNotUsable a-name-that-is-too-long.txt" }, SyncFixture.Problems(plan));
	}

	[TestMethod]
	public async Task A_folder_of_the_server_that_cannot_be_read_is_a_problem_and_nothing_in_it_is_changed()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("locked/new.txt", 3).RemoteFile("locked/old.txt", 3).LocalFile("fine/new.txt", 3);
		_ = fx.RemoteFolder("fine");
		fx.Remote.Script = (operation, path) =>
		{
			if (operation is "list" && path is "/remote/locked")
				throw new RemoteFileException(RemoteFailureReason.PermissionDenied, "Denied.", path);
		};

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true));

		CollectionAssert.AreEqual(new[] { "Upload fine/new.txt" }, SyncFixture.Lines(plan), "nothing in the folder that was not read: not sent, not deleted");
		CollectionAssert.AreEqual(new[] { "Unreadable locked" }, SyncFixture.Problems(plan));
		Assert.IsInstanceOfType<RemoteFileException>(plan.Problems.Single().Error);
	}

	[TestMethod]
	public async Task A_folder_that_cannot_be_read_keeps_the_folders_around_it_from_being_deleted()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("keep.txt", 1).RemoteFile("keep.txt", 1).RemoteFile("old/gone.txt", 1).RemoteFile("old/sealed/x.txt", 1);
		fx.Remote.Script = (operation, path) =>
		{
			if (operation is "list" && path is "/remote/old/sealed")
				throw new RemoteFileException(RemoteFailureReason.PermissionDenied, "Denied.", path);
		};

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true));

		CollectionAssert.AreEqual(new[] { "DeleteRemoteFile old/gone.txt" }, SyncFixture.Lines(plan), "neither old nor old/sealed can be deleted: the content of old/sealed is not known");
		CollectionAssert.AreEqual(new[] { "Unreadable old/sealed" }, SyncFixture.Problems(plan));
	}

	[TestMethod]
	public async Task A_folder_of_this_computer_that_cannot_be_read_is_a_problem_and_nothing_in_it_is_deleted()
	{
		if (OperatingSystem.IsWindows())
			Assert.Inconclusive("The test takes the right to list away with the permission bits of a Unix file system.");

		using SyncFixture fx = new(Token);
		_ = fx.LocalFolder("sealed").RemoteFile("sealed/x.txt", 3).RemoteFile("ok/y.txt", 3).LocalFolder("ok");
		string sealedFolder = fx.LocalPath("sealed");
		File.SetUnixFileMode(sealedFolder, UnixFileMode.None);

		try
		{
			bool refused = false;

			try
			{
				_ = Directory.EnumerateFileSystemEntries(sealedFolder).Any();
			}
			catch (UnauthorizedAccessException)
			{
				refused = true;
			}

			if (!refused)
				Assert.Inconclusive("The folder can be listed in spite of its permissions (the tests run as a user who may do everything).");

			SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(SyncDirection.RemoteToLocal, deleteOrphans: true));

			CollectionAssert.AreEqual(new[] { "Download ok/y.txt" }, SyncFixture.Lines(plan));
			CollectionAssert.AreEqual(new[] { "Unreadable sealed" }, SyncFixture.Problems(plan));
		}
		finally
		{
			File.SetUnixFileMode(sealedFolder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}
	}

	// ---- Masks ----

	[TestMethod]
	public async Task Entries_that_a_mask_leaves_out_are_left_out_on_both_sides_and_never_deleted()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 1).LocalFile("a.tmp", 1).LocalFile("build/o.bin", 1).LocalFile("docs/x.log", 1).LocalFile("docs/y.txt", 1);
		_ = fx.RemoteFile("b.tmp", 1).RemoteFile("old.txt", 1).RemoteFile("build/p.bin", 1);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true, exclude: ["*.tmp", "build/", "docs/*.log"]));
		string[] lines = SyncFixture.Lines(plan);

		CollectionAssert.AreEquivalent(new[] { "Upload a.txt", "CreateRemoteFolder docs", "Upload docs/y.txt", "DeleteRemoteFile old.txt" }, lines);
		Assert.AreEqual(4, plan.Excluded, "a.tmp, b.tmp, build (on both sides: one entry) and docs/x.log");
	}

	[TestMethod]
	public async Task A_deleted_folder_that_holds_an_excluded_file_stays()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("keep.txt", 1).RemoteFile("keep.txt", 1).RemoteFile("old/gone.txt", 1).RemoteFile("old/keep.tmp", 1).RemoteFile("old2/gone.txt", 1);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true, exclude: ["*.tmp"]));

		CollectionAssert.AreEquivalent(new[] { "DeleteRemoteFile old/gone.txt", "DeleteRemoteFile old2/gone.txt", "DeleteRemoteFolder old2" }, SyncFixture.Lines(plan));
	}

	[TestMethod]
	public async Task A_deleted_local_folder_that_holds_an_excluded_file_stays()
	{
		using SyncFixture fx = new(Token);
		_ = fx.BothFile("keep.txt", 1).LocalFile("old/gone.txt", 1).LocalFile("old/keep.tmp", 1).LocalFile("old2/gone.txt", 1);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(SyncDirection.RemoteToLocal, deleteOrphans: true, exclude: ["*.tmp"]));

		CollectionAssert.AreEquivalent(new[] { "DeleteLocalFile old/gone.txt", "DeleteLocalFile old2/gone.txt", "DeleteLocalFolder old2" }, SyncFixture.Lines(plan));
	}

	[TestMethod]
	public async Task A_mask_for_folders_leaves_out_a_folder_that_only_one_side_has()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 1).LocalFile("build/o.bin", 1).RemoteFile("cache/p.bin", 1);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true, exclude: ["build/", "cache/"]));

		CollectionAssert.AreEqual(new[] { "Upload a.txt" }, SyncFixture.Lines(plan));
		Assert.AreEqual(2, plan.Excluded);
	}

	[TestMethod]
	public async Task An_excluded_folder_is_not_entered_so_its_content_is_not_even_listed()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("node_modules/x/y.js", 1).RemoteFile("node_modules/z.js", 1).LocalFile("a.txt", 1);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true, exclude: ["node_modules/"]));

		CollectionAssert.AreEqual(new[] { "Upload a.txt" }, SyncFixture.Lines(plan));
		Assert.DoesNotContain("list /remote/node_modules", fx.Remote.Calls);
	}

	// ---- The source folder that looks empty ----

	[TestMethod]
	public async Task A_mirror_of_an_empty_folder_is_marked_so_that_a_screen_can_warn()
	{
		using SyncFixture fx = new(Token);
		_ = fx.RemoteFile("a.txt", 1).RemoteFile("b/c.txt", 1);

		SyncPlan mirror = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true));
		SyncPlan plain = await fx.PlanAsync(SyncFixture.Options());

		Assert.IsTrue(mirror.SourceFolderIsEmpty);
		Assert.AreEqual(3, mirror.Actions.Count);
		Assert.IsFalse(plain.SourceFolderIsEmpty, "nothing is deleted without the choice");

		_ = fx.LocalFile("only.tmp", 1);

		SyncPlan notEmpty = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true, exclude: ["*.tmp"]));

		Assert.IsFalse(notEmpty.SourceFolderIsEmpty, "a folder that holds only left-out entries is not empty");
	}

	[TestMethod]
	public async Task A_mirror_of_an_empty_server_folder_towards_this_computer_is_marked_too()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 1);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(SyncDirection.RemoteToLocal, deleteOrphans: true));

		Assert.IsTrue(plan.SourceFolderIsEmpty);
	}

	[TestMethod]
	public async Task A_mirror_of_an_empty_folder_that_deletes_nothing_is_not_marked()
	{
		using SyncFixture fx = new(Token);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true));

		Assert.IsFalse(plan.SourceFolderIsEmpty);
		Assert.IsTrue(plan.IsEmpty);
	}

	// ---- The folders that were given ----

	[TestMethod]
	public async Task A_folder_of_the_server_that_does_not_exist_is_made_with_its_parents_first_of_all()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 1);

		SyncPlan plan = await fx.Remote.PlanSyncAsync(fx.LocalRoot, "/not/yet/there/", SyncFixture.Options(), null, Token);

		CollectionAssert.AreEqual(new[] { "CreateRemoteFolder ", "Upload a.txt" }, SyncFixture.Lines(plan));
		Assert.AreEqual("/not/yet/there", plan.RemoteFolder, "the slash at the end is not part of the name");
		Assert.AreEqual("/not/yet/there/a.txt", plan.Actions[1].RemotePath);
	}

	[TestMethod]
	public async Task A_folder_that_is_given_with_a_separator_at_the_end_is_the_same_folder()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 1);

		SyncPlan plan = await fx.Remote.PlanSyncAsync(fx.LocalRoot + Path.DirectorySeparatorChar, "/remote/", SyncFixture.Options(), null, Token);

		Assert.AreEqual(fx.LocalRoot, plan.LocalFolder);
		Assert.AreEqual("/remote", plan.RemoteFolder);
		Assert.AreEqual(fx.LocalPath("a.txt"), plan.Actions.Single().LocalPath);
		Assert.AreEqual("/remote/a.txt", plan.Actions.Single().RemotePath);
	}

	[TestMethod]
	public async Task The_folder_that_files_come_from_has_to_exist()
	{
		using SyncFixture fx = new(Token);
		Directory.Delete(fx.LocalRoot);

		_ = await Assert.ThrowsAsync<DirectoryNotFoundException>(() => fx.PlanAsync(SyncFixture.Options()));

		RemoteFileException missing = await Assert.ThrowsAsync<RemoteFileException>(() => fx.Remote.PlanSyncAsync(Path.GetTempPath(), "/nowhere", SyncFixture.Options(SyncDirection.RemoteToLocal), null, Token));

		Assert.AreEqual(RemoteFailureReason.NotFound, missing.Reason);

		_ = await Assert.ThrowsAsync<DirectoryNotFoundException>(() => fx.Remote.PlanSyncAsync(fx.LocalRoot, "/nowhere", SyncFixture.Options(SyncDirection.Both), null, Token));
	}

	[TestMethod]
	public async Task A_path_that_is_a_file_is_not_a_folder_to_synchronize()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("file.txt", 1).RemoteFile("file.txt", 1);

		_ = await Assert.ThrowsAsync<IOException>(() => fx.Remote.PlanSyncAsync(fx.LocalPath("file.txt"), "/remote", SyncFixture.Options(), null, Token));
		RemoteFileException error = await Assert.ThrowsAsync<RemoteFileException>(() => fx.Remote.PlanSyncAsync(fx.LocalRoot, "/remote/file.txt", SyncFixture.Options(), null, Token));

		Assert.AreEqual(RemoteFailureReason.NotADirectory, error.Reason);
	}

	[TestMethod]
	public async Task A_path_of_the_server_that_is_a_link_is_not_a_folder_to_synchronize()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 1);
		_ = fx.Remote.AddDirectory("/elsewhere").AddLink("/link", "/elsewhere");
		fx.Remote.StatReportsLinks = true;

		RemoteFileException error = await Assert.ThrowsAsync<RemoteFileException>(() => fx.Remote.PlanSyncAsync(fx.LocalRoot, "/link", SyncFixture.Options(), null, Token));

		Assert.AreEqual(RemoteFailureReason.NotADirectory, error.Reason);
	}

	[TestMethod]
	public async Task A_folder_of_this_computer_that_was_given_and_cannot_be_read_ends_the_plan()
	{
		if (OperatingSystem.IsWindows())
			Assert.Inconclusive("The test takes the right to list away with the permission bits of a Unix file system.");

		using SyncFixture fx = new(Token);
		_ = fx.RemoteFile("a.txt", 1);
		string root = fx.LocalRoot;
		File.SetUnixFileMode(root, UnixFileMode.None);

		try
		{
			bool refused = false;

			try
			{
				_ = Directory.EnumerateFileSystemEntries(root).Any();
			}
			catch (UnauthorizedAccessException)
			{
				refused = true;
			}

			if (!refused)
				Assert.Inconclusive("The folder can be listed in spite of its permissions (the tests run as a user who may do everything).");

			_ = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fx.PlanAsync(SyncFixture.Options(SyncDirection.RemoteToLocal)));
		}
		finally
		{
			File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}
	}

	[TestMethod]
	public async Task A_listing_of_a_folder_that_was_given_that_fails_ends_the_plan()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 1);
		fx.Remote.Script = (operation, path) =>
		{
			if (operation is "list" && path is "/remote")
				throw new RemoteFileException(RemoteFailureReason.PermissionDenied, "Denied.", path);
		};

		RemoteFileException error = await Assert.ThrowsAsync<RemoteFileException>(() => fx.PlanAsync(SyncFixture.Options()));

		Assert.AreEqual(RemoteFailureReason.PermissionDenied, error.Reason, "the person asked for this folder: not being able to read it is not a detail of the plan");
	}

	[TestMethod]
	public async Task A_lost_connection_ends_the_plan_wherever_it_happens()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("d/a.txt", 1).RemoteFile("d/b.txt", 1);
		fx.Remote.Script = (operation, path) =>
		{
			if (operation is "list" && path is "/remote/d")
				throw new RemoteFileException(RemoteFailureReason.ConnectionLost, "Gone.", path);
		};

		RemoteFileException error = await Assert.ThrowsAsync<RemoteFileException>(() => fx.PlanAsync(SyncFixture.Options()));

		Assert.AreEqual(RemoteFailureReason.ConnectionLost, error.Reason);
	}

	// ---- Limits ----

	[TestMethod]
	public async Task A_plan_with_more_actions_than_the_limit_fails_before_anything_is_done()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("1.txt", 1).LocalFile("2.txt", 1).LocalFile("3.txt", 1);

		_ = await fx.PlanAsync(SyncFixture.Options(maxActions: 3));
		RemoteFileException error = await Assert.ThrowsAsync<RemoteFileException>(() => fx.PlanAsync(SyncFixture.Options(maxActions: 2)));

		Assert.AreEqual(RemoteFailureReason.FolderTooLarge, error.Reason);
	}

	[TestMethod]
	public async Task A_tree_with_more_folders_than_the_limit_fails()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a/x.txt", 1).RemoteFolder("a").LocalFile("b/x.txt", 1).RemoteFolder("b");

		_ = await fx.PlanAsync(SyncFixture.Options(maxFolders: 3));
		RemoteFileException error = await Assert.ThrowsAsync<RemoteFileException>(() => fx.PlanAsync(SyncFixture.Options(maxFolders: 2)));

		Assert.AreEqual(RemoteFailureReason.FolderTooLarge, error.Reason);
	}

	[TestMethod]
	public async Task A_folder_nested_deeper_than_the_limit_is_a_problem_and_not_entered()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a/top.txt", 1).LocalFile("a/b/deep.txt", 1).LocalFile("c/d/e.txt", 1).RemoteFolder("c/d");

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(maxDepth: 1));

		CollectionAssert.AreEquivalent(new[] { "CreateRemoteFolder a", "Upload a/top.txt" }, SyncFixture.Lines(plan));
		CollectionAssert.AreEqual(new[] { "TooDeep a/b", "TooDeep c/d" }, SyncFixture.Problems(plan));
	}

	[TestMethod]
	public async Task A_folder_nested_deeper_than_the_limit_is_not_entered_towards_this_computer_either()
	{
		using SyncFixture fx = new(Token);
		_ = fx.RemoteFile("a/top.txt", 1).RemoteFile("a/b/deep.txt", 1);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(SyncDirection.RemoteToLocal, maxDepth: 1));

		CollectionAssert.AreEquivalent(new[] { "CreateLocalFolder a", "Download a/top.txt" }, SyncFixture.Lines(plan));
		CollectionAssert.AreEqual(new[] { "TooDeep a/b" }, SyncFixture.Problems(plan));
	}

	[TestMethod]
	public async Task A_folder_to_delete_on_the_server_that_holds_one_nested_deeper_than_the_limit_stays()
	{
		using SyncFixture fx = new(Token);
		_ = fx.BothFile("keep.txt", 1).RemoteFile("old/x.txt", 1).RemoteFile("old/deeper/y.txt", 1).RemoteFile("also/z.txt", 1);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true, maxDepth: 1));

		CollectionAssert.AreEquivalent(new[] { "DeleteRemoteFile old/x.txt", "DeleteRemoteFile also/z.txt", "DeleteRemoteFolder also" }, SyncFixture.Lines(plan), "old holds what is not looked at, so it is not deleted");
		CollectionAssert.AreEqual(new[] { "TooDeep old/deeper" }, SyncFixture.Problems(plan));
	}

	[TestMethod]
	public async Task A_folder_to_delete_here_that_holds_one_nested_deeper_than_the_limit_stays()
	{
		using SyncFixture fx = new(Token);
		_ = fx.BothFile("keep.txt", 1).LocalFile("old/x.txt", 1).LocalFile("old/deeper/y.txt", 1).LocalFile("also/z.txt", 1);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(SyncDirection.RemoteToLocal, deleteOrphans: true, maxDepth: 1));

		CollectionAssert.AreEquivalent(new[] { "DeleteLocalFile old/x.txt", "DeleteLocalFile also/z.txt", "DeleteLocalFolder also" }, SyncFixture.Lines(plan), "old holds what is not looked at, so it is not deleted");
		CollectionAssert.AreEqual(new[] { "TooDeep old/deeper" }, SyncFixture.Problems(plan));
	}

	[TestMethod]
	public async Task The_problems_that_a_plan_lists_are_limited_and_the_total_is_not()
	{
		using SyncFixture fx = new(Token);

		for (int i = 0; i < SyncOptions.MaxProblemsKept + 5; i++)
			_ = fx.LocalFile($"f{i}.txt", 1).RemoteFile($"f{i}.txt", 1, Later);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());

		Assert.AreEqual(SyncOptions.MaxProblemsKept + 5, plan.ProblemsTotal);
		Assert.HasCount(SyncOptions.MaxProblemsKept, plan.Problems);
	}

	// ---- How a plan is read ----

	[TestMethod]
	public async Task A_plan_is_read_with_what_removes_something_first_and_what_adds_something_last()
	{
		using SyncFixture fx = new(Token);

		// The names are chosen so that the order of the plan (by name) is the opposite of the order of reading: what the reading changes is what the test sees.
		_ = fx.LocalFile("a-new.txt", 1).LocalFile("a-dir/inside.txt", 1).LocalFile("b-replaced-size.txt", 5).RemoteFile("b-replaced-size.txt", 6);
		_ = fx.LocalFile("c-replaced-newer.txt", 5, Later).RemoteFile("c-replaced-newer.txt", 5);
		_ = fx.LocalFile("d-overwritten.txt", 5).RemoteFile("d-overwritten.txt", 5, Later);
		_ = fx.RemoteFile("e-orphan.txt", 1).RemoteFile("e-orphan-dir/x.txt", 1);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true, overwriteNewer: true));
		string[] lines = [.. plan.ByRisk().Select(static action => $"{action.Kind} {action.RelativePath}")];

		Assert.HasCount(plan.Actions.Count, lines, "nothing is lost or added");
		CollectionAssert.AreEquivalent(SyncFixture.Lines(plan), lines);

		SyncFixture.AssertBefore(lines, "DeleteRemoteFile e-orphan.txt", "Upload d-overwritten.txt");
		SyncFixture.AssertBefore(lines, "DeleteRemoteFile e-orphan-dir/x.txt", "Upload d-overwritten.txt");
		SyncFixture.AssertBefore(lines, "DeleteRemoteFolder e-orphan-dir", "Upload d-overwritten.txt");
		SyncFixture.AssertBefore(lines, "DeleteRemoteFile e-orphan-dir/x.txt", "DeleteRemoteFolder e-orphan-dir");
		SyncFixture.AssertBefore(lines, "Upload d-overwritten.txt", "Upload c-replaced-newer.txt");
		SyncFixture.AssertBefore(lines, "Upload d-overwritten.txt", "Upload b-replaced-size.txt");
		SyncFixture.AssertBefore(lines, "Upload c-replaced-newer.txt", "Upload a-new.txt");
		SyncFixture.AssertBefore(lines, "Upload b-replaced-size.txt", "Upload a-new.txt");
		SyncFixture.AssertBefore(lines, "Upload a-new.txt", "CreateRemoteFolder a-dir");
		SyncFixture.AssertBefore(lines, "Upload a-dir/inside.txt", "CreateRemoteFolder a-dir");
		Assert.AreEqual(5, plan.UploadCount, "a-new, a-dir/inside, b-replaced-size, c-replaced-newer and d-overwritten");
		Assert.AreEqual(1 + 1 + 5 + 5 + 5, plan.BytesToUpload, "the bytes of the files that are sent, not of those that they replace");
		Assert.AreEqual(2, plan.FilesToDelete);
		Assert.AreEqual(1, plan.FoldersToDelete);
		Assert.AreEqual(1, plan.FoldersToCreate);
	}

	[TestMethod]
	public async Task A_plan_towards_this_computer_is_read_the_same_way()
	{
		using SyncFixture fx = new(Token);
		_ = fx.RemoteFile("a-new.txt", 3).RemoteFile("a-dir/inside.txt", 4).RemoteFile("b-newer.txt", 5, Later).LocalFile("b-newer.txt", 5);
		_ = fx.RemoteFile("c-overwritten.txt", 6).LocalFile("c-overwritten.txt", 6, Later);
		_ = fx.LocalFile("e-orphan.txt", 1).LocalFile("e-orphan-dir/x.txt", 1).BothFile("keep.txt", 1);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(SyncDirection.RemoteToLocal, deleteOrphans: true, overwriteNewer: true));
		string[] lines = [.. plan.ByRisk().Select(static action => $"{action.Kind} {action.RelativePath}")];

		CollectionAssert.AreEquivalent(SyncFixture.Lines(plan), lines);
		SyncFixture.AssertBefore(lines, "DeleteLocalFile e-orphan.txt", "Download c-overwritten.txt");
		SyncFixture.AssertBefore(lines, "DeleteLocalFile e-orphan-dir/x.txt", "Download c-overwritten.txt");
		SyncFixture.AssertBefore(lines, "DeleteLocalFolder e-orphan-dir", "Download c-overwritten.txt");
		SyncFixture.AssertBefore(lines, "Download c-overwritten.txt", "Download b-newer.txt");
		SyncFixture.AssertBefore(lines, "Download b-newer.txt", "Download a-new.txt");
		SyncFixture.AssertBefore(lines, "Download a-new.txt", "CreateLocalFolder a-dir");
		Assert.AreEqual(4, plan.DownloadCount);
		Assert.AreEqual(3 + 4 + 5 + 6, plan.BytesToDownload);
		Assert.AreEqual(0, plan.UploadCount);
		Assert.AreEqual(2, plan.FilesToDelete, "the files that this computer has alone");
		Assert.AreEqual(1, plan.FoldersToDelete);
		Assert.AreEqual(1, plan.FoldersToCreate);
	}

	[TestMethod]
	public async Task A_plan_does_what_is_met_first_then_deletes_the_files_and_then_the_folders()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("new.txt", 1).RemoteFile("orphan.txt", 1).RemoteFile("old/x.txt", 1);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true));
		string[] lines = SyncFixture.Lines(plan);

		SyncFixture.AssertBefore(lines, "Upload new.txt", "DeleteRemoteFile orphan.txt");
		SyncFixture.AssertBefore(lines, "Upload new.txt", "DeleteRemoteFile old/x.txt");
		SyncFixture.AssertBefore(lines, "DeleteRemoteFile orphan.txt", "DeleteRemoteFolder old");
		SyncFixture.AssertBefore(lines, "DeleteRemoteFile old/x.txt", "DeleteRemoteFolder old");
	}

	[TestMethod]
	public async Task The_entries_of_a_folder_are_planned_in_the_order_of_their_names()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 1).LocalFile("B.txt", 1).LocalFile("_c.txt", 1);

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options());

		CollectionAssert.AreEqual(new[] { "Upload B.txt", "Upload _c.txt", "Upload a.txt" }, SyncFixture.Lines(plan), "by the code of the characters: the same on every computer and every day");
	}

	[TestMethod]
	[DataRow(SyncActionKind.Upload, true, false)]
	[DataRow(SyncActionKind.Download, true, false)]
	[DataRow(SyncActionKind.CreateRemoteFolder, false, false)]
	[DataRow(SyncActionKind.CreateLocalFolder, false, false)]
	[DataRow(SyncActionKind.DeleteRemoteFile, false, true)]
	[DataRow(SyncActionKind.DeleteLocalFile, false, true)]
	[DataRow(SyncActionKind.DeleteRemoteFolder, false, true)]
	[DataRow(SyncActionKind.DeleteLocalFolder, false, true)]
	public void What_an_action_is_follows_from_its_kind(SyncActionKind kind, bool transfer, bool delete)
	{
		SyncAction action = new() { Kind = kind, RelativePath = "x", LocalPath = "x", RemotePath = "x" };

		Assert.AreEqual(transfer, action.IsTransfer);
		Assert.AreEqual(delete, action.IsDelete);
	}

	// ---- A plan is a dry run ----

	[TestMethod]
	public async Task A_plan_changes_nothing_on_either_side()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("up.txt", 10, Later).RemoteFile("up.txt", 10).LocalFile("new/n.txt", 1).RemoteFile("orphan/o.txt", 1);
		string[] before = fx.LocalTree();

		_ = await fx.PlanAsync(SyncFixture.Options(deleteOrphans: true));

		CollectionAssert.AreEqual(before, fx.LocalTree());
		Assert.IsFalse(fx.Remote.Exists("/remote/new"));
		Assert.IsTrue(fx.Remote.Exists("/remote/orphan/o.txt"));
		Assert.AreEqual(SyncFixture.T0, fx.Remote.ModifiedOf("/remote/up.txt"));
		Assert.IsEmpty(fx.Remote.Calls.Where(static call => call.StartsWith("upload", StringComparison.Ordinal) || call.StartsWith("download", StringComparison.Ordinal) || call.StartsWith("mkdir", StringComparison.Ordinal) || call.StartsWith("delete", StringComparison.Ordinal) || call.StartsWith("settime", StringComparison.Ordinal)));
	}

	[TestMethod]
	public async Task The_progress_of_a_comparison_counts_folders_entries_and_actions()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a/x.txt", 1).LocalFile("a/y.txt", 1).RemoteFile("a/z.txt", 1).LocalFile("b/x.txt", 1);
		List<SyncScanProgress> reports = [];

		SyncPlan plan = await fx.PlanAsync(SyncFixture.Options(), new SyncRecordedProgress<SyncScanProgress>(reports.Add));

		Assert.IsNotEmpty(reports);
		SyncScanProgress last = reports[^1];
		Assert.AreEqual(3, last.FoldersScanned, "the folder given, a and b");
		Assert.AreEqual(4, plan.Actions.Count);
		Assert.AreEqual(plan.Actions.Count, last.ActionsPlanned);
		Assert.AreEqual(7, last.EntriesSeen, "the folder given: a and b here, a there; a: x and y here, z there; b: x here");

		for (int i = 1; i < reports.Count; i++)
		{
			Assert.IsGreaterThanOrEqualTo(reports[i - 1].FoldersScanned, reports[i].FoldersScanned, "the counts only grow");
			Assert.IsGreaterThanOrEqualTo(reports[i - 1].EntriesSeen, reports[i].EntriesSeen, "the counts only grow");
		}
	}

	[TestMethod]
	public async Task The_progress_of_a_comparison_is_told_at_most_once_in_an_interval_and_once_at_the_end()
	{
		using SyncFixture fx = new(Token);

		for (int i = 0; i < 6; i++)
			_ = fx.LocalFile($"d{i}/x.txt", 1);

		List<SyncScanProgress> reports = [];
		SyncOptions options = new() { ProgressInterval = TimeSpan.FromHours(1) };

		SyncPlan plan = await fx.Remote.PlanSyncAsync(fx.LocalRoot, SyncFixture.RemoteRoot, options, new SyncRecordedProgress<SyncScanProgress>(reports.Add), Token);

		Assert.HasCount(2, reports, "the first folder and the end");
		Assert.IsNull(reports[^1].CurrentFolder);
		Assert.AreEqual(7, reports[^1].FoldersScanned, "the folder given and the six in it");
		Assert.AreEqual(plan.Actions.Count, reports[^1].ActionsPlanned);
	}

	[TestMethod]
	public async Task A_canceled_comparison_throws_and_one_that_is_canceled_on_the_way_does_too()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a/x.txt", 1).LocalFile("b/y.txt", 1);
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => fx.PlanAsync(SyncFixture.Options(), token: canceled.Token));

		using CancellationTokenSource onTheWay = new();
		fx.Remote.Script = (operation, path) =>
		{
			if (operation is "list" && path is "/remote/a")
				onTheWay.Cancel();
		};
		_ = fx.RemoteFolder("a").RemoteFolder("b");

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => fx.PlanAsync(SyncFixture.Options(), token: onTheWay.Token));
	}

	// ---- The options ----

	[TestMethod]
	public void Options_that_make_no_sense_are_refused()
	{
		using SyncFixture fx = new(Token);

		_ = Assert.Throws<ArgumentOutOfRangeException>(() => fx.PlanAsync(new SyncOptions { Compare = 0 }));
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => fx.PlanAsync(new SyncOptions { Compare = (SyncCompare)8 }));
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => fx.PlanAsync(new SyncOptions { Direction = (SyncDirection)7 }));
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => fx.PlanAsync(new SyncOptions { TimeTolerance = TimeSpan.FromSeconds(-1) }));
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => fx.PlanAsync(new SyncOptions { TimeTolerance = TimeSpan.FromDays(2) }));
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => fx.PlanAsync(new SyncOptions { TimeTolerance = TimeSpan.FromDays(1) + TimeSpan.FromTicks(1) }));
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => fx.PlanAsync(new SyncOptions { MaxActions = 0 }));
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => fx.PlanAsync(new SyncOptions { MaxFolders = 0 }));
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => fx.PlanAsync(new SyncOptions { MaxDepth = 0 }));
		_ = Assert.Throws<ArgumentException>(() => fx.PlanAsync(new SyncOptions { Exclude = [""] }));
		_ = Assert.Throws<ArgumentNullException>(() => fx.PlanAsync(new SyncOptions { Exclude = null! }));
		_ = Assert.Throws<ArgumentNullException>(() => fx.Remote.PlanSyncAsync(fx.LocalRoot, "/remote", null!, null, Token));
		_ = Assert.Throws<ArgumentException>(() => fx.Remote.PlanSyncAsync(" ", "/remote", new SyncOptions(), null, Token));
		_ = Assert.Throws<ArgumentException>(() => fx.Remote.PlanSyncAsync(fx.LocalRoot, "", new SyncOptions(), null, Token));
	}

	[TestMethod]
	public async Task A_tolerance_from_nothing_up_to_a_day_is_taken()
	{
		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 1, SyncFixture.T0.AddSeconds(1)).RemoteFile("a.txt", 1);

		SyncPlan none = await fx.PlanAsync(new SyncOptions { TimeTolerance = TimeSpan.Zero });
		SyncPlan day = await fx.PlanAsync(new SyncOptions { TimeTolerance = TimeSpan.FromDays(1) });

		Assert.AreEqual(1, none.Actions.Count, "a second is more than no tolerance");
		Assert.IsTrue(day.IsEmpty, "and less than the largest");
	}

	[TestMethod]
	public async Task The_defaults_are_the_cautious_ones()
	{
		SyncOptions options = new();

		Assert.AreEqual(SyncDirection.LocalToRemote, options.Direction);
		Assert.IsFalse(options.DeleteOrphans);
		Assert.IsFalse(options.OverwriteNewer);
		Assert.AreEqual(SyncCompare.Size | SyncCompare.Time, options.Compare);
		Assert.AreEqual(TimeSpan.FromSeconds(2), options.TimeTolerance);
		Assert.IsEmpty(options.Exclude);
		Assert.AreEqual(200_000, options.MaxActions);
		Assert.AreEqual(100_000, options.MaxFolders);
		Assert.AreEqual(100, options.MaxDepth);
		Assert.AreEqual(1000, SyncOptions.MaxProblemsKept);
		Assert.AreEqual(512, SyncOptions.MaxMaskLength);
		Assert.AreEqual(1000, SyncOptions.MaxMasks);

		using SyncFixture fx = new(Token);
		_ = fx.LocalFile("a.txt", 1);

		SyncPlan plan = await fx.Remote.PlanSyncAsync(fx.LocalRoot, "/remote", options, null, Token);

		Assert.AreEqual(1, plan.Actions.Count);
	}
}

/// <summary>A progress that takes the report on the thread that makes it, unlike <see cref="Progress{T}"/>, which posts it somewhere else.</summary>
internal sealed class SyncRecordedProgress<T>(Action<T> record) : IProgress<T>
{
	public void Report(T value)
		=> record(value);
}
