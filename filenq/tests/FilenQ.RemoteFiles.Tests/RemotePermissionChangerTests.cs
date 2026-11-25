// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Runtime.CompilerServices;

namespace FilenQ.RemoteFiles.Tests;

/// <summary>
/// The walk that changes permissions with nothing but a listing and a change of one item, on a server in memory whose every call can be made to fail. The same walk runs against a real SFTP server
/// and a real FTP server in the contract tests; here are the cases that those cannot bring about (a connection that is lost at the third item, a server that takes no change, a listing without bits).
/// </summary>
[TestClass]
public sealed class RemotePermissionChangerTests
{
	private static readonly PermissionChangeOptions Recursive = new() { Recursive = true };

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	private static int Oct(string digits)
		=> Convert.ToInt32(digits, 8);

	/// <summary><c>/d</c> (755) holds <c>f</c> (644) and <c>sub</c> (755), which holds <c>g</c> (644).</summary>
	private static FakeRemoteSession Tree()
		=> new FakeRemoteSession()
			.AddDirectory("/d", Oct("755"))
			.AddFile("/d/f", 3, mode: Oct("644"))
			.AddDirectory("/d/sub", Oct("755"))
			.AddFile("/d/sub/g", 3, mode: Oct("644"));

	private static string[] Chmods(FakeRemoteSession session)
		=> [.. session.Calls.Where(static call => call.StartsWith("chmod ", StringComparison.Ordinal))];

	private static RemoteFileException Refusal(RemoteFailureReason reason, string path)
		=> new(reason, "The server said no.", path);

	[TestMethod]
	public async Task One_file_is_given_the_bits_that_the_change_names()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/a.txt", 3, mode: Oct("644"));

		PermissionChangeResult result = await RemotePermissionChanger.ChangeAsync(remote, "/a.txt", PermissionChange.Exact(Oct("600")), cancellationToken: Token);

		Assert.AreEqual(1, result.Visited);
		Assert.AreEqual(1, result.Changed);
		Assert.AreEqual(0, result.Unchanged);
		Assert.IsTrue(result.Succeeded);
		Assert.AreEqual(Oct("600"), remote.ModeOf("/a.txt"));
		CollectionAssert.AreEqual(new[] { "stat /a.txt", "chmod /a.txt" }, remote.Calls.ToArray(), "one look at the item and one change, and no listing");
	}

	[TestMethod]
	public async Task An_item_that_has_the_wanted_bits_is_not_written_again()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/a.txt", 3, mode: Oct("644"));

		PermissionChangeResult result = await RemotePermissionChanger.ChangeAsync(remote, "/a.txt", PermissionChange.Exact(Oct("644")), cancellationToken: Token);

		Assert.AreEqual(0, result.Changed);
		Assert.AreEqual(1, result.Unchanged);
		Assert.IsEmpty(Chmods(remote), "nothing is sent for what is as wanted");
	}

	[TestMethod]
	public async Task A_change_of_some_bits_leaves_the_other_bits_of_the_item_as_they_are()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/a.txt", 3, mode: Oct("640"));

		_ = await RemotePermissionChanger.ChangeAsync(remote, "/a.txt", PermissionChange.Difference(Oct("644"), Oct("664")), cancellationToken: Token);

		Assert.AreEqual(Oct("660"), remote.ModeOf("/a.txt"), "the group gets the write bit and the owner keeps what it had");
	}

	[TestMethod]
	public async Task A_folder_is_changed_alone_unless_the_change_is_recursive()
	{
		FakeRemoteSession remote = Tree();

		PermissionChangeResult alone = await RemotePermissionChanger.ChangeAsync(remote, "/d", PermissionChange.Exact(Oct("700")), cancellationToken: Token);

		Assert.AreEqual(1, alone.Changed);
		Assert.AreEqual(Oct("700"), remote.ModeOf("/d"));
		Assert.AreEqual(Oct("644"), remote.ModeOf("/d/f"));
		CollectionAssert.AreEqual(new[] { "stat /d", "chmod /d" }, remote.Calls.ToArray(), "the folder is not listed");

		PermissionChangeResult all = await RemotePermissionChanger.ChangeAsync(remote, "/d", PermissionChange.Exact(Oct("600")), Recursive, cancellationToken: Token);

		Assert.AreEqual(4, all.Changed);
		Assert.AreEqual(0, all.FailuresTotal);

		foreach (string path in new[] { "/d", "/d/f", "/d/sub", "/d/sub/g" })
			Assert.AreEqual(Oct("600"), remote.ModeOf(path), path);
	}

	[TestMethod]
	public async Task A_folder_is_changed_after_what_is_inside_it_so_that_taking_its_access_away_does_not_stop_the_walk()
	{
		FakeRemoteSession remote = Tree();

		_ = await RemotePermissionChanger.ChangeAsync(remote, "/d", PermissionChange.Exact(Oct("600")), Recursive, cancellationToken: Token);

		CollectionAssert.AreEqual(
			new[] { "chmod /d/f", "chmod /d/sub/g", "chmod /d/sub", "chmod /d" },
			Chmods(remote),
			"a file as it is listed, a folder after its content, and the named folder last");
	}

	[TestMethod]
	public async Task Targets_choose_the_files_or_the_folders_inside_a_folder_and_the_named_item_is_always_changed()
	{
		FakeRemoteSession filesOnly = Tree();
		FakeRemoteSession foldersOnly = Tree();

		PermissionChangeResult files = await RemotePermissionChanger.ChangeAsync(
			filesOnly,
			"/d",
			PermissionChange.Exact(Oct("600")),
			new PermissionChangeOptions { Recursive = true, Targets = PermissionTargets.Files },
			cancellationToken: Token);
		PermissionChangeResult folders = await RemotePermissionChanger.ChangeAsync(
			foldersOnly,
			"/d",
			PermissionChange.Exact(Oct("600")),
			new PermissionChangeOptions { Recursive = true, Targets = PermissionTargets.Folders },
			cancellationToken: Token);

		CollectionAssert.AreEqual(new[] { "chmod /d/f", "chmod /d/sub/g", "chmod /d" }, Chmods(filesOnly), "the folder inside is entered but not changed; the named one is changed");
		Assert.AreEqual(3, files.Changed);
		CollectionAssert.AreEqual(new[] { "chmod /d/sub", "chmod /d" }, Chmods(foldersOnly));
		Assert.AreEqual(2, folders.Changed);
		Assert.AreEqual(Oct("755"), filesOnly.ModeOf("/d/sub"), "a folder that is not a target keeps what it had");
		Assert.AreEqual(Oct("600"), foldersOnly.ModeOf("/d/sub"));
		Assert.AreEqual(Oct("644"), foldersOnly.ModeOf("/d/sub/g"), "a file that is not a target keeps what it had");
	}

	[TestMethod]
	public async Task The_named_file_is_changed_whatever_the_targets_say()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/a.txt", 3, mode: Oct("644"));

		PermissionChangeResult result = await RemotePermissionChanger.ChangeAsync(
			remote,
			"/a.txt",
			PermissionChange.Exact(Oct("600")),
			new PermissionChangeOptions { Recursive = true, Targets = PermissionTargets.Folders },
			cancellationToken: Token);

		Assert.AreEqual(1, result.Changed);
		Assert.AreEqual(Oct("600"), remote.ModeOf("/a.txt"));
	}

	[TestMethod]
	public async Task Execute_bits_go_to_folders_and_to_files_that_are_executable_already_when_the_change_says_so()
	{
		FakeRemoteSession remote = new FakeRemoteSession()
			.AddDirectory("/d", Oct("700"))
			.AddFile("/d/plain", 3, mode: Oct("600"))
			.AddFile("/d/program", 3, mode: Oct("700"))
			.AddDirectory("/d/sub", Oct("700"));
		PermissionChange change = PermissionChange.Exact(Oct("755")).WithExecuteWhereUseful();

		_ = await RemotePermissionChanger.ChangeAsync(remote, "/d", change, Recursive, cancellationToken: Token);

		Assert.AreEqual(Oct("644"), remote.ModeOf("/d/plain"), "a plain file is made readable and not a program");
		Assert.AreEqual(Oct("755"), remote.ModeOf("/d/program"));
		Assert.AreEqual(Oct("755"), remote.ModeOf("/d/sub"));
		Assert.AreEqual(Oct("755"), remote.ModeOf("/d"));
	}

	[TestMethod]
	public async Task Links_inside_a_folder_are_not_followed_and_special_files_are_not_touched()
	{
		FakeRemoteSession remote = Tree()
			.AddDirectory("/elsewhere", Oct("755"))
			.AddFile("/elsewhere/secret", 3, mode: Oct("644"))
			.AddLink("/d/ahead", "/elsewhere", mode: Oct("777"))
			.AddLink("/d/file-link", "/elsewhere/secret", mode: Oct("777"))
			.AddSpecial("/d/pipe", mode: Oct("644"));

		PermissionChangeResult result = await RemotePermissionChanger.ChangeAsync(remote, "/d", PermissionChange.Exact(Oct("600")), Recursive, cancellationToken: Token);

		Assert.AreEqual(2, result.LinksSkipped);
		Assert.AreEqual(1, result.OthersSkipped);
		Assert.AreEqual(4, result.Changed);
		Assert.AreEqual(Oct("755"), remote.ModeOf("/elsewhere"));
		Assert.AreEqual(Oct("644"), remote.ModeOf("/elsewhere/secret"), "what a link points to is out of the tree");
		Assert.AreEqual(Oct("644"), remote.ModeOf("/d/pipe"));
		Assert.IsFalse(remote.Calls.Contains("list /elsewhere"), "a link is not entered");
		Assert.IsEmpty(Chmods(remote).Where(static call => call.Contains("ahead", StringComparison.Ordinal) || call.Contains("file-link", StringComparison.Ordinal)));
	}

	[TestMethod]
	public async Task A_link_that_the_server_follows_when_asked_has_what_it_points_to_changed_and_entered()
	{
		FakeRemoteSession remote = Tree().AddLink("/current", "/d");

		PermissionChangeResult result = await RemotePermissionChanger.ChangeAsync(remote, "/current", PermissionChange.Exact(Oct("600")), Recursive, cancellationToken: Token);

		Assert.AreEqual(4, result.Changed);
		Assert.AreEqual(0, result.LinksSkipped);

		foreach (string path in new[] { "/d", "/d/f", "/d/sub", "/d/sub/g" })
			Assert.AreEqual(Oct("600"), remote.ModeOf(path), path);
	}

	[TestMethod]
	public async Task A_link_that_the_server_reports_as_a_link_is_changed_by_a_change_that_needs_no_bits_and_is_never_entered()
	{
		FakeRemoteSession remote = Tree().AddLink("/current", "/d", mode: Oct("777"));
		remote.StatReportsLinks = true;

		PermissionChangeResult result = await RemotePermissionChanger.ChangeAsync(remote, "/current", PermissionChange.Exact(Oct("700")), Recursive, cancellationToken: Token);

		Assert.AreEqual(1, result.Changed);
		Assert.AreEqual(Oct("700"), remote.ModeOf("/d"), "the server changes what the link points to");
		Assert.AreEqual(Oct("644"), remote.ModeOf("/d/f"), "and what is inside it is out of reach of a walk that cannot say where the link leads");
		Assert.IsFalse(remote.Calls.Contains("list /current"));
	}

	[TestMethod]
	public async Task A_link_that_the_server_reports_as_a_link_is_one_failure_for_a_change_of_some_bits()
	{
		FakeRemoteSession remote = Tree().AddLink("/current", "/d", mode: Oct("777"));
		remote.StatReportsLinks = true;

		PermissionChangeResult result = await RemotePermissionChanger.ChangeAsync(remote, "/current", PermissionChange.Difference(Oct("755"), Oct("750")), cancellationToken: Token);

		Assert.AreEqual(0, result.Changed);
		Assert.AreEqual(1, result.FailuresTotal);
		RemoteFileException error = Assert.IsInstanceOfType<RemoteFileException>(result.Failures[0].Error);
		Assert.AreEqual(RemoteFailureReason.Unsupported, error.Reason);
		Assert.AreEqual("/current", result.Failures[0].Path);
		Assert.IsEmpty(Chmods(remote));
	}

	[TestMethod]
	public async Task A_folder_that_cannot_be_read_is_changed_first_when_that_lets_it_be_read()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddDirectory("/d", 0).AddFile("/d/f", 3, mode: Oct("600"));
		remote.Script = (operation, path) =>
		{
			if (operation is "list" && path is "/d" && ((remote.ModeOf("/d") ?? 0) & Oct("400")) == 0)
				throw Refusal(RemoteFailureReason.PermissionDenied, path);
		};

		PermissionChangeResult result = await RemotePermissionChanger.ChangeAsync(remote, "/d", PermissionChange.Of(Oct("700"), 0), Recursive, cancellationToken: Token);

		Assert.AreEqual(2, result.Changed, "the folder once, and the file in it");
		Assert.AreEqual(0, result.FailuresTotal);
		CollectionAssert.AreEqual(
			new[] { "stat /d", "list /d", "chmod /d", "list /d", "chmod /d/f" },
			remote.Calls.ToArray(),
			"the folder is changed to be read, read, and not changed a second time after its content");
		Assert.AreEqual(Oct("700"), remote.ModeOf("/d"));
		Assert.AreEqual(Oct("700"), remote.ModeOf("/d/f"));
	}

	[TestMethod]
	public async Task A_folder_that_stays_unreadable_is_one_failure_and_what_is_inside_it_is_not_reached()
	{
		FakeRemoteSession remote = Tree().AddDirectory("/d/locked", 0).AddFile("/d/locked/x", 3, mode: Oct("666")).AddFile("/d/open", 3, mode: Oct("666"));
		remote.Script = (operation, path) =>
		{
			if (operation is "list" && path is "/d/locked")
				throw Refusal(RemoteFailureReason.PermissionDenied, path);
		};

		PermissionChangeResult result = await RemotePermissionChanger.ChangeAsync(remote, "/d", PermissionChange.Of(0, Oct("022")), Recursive, cancellationToken: Token);

		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual("/d/locked", result.Failures[0].Path);
		Assert.AreEqual(RemoteFailureReason.PermissionDenied, Assert.IsInstanceOfType<RemoteFileException>(result.Failures[0].Error).Reason);
		Assert.AreEqual(Oct("666"), remote.ModeOf("/d/locked/x"), "what is inside is not reached");
		Assert.AreEqual(Oct("644"), remote.ModeOf("/d/open"), "the walk goes on beside it");
		Assert.AreEqual(Oct("644") & ~Oct("022"), remote.ModeOf("/d/f"));
		Assert.AreEqual(6, result.Visited, "every item counts once: three files, the folders /d and /d/sub, and the failed folder once");
	}

	[TestMethod]
	public async Task A_failure_of_one_item_is_recorded_and_the_walk_goes_on_with_the_rest()
	{
		FakeRemoteSession remote = Tree().AddFile("/d/b", 3, mode: Oct("644"));
		RemoteFileException refused = Refusal(RemoteFailureReason.PermissionDenied, "/d/b");
		remote.Script = (operation, path) =>
		{
			if (operation is "chmod" && path is "/d/b")
				throw refused;
		};

		PermissionChangeResult result = await RemotePermissionChanger.ChangeAsync(remote, "/d", PermissionChange.Exact(Oct("600")), Recursive, cancellationToken: Token);

		Assert.IsFalse(result.Succeeded);
		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual(4, result.Changed, "of five items, all but the one that was refused");
		Assert.AreEqual("/d/b", result.Failures[0].Path);
		Assert.AreSame(refused, result.Failures[0].Error);
		Assert.AreEqual(Oct("644"), remote.ModeOf("/d/b"));
		Assert.AreEqual(Oct("600"), remote.ModeOf("/d"), "the folder is changed after all");
	}

	[TestMethod]
	[DataRow("chmod", RemoteFailureReason.ConnectionLost)]
	[DataRow("chmod", RemoteFailureReason.OperationTimedOut)]
	[DataRow("chmod", RemoteFailureReason.ConnectionFailed)]
	[DataRow("chmod", RemoteFailureReason.ServiceUnavailable)]
	[DataRow("list", RemoteFailureReason.ConnectionLost)]
	[DataRow("list", RemoteFailureReason.OperationTimedOut)]
	public async Task A_failure_of_the_connection_ends_the_walk_with_an_exception(string operation, RemoteFailureReason reason)
	{
		FakeRemoteSession remote = Tree();
		remote.Script = (called, path) =>
		{
			if (called == operation && path.StartsWith("/d/", StringComparison.Ordinal))
				throw Refusal(reason, path);
		};

		RemoteFileException error = await Assert.ThrowsAsync<RemoteFileException>(async () => await RemotePermissionChanger.ChangeAsync(remote, "/d", PermissionChange.Exact(Oct("600")), Recursive, cancellationToken: Token));

		Assert.AreEqual(reason, error.Reason);
		Assert.IsFalse(remote.Calls.Contains("chmod /d"), "the walk ended, so the named folder was not reached");
	}

	[TestMethod]
	public async Task A_server_that_takes_no_change_ends_the_walk_at_the_first_refusal()
	{
		FakeRemoteSession remote = Tree();
		remote.Script = (operation, path) =>
		{
			if (operation is "chmod")
				throw Refusal(RemoteFailureReason.Unsupported, path);
		};

		RemoteFileException error = await Assert.ThrowsAsync<RemoteFileException>(async () => await RemotePermissionChanger.ChangeAsync(remote, "/d", PermissionChange.Exact(Oct("600")), Recursive, cancellationToken: Token));

		Assert.AreEqual(RemoteFailureReason.Unsupported, error.Reason);
		Assert.HasCount(1, Chmods(remote), "one refusal says it all; the others are not asked for");
	}

	[TestMethod]
	public async Task A_refusal_of_an_item_by_a_server_that_has_taken_a_change_is_the_failure_of_that_item()
	{
		FakeRemoteSession remote = Tree();
		remote.Script = (operation, path) =>
		{
			if (operation is "chmod" && path is "/d/sub/g")
				throw Refusal(RemoteFailureReason.Unsupported, path);
		};

		PermissionChangeResult result = await RemotePermissionChanger.ChangeAsync(remote, "/d", PermissionChange.Exact(Oct("600")), Recursive, cancellationToken: Token);

		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual(3, result.Changed);
		Assert.AreEqual("/d/sub/g", result.Failures[0].Path);
	}

	[TestMethod]
	public async Task Items_without_listed_bits_are_set_by_a_change_that_gives_every_item_the_same_bits()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddDirectory("/d").AddFile("/d/f", 3).AddDirectory("/d/sub").AddFile("/d/sub/g", 3);

		PermissionChangeResult result = await RemotePermissionChanger.ChangeAsync(remote, "/d", PermissionChange.Exact(Oct("750")), Recursive, cancellationToken: Token);

		Assert.AreEqual(4, result.Changed, "what the items had is not known, so none of them can be told to be as wanted already");
		Assert.AreEqual(0, result.FailuresTotal);
		Assert.AreEqual(Oct("750"), remote.ModeOf("/d/sub/g"));
	}

	[TestMethod]
	public async Task Items_without_listed_bits_are_failures_for_a_change_of_some_of_the_bits_and_the_walk_goes_on()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddDirectory("/d").AddFile("/d/known", 3, mode: Oct("644")).AddFile("/d/unknown", 3);

		PermissionChangeResult result = await RemotePermissionChanger.ChangeAsync(remote, "/d", PermissionChange.Of(Oct("020"), 0), Recursive, cancellationToken: Token);

		Assert.AreEqual(1, result.Changed);
		Assert.AreEqual(2, result.FailuresTotal, "the file and the folder: neither says which bits it has");
		Assert.AreEqual(Oct("664"), remote.ModeOf("/d/known"));
		Assert.IsNull(remote.ModeOf("/d/unknown"));
		Assert.IsTrue(result.Failures.All(static failure => failure.Error is RemoteFileException { Reason: RemoteFailureReason.Unsupported }));
		Assert.IsEmpty(Chmods(remote).Where(static call => call.Contains("unknown", StringComparison.Ordinal)));
	}

	[TestMethod]
	public async Task The_failures_that_are_kept_are_limited_and_every_failure_is_counted()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddDirectory("/d", Oct("755"));
		const int files = PermissionChangeTally.MaxRecordedFailures + 50;

		for (int i = 0; i < files; i++)
			remote.AddFile($"/d/f{i:D4}", 1, mode: Oct("644"));

		remote.Script = (operation, path) =>
		{
			if (operation is "chmod" && path is not "/d")
				throw Refusal(RemoteFailureReason.PermissionDenied, path);
		};

		PermissionChangeResult result = await RemotePermissionChanger.ChangeAsync(remote, "/d", PermissionChange.Exact(Oct("600")), Recursive, cancellationToken: Token);

		Assert.AreEqual(files, result.FailuresTotal);
		Assert.HasCount(PermissionChangeTally.MaxRecordedFailures, result.Failures);
		Assert.AreEqual(1, result.Changed, "the folder");
		Assert.AreEqual(files + 1, result.Visited);
	}

	[TestMethod]
	public async Task A_canceled_walk_throws_and_what_was_changed_before_stays_changed()
	{
		FakeRemoteSession remote = new FakeRemoteSession()
			.AddDirectory("/d", Oct("755"))
			.AddFile("/d/a", 1, mode: Oct("644"))
			.AddFile("/d/b", 1, mode: Oct("644"))
			.AddFile("/d/c", 1, mode: Oct("644"))
			.AddFile("/d/d", 1, mode: Oct("644"));
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
		int chmods = 0;
		remote.Script = (operation, _) =>
		{
			if (operation is "chmod" && ++chmods == 2)
				cancel.Cancel();
		};

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await RemotePermissionChanger.ChangeAsync(remote, "/d", PermissionChange.Exact(Oct("600")), Recursive, cancellationToken: cancel.Token));

		Assert.AreEqual(Oct("600"), remote.ModeOf("/d/d"));
		Assert.AreEqual(Oct("600"), remote.ModeOf("/d/c"));
		Assert.AreEqual(Oct("644"), remote.ModeOf("/d/b"), "the walk stopped there");
		Assert.AreEqual(Oct("755"), remote.ModeOf("/d"));
	}

	[TestMethod]
	public async Task Progress_is_reported_at_most_once_in_the_interval_and_once_more_at_the_end()
	{
		ManualClock clock = new();
		Reports reports = new();
		FakeRemoteSession remote = new FakeRemoteSession().AddDirectory("/d", Oct("755"));

		for (int i = 0; i < 10; i++)
			remote.AddFile($"/d/f{i}", 1, mode: Oct("644"));

		remote.Script = (operation, _) =>
		{
			if (operation is "chmod")
				clock.Advance(TimeSpan.FromMilliseconds(30));
		};

		PermissionChangeResult result = await RemotePermissionChanger.ChangeAsync(remote, "/d", PermissionChange.Exact(Oct("600")), Recursive, reports, clock, null, Token);

		Assert.AreEqual(11, result.Changed);
		CollectionAssert.AreEqual(
			new[] { new PermissionChangeProgress(1, 1, 0), new PermissionChangeProgress(5, 5, 0), new PermissionChangeProgress(9, 9, 0), new PermissionChangeProgress(11, 11, 0) },
			reports.Items.ToArray(),
			"the first item, then the first one 100 ms later, and the end");
	}

	[TestMethod]
	public async Task Progress_without_the_passing_of_time_has_the_first_report_and_the_last()
	{
		Reports reports = new();
		FakeRemoteSession remote = Tree();

		_ = await RemotePermissionChanger.ChangeAsync(remote, "/d", PermissionChange.Exact(Oct("600")), Recursive, reports, new ManualClock(), null, Token);

		CollectionAssert.AreEqual(new[] { new PermissionChangeProgress(1, 1, 0), new PermissionChangeProgress(4, 4, 0) }, reports.Items.ToArray());
	}

	[TestMethod]
	public async Task A_missing_item_is_not_found_and_nothing_is_changed()
	{
		FakeRemoteSession remote = Tree();

		RemoteFileException error = await Assert.ThrowsAsync<RemoteFileException>(async () => await RemotePermissionChanger.ChangeAsync(remote, "/nothing", PermissionChange.Exact(Oct("600")), cancellationToken: Token));

		Assert.AreEqual(RemoteFailureReason.NotFound, error.Reason);
		Assert.IsEmpty(Chmods(remote));
	}

	[TestMethod]
	public async Task The_arguments_are_checked()
	{
		FakeRemoteSession remote = Tree();
		PermissionChange change = PermissionChange.Exact(Oct("600"));

		_ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await RemotePermissionChanger.ChangeAsync(null!, "/d", change, cancellationToken: Token));
		_ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await RemotePermissionChanger.ChangeAsync(remote, "/d", null!, cancellationToken: Token));

		foreach (string path in new[] { "", "d", "/", "/d/..", "/d/.", "/d/\n" })
			_ = await Assert.ThrowsAsync<ArgumentException>(async () => await RemotePermissionChanger.ChangeAsync(remote, path, change, cancellationToken: Token), path);

		_ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await RemotePermissionChanger.ChangeAsync(remote, "/d", change, new PermissionChangeOptions { Targets = (PermissionTargets)8 }, cancellationToken: Token));
		Assert.IsEmpty(remote.Calls, "nothing is asked of the server for a request that cannot be made");
	}

	[TestMethod]
	public async Task A_source_is_asked_for_the_bits_of_the_named_item_when_the_server_gave_none_and_the_change_needs_them()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/a.txt", 3);
		ScriptedSource source = new(remote) { FindMode = static _ => Oct("600") };

		PermissionChangeResult result = await RemotePermissionChanger.ChangeAsync(remote, "/a.txt", PermissionChange.Difference(Oct("600"), Oct("640")), source: source, cancellationToken: Token);

		CollectionAssert.AreEqual(new[] { "find bits of /a.txt" }, source.Asked.ToArray());
		Assert.AreEqual(1, result.Changed);
		Assert.AreEqual(Oct("640"), remote.ModeOf("/a.txt"), "the bits that the source found were worked from");
	}

	[TestMethod]
	public async Task A_source_is_not_asked_for_bits_that_are_known_or_that_the_change_does_not_need()
	{
		FakeRemoteSession known = new FakeRemoteSession().AddFile("/a.txt", 3, mode: Oct("644"));
		FakeRemoteSession unknown = new FakeRemoteSession().AddFile("/a.txt", 3);
		ScriptedSource ofKnown = new(known) { FindMode = static _ => Oct("600") };
		ScriptedSource ofUnknown = new(unknown) { FindMode = static _ => Oct("600") };

		_ = await RemotePermissionChanger.ChangeAsync(known, "/a.txt", PermissionChange.Difference(Oct("644"), Oct("664")), source: ofKnown, cancellationToken: Token);
		_ = await RemotePermissionChanger.ChangeAsync(unknown, "/a.txt", PermissionChange.Exact(Oct("640")), source: ofUnknown, cancellationToken: Token);

		Assert.IsEmpty(ofKnown.Asked, "the server said which bits the item has");
		Assert.IsEmpty(ofUnknown.Asked, "a change that gives every item the same bits does not depend on them");
		Assert.AreEqual(Oct("640"), unknown.ModeOf("/a.txt"));
	}

	[TestMethod]
	public async Task A_source_that_cannot_find_the_bits_leaves_a_change_of_some_bits_as_one_failure()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/a.txt", 3);
		ScriptedSource source = new(remote);

		PermissionChangeResult result = await RemotePermissionChanger.ChangeAsync(remote, "/a.txt", PermissionChange.Difference(Oct("600"), Oct("640")), source: source, cancellationToken: Token);

		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual(RemoteFailureReason.Unsupported, Assert.IsInstanceOfType<RemoteFileException>(result.Failures[0].Error).Reason);
		Assert.IsEmpty(Chmods(remote));
	}

	[TestMethod]
	public async Task A_source_is_asked_for_the_bits_of_the_named_item_alone_and_not_for_what_a_listing_brings_without_them()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddDirectory("/d").AddFile("/d/f", 3);
		ScriptedSource source = new(remote) { FindMode = static path => path is "/d" ? Oct("755") : null };

		PermissionChangeResult result = await RemotePermissionChanger.ChangeAsync(remote, "/d", PermissionChange.Difference(Oct("755"), Oct("750")), Recursive, source: source, cancellationToken: Token);

		CollectionAssert.AreEqual(new[] { "find bits of /d", "list /d" }, source.Asked.ToArray(), "the file was not asked for: another listing would not have its bits either");
		Assert.AreEqual(1, result.Changed, "the folder, once its content was done");
		Assert.AreEqual(1, result.FailuresTotal, "the file, whose bits are not known");
		Assert.AreEqual(Oct("750"), remote.ModeOf("/d"));
	}

	[TestMethod]
	public async Task A_source_lists_the_folders_and_a_folder_that_it_lists_as_a_link_is_neither_entered_nor_changed()
	{
		FakeRemoteSession remote = Tree();
		ScriptedSource source = new(remote) { List = static entry => entry.Name is "sub" ? entry with { Kind = RemoteEntryKind.SymbolicLink } : entry };

		PermissionChangeResult result = await RemotePermissionChanger.ChangeAsync(remote, "/d", PermissionChange.Exact(Oct("600")), Recursive, source: source, cancellationToken: Token);

		CollectionAssert.AreEqual(new[] { "list /d" }, source.Asked.ToArray(), "the folder that is a link was not listed");
		CollectionAssert.AreEqual(new[] { "chmod /d/f", "chmod /d" }, Chmods(remote));
		Assert.AreEqual(1, result.LinksSkipped);
		Assert.AreEqual(2, result.Changed);
		Assert.AreEqual(Oct("644"), remote.ModeOf("/d/sub/g"));
	}

	[TestMethod]
	public async Task A_source_that_fails_to_list_a_folder_makes_the_failure_of_that_folder()
	{
		FakeRemoteSession remote = Tree();
		ScriptedSource source = new(remote) { ListFailure = static path => path is "/d/sub" ? new RemoteFileException(RemoteFailureReason.PermissionDenied, "No.", path) : null };

		PermissionChangeResult result = await RemotePermissionChanger.ChangeAsync(remote, "/d", PermissionChange.Exact(Oct("755")), Recursive, source: source, cancellationToken: Token);

		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual("/d/sub", result.Failures[0].Path);
		Assert.AreEqual(1, result.Changed, "the file beside the folder that failed");
		Assert.AreEqual(1, result.Unchanged, "the folder that holds both has the bits already");
		CollectionAssert.AreEqual(new[] { "list /d", "list /d/sub" }, source.Asked.ToArray());
		CollectionAssert.AreEqual(new[] { "chmod /d/f" }, Chmods(remote), "what is inside the folder that failed is not reached");
	}

	[TestMethod]
	public async Task The_walk_is_what_the_session_offers_for_a_change_of_permissions()
	{
		PermissionChangeResult result = await ((IRemoteFileSession)Tree()).ChangePermissionsAsync("/d", PermissionChange.Exact(Oct("600")), Recursive, null, Token);

		Assert.AreEqual(4, result.Changed);
	}

	[TestMethod]
	[DataRow(RemoteFailureReason.NotFound)]
	[DataRow(RemoteFailureReason.PermissionDenied)]
	[DataRow(RemoteFailureReason.AlreadyExists)]
	[DataRow(RemoteFailureReason.NotAFile)]
	[DataRow(RemoteFailureReason.NotADirectory)]
	[DataRow(RemoteFailureReason.Conflict)]
	[DataRow(RemoteFailureReason.FolderTooLarge)]
	[DataRow(RemoteFailureReason.InsufficientStorage)]
	[DataRow(RemoteFailureReason.Failure)]
	public async Task A_refusal_of_one_item_for_any_reason_that_belongs_to_the_item_is_its_failure_and_the_walk_goes_on(RemoteFailureReason reason)
	{
		FakeRemoteSession remote = Tree().AddFile("/d/b", 3, mode: Oct("644"));
		RemoteFileException refused = Refusal(reason, "/d/b");
		remote.Script = (operation, path) =>
		{
			if (operation is "chmod" && path is "/d/b")
				throw refused;
		};

		PermissionChangeResult result = await RemotePermissionChanger.ChangeAsync(remote, "/d", PermissionChange.Exact(Oct("600")), Recursive, cancellationToken: Token);

		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreSame(refused, result.Failures[0].Error);
		Assert.AreEqual(4, result.Changed, "the walk went on with the rest");
	}

	[TestMethod]
	public async Task The_path_is_used_in_its_normal_form()
	{
		FakeRemoteSession remote = Tree();

		_ = await RemotePermissionChanger.ChangeAsync(remote, "/d//", PermissionChange.Exact(Oct("600")), Recursive, cancellationToken: Token);

		Assert.AreEqual("stat /d", remote.Calls[0]);
		Assert.IsEmpty(remote.Calls.Where(static call => call.Contains("//", StringComparison.Ordinal)), string.Join(" | ", remote.Calls));
	}

	[TestMethod]
	public async Task A_source_is_not_asked_for_the_bits_of_a_named_item_that_the_server_reports_as_a_link()
	{
		FakeRemoteSession remote = Tree().AddLink("/current", "/d");
		remote.StatReportsLinks = true;
		ScriptedSource source = new(remote) { FindMode = static _ => Oct("755") };

		PermissionChangeResult result = await RemotePermissionChanger.ChangeAsync(remote, "/current", PermissionChange.Difference(Oct("755"), Oct("750")), source: source, cancellationToken: Token);

		Assert.IsEmpty(source.Asked, "a link has no bits of its own, and the bits that a listing gives for it are not those of what it points to");
		Assert.AreEqual(1, result.FailuresTotal);
		Assert.IsEmpty(Chmods(remote));
	}

	[TestMethod]
	public async Task A_change_of_read_write_and_execute_bits_alone_still_depends_on_the_special_bits_that_the_item_has()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddFile("/a.txt", 3);

		PermissionChangeResult result = await RemotePermissionChanger.ChangeAsync(remote, "/a.txt", PermissionChange.Of(0, Oct("777")), cancellationToken: Token);

		Assert.AreEqual(1, result.FailuresTotal, "the item may have setuid, setgid or sticky, which this change keeps, and which bits it has is not known");
		Assert.AreEqual(0, result.Changed);
		Assert.IsEmpty(Chmods(remote));
	}

	[TestMethod]
	public async Task A_walk_stops_between_two_items_when_it_is_canceled_though_the_server_does_not_look_at_the_token()
	{
		FakeRemoteSession remote = new FakeRemoteSession { IgnoreCancellation = true }
			.AddDirectory("/d", Oct("755"))
			.AddFile("/d/a", 1, mode: Oct("644"))
			.AddFile("/d/b", 1, mode: Oct("644"))
			.AddFile("/d/c", 1, mode: Oct("644"));
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
		remote.Script = (operation, _) =>
		{
			if (operation is "chmod")
				cancel.Cancel();
		};

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await RemotePermissionChanger.ChangeAsync(remote, "/d", PermissionChange.Exact(Oct("600")), Recursive, cancellationToken: cancel.Token));

		Assert.HasCount(1, Chmods(remote), "the walk looked at the token before the next item");
		Assert.AreEqual(Oct("755"), remote.ModeOf("/d"));
	}

	[TestMethod]
	public async Task A_walk_does_not_change_the_folder_after_a_cancel_that_came_with_its_last_item()
	{
		FakeRemoteSession remote = new FakeRemoteSession { IgnoreCancellation = true }
			.AddDirectory("/d", Oct("755"))
			.AddFile("/d/a", 1, mode: Oct("644"));
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
		remote.Script = (operation, _) =>
		{
			if (operation is "chmod")
				cancel.Cancel();
		};

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await RemotePermissionChanger.ChangeAsync(remote, "/d", PermissionChange.Exact(Oct("600")), Recursive, cancellationToken: cancel.Token));

		CollectionAssert.AreEqual(new[] { "chmod /d/a" }, Chmods(remote));
		Assert.AreEqual(Oct("755"), remote.ModeOf("/d"), "a walk that was told to stop does not go on with the folder");
	}

	[TestMethod]
	public async Task A_folder_that_stays_unreadable_after_it_was_changed_is_changed_once_and_is_one_failure()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddDirectory("/d", 0).AddFile("/d/f", 3, mode: Oct("600"));
		int listings = 0;
		remote.Script = (operation, path) =>
		{
			if (operation is not "list")
				return;

			// A walk that asks again and again is stopped here, so that a test does not run for as long as the walk does.
			if (++listings > 3)
				throw new InvalidOperationException("The walk asked for the same folder again and again.");

			throw Refusal(RemoteFailureReason.PermissionDenied, path);
		};

		PermissionChangeResult result = await RemotePermissionChanger.ChangeAsync(remote, "/d", PermissionChange.Of(Oct("700"), 0), Recursive, cancellationToken: Token);

		Assert.AreEqual(1, result.Changed, "the folder, once, to be read");
		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual("/d", result.Failures[0].Path);
		CollectionAssert.AreEqual(new[] { "stat /d", "list /d", "chmod /d", "list /d" }, remote.Calls.ToArray());
	}

	[TestMethod]
	public async Task A_folder_that_cannot_be_read_and_cannot_be_changed_is_one_failure_with_the_cause_of_the_change()
	{
		FakeRemoteSession remote = new FakeRemoteSession().AddDirectory("/d", 0);
		RemoteFileException unchangeable = Refusal(RemoteFailureReason.Failure, "/d");
		remote.Script = (operation, path) =>
		{
			if (operation is "list")
				throw Refusal(RemoteFailureReason.PermissionDenied, path);

			if (operation is "chmod")
				throw unchangeable;
		};

		PermissionChangeResult result = await RemotePermissionChanger.ChangeAsync(remote, "/d", PermissionChange.Of(Oct("700"), 0), Recursive, cancellationToken: Token);

		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreSame(unchangeable, result.Failures[0].Error, "what went wrong is the change that was tried, not the listing that made it necessary");
		Assert.AreEqual("/d", result.Failures[0].Path);
		Assert.AreEqual(0, result.Changed);
	}

	[TestMethod]
	public async Task A_folder_that_is_not_among_the_targets_is_not_changed_to_be_read_and_is_one_failure()
	{
		FakeRemoteSession remote = new FakeRemoteSession()
			.AddDirectory("/d", Oct("755"))
			.AddDirectory("/d/locked", 0)
			.AddFile("/d/locked/x", 3, mode: Oct("600"))
			.AddFile("/d/f", 3, mode: Oct("644"));
		remote.Script = (operation, path) =>
		{
			if (operation is "list" && path is "/d/locked")
				throw Refusal(RemoteFailureReason.PermissionDenied, path);
		};

		PermissionChangeResult result = await RemotePermissionChanger.ChangeAsync(
			remote,
			"/d",
			PermissionChange.Of(Oct("700"), 0),
			new PermissionChangeOptions { Recursive = true, Targets = PermissionTargets.Files },
			cancellationToken: Token);

		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual("/d/locked", result.Failures[0].Path);
		Assert.AreEqual(0, remote.ModeOf("/d/locked"), "a folder that is not among the targets is not changed, not even to be read");
		Assert.AreEqual(Oct("744"), remote.ModeOf("/d/f"));
		Assert.IsEmpty(Chmods(remote).Where(static call => call.Contains("locked", StringComparison.Ordinal)));
	}

	[TestMethod]
	public async Task A_folder_whose_listing_fails_after_some_entries_is_one_failure_and_is_not_changed_to_be_read()
	{
		FakeRemoteSession remote = Tree();
		ScriptedSource source = new(remote) { ListFailureAfterFirstEntry = static path => path is "/d" ? new RemoteFileException(RemoteFailureReason.PermissionDenied, "No more.", path) : null };

		PermissionChangeResult result = await RemotePermissionChanger.ChangeAsync(remote, "/d", PermissionChange.Exact(Oct("700")), Recursive, source: source, cancellationToken: Token);

		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual("/d", result.Failures[0].Path);
		Assert.AreEqual(Oct("755"), remote.ModeOf("/d"), "the folder was read, in part: changing it would not have helped, and it is counted as failed already");
		CollectionAssert.AreEqual(new[] { "chmod /d/sub/g", "chmod /d/sub" }, Chmods(remote), "the folder that was listed before the failure is done; the one that failed is not changed");
		Assert.AreEqual(2, result.Changed);
	}

	[TestMethod]
	public async Task A_folder_that_cannot_be_listed_for_another_reason_is_one_failure_and_is_not_changed_after_all()
	{
		FakeRemoteSession remote = Tree();
		ScriptedSource source = new(remote) { ListFailure = static path => path is "/d/sub" ? new RemoteFileException(RemoteFailureReason.NotFound, "Gone.", path) : null };

		PermissionChangeResult result = await RemotePermissionChanger.ChangeAsync(remote, "/d", PermissionChange.Exact(Oct("700")), Recursive, source: source, cancellationToken: Token);

		Assert.AreEqual(1, result.FailuresTotal);
		Assert.AreEqual("/d/sub", result.Failures[0].Path);
		Assert.AreEqual(Oct("755"), remote.ModeOf("/d/sub"));
		CollectionAssert.AreEqual(new[] { "chmod /d/f", "chmod /d" }, Chmods(remote), "the folder that failed is counted once, as the failure, and not changed as well");
		Assert.AreEqual(2, result.Changed);
	}

	/// <summary>A source over the server in memory that gives what the test says, and records what it was asked.</summary>
	private sealed class ScriptedSource(FakeRemoteSession session) : IPermissionWalkSource
	{
		public List<string> Asked { get; } = [];

		public Func<string, int?> FindMode { get; init; } = static _ => null;

		public Func<RemoteEntry, RemoteEntry> List { get; init; } = static entry => entry;

		public Func<string, Exception?> ListFailure { get; init; } = static _ => null;

		/// <summary>A failure after the first entry of the listing was given: a listing that breaks off.</summary>
		public Func<string, Exception?> ListFailureAfterFirstEntry { get; init; } = static _ => null;

		public Task<int?> FindModeAsync(string path, CancellationToken cancellationToken)
		{
			Asked.Add("find bits of " + path);

			return Task.FromResult(FindMode(path));
		}

		public async IAsyncEnumerable<RemoteEntry> ListAsync(string path, [EnumeratorCancellation] CancellationToken cancellationToken)
		{
			Asked.Add("list " + path);

			if (ListFailure(path) is { } failure)
				throw failure;

			await foreach (RemoteEntry entry in session.ListAsync(path, cancellationToken))
			{
				yield return List(entry);

				if (ListFailureAfterFirstEntry(path) is { } late)
					throw late;
			}
		}
	}

	private sealed class Reports : IProgress<PermissionChangeProgress>
	{
		public List<PermissionChangeProgress> Items { get; } = [];

		public void Report(PermissionChangeProgress value)
			=> Items.Add(value);
	}

	/// <summary>A clock that only moves when the test says so: a tick is a millisecond.</summary>
	private sealed class ManualClock : TimeProvider
	{
		private long _now;

		public override long TimestampFrequency
			=> 1000;

		public override long GetTimestamp()
			=> Interlocked.Read(ref _now);

		public void Advance(TimeSpan by)
			=> Interlocked.Add(ref _now, (long)by.TotalMilliseconds);
	}
}
