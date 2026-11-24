// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using FilenQ.TestSupport;

namespace FilenQ.Sql.PostgreSql.Tests;

[TestClass]
public sealed class PostgreSqlQueryTests
{
	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Common_column_types_are_shown_as_the_servers_text_with_the_drivers_type_names()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		QueryExecutionResult result = await session.ExecuteAsync(
			"""
			select 42::int4 as i,
			       'héllo'::text as t,
			       true as b,
			       null::text as n,
			       3.14159::numeric as num,
			       '2026-11-13 10:11:12+00'::timestamptz as ts,
			       '{1,2,3}'::int4[] as arr,
			       '\x00ff10'::bytea as bin,
			       '{"a":1}'::json as j,
			       '8d9a2c0e-0000-4000-8000-000000000001'::uuid as u
			""",
			cancellationToken: TestContext.CancellationToken);

		QueryResultSet set = result.ResultSets.Single();
		Assert.HasCount(1, set.Rows);
		IReadOnlyList<QueryCell> row = set.Rows[0];
		string[] names = [.. set.Columns.Select(static c => c.Name)];

		QueryCell Cell(string name)
			=> row[Array.IndexOf(names, name)];

		Assert.AreEqual("42", Cell("i").Text);
		Assert.AreEqual("héllo", Cell("t").Text);
		Assert.AreEqual("t", Cell("b").Text, "booleans are shown the way the server prints them, as psql would");
		Assert.IsTrue(Cell("n").IsNull, "SQL NULL must be distinguishable from the text \"NULL\"");
		Assert.AreEqual("3.14159", Cell("num").Text);
		StringAssert.StartsWith(Cell("ts").Text, "2026-11-13 ", "the time of day depends on the session's time zone, the date does not");
		Assert.AreEqual("{1,2,3}", Cell("arr").Text);
		Assert.AreEqual(@"\x00ff10", Cell("bin").Text);
		Assert.AreEqual("""{"a":1}""", Cell("j").Text);
		Assert.AreEqual("8d9a2c0e-0000-4000-8000-000000000001", Cell("u").Text);

		Assert.AreEqual("integer", set.Columns[0].DataTypeName);
		Assert.AreEqual("text", set.Columns[1].DataTypeName);
		Assert.AreEqual("timestamp with time zone", set.Columns[5].DataTypeName);
		Assert.IsFalse(set.RowsTruncated);
		Assert.IsFalse(set.HasTruncatedCells);
		Assert.IsNull(result.RowsAffected, "a request without INSERT/UPDATE/DELETE reports no affected rows");
		Assert.IsFalse(result.CanceledAfterLimit);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Every_type_is_shown_exactly_as_the_server_prints_it()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		// Connect first, then create the types: a client that cached the catalog when it connected has never heard of them,
		// which is the situation of a user who runs CREATE TYPE in the editor and then selects from it.
		_ = await session.ExecuteAsync("select 1", cancellationToken: TestContext.CancellationToken);
		string pair = PgTest.UniqueName("pair");
		string mood = PgTest.UniqueName("mood");
		_ = await pg.RunPsqlAsync(
			$"create type {pair} as (a int, b text); create type {mood} as enum ('sad', 'ok', 'happy')",
			user: PostgreSqlFixture.AppUser,
			database: PostgreSqlFixture.DatabaseName);

		// A null expectation means the text depends on server settings (locale); the independent psql oracle still has to agree.
		(string Expression, string? Expected)[] cases =
		[
			("42::int4", "42"),
			("true", "t"),
			("false", "f"),
			("1.5::float4", "1.5"),
			("0.1::float8", "0.1"),
			("'Infinity'::float8", "Infinity"),
			("2^70::numeric", "1180591620717411303424"),
			("'NaN'::numeric", "NaN"),
			("12.5::money", null),
			("'abc'::char(5)", "abc  "),
			("''::text", ""),
			("'\\x00ff10'::bytea", "\\x00ff10"),
			("'2026-11-13'::date", "2026-11-13"),
			("'0001-01-01 BC'::date", "0001-01-01 BC"),
			("'5874897-12-31'::date", "5874897-12-31"),
			("'infinity'::timestamptz", "infinity"),
			("'-infinity'::timestamp", "-infinity"),
			("'2026-11-13 10:11:12.5+00'::timestamptz at time zone 'UTC'", "2026-11-13 10:11:12.5"),
			("'10:11:12'::time", "10:11:12"),
			("'12:00:00+02'::timetz", "12:00:00+02"),
			("interval '1 day 2 hours'", "1 day 02:00:00"),
			("'1 year 2 months'::interval", "1 year 2 mons"),
			("'192.168.0.1'::inet", "192.168.0.1"),
			("'192.168.0.0/24'::cidr", "192.168.0.0/24"),
			("'08:00:2b:01:02:03'::macaddr", "08:00:2b:01:02:03"),
			("point(1,2)", "(1,2)"),
			("int4range(1,10)", "[1,10)"),
			("int4multirange(int4range(1,3), int4range(5,8))", "{[1,3),[5,8)}"),
			("B'10101'", "10101"),
			("'pg_class'::regclass", "pg_class"),
			("'0/16B3748'::pg_lsn", "0/16B3748"),
			("'a:1 b:2'::tsvector", "'a':1 'b':2"),
			("'<a>1</a>'::xml", "<a>1</a>"),
			("'{\"a\":[1,2]}'::jsonb", "{\"a\": [1, 2]}"),
			("'{\"a\":1}'::json", "{\"a\":1}"),
			("'8d9a2c0e-0000-4000-8000-000000000001'::uuid", "8d9a2c0e-0000-4000-8000-000000000001"),
			("array[[1,2],[3,4]]", "{{1,2},{3,4}}"),
			("array[null,1]::int4[]", "{NULL,1}"),
			("'{}'::int4[]", "{}"),
			("row(1,'x')", "(1,x)"),
			($"row(1,'x')::{pair}", "(1,x)"),
			($"array[row(1,'x')::{pair}]", "{\"(1,x)\"}"),
			($"'happy'::{mood}", "happy"),
			($"array['sad','ok']::{mood}[]", "{sad,ok}"),
		];

		List<string> problems = [];
		foreach ((string expression, string? expected) in cases)
		{
			QueryExecutionResult result = await session.ExecuteAsync($"select {expression}", cancellationToken: TestContext.CancellationToken);
			string actual = PgTest.Only(result);
			string oracle = (await pg.RunPsqlAsync($"select {expression}", user: PostgreSqlFixture.AppUser, database: PostgreSqlFixture.DatabaseName)).TrimEnd('\r', '\n');

			if (expected is not null && actual != expected)
				problems.Add($"{expression}: shown '{actual}', expected '{expected}'");

			if (actual != oracle)
				problems.Add($"{expression}: shown '{actual}', psql prints '{oracle}'");
		}

		Assert.IsEmpty(problems, string.Join(Environment.NewLine, problems));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_type_created_after_connecting_is_unnamed_in_the_first_result_and_named_afterwards()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();

		// One physical connection, so that "the next call" is guaranteed to use the connection that met the unknown type.
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, maxConnections: 1));
		_ = await session.ExecuteAsync("select 1", cancellationToken: TestContext.CancellationToken);

		string mood = PgTest.UniqueName("mood");
		_ = await pg.RunPsqlAsync($"create type {mood} as enum ('sad', 'ok')", user: PostgreSqlFixture.AppUser, database: PostgreSqlFixture.DatabaseName);

		// Phase 1: the driver has not seen the type. The value is right, the label says so instead of showing the driver's "-.-".
		QueryExecutionResult first = await session.ExecuteAsync($"select 'ok'::{mood} as m, 1 as i", cancellationToken: TestContext.CancellationToken);
		QueryResultSet firstSet = first.ResultSets.Single();
		Assert.AreEqual("ok", firstSet.Rows.Single()[0].Text);
		Assert.AreEqual(QueryColumn.UnknownDataTypeName, firstSet.Columns[0].DataTypeName);
		Assert.AreEqual("integer", firstSet.Columns[1].DataTypeName, "only the unknown type is unnamed");

		// Phase 2: the session reloaded the catalog after the call that met the unknown type.
		QueryExecutionResult second = await session.ExecuteAsync($"select 'ok'::{mood} as m, array['sad']::{mood}[] as ms", cancellationToken: TestContext.CancellationToken);
		QueryResultSet secondSet = second.ResultSets.Single();
		Assert.AreEqual($"public.{mood}", secondSet.Columns[0].DataTypeName);
		Assert.AreEqual($"public.{mood}[]", secondSet.Columns[1].DataTypeName);
		Assert.AreEqual("{sad}", secondSet.Rows.Single()[1].Text);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_type_that_is_unknown_in_any_one_result_of_a_request_is_enough_to_load_the_catalog_again()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, maxConnections: 1));
		_ = await session.ExecuteAsync("select 1", cancellationToken: TestContext.CancellationToken);

		// The unknown type is in the last result of the first request and in the first result of the second, so that a check of one result only, the first or the last, is not enough.
		string last = PgTest.UniqueName("mood");
		string first = PgTest.UniqueName("mood");
		_ = await pg.RunPsqlAsync($"create type {last} as enum ('sad', 'ok')", user: PostgreSqlFixture.AppUser, database: PostgreSqlFixture.DatabaseName);
		QueryExecutionResult one = await session.ExecuteAsync($"select 1 as i; select 'ok'::{last} as m", cancellationToken: TestContext.CancellationToken);
		Assert.HasCount(2, one.ResultSets);
		Assert.AreEqual(QueryColumn.UnknownDataTypeName, one.ResultSets[1].Columns[0].DataTypeName);

		_ = await pg.RunPsqlAsync($"create type {first} as enum ('sad', 'ok')", user: PostgreSqlFixture.AppUser, database: PostgreSqlFixture.DatabaseName);
		QueryExecutionResult two = await session.ExecuteAsync($"select 'ok'::{first} as m; select 'ok'::{last} as m", cancellationToken: TestContext.CancellationToken);
		Assert.HasCount(2, two.ResultSets);
		Assert.AreEqual($"public.{last}", two.ResultSets[1].Columns[0].DataTypeName, "the first request loaded the catalog again");
		Assert.AreEqual(QueryColumn.UnknownDataTypeName, two.ResultSets[0].Columns[0].DataTypeName);

		QueryExecutionResult three = await session.ExecuteAsync($"select 'ok'::{first} as m", cancellationToken: TestContext.CancellationToken);
		Assert.AreEqual($"public.{first}", three.ResultSets.Single().Columns[0].DataTypeName, "the second request loaded it again");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Rows_are_bounded_and_the_rest_of_the_query_is_canceled_instead_of_downloaded()
	{
		// A set-returning function in the select list streams its rows. In FROM it would be materialized to the end first
		// and no row would ever arrive, so the statement must stay in this form to prove anything.
		const string Fragment = "generate_series(1::bigint, 10000000000::bigint)";

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		// Ten billion rows. Downloading and discarding them would take hours, so returning at all proves the query was canceled.
		Stopwatch stopwatch = Stopwatch.StartNew();
		QueryExecutionResult result = await session.ExecuteAsync(
			$"select {Fragment} as g",
			new QueryLimits { MaxRows = 50 },
			TestContext.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.CancellationToken);
		stopwatch.Stop();

		QueryResultSet set = result.ResultSets.Single();
		Assert.HasCount(50, set.Rows);
		Assert.IsTrue(set.RowsTruncated);
		Assert.IsTrue(result.CanceledAfterLimit);
		Assert.IsNull(result.RowsAffected, "counts of a canceled request are not reported");
		Assert.AreEqual("1", set.Rows[0][0].Text);
		Assert.AreEqual("50", set.Rows[49][0].Text);
		Assert.IsLessThan(10_000L, stopwatch.ElapsedMilliseconds, "truncation must cancel the statement, not drain it");

		// The server itself must agree that nothing is still producing rows, and the pooled connection must be reusable.
		Assert.IsTrue(
			await ServerActivity.BecomesIdleAsync(pg, Fragment, TimeSpan.FromSeconds(15)),
			"the server is still executing the statement that should have been canceled");

		QueryExecutionResult next = await session.ExecuteAsync("select 7", cancellationToken: TestContext.CancellationToken);
		Assert.AreEqual("7", PgTest.Only(next));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Cells_are_cut_at_the_limit_and_flagged_but_exact_fits_are_not()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));
		QueryLimits limits = new() { MaxCellLength = 100 };

		QueryExecutionResult result = await session.ExecuteAsync(
			"""
			select repeat('x', 5000000) as huge_text,
			       decode(repeat('ab', 100000), 'hex') as huge_bytes,
			       repeat('y', 100) as exact_fit,
			       repeat('z', 101) as one_over,
			       array_fill(7, array[100000]) as huge_array
			""",
			limits,
			TestContext.CancellationToken);

		IReadOnlyList<QueryCell> row = result.ResultSets.Single().Rows.Single();

		Assert.AreEqual(100, row[0].Text!.Length);
		Assert.IsTrue(row[0].IsTruncated);
		Assert.AreEqual(100, row[1].Text!.Length, "every cell is cut at the same number of characters, whatever its type");
		StringAssert.StartsWith(row[1].Text, @"\xabab");
		Assert.IsTrue(row[1].IsTruncated);
		Assert.AreEqual(100, row[2].Text!.Length);
		Assert.IsFalse(row[2].IsTruncated, "a value exactly at the limit is not truncated");
		Assert.AreEqual(100, row[3].Text!.Length);
		Assert.IsTrue(row[3].IsTruncated, "one character over the limit is truncated");
		Assert.AreEqual(100, row[4].Text!.Length);
		StringAssert.StartsWith(row[4].Text, "{7,7,7");
		Assert.IsTrue(row[4].IsTruncated, "arrays are cut like any other value");
		Assert.IsTrue(result.ResultSets.Single().HasTruncatedCells);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_huge_cell_is_streamed_and_cut_without_being_materialized()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		// Connect once so that the measurement below sees a warm pool and not the TLS handshake.
		_ = await session.ExecuteAsync("select 1", cancellationToken: TestContext.CancellationToken);

		// 50 million characters would cost 100 MB as one .NET string; a three million element array far more as an object graph.
		long before = GC.GetTotalAllocatedBytes(precise: true);
		QueryExecutionResult result = await session.ExecuteAsync(
			"select repeat('x', 50000000) as huge_text, array_fill(7, array[3000000]) as huge_array",
			new QueryLimits { MaxCellLength = 1_000 },
			TestContext.CancellationToken);
		long allocated = GC.GetTotalAllocatedBytes(precise: true) - before;

		IReadOnlyList<QueryCell> row = result.ResultSets.Single().Rows.Single();
		Assert.IsTrue(row[0].IsTruncated);
		Assert.IsTrue(row[1].IsTruncated);
		Assert.AreEqual(1_000, row[0].Text!.Length);

		TestContext.WriteLine($"Allocated {allocated:N0} bytes for cells of 50,000,000 characters and a 3,000,000 element array.");
		Assert.IsLessThan(4L * 1024 * 1024, allocated, "the cells were materialized instead of streamed");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_result_of_a_thousand_rows_is_read_without_handing_work_to_the_thread_pool_for_each_cell()
	{
		const int Runs = 10;
		const string Sql = "select i, 'name ' || i, case when i % 7 = 0 then null else md5(i::text) end, i * 1.25, timestamptz '2024-02-29 13:14:15+00' + i * interval '1 second', i % 3 = 0 from generate_series(1, 1000) i";

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		// A few runs first, so that what is measured is not the connection, the type of each column and the first call of everything.
		for (int i = 0; i < 3; i++)
			_ = await session.ExecuteAsync(Sql, cancellationToken: TestContext.CancellationToken);

		long itemsBefore = ThreadPool.CompletedWorkItemCount;
		long allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);

		for (int i = 0; i < Runs; i++)
		{
			QueryExecutionResult result = await session.ExecuteAsync(Sql, cancellationToken: TestContext.CancellationToken);

			Assert.HasCount(1_000, result.ResultSets.Single().Rows);
		}

		long items = ThreadPool.CompletedWorkItemCount - itemsBefore;
		long allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;

		TestContext.WriteLine($"{items:N0} work items on the thread pool and {allocated:N0} bytes allocated for {Runs} results of 6,000 cells.");

		// The driver's own text reader, read with ReadBlockAsync as the code did, queued two items for each cell: 117,277 here.
		Assert.IsLessThan(Runs * 1_000L, items, $"{items:N0} work items for {Runs * 6_000:N0} cells");

		// The strings and cells of the result are what is allocated (about half a megabyte for a result), not buffers for every cell or row.
		Assert.IsLessThan(Runs * 2L * 1024 * 1024, allocated, $"{allocated:N0} bytes for {Runs * 6_000:N0} cells");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_total_character_budget_limits_rows_even_when_the_row_limit_is_not_reached()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		QueryExecutionResult result = await session.ExecuteAsync(
			"select repeat('z', 1000) from generate_series(1, 1000)",
			new QueryLimits { MaxRows = 1000, MaxTotalCellCharacters = 10_000 },
			TestContext.CancellationToken);

		QueryResultSet set = result.ResultSets.Single();
		Assert.IsTrue(set.RowsTruncated);
		Assert.HasCount(10, set.Rows);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_script_returns_a_result_set_per_row_returning_statement_and_one_total_for_the_rest()
	{
		// Pins what the driver exposes: statements without columns (CREATE, INSERT, UPDATE) are not result sets.
		string table = PgTest.UniqueName("script");

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: true));

		QueryExecutionResult result = await session.ExecuteAsync(
			$"""
			create table {table} (id int primary key, name text);
			insert into {table} values (1, 'a'), (2, 'b'), (3, 'c');
			select id, name from {table} order by id;
			update {table} set name = 'z' where id < 3;
			select count(*) from {table} where name = 'z';
			""",
			cancellationToken: TestContext.CancellationToken);

		Assert.HasCount(2, result.ResultSets);
		Assert.HasCount(3, result.ResultSets[0].Rows);
		Assert.AreEqual("c", result.ResultSets[0].Rows[2][1].Text);
		Assert.AreEqual("2", result.ResultSets[1].Rows.Single()[0].Text);
		Assert.AreEqual(5L, result.RowsAffected, "3 inserted + 2 updated; CREATE TABLE and SELECT do not count");
		Assert.IsFalse(result.CanceledAfterLimit);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task What_one_request_sets_up_in_its_connection_is_gone_in_the_next_because_a_request_gives_its_connection_back_to_the_pool()
	{
		// A temporary table, a setting and a transaction belong to the connection, and the pool resets a connection when it takes it back. A window that is to keep BEGIN of one run
		// until COMMIT of another would need a connection of its own: this pins what the session does today, so that a change of it is a decision and not a surprise.
		string table = PgTest.UniqueName("temp");

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: true, maxConnections: 1));

		_ = await session.ExecuteAsync($"create temp table {table} (id int); set application_name = 'kept_by_the_connection'; begin;", cancellationToken: TestContext.CancellationToken);

		QueryExecutionResult setting = await session.ExecuteAsync("select current_setting('application_name')", cancellationToken: TestContext.CancellationToken);
		Assert.AreNotEqual("kept_by_the_connection", PgTest.Only(setting), "the setting is not there any more");

		PostgreSqlException missing = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ExecuteAsync($"select * from {table}", cancellationToken: TestContext.CancellationToken));
		Assert.AreEqual("42P01", missing.SqlState, "undefined_table: the temporary table went with the connection's state");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_request_in_which_no_statement_returns_columns_has_no_result_set_but_the_count_of_the_changed_rows()
	{
		// The driver leaves its reader on one empty result when nothing returns columns; that is not a result of the request, and a window would show it as a grid with nothing in it.
		string table = PgTest.UniqueName("nocolumns");

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: true));

		QueryExecutionResult created = await session.ExecuteAsync($"create table {table} (id int)", cancellationToken: TestContext.CancellationToken);

		Assert.IsEmpty(created.ResultSets);
		Assert.IsNull(created.RowsAffected, "CREATE TABLE changes no rows");

		QueryExecutionResult inserted = await session.ExecuteAsync($"insert into {table} values (1), (2), (3)", cancellationToken: TestContext.CancellationToken);

		Assert.IsEmpty(inserted.ResultSets);
		Assert.AreEqual(3L, inserted.RowsAffected);
		Assert.IsFalse(inserted.CanceledAfterLimit);

		QueryExecutionResult both = await session.ExecuteAsync($"insert into {table} values (4); delete from {table} where id < 3", cancellationToken: TestContext.CancellationToken);

		Assert.IsEmpty(both.ResultSets);
		Assert.AreEqual(3L, both.RowsAffected, "1 inserted + 2 deleted");

		QueryExecutionResult returning = await session.ExecuteAsync($"insert into {table} values (5) returning id", cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual("5", returning.ResultSets.Single().Rows.Single().Single().Text, "a statement that returns columns is still a result set");
		Assert.AreEqual(1L, returning.RowsAffected);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_select_without_columns_has_nothing_to_show_and_is_no_result_set()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		QueryExecutionResult result = await session.ExecuteAsync("select from generate_series(1, 3)", cancellationToken: TestContext.CancellationToken);

		Assert.IsEmpty(result.ResultSets, "three rows without a value are nothing that a grid can show");
		Assert.IsFalse(result.CanceledAfterLimit);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_select_without_columns_that_is_cut_stays_a_result_because_the_cut_canceled_the_request()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		QueryExecutionResult result = await session.ExecuteAsync(
			"select from generate_series(1, 1000000)",
			new QueryLimits { MaxRows = 5 },
			TestContext.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.CancellationToken);

		QueryResultSet set = result.ResultSets.Single();

		Assert.IsEmpty(set.Columns);
		Assert.IsTrue(set.RowsTruncated);
		Assert.IsTrue(result.CanceledAfterLimit, "a caller that allows writes warns about a cancel that may have discarded changes, whatever the cut result looked like");
		Assert.IsNull(result.RowsAffected);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_failing_statement_discards_the_earlier_statements_of_the_same_call()
	{
		string kept = PgTest.UniqueName("kept");
		string discarded = PgTest.UniqueName("discarded");

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: true));

		// Positive control: the same statements without the failing one are kept, so a missing table below is not a permission problem.
		_ = await session.ExecuteAsync($"create table {kept} (id int); insert into {kept} values (1); select 1", cancellationToken: TestContext.CancellationToken);
		Assert.AreEqual("t", await TableExistsAsync(pg, kept));

		PostgreSqlException failure = await Assert.ThrowsAsync<PostgreSqlException>(() =>
			session.ExecuteAsync($"create table {discarded} (id int); insert into {discarded} values (1); select 1/0", cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual("22012", failure.SqlState);
		Assert.AreEqual("f", await TableExistsAsync(pg, discarded), "the statements before the failing one ran in the same implicit transaction");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_limit_that_cancels_a_running_statement_discards_the_writes_of_the_same_call()
	{
		string finished = PgTest.UniqueName("finished");
		string canceled = PgTest.UniqueName("canceled");

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: true));

		// Positive control: when nothing is canceled the writes are kept and counted.
		QueryExecutionResult complete = await session.ExecuteAsync(
			$"create table {finished} (id int); insert into {finished} values (1), (2); select 1",
			new QueryLimits { MaxRows = 5 },
			TestContext.CancellationToken);
		Assert.IsFalse(complete.CanceledAfterLimit);
		Assert.AreEqual(2L, complete.RowsAffected);
		Assert.AreEqual("t", await TableExistsAsync(pg, finished));

		// The select is still running when the limit cancels it, which aborts the implicit transaction around the whole call.
		QueryExecutionResult result = await session.ExecuteAsync(
			$"create table {canceled} (id int); insert into {canceled} values (1), (2); select generate_series(1::bigint, 10000000000::bigint)",
			new QueryLimits { MaxRows = 5 },
			TestContext.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.CancellationToken);

		Assert.IsTrue(result.CanceledAfterLimit, "callers that allow writes need this flag to warn about discarded changes");
		Assert.IsNull(result.RowsAffected);
		Assert.HasCount(5, result.ResultSets.Single().Rows);
		Assert.AreEqual("f", await TableExistsAsync(pg, canceled), "documented behavior: the cancel rolled the call back");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_number_of_result_sets_is_bounded()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		QueryExecutionResult result = await session.ExecuteAsync(
			"select 1; select 2; select 3",
			new QueryLimits { MaxResultSets = 2 },
			TestContext.CancellationToken);

		Assert.HasCount(2, result.ResultSets);
		Assert.IsTrue(result.ResultSetsTruncated);
		Assert.IsTrue(result.CanceledAfterLimit);

		QueryExecutionResult next = await session.ExecuteAsync("select 9", cancellationToken: TestContext.CancellationToken);
		Assert.AreEqual("9", PgTest.Only(next), "the pooled connection must stay usable after the remaining statements were canceled");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Sessions_are_read_only_by_default_and_writes_must_be_allowed_explicitly()
	{
		string table = PgTest.UniqueName("readonly");
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();

		await using (PostgreSqlSession readOnly = PostgreSqlSession.Create(PgTest.Options(pg)))
		{
			PostgreSqlException refused = await Assert.ThrowsAsync<PostgreSqlException>(() =>
				readOnly.ExecuteAsync($"create table {table} (id int)", cancellationToken: TestContext.CancellationToken));

			Assert.AreEqual(PostgreSqlFailureReason.ServerError, refused.Reason);
			Assert.AreEqual("25006", refused.SqlState, "read_only_sql_transaction");
		}

		await using (PostgreSqlSession writable = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: true)))
		{
			_ = await writable.ExecuteAsync($"create table {table} (id int)", cancellationToken: TestContext.CancellationToken);
			QueryExecutionResult count = await writable.ExecuteAsync($"select count(*) from {table}", cancellationToken: TestContext.CancellationToken);
			Assert.AreEqual("0", PgTest.Only(count));
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_read_only_guard_is_not_a_security_boundary()
	{
		// Documents a limit on purpose: SQL can open an explicitly read-write transaction. Real restrictions belong in the
		// database role's privileges, and the product must say so wherever it offers a read-only mode.
		string table = PgTest.UniqueName("bypass");
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		_ = await session.ExecuteAsync($"begin read write; create table {table} (id int); commit;", cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual("t", await TableExistsAsync(pg, table));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_error_carries_its_SQLSTATE()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		PostgreSqlException failure = await Assert.ThrowsAsync<PostgreSqlException>(() =>
			session.ExecuteAsync("select 1/0", cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(PostgreSqlFailureReason.ServerError, failure.Reason);
		Assert.AreEqual("22012", failure.SqlState, "division_by_zero");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_error_in_the_middle_of_a_stream_is_reported_and_the_connection_stays_usable()
	{
		// Rows 1 to 4 are sent, then the server fails on row 5 while it would otherwise keep streaming for good.
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		Stopwatch stopwatch = Stopwatch.StartNew();
		PostgreSqlException failure = await Assert.ThrowsAsync<PostgreSqlException>(() =>
			session.ExecuteAsync("select 100 / (generate_series(1::bigint, 10000000000::bigint) - 5)", cancellationToken: TestContext.CancellationToken)
				.WaitAsync(TimeSpan.FromSeconds(30), TestContext.CancellationToken));
		stopwatch.Stop();

		Assert.AreEqual("22012", failure.SqlState);
		Assert.IsLessThan(10_000L, stopwatch.ElapsedMilliseconds);

		QueryExecutionResult next = await session.ExecuteAsync("select 3", cancellationToken: TestContext.CancellationToken);
		Assert.AreEqual("3", PgTest.Only(next));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Canceling_the_token_stops_a_long_query_promptly_on_the_server_too()
	{
		const string Fragment = "pg_sleep(61)";

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		Task<QueryExecutionResult> running = session.ExecuteAsync($"select {Fragment}", cancellationToken: cts.Token);

		Assert.IsTrue(await ServerActivity.BecomesActiveAsync(pg, Fragment, TimeSpan.FromSeconds(15)), "the query never started on the server, so canceling it proves nothing");

		Stopwatch stopwatch = Stopwatch.StartNew();
		await cts.CancelAsync();
		await Assert.ThrowsAsync<OperationCanceledException>(() => running.WaitAsync(TimeSpan.FromSeconds(15), TestContext.CancellationToken));
		stopwatch.Stop();

		Assert.IsLessThan(10_000L, stopwatch.ElapsedMilliseconds);
		Assert.IsTrue(await ServerActivity.BecomesIdleAsync(pg, Fragment, TimeSpan.FromSeconds(15)), "the server is still sleeping in the canceled query");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Canceling_the_token_while_a_slow_stream_waits_for_the_next_row_stops_the_statement()
	{
		// One row per 20 ms, so a read is waiting on the network almost all the time: this is the driver's own cancellation path.
		const string Fragment = "generate_series(1, 4999) as slow_stream_marker";

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		Task<QueryExecutionResult> running = session.ExecuteAsync($"select {Fragment}, pg_sleep(0.02)", new QueryLimits { MaxRows = 100_000 }, cts.Token);

		Assert.IsTrue(await ServerActivity.BecomesActiveAsync(pg, "slow_stream_marker", TimeSpan.FromSeconds(15)), "the stream never started");
		await Task.Delay(300, TestContext.CancellationToken);
		Assert.IsFalse(running.IsCompleted, "the stream ended before it could be canceled, so the cancellation below proves nothing");

		Stopwatch stopwatch = Stopwatch.StartNew();
		await cts.CancelAsync();
		await Assert.ThrowsAsync<OperationCanceledException>(() => running.WaitAsync(TimeSpan.FromSeconds(15), TestContext.CancellationToken));
		stopwatch.Stop();

		Assert.IsLessThan(10_000L, stopwatch.ElapsedMilliseconds);
		Assert.IsTrue(await ServerActivity.BecomesIdleAsync(pg, "slow_stream_marker", TimeSpan.FromSeconds(15)), "the server keeps producing rows for a canceled call");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Canceling_the_token_while_buffered_rows_are_being_read_stops_the_statement_instead_of_draining_it()
	{
		// Rows arrive faster than they are consumed, so the token usually fires between reads. The driver does not cancel the
		// statement then (it hands out the next buffered row), and disposing the reader would read the remaining ten billion rows.
		// Eight cells per row keep the client busy: a million rows take seconds, so the row limit cannot end the call first.
		const string Sql = "select g, g, g, g, g, g, g, g from (select generate_series(1::bigint, 10000000000::bigint) as g) fast_stream_marker";

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));
		_ = await session.ExecuteAsync("select 1", cancellationToken: TestContext.CancellationToken);

		using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		Task<QueryExecutionResult> running = session.ExecuteAsync(Sql, new QueryLimits { MaxRows = 1_000_000 }, cts.Token);

		Assert.IsTrue(await ServerActivity.BecomesActiveAsync(pg, "fast_stream_marker", TimeSpan.FromSeconds(15)), "the stream never started");
		Assert.IsFalse(running.IsCompleted, "the call ended before it could be canceled, so the cancellation below proves nothing");

		Stopwatch stopwatch = Stopwatch.StartNew();
		await cts.CancelAsync();
		await Assert.ThrowsAsync<OperationCanceledException>(() => running.WaitAsync(TimeSpan.FromSeconds(20), TestContext.CancellationToken));
		stopwatch.Stop();

		Assert.IsLessThan(10_000L, stopwatch.ElapsedMilliseconds);
		Assert.IsTrue(await ServerActivity.BecomesIdleAsync(pg, "fast_stream_marker", TimeSpan.FromSeconds(15)), "the server keeps producing rows for a canceled call");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_token_canceled_before_the_first_row_never_yields_a_normal_result_even_when_every_row_is_buffered()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		CancelingLogger logger = new(cts, "ReadingResultSet");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, logger: logger));

		// Forty tiny rows arrive with the reader, so reading them needs no further network I/O and the driver has no reason to look at the token.
		await Assert.ThrowsAsync<OperationCanceledException>(() => session.ExecuteAsync("select generate_series(1, 40)", cancellationToken: cts.Token));

		// Positive control: the same call with a token that is not canceled returns its rows (and the logger did not cancel anything else).
		QueryExecutionResult ok = await session.ExecuteAsync("select generate_series(1, 40)", cancellationToken: TestContext.CancellationToken);
		Assert.HasCount(40, ok.ResultSets.Single().Rows);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_token_canceled_before_the_first_row_of_an_endless_stream_stops_the_statement_on_the_server()
	{
		// The cancellation comes from this class's own check, not from the driver, so only an explicit cancel keeps the
		// reader's disposal from reading the remaining ten billion rows.
		const string Fragment = "generate_series(1::bigint, 10000000000::bigint) as endless_stream_marker";

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		CancelingLogger logger = new(cts, "ReadingResultSet");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, logger: logger));

		Stopwatch stopwatch = Stopwatch.StartNew();
		await Assert.ThrowsAsync<OperationCanceledException>(() =>
			session.ExecuteAsync($"select {Fragment}", new QueryLimits { MaxRows = 1_000_000 }, cts.Token).WaitAsync(TimeSpan.FromSeconds(20), TestContext.CancellationToken));
		stopwatch.Stop();

		Assert.IsLessThan(10_000L, stopwatch.ElapsedMilliseconds);
		Assert.IsTrue(await ServerActivity.BecomesIdleAsync(pg, "endless_stream_marker", TimeSpan.FromSeconds(15)), "the server keeps producing rows for a canceled call");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_command_timeout_is_enforced_and_reported_as_a_timeout()
	{
		const string Fragment = "pg_sleep(62)";

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		Stopwatch stopwatch = Stopwatch.StartNew();
		PostgreSqlException failure = await Assert.ThrowsAsync<PostgreSqlException>(() =>
			session.ExecuteAsync($"select {Fragment}", new QueryLimits { CommandTimeout = TimeSpan.FromSeconds(1) }, TestContext.CancellationToken));
		stopwatch.Stop();

		Assert.AreEqual(PostgreSqlFailureReason.Timeout, failure.Reason);
		Assert.IsLessThan(15_000L, stopwatch.ElapsedMilliseconds);
		Assert.IsTrue(await ServerActivity.BecomesIdleAsync(pg, Fragment, TimeSpan.FromSeconds(15)), "a timed-out statement must not keep running on the server");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Disposing_the_session_cancels_a_query_that_is_still_running()
	{
		const string Fragment = "pg_sleep(63)";

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));
		Task<QueryExecutionResult> running = session.ExecuteAsync($"select {Fragment}", cancellationToken: TestContext.CancellationToken);

		Assert.IsTrue(await ServerActivity.BecomesActiveAsync(pg, Fragment, TimeSpan.FromSeconds(15)), "the query never started on the server");

		Stopwatch stopwatch = Stopwatch.StartNew();
		await session.DisposeAsync();
		await Assert.ThrowsAsync<OperationCanceledException>(() => running.WaitAsync(TimeSpan.FromSeconds(15), TestContext.CancellationToken));
		stopwatch.Stop();

		Assert.IsLessThan(10_000L, stopwatch.ElapsedMilliseconds);
		Assert.IsTrue(await ServerActivity.BecomesIdleAsync(pg, Fragment, TimeSpan.FromSeconds(15)), "disposal left the query running on the server");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_disposed_session_refuses_further_use_and_disposal_is_idempotent()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		await session.DisposeAsync();
		await session.DisposeAsync();

		await Assert.ThrowsAsync<ObjectDisposedException>(() => session.ExecuteAsync("select 1", cancellationToken: TestContext.CancellationToken));
		await Assert.ThrowsAsync<ObjectDisposedException>(() => session.ConnectAsync(TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task SQL_text_with_a_NUL_character_is_rejected_before_it_reaches_the_server()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		CapturingLogger logger = new();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, logger: logger));

		ArgumentException rejected = await Assert.ThrowsAsync<ArgumentException>(() =>
			session.ExecuteAsync("select 'a\0b'", cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual("sql", rejected.ParamName);

		// Positive control: the same text without the NUL runs, so the rejection above came from the NUL.
		QueryExecutionResult ok = await session.ExecuteAsync("select 'ab'", cancellationToken: TestContext.CancellationToken);
		Assert.AreEqual("ab", PgTest.Only(ok));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Logs_contain_counts_and_codes_but_never_the_SQL_its_results_or_server_messages()
	{
		const string SecretLiteral = "Synthetic-Literal-QQ7";

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		CapturingLogger logger = new();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, logger: logger));

		QueryExecutionResult ok = await session.ExecuteAsync($"select '{SecretLiteral}' as v", cancellationToken: TestContext.CancellationToken);
		Assert.AreEqual(SecretLiteral, PgTest.Only(ok));

		_ = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ExecuteAsync($"select '{SecretLiteral}'::int", cancellationToken: TestContext.CancellationToken));

		string logs = logger.AllText;
		Assert.DoesNotContain(SecretLiteral, logs, StringComparison.Ordinal, "neither the SQL text, nor a result value, nor the server's error message (which quotes the input) may be logged");
		StringAssert.Contains(logs, "22P02", "the failure itself must still be logged by SQLSTATE, otherwise the assertion above proves nothing");
		StringAssert.Contains(logs, "Query finished", "successful queries must still be logged by their counts");
	}

	/// <summary>Asks the server, through psql, whether a table exists. "t" or "f".</summary>
	private static async Task<string> TableExistsAsync(PostgreSqlFixture pg, string table)
	{
		string output = await pg.RunPsqlAsync(
			$"select to_regclass('public.{table}') is not null",
			user: PostgreSqlFixture.AppUser,
			database: PostgreSqlFixture.DatabaseName);
		return output.Trim();
	}
}
