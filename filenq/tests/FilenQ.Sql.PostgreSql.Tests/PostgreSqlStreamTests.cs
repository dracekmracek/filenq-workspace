// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Globalization;
using System.Text;
using FilenQ.TestSupport;

namespace FilenQ.Sql.PostgreSql.Tests;

/// <summary>
/// All the rows of a table or of one statement, handed over as they arrive, read from a real server: what comes out, what the stream may not do to the server and the session, how it ends when the caller
/// stops or fails, and what it says when the relation cannot be read. Every test makes its own schema.
/// </summary>
[TestClass]
public sealed class PostgreSqlStreamTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_table_is_streamed_with_every_row_and_every_value_as_the_servers_own_text()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		_ = await scope.RunAsync($"""
			create type {scope.Q("mood")} as enum ('sad', 'ok');
			create table {scope.Q("c")} (id int primary key, long_text text, nothing text, empty text, bytes bytea, arr int[], doc jsonb, num numeric, span interval, moment timestamptz, day date, feeling {scope.Q("mood")});
			insert into {scope.Q("c")} values
				(2, 'two', null, '', null, null, null, null, null, null, null, null),
				(1, repeat(E'\u00e9', 10000), null, '', '\x00ff', array[1, null], jsonb_build_object('a', 1), 'NaN', '1 mon 2 days', 'infinity', '0044-03-15 BC', 'ok');
			""");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		Streamed streamed = await StreamTableAsync(session, scope, "c");

		CollectionAssert.AreEqual(
			new[] { "integer", "text", "text", "text", "bytea", "integer[]", "jsonb", "numeric", "interval", "timestamp with time zone", "date", $"{scope.Name}.mood" },
			streamed.Columns.Select(static column => column.DataTypeName).ToArray());
		CollectionAssert.AreEqual(
			new[] { "id", "long_text", "nothing", "empty", "bytes", "arr", "doc", "num", "span", "moment", "day", "feeling" },
			streamed.Columns.Select(static column => column.Name).ToArray());

		string?[][] rows = [.. streamed.Rows.OrderBy(static row => int.Parse(row[0]!, CultureInfo.InvariantCulture))];
		Assert.HasCount(2, rows, "every row once");
		CollectionAssert.AreEqual(
			new[] { "1", new string('\u00e9', 10_000), null, string.Empty, "\\x00ff", "{1,NULL}", "{\"a\": 1}", "NaN", "1 mon 2 days", "infinity", "0044-03-15 BC", "ok" },
			rows[0],
			"what psql prints, whole: a long value is not cut, NULL is not the empty text");
		CollectionAssert.AreEqual(new[] { "2", "two", null, string.Empty, null, null, null, null, null, null, null, null }, rows[1]);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_values_of_a_large_table_are_read_without_handing_work_to_the_thread_pool_for_each_and_without_allocating_for_each_row()
	{
		const int Rows = 20_000;

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		_ = await scope.RunAsync($"""
			create table {scope.Q("t")} (id int, name text, note text, amount numeric(12,2));
			insert into {scope.Q("t")}
			select i, 'name ' || i, case when i % 7 = 0 then null else 'a note of some length, with a comma, for the row ' || i end, i * 1.25
			from generate_series(1, {Rows}) i;
			""");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		// Everything is read once first, so that what is measured is what a value costs and not what the first call of everything costs.
		Assert.HasCount(Rows, (await StreamTableAsync(session, scope, "t")).Rows);

		long values = 0;
		long characters = 0;
		long allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
		long itemsBefore = ThreadPool.CompletedWorkItemCount;

		Assert.IsTrue(await session.StreamTableAsync(
			scope.Name,
			"t",
			async (cursor, token) =>
			{
				char[] buffer = new char[4_096];

				while (await cursor.ReadRowAsync(token))
				{
					for (int i = 0; i < cursor.Columns.Count; i++)
					{
						if (await cursor.IsNullAsync(i, token))
							continue;

						int read;

						while ((read = await cursor.ReadTextAsync(i, buffer, token)) > 0)
							characters += read;

						values++;
					}
				}
			},
			cancellationToken: Token));

		long allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
		long items = ThreadPool.CompletedWorkItemCount - itemsBefore;

		TestContext.WriteLine($"{values:N0} values, {characters:N0} characters: {allocated:N0} bytes allocated, {items:N0} work items on the thread pool.");

		Assert.AreEqual(Rows * 4L - Rows / 7, values, "every value that is not NULL");
		Assert.IsGreaterThan(Rows * 20L, characters);

		// The driver's own text reader, read with ReadBlockAsync as the code did, queued two or three items for each value (237,639 for the 77,143 values here) and allocated about five kilobytes for each row.
		Assert.IsLessThan(Rows / 4L, items, $"{items:N0} work items for {values:N0} values");
		Assert.IsLessThan(Rows * 400L, allocated, $"{allocated:N0} bytes for {Rows:N0} rows");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_table_with_no_key_a_view_a_materialized_view_and_a_partitioned_table_are_streamed_whole()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		_ = await scope.RunAsync($"""
			create table {scope.Q("heap")} (id int, name text);
			insert into {scope.Q("heap")} select i, 'n' || i from generate_series(1, 2500) i;
			create view {scope.Q("v")} as select id, name from {scope.Q("heap")} where id <= 2000;
			create materialized view {scope.Q("m")} as select id from {scope.Q("heap")} where id <= 1000;
			create table {scope.Q("parted")} (id int, region text, primary key (id, region)) partition by list (region);
			create table {scope.Q("p1")} partition of {scope.Q("parted")} for values in ('a');
			create table {scope.Q("p2")} partition of {scope.Q("parted")} for values in ('b');
			insert into {scope.Q("parted")} select i, case when i % 2 = 0 then 'a' else 'b' end from generate_series(1, 300) i;
			""");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		Assert.HasCount(2_500, (await StreamTableAsync(session, scope, "heap")).Rows, "a table with no key, all of it and not one page");
		Assert.HasCount(2_000, (await StreamTableAsync(session, scope, "v")).Rows);
		Assert.HasCount(1_000, (await StreamTableAsync(session, scope, "m")).Rows);
		Streamed parted = await StreamTableAsync(session, scope, "parted");
		Assert.HasCount(300, parted.Rows, "the rows of both partitions");
		Assert.HasCount(150, (await StreamTableAsync(session, scope, "p1")).Rows, "a partition is a table of its own");
		CollectionAssert.AreEquivalent(
			Enumerable.Range(1, 2_500).Select(static i => $"{i}/n{i}").ToArray(),
			(await StreamTableAsync(session, scope, "heap")).Rows.Select(static row => $"{row[0]}/{row[1]}").ToArray(),
			"each row once");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task What_is_not_a_table_or_a_view_or_is_not_there_is_not_streamed_and_nobody_is_called()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		_ = await scope.RunAsync($"""
			create table {scope.Q("t")} (id serial primary key, doc text);
			create index i_doc on {scope.Q("t")} (doc);
			create sequence {scope.Q("s1")};
			create type {scope.Q("pair")} as (a int, b int);
			""");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		int calls = 0;
		Task Count(IPostgreSqlRowCursor cursor, CancellationToken token)
		{
			calls++;
			return Task.CompletedTask;
		}

		Assert.IsTrue(await session.StreamTableAsync(scope.Name, "t", Count, cancellationToken: Token), "control: the table is there");
		Assert.AreEqual(1, calls);

		foreach ((string schema, string relation) in new[]
		{
			(scope.Name, "t_id_seq"),
			(scope.Name, "s1"),
			(scope.Name, "t_pkey"),
			(scope.Name, "i_doc"),
			(scope.Name, "pair"),
			(scope.Name, "missing"),
			(scope.Name, "T"),
			("missing_" + scope.Name, "t"),
		})
		{
			Assert.IsFalse(await session.StreamTableAsync(schema, relation, Count, cancellationToken: Token), $"{schema}.{relation}");
		}

		Assert.AreEqual(1, calls, "the delegate was not called for what is not there");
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
				create table {scope.Q(hostile)} ("id""x" int, "@offset" int, "$1" text, ":p" text, "@limit" int);
				insert into {scope.Q(hostile)} values (3, 1, 'c', 'z', 0), (1, 2, 'a', 'y', 0), (2, 1, 'b', 'x', 0);
				""");
			await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

			Streamed streamed = await StreamTableAsync(session, scope, hostile);

			CollectionAssert.AreEqual(new[] { "id\"x", "@offset", "$1", ":p", "@limit" }, streamed.Columns.Select(static column => column.Name).ToArray());
			CollectionAssert.AreEquivalent(new[] { "1", "2", "3" }, streamed.Rows.Select(static row => row[0]).ToArray());
			Assert.AreEqual("1", (await scope.RunAsync($"select count(*) from public.{victim}")).Trim(), "the table that the name asks to drop is still there");

			// Names that are legal and awkward: keywords, capitals, dots, spaces, text of other scripts, a character outside the basic plane.
			string[] awkward = ["select", "Mixed Case", "a.b", "with space", "tabulka \u010De\u0161tina \u65E5\u672C\u8A9E", "emoji \uD83D\uDE00", "back\\slash", "it's", "%_!"];
			foreach (string name in awkward)
			{
				_ = await scope.RunAsync($"create table {scope.Q(name)} (id int primary key); insert into {scope.Q(name)} values (7)");
				CollectionAssert.AreEqual(new[] { "7" }, (await StreamTableAsync(session, scope, name)).Rows.Select(static row => row[0]).ToArray(), name);
			}
		}
		finally
		{
			_ = await scope.RunAsAdminAsync($"drop table if exists public.{victim}");
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_value_of_fifty_million_characters_is_streamed_whole_in_pieces_without_being_held()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		_ = await scope.RunAsync($"create view {scope.Q("huge")} as select repeat('x', 50000000) as huge_text, null::text as nothing, ''::text as empty, 'after'::text as after");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		// Connect once so that the measurement below sees a warm pool and not the TLS handshake.
		_ = await session.ExecuteAsync("select 1", cancellationToken: Token);

		long characters = 0;
		long pieces = 0;
		bool nothing = false;
		string? empty = null;
		string? after = null;
		long before = GC.GetTotalAllocatedBytes(precise: true);

		Assert.IsTrue(await session.StreamTableAsync(
			scope.Name,
			"huge",
			async (cursor, token) =>
			{
				Assert.IsTrue(await cursor.ReadRowAsync(token));
				char[] buffer = new char[8_192];
				int read;
				while ((read = await cursor.ReadTextAsync(0, buffer.AsMemory(), token)) > 0)
				{
					characters += read;
					pieces++;
					Assert.IsTrue(buffer.AsSpan(0, read).IndexOfAnyExcept('x') < 0, "every character of the value is there");
				}

				nothing = await cursor.IsNullAsync(1, token);
				empty = await ValueAsync(cursor, 2, token);
				after = await ValueAsync(cursor, 3, token);
				Assert.IsFalse(await cursor.ReadRowAsync(token));
			},
			cancellationToken: Token));

		long allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
		TestContext.WriteLine($"Allocated {allocated:N0} bytes for a value of 50,000,000 characters read in {pieces:N0} pieces.");

		Assert.AreEqual(50_000_000L, characters);
		Assert.IsGreaterThan(1_000L, pieces, "the value came in many pieces");
		Assert.IsTrue(nothing);
		Assert.AreEqual(string.Empty, empty);
		Assert.AreEqual("after", after, "the value after it is read from the right place");
		Assert.IsLessThan(8L * 1024 * 1024, allocated, "the value was materialized instead of streamed");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_caller_that_stops_early_leaves_the_rest_undownloaded_and_the_statement_is_canceled_on_the_server()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		string endless = PgTest.UniqueName("endless");
		_ = await scope.RunAsync($"create view {scope.Q(endless)} as select generate_series(1, 100000000) as n, repeat('x', 100) as pad");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, maxConnections: 1));

		// A set-returning function in the select list streams its rows; in FROM it would be made to the end first. A hundred million rows of a hundred characters are ten gigabytes: reading them all is out of the question.
		int rows = 0;
		Stopwatch stopwatch = Stopwatch.StartNew();
		Assert.IsTrue(await session.StreamTableAsync(
			scope.Name,
			endless,
			async (cursor, token) =>
			{
				while (rows < 10 && await cursor.ReadRowAsync(token))
				{
					rows++;
					_ = await ValueAsync(cursor, 0, token);
				}
			},
			cancellationToken: Token));

		Assert.AreEqual(10, rows);
		Assert.IsLessThan(TimeSpan.FromSeconds(10), stopwatch.Elapsed, "the rest was not downloaded");
		Assert.IsTrue(await ServerActivity.BecomesIdleAsync(pg, endless, TimeSpan.FromSeconds(10)), "the statement was stopped on the server");
		Assert.AreEqual("1", PgTest.Only(await session.ExecuteAsync("select 1", cancellationToken: Token)), "the only connection of the pool is usable");

		// The same for a statement.
		string endlessStatement = PgTest.UniqueName("endlessstatement");
		rows = 0;
		stopwatch.Restart();
		await session.StreamStatementAsync(
			$"select generate_series(1, 100000000) as {endlessStatement}, repeat('x', 100)",
			async (cursor, token) =>
			{
				while (rows < 10 && await cursor.ReadRowAsync(token))
					rows++;
			},
			cancellationToken: Token);

		Assert.AreEqual(10, rows);
		Assert.IsLessThan(TimeSpan.FromSeconds(10), stopwatch.Elapsed);
		Assert.IsTrue(await ServerActivity.BecomesIdleAsync(pg, endlessStatement, TimeSpan.FromSeconds(10)));
		Assert.AreEqual("1", PgTest.Only(await session.ExecuteAsync("select 1", cancellationToken: Token)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_canceled_token_stops_the_stream_between_two_rows_and_the_statement_on_the_server()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		string endless = PgTest.UniqueName("endless");
		_ = await scope.RunAsync($"create view {scope.Q(endless)} as select generate_series(1, 100000000) as n, repeat('x', 100) as pad");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, maxConnections: 1));
		using CancellationTokenSource canceling = CancellationTokenSource.CreateLinkedTokenSource(Token);

		int rows = 0;
		Stopwatch stopwatch = Stopwatch.StartNew();
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => session.StreamTableAsync(
			scope.Name,
			endless,
			async (cursor, token) =>
			{
				while (await cursor.ReadRowAsync(token))
				{
					// Rows that the driver already holds come without a look at the token: the cursor looks at it.
					if (++rows == 500)
						await canceling.CancelAsync();
				}
			},
			cancellationToken: canceling.Token));

		Assert.AreEqual(500, rows, "the next read refused: no row after the cancellation was handed out");
		Assert.IsLessThan(TimeSpan.FromSeconds(10), stopwatch.Elapsed);
		Assert.IsTrue(await ServerActivity.BecomesIdleAsync(pg, endless, TimeSpan.FromSeconds(10)), "the statement was stopped on the server");
		Assert.AreEqual("1", PgTest.Only(await session.ExecuteAsync("select 1", cancellationToken: Token)), "the only connection of the pool is usable");

		// A token that was canceled before the call never reaches the server.
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => session.StreamStatementAsync("select 1", static (_, _) => Task.CompletedTask, cancellationToken: canceling.Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task What_the_callers_own_code_throws_comes_back_as_it_is_and_the_statement_stops()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		string endless = PgTest.UniqueName("endless");
		_ = await scope.RunAsync($"create view {scope.Q(endless)} as select generate_series(1, 100000000) as n, repeat('x', 100) as pad");
		CapturingLogger logger = new();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, maxConnections: 1, logger: logger));

		// A file that cannot be written to fails with an IOException, which the driver's failures never are: it must not be told as a lost connection.
		Exception[] own = [new IOException("There is not enough space on the disk."), new InvalidOperationException("mine"), new TimeoutException("the file server did not answer"), new System.Net.Sockets.SocketException()];
		foreach (Exception thrown in own)
		{
			Exception caught = await Assert.ThrowsAsync<Exception>(() => session.StreamTableAsync(
				scope.Name,
				endless,
				async (cursor, token) =>
				{
					Assert.IsTrue(await cursor.ReadRowAsync(token));
					throw thrown;
				},
				cancellationToken: Token));

			Assert.AreSame(thrown, caught, thrown.GetType().Name);
			Assert.IsTrue(await ServerActivity.BecomesIdleAsync(pg, endless, TimeSpan.FromSeconds(10)), $"the statement was stopped on the server after {thrown.GetType().Name}");
			Assert.AreEqual("1", PgTest.Only(await session.ExecuteAsync("select 1", cancellationToken: Token)), "the only connection of the pool is usable");
		}

		Assert.DoesNotContain("operation failed", logger.AllText, StringComparison.Ordinal, "a failure of the caller is not a failure of the database, and is not logged as one");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_connection_that_the_server_ends_in_the_middle_of_a_stream_is_the_failure_that_the_caller_gets_and_the_pool_goes_on()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		string slow = PgTest.UniqueName("trickle");

		// Rows that arrive twenty to the second, so that the stream is being read when the server ends the connection.
		_ = await scope.RunAsync($"create view {scope.Q(slow)} as select generate_series(1, 1000000) as id, pg_sleep(0.05)::text as s");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, maxConnections: 1));

		int rows = 0;
		Task<bool> request = session.StreamTableAsync(
			scope.Name,
			slow,
			async (cursor, token) =>
			{
				while (await cursor.ReadRowAsync(token))
					rows++;
			},
			cancellationToken: Token);
		Assert.IsTrue(await ServerActivity.BecomesActiveAsync(pg, slow, TimeSpan.FromSeconds(15)), "the statement never started on the server");
		await Task.Delay(400, Token);

		string backend = (await pg.RunPsqlAsync($"select pid from pg_stat_activity where state = 'active' and pid <> pg_backend_pid() and query like '%{slow}%'")).Trim();
		await ServerActivity.TerminateAsync(pg, int.Parse(backend, CultureInfo.InvariantCulture));

		PostgreSqlException failure = await Assert.ThrowsAsync<PostgreSqlException>(() => request.WaitAsync(TimeSpan.FromSeconds(15), Token));

		TestContext.WriteLine($"{failure.Reason}: {failure.Message} ({failure.SqlState})");
		Assert.AreEqual("57P01", failure.SqlState, "what the server said when it ended the connection");
		Assert.AreEqual(PostgreSqlFailureReason.ServerError, failure.Reason);
		Assert.IsGreaterThan(0, rows, "rows had been read before");
		Assert.AreEqual("1", PgTest.Only(await session.ExecuteAsync("select 1", cancellationToken: Token)), "the only connection of the pool was replaced");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_stream_cannot_write_whatever_the_session_allows_and_a_statement_that_would_is_refused_by_the_server()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		_ = await scope.RunAsync($"""
			create table {scope.Q("log")} (n int);
			create sequence {scope.Q("seq")};
			create function {scope.Q("w")}() returns int language sql volatile as $$ insert into {scope.Q("log")} values (1) returning n $$;
			create view {scope.Q("v")} as select {scope.Q("w")}() as x;
			insert into {scope.Q("log")} values (0);
			""");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: true));

		_ = await session.ExecuteAsync($"select * from {scope.Q("v")}", cancellationToken: Token);
		Assert.AreEqual("2", (await scope.RunAsync($"select count(*) from {scope.Q("log")}")).Trim(), "control: a statement of a person in this session writes through the view");

		async Task AssertReadOnlyAsync(Func<Task> stream, string what)
		{
			PostgreSqlException failure = await Assert.ThrowsAsync<PostgreSqlException>(stream);
			Assert.AreEqual(PostgreSqlFailureReason.ServerError, failure.Reason, what);
			Assert.AreEqual("25006", failure.SqlState, $"{what}: read-only transaction");
		}

		await AssertReadOnlyAsync(() => session.StreamTableAsync(scope.Name, "v", ReadEverythingAsync, cancellationToken: Token), "a view that calls a function that writes");
		await AssertReadOnlyAsync(() => session.StreamStatementAsync($"insert into {scope.Q("log")} values (5) returning n", ReadEverythingAsync, cancellationToken: Token), "insert returning");
		await AssertReadOnlyAsync(() => session.StreamStatementAsync($"select nextval('{scope.Q("seq")}')", ReadEverythingAsync, cancellationToken: Token), "nextval");
		await AssertReadOnlyAsync(() => session.StreamStatementAsync($"select * from {scope.Q("log")} for update", ReadEverythingAsync, cancellationToken: Token), "select for update");
		await AssertReadOnlyAsync(() => session.StreamStatementAsync($"create table {scope.Q("made")} (a int)", ReadEverythingAsync, cancellationToken: Token), "create table");
		await AssertReadOnlyAsync(() => session.StreamStatementAsync($"delete from {scope.Q("log")}", ReadEverythingAsync, cancellationToken: Token), "delete");

		Assert.AreEqual("2", (await scope.RunAsync($"select count(*) from {scope.Q("log")}")).Trim(), "nothing was written");
		Assert.AreEqual("0", (await scope.RunAsync($"select count(*) from pg_class where relname = 'made' and relnamespace = '{PostgreSqlIdentifier.Quote(scope.Name)}'::regnamespace")).Trim(), "nothing was made");
		Assert.AreEqual("1", (await scope.RunAsync($"select last_value from {scope.Q("seq")}")).Trim(), "the sequence was not advanced");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_stream_runs_in_a_transaction_of_its_own_with_its_own_settings_and_leaves_the_connection_as_it_was()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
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

		CollectionAssert.AreEqual(
			new[] { "on", "2s", "off", "read committed" },
			(await StreamTableAsync(session, scope, "settings")).Rows.Single(),
			"a table is read in the way of a page");

		Streamed statement = await StreamStatementAsync(session, "select current_setting('transaction_read_only'), current_setting('lock_timeout'), current_setting('transaction_isolation')");
		CollectionAssert.AreEqual(new[] { "on", "0", "read committed" }, statement.Rows.Single(), "a statement is read without a limit on the lock it waits for");

		Assert.AreEqual("off", PgTest.Only(await session.ExecuteAsync("show transaction_read_only", cancellationToken: Token)), "the connection goes back to the pool as it was: it may write");
		Assert.AreEqual("0", PgTest.Only(await session.ExecuteAsync("show lock_timeout", cancellationToken: Token)));
		Assert.AreEqual("on", PgTest.Only(await session.ExecuteAsync("show synchronize_seqscans", cancellationToken: Token)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_relation_that_another_session_holds_locked_is_reported_in_seconds_and_the_stream_comes_back_with_the_commit()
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

		int calls = 0;
		Stopwatch stopwatch = Stopwatch.StartNew();
		PostgreSqlException failure = await Assert.ThrowsAsync<PostgreSqlException>(() => reader.StreamTableAsync(
			scope.Name,
			"t",
			(_, _) =>
			{
				calls++;
				return Task.CompletedTask;
			},
			cancellationToken: Token));
		TimeSpan took = stopwatch.Elapsed;

		Assert.AreEqual(PostgreSqlFailureReason.ServerError, failure.Reason);
		Assert.AreEqual("55P03", failure.SqlState);
		Assert.IsNotNull(failure.InnerException, "what the server said stays with the failure");
		Assert.Contains("Another session holds a lock", failure.Message, StringComparison.Ordinal);
		Assert.IsGreaterThan(TimeSpan.FromMilliseconds(1_500), took, "it waited for the lock");
		Assert.IsLessThan(TimeSpan.FromSeconds(10), took, "and gave up after its own timeout, not after the one of a command");
		Assert.AreEqual(0, calls, "nothing was handed over");
		Assert.HasCount(1, logger.Messages.Where(static message => message.Contains("operation failed: ServerError, SQLSTATE 55P03", StringComparison.Ordinal)), "the failure is logged with its SQLSTATE");
		Assert.DoesNotContain(scope.Name, logger.AllText, StringComparison.Ordinal);
		Assert.AreEqual("0", PgTest.Only(await reader.ExecuteAsync("show lock_timeout", cancellationToken: Token)), "the timeout ended with the request; the only connection of the pool is back as it was");

		_ = await writer.ExecuteAsync("commit", cancellationToken: Token);
		Streamed after = await StreamTableAsync(reader, scope, "t");
		CollectionAssert.AreEqual(new[] { "a", "b" }, after.Columns.Select(static column => column.Name).ToArray(), "with the lock gone, the rows are there, with the column of the change");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_statement_that_waits_for_a_lock_on_the_server_waits_until_its_caller_cancels_and_then_stops_at_once()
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
		Task request = reader.StreamStatementAsync($"select * from {scope.Q("t")}", ReadEverythingAsync, cancellationToken: canceling.Token);
		Assert.IsTrue(await ServerActivity.BecomesWaitingForLockAsync(pg, application, TimeSpan.FromSeconds(10)), "the statement never waited for the lock, so there is nothing to cancel");

		// A table waits two seconds at most; a statement is waited for by the person who can stop it, so it waits on.
		await Task.Delay(TimeSpan.FromSeconds(3), Token);
		Assert.IsFalse(request.IsCompleted, "a statement does not give up on a lock by itself");

		Stopwatch stopwatch = Stopwatch.StartNew();
		await canceling.CancelAsync();
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => request);

		Assert.IsLessThan(TimeSpan.FromMilliseconds(1_500), stopwatch.Elapsed, "the cancellation reached the server");
		Assert.IsTrue(await ServerActivity.StopsWaitingForLockAsync(pg, application, TimeSpan.FromSeconds(10)), "the server went on waiting for a lock that nobody wants any more");

		_ = await writer.ExecuteAsync("rollback", cancellationToken: Token);
		Assert.IsEmpty((await StreamStatementAsync(reader, $"select * from {scope.Q("t")}")).Rows, "the session goes on");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_stays_silent_for_longer_than_the_timeout_stops_the_statement_with_a_timeout()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		string slow = PgTest.UniqueName("silent");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, maxConnections: 1));

		Stopwatch stopwatch = Stopwatch.StartNew();
		PostgreSqlException failure = await Assert.ThrowsAsync<PostgreSqlException>(() => session.StreamStatementAsync(
			$"select pg_sleep(60) as {slow}",
			ReadEverythingAsync,
			new PostgreSqlStreamOptions { CommandTimeout = TimeSpan.FromSeconds(1) },
			Token));

		Assert.AreEqual(PostgreSqlFailureReason.Timeout, failure.Reason);
		Assert.IsLessThan(TimeSpan.FromSeconds(20), stopwatch.Elapsed);
		Assert.IsTrue(await ServerActivity.BecomesIdleAsync(pg, slow, TimeSpan.FromSeconds(15)), "the statement was stopped on the server and not left to run for a minute");
		Assert.AreEqual("1", PgTest.Only(await session.ExecuteAsync("select 1", cancellationToken: Token)), "the only connection of the pool is usable");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_statement_is_exactly_one_statement_and_is_streamed_as_written()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		string application = PgTest.UniqueName("one");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, applicationName: application));

		await AssertRefusedAsync<ArgumentException>(() => session.StreamStatementAsync("select 1; select 2", ReadEverythingAsync, cancellationToken: Token), "sql");
		await AssertRefusedAsync<ArgumentException>(() => session.StreamStatementAsync("select 1;; select 2", ReadEverythingAsync, cancellationToken: Token), "sql");
		await AssertRefusedAsync<ArgumentException>(() => session.StreamStatementAsync(";", ReadEverythingAsync, cancellationToken: Token), "sql");
		await AssertRefusedAsync<ArgumentException>(() => session.StreamStatementAsync("-- only a comment", ReadEverythingAsync, cancellationToken: Token), "sql");
		await AssertRefusedAsync<ArgumentException>(() => session.StreamStatementAsync("", ReadEverythingAsync, cancellationToken: Token), "sql");
		await AssertRefusedAsync<ArgumentException>(() => session.StreamStatementAsync(" \r\n\t ", ReadEverythingAsync, cancellationToken: Token), "sql");
		await AssertRefusedAsync<ArgumentException>(() => session.StreamStatementAsync("select '\0'", ReadEverythingAsync, cancellationToken: Token), "sql");
		await AssertRefusedAsync<ArgumentNullException>(() => session.StreamStatementAsync(null!, ReadEverythingAsync, cancellationToken: Token), "sql");
		await AssertRefusedAsync<ArgumentNullException>(() => session.StreamStatementAsync("select 1", null!, cancellationToken: Token), "consume");
		Assert.AreEqual(0, await ServerActivity.CountBackendsAsync(pg, application), "nothing was sent: no connection was made");

		// What looks like a second statement but is not one.
		string[] one =
		[
			"select 'a'",
			"select 'a';",
			"select 'a'; -- the end",
			"/* a; b */ select 'a'",
			"select ';' as \"x;y\", 'a'::text",
			"select $$;$$, 'a'::text",
			"select $q$ ; $q$, 'a'::text",
			"select E'\\';', 'a'::text",
			"select 'it''s; ok', 'a'::text",
			"-- first; second\nselect 'a'",
		];
		foreach (string sql in one)
		{
			Streamed streamed = await StreamStatementAsync(session, sql);
			Assert.HasCount(1, streamed.Rows, sql);
			Assert.AreEqual("a", streamed.Rows[0][^1] ?? streamed.Rows[0][0], sql);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_options_the_names_and_the_delegate_are_checked_before_anything_is_sent()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		string application = PgTest.UniqueName("args");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, applicationName: application));

		await AssertRefusedAsync<ArgumentException>(() => session.StreamTableAsync("", "t", ReadEverythingAsync, cancellationToken: Token), "schema");
		await AssertRefusedAsync<ArgumentException>(() => session.StreamTableAsync("s\0", "t", ReadEverythingAsync, cancellationToken: Token), "schema");
		await AssertRefusedAsync<ArgumentNullException>(() => session.StreamTableAsync(null!, "t", ReadEverythingAsync, cancellationToken: Token), "schema");
		await AssertRefusedAsync<ArgumentException>(() => session.StreamTableAsync("s", "", ReadEverythingAsync, cancellationToken: Token), "relation");
		await AssertRefusedAsync<ArgumentException>(() => session.StreamTableAsync("s", "t\uD83D", ReadEverythingAsync, cancellationToken: Token), "relation");
		await AssertRefusedAsync<ArgumentNullException>(() => session.StreamTableAsync("s", null!, ReadEverythingAsync, cancellationToken: Token), "relation");
		await AssertRefusedAsync<ArgumentNullException>(() => session.StreamTableAsync("s", "t", null!, cancellationToken: Token), "consume");

		foreach (TimeSpan timeout in new[] { TimeSpan.Zero, TimeSpan.FromMilliseconds(999), TimeSpan.FromHours(1) + TimeSpan.FromMilliseconds(1), TimeSpan.FromSeconds(-1), Timeout.InfiniteTimeSpan })
		{
			PostgreSqlStreamOptions options = new() { CommandTimeout = timeout };
			await AssertRefusedAsync<ArgumentOutOfRangeException>(() => session.StreamTableAsync("s", "t", ReadEverythingAsync, options, Token), "CommandTimeout");
			await AssertRefusedAsync<ArgumentOutOfRangeException>(() => session.StreamStatementAsync("select 1", ReadEverythingAsync, options, Token), "CommandTimeout");
		}

		Assert.AreEqual(0, await ServerActivity.CountBackendsAsync(pg, application), "nothing was sent: no connection was made");
		Assert.AreEqual(TimeSpan.FromMinutes(5), PostgreSqlStreamOptions.DefaultCommandTimeout);
		Assert.AreEqual(PostgreSqlStreamOptions.DefaultCommandTimeout, new PostgreSqlStreamOptions().CommandTimeout);

		// The smallest and the largest timeout are fine.
		await session.StreamStatementAsync("select 1", ReadEverythingAsync, new PostgreSqlStreamOptions { CommandTimeout = TimeSpan.FromSeconds(1) }, Token);
		await session.StreamStatementAsync("select 1", ReadEverythingAsync, new PostgreSqlStreamOptions { CommandTimeout = TimeSpan.FromHours(1) }, Token);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_disposed_session_and_a_dedicated_session_with_no_connection_to_spare_refuse_a_stream()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		_ = await scope.RunAsync($"create table {scope.Q("t")} (a int primary key)");

		PostgreSqlSession closed = PostgreSqlSession.Create(PgTest.Options(pg));
		await closed.DisposeAsync();
		_ = await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => closed.StreamTableAsync(scope.Name, "t", ReadEverythingAsync, cancellationToken: Token));
		_ = await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => closed.StreamStatementAsync("select 1", ReadEverythingAsync, cancellationToken: Token));

		await using PostgreSqlSession tight = PostgreSqlSession.Create(PgTest.Options(pg, dedicated: true, maxConnections: 1));
		InvalidOperationException refused = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => tight.StreamTableAsync(scope.Name, "t", ReadEverythingAsync, cancellationToken: Token));
		Assert.Contains("MaxConnections", refused.Message, StringComparison.Ordinal);
		_ = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => tight.StreamStatementAsync("select 1", ReadEverythingAsync, cancellationToken: Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_stream_beside_the_transaction_of_a_person_sees_only_what_is_committed_and_does_not_disturb_the_transaction()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		_ = await scope.RunAsync($"create table {scope.Q("t")} (a int primary key); insert into {scope.Q("t")} values (1)");
		await using PostgreSqlSession person = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: true, dedicated: true));
		_ = await person.ConnectAsync(Token);
		_ = await person.ExecuteAsync("begin", cancellationToken: Token);
		_ = await person.ExecuteAsync($"insert into {scope.Q("t")} values (2)", cancellationToken: Token);
		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, person.TransactionState);

		Streamed table = await StreamTableAsync(person, scope, "t");
		Streamed statement = await StreamStatementAsync(person, $"select a from {scope.Q("t")}");

		CollectionAssert.AreEqual(new[] { "1" }, table.Rows.Select(static row => row[0]).ToArray(), "the table does not show what the transaction has not committed");
		CollectionAssert.AreEqual(new[] { "1" }, statement.Rows.Select(static row => row[0]).ToArray(), "and neither does a statement");
		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, person.TransactionState, "and the stream does not disturb the transaction");

		_ = await person.ExecuteAsync("commit", cancellationToken: Token);
		CollectionAssert.AreEquivalent(new[] { "1", "2" }, (await StreamTableAsync(person, scope, "t")).Rows.Select(static row => row[0]).ToArray());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Disposing_the_session_cancels_a_stream_that_is_running()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		string endless = PgTest.UniqueName("endless");
		_ = await scope.RunAsync($"create view {scope.Q(endless)} as select generate_series(1, 100000000) as n, repeat('x', 100) as pad");
		PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		int rows = 0;
		TaskCompletionSource reading = new(TaskCreationOptions.RunContinuationsAsynchronously);
		Task<bool> request = session.StreamTableAsync(
			scope.Name,
			endless,
			async (cursor, token) =>
			{
				while (await cursor.ReadRowAsync(token))
				{
					if (++rows == 100)
						_ = reading.TrySetResult();
				}
			},
			cancellationToken: Token);
		await reading.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);

		await session.DisposeAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => request.WaitAsync(TimeSpan.FromSeconds(30), Token));
		Assert.IsTrue(await ServerActivity.BecomesIdleAsync(pg, endless, TimeSpan.FromSeconds(15)), "the statement was stopped on the server");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_cursor_is_closed_when_the_call_is_over_and_refuses_what_cannot_be_read()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		_ = await scope.RunAsync($"create table {scope.Q("t")} (a int, b text, c text); insert into {scope.Q("t")} values (1, 'b', 'c')");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		IPostgreSqlRowCursor? kept = null;
		Assert.IsTrue(await session.StreamTableAsync(
			scope.Name,
			"t",
			async (cursor, token) =>
			{
				kept = cursor;
				Assert.IsTrue(await cursor.ReadRowAsync(token));

				Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => { _ = cursor.ReadTextAsync(-1, new char[1], token).AsTask(); });
				Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => { _ = cursor.ReadTextAsync(3, new char[1], token).AsTask(); });
				Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => { _ = cursor.IsNullAsync(-1, token).AsTask(); });
				Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => { _ = cursor.IsNullAsync(3, token).AsTask(); });

				// Forward only: a column can be skipped, and one that was passed cannot be read again.
				Assert.AreEqual("c", await ValueAsync(cursor, 2, token), "the first two columns were skipped");
				_ = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await cursor.ReadTextAsync(1, new char[1], token));
				Assert.IsFalse(await cursor.ReadRowAsync(token));
				Assert.IsFalse(await cursor.ReadRowAsync(token), "and the end stays the end");
			},
			cancellationToken: Token));

		Assert.IsNotNull(kept);
		Assert.HasCount(3, kept.Columns, "the columns can still be looked at");
		_ = await Assert.ThrowsExactlyAsync<ObjectDisposedException>(async () => await kept.ReadRowAsync(Token));
		_ = await Assert.ThrowsExactlyAsync<ObjectDisposedException>(async () => await kept.IsNullAsync(0, Token));
		Assert.ThrowsExactly<ObjectDisposedException>(() => { _ = kept.ReadTextAsync(0, new char[1], Token).AsTask(); });
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_value_that_is_left_before_its_end_does_not_reach_into_the_next_row()
	{
		await using TestSchema scope = await LeftValuesAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(await SharedPostgreSql.GetAsync()));
		List<string> seen = [];

		Assert.IsTrue(await session.StreamTableAsync(
			scope.Name,
			"t",
			async (cursor, token) =>
			{
				char[] buffer = new char[100];

				Assert.IsTrue(await cursor.ReadRowAsync(token));
				Assert.AreEqual(100, await cursor.ReadTextAsync(1, buffer, token), "the first value is left after a hundred of its hundred thousand characters");

				// Nothing but the next row and its text: asking whether it is NULL would let go of the value as well.
				Assert.IsTrue(await cursor.ReadRowAsync(token));
				seen.Add(new string(buffer, 0, await cursor.ReadTextAsync(1, buffer, token)));

				Assert.IsTrue(await cursor.ReadRowAsync(token));
				seen.Add(new string(buffer, 0, await cursor.ReadTextAsync(1, buffer, token)));
				Assert.IsFalse(await cursor.ReadRowAsync(token));
			},
			cancellationToken: Token));

		CollectionAssert.AreEqual(new[] { "second", "third" }, seen);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_value_that_is_left_before_its_end_is_let_go_of_when_another_column_is_read()
	{
		await using TestSchema scope = await LeftValuesAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(await SharedPostgreSql.GetAsync()));
		string? seen = null;
		int afterTheEnd = -1;

		Assert.IsTrue(await session.StreamTableAsync(
			scope.Name,
			"t",
			async (cursor, token) =>
			{
				char[] buffer = new char[100];

				Assert.IsTrue(await cursor.ReadRowAsync(token));
				Assert.AreEqual(100, await cursor.ReadTextAsync(1, buffer, token));

				seen = new string(buffer, 0, await cursor.ReadTextAsync(2, buffer, token));
				afterTheEnd = await cursor.ReadTextAsync(2, buffer, token);
			},
			cancellationToken: Token));

		Assert.AreEqual("one", seen);
		Assert.AreEqual(0, afterTheEnd, "and the end of that value stays the end");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_value_that_is_left_before_its_end_is_let_go_of_when_another_column_is_asked_about()
	{
		await using TestSchema scope = await LeftValuesAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(await SharedPostgreSql.GetAsync()));
		string? seen = null;

		Assert.IsTrue(await session.StreamTableAsync(
			scope.Name,
			"t",
			async (cursor, token) =>
			{
				char[] buffer = new char[100];

				Assert.IsTrue(await cursor.ReadRowAsync(token));
				Assert.AreEqual(100, await cursor.ReadTextAsync(1, buffer, token));
				Assert.IsFalse(await cursor.IsNullAsync(2, token));

				seen = new string(buffer, 0, await cursor.ReadTextAsync(2, buffer, token));
			},
			cancellationToken: Token));

		Assert.AreEqual("one", seen);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Asking_whether_the_column_that_is_being_read_is_null_is_going_back_and_the_driver_refuses_it()
	{
		await using TestSchema scope = await LeftValuesAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(await SharedPostgreSql.GetAsync()));

		// Each value is read at most once, in the order of the columns (the contract of the cursor): a question about the one that is half read is a step back, and the driver says so.
		_ = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => session.StreamTableAsync(
			scope.Name,
			"t",
			async (cursor, token) =>
			{
				Assert.IsTrue(await cursor.ReadRowAsync(token));
				Assert.AreEqual(1_000, await cursor.ReadTextAsync(1, new char[1_000], token));

				_ = await cursor.IsNullAsync(1, token);
			},
			cancellationToken: Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_null_has_no_text_to_read_and_the_row_after_it_is_read_as_usual()
	{
		await using TestSchema scope = await LeftValuesAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(await SharedPostgreSql.GetAsync()));
		List<string?> seen = [];

		Assert.IsTrue(await session.StreamTableAsync(
			scope.Name,
			"t",
			async (cursor, token) =>
			{
				char[] buffer = new char[100];

				Assert.IsTrue(await cursor.ReadRowAsync(token));
				Assert.IsTrue(await cursor.ReadRowAsync(token));
				Assert.IsTrue(await cursor.IsNullAsync(2, token));
				_ = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await cursor.ReadTextAsync(2, buffer, token));

				Assert.IsTrue(await cursor.ReadRowAsync(token));
				seen.Add(await ValueAsync(cursor, 1, token));
				seen.Add(await ValueAsync(cursor, 2, token));
			},
			cancellationToken: Token));

		CollectionAssert.AreEqual(new[] { "third", "x" }, seen);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_value_of_many_megabytes_stops_when_the_token_is_canceled_while_it_is_being_read()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, maxConnections: 1));
		using CancellationTokenSource canceling = CancellationTokenSource.CreateLinkedTokenSource(Token);
		long characters = 0;

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => session.StreamStatementAsync(
			"select repeat('x', 200000000)",
			async (cursor, token) =>
			{
				char[] buffer = new char[4_096];
				int read;

				Assert.IsTrue(await cursor.ReadRowAsync(token));

				// The consumer does not look at the token itself: the read of the text is what has to notice it.
				while ((read = await cursor.ReadTextAsync(0, buffer, token)) > 0)
				{
					characters += read;

					if (characters >= 1_000_000)
						await canceling.CancelAsync();
				}
			},
			cancellationToken: canceling.Token));

		TestContext.WriteLine($"Read {characters:N0} of 200,000,000 characters when the cancellation reached the read.");
		Assert.IsLessThan(100_000_000L, characters, "the read went on to the end of the value");
		Assert.AreEqual("1", PgTest.Only(await session.ExecuteAsync("select 1", cancellationToken: Token)), "the only connection of the pool is usable");
	}

	/// <summary>Three rows: the first has a value of a hundred thousand characters in the second column, the second has a NULL in the third.</summary>
	private static async Task<TestSchema> LeftValuesAsync()
	{
		TestSchema scope = await TestSchema.CreateAsync(await SharedPostgreSql.GetAsync());

		_ = await scope.RunAsync($"""
			create table {scope.Q("t")} (id int, body text, other text);
			insert into {scope.Q("t")} values (1, repeat('a', 100000), 'one'), (2, 'second', null), (3, 'third', 'x');
			""");

		return scope;
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_cursor_counts_the_rows_it_gave_and_knows_whether_the_result_was_read_to_its_end()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		_ = await scope.RunAsync($"create table {scope.Q("t")} (a int); insert into {scope.Q("t")} select generate_series(1, 3)");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		PostgreSqlRowCursor? whole = null;
		_ = await session.StreamTableAsync(
			scope.Name,
			"t",
			async (cursor, token) =>
			{
				whole = (PostgreSqlRowCursor)cursor;
				Assert.AreEqual(0L, whole.RowsRead);
				Assert.IsFalse(whole.Exhausted);

				while (whole.RowsRead < 3)
					Assert.IsTrue(await cursor.ReadRowAsync(token));

				Assert.IsFalse(whole.Exhausted, "the end is known only when the next read finds nothing");
				Assert.IsFalse(await cursor.ReadRowAsync(token));
				Assert.IsTrue(whole.Exhausted);
			},
			cancellationToken: Token);

		Assert.IsNotNull(whole);
		Assert.AreEqual(3L, whole.RowsRead, "the end is not a row");

		PostgreSqlRowCursor? stopped = null;
		_ = await session.StreamTableAsync(
			scope.Name,
			"t",
			async (cursor, token) =>
			{
				stopped = (PostgreSqlRowCursor)cursor;
				Assert.IsTrue(await cursor.ReadRowAsync(token));
			},
			cancellationToken: Token);

		Assert.IsNotNull(stopped);
		Assert.AreEqual(1L, stopped.RowsRead);
		Assert.IsFalse(stopped.Exhausted, "a stream that was stopped early did not read the result to its end");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_statement_that_returns_no_columns_has_none_and_one_that_returns_rows_with_no_columns_has_the_rows()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		_ = await scope.RunAsync($"create table {scope.Q("hollow")} (); insert into {scope.Q("hollow")} default values; insert into {scope.Q("hollow")} default values");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, maxConnections: 1));

		Streamed set = await StreamStatementAsync(session, "set application_name = 'streamed'");
		Assert.IsEmpty(set.Columns);
		Assert.IsEmpty(set.Rows);

		Streamed hollow = await StreamTableAsync(session, scope, "hollow");
		Assert.IsEmpty(hollow.Columns, "a table without columns");
		Assert.HasCount(2, hollow.Rows, "has its rows, with nothing in them");

		Streamed none = await StreamStatementAsync(session, $"select from {scope.Q("hollow")}");
		Assert.IsEmpty(none.Columns);
		Assert.HasCount(2, none.Rows);
		Assert.AreEqual("1", PgTest.Only(await session.ExecuteAsync("select 1", cancellationToken: Token)), "the only connection of the pool is usable");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_table_the_user_may_not_read_is_a_failure_with_the_server_s_words()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		_ = await scope.RunAsAdminAsync($"create table {scope.Q("secret")} (a int); insert into {scope.Q("secret")} values (1)");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		PostgreSqlException failure = await Assert.ThrowsAsync<PostgreSqlException>(() => session.StreamTableAsync(scope.Name, "secret", ReadEverythingAsync, cancellationToken: Token));
		Assert.AreEqual(PostgreSqlFailureReason.ServerError, failure.Reason);
		Assert.AreEqual("42501", failure.SqlState);
		Assert.Contains("permission denied", failure.Message, StringComparison.OrdinalIgnoreCase);

		PostgreSqlException statement = await Assert.ThrowsAsync<PostgreSqlException>(() => session.StreamStatementAsync($"select * from {scope.Q("secret")}", ReadEverythingAsync, cancellationToken: Token));
		Assert.AreEqual("42501", statement.SqlState);

		PostgreSqlException syntax = await Assert.ThrowsAsync<PostgreSqlException>(() => session.StreamStatementAsync("selec 1", ReadEverythingAsync, cancellationToken: Token));
		Assert.AreEqual("42601", syntax.SqlState, "a statement that is not SQL is the server's syntax error");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_type_created_after_connecting_is_unnamed_in_the_first_stream_and_named_afterwards()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);

		// One physical connection, so that "the next stream" is the connection that met the unknown type.
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, maxConnections: 1));
		_ = await session.ExecuteAsync("select 1", cancellationToken: Token);
		_ = await scope.RunAsync($"create type {scope.Q("mood")} as enum ('sad', 'ok'); create table {scope.Q("t")} (id int primary key, feeling {scope.Q("mood")}); insert into {scope.Q("t")} values (1, 'ok')");

		Streamed first = await StreamTableAsync(session, scope, "t");
		CollectionAssert.AreEqual(new[] { "1", "ok" }, first.Rows.Single(), "the value is right");
		Assert.AreEqual(QueryColumn.UnknownDataTypeName, first.Columns[1].DataTypeName, "the driver has not seen the type, and the label says so");

		Streamed second = await StreamTableAsync(session, scope, "t");
		Assert.AreEqual($"{scope.Name}.mood", second.Columns[1].DataTypeName, "the session loaded the catalog again after the stream that met the type");

		// The same for a statement whose only column is of a type that the driver has not seen.
		_ = await scope.RunAsync($"create type {scope.Q("tone")} as enum ('low', 'high')");
		Streamed third = await StreamStatementAsync(session, $"select 'low'::{scope.Q("tone")}");
		Assert.AreEqual(QueryColumn.UnknownDataTypeName, third.Columns.Single().DataTypeName);

		Streamed fourth = await StreamStatementAsync(session, $"select 'low'::{scope.Q("tone")}");
		Assert.AreEqual($"{scope.Name}.tone", fourth.Columns.Single().DataTypeName);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Streams_at_the_same_time_are_the_streams_that_were_asked_for()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg);
		_ = await scope.RunAsync($"create table {scope.Q("t")} (a int primary key, b text); insert into {scope.Q("t")} select i, 'b' || i from generate_series(1, 4000) i");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, maxConnections: 4));

		Task<Streamed>[] reads =
		[
			.. Enumerable.Range(0, 6).Select(i => StreamStatementAsync(session, $"select a, b from {scope.Q("t")} where a % 6 = {i}")),
			StreamTableAsync(session, scope, "t"),
			StreamTableAsync(session, scope, "t"),
		];
		Streamed[] streams = await Task.WhenAll(reads);

		for (int i = 0; i < 6; i++)
		{
			CollectionAssert.AreEquivalent(
				Enumerable.Range(1, 4_000).Where(n => n % 6 == i).Select(static n => $"{n}/b{n}").ToArray(),
				streams[i].Rows.Select(static row => $"{row[0]}/{row[1]}").ToArray(),
				$"stream {i}");
		}

		Assert.HasCount(4_000, streams[6].Rows);
		Assert.HasCount(4_000, streams[7].Rows);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_log_says_how_many_rows_were_read_and_never_a_name_or_a_value()
	{
		string distinctive = "distinct" + Guid.NewGuid().ToString("N");
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TestSchema scope = await TestSchema.CreateAsync(pg, "s_" + distinctive[..40]);
		_ = await scope.RunAsync($"create table {scope.Q("t_" + distinctive[..40])} (c_{distinctive[..40]} text primary key); insert into {scope.Q("t_" + distinctive[..40])} values ('value {distinctive}'), ('other {distinctive}')");
		_ = await scope.RunAsAdminAsync($"create table {scope.Q("x_" + distinctive[..40])} (a int)");
		CapturingLogger logger = new();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, logger: logger));

		Assert.IsTrue(await session.StreamTableAsync(scope.Name, "t_" + distinctive[..40], ReadEverythingAsync, cancellationToken: Token));
		Assert.IsFalse(await session.StreamTableAsync(scope.Name, "missing_" + distinctive[..40], ReadEverythingAsync, cancellationToken: Token));
		await session.StreamStatementAsync($"select 'value {distinctive}' as c_{distinctive[..40]}", ReadEverythingAsync, cancellationToken: Token);
		_ = await Assert.ThrowsAsync<PostgreSqlException>(() => session.StreamTableAsync(scope.Name, "x_" + distinctive[..40], ReadEverythingAsync, cancellationToken: Token));

		Assert.DoesNotContain(distinctive[..40], logger.AllText, StringComparison.Ordinal);
		Assert.HasCount(1, logger.Messages.Where(static message => message.Contains("Rows streamed: table, 2 row(s) read", StringComparison.Ordinal)), "the table that was read, with its rows");
		Assert.HasCount(1, logger.Messages.Where(static message => message.Contains("Rows streamed: statement, 1 row(s) read", StringComparison.Ordinal)), "the statement");
		Assert.HasCount(1, logger.Messages.Where(static message => message.Contains("Rows streamed: table, 0 row(s) read", StringComparison.Ordinal)), "the table that was not there, with no rows");
		Assert.HasCount(3, logger.Messages.Where(static message => message.StartsWith("Rows streamed:", StringComparison.Ordinal)), "and a failure is no stream of rows");
		Assert.HasCount(1, logger.Messages.Where(static message => message.Contains("operation failed: ServerError, SQLSTATE 42501", StringComparison.Ordinal)));
	}

	private static async Task ReadEverythingAsync(IPostgreSqlRowCursor cursor, CancellationToken token)
	{
		while (await cursor.ReadRowAsync(token))
		{
			for (int i = 0; i < cursor.Columns.Count; i++)
				_ = await ValueAsync(cursor, i, token);
		}
	}

	private static async Task<string?> ValueAsync(IPostgreSqlRowCursor cursor, int ordinal, CancellationToken token)
	{
		if (await cursor.IsNullAsync(ordinal, token))
			return null;

		// Pieces of a size that few values fill, so that every value of the tests is read from more than one piece when it is long and from one when it is short.
		StringBuilder text = new();
		char[] piece = new char[1_000];
		int read;

		while ((read = await cursor.ReadTextAsync(ordinal, piece, token)) > 0)
			_ = text.Append(piece, 0, read);

		return text.ToString();
	}

	private async Task<Streamed> StreamTableAsync(PostgreSqlSession session, TestSchema scope, string relation)
	{
		IReadOnlyList<QueryColumn> columns = [];
		List<string?[]> rows = [];

		bool found = await session.StreamTableAsync(scope.Name, relation, (cursor, token) => CollectAsync(cursor, c => columns = c, rows, token), cancellationToken: Token);

		Assert.IsTrue(found, $"{relation} is there");
		return new Streamed(columns, rows);
	}

	private async Task<Streamed> StreamStatementAsync(PostgreSqlSession session, string sql)
	{
		IReadOnlyList<QueryColumn> columns = [];
		List<string?[]> rows = [];

		await session.StreamStatementAsync(sql, (cursor, token) => CollectAsync(cursor, c => columns = c, rows, token), cancellationToken: Token);

		return new Streamed(columns, rows);
	}

	private static async Task CollectAsync(IPostgreSqlRowCursor cursor, Action<IReadOnlyList<QueryColumn>> columns, List<string?[]> rows, CancellationToken token)
	{
		columns(cursor.Columns);

		while (await cursor.ReadRowAsync(token))
		{
			string?[] row = new string?[cursor.Columns.Count];
			for (int i = 0; i < row.Length; i++)
				row[i] = await ValueAsync(cursor, i, token);

			rows.Add(row);
		}
	}

	private static async Task AssertRefusedAsync<TException>(Func<Task> call, string parameter)
		where TException : ArgumentException
	{
		TException refused = await Assert.ThrowsExactlyAsync<TException>(call);
		Assert.AreEqual(parameter, refused.ParamName);
	}

	private sealed record Streamed(IReadOnlyList<QueryColumn> Columns, List<string?[]> Rows);
}
