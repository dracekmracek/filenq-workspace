// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Workspace.Controller;
using FilenQ.Workspace.Plans;
using FilenQ.Workspace.Storage;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

[TestClass]
public sealed class WorkspaceBannersTests
{
	private static readonly HashSet<string> NoneClosed = [];

	private static ImmutableArray<WorkspaceBanner> Of(WorkspaceStoreStatus status = WorkspaceStoreStatus.Ok, string? problem = null, bool backup = false, WorkspaceSaveProblem save = WorkspaceSaveProblem.None, WorkspaceNotices notices = WorkspaceNotices.None, HashSet<string>? closed = null)
		=> WorkspaceBanners.Of(status, problem, backup, save, notices, closed ?? NoneClosed);

	[TestMethod]
	[DataRow(WorkspaceStoreStatus.Ok)]
	[DataRow(WorkspaceStoreStatus.Missing)]
	public void A_file_that_is_fine_and_a_write_that_is_late_have_no_bar(WorkspaceStoreStatus status)
	{
		foreach (WorkspaceSaveProblem problem in new[] { WorkspaceSaveProblem.None, WorkspaceSaveProblem.Busy, WorkspaceSaveProblem.Failed, WorkspaceSaveProblem.FileProtected })
		{
			Assert.IsTrue(Of(status, "a reason that nobody asked for", true, problem).IsEmpty, status + " " + problem + ": the bar of the window says that it is not saved, and a bar for it would say it twice");
		}
	}

	[TestMethod]
	public void A_damaged_file_says_so_with_its_reason_and_offers_a_new_file_and_the_last_copy_only_when_there_is_one()
	{
		ImmutableArray<WorkspaceBanner> without = Of(WorkspaceStoreStatus.Unreadable, "the text is cut off", backup: false, save: WorkspaceSaveProblem.FileProtected);
		ImmutableArray<WorkspaceBanner> with = Of(WorkspaceStoreStatus.Unreadable, "the text is cut off", backup: true, save: WorkspaceSaveProblem.FileProtected);

		Assert.AreEqual(new WorkspaceBanner("unreadable", WorkspaceBannerKind.FileUnreadable, "the text is cut off", WorkspaceBannerActions.StartFresh, false), Assert.ContainsSingle(without));
		Assert.AreEqual(new WorkspaceBanner("unreadable", WorkspaceBannerKind.FileUnreadable, "the text is cut off", WorkspaceBannerActions.StartFresh | WorkspaceBannerActions.RestoreBackup, false), Assert.ContainsSingle(with));
	}

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow("   ")]
	public void A_damaged_file_that_has_no_reason_gives_none(string? reason)
	{
		Assert.IsNull(Assert.ContainsSingle(Of(WorkspaceStoreStatus.Unreadable, reason)).Problem);
	}

	[TestMethod]
	public void A_file_of_a_newer_version_says_so_gives_no_reason_and_offers_the_same_two_things()
	{
		WorkspaceBanner without = Assert.ContainsSingle(Of(WorkspaceStoreStatus.NewerVersion, "not a reason that is shown", backup: false, save: WorkspaceSaveProblem.FileProtected));
		WorkspaceBanner with = Assert.ContainsSingle(Of(WorkspaceStoreStatus.NewerVersion, null, backup: true, save: WorkspaceSaveProblem.FileProtected));

		Assert.AreEqual(new WorkspaceBanner("newer", WorkspaceBannerKind.FileNewer, null, WorkspaceBannerActions.StartFresh, false), without);
		Assert.AreEqual(new WorkspaceBanner("newer", WorkspaceBannerKind.FileNewer, null, WorkspaceBannerActions.StartFresh | WorkspaceBannerActions.RestoreBackup, false), with);
	}

	[TestMethod]
	public void A_file_that_could_not_be_read_offers_to_try_again_and_nothing_that_replaces_it()
	{
		WorkspaceBanner bar = Assert.ContainsSingle(Of(save: WorkspaceSaveProblem.FileNotRead, backup: true, problem: "ignored"));

		Assert.AreEqual(new WorkspaceBanner("not-read", WorkspaceBannerKind.FileNotRead, null, WorkspaceBannerActions.TryAgain, false), bar);
	}

	[TestMethod]
	public void A_file_that_cannot_hold_the_workspaces_says_so_and_offers_no_button()
	{
		WorkspaceBanner bar = Assert.ContainsSingle(Of(save: WorkspaceSaveProblem.Limit, backup: true));

		Assert.AreEqual(new WorkspaceBanner("limit", WorkspaceBannerKind.LimitReached, null, WorkspaceBannerActions.None, false), bar);
		Assert.AreEqual(WorkspaceBannerActions.None, bar.Actions);
	}

	[TestMethod]
	[DataRow(WorkspaceNotices.WorkspaceNotFound, "notice-workspace", WorkspaceBannerKind.WorkspaceNotFound)]
	[DataRow(WorkspaceNotices.HostNotFound, "notice-host", WorkspaceBannerKind.HostNotFound)]
	[DataRow(WorkspaceNotices.UnknownLayout, "notice-layout", WorkspaceBannerKind.UnknownLayout)]
	public void A_notice_of_what_the_tab_asked_for_is_a_bar_that_can_be_closed_and_stays_closed(WorkspaceNotices notice, string key, WorkspaceBannerKind kind)
	{
		WorkspaceBanner bar = Assert.ContainsSingle(Of(notices: notice));

		Assert.AreEqual(new WorkspaceBanner(key, kind, null, WorkspaceBannerActions.None, true), bar);
		Assert.IsTrue(Of(notices: notice, closed: [key]).IsEmpty);
	}

	[TestMethod]
	public void Closing_one_notice_leaves_the_others_and_a_key_that_means_something_else_closes_nothing()
	{
		WorkspaceNotices all = WorkspaceNotices.WorkspaceNotFound | WorkspaceNotices.HostNotFound | WorkspaceNotices.UnknownLayout;

		CollectionAssert.AreEqual(
			new[] { "notice-workspace", "notice-host", "notice-layout" },
			Of(notices: all).Select(bar => bar.Key).ToArray());
		CollectionAssert.AreEqual(
			new[] { "notice-workspace", "notice-layout" },
			Of(notices: all, closed: [WorkspaceBanners.HostNotFoundKey]).Select(bar => bar.Key).ToArray());
		CollectionAssert.AreEqual(
			new[] { "notice-host" },
			Of(notices: all, closed: [WorkspaceBanners.WorkspaceNotFoundKey, WorkspaceBanners.UnknownLayoutKey, "unreadable", "message"]).Select(bar => bar.Key).ToArray());
		Assert.IsTrue(Of(notices: all, closed: [WorkspaceBanners.WorkspaceNotFoundKey, WorkspaceBanners.HostNotFoundKey, WorkspaceBanners.UnknownLayoutKey]).IsEmpty);
	}

	[TestMethod]
	public void A_bar_about_the_file_cannot_be_closed_by_remembering_its_key()
	{
		HashSet<string> closed = [WorkspaceBanners.UnreadableKey, WorkspaceBanners.NewerKey, WorkspaceBanners.NotReadKey, WorkspaceBanners.LimitKey];

		Assert.HasCount(1, Of(WorkspaceStoreStatus.Unreadable, closed: closed));
		Assert.HasCount(1, Of(WorkspaceStoreStatus.NewerVersion, closed: closed));
		Assert.HasCount(1, Of(save: WorkspaceSaveProblem.FileNotRead, closed: closed));
		Assert.HasCount(1, Of(save: WorkspaceSaveProblem.Limit, closed: closed));
	}

	[TestMethod]
	public void The_bars_come_in_the_order_of_what_matters_the_file_first_and_then_what_the_tab_asked_for()
	{
		WorkspaceNotices all = WorkspaceNotices.WorkspaceNotFound | WorkspaceNotices.HostNotFound | WorkspaceNotices.UnknownLayout;

		CollectionAssert.AreEqual(
			new[] { "unreadable", "not-read", "notice-workspace", "notice-host", "notice-layout" },
			Of(WorkspaceStoreStatus.Unreadable, "r", true, WorkspaceSaveProblem.FileNotRead, all).Select(bar => bar.Key).ToArray());
		CollectionAssert.AreEqual(
			new[] { "newer", "limit", "notice-workspace", "notice-host", "notice-layout" },
			Of(WorkspaceStoreStatus.NewerVersion, "r", true, WorkspaceSaveProblem.Limit, all).Select(bar => bar.Key).ToArray());
	}

	[TestMethod]
	public void The_keys_of_the_bars_are_all_different()
	{
		string[] keys =
		[
			WorkspaceBanners.UnreadableKey,
			WorkspaceBanners.NewerKey,
			WorkspaceBanners.NotReadKey,
			WorkspaceBanners.LimitKey,
			WorkspaceBanners.WorkspaceNotFoundKey,
			WorkspaceBanners.HostNotFoundKey,
			WorkspaceBanners.UnknownLayoutKey,
		];

		Assert.HasCount(keys.Length, keys.Distinct());
	}

	[TestMethod]
	public async Task The_bars_of_a_snapshot_are_the_bars_of_what_the_controller_reports()
	{
		CancellationToken token = TestContext.CancellationToken;

		await using ControllerFixture f = new();
		await f.SeedAsync(token, W.Doc(1, "Original"));
		await f.OpenAsync(token);
		Assert.IsTrue(f.Controller.Rename("Renamed"));
		await f.Controller.FlushAsync(token);
		Assert.IsTrue(f.Controller.Edit(layout => layout.Focus(layout.Tiles[3].Id)).Changed);
		await f.Controller.FlushAsync(token);
		await File.WriteAllTextAsync(f.Folder.File(), "damaged by something else", token);
		Assert.IsTrue(f.Controller.Rename("Third"));
		await f.Controller.FlushAsync(token);

		WorkspaceControllerSnapshot snapshot = f.Snapshot;

		Assert.AreEqual(WorkspaceStoreStatus.Unreadable, snapshot.StoreStatus);
		Assert.IsTrue(snapshot.BackupAvailable, "The last good write left a backup.");
		Assert.IsNotNull(snapshot.StoreProblem);
		Assert.AreEqual(
			new WorkspaceBanner("unreadable", WorkspaceBannerKind.FileUnreadable, snapshot.StoreProblem, WorkspaceBannerActions.StartFresh | WorkspaceBannerActions.RestoreBackup, false),
			Assert.ContainsSingle(WorkspaceBanners.Of(snapshot, NoneClosed)));
	}

	[TestMethod]
	public async Task The_save_problem_and_the_notices_of_a_snapshot_are_the_ones_that_the_controller_reports()
	{
		CancellationToken token = TestContext.CancellationToken;

		await using ControllerFixture f = new();
		await f.SeedAsync(token, [.. Enumerable.Range(1, WorkspaceLimits.MaxWorkspaces).Select(number => W.Doc(number))]);
		await f.OpenAsync(token, new WorkspaceTabTarget(workspace: Guid.NewGuid()));
		Assert.IsFalse(await f.Controller.CreateAsync("one too many", BuiltInLayouts.PairKey, token));

		WorkspaceControllerSnapshot snapshot = f.Snapshot;

		Assert.AreEqual(WorkspaceStoreStatus.Ok, snapshot.StoreStatus);
		Assert.AreEqual(WorkspaceSaveProblem.Limit, snapshot.SaveProblem);
		Assert.AreEqual(WorkspaceNotices.WorkspaceNotFound, snapshot.Notices);
		CollectionAssert.AreEqual(
			new[] { WorkspaceBanners.LimitKey, WorkspaceBanners.WorkspaceNotFoundKey },
			WorkspaceBanners.Of(snapshot, NoneClosed).Select(bar => bar.Key).ToArray());
	}

	[TestMethod]
	public async Task A_tab_for_a_workspace_that_is_not_in_a_good_file_is_told_so_once_and_can_close_the_notice()
	{
		CancellationToken token = TestContext.CancellationToken;

		await using ControllerFixture f = new();
		await f.SeedAsync(token, W.Doc(1, "Other"));
		await f.OpenAsync(token, new WorkspaceTabTarget(workspace: Guid.NewGuid()));

		ImmutableArray<WorkspaceBanner> bars = WorkspaceBanners.Of(f.Snapshot, NoneClosed);

		Assert.AreEqual(new WorkspaceBanner("notice-workspace", WorkspaceBannerKind.WorkspaceNotFound, null, WorkspaceBannerActions.None, true), Assert.ContainsSingle(bars));
		Assert.IsTrue(WorkspaceBanners.Of(f.Snapshot, new HashSet<string> { WorkspaceBanners.WorkspaceNotFoundKey }).IsEmpty);
	}

	[TestMethod]
	public void A_missing_argument_is_refused()
	{
		Assert.Throws<ArgumentNullException>(() => WorkspaceBanners.Of(null!, NoneClosed));
		Assert.Throws<ArgumentNullException>(() => WorkspaceBanners.Of(WorkspaceStoreStatus.Ok, null, false, WorkspaceSaveProblem.None, WorkspaceNotices.None, null!));
	}

	public TestContext TestContext { get; set; } = null!;
}
