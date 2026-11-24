// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Globalization;
using System.Text;
using FilenQ.Databases.Export;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Sql.PostgreSql;
using FilenQ.TestSupport;

namespace FilenQ.Databases.Tests;

/// <summary>
/// The export of a SQL window against a real PostgreSQL server with TLS: what the fake sources of <see cref="DataExporterTests"/> and <see cref="SqlWorkbenchExportsTests"/> say the exporter does beside a
/// window is what it does beside a session with a transaction, locks and a server that ends connections. Every effect is checked from outside with <c>psql</c> (see <see cref="ServerLook"/>) and in the file.
/// </summary>
[TestClass]
public sealed class ExportServerTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_real_table_is_exported_with_each_kind_of_value_as_the_server_writes_it()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		using ExportFolder folder = new();
		string schema = NewSchema();

		try
		{
			await window.SucceedAsync($"create schema {schema}", Token);
			await window.SucceedAsync(
				$"create table {schema}.kinds (id int primary key, big bigint, price numeric(12,2), note text, flag boolean, born date, seen timestamp, raw bytea, doc jsonb, key uuid, tags text[])",
				Token);
			await window.SucceedAsync(
				$$"""
				insert into {{schema}}.kinds values
				(1, 9223372036854775807, 1234567.89, 'plain', true, '2024-02-29', '2024-02-29 13:14:15.5', '\xdeadbeef', '{"a": [1, 2]}', '123e4567-e89b-12d3-a456-426614174000', '{a,"b c",NULL}'),
				(2, NULL, -0.50, 'with,comma', false, NULL, NULL, NULL, NULL, NULL, '{}'),
				(3, -5, 0, 'say "hi"', NULL, NULL, NULL, NULL, NULL, NULL, NULL),
				(4, NULL, NULL, 'line1' || chr(13) || chr(10) || 'line2', NULL, NULL, NULL, NULL, NULL, NULL, NULL),
				(5, NULL, NULL, '', NULL, NULL, NULL, NULL, NULL, NULL, NULL),
				(6, NULL, NULL, 'Příliš žluťoučký kůň 😀', NULL, NULL, NULL, NULL, NULL, NULL, NULL),
				(7, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL)
				""",
				Token);

			ExportRequest request = new(folder.File("kinds.csv"));
			ExportResult result = await window.Workbench.Exports.ExportTableAsync(schema, "kinds", request, Token);

			Assert.AreEqual(ExportOutcome.Completed, result.Outcome, result.Failure?.Message);
			Assert.AreEqual(7, result.Rows);
			Assert.AreEqual(0, result.GuardedCells, "no value of this table starts like a formula");
			Assert.AreEqual(new FileInfo(request.Path).Length, result.Bytes);

			string expected = string.Join(
				"\r\n",
				"id,big,price,note,flag,born,seen,raw,doc,key,tags",
				"1,9223372036854775807,1234567.89,plain,t,2024-02-29,2024-02-29 13:14:15.5,\\xdeadbeef,\"{\"\"a\"\": [1, 2]}\",123e4567-e89b-12d3-a456-426614174000,\"{a,\"\"b c\"\",NULL}\"",
				"2,,-0.50,\"with,comma\",f,,,,,,{}",
				"3,-5,0.00,\"say \"\"hi\"\"\",,,,,,,",
				"4,,,\"line1\r\nline2\",,,,,,,",
				"5,,,\"\",,,,,,,",
				"6,,,Příliš žluťoučký kůň 😀,,,,,,,",
				"7,,,,,,,,,,",
				string.Empty);

			Assert.AreEqual(expected, ExportedFile.Text(request.Path));
			Assert.IsEmpty(folder.Parts());
		}
		finally
		{
			await DropAsync(window, schema);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Text_that_a_spreadsheet_would_run_is_written_as_text_and_numbers_are_left_as_they_are()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		using ExportFolder folder = new();
		string schema = NewSchema();

		try
		{
			await window.SucceedAsync($"create schema {schema}", Token);
			await window.SucceedAsync($"create table {schema}.notes (id int primary key, body text, amount numeric, label varchar(20), kind char(3))", Token);
			await window.SucceedAsync(
				$"""
				insert into {schema}.notes values
				(1, '=HYPERLINK("http://example.test","x")', -5, '+1', '@a'),
				(2, 'plain', 5, '-x', ' x'),
				(3, chr(9) || 'Tab', -1.5, '=1', '=')
				""",
				Token);

			ExportRequest guarded = new(folder.File("guarded.csv"));
			ExportRequest plain = new(folder.File("plain.csv")) { Format = new CsvFormat { GuardFormulas = false } };

			ExportResult first = await window.Workbench.Exports.ExportTableAsync(schema, "notes", guarded, Token);
			ExportResult second = await window.Workbench.Exports.ExportTableAsync(schema, "notes", plain, Token);

			Assert.AreEqual(ExportOutcome.Completed, first.Outcome, first.Failure?.Message);
			Assert.AreEqual(7, first.GuardedCells);
			Assert.AreEqual(0, second.GuardedCells);

			Assert.AreEqual(
				string.Join(
					"\r\n",
					"id,body,amount,label,kind",
					"1,\"'=HYPERLINK(\"\"http://example.test\"\",\"\"x\"\")\",-5,'+1,'@a ",
					"2,plain,5,'-x, x ",
					"3,'\tTab,-1.5,'=1,'=  ",
					string.Empty),
				ExportedFile.Text(guarded.Path),
				"the guard is in the text columns; a negative number is a number");

			Assert.AreEqual(
				string.Join(
					"\r\n",
					"id,body,amount,label,kind",
					"1,\"=HYPERLINK(\"\"http://example.test\"\",\"\"x\"\")\",-5,+1,@a ",
					"2,plain,5,-x, x ",
					"3,\tTab,-1.5,=1,=  ",
					string.Empty),
				ExportedFile.Text(plain.Path));
		}
		finally
		{
			await DropAsync(window, schema);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_table_of_many_rows_is_exported_in_full_beside_the_window_and_never_as_a_statement_of_the_window()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		using ExportFolder folder = new();
		string schema = NewSchema();
		string marker = await window.MarkSessionAsync(Token);

		try
		{
			await window.SucceedAsync($"create schema {schema}", Token);
			await window.SucceedAsync($"create table {schema}.big (id int primary key, label text)", Token);
			await window.SucceedAsync($"insert into {schema}.big select g, 'item ' || g from generate_series(1, 200000) g", Token);

			ExportRequest request = new(folder.File("big.csv"));
			Task<ExportResult> running = window.Workbench.Exports.ExportTableAsync(schema, "big", request, Token);

			// The window goes on with its own session while the rows are read on another.
			SqlRun other = await window.SucceedAsync("select 1", Token);

			Assert.AreEqual(SqlRunOutcome.Succeeded, other.Outcome);

			ExportResult result = await running;

			Assert.AreEqual(ExportOutcome.Completed, result.Outcome, result.Failure?.Message);
			Assert.AreEqual(200_000, result.Rows);

			long expectedBytes = "id,label\r\n".Length;
			long number = 0;
			string? header = null;

			foreach (string line in System.IO.File.ReadLines(request.Path))
			{
				if (header is null)
				{
					header = line;

					continue;
				}

				number++;

				Assert.AreEqual($"{number},item {number}", line);

				expectedBytes += line.Length + 2;
			}

			Assert.AreEqual("id,label", header);
			Assert.AreEqual(200_000, number, "a row of the table is a line of the file, and the order is the order of the key");
			Assert.AreEqual(expectedBytes, new FileInfo(request.Path).Length);
			Assert.AreEqual(expectedBytes, result.Bytes);

			string lastQuery = (await window.Pg.RunPsqlAsync($"select query from pg_stat_activity where application_name = '{marker}'")).Trim();

			Assert.StartsWith("select 1", lastQuery, StringComparison.Ordinal, "the last thing that the session of the window did is what the window sent");
			Assert.AreEqual(1, await ServerLook.CountSessionsAsync(window.Pg, marker, "idle"));
		}
		finally
		{
			await DropAsync(window, schema);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_statement_is_run_again_for_the_export_in_a_read_only_transaction_and_nothing_it_would_write_is_written()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		using ExportFolder folder = new();
		string schema = NewSchema();

		try
		{
			await window.SucceedAsync($"create schema {schema}", Token);
			await window.SucceedAsync($"create table {schema}.items (id int primary key)", Token);
			await window.SucceedAsync($"insert into {schema}.items values (1), (2)", Token);

			ExportRequest readOnly = new(folder.File("read-only.csv"));
			ExportResult shown = await window.Workbench.Exports.ExportStatementAsync("show transaction_read_only", readOnly, Token);

			Assert.AreEqual(ExportOutcome.Completed, shown.Outcome, shown.Failure?.Message);
			Assert.AreEqual("transaction_read_only\r\non\r\n", ExportedFile.Text(readOnly.Path), "the rows of an export are read in a transaction that cannot write");

			ExportRequest write = new(folder.File("write.csv"));
			ExportResult refused = await window.Workbench.Exports.ExportStatementAsync($"insert into {schema}.items values (3) returning id", write, Token);

			Assert.AreEqual(ExportOutcome.Failed, refused.Outcome);
			Assert.AreEqual(ExportFailureKind.SourceFailed, refused.Failure!.Kind);
			Assert.Contains("SQLSTATE 25006", refused.Failure.Message, StringComparison.Ordinal);
			Assert.AreEqual("2", await ServerLook.CountRowsAsync(window.Pg, $"{schema}.items"), "what the statement would have written was not written");
			CollectionAssert.AreEqual(new[] { "read-only.csv" }, folder.Names());

			ExportRequest several = new(folder.File("several.csv"));
			ExportResult refusedSeveral = await window.Workbench.Exports.ExportStatementAsync("select 1; select 2", several, Token);

			Assert.AreEqual(ExportFailureKind.InvalidStatement, refusedSeveral.Failure!.Kind);

			ExportRequest nothing = new(folder.File("nothing.csv"));
			ExportResult noColumns = await window.Workbench.Exports.ExportStatementAsync("set application_name = 'nothing'", nothing, Token);

			Assert.AreEqual(ExportFailureKind.NoColumns, noColumns.Failure!.Kind);
			CollectionAssert.AreEqual(new[] { "read-only.csv" }, folder.Names(), "a refusal leaves no file");
		}
		finally
		{
			await DropAsync(window, schema);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_table_that_is_not_there_is_told_and_leaves_no_file()
	{
		await using Window window = await Window.OpenAsync(writes: false, Token);
		using ExportFolder folder = new();

		ExportResult result = await window.Workbench.Exports.ExportTableAsync("public", "no_such_table_" + Guid.NewGuid().ToString("N")[..8], new ExportRequest(folder.File("none.csv")), Token);

		Assert.AreEqual(ExportOutcome.Failed, result.Outcome);
		Assert.AreEqual(ExportFailureKind.TableMissing, result.Failure!.Kind);
		Assert.IsEmpty(folder.Names());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Views_materialized_views_and_partitioned_tables_are_exported_like_tables()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		using ExportFolder folder = new();
		string schema = NewSchema();

		try
		{
			await window.SucceedAsync($"create schema {schema}", Token);
			await window.SucceedAsync($"create table {schema}.base (id int primary key, label text)", Token);
			await window.SucceedAsync($"insert into {schema}.base select g, 'row ' || g from generate_series(1, 4) g", Token);
			await window.SucceedAsync($"create view {schema}.base_view as select id, label from {schema}.base where id > 1", Token);
			await window.SucceedAsync($"create materialized view {schema}.base_cached as select id, label from {schema}.base where id < 4", Token);
			await window.SucceedAsync($"create table {schema}.parted (id int, label text) partition by range (id)", Token);
			await window.SucceedAsync($"create table {schema}.parted_low partition of {schema}.parted for values from (0) to (10)", Token);
			await window.SucceedAsync($"create table {schema}.parted_high partition of {schema}.parted for values from (10) to (20)", Token);
			await window.SucceedAsync($"insert into {schema}.parted values (1, 'low'), (11, 'high')", Token);

			ExportResult view = await window.Workbench.Exports.ExportTableAsync(schema, "base_view", new ExportRequest(folder.File("view.csv")), Token);
			ExportResult cached = await window.Workbench.Exports.ExportTableAsync(schema, "base_cached", new ExportRequest(folder.File("cached.csv")), Token);
			ExportResult parted = await window.Workbench.Exports.ExportTableAsync(schema, "parted", new ExportRequest(folder.File("parted.csv")), Token);

			Assert.AreEqual(ExportOutcome.Completed, view.Outcome, view.Failure?.Message);
			Assert.AreEqual(ExportOutcome.Completed, cached.Outcome, cached.Failure?.Message);
			Assert.AreEqual(ExportOutcome.Completed, parted.Outcome, parted.Failure?.Message);
			Assert.AreEqual("id,label\r\n2,row 2\r\n3,row 3\r\n4,row 4\r\n", ExportedFile.Text(folder.File("view.csv")));
			Assert.AreEqual("id,label\r\n1,row 1\r\n2,row 2\r\n3,row 3\r\n", ExportedFile.Text(folder.File("cached.csv")));

			string[] partedLines = ExportedFile.Text(folder.File("parted.csv")).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

			Assert.AreEqual("id,label", partedLines[0]);
			CollectionAssert.AreEquivalent(new[] { "1,low", "11,high" }, partedLines[1..]);
		}
		finally
		{
			await DropAsync(window, schema);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_export_does_not_disturb_a_transaction_of_the_window_and_does_not_see_rows_that_are_not_committed()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		using ExportFolder folder = new();
		string schema = NewSchema();
		string marker = await window.MarkSessionAsync(Token);

		try
		{
			await window.SucceedAsync($"create schema {schema}", Token);
			await window.SucceedAsync($"create table {schema}.items (id int primary key)", Token);
			await window.SucceedAsync($"insert into {schema}.items select g from generate_series(1, 5) g", Token);

			SqlRun begun = await window.Workbench.BeginAsync(Token);

			Assert.AreEqual(SqlRunOutcome.Succeeded, begun.Outcome);

			await window.SucceedAsync($"insert into {schema}.items values (6)", Token);

			ExportRequest before = new(folder.File("before.csv"));
			ExportResult result = await window.Workbench.Exports.ExportTableAsync(schema, "items", before, Token);

			Assert.AreEqual(ExportOutcome.Completed, result.Outcome, result.Failure?.Message);
			Assert.AreEqual("id\r\n1\r\n2\r\n3\r\n4\r\n5\r\n", ExportedFile.Text(before.Path), "the row of the transaction is not committed, and the export reads like any other session");
			Assert.AreEqual(PostgreSqlTransactionState.InTransaction, window.Workbench.Snapshot.Transaction);
			Assert.AreEqual(1, await ServerLook.CountSessionsAsync(window.Pg, marker, "idle in transaction"), "the session of the window waits in its transaction, undisturbed");

			SqlRun committed = await window.Workbench.CommitAsync(Token);

			Assert.AreEqual(SqlRunOutcome.Succeeded, committed.Outcome);

			ExportRequest after = new(folder.File("after.csv"));
			ExportResult again = await window.Workbench.Exports.ExportTableAsync(schema, "items", after, Token);

			Assert.AreEqual(ExportOutcome.Completed, again.Outcome, again.Failure?.Message);
			Assert.AreEqual("id\r\n1\r\n2\r\n3\r\n4\r\n5\r\n6\r\n", ExportedFile.Text(after.Path), "after the commit an export shows it");
		}
		finally
		{
			await DropAsync(window, schema);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_lock_that_the_window_holds_on_the_table_is_told_within_seconds_for_a_table_and_the_person_can_stop_a_statement_that_waits_for_it()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		using ExportFolder folder = new();
		string schema = NewSchema();

		try
		{
			await window.SucceedAsync($"create schema {schema}", Token);
			await window.SucceedAsync($"create table {schema}.locked (id int primary key)", Token);
			await window.SucceedAsync($"insert into {schema}.locked values (1), (2)", Token);

			_ = await window.Workbench.BeginAsync(Token);

			await window.SucceedAsync($"lock table {schema}.locked in access exclusive mode", Token);

			Stopwatch waited = Stopwatch.StartNew();
			ExportResult failed = await window.Workbench.Exports.ExportTableAsync(schema, "locked", new ExportRequest(folder.File("table.csv")), Token);

			waited.Stop();

			Assert.AreEqual(ExportOutcome.Failed, failed.Outcome);
			Assert.AreEqual(ExportFailureKind.SourceFailed, failed.Failure!.Kind);
			Assert.Contains("Another session holds a lock on this relation", failed.Failure.Message, StringComparison.Ordinal);
			Assert.Contains("SQLSTATE 55P03", failed.Failure.Message, StringComparison.Ordinal);
			Assert.IsLessThan(15_000, waited.ElapsedMilliseconds, "the wait is bounded by the lock timeout of the request, not by the lock");
			Assert.IsEmpty(folder.Names());
			Assert.AreEqual(PostgreSqlTransactionState.InTransaction, window.Workbench.Snapshot.Transaction, "the transaction of the window is as it was");
			Assert.AreEqual(SqlWorkbenchState.Ready, window.Workbench.Snapshot.State);

			// A statement is the person's own: it waits for the lock as it would in any session, and the person's way out is to stop it.
			Task<ExportResult> waiting = window.Workbench.Exports.ExportStatementAsync($"select * from {schema}.locked", new ExportRequest(folder.File("statement.csv")), Token);

			Assert.IsTrue(await WaitForLockWaiterAsync(window.Pg, Token), "the server never showed the export waiting for the lock");

			window.Workbench.Exports.Cancel();

			ExportResult canceled = await waiting.WaitAsync(TimeSpan.FromSeconds(30), Token);

			Assert.AreEqual(ExportOutcome.Canceled, canceled.Outcome);
			Assert.IsTrue(await WaitForLockWaiterAsync(window.Pg, Token, expectWaiter: false), "the server stopped waiting when the person stopped the export");
			Assert.IsEmpty(folder.Names());
			Assert.AreEqual(PostgreSqlTransactionState.InTransaction, window.Workbench.Snapshot.Transaction);

			_ = await window.Workbench.RollbackAsync(Token);

			ExportResult free = await window.Workbench.Exports.ExportTableAsync(schema, "locked", new ExportRequest(folder.File("free.csv")), Token);

			Assert.AreEqual(ExportOutcome.Completed, free.Outcome, free.Failure?.Message);
			Assert.AreEqual("id\r\n1\r\n2\r\n", ExportedFile.Text(folder.File("free.csv")));
		}
		finally
		{
			await DropAsync(window, schema);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_person_stops_a_slow_export_and_the_server_stops_the_statement_and_nothing_is_kept()
	{
		await using Window window = await Window.OpenAsync(writes: false, Token);
		using ExportFolder folder = new();
		string marker = "export_" + Guid.NewGuid().ToString("N");

		ExportRequest request = new(folder.File("slow.csv"));
		Task<ExportResult> running = window.Workbench.Exports.ExportStatementAsync($"/* {marker} */ select g, pg_sleep(0.01) from generate_series(1, 100000) g", request, Token);

		Assert.IsTrue(await ServerLook.WaitForActivityAsync(window.Pg, marker, active: true, Token), "the server never showed the statement");

		await Until.Async(() => window.Workbench.Exports.Snapshot.Rows > 0, "the export to report the rows it has written", Token);

		Assert.AreEqual(ExportState.Running, window.Workbench.Exports.Snapshot.State);
		Assert.IsGreaterThan(0, window.Workbench.Exports.Snapshot.Bytes);

		Stopwatch stopping = Stopwatch.StartNew();

		window.Workbench.Exports.Cancel();

		ExportResult result = await running.WaitAsync(TimeSpan.FromSeconds(30), Token);

		stopping.Stop();

		Assert.AreEqual(ExportOutcome.Canceled, result.Outcome);
		Assert.IsNull(result.Failure);
		Assert.IsLessThan(10_000, stopping.ElapsedMilliseconds);
		Assert.IsTrue(await ServerLook.WaitForActivityAsync(window.Pg, marker, active: false, Token), "the statement was still running on the server after the export was stopped");
		Assert.IsEmpty(folder.Names());
		Assert.AreEqual(SqlWorkbenchState.Ready, window.Workbench.Snapshot.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_time_that_a_request_allows_is_the_time_the_server_gets_for_a_table_and_for_a_statement_and_what_runs_longer_is_stopped_there()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		using ExportFolder folder = new();
		string schema = NewSchema();

		try
		{
			await window.SucceedAsync($"create schema {schema}", Token);
			await window.SucceedAsync($"create view {schema}.silent as select 1 as waited from pg_sleep(60)", Token);

			ExportRequest request = new(folder.File("slow.csv")) { CommandTimeout = TimeSpan.FromSeconds(1) };
			Stopwatch table = Stopwatch.StartNew();
			ExportResult byTable = await window.Workbench.Exports.ExportTableAsync(schema, "silent", request, Token);

			table.Stop();

			Assert.AreEqual(ExportOutcome.Failed, byTable.Outcome, byTable.Failure?.Message);
			Assert.AreEqual(ExportFailureKind.SourceFailed, byTable.Failure!.Kind);
			Assert.AreEqual("The server did not answer in time", byTable.Failure.Title);
			Assert.IsLessThan(20_000, table.ElapsedMilliseconds, "the table was not waited for the whole minute");
			Assert.IsTrue(await ServerLook.WaitForActivityAsync(window.Pg, schema, active: false, Token), "the statement of the table was still running on the server");

			string marker = "export_" + Guid.NewGuid().ToString("N");
			Stopwatch statement = Stopwatch.StartNew();
			ExportResult byStatement = await window.Workbench.Exports.ExportStatementAsync($"select pg_sleep(60) as {marker}", request, Token);

			statement.Stop();

			Assert.AreEqual(ExportOutcome.Failed, byStatement.Outcome, byStatement.Failure?.Message);
			Assert.AreEqual("The server did not answer in time", byStatement.Failure!.Title);
			Assert.IsLessThan(20_000, statement.ElapsedMilliseconds, "the statement was not waited for the whole minute");
			Assert.IsTrue(await ServerLook.WaitForActivityAsync(window.Pg, marker, active: false, Token), "the statement was still running on the server");
			Assert.IsEmpty(folder.Names(), "nothing was kept");
			Assert.AreEqual(SqlWorkbenchState.Ready, window.Workbench.Snapshot.State);
		}
		finally
		{
			await DropAsync(window, schema);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_person_stops_a_table_that_is_slow_to_answer_and_the_server_stops_the_statement_and_nothing_is_kept()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		using ExportFolder folder = new();
		string schema = NewSchema();

		try
		{
			await window.SucceedAsync($"create schema {schema}", Token);
			await window.SucceedAsync($"create view {schema}.silent as select 1 as waited from pg_sleep(60)", Token);

			Task<ExportResult> running = window.Workbench.Exports.ExportTableAsync(schema, "silent", new ExportRequest(folder.File("silent.csv")), Token);

			Assert.IsTrue(await ServerLook.WaitForActivityAsync(window.Pg, schema, active: true, Token), "the server never showed the statement of the table");

			Stopwatch stopping = Stopwatch.StartNew();

			window.Workbench.Exports.Cancel();

			ExportResult result = await running.WaitAsync(TimeSpan.FromSeconds(30), Token);

			stopping.Stop();

			Assert.AreEqual(ExportOutcome.Canceled, result.Outcome);
			Assert.IsNull(result.Failure);
			Assert.IsLessThan(10_000, stopping.ElapsedMilliseconds);
			Assert.IsTrue(await ServerLook.WaitForActivityAsync(window.Pg, schema, active: false, Token), "the statement was still running on the server after the export was stopped");
			Assert.IsEmpty(folder.Names());
			Assert.AreEqual(SqlWorkbenchState.Ready, window.Workbench.Snapshot.State);
		}
		finally
		{
			await DropAsync(window, schema);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_that_the_server_ends_during_an_export_is_told_as_a_failure_of_the_database_and_leaves_nothing()
	{
		await using Window window = await Window.OpenAsync(writes: false, Token);
		using ExportFolder folder = new();
		string marker = "export_" + Guid.NewGuid().ToString("N");

		// The session of the window has a name of its own, so that only the session that reads the rows is ended.
		_ = await window.MarkSessionAsync(Token);

		ExportRequest request = new(folder.File("ended.csv"));
		Task<ExportResult> running = window.Workbench.Exports.ExportStatementAsync($"/* {marker} */ select g, pg_sleep(0.01) from generate_series(1, 100000) g", request, Token);

		Assert.IsTrue(await ServerLook.WaitForActivityAsync(window.Pg, marker, active: true, Token), "the server never showed the statement");

		await Until.Async(() => window.Workbench.Exports.Snapshot.Rows > 0, "the export to report the rows it has written", Token);
		await ServerLook.TerminateSessionsAsync(window.Pg, "FilenQ");

		ExportResult result = await running.WaitAsync(TimeSpan.FromSeconds(30), Token);

		Assert.AreEqual(ExportOutcome.Failed, result.Outcome);
		Assert.AreEqual(ExportFailureKind.SourceFailed, result.Failure!.Kind);
		Assert.DoesNotContain(marker, result.Failure.Message, StringComparison.Ordinal);
		Assert.IsEmpty(folder.Names(), "what was written is not kept");
		Assert.AreEqual(ExportState.Finished, window.Workbench.Exports.Snapshot.State);
		Assert.AreEqual(SqlWorkbenchState.Ready, window.Workbench.Snapshot.State, "the session of the window was not the one that ended");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task While_an_export_runs_the_viewer_and_the_window_still_have_their_connections()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		using ExportFolder folder = new();
		string schema = NewSchema();
		string marker = "export_" + Guid.NewGuid().ToString("N");

		try
		{
			await window.SucceedAsync($"create schema {schema}", Token);
			await window.SucceedAsync($"create table {schema}.items (id int primary key)", Token);
			await window.SucceedAsync($"insert into {schema}.items select g from generate_series(1, 30) g", Token);

			Task<ExportResult> holding = window.Workbench.Exports.ExportStatementAsync($"/* {marker} */ select g, pg_sleep(0.02) from generate_series(1, 100000) g", new ExportRequest(folder.File("held.csv")), Token);

			Assert.IsTrue(await ServerLook.WaitForActivityAsync(window.Pg, marker, active: true, Token), "the server never showed the statement");

			// The window's own session, a page of a table and a second export that is refused all work or answer while the first holds its connection.
			Stopwatch stopwatch = Stopwatch.StartNew();
			TableViewer tables = window.Workbench.Tables;

			await tables.SetPageSizeAsync(10);
			await tables.OpenAsync(schema, "items");

			Assert.AreEqual(TableViewerState.Ready, tables.Snapshot.State, tables.Snapshot.Failure?.Message);
			Assert.AreEqual("1,2,3,4,5,6,7,8,9,10", Pages.Ids(tables.Snapshot.Page));

			SqlRun statement = await window.SucceedAsync("select 1", Token);

			Assert.AreEqual(SqlRunOutcome.Succeeded, statement.Outcome);

			ExportResult second = await window.Workbench.Exports.ExportTableAsync(schema, "items", new ExportRequest(folder.File("second.csv")), Token);

			Assert.AreEqual(ExportFailureKind.Busy, second.Failure!.Kind);
			Assert.IsLessThan(20_000, stopwatch.ElapsedMilliseconds, "nothing waited for the connection of the export");
			Assert.AreEqual(ExportState.Running, window.Workbench.Exports.Snapshot.State);

			window.Workbench.Exports.Cancel();

			Assert.AreEqual(ExportOutcome.Canceled, (await holding.WaitAsync(TimeSpan.FromSeconds(30), Token)).Outcome);
		}
		finally
		{
			await DropAsync(window, schema);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_failure_of_the_server_in_the_middle_of_the_rows_leaves_the_file_that_was_to_be_replaced_as_it_was()
	{
		await using Window window = await Window.OpenAsync(writes: false, Token);
		using ExportFolder folder = new();

		string path = folder.File("report.csv");

		await System.IO.File.WriteAllTextAsync(path, "the old report\r\n", Token);

		ExportResult result = await window.Workbench.Exports.ExportStatementAsync("select 1 / (g - 5) as ratio from generate_series(1, 10) g", new ExportRequest(path) { Overwrite = true }, Token);

		Assert.AreEqual(ExportOutcome.Failed, result.Outcome);
		Assert.AreEqual(ExportFailureKind.SourceFailed, result.Failure!.Kind);
		Assert.Contains("division by zero", result.Failure.Message, StringComparison.OrdinalIgnoreCase);
		Assert.Contains("SQLSTATE 22012", result.Failure.Message, StringComparison.Ordinal);
		Assert.AreEqual("the old report\r\n", ExportedFile.Text(path));
		CollectionAssert.AreEqual(new[] { "report.csv" }, folder.Names(), "no part of the new file is left beside it");
		Assert.AreEqual(4, result.Rows, "four rows were written before the fifth failed");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_limit_of_rows_or_of_bytes_ends_the_export_with_a_whole_file_and_says_so()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		using ExportFolder folder = new();
		string schema = NewSchema();

		try
		{
			await window.SucceedAsync($"create schema {schema}", Token);
			await window.SucceedAsync($"create table {schema}.many (id int primary key)", Token);
			await window.SucceedAsync($"insert into {schema}.many select g from generate_series(1, 5000) g", Token);

			ExportRequest rows = new(folder.File("rows.csv")) { Limits = new ExportLimits { MaxRows = 1000 } };
			ExportResult byRows = await window.Workbench.Exports.ExportTableAsync(schema, "many", rows, Token);

			Assert.AreEqual(ExportOutcome.StoppedAtRowLimit, byRows.Outcome);
			Assert.AreEqual(1000, byRows.Rows);
			Assert.IsTrue(byRows.HasFile);
			Assert.AreEqual(1001, System.IO.File.ReadLines(rows.Path).Count());
			Assert.EndsWith("\r\n1000\r\n", ExportedFile.Text(rows.Path), StringComparison.Ordinal);

			ExportRequest bytes = new(folder.File("bytes.csv")) { Limits = new ExportLimits { MaxBytes = 100 } };
			ExportResult byBytes = await window.Workbench.Exports.ExportStatementAsync($"select id from {schema}.many order by id", bytes, Token);

			Assert.AreEqual(ExportOutcome.StoppedAtByteLimit, byBytes.Outcome);
			Assert.IsTrue(byBytes.HasFile);
			Assert.IsGreaterThanOrEqualTo(100, byBytes.Bytes);
			Assert.IsLessThan(110, byBytes.Bytes, "the file is longer than the limit by at most the row in which the limit was reached");
			Assert.AreEqual(byBytes.Bytes, new FileInfo(bytes.Path).Length);
			Assert.IsTrue(ExportedFile.Text(bytes.Path).EndsWith("\r\n", StringComparison.Ordinal));
		}
		finally
		{
			await DropAsync(window, schema);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_value_of_ten_million_characters_is_exported_whole_and_a_long_value_is_not_cut_as_the_result_grid_cuts_it()
	{
		await using Window window = await Window.OpenAsync(writes: false, Token);
		using ExportFolder folder = new();

		ExportRequest request = new(folder.File("long.csv"));
		ExportResult result = await window.Workbench.Exports.ExportStatementAsync("select repeat('x', 10000000) as big, 'tail' as t", request, Token);

		Assert.AreEqual(ExportOutcome.Completed, result.Outcome, result.Failure?.Message);
		Assert.AreEqual(1, result.Rows);

		long expectedLength = "big,t\r\n".Length + 1 + 10_000_000 + 1 + ",tail\r\n".Length;

		Assert.AreEqual(expectedLength, new FileInfo(request.Path).Length);
		Assert.AreEqual(expectedLength, result.Bytes);

		await using FileStream stream = new(request.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.SequentialScan);

		byte[] head = new byte[7 + 1 + 3];

		await stream.ReadExactlyAsync(head, Token);

		Assert.AreEqual("big,t\r\n\"xxx", Encoding.UTF8.GetString(head));

		long remaining = 10_000_000 - 3;
		byte[] buffer = new byte[65536];

		while (remaining > 0)
		{
			int want = (int)Math.Min(buffer.Length, remaining);

			await stream.ReadExactlyAsync(buffer.AsMemory(0, want), Token);

			Assert.IsTrue(buffer.AsSpan(0, want).IndexOfAnyExcept((byte)'x') < 0, "a character that is not part of the value");

			remaining -= want;
		}

		byte[] tail = new byte[1 + ",tail\r\n".Length];

		await stream.ReadExactlyAsync(tail, Token);

		Assert.AreEqual("\",tail\r\n", Encoding.UTF8.GetString(tail));
		Assert.AreEqual(stream.Length, stream.Position);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_format_that_a_person_chooses_is_the_one_in_the_file()
	{
		await using Window window = await Window.OpenAsync(writes: false, Token);
		using ExportFolder folder = new();

		ExportRequest request = new(folder.File("format.csv"))
		{
			Format = new CsvFormat { Delimiter = CsvDelimiter.Semicolon, LineEnding = CsvLineEnding.Lf, ByteOrderMark = true, IncludeHeader = false },
		};

		ExportResult result = await window.Workbench.Exports.ExportStatementAsync("select 'a;b' as one, 'c,d' as two, 1.5 as three", request, Token);

		Assert.AreEqual(ExportOutcome.Completed, result.Outcome, result.Failure?.Message);

		byte[] bytes = await System.IO.File.ReadAllBytesAsync(request.Path, Token);

		CollectionAssert.AreEqual(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
		Assert.AreEqual("\"a;b\";c,d;1.5\n", Encoding.UTF8.GetString(bytes[3..]));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task What_the_window_made_for_its_own_connection_is_not_there_for_an_export_which_runs_on_another()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		using ExportFolder folder = new();
		string marker = await window.MarkSessionAsync(Token);
		string temporary = "kept_" + Guid.NewGuid().ToString("N")[..8];

		await window.SucceedAsync($"create temporary table {temporary} (id int)", Token);
		await window.SucceedAsync($"insert into {temporary} values (1)", Token);
		await window.SucceedAsync($"select id from {temporary}", Token);

		ExportRequest setting = new(folder.File("setting.csv"));
		ExportResult shown = await window.Workbench.Exports.ExportStatementAsync("show application_name", setting, Token);

		Assert.AreEqual(ExportOutcome.Completed, shown.Outcome, shown.Failure?.Message);
		Assert.DoesNotContain(marker, ExportedFile.Text(setting.Path), StringComparison.Ordinal, "a setting that the window made is not one of the connection that the export reads on");

		ExportResult missing = await window.Workbench.Exports.ExportStatementAsync($"select id from {temporary}", new ExportRequest(folder.File("temporary.csv")), Token);

		Assert.AreEqual(ExportOutcome.Failed, missing.Outcome);
		Assert.AreEqual(ExportFailureKind.SourceFailed, missing.Failure!.Kind);
		Assert.Contains("SQLSTATE 42P01", missing.Failure.Message, StringComparison.Ordinal);
		CollectionAssert.AreEqual(new[] { "setting.csv" }, folder.Names(), "a failure leaves no file");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Nothing_that_names_a_table_a_path_or_a_value_is_logged()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		using ExportFolder folder = new();
		string schema = NewSchema();
		string relation = "secret_table_" + Guid.NewGuid().ToString("N")[..8];

		try
		{
			await window.SucceedAsync($"create schema {schema}", Token);
			await window.SucceedAsync($"create table {schema}.{relation} (id int primary key, body text)", Token);
			await window.SucceedAsync($"insert into {schema}.{relation} values (1, 'topsecretvalue')", Token);

			ExportRequest ok = new(folder.File("secret-file-name.csv"));
			ExportResult exported = await window.Workbench.Exports.ExportTableAsync(schema, relation, ok, Token);
			ExportResult missing = await window.Workbench.Exports.ExportTableAsync(schema, "missing_" + relation, new ExportRequest(folder.File("missing-file-name.csv")), Token);
			ExportResult failed = await window.Workbench.Exports.ExportStatementAsync($"select 1 / 0 as topsecretcolumn from {schema}.{relation}", new ExportRequest(folder.File("failed-file-name.csv")), Token);
			ExportResult refused = await window.Workbench.Exports.ExportStatementAsync("select 1; select topsecretstatement", new ExportRequest(folder.File("refused-file-name.csv")), Token);

			Assert.AreEqual(ExportOutcome.Completed, exported.Outcome, exported.Failure?.Message);
			Assert.AreEqual(ExportFailureKind.TableMissing, missing.Failure!.Kind);
			Assert.AreEqual(ExportFailureKind.SourceFailed, failed.Failure!.Kind);
			Assert.AreEqual(ExportFailureKind.InvalidStatement, refused.Failure!.Kind);

			// What the window's own logger holds is what the exporter says: that it started and how it ended, by kind and by count.
			Assert.IsTrue(window.Harness.Logger.Entries.Any(static entry => entry is { EventId: 521, Text: "An export of a Table started." }), "the exporter logs to the logger of the window");
			Assert.IsTrue(window.Harness.Logger.Entries.Any(static entry => entry.EventId is 522 && entry.Text.StartsWith("An export of a Table ended: Completed, 1 row(s)", StringComparison.Ordinal)));
			Assert.IsTrue(window.Harness.Logger.Entries.Any(static entry => entry.EventId is 523 && entry.Text == "An export of a Table failed: TableMissing."));

			string log = window.Harness.Logger.AllText;

			foreach (string secret in new[] { schema, relation, "topsecretvalue", "topsecretcolumn", "topsecretstatement", "file-name", folder.Path, "select 1" })
				Assert.DoesNotContain(secret, log, StringComparison.OrdinalIgnoreCase, $"the log holds '{secret}'");
		}
		finally
		{
			await DropAsync(window, schema);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_table_is_exported_without_handing_work_to_the_thread_pool_for_each_value_and_without_allocating_for_each_row()
	{
		const int Rows = 20_000;

		await using Window window = await Window.OpenAsync(writes: true, Token);
		using ExportFolder folder = new();
		string schema = NewSchema();

		try
		{
			await window.SucceedAsync($"create schema {schema}", Token);
			await window.SucceedAsync($"create table {schema}.rows (id int primary key, name text, note text, amount numeric(12,2), moment timestamptz)", Token);
			await window.SucceedAsync(
				$$"""
				insert into {{schema}}.rows
				select i, 'name ' || i, case when i % 7 = 0 then null else 'a "quoted" note, with a comma, for the row ' || i end, i * 1.25, timestamptz '2024-02-29 13:14:15+00' + i * interval '1 second'
				from generate_series(1, {{Rows}}) i
				""",
				Token);

			// One export first, so that what is measured is what a row costs and not what the first call of everything costs.
			ExportResult warm = await window.Workbench.Exports.ExportTableAsync(schema, "rows", new ExportRequest(folder.File("warm.csv")), Token);

			Assert.AreEqual(ExportOutcome.Completed, warm.Outcome, warm.Failure?.Message);

			long allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
			long itemsBefore = ThreadPool.CompletedWorkItemCount;

			ExportResult result = await window.Workbench.Exports.ExportTableAsync(schema, "rows", new ExportRequest(folder.File("rows.csv")), Token);

			long allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
			long items = ThreadPool.CompletedWorkItemCount - itemsBefore;

			TestContext.WriteLine($"{Rows:N0} rows of five values: {allocated:N0} bytes allocated, {items:N0} work items on the thread pool.");

			Assert.AreEqual(ExportOutcome.Completed, result.Outcome, result.Failure?.Message);
			Assert.AreEqual(Rows, result.Rows);

			// The driver's own text reader, read with ReadBlockAsync as the code did, queued two items for each of the hundred thousand values (194,497 measured) and allocated four kilobytes for each row.
			Assert.IsLessThan(Rows / 4L, items, $"{items:N0} work items for {Rows * 5:N0} values");
			Assert.IsLessThan(Rows * 400L, allocated, $"{allocated:N0} bytes for {Rows:N0} rows");
		}
		finally
		{
			await DropAsync(window, schema);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_database_of_the_encoding_sql_ascii_that_holds_text_that_is_not_utf8_is_refused_by_the_server_and_the_export_keeps_no_file()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		string database = "export_ascii_" + Guid.NewGuid().ToString("N")[..12];

		_ = await pg.RunPsqlAsync($"create database {database} template template0 encoding 'SQL_ASCII' lc_collate 'C' lc_ctype 'C'");

		try
		{
			// The second value is "caf" and the byte E9, which is what a database of Latin-1 text holds. The server does not look at the bytes in this encoding, but it does when it sends them to a client of UTF-8.
			_ = await pg.RunPsqlAsync(
				$"create table public.legacy (id int, note text); insert into public.legacy values (1, 'fine'), (2, E'caf\\351'), (3, 'later'); grant select on public.legacy to {PostgreSqlFixture.AppUser}",
				database: database);

			await using Window window = await Window.OpenAsync(writes: false, Token, database);
			using ExportFolder folder = new();

			ExportResult result = await window.Workbench.Exports.ExportTableAsync("public", "legacy", new ExportRequest(folder.File("legacy.csv")), Token);

			Assert.AreEqual(ExportOutcome.Failed, result.Outcome);
			Assert.AreEqual(ExportFailureKind.SourceFailed, result.Failure!.Kind, result.Failure.Message);
			Assert.Contains("22021", result.Failure.Message, StringComparison.Ordinal, "the server's refusal, with its state");
			Assert.Contains("Nothing was kept.", result.Failure.Message, StringComparison.Ordinal);
			Assert.IsEmpty(folder.Names(), "neither the file nor a part of it");

			// What the person does next: the window is still there, and what the server can send is exported.
			ExportResult again = await window.Workbench.Exports.ExportStatementAsync("select id from public.legacy order by id", new ExportRequest(folder.File("ids.csv")), Token);

			Assert.AreEqual(ExportOutcome.Completed, again.Outcome, again.Failure?.Message);
			Assert.AreEqual("id\r\n1\r\n2\r\n3\r\n", ExportedFile.Text(folder.File("ids.csv")));
		}
		finally
		{
			_ = await pg.RunPsqlAsync($"drop database if exists {database} with (force)");
		}
	}

	private static string NewSchema()
		=> "export_" + Guid.NewGuid().ToString("N")[..12];

	/// <summary>Waits until the server shows a connection of the application that waits for a lock, or, with <paramref name="expectWaiter"/> false, until it shows none.</summary>
	/// <returns>Whether the server showed what was waited for.</returns>
	private static async Task<bool> WaitForLockWaiterAsync(PostgreSqlFixture pg, CancellationToken cancellationToken, bool expectWaiter = true)
	{
		Stopwatch stopwatch = Stopwatch.StartNew();

		while (stopwatch.Elapsed < TimeSpan.FromSeconds(20))
		{
			string output = await pg.RunPsqlAsync("select count(*) from pg_stat_activity where application_name = 'FilenQ' and wait_event_type = 'Lock'");

			if ((int.Parse(output.Trim(), CultureInfo.InvariantCulture) > 0) == expectWaiter)
				return true;

			await Task.Delay(50, cancellationToken);
		}

		return false;
	}

	/// <summary>Closes the window first, so that a lock that its transaction holds does not hold up the drop, and then drops what the test created.</summary>
	private static async Task DropAsync(Window window, string schema)
	{
		await window.DisposeAsync();

		_ = await window.Pg.RunPsqlAsync($"drop schema if exists {schema} cascade", database: PostgreSqlFixture.DatabaseName);
	}

	/// <summary>A window with a real connection to the shared server and the means to look at the server from outside.</summary>
	private sealed class Window : IAsyncDisposable
	{
		private readonly AuthorityFile _authority;
		private int _disposed;

		private Window(PostgreSqlFixture pg, AuthorityFile authority, DbHarness harness, SqlWorkbench workbench)
		{
			Pg = pg;
			_authority = authority;
			Harness = harness;
			Workbench = workbench;
		}

		public PostgreSqlFixture Pg { get; }

		public DbHarness Harness { get; }

		public SqlWorkbench Workbench { get; }

		public static async Task<Window> OpenAsync(bool writes, CancellationToken cancellationToken, string? database = null)
		{
			PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
			AuthorityFile authority = new(pg.Pki.RootCertificatePem);
			DbHarness harness = new();
			(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(
				pg,
				authority.Path,
				database is null ? null : endpoint => endpoint with { Database = database },
				withSavedPassword: true);

			await harness.CountingSecrets.SaveAsync(TestDatabases.PasswordOf(profile, endpoint), pg.AppPassword, cancellationToken);

			SqlWorkbench workbench = new(harness.Connector, profile, endpoint, logger: harness.Logger);
			SqlWriteConsent? consent = null;

			if (writes)
				Assert.IsTrue(SqlWritePolicy.TryConsent(profile, null, out consent));

			Assert.AreEqual(SqlConnectOutcome.Connected, await workbench.ConnectAsync(consent, cancellationToken));

			return new Window(pg, authority, harness, workbench);
		}

		/// <summary>Gives the session a name that only this test uses, so that the server can be asked about this session and no other.</summary>
		public async Task<string> MarkSessionAsync(CancellationToken cancellationToken)
		{
			string marker = "export-" + Guid.NewGuid().ToString("N");

			SqlRun run = await Workbench.RunAsync($"set application_name = '{marker}'", cancellationToken);

			Assert.AreEqual(SqlRunOutcome.Succeeded, run.Outcome, run.Failure?.Message);

			return marker;
		}

		public async Task<SqlRun> SucceedAsync(string sql, CancellationToken cancellationToken)
		{
			SqlRun run = await Workbench.RunAsync(sql, cancellationToken);

			Assert.AreEqual(SqlRunOutcome.Succeeded, run.Outcome, run.Failure?.Message);

			return run;
		}

		public async ValueTask DisposeAsync()
		{
			if (Interlocked.Exchange(ref _disposed, 1) is 1)
				return;

			await Workbench.DisposeAsync();
			_authority.Dispose();
		}
	}
}
