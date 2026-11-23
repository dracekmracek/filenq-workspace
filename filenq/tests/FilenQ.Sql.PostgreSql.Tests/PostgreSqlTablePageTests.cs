// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Globalization;
using FilenQ.TestSupport;

namespace FilenQ.Sql.PostgreSql.Tests;

/// <summary>
/// The pages of a table that a SQL window shows when someone opens it, read from a real server: what a page holds, in which order, where it ends, what it may not do to the server and to the session,
/// and what it says when the relation cannot be read. Every test makes its own schema.
/// </summary>
[TestClass]
public sealed class PostgreSqlTablePageTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_pages_of_a_table_with_a_primary_key_follow_the_key_and_cover_every_row_once()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);

		// The key is (b, a) and the columns are declared as a, b, so that the order of the key and the order of the columns can be told apart. The rows go in at random.
		_ = await scope.RunAsync($"""
			create table {scope.Q("t")} (a int, b int, note text, primary key (b, a));
			insert into {scope.Q("t")} select a, b, 'row ' || (b * 5 + a) from generate_series(0, 4) a, generate_series(0, 4) b order by random();
			""");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		List<string> seen = [];
		List<bool> more = [];
		long offset = 0;
		PostgreSqlTablePage page;
		do
		{
			page = await ReadAsync(session, scope, "t", offset, 10);
			Assert.AreEqual(offset, page.Offset);
			Assert.AreEqual(10, page.PageSize);
			Assert.IsGreaterThan(TimeSpan.Zero, page.Elapsed);
			Assert.IsLessThan(TimeSpan.FromSeconds(30), page.Elapsed);
			Assert.AreEqual(PostgreSqlPageOrder.PrimaryKey, page.Order);
			CollectionAssert.AreEqual(new[] { "b", "a" }, page.OrderColumns.ToArray(), "in the order of the key, which is not the order of the columns");
			CollectionAssert.AreEqual(new[] { "a", "b", "note" }, page.Result.Columns.Select(static column => column.Name).ToArray());
			seen.AddRange(KeyedRows(page));
			more.Add(page.HasMore);
			Assert.AreEqual(offset + page.Result.Rows.Count, page.NextOffset);
			offset = page.NextOffset;
		}
		while (page.HasMore);

		CollectionAssert.AreEqual(new[] { true, true, false }, more);
		string[] expected = [.. from b in Enumerable.Range(0, 5) from a in Enumerable.Range(0, 5) select $"{b}/{a}/row {b * 5 + a}"];
		CollectionAssert.AreEqual(expected, seen, "every row once, by b and then by a");
		Assert.AreEqual(25L, offset);

		Assert.IsFalse((await ReadAsync(session, scope, "t", 0, 25)).HasMore, "a page that ends where the table ends has nothing after it");
		Assert.IsTrue((await ReadAsync(session, scope, "t", 0, 24)).HasMore);
		PostgreSqlTablePage middle = await ReadAsync(session, scope, "t", 3, 4);
		CollectionAssert.AreEqual(expected.Skip(3).Take(4).ToArray(), KeyedRows(middle).ToArray());
		Assert.AreEqual(7L, middle.NextOffset);
		Assert.IsTrue(middle.HasMore);

		PostgreSqlTablePage beyond = await ReadAsync(session, scope, "t", 25, 10);
		Assert.IsEmpty(beyond.Result.Rows);
		Assert.IsFalse(beyond.HasMore);
		Assert.HasCount(3, beyond.Result.Columns, "the columns are there when the rows are not");
		Assert.AreEqual(25L, beyond.NextOffset);
		Assert.IsEmpty((await ReadAsync(session, scope, "t", PostgreSqlTablePageLimits.MaxOffset, 1)).Result.Rows, "the furthest offset that is accepted is a page with nothing in it");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_table_without_a_primary_key_is_read_in_the_order_of_its_file_and_says_it_has_no_order()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		// A unique index is not a primary key: it does not say which order the pages follow.
		_ = await scope.RunAsync($"create table {scope.Q("t")} (id int, v text); create unique index on {scope.Q("t")} (id); insert into {scope.Q("t")} select i, 'v' || i from generate_series(1, 30) i");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		List<string> seen = [];
		List<bool> more = [];
		long offset = 0;
		PostgreSqlTablePage page;
		do
		{
			page = await ReadAsync(session, scope, "t", offset, 10);
			Assert.AreEqual(PostgreSqlPageOrder.None, page.Order);
			Assert.IsEmpty(page.OrderColumns);
			seen.AddRange(Texts(page, 0));
			more.Add(page.HasMore);
			offset = page.NextOffset;
		}
		while (page.HasMore);

		CollectionAssert.AreEqual(new[] { true, true, false }, more);
		CollectionAssert.AreEqual(Enumerable.Range(1, 30).Select(static i => i.ToString(CultureInfo.InvariantCulture)).ToArray(), seen, "every row once, as the file has them");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_view_a_materialized_view_and_a_partitioned_table_are_read_like_a_table_and_a_foreign_table_is_asked_for_its_rows()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		string wrapper = PgTest.UniqueName("fdw");
		string server = PgTest.UniqueName("srv");
		try
		{
			_ = await scope.RunAsAdminAsync($"create foreign data wrapper {wrapper}; create server {server} foreign data wrapper {wrapper}; grant usage on foreign server {server} to {PostgreSqlFixture.AppUser}");
			_ = await scope.RunAsync($"""
				create table {scope.Q("base")} (id int primary key, name text);
				insert into {scope.Q("base")} values (3, 'c'), (1, 'a'), (2, 'b');
				create view {scope.Q("v")} as select id, name from {scope.Q("base")};
				create materialized view {scope.Q("m")} as select id from {scope.Q("base")};
				create table {scope.Q("parted")} (id int, region text, primary key (id, region)) partition by list (region);
				create table {scope.Q("p1")} partition of {scope.Q("parted")} for values in ('a');
				create table {scope.Q("p2")} partition of {scope.Q("parted")} for values in ('b');
				insert into {scope.Q("parted")} values (2, 'b'), (1, 'b'), (1, 'a');
				create foreign table {scope.Q("f")} (id int) server {server};
				""");
			await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

			PostgreSqlTablePage view = await ReadAsync(session, scope, "v");
			Assert.AreEqual(PostgreSqlPageOrder.None, view.Order, "a view has no key");
			CollectionAssert.AreEquivalent(new[] { "1", "2", "3" }, Texts(view, 0));
			CollectionAssert.AreEqual(new[] { "id", "name" }, view.Result.Columns.Select(static column => column.Name).ToArray());

			PostgreSqlTablePage materialized = await ReadAsync(session, scope, "m");
			Assert.AreEqual(PostgreSqlPageOrder.None, materialized.Order);
			CollectionAssert.AreEquivalent(new[] { "1", "2", "3" }, Texts(materialized, 0));

			PostgreSqlTablePage parted = await ReadAsync(session, scope, "parted");
			Assert.AreEqual(PostgreSqlPageOrder.PrimaryKey, parted.Order, "the key of a partitioned table is the key of its pages");
			CollectionAssert.AreEqual(new[] { "id", "region" }, parted.OrderColumns.ToArray());
			CollectionAssert.AreEqual(new[] { "1/a", "1/b", "2/b" }, parted.Result.Rows.Select(static row => $"{row[0].Text}/{row[1].Text}").ToArray(), "across the partitions, by the key");
			CollectionAssert.AreEqual(new[] { "1" }, Texts(await ReadAsync(session, scope, "p1"), 0), "a partition is a table of its own");

			// The wrapper of the test has no handler, so the server cannot read the foreign table. That it is asked at all is what is tested: a relation of this kind is not taken for a missing one.
			PostgreSqlException failure = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ReadTablePageAsync(scope.Name, "f", 0, 10, Token));
			Assert.AreEqual(PostgreSqlFailureReason.ServerError, failure.Reason);
			Assert.Contains("handler", failure.Message, StringComparison.OrdinalIgnoreCase);
		}
		finally
		{
			_ = await scope.RunAsAdminAsync($"drop schema if exists {PostgreSqlIdentifier.Quote(scope.Name)} cascade; drop server if exists {server} cascade; drop foreign data wrapper if exists {wrapper} cascade");
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task What_is_not_a_table_or_a_view_or_is_not_there_is_no_page()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		_ = await scope.RunAsync($"""
			create table {scope.Q("t")} (id serial primary key, doc text);
			create index i_doc on {scope.Q("t")} (doc);
			create sequence {scope.Q("s1")};
			create type {scope.Q("pair")} as (a int, b int);
			insert into {scope.Q("t")} (doc) values ('x');
			""");
		string toast = (await scope.RunAsync($"select reltoastrelid::regclass::text from pg_class where oid = '{scope.Q("t")}'::regclass")).Trim();
		Assert.StartsWith("pg_toast.pg_toast_", toast, StringComparison.Ordinal, "the table has a TOAST table, which is a relation of the catalog that is not listed");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		Assert.IsNotNull(await session.ReadTablePageAsync(scope.Name, "t", 0, 10, Token), "control: the table is there");
		Assert.IsNull(await session.ReadTablePageAsync(scope.Name, "t_id_seq", 0, 10, Token), "a sequence");
		Assert.IsNull(await session.ReadTablePageAsync(scope.Name, "s1", 0, 10, Token), "a sequence");
		Assert.IsNull(await session.ReadTablePageAsync(scope.Name, "t_pkey", 0, 10, Token), "an index");
		Assert.IsNull(await session.ReadTablePageAsync(scope.Name, "i_doc", 0, 10, Token), "an index");
		Assert.IsNull(await session.ReadTablePageAsync(scope.Name, "pair", 0, 10, Token), "a composite type");
		Assert.IsNull(await session.ReadTablePageAsync("pg_toast", toast["pg_toast.".Length..], 0, 10, Token), "a TOAST table");
		Assert.IsNull(await session.ReadTablePageAsync(scope.Name, "missing", 0, 10, Token), "no such relation");
		Assert.IsNull(await session.ReadTablePageAsync("missing_" + scope.Name, "t", 0, 10, Token), "no such schema");
		Assert.IsNull(await session.ReadTablePageAsync(scope.Name, "T", 0, 10, Token), "names are exact: this is not the table t");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Names_that_would_break_out_of_a_statement_are_only_ever_names()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		string victim = "victim_" + Guid.NewGuid().ToString("N")[..12];
		string schemaName = "h\"s\";--'\\@limit " + Guid.NewGuid().ToString("N")[..12];
		string hostile = $"t\"; drop table public.{victim}; --";
		await using TestSchema scope = await TestSchema.CreateAsync(pg, schemaName);
		try
		{
			_ = await scope.RunAsync($"create table public.{victim} (a int); insert into public.{victim} values (1)");
			_ = await scope.RunAsync($"""
				create table {scope.Q(hostile)} ("id""x" int, "@offset" int, "$1" text, ":p" text, "@limit" int, primary key ("@offset", "id""x"));
				insert into {scope.Q(hostile)} values (3, 1, 'c', 'z', 0), (1, 2, 'a', 'y', 0), (2, 1, 'b', 'x', 0);
				""");
			await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

			PostgreSqlTablePage page = await ReadAsync(session, scope, hostile, 0, 2);

			CollectionAssert.AreEqual(new[] { "@offset", "id\"x" }, page.OrderColumns.ToArray(), "a key column with quotes and a mark of a parameter in its name");
			CollectionAssert.AreEqual(new[] { "id\"x", "@offset", "$1", ":p", "@limit" }, page.Result.Columns.Select(static column => column.Name).ToArray());
			CollectionAssert.AreEqual(new[] { "2", "3" }, Texts(page, 0), "by (@offset, id\"x\"): (1, 2), (1, 3), (2, 1); the page has the first two");
			Assert.IsTrue(page.HasMore);
			Assert.AreEqual("1", (await scope.RunAsync($"select count(*) from public.{victim}")).Trim(), "the table that the name asks to drop is still there");

			// Names that are legal and awkward: keywords, capitals, dots, spaces, text of other scripts, a character outside the basic plane.
			string[] awkward = ["select", "Mixed Case", "a.b", "with space", "tabulka \u010De\u0161tina \u65E5\u672C\u8A9E", "emoji \uD83D\uDE00", "back\\slash", "it's", "%_!"];
			foreach (string name in awkward)
			{
				_ = await scope.RunAsync($"create table {scope.Q(name)} (id int primary key); insert into {scope.Q(name)} values (7)");
				CollectionAssert.AreEqual(new[] { "7" }, Texts(await ReadAsync(session, scope, name), 0), name);
			}
		}
		finally
		{
			_ = await scope.RunAsAdminAsync($"drop table if exists public.{victim}");
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_page_is_read_in_a_transaction_that_cannot_write_and_waits_two_seconds_for_a_lock_and_leaves_the_connection_as_it_was()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);

		// A view that reports the settings it is read with: the settings of the page are the ones the statement of the page sees.
		_ = await scope.RunAsync($"""
			create view {scope.Q("settings")} as select
				current_setting('transaction_read_only') as read_only,
				current_setting('lock_timeout') as lock_timeout,
				current_setting('synchronize_seqscans') as seqscans,
				current_setting('transaction_isolation') as isolation;
			""");

		// One connection and a session that allows writes, so that "as it was" can be looked at on the same connection.
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: true, maxConnections: 1));
		Assert.AreEqual("off", PgTest.Only(await session.ExecuteAsync("show transaction_read_only", cancellationToken: Token)), "control: this session may write");

		PostgreSqlTablePage page = await ReadAsync(session, scope, "settings");

		CollectionAssert.AreEqual(new[] { "on", "2s", "off", "read committed" }, page.Result.Rows.Single().Select(static cell => cell.Text).ToArray());
		Assert.AreEqual("off", PgTest.Only(await session.ExecuteAsync("show transaction_read_only", cancellationToken: Token)), "the connection goes back to the pool as it was: it may write");
		Assert.AreEqual("0", PgTest.Only(await session.ExecuteAsync("show lock_timeout", cancellationToken: Token)));
		Assert.AreEqual("on", PgTest.Only(await session.ExecuteAsync("show synchronize_seqscans", cancellationToken: Token)));

		await using PostgreSqlSession readOnly = PostgreSqlSession.Create(PgTest.Options(pg));
		Assert.AreEqual("on", Texts(await ReadAsync(readOnly, scope, "settings"), 0).Single(), "and a session that does not allow writes reads in the same way");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_view_that_would_write_cannot_write_when_it_is_read_as_a_page_in_a_session_that_allows_writes()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		_ = await scope.RunAsync($"""
			create table {scope.Q("log")} (n int);
			create function {scope.Q("w")}() returns int language sql volatile as $$ insert into {scope.Q("log")} values (1) returning n $$;
			create view {scope.Q("v")} as select {scope.Q("w")}() as x;
			""");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: true));

		_ = await session.ExecuteAsync($"select * from {scope.Q("v")}", cancellationToken: Token);
		Assert.AreEqual("1", (await scope.RunAsync($"select count(*) from {scope.Q("log")}")).Trim(), "control: a statement of a person in this session writes through the view");

		PostgreSqlException failure = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ReadTablePageAsync(scope.Name, "v", 0, 10, Token));

		Assert.AreEqual(PostgreSqlFailureReason.ServerError, failure.Reason);
		Assert.AreEqual("25006", failure.SqlState, "read-only transaction");
		Assert.AreEqual("1", (await scope.RunAsync($"select count(*) from {scope.Q("log")}")).Trim(), "the page wrote nothing");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_page_that_the_budget_of_characters_cuts_short_starts_the_next_page_after_its_last_row_and_the_rest_is_not_downloaded()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		_ = await scope.RunAsync($"create table {scope.Q("big")} (id int primary key, payload text); insert into {scope.Q("big")} select i, repeat('x', 5000) from generate_series(1, 1500) i");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, maxConnections: 1));

		List<int> ids = [];
		List<int> sizes = [];
		long offset = 0;
		PostgreSqlTablePage page;
		do
		{
			page = await ReadAsync(session, scope, "big", offset, 1_000);
			sizes.Add(page.Result.Rows.Count);
			ids.AddRange(Texts(page, 0).Select(static id => int.Parse(id, CultureInfo.InvariantCulture)));
			Assert.AreEqual(offset + page.Result.Rows.Count, page.NextOffset, "the next page starts after the last row this page has, not a page size further");
			Assert.IsTrue(page.Result.HasTruncatedCells, "the cells are cut at their own bound");
			offset = page.NextOffset;
		}
		while (page.HasMore);

		Assert.HasCount(2, sizes, "the first page is cut short by the budget, the second holds the rest");
		Assert.IsGreaterThan(900, sizes[0]);
		Assert.IsLessThan(1_000, sizes[0], "fewer rows than were asked for, because the cells together are too long");
		CollectionAssert.AreEqual(Enumerable.Range(1, 1500).ToArray(), ids, "no row is missed or shown twice where the first page ends");
		Assert.IsTrue(await ServerActivity.BecomesIdleAsync(pg, scope.Name, TimeSpan.FromSeconds(10)), "the server is not still sending the rows that were left out");
		Assert.AreEqual("1", PgTest.Only(await session.ExecuteAsync("select 1", cancellationToken: Token)), "the only connection of the pool is usable");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_rest_of_a_page_that_the_budget_of_characters_cut_short_is_not_waited_for()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);

		// A view that makes its rows slowly, ten cells of 4,096 characters to a row, so that the budget is spent after about a hundred rows, in two seconds, while the thousand rows that the page asks for
		// would take twenty. A set-returning function in the select list streams its rows; in FROM it would be made to the end first.
		string cells = string.Join(", ", Enumerable.Range(1, 10).Select(static i => $"repeat('x', 5000) as c{i}"));
		_ = await scope.RunAsync($"create view {scope.Q("wide")} as select generate_series(1, 1000000) as id, {cells}, pg_sleep(0.02)::text as s");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		Stopwatch stopwatch = Stopwatch.StartNew();
		PostgreSqlTablePage page = await ReadAsync(session, scope, "wide", 0, 1_000);
		TimeSpan took = stopwatch.Elapsed;

		Assert.IsGreaterThan(80, page.Result.Rows.Count, "the budget is spent after about a hundred rows");
		Assert.IsLessThan(120, page.Result.Rows.Count);
		Assert.IsTrue(page.HasMore);
		Assert.IsLessThan(TimeSpan.FromSeconds(10), took, "the rows that were left out were not waited for");
		Assert.IsTrue(await ServerActivity.BecomesIdleAsync(pg, scope.Name, TimeSpan.FromSeconds(10)), "the statement was stopped on the server");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Cells_print_as_the_server_prints_them_and_a_long_cell_is_cut_and_marked()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		_ = await scope.RunAsync($"""
			create type {scope.Q("mood")} as enum ('sad', 'ok');
			create table {scope.Q("c")} (id int primary key, long_text text, nothing text, bytes bytea, arr int[], doc jsonb, num numeric, span interval, moment timestamptz, day date, feeling {scope.Q("mood")});
			insert into {scope.Q("c")} values (1, repeat(E'\u00e9', 10000), null, '\x00ff', array[1, null], jsonb_build_object('a', 1), 'NaN', '1 mon 2 days', 'infinity', '0044-03-15 BC', 'ok');
			""");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		PostgreSqlTablePage page = await ReadAsync(session, scope, "c");

		QueryCell[] row = [.. page.Result.Rows.Single()];
		Assert.AreEqual(4_096, row[1].Text?.Length);
		Assert.IsTrue(row[1].IsTruncated);
		Assert.IsTrue(page.Result.HasTruncatedCells);
		Assert.IsTrue(row[2].IsNull, "NULL is not an empty text");
		CollectionAssert.AreEqual(
			new[] { "1", "\\x00ff", "{1,NULL}", "{\"a\": 1}", "NaN", "1 mon 2 days", "infinity", "0044-03-15 BC", "ok" },
			row.Where(static (_, i) => i is not (1 or 2)).Select(static cell => cell.Text).ToArray(),
			"what psql prints");
		CollectionAssert.AreEqual(
			new[] { "integer", "text", "text", "bytea", "integer[]", "jsonb", "numeric", "interval", "timestamp with time zone", "date", $"{scope.Name}.mood" },
			page.Result.Columns.Select(static column => column.DataTypeName).ToArray());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_huge_cell_in_a_page_is_streamed_and_cut_without_being_materialized()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		_ = await scope.RunAsync($"create view {scope.Q("huge")} as select repeat('x', 50000000) as huge_text, array_fill(7, array[3000000]) as huge_array");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		// Connect once so that the measurement below sees a warm pool and not the TLS handshake.
		_ = await session.ExecuteAsync("select 1", cancellationToken: Token);

		// 50 million characters would cost 100 MB as one .NET string, and the row that holds them at least as much in the buffer of a driver that does not stream; a three million element array far more
		// as an object graph.
		long before = GC.GetTotalAllocatedBytes(precise: true);
		PostgreSqlTablePage page = await ReadAsync(session, scope, "huge");
		long allocated = GC.GetTotalAllocatedBytes(precise: true) - before;

		QueryCell[] row = [.. page.Result.Rows.Single()];
		Assert.IsTrue(row[0].IsTruncated);
		Assert.IsTrue(row[1].IsTruncated);
		Assert.AreEqual(4_096, row[0].Text!.Length);

		TestContext.WriteLine($"Allocated {allocated:N0} bytes for a page of cells of 50,000,000 characters and a 3,000,000 element array.");
		Assert.IsLessThan(4L * 1024 * 1024, allocated, "the cells were materialized instead of streamed");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_type_created_after_connecting_is_unnamed_in_the_first_page_and_named_afterwards()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);

		// One physical connection, so that "the next page" is the connection that met the unknown type.
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, maxConnections: 1));
		_ = await session.ExecuteAsync("select 1", cancellationToken: Token);
		_ = await scope.RunAsync($"create type {scope.Q("mood")} as enum ('sad', 'ok'); create table {scope.Q("t")} (id int primary key, feeling {scope.Q("mood")}); insert into {scope.Q("t")} values (1, 'ok')");

		PostgreSqlTablePage first = await ReadAsync(session, scope, "t");
		Assert.AreEqual("ok", first.Result.Rows.Single()[1].Text, "the value is right");
		Assert.AreEqual(QueryColumn.UnknownDataTypeName, first.Result.Columns[1].DataTypeName, "the driver has not seen the type, and the label says so");
		Assert.AreEqual("integer", first.Result.Columns[0].DataTypeName);

		PostgreSqlTablePage second = await ReadAsync(session, scope, "t");
		Assert.AreEqual($"{scope.Name}.mood", second.Result.Columns[1].DataTypeName, "the session loaded the catalog again after the page that met the type");

		// A page whose only column is of a type that the driver has not seen is enough: what makes the session load the catalog again is an unknown column, not the lack of a known one.
		_ = await scope.RunAsync($"create type {scope.Q("tone")} as enum ('low', 'high'); create table {scope.Q("only")} (pitch {scope.Q("tone")}); insert into {scope.Q("only")} values ('low')");

		PostgreSqlTablePage third = await ReadAsync(session, scope, "only");
		Assert.AreEqual(QueryColumn.UnknownDataTypeName, third.Result.Columns.Single().DataTypeName);

		PostgreSqlTablePage fourth = await ReadAsync(session, scope, "only");
		Assert.AreEqual($"{scope.Name}.tone", fourth.Result.Columns.Single().DataTypeName, "the page that had nothing but the unknown type loaded the catalog again");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_relation_that_another_session_holds_locked_is_reported_in_seconds_and_the_page_comes_back_with_the_commit()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		_ = await scope.RunAsync($"create table {scope.Q("t")} (a int primary key); insert into {scope.Q("t")} values (1)");
		CapturingLogger logger = new();
		await using PostgreSqlSession reader = PostgreSqlSession.Create(PgTest.Options(pg, maxConnections: 1, logger: logger));
		await using PostgreSqlSession writer = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: true, dedicated: true));
		_ = await writer.ConnectAsync(Token);

		// A change of the structure keeps the table exclusively locked until its commit, and a select waits for that.
		_ = await writer.ExecuteAsync("begin", cancellationToken: Token);
		_ = await writer.ExecuteAsync($"alter table {scope.Q("t")} add column b text", cancellationToken: Token);

		Stopwatch stopwatch = Stopwatch.StartNew();
		PostgreSqlException failure = await Assert.ThrowsAsync<PostgreSqlException>(() => reader.ReadTablePageAsync(scope.Name, "t", 0, 10, Token));
		TimeSpan took = stopwatch.Elapsed;

		Assert.AreEqual(PostgreSqlFailureReason.ServerError, failure.Reason);
		Assert.AreEqual("55P03", failure.SqlState);
		Assert.IsNotNull(failure.InnerException, "what the server said stays with the failure");
		Assert.Contains("Another session holds a lock", failure.Message, StringComparison.Ordinal);
		Assert.IsGreaterThan(TimeSpan.FromMilliseconds(1_500), took, "it waited for the lock");
		Assert.IsLessThan(TimeSpan.FromSeconds(10), took, "and gave up after its own timeout, not after the one of a command");
		Assert.HasCount(1, logger.Messages.Where(static message => message.Contains("operation failed: ServerError, SQLSTATE 55P03", StringComparison.Ordinal)), "the failure is logged with its SQLSTATE");
		Assert.DoesNotContain(scope.Name, logger.AllText, StringComparison.Ordinal);
		Assert.AreEqual("0", PgTest.Only(await reader.ExecuteAsync("show lock_timeout", cancellationToken: Token)), "the timeout ended with the request; the only connection of the pool is back as it was");

		_ = await writer.ExecuteAsync("commit", cancellationToken: Token);
		PostgreSqlTablePage after = await ReadAsync(reader, scope, "t");

		CollectionAssert.AreEqual(new[] { "a", "b" }, after.Result.Columns.Select(static column => column.Name).ToArray(), "with the lock gone, the page is there, with the column of the change");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_page_that_waits_for_a_lock_on_the_server_is_canceled_by_its_caller_at_once_and_the_session_goes_on()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		_ = await scope.RunAsync($"create table {scope.Q("t")} (a int primary key)");
		string application = PgTest.UniqueName("cancel");
		await using PostgreSqlSession reader = PostgreSqlSession.Create(PgTest.Options(pg, applicationName: application));
		await using PostgreSqlSession writer = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: true, dedicated: true));
		_ = await writer.ConnectAsync(Token);
		_ = await writer.ExecuteAsync("begin", cancellationToken: Token);
		_ = await writer.ExecuteAsync($"alter table {scope.Q("t")} add column b text", cancellationToken: Token);

		using CancellationTokenSource canceling = CancellationTokenSource.CreateLinkedTokenSource(Token);
		Task<PostgreSqlTablePage?> request = reader.ReadTablePageAsync(scope.Name, "t", 0, 10, canceling.Token);
		Assert.IsTrue(await ServerActivity.BecomesWaitingForLockAsync(pg, application, TimeSpan.FromSeconds(10)), "the request never waited for the lock, so there is nothing to cancel");

		// The request gives up by itself after two seconds, and with the caller's cancellation unheard it would end as canceled all the same, only later.
		Stopwatch stopwatch = Stopwatch.StartNew();
		await canceling.CancelAsync();
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => request);

		Assert.IsLessThan(TimeSpan.FromMilliseconds(1_500), stopwatch.Elapsed, "the cancellation reached the server");
		Assert.IsTrue(await ServerActivity.StopsWaitingForLockAsync(pg, application, TimeSpan.FromSeconds(10)), "the server went on waiting for a lock that nobody wants any more");

		_ = await writer.ExecuteAsync("rollback", cancellationToken: Token);
		Assert.IsEmpty((await ReadAsync(reader, scope, "t")).Result.Rows, "the session goes on");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_connection_that_the_server_ends_in_the_middle_of_a_page_is_the_failure_that_the_caller_gets_and_the_pool_goes_on()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		string slow = PgTest.UniqueName("trickle");

		// Rows that arrive twenty to the second, so that the page is being read when the server ends the connection.
		_ = await scope.RunAsync($"create view {scope.Q(slow)} as select generate_series(1, 1000000) as id, pg_sleep(0.05)::text as s");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, maxConnections: 1));

		Task<PostgreSqlTablePage?> request = session.ReadTablePageAsync(scope.Name, slow, 0, 1_000, Token);
		Assert.IsTrue(await ServerActivity.BecomesActiveAsync(pg, slow, TimeSpan.FromSeconds(15)), "the statement never started on the server");

		await Task.Delay(400, Token);

		string backend = (await pg.RunPsqlAsync($"select pid from pg_stat_activity where state = 'active' and pid <> pg_backend_pid() and query like '%{slow}%'")).Trim();
		await ServerActivity.TerminateAsync(pg, int.Parse(backend, CultureInfo.InvariantCulture));

		PostgreSqlException failure = await Assert.ThrowsAsync<PostgreSqlException>(() => request.WaitAsync(TimeSpan.FromSeconds(15), Token));

		TestContext.WriteLine($"{failure.Reason}: {failure.Message} ({failure.SqlState})");
		Assert.AreEqual("57P01", failure.SqlState, "the failure is what the server said when it ended the connection, and not something that came of closing the reader afterwards");
		Assert.AreEqual(PostgreSqlFailureReason.ServerError, failure.Reason);
		Assert.AreEqual("1", PgTest.Only(await session.ExecuteAsync("select 1", cancellationToken: Token)), "the only connection of the pool was replaced");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_page_that_takes_long_on_the_server_is_canceled_by_its_caller_and_the_statement_stops()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		string slow = PgTest.UniqueName("slow");
		_ = await scope.RunAsync($"create view {scope.Q(slow)} as select pg_sleep(60)::text as s");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		using CancellationTokenSource canceling = CancellationTokenSource.CreateLinkedTokenSource(Token);
		Task<PostgreSqlTablePage?> request = session.ReadTablePageAsync(scope.Name, slow, 0, 10, canceling.Token);
		Assert.IsTrue(await ServerActivity.BecomesActiveAsync(pg, slow, TimeSpan.FromSeconds(15)), "the statement never started on the server, so canceling it proves nothing");

		Stopwatch stopwatch = Stopwatch.StartNew();
		await canceling.CancelAsync();
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => request.WaitAsync(TimeSpan.FromSeconds(15), Token));

		Assert.IsLessThan(TimeSpan.FromSeconds(10), stopwatch.Elapsed);
		Assert.IsTrue(await ServerActivity.BecomesIdleAsync(pg, slow, TimeSpan.FromSeconds(15)), "the statement was stopped on the server and not left to run for a minute");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_page_that_is_read_with_the_caller_is_not_asked_for_anything_that_cannot_be_a_page()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		_ = await scope.RunAsync($"create table {scope.Q("t")} (a int primary key); insert into {scope.Q("t")} select i from generate_series(1, 1000) i");
		string application = PgTest.UniqueName("args");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, applicationName: application));

		await AssertRefusedAsync<ArgumentException>(() => session.ReadTablePageAsync("", "t", 0, 10, Token), "schema");
		await AssertRefusedAsync<ArgumentException>(() => session.ReadTablePageAsync("s\0", "t", 0, 10, Token), "schema");
		await AssertRefusedAsync<ArgumentException>(() => session.ReadTablePageAsync("s\uD83D", "t", 0, 10, Token), "schema");
		await AssertRefusedAsync<ArgumentNullException>(() => session.ReadTablePageAsync(null!, "t", 0, 10, Token), "schema");
		await AssertRefusedAsync<ArgumentException>(() => session.ReadTablePageAsync("s", "", 0, 10, Token), "relation");
		await AssertRefusedAsync<ArgumentException>(() => session.ReadTablePageAsync("s", "t\0", 0, 10, Token), "relation");
		await AssertRefusedAsync<ArgumentException>(() => session.ReadTablePageAsync("s", "\uDE00t", 0, 10, Token), "relation");
		await AssertRefusedAsync<ArgumentNullException>(() => session.ReadTablePageAsync("s", null!, 0, 10, Token), "relation");
		await AssertRefusedAsync<ArgumentOutOfRangeException>(() => session.ReadTablePageAsync("s", "t", -1, 10, Token), "offset");
		await AssertRefusedAsync<ArgumentOutOfRangeException>(() => session.ReadTablePageAsync("s", "t", 1_000_000_000_000_001L, 10, Token), "offset");
		await AssertRefusedAsync<ArgumentOutOfRangeException>(() => session.ReadTablePageAsync("s", "t", long.MaxValue, 10, Token), "offset");
		await AssertRefusedAsync<ArgumentOutOfRangeException>(() => session.ReadTablePageAsync("s", "t", 0, 0, Token), "pageSize");
		await AssertRefusedAsync<ArgumentOutOfRangeException>(() => session.ReadTablePageAsync("s", "t", 0, -5, Token), "pageSize");
		await AssertRefusedAsync<ArgumentOutOfRangeException>(() => session.ReadTablePageAsync("s", "t", 0, 1_001, Token), "pageSize");
		Assert.AreEqual(0, await ServerActivity.CountBackendsAsync(pg, application), "nothing was sent: no connection was made");

		Assert.HasCount(1, (await ReadAsync(session, scope, "t", 0, 1)).Result.Rows, "the smallest page");
		Assert.HasCount(1_000, (await ReadAsync(session, scope, "t", 0, 1_000)).Result.Rows, "the largest page");
		Assert.IsEmpty((await ReadAsync(session, scope, "t", 1_000_000_000_000_000L, 1)).Result.Rows, "the furthest offset");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_disposed_session_and_a_dedicated_session_with_no_connection_to_spare_refuse_a_page()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		_ = await scope.RunAsync($"create table {scope.Q("t")} (a int primary key)");

		PostgreSqlSession closed = PostgreSqlSession.Create(PgTest.Options(pg));
		await closed.DisposeAsync();
		_ = await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => closed.ReadTablePageAsync(scope.Name, "t", 0, 10, Token));

		await using PostgreSqlSession tight = PostgreSqlSession.Create(PgTest.Options(pg, dedicated: true, maxConnections: 1));
		_ = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => tight.ReadTablePageAsync(scope.Name, "t", 0, 10, Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_page_beside_the_transaction_of_a_person_sees_only_what_is_committed_and_does_not_disturb_the_transaction()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		_ = await scope.RunAsync($"create table {scope.Q("t")} (a int primary key); insert into {scope.Q("t")} values (1)");
		await using PostgreSqlSession person = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: true, dedicated: true));
		_ = await person.ConnectAsync(Token);
		_ = await person.ExecuteAsync("begin", cancellationToken: Token);
		_ = await person.ExecuteAsync($"insert into {scope.Q("t")} values (2)", cancellationToken: Token);
		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, person.TransactionState);

		PostgreSqlTablePage during = await ReadAsync(person, scope, "t");

		CollectionAssert.AreEqual(new[] { "1" }, Texts(during, 0), "the page does not see what the transaction has not committed");
		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, person.TransactionState, "and does not disturb it");

		_ = await person.ExecuteAsync("commit", cancellationToken: Token);
		CollectionAssert.AreEqual(new[] { "1", "2" }, Texts(await ReadAsync(person, scope, "t"), 0));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_table_the_user_may_not_read_is_a_failure_with_the_server_s_words_and_a_table_without_columns_is_a_page_without_columns()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		_ = await scope.RunAsAdminAsync($"create table {scope.Q("secret")} (a int); insert into {scope.Q("secret")} values (1)");
		_ = await scope.RunAsync($"create table {scope.Q("hollow")} (); insert into {scope.Q("hollow")} default values");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		PostgreSqlException failure = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ReadTablePageAsync(scope.Name, "secret", 0, 10, Token));

		Assert.AreEqual(PostgreSqlFailureReason.ServerError, failure.Reason);
		Assert.AreEqual("42501", failure.SqlState);
		Assert.Contains("permission denied", failure.Message, StringComparison.OrdinalIgnoreCase);

		PostgreSqlTablePage hollow = await ReadAsync(session, scope, "hollow");
		Assert.IsEmpty(hollow.Result.Columns);
		Assert.IsFalse(hollow.HasMore);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Pages_read_at_the_same_time_are_the_pages_that_were_asked_for()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		_ = await scope.RunAsync($"create table {scope.Q("t")} (a int primary key, b text); insert into {scope.Q("t")} select i, 'b' || i from generate_series(1, 400) i");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, maxConnections: 4));

		Task<PostgreSqlTablePage>[] reads = [.. Enumerable.Range(0, 16).Select(i => ReadAsync(session, scope, "t", i * 25L, 25))];
		PostgreSqlTablePage[] pages = await Task.WhenAll(reads);

		for (int i = 0; i < pages.Length; i++)
		{
			CollectionAssert.AreEqual(Enumerable.Range((i * 25) + 1, 25).Select(static n => n.ToString(CultureInfo.InvariantCulture)).ToArray(), Texts(pages[i], 0), $"page {i}");
			Assert.AreEqual(i < 15, pages[i].HasMore, $"page {i}");
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_log_says_that_a_page_was_read_and_never_a_name_or_a_value()
	{
		string distinctive = "distinct" + Guid.NewGuid().ToString("N");
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg, "s_" + distinctive[..40]);
		_ = await scope.RunAsync($"create table {scope.Q("t_" + distinctive[..40])} (c_{distinctive[..40]} text primary key); insert into {scope.Q("t_" + distinctive[..40])} values ('value {distinctive}')");
		_ = await scope.RunAsAdminAsync($"create table {scope.Q("x_" + distinctive[..40])} (a int)");
		CapturingLogger logger = new();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, logger: logger));

		Assert.IsNotNull(await session.ReadTablePageAsync(scope.Name, "t_" + distinctive[..40], 0, 10, Token));
		Assert.IsNull(await session.ReadTablePageAsync(scope.Name, "missing_" + distinctive[..40], 0, 10, Token));
		_ = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ReadTablePageAsync(scope.Name, "x_" + distinctive[..40], 0, 10, Token));

		Assert.DoesNotContain(distinctive[..40], logger.AllText, StringComparison.Ordinal);
		Assert.HasCount(2, logger.Messages.Where(static message => message.Contains("Catalog read: table page", StringComparison.Ordinal)), "the page that was read and the one that was not there; the failure is not a read");
		Assert.HasCount(1, logger.Messages.Where(static message => message.Contains("operation failed: ServerError, SQLSTATE 42501", StringComparison.Ordinal)));
	}

	private async Task<PostgreSqlTablePage> ReadAsync(PostgreSqlSession session, TestSchema scope, string relation, long offset = 0, int pageSize = 10)
	{
		PostgreSqlTablePage? page = await session.ReadTablePageAsync(scope.Name, relation, offset, pageSize, Token);
		Assert.IsNotNull(page, $"{relation} is there");
		return page;
	}

	private static string[] Texts(PostgreSqlTablePage page, int column)
		=> [.. page.Result.Rows.Select(row => row[column].Text ?? "<NULL>")];

	/// <summary>The rows of the test table with columns a, b and note, as <c>b/a/note</c>.</summary>
	private static IEnumerable<string> KeyedRows(PostgreSqlTablePage page)
		=> page.Result.Rows.Select(static row => $"{row[1].Text}/{row[0].Text}/{row[2].Text}");

	private static async Task AssertRefusedAsync<TException>(Func<Task> call, string parameter)
		where TException : ArgumentException
	{
		TException refused = await Assert.ThrowsExactlyAsync<TException>(call);
		Assert.AreEqual(parameter, refused.ParamName);
	}
}
