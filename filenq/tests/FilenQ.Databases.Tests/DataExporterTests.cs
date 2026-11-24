// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Databases.Export;
using FilenQ.Sql.PostgreSql;
using Microsoft.Extensions.Logging;

namespace FilenQ.Databases.Tests;

/// <summary>
/// The exporter of a window: one export at a time, what a pane is told while it runs and when it is over, what happens to it when the connection goes away, and that a handler of the pane can do
/// what a pane does without stopping the logic. Sources hang and fail exactly when a test says so; nothing here waits for a time to pass except where the test is about time.
/// </summary>
[TestClass]
public sealed class DataExporterTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	[DataRow("select * from t", true)]
	[DataRow("select * from t;", true)]
	[DataRow("-- first\nselect ';'", true)]
	[DataRow("update t set a = 1 returning a", true)]
	[DataRow("select 1; select 2", false)]
	[DataRow("begin; select 1", false)]
	[DataRow("-- nothing", false)]
	[DataRow(";", false)]
	[DataRow("", false)]
	[DataRow("  ", false)]
	[DataRow("select '\0'", false)]
	[DataRow(null, false)]
	public void The_result_of_exactly_one_statement_can_be_exported(string? sql, bool expected)
		=> Assert.AreEqual(expected, DataExporter.CanExportStatement(sql));

	[TestMethod]
	public void A_new_exporter_is_idle_and_has_no_connection()
	{
		using DataExporter exporter = new();

		Assert.AreEqual(ExportState.Idle, exporter.Snapshot.State);
		Assert.IsFalse(exporter.Snapshot.Attached);
		Assert.AreEqual(0, exporter.Snapshot.Revision);
		Assert.IsNull(exporter.Snapshot.Result);
	}

	[TestMethod]
	public void A_connection_is_attached_and_detached_and_every_change_is_told_with_a_higher_revision()
	{
		using DataExporter exporter = new();
		Events events = new(exporter);
		FakeExporter first = new();
		FakeExporter second = new();

		exporter.Attach(first);

		Assert.IsTrue(exporter.Snapshot.Attached);
		Assert.AreEqual(1, exporter.Snapshot.Revision);
		Assert.HasCount(1, events.All);

		exporter.Attach(first);

		Assert.AreEqual(1, exporter.Snapshot.Revision, "the connection that is attached is not attached again");
		Assert.HasCount(1, events.All);

		exporter.Attach(second);

		Assert.AreEqual(2, exporter.Snapshot.Revision);
		Assert.IsTrue(exporter.Snapshot.Attached);

		exporter.Detach();

		Assert.IsFalse(exporter.Snapshot.Attached);
		Assert.AreEqual(3, exporter.Snapshot.Revision);

		exporter.Detach();

		Assert.AreEqual(3, exporter.Snapshot.Revision, "nothing is detached twice");
		Assert.HasCount(3, events.All);
		CollectionAssert.AreEqual(new long[] { 1, 2, 3 }, events.All.Select(static snapshot => snapshot.Revision).ToArray());
		Assert.AreEqual(exporter.Snapshot, events.All[^1], "what is told is what the exporter holds");
	}

	[TestMethod]
	public async Task Without_a_connection_the_export_is_not_started_the_result_says_so_and_the_state_does_not_change()
	{
		using ExportFolder folder = new();
		CapturingLogger log = new();
		using DataExporter exporter = new(log);
		Events events = new(exporter);

		ExportResult table = await exporter.ExportTableAsync("public", "orders", new ExportRequest(folder.File("a.csv")), Token);
		ExportResult statement = await exporter.ExportStatementAsync("select 1", new ExportRequest(folder.File("b.csv")), Token);

		foreach (ExportResult result in new[] { table, statement })
		{
			Assert.AreEqual(ExportOutcome.Rejected, result.Outcome);
			Assert.AreEqual(ExportFailureKind.NotConnected, result.Failure!.Kind);
			Assert.IsFalse(result.HasFile);
		}

		Assert.IsEmpty(events.All);
		Assert.AreEqual(0, exporter.Snapshot.Revision);
		Assert.IsEmpty(folder.Names());
		Assert.HasCount(2, log.Entries);
		Assert.IsTrue(log.Entries.All(static entry => entry is { Level: LogLevel.Warning, EventId: 526, Text: "An export was asked for and not started: NotConnected." }));
	}

	[TestMethod]
	public async Task An_export_that_starts_is_logged_by_what_it_exports_and_by_nothing_that_names_it()
	{
		using ExportFolder folder = new();
		CapturingLogger log = new();
		using DataExporter exporter = new(log);

		exporter.Attach(new FakeExporter([ExportColumns.Text("secret_column")], ["secret-value"]));

		_ = await exporter.ExportTableAsync("secret_schema", "secret_table", new ExportRequest(folder.File("secret-table.csv")), Token);
		_ = await exporter.ExportStatementAsync("select 'secret-statement'", new ExportRequest(folder.File("secret-statement.csv")), Token);

		Assert.IsTrue(log.Entries.Any(static entry => entry is { Level: LogLevel.Information, EventId: 521, Text: "An export of a Table started." }));
		Assert.IsTrue(log.Entries.Any(static entry => entry is { Level: LogLevel.Information, EventId: 521, Text: "An export of a Statement started." }));

		foreach (string word in new[] { "secret", folder.Path })
			Assert.DoesNotContain(word, log.AllText, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task A_table_is_exported_and_the_state_goes_from_running_to_finished_with_the_result_in_it()
	{
		using ExportFolder folder = new();
		using DataExporter exporter = new();
		Events events = new(exporter);
		FakeExporter source = new(ExportColumns.Of("a"), ["1"], ["2"]);
		ExportRequest request = new(folder.File("out.csv"));

		exporter.Attach(source);

		ExportResult result = await exporter.ExportTableAsync("sales", "orders", request, Token);

		Assert.AreEqual(ExportOutcome.Completed, result.Outcome);
		Assert.AreEqual(2, result.Rows);
		Assert.AreEqual("a\r\n1\r\n2\r\n", ExportedFile.Text(request.Path));

		ExportSnapshot[] seen = events.All;

		Assert.HasCount(3, seen, "attached, running, finished");
		Assert.AreEqual(ExportState.Running, seen[1].State);
		Assert.IsTrue(seen[1].Attached);
		Assert.AreEqual(new ExportSource(ExportSourceKind.Table, "sales", "orders"), seen[1].Source);
		Assert.AreEqual(request.Path, seen[1].Path);
		Assert.AreEqual(0, seen[1].Rows);
		Assert.IsNull(seen[1].Result);

		Assert.AreEqual(ExportState.Finished, seen[2].State);
		Assert.AreEqual(result, seen[2].Result);
		Assert.AreEqual(2, seen[2].Rows);
		Assert.AreEqual(result.Bytes, seen[2].Bytes);
		Assert.AreEqual(result.Elapsed, seen[2].Elapsed);
		Assert.AreEqual(new ExportSource(ExportSourceKind.Table, "sales", "orders"), seen[2].Source);
		Assert.AreEqual(request.Path, seen[2].Path);
		Assert.AreEqual(exporter.Snapshot, seen[2]);
		Assert.IsTrue(seen.Zip(seen.Skip(1)).All(static pair => pair.Second.Revision > pair.First.Revision));
	}

	[TestMethod]
	public async Task A_statement_is_exported_the_same_way_and_its_text_is_not_kept_in_the_state()
	{
		using ExportFolder folder = new();
		using DataExporter exporter = new();
		FakeExporter source = new(ExportColumns.Of("a"), ["1"]);

		exporter.Attach(source);

		ExportResult result = await exporter.ExportStatementAsync("select 'secret statement text'", new ExportRequest(folder.File("out.csv")), Token);

		Assert.AreEqual(ExportOutcome.Completed, result.Outcome);
		Assert.AreEqual(new ExportSource(ExportSourceKind.Statement), exporter.Snapshot.Source);
		Assert.AreEqual("select 'secret statement text'", source.Calls.Single().Sql);
		Assert.DoesNotContain("secret", exporter.Snapshot.ToString(), StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task A_failed_export_is_a_finished_one_with_the_failure_in_the_state()
	{
		using ExportFolder folder = new();
		using DataExporter exporter = new();
		FakeExporter source = new(ExportColumns.Of("a"), ["1"], ["2"], ["3"]);

		source.BeforeRow = (index, _) => index is 2 ? throw new PostgreSqlException(PostgreSqlFailureReason.ServerError, "boom", "XX000") : Task.CompletedTask;
		exporter.Attach(source);

		ExportResult result = await exporter.ExportTableAsync("public", "orders", new ExportRequest(folder.File("out.csv")), Token);

		ExportSnapshot snapshot = exporter.Snapshot;

		Assert.AreEqual(ExportOutcome.Failed, result.Outcome);
		Assert.AreEqual(ExportState.Finished, snapshot.State);
		Assert.AreEqual(result, snapshot.Result);
		Assert.AreEqual(2, snapshot.Rows);
		Assert.AreEqual(ExportFailureKind.SourceFailed, snapshot.Result!.Failure!.Kind);
		Assert.IsEmpty(folder.Names());
	}

	[TestMethod]
	public async Task A_result_stays_until_the_next_export_starts_and_the_pane_may_dismiss_it()
	{
		using ExportFolder folder = new();
		using DataExporter exporter = new();
		Events events = new(exporter);

		exporter.Attach(new FakeExporter(ExportColumns.Of("a"), ["1"]));

		_ = await exporter.ExportTableAsync("public", "orders", new ExportRequest(folder.File("a.csv")), Token);

		Assert.AreEqual(ExportState.Finished, exporter.Snapshot.State);

		int before = events.All.Length;
		long revision = exporter.Snapshot.Revision;

		exporter.Dismiss();

		Assert.AreEqual(ExportState.Idle, exporter.Snapshot.State);
		Assert.IsTrue(exporter.Snapshot.Attached, "the connection is still there");
		Assert.IsNull(exporter.Snapshot.Result);
		Assert.IsNull(exporter.Snapshot.Source);
		Assert.IsNull(exporter.Snapshot.Path);
		Assert.AreEqual(0, exporter.Snapshot.Rows);
		Assert.AreEqual(revision + 1, exporter.Snapshot.Revision);
		Assert.AreEqual(before + 1, events.All.Length);

		exporter.Dismiss();

		Assert.AreEqual(revision + 1, exporter.Snapshot.Revision, "there is nothing to dismiss");
		Assert.AreEqual(before + 1, events.All.Length);

		_ = await exporter.ExportTableAsync("public", "orders", new ExportRequest(folder.File("b.csv")), Token);
		_ = await exporter.ExportTableAsync("public", "orders", new ExportRequest(folder.File("c.csv")) { Overwrite = true }, Token);

		Assert.AreEqual(folder.File("c.csv"), exporter.Snapshot.Path, "the result of the last export replaces the one before");
	}

	[TestMethod]
	public async Task A_new_export_starts_from_nothing_and_does_not_show_the_result_of_the_one_before()
	{
		using ExportFolder folder = new();
		using DataExporter exporter = new();
		Events events = new(exporter);

		exporter.Attach(new FakeExporter(ExportColumns.Of("a"), ["1"], ["2"], ["3"]));

		_ = await exporter.ExportTableAsync("public", "orders", new ExportRequest(folder.File("a.csv")), Token);
		_ = await exporter.ExportTableAsync("public", "orders", new ExportRequest(folder.File("b.csv")), Token);

		ExportSnapshot second = events.All.Where(static snapshot => snapshot.State is ExportState.Running).ElementAt(1);

		Assert.IsNull(second.Result);
		Assert.AreEqual(0, second.Rows);
		Assert.AreEqual(0, second.Bytes);
		Assert.AreEqual(TimeSpan.Zero, second.Elapsed);
	}

	[TestMethod]
	public async Task Dismissing_does_nothing_while_an_export_runs()
	{
		using ExportFolder folder = new();
		using DataExporter exporter = new();
		using HeldSource held = new();

		exporter.Attach(held.Source);

		Task<ExportResult> running = exporter.ExportTableAsync("public", "orders", new ExportRequest(folder.File("a.csv")), Token);

		await held.Entered;

		long revision = exporter.Snapshot.Revision;

		exporter.Dismiss();

		Assert.AreEqual(ExportState.Running, exporter.Snapshot.State);
		Assert.AreEqual(revision, exporter.Snapshot.Revision);

		held.Release();

		Assert.AreEqual(ExportOutcome.Completed, (await running).Outcome);
	}

	[TestMethod]
	public async Task Only_one_export_runs_at_a_time_and_the_next_is_told_that_one_runs_without_disturbing_it()
	{
		using ExportFolder folder = new();
		using DataExporter exporter = new();
		using HeldSource held = new();

		exporter.Attach(held.Source);

		Task<ExportResult> first = exporter.ExportTableAsync("public", "orders", new ExportRequest(folder.File("first.csv")), Token);

		await held.Entered;

		long revision = exporter.Snapshot.Revision;

		ExportResult second = await exporter.ExportStatementAsync("select 1", new ExportRequest(folder.File("second.csv")), Token);
		ExportResult third = await exporter.ExportTableAsync("public", "other", new ExportRequest(folder.File("third.csv")), Token);

		Assert.AreEqual(ExportOutcome.Rejected, second.Outcome);
		Assert.AreEqual(ExportFailureKind.Busy, second.Failure!.Kind);
		Assert.AreEqual(ExportFailureKind.Busy, third.Failure!.Kind);
		Assert.AreEqual(revision, exporter.Snapshot.Revision, "a request that was refused does not change what is shown");
		Assert.AreEqual(folder.File("first.csv"), exporter.Snapshot.Path);
		Assert.HasCount(1, held.Source.Calls);

		held.Release();

		Assert.AreEqual(ExportOutcome.Completed, (await first).Outcome);

		ExportResult after = await exporter.ExportTableAsync("public", "orders", new ExportRequest(folder.File("after.csv")), Token);

		Assert.AreEqual(ExportOutcome.Completed, after.Outcome, "when the export is over the next may start");
		Assert.IsEmpty(folder.Parts());
		CollectionAssert.AreEqual(new[] { "after.csv", "first.csv" }, folder.Names());
	}

	[TestMethod]
	public async Task The_person_stops_an_export_and_no_file_is_kept_and_the_state_says_it_was_canceled()
	{
		using ExportFolder folder = new();
		using DataExporter exporter = new();
		using HeldSource held = new();
		Events events = new(exporter);

		exporter.Attach(held.Source);

		Task<ExportResult> running = exporter.ExportTableAsync("public", "orders", new ExportRequest(folder.File("out.csv")), Token);

		await held.Entered;

		exporter.Cancel();

		ExportResult result = await running;

		Assert.AreEqual(ExportOutcome.Canceled, result.Outcome);
		Assert.IsNull(result.Failure);
		Assert.AreEqual(ExportState.Finished, exporter.Snapshot.State);
		Assert.AreEqual(ExportOutcome.Canceled, exporter.Snapshot.Result!.Outcome);
		Assert.IsEmpty(folder.Names());

		int count = events.All.Length;

		exporter.Cancel();

		Assert.AreEqual(count, events.All.Length, "stopping what does not run does nothing");
		Assert.AreEqual(ExportState.Finished, exporter.Snapshot.State);
	}

	[TestMethod]
	public async Task The_token_of_the_caller_stops_an_export_as_well()
	{
		using ExportFolder folder = new();
		using DataExporter exporter = new();
		using HeldSource held = new();
		using CancellationTokenSource stop = new();

		exporter.Attach(held.Source);

		Task<ExportResult> running = exporter.ExportStatementAsync("select 1", new ExportRequest(folder.File("out.csv")), stop.Token);

		await held.Entered;
		await stop.CancelAsync();

		ExportResult result = await running;

		Assert.AreEqual(ExportOutcome.Canceled, result.Outcome);
		Assert.IsEmpty(folder.Names());
	}

	[TestMethod]
	public async Task A_connection_that_goes_away_while_an_export_runs_stops_it_and_it_is_told_as_that_and_not_as_a_cancellation()
	{
		using ExportFolder folder = new();
		using DataExporter exporter = new();
		using HeldSource held = new();

		exporter.Attach(held.Source);

		Task<ExportResult> running = exporter.ExportTableAsync("public", "orders", new ExportRequest(folder.File("out.csv")), Token);

		await held.Entered;

		exporter.Detach();

		ExportResult result = await running;

		Assert.AreEqual(ExportOutcome.Failed, result.Outcome);
		Assert.AreEqual(ExportFailureKind.ConnectionEnded, result.Failure!.Kind);
		Assert.AreEqual(ExportState.Finished, exporter.Snapshot.State);
		Assert.IsFalse(exporter.Snapshot.Attached);
		Assert.AreEqual(result, exporter.Snapshot.Result);
		Assert.IsEmpty(folder.Names());
	}

	[TestMethod]
	public async Task Another_connection_stops_an_export_that_runs_through_the_old_one_and_the_same_connection_does_not()
	{
		using ExportFolder folder = new();
		using DataExporter exporter = new();
		using HeldSource held = new();

		exporter.Attach(held.Source);

		Task<ExportResult> running = exporter.ExportTableAsync("public", "orders", new ExportRequest(folder.File("out.csv")), Token);

		await held.Entered;

		exporter.Attach(held.Source);

		Assert.AreEqual(ExportState.Running, exporter.Snapshot.State, "the connection that the export reads on is still the one that is attached");
		Assert.IsFalse(running.IsCompleted);

		exporter.Attach(new FakeExporter());

		ExportResult result = await running;

		Assert.AreEqual(ExportFailureKind.ConnectionEnded, result.Failure!.Kind);
		Assert.IsTrue(exporter.Snapshot.Attached, "another connection is attached");
		Assert.IsEmpty(folder.Names());
	}

	[TestMethod]
	public async Task A_person_who_presses_stop_after_the_connection_went_away_does_not_change_what_it_is_told_as()
	{
		using ExportFolder folder = new();
		using DataExporter exporter = new();
		using HeldSource held = new();

		exporter.Attach(held.Source);

		Task<ExportResult> running = exporter.ExportTableAsync("public", "orders", new ExportRequest(folder.File("out.csv")), Token);

		await held.Entered;

		exporter.Detach();
		exporter.Cancel();

		Assert.AreEqual(ExportFailureKind.ConnectionEnded, (await running).Failure!.Kind);
	}

	[TestMethod]
	public async Task After_a_connection_that_went_away_a_new_connection_may_export_again()
	{
		using ExportFolder folder = new();
		using DataExporter exporter = new();
		using HeldSource held = new();

		exporter.Attach(held.Source);

		Task<ExportResult> stopped = exporter.ExportTableAsync("public", "orders", new ExportRequest(folder.File("a.csv")), Token);

		await held.Entered;

		exporter.Detach();

		Assert.AreEqual(ExportFailureKind.ConnectionEnded, (await stopped).Failure!.Kind);

		exporter.Attach(new FakeExporter(ExportColumns.Of("a"), ["1"]));

		ExportResult again = await exporter.ExportTableAsync("public", "orders", new ExportRequest(folder.File("b.csv")), Token);

		Assert.AreEqual(ExportOutcome.Completed, again.Outcome, "the reason of the last stop does not stay");

		// ... and a person who stops the next export is not told that the connection went away.
		using HeldSource second = new();

		exporter.Attach(second.Source);

		Task<ExportResult> running = exporter.ExportTableAsync("public", "orders", new ExportRequest(folder.File("c.csv")), Token);

		await second.Entered;

		exporter.Cancel();

		ExportResult canceled = await running;

		Assert.AreEqual(ExportOutcome.Canceled, canceled.Outcome);
		Assert.IsNull(canceled.Failure);
	}

	[TestMethod]
	public async Task Closing_the_exporter_stops_the_export_that_runs_and_nothing_is_raised_afterwards()
	{
		using ExportFolder folder = new();
		DataExporter exporter = new();
		using HeldSource held = new();
		Events events = new(exporter);

		exporter.Attach(held.Source);

		Task<ExportResult> running = exporter.ExportTableAsync("public", "orders", new ExportRequest(folder.File("out.csv")), Token);

		await held.Entered;

		int before = events.All.Length;
		long revisionBefore = exporter.Snapshot.Revision;

		exporter.Dispose();

		ExportResult result = await running;

		Assert.AreEqual(ExportOutcome.Canceled, result.Outcome, "the caller of the export gets an answer");
		Assert.AreEqual(before, events.All.Length, "and the pane that is gone gets nothing");
		Assert.AreEqual(ExportState.Disposed, exporter.Snapshot.State);
		Assert.IsGreaterThan(revisionBefore, exporter.Snapshot.Revision, "the state that says disposed is a newer one than the last that was told");
		Assert.IsEmpty(folder.Names());

		long revisionDisposed = exporter.Snapshot.Revision;

		exporter.Dispose();
		exporter.Attach(new FakeExporter());
		exporter.Detach();
		exporter.Cancel();
		exporter.Dismiss();

		Assert.AreEqual(before, events.All.Length);
		Assert.AreEqual(ExportState.Disposed, exporter.Snapshot.State);
		Assert.AreEqual(revisionDisposed, exporter.Snapshot.Revision, "closing it again, and everything else after that, changes nothing");

		_ = await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => exporter.ExportTableAsync("public", "orders", new ExportRequest(folder.File("late.csv")), Token));
		_ = await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => exporter.ExportStatementAsync("select 1", new ExportRequest(folder.File("late.csv")), Token));
	}

	[TestMethod]
	public async Task Progress_reaches_the_state_while_the_export_runs_and_the_pane_is_told()
	{
		using ExportFolder folder = new();
		using DataExporter exporter = new();
		Events events = new(exporter);
		FakeExporter source = new() { Columns = ExportColumns.Of("a") };

		source.Generate = (25, index => [$"row {index}"]);
		source.BeforeRow = async (_, token) => await Task.Delay(40, token);
		exporter.Attach(source);

		ExportResult result = await exporter.ExportTableAsync("public", "orders", new ExportRequest(folder.File("out.csv")), Token);

		ExportSnapshot[] running = [.. events.All.Where(static snapshot => snapshot.State is ExportState.Running)];

		Assert.IsGreaterThanOrEqualTo(3, running.Length, "the start and at least two reports of progress");
		Assert.IsTrue(running.Skip(1).All(static snapshot => snapshot.Rows > 0 && snapshot.Bytes > 0 && snapshot.Elapsed > TimeSpan.Zero && snapshot.Elapsed < TimeSpan.FromMinutes(1)), "a report has what was written and how long it took, counted from the start of this export");
		Assert.IsTrue(running.Zip(running.Skip(1)).All(static pair => pair.Second.Rows >= pair.First.Rows && pair.Second.Bytes >= pair.First.Bytes && pair.Second.Revision > pair.First.Revision));
		Assert.IsLessThanOrEqualTo(result.Rows, running[^1].Rows);
		Assert.AreEqual(25, result.Rows);
		Assert.AreEqual(ExportState.Finished, events.All[^1].State);
	}

	[TestMethod]
	public async Task A_handler_that_throws_does_not_keep_the_others_from_being_told_and_is_logged_by_its_type()
	{
		using ExportFolder folder = new();
		CapturingLogger log = new();
		using DataExporter exporter = new(log);
		Events events = new(exporter);

		exporter.Changed += static (_, _) => throw new InvalidOperationException("secret detail of a window");
		exporter.Attach(new FakeExporter(ExportColumns.Of("a"), ["1"]));

		ExportResult result = await exporter.ExportTableAsync("public", "orders", new ExportRequest(folder.File("out.csv")), Token);

		Assert.AreEqual(ExportOutcome.Completed, result.Outcome);
		Assert.HasCount(3, events.All, "the handler that was added after the one that throws was told every time");
		Assert.DoesNotContain("secret", log.AllText, StringComparison.Ordinal);
		Assert.Contains("System.InvalidOperationException", log.AllText, StringComparison.Ordinal);
		Assert.IsTrue(log.Entries.Any(static entry => entry is { Level: LogLevel.Error, EventId: 525 }));
	}

	[TestMethod]
	public async Task A_handler_may_use_the_exporter_from_inside_the_event_without_waiting_for_a_lock_that_is_held_for_it()
	{
		using ExportFolder folder = new();
		using DataExporter exporter = new();
		List<string> seen = [];
		Task<ExportResult>? nested = null;

		exporter.Changed += (_, args) =>
		{
			// What a pane does when it is told: reads the state, stops, dismisses, and asks for another export.
			seen.Add($"{args.Snapshot.State}/{exporter.Snapshot.State}");
			exporter.Cancel();
			exporter.Dismiss();

			if (args.Snapshot.State is ExportState.Running)
				nested = exporter.ExportTableAsync("public", "orders", new ExportRequest(folder.File("nested.csv")), Token);
		};

		exporter.Attach(new FakeExporter(ExportColumns.Of("a"), ["1"]));

		Task<ExportResult> outer = exporter.ExportTableAsync("public", "orders", new ExportRequest(folder.File("outer.csv")), Token);

		ExportResult result = await outer.WaitAsync(TimeSpan.FromSeconds(30), Token);

		Assert.IsNotNull(nested);
		Assert.AreEqual(ExportFailureKind.Busy, (await nested.WaitAsync(TimeSpan.FromSeconds(30), Token)).Failure!.Kind, "the export that runs is the outer one");

		// The handler cancelled the export that it was told had started, which is what it asked for.
		Assert.AreEqual(ExportOutcome.Canceled, result.Outcome);
		Assert.IsNotEmpty(seen);
	}

	[TestMethod]
	public async Task Many_callers_at_once_start_one_export_after_the_other_and_the_rest_are_told_that_one_runs()
	{
		using ExportFolder folder = new();
		using DataExporter exporter = new();
		FakeExporter source = new(ExportColumns.Of("a"), ["1"], ["2"]);
		int running = 0;
		int mostAtOnce = 0;

		source.BeforeServing = async token =>
		{
			int now = Interlocked.Increment(ref running);

			InterlockedMax(ref mostAtOnce, now);

			await Task.Delay(20, token);

			_ = Interlocked.Decrement(ref running);
		};

		exporter.Attach(source);

		Task<ExportResult>[] calls = [.. Enumerable.Range(0, 64).Select(index => Task.Run(() => index % 2 is 0
			? exporter.ExportTableAsync("public", "orders", new ExportRequest(folder.File($"out-{index}.csv")), Token)
			: exporter.ExportStatementAsync("select 1", new ExportRequest(folder.File($"out-{index}.csv")), Token), Token))];

		ExportResult[] results = await Task.WhenAll(calls);

		Assert.AreEqual(1, mostAtOnce, "never two at once");
		Assert.IsTrue(results.All(static result => result.Outcome is ExportOutcome.Completed or ExportOutcome.Rejected));
		Assert.IsTrue(results.Where(static result => result.Outcome is ExportOutcome.Rejected).All(static result => result.Failure!.Kind is ExportFailureKind.Busy));
		Assert.IsGreaterThanOrEqualTo(1, results.Count(static result => result.Outcome is ExportOutcome.Completed));
		Assert.AreEqual(results.Count(static result => result.Outcome is ExportOutcome.Completed), folder.Names().Length, "a file for each export that completed, and for no other");
		Assert.IsEmpty(folder.Parts());
		Assert.AreEqual(ExportState.Finished, exporter.Snapshot.State);
	}

	[TestMethod]
	public async Task A_name_that_cannot_be_a_name_or_a_missing_argument_is_a_mistake_of_the_caller()
	{
		using DataExporter exporter = new();
		ExportRequest request = new("/x/out.csv");
		string nul = "a\0b";

		_ = Assert.ThrowsExactly<ArgumentNullException>(() => exporter.ExportTableAsync(null!, "t", request));
		_ = Assert.ThrowsExactly<ArgumentNullException>(() => exporter.ExportTableAsync("s", null!, request));
		_ = Assert.ThrowsExactly<ArgumentNullException>(() => exporter.ExportStatementAsync(null!, request));
		_ = Assert.ThrowsExactly<ArgumentNullException>(() => exporter.Attach(null!));

		ArgumentException schema = Assert.ThrowsExactly<ArgumentException>(() => exporter.ExportTableAsync(string.Empty, "t", request));
		ArgumentException schemaWithNul = Assert.ThrowsExactly<ArgumentException>(() => exporter.ExportTableAsync(nul, "t", request));
		ArgumentException relation = Assert.ThrowsExactly<ArgumentException>(() => exporter.ExportTableAsync("s", string.Empty, request));
		ArgumentException relationWithNul = Assert.ThrowsExactly<ArgumentException>(() => exporter.ExportTableAsync("s", nul, request));

		Assert.AreEqual("schema", schema.ParamName);
		Assert.AreEqual("schema", schemaWithNul.ParamName);
		Assert.AreEqual("relation", relation.ParamName);
		Assert.AreEqual("relation", relationWithNul.ParamName);

		_ = await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => exporter.ExportTableAsync("s", "t", null!));
		_ = await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => exporter.ExportStatementAsync("select 1", null!));
		_ = await Assert.ThrowsExactlyAsync<ArgumentException>(() => exporter.ExportTableAsync("s", "t", new ExportRequest("   ")));
		_ = await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => exporter.ExportStatementAsync("select 1", new ExportRequest("/x/out.csv") { Limits = new ExportLimits { MaxBytes = 0 } }));
	}

	[TestMethod]
	public async Task A_request_that_is_a_mistake_is_refused_even_when_nothing_is_connected_and_changes_nothing()
	{
		using DataExporter exporter = new();
		Events events = new(exporter);

		_ = await Assert.ThrowsExactlyAsync<ArgumentException>(() => exporter.ExportTableAsync("s", "t", new ExportRequest(string.Empty)));

		Assert.IsEmpty(events.All);
		Assert.AreEqual(0, exporter.Snapshot.Revision);
	}

	private static void InterlockedMax(ref int target, int value)
	{
		int seen = Volatile.Read(ref target);

		while (value > seen)
		{
			int previous = Interlocked.CompareExchange(ref target, value, seen);

			if (previous == seen)
				return;

			seen = previous;
		}
	}

	/// <summary>The snapshots that an exporter announced, in the order in which they were announced.</summary>
	private sealed class Events
	{
		private readonly List<ExportSnapshot> _all = [];

		public Events(DataExporter exporter)
		{
			exporter.Changed += (_, args) =>
			{
				lock (_all)
					_all.Add(args.Snapshot);
			};
		}

		public ExportSnapshot[] All
		{
			get
			{
				lock (_all)
					return [.. _all];
			}
		}
	}

	/// <summary>A source that waits, when it is asked for rows, until a test lets it go; the test knows when it is waiting.</summary>
	private sealed class HeldSource : IDisposable
	{
		private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public HeldSource()
		{
			Source = new FakeExporter(ExportColumns.Of("a"), ["1"])
			{
				BeforeServing = async token =>
				{
					_entered.TrySetResult();
					await _released.Task.WaitAsync(token);
				},
			};
		}

		public FakeExporter Source { get; }

		public Task Entered => _entered.Task;

		public void Release()
			=> _released.TrySetResult();

		public void Dispose()
			=> Release();
	}
}
