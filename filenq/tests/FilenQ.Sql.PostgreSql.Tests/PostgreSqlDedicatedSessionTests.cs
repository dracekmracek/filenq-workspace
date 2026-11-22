// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using FilenQ.TestSupport;

namespace FilenQ.Sql.PostgreSql.Tests;

/// <summary>
/// A session that keeps one connection of its own (<see cref="PostgreSqlConnectionOptions.DedicatedConnection"/>), against a real server: what a person does in one request
/// is still there in the next, a transaction lasts from <c>BEGIN</c> to <c>COMMIT</c>, a request that fails or is stopped inside it undoes only itself, and a connection that is
/// lost ends the session instead of being replaced behind the person's back.
/// </summary>
[TestClass]
public sealed class PostgreSqlDedicatedSessionTests
{
	/// <summary>
	/// What the session's question to the server about the transaction leaves inside the block: <c>SET LOCAL</c> keeps its value until the block ends. A request that was not followed
	/// by a question leaves nothing, so a test can tell from inside the session whether the server was asked.
	/// </summary>
	private const string ProbeFootprint = "select coalesce(current_setting('filenq.probe', true), 'none')";

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task What_one_request_sets_up_in_the_server_session_is_there_in_the_next_one()
	{
		string table = PgTest.UniqueName("temp");
		string application = PgTest.UniqueName("fq");

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: true, dedicated: true, applicationName: application));

		string backend = await ValueAsync(session, "select pg_backend_pid()");
		_ = await session.ExecuteAsync($"create temp table {table} (id int); insert into {table} values (7); set statement_timeout = '123s'", cancellationToken: Token);

		Assert.AreEqual("123s", await ValueAsync(session, "show statement_timeout"));
		Assert.AreEqual("7", await ValueAsync(session, $"select id from {table}"));
		Assert.AreEqual(backend, await ValueAsync(session, "select pg_backend_pid()"), "every request runs in the same server session");
		Assert.AreEqual(1, await ServerActivity.CountBackendsAsync(pg, application), "one connection of the server carries all of it");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Connecting_twice_keeps_one_connection_and_reports_the_same_server()
	{
		string application = PgTest.UniqueName("fq");

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, dedicated: true, applicationName: application));

		PostgreSqlServerInfo first = await session.ConnectAsync(Token);
		PostgreSqlServerInfo second = await session.ConnectAsync(Token);

		Assert.AreEqual(first, second);
		Assert.IsFalse(string.IsNullOrEmpty(first.ServerVersion));
		Assert.AreEqual(1, await ServerActivity.CountBackendsAsync(pg, application));
		Assert.AreEqual("1", await ValueAsync(session, "select 1"));
		Assert.AreEqual(1, await ServerActivity.CountBackendsAsync(pg, application), "a request uses the connection that was made, not another");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_refuses_the_login_is_reported_as_it_is_for_a_pooled_session_and_the_session_is_not_broken()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, dedicated: true, password: "not the password"));

		PostgreSqlException failure = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ConnectAsync(Token));

		Assert.AreEqual(PostgreSqlFailureReason.AuthenticationFailed, failure.Reason);
		Assert.IsFalse(session.IsBroken, "a connection that was never made is not a connection that was lost");
		Assert.AreEqual(PostgreSqlTransactionState.Idle, session.TransactionState);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_pooled_session_has_no_transaction_that_outlives_a_request()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		_ = await session.ExecuteAsync("begin", cancellationToken: Token);

		Assert.AreEqual(PostgreSqlTransactionState.Idle, session.TransactionState);
		Assert.IsFalse(session.IsBroken);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_transaction_lasts_over_requests_and_others_see_its_work_only_when_it_is_committed()
	{
		string table = PgTest.UniqueName("commit");

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: true, dedicated: true));
		await using PostgreSqlSession other = PostgreSqlSession.Create(PgTest.Options(pg));
		_ = await session.ExecuteAsync($"create table {table} (id int)", cancellationToken: Token);
		Assert.AreEqual(PostgreSqlTransactionState.Idle, session.TransactionState);

		_ = await session.ExecuteAsync("begin", cancellationToken: Token);
		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, session.TransactionState);

		_ = await session.ExecuteAsync($"insert into {table} values (1)", cancellationToken: Token);
		_ = await session.ExecuteAsync($"insert into {table} values (2)", cancellationToken: Token);

		Assert.AreEqual("2", await ValueAsync(session, $"select count(*) from {table}"), "the session sees its own work");
		Assert.AreEqual("0", await ValueAsync(other, $"select count(*) from {table}"), "nobody else does");
		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, session.TransactionState);

		_ = await session.ExecuteAsync("commit", cancellationToken: Token);

		Assert.AreEqual(PostgreSqlTransactionState.Idle, session.TransactionState);
		Assert.AreEqual("2", await ValueAsync(other, $"select count(*) from {table}"), "committed work is seen by everyone");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_rolled_back_transaction_leaves_nothing_behind()
	{
		string table = PgTest.UniqueName("rollback");

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: true, dedicated: true));
		_ = await session.ExecuteAsync($"create table {table} (id int)", cancellationToken: Token);

		_ = await session.ExecuteAsync("begin", cancellationToken: Token);
		_ = await session.ExecuteAsync($"insert into {table} values (1), (2), (3)", cancellationToken: Token);
		_ = await session.ExecuteAsync("rollback", cancellationToken: Token);

		Assert.AreEqual(PostgreSqlTransactionState.Idle, session.TransactionState);
		Assert.AreEqual("0", await ValueAsync(session, $"select count(*) from {table}"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_request_that_fails_inside_a_transaction_is_undone_and_the_transaction_goes_on()
	{
		string table = PgTest.UniqueName("failing");

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: true, dedicated: true));
		_ = await session.ExecuteAsync($"create table {table} (id int)", cancellationToken: Token);

		_ = await session.ExecuteAsync("begin", cancellationToken: Token);
		_ = await session.ExecuteAsync($"insert into {table} values (1)", cancellationToken: Token);

		PostgreSqlException failure = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ExecuteAsync($"insert into {table} values (2); select 1/0", cancellationToken: Token));

		Assert.AreEqual("22012", failure.SqlState);
		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, session.TransactionState, "the block did not fail: only the request did");

		_ = await session.ExecuteAsync($"insert into {table} values (3)", cancellationToken: Token);
		_ = await session.ExecuteAsync("commit", cancellationToken: Token);

		Assert.AreEqual("1,3", await ValueAsync(session, $"select string_agg(id::text, ',' order by id) from {table}"), "what came before the failed request stays, the failed request left nothing, what came after is kept");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_setting_made_by_a_request_that_fails_inside_a_transaction_is_undone_and_one_made_by_a_request_that_succeeds_stays()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, dedicated: true));

		_ = await session.ExecuteAsync("begin", cancellationToken: Token);
		_ = await session.ExecuteAsync("set local statement_timeout = '77s'", cancellationToken: Token);
		Assert.AreEqual("77s", await ValueAsync(session, "show statement_timeout"), "a request that ran to its end keeps what it set for the rest of the block");

		_ = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ExecuteAsync("set local statement_timeout = '55s'; select 1/0", cancellationToken: Token));

		Assert.AreEqual("77s", await ValueAsync(session, "show statement_timeout"), "a request that failed set nothing");
		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, session.TransactionState);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_request_that_is_cut_at_the_row_limit_inside_a_transaction_is_undone_and_the_transaction_goes_on()
	{
		const string Fragment = "generate_series(1::bigint, 10000000000::bigint) as endless_in_transaction";

		string table = PgTest.UniqueName("cut");

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: true, dedicated: true));
		_ = await session.ExecuteAsync($"create table {table} (id int)", cancellationToken: Token);

		_ = await session.ExecuteAsync("begin", cancellationToken: Token);
		_ = await session.ExecuteAsync($"insert into {table} values (1)", cancellationToken: Token);
		_ = await session.ExecuteAsync("set local statement_timeout = '77s'", cancellationToken: Token);

		QueryExecutionResult cut = await session.ExecuteAsync($"set local statement_timeout = '55s'; select {Fragment}", new QueryLimits { MaxRows = 5 }, Token);

		Assert.IsTrue(cut.CanceledAfterLimit);
		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, session.TransactionState, "stopping the rest of a result does not fail the block");
		Assert.AreEqual("77s", await ValueAsync(session, "show statement_timeout"), "the cut request was undone as a whole");
		Assert.AreEqual("1", await ValueAsync(session, $"select count(*) from {table}"), "what came before it is there");

		_ = await session.ExecuteAsync("commit", cancellationToken: Token);
		Assert.AreEqual(PostgreSqlTransactionState.Idle, session.TransactionState);
		Assert.IsTrue(await ServerActivity.BecomesIdleAsync(pg, "endless_in_transaction", TimeSpan.FromSeconds(15)), "the server keeps producing rows for a request that was cut");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_request_with_more_result_sets_than_the_limit_leaves_the_transaction_as_it_was()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, dedicated: true));
		_ = await session.ExecuteAsync("begin", cancellationToken: Token);

		QueryExecutionResult result = await session.ExecuteAsync("select 1; select 2; select 3", new QueryLimits { MaxResultSets = 2 }, Token);

		Assert.IsTrue(result.ResultSetsTruncated);
		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, session.TransactionState);
		Assert.AreEqual("9", await ValueAsync(session, "select 9"), "the connection is usable and the block is intact");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_request_that_is_stopped_inside_a_transaction_is_undone_and_the_transaction_goes_on()
	{
		const string Fragment = "pg_sleep(71)";

		string table = PgTest.UniqueName("stopped");

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: true, dedicated: true));
		_ = await session.ExecuteAsync($"create table {table} (id int)", cancellationToken: Token);
		_ = await session.ExecuteAsync("begin", cancellationToken: Token);
		_ = await session.ExecuteAsync($"insert into {table} values (1)", cancellationToken: Token);

		using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
		Task<QueryExecutionResult> running = session.ExecuteAsync($"insert into {table} values (2); select {Fragment}", cancellationToken: stop.Token);

		Assert.IsTrue(await ServerActivity.BecomesActiveAsync(pg, Fragment, TimeSpan.FromSeconds(15)), "the request never started on the server, so stopping it proves nothing");
		await stop.CancelAsync();
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => running.WaitAsync(TimeSpan.FromSeconds(15), Token));

		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, session.TransactionState);
		Assert.AreEqual("1", await ValueAsync(session, $"select count(*) from {table}"), "the stopped request left nothing, and what came before it is there");
		Assert.IsTrue(await ServerActivity.BecomesIdleAsync(pg, Fragment, TimeSpan.FromSeconds(15)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_request_that_runs_out_of_time_inside_a_transaction_is_reported_as_a_timeout_and_the_transaction_goes_on()
	{
		const string Fragment = "pg_sleep(72)";

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, dedicated: true));
		_ = await session.ExecuteAsync("begin", cancellationToken: Token);

		PostgreSqlException failure = await Assert.ThrowsAsync<PostgreSqlException>(() =>
			session.ExecuteAsync($"select {Fragment}", new QueryLimits { CommandTimeout = TimeSpan.FromSeconds(1) }, Token));

		Assert.AreEqual(PostgreSqlFailureReason.Timeout, failure.Reason);
		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, session.TransactionState);
		Assert.AreEqual("5", await ValueAsync(session, "select 5"));
		Assert.IsTrue(await ServerActivity.BecomesIdleAsync(pg, Fragment, TimeSpan.FromSeconds(15)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_transaction_that_a_statement_of_the_person_failed_is_reported_as_failed_and_only_a_rollback_leaves_it()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, dedicated: true));

		// The request controls the block, so it runs as written, and the block is what the server makes of it.
		PostgreSqlException first = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ExecuteAsync("begin; select 1/0", cancellationToken: Token));

		Assert.AreEqual("22012", first.SqlState);
		Assert.AreEqual(PostgreSqlTransactionState.InFailedTransaction, session.TransactionState);

		PostgreSqlException refused = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ExecuteAsync("select 1", cancellationToken: Token));

		Assert.AreEqual("25P02", refused.SqlState, "in_failed_sql_transaction: the server refuses everything but a rollback");
		Assert.AreEqual(PostgreSqlTransactionState.InFailedTransaction, session.TransactionState);

		_ = await session.ExecuteAsync("rollback", cancellationToken: Token);

		Assert.AreEqual(PostgreSqlTransactionState.Idle, session.TransactionState);
		Assert.AreEqual("1", await ValueAsync(session, "select 1"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_rollback_to_a_savepoint_of_the_person_makes_a_failed_transaction_usable_again()
	{
		string table = PgTest.UniqueName("savepoint");

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: true, dedicated: true));
		_ = await session.ExecuteAsync($"create table {table} (id int)", cancellationToken: Token);

		_ = await session.ExecuteAsync($"begin; insert into {table} values (1); savepoint mine", cancellationToken: Token);
		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, session.TransactionState);

		_ = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ExecuteAsync("savepoint again; select 1/0", cancellationToken: Token));
		Assert.AreEqual(PostgreSqlTransactionState.InFailedTransaction, session.TransactionState);

		_ = await session.ExecuteAsync("rollback to savepoint mine", cancellationToken: Token);

		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, session.TransactionState, "the server says the block works again, and the session asks it");

		_ = await session.ExecuteAsync($"insert into {table} values (2)", cancellationToken: Token);
		_ = await session.ExecuteAsync("commit", cancellationToken: Token);

		Assert.AreEqual("1,2", await ValueAsync(session, $"select string_agg(id::text, ',' order by id) from {table}"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_savepoints_of_the_person_are_not_touched_by_the_savepoint_of_a_request()
	{
		string table = PgTest.UniqueName("mine");

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: true, dedicated: true));
		_ = await session.ExecuteAsync($"create table {table} (id int)", cancellationToken: Token);

		_ = await session.ExecuteAsync("begin; savepoint mine", cancellationToken: Token);
		_ = await session.ExecuteAsync($"insert into {table} values (1)", cancellationToken: Token);
		_ = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ExecuteAsync("select 1/0", cancellationToken: Token));
		_ = await session.ExecuteAsync($"insert into {table} values (2)", cancellationToken: Token);

		Assert.AreEqual("2", await ValueAsync(session, $"select count(*) from {table}"));

		_ = await session.ExecuteAsync("rollback to savepoint mine", cancellationToken: Token);

		Assert.AreEqual("0", await ValueAsync(session, $"select count(*) from {table}"), "the savepoint of the person was still there, and took everything back to where the person set it");
		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, session.TransactionState);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_commit_that_chains_leaves_a_new_transaction_open()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, dedicated: true));
		_ = await session.ExecuteAsync("begin", cancellationToken: Token);

		_ = await session.ExecuteAsync("commit and chain", cancellationToken: Token);

		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, session.TransactionState, "a plain commit would have left none: the words do not tell, so the server was asked");

		_ = await session.ExecuteAsync("rollback", cancellationToken: Token);
		Assert.AreEqual(PostgreSqlTransactionState.Idle, session.TransactionState);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_second_begin_inside_a_transaction_changes_nothing()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, dedicated: true));

		_ = await session.ExecuteAsync("begin", cancellationToken: Token);
		_ = await session.ExecuteAsync("begin", cancellationToken: Token);

		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, session.TransactionState);

		_ = await session.ExecuteAsync("commit", cancellationToken: Token);
		Assert.AreEqual(PostgreSqlTransactionState.Idle, session.TransactionState, "one commit ends it: it was never a block inside a block");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_request_that_the_read_only_guard_refuses_does_not_fail_the_transaction()
	{
		string table = PgTest.UniqueName("guarded");

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession writer = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: true));
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, dedicated: true));
		_ = await writer.ExecuteAsync($"create table {table} (id int)", cancellationToken: Token);

		_ = await session.ExecuteAsync("begin", cancellationToken: Token);
		PostgreSqlException refused = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ExecuteAsync($"insert into {table} values (1)", cancellationToken: Token));

		Assert.AreEqual("25006", refused.SqlState, "read_only_sql_transaction: the block of a read-only session is read-only");
		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, session.TransactionState);
		Assert.AreEqual("0", await ValueAsync(session, $"select count(*) from {table}"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_request_inside_a_transaction_returns_what_it_would_return_outside_it()
	{
		string table = PgTest.UniqueName("shape");

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: true, dedicated: true));
		_ = await session.ExecuteAsync($"create table {table} (id int)", cancellationToken: Token);
		_ = await session.ExecuteAsync("begin", cancellationToken: Token);

		QueryExecutionResult inserted = await session.ExecuteAsync($"insert into {table} values (1), (2), (3)", cancellationToken: Token);

		Assert.IsEmpty(inserted.ResultSets, "the savepoint and its release are not results");
		Assert.AreEqual(3L, inserted.RowsAffected);

		QueryExecutionResult two = await session.ExecuteAsync("select 1 as a; select 2 as b", cancellationToken: Token);

		Assert.HasCount(2, two.ResultSets);
		Assert.AreEqual("a", two.ResultSets[0].Columns.Single().Name);
		Assert.AreEqual("2", two.ResultSets[1].Rows.Single()[0].Text);
		Assert.IsNull(two.RowsAffected);
		Assert.IsFalse(two.CanceledAfterLimit);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	[DataRow("select 1 -- a comment at the end")]
	[DataRow("select 1;")]
	[DataRow("select 1;\n\n  ")]
	[DataRow("select 1; -- and then a comment")]
	[DataRow("/* a comment first */ select 1")]
	[DataRow("select 1 /* a comment at the end */")]
	[DataRow("select 1;;; ")]
	public async Task How_a_request_ends_does_not_matter_inside_a_transaction(string sql)
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, dedicated: true));
		_ = await session.ExecuteAsync("begin", cancellationToken: Token);

		Assert.AreEqual("1", await ValueAsync(session, sql));
		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, session.TransactionState);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	[DataRow("-- only a comment")]
	[DataRow("/* only a comment */")]
	[DataRow(";")]
	public async Task A_request_with_no_statement_does_nothing_inside_a_transaction(string sql)
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, dedicated: true));
		_ = await session.ExecuteAsync("begin", cancellationToken: Token);

		QueryExecutionResult result = await session.ExecuteAsync(sql, cancellationToken: Token);

		Assert.IsEmpty(result.ResultSets);
		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, session.TransactionState);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_request_that_says_what_it_leaves_behind_is_not_followed_by_a_question_to_the_server()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, dedicated: true));

		_ = await session.ExecuteAsync("begin", cancellationToken: Token);
		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, session.TransactionState);
		Assert.AreNotEqual("on", await ValueAsync(session, ProbeFootprint), "BEGIN alone says that a block is open");

		_ = await session.ExecuteAsync("select 1", cancellationToken: Token);
		Assert.AreNotEqual("on", await ValueAsync(session, ProbeFootprint), "a request that ran in its savepoint to the end changed nothing about the block");

		_ = await session.ExecuteAsync("commit", cancellationToken: Token);
		Assert.AreEqual(PostgreSqlTransactionState.Idle, session.TransactionState);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	[DataRow("savepoint a")]
	[DataRow("begin; select 1")]
	[DataRow("release savepoint a")]
	public async Task A_request_that_may_have_changed_the_transaction_in_a_way_that_its_words_do_not_say_is_followed_by_a_question_to_the_server(string sql)
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, dedicated: true));
		_ = await session.ExecuteAsync("begin; savepoint a", cancellationToken: Token);
		_ = await session.ExecuteAsync("reset filenq.probe", cancellationToken: Token);
		Assert.AreNotEqual("on", await ValueAsync(session, ProbeFootprint), "the mark of the setup is cleared, so that only a question asked after the request can set it");

		_ = await session.ExecuteAsync(sql, cancellationToken: Token);

		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, session.TransactionState);
		Assert.AreEqual("on", await ValueAsync(session, ProbeFootprint), "the server was asked, and the question leaves its mark inside the block");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_question_to_the_server_does_not_depend_on_which_messages_the_person_asked_it_to_send()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, dedicated: true));
		_ = await session.ExecuteAsync("set client_min_messages = error", cancellationToken: Token);

		_ = await session.ExecuteAsync("begin; savepoint a", cancellationToken: Token);
		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, session.TransactionState, "a block that the server says nothing about is still a block");

		_ = await session.ExecuteAsync("rollback", cancellationToken: Token);
		PostgreSqlException outside = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ExecuteAsync("savepoint x", cancellationToken: Token));

		Assert.AreEqual("25P01", outside.SqlState, "no_active_sql_transaction");
		Assert.AreEqual(PostgreSqlTransactionState.Idle, session.TransactionState, "no block is open, and the server was not asked to say so with a message");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Requests_of_one_session_run_one_at_a_time_in_the_order_they_came()
	{
		const string Fragment = "pg_sleep(2.5)";

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, dedicated: true));
		_ = await session.ConnectAsync(Token);

		Task<QueryExecutionResult> first = session.ExecuteAsync($"select {Fragment}, 'first'", cancellationToken: Token);
		Assert.IsTrue(await ServerActivity.BecomesActiveAsync(pg, Fragment, TimeSpan.FromSeconds(15)), "the first request never started");

		Task<QueryExecutionResult> second = session.ExecuteAsync("select 'second'", cancellationToken: Token);
		await Task.Delay(700, Token);

		Assert.IsFalse(second.IsCompleted, "the second request waits for its turn instead of running beside the first");
		Assert.AreEqual("first", (await first).ResultSets.Single().Rows.Single()[1].Text);
		Assert.AreEqual("second", PgTest.Only(await second));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_request_that_waits_for_its_turn_can_be_given_up_without_disturbing_the_one_that_runs()
	{
		const string Fragment = "pg_sleep(2.6)";

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, dedicated: true));
		_ = await session.ConnectAsync(Token);

		Task<QueryExecutionResult> running = session.ExecuteAsync($"select {Fragment}, 'finished'", cancellationToken: Token);
		Assert.IsTrue(await ServerActivity.BecomesActiveAsync(pg, Fragment, TimeSpan.FromSeconds(15)));

		using CancellationTokenSource giveUp = CancellationTokenSource.CreateLinkedTokenSource(Token);
		Task<QueryExecutionResult> waiting = session.ExecuteAsync("select 'never'", cancellationToken: giveUp.Token);
		await giveUp.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(15), Token));
		Assert.AreEqual("finished", (await running).ResultSets.Single().Rows.Single()[1].Text);
		Assert.AreEqual("after", PgTest.Only(await session.ExecuteAsync("select 'after'", cancellationToken: Token)), "the line of requests is intact");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_connection_that_the_server_ends_is_the_end_of_the_session_and_nothing_connects_in_its_place()
	{
		string table = PgTest.UniqueName("lost");
		string application = PgTest.UniqueName("fq");

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: true, dedicated: true, applicationName: application));
		await using PostgreSqlSession other = PostgreSqlSession.Create(PgTest.Options(pg));
		_ = await session.ExecuteAsync($"create table {table} (id int)", cancellationToken: Token);
		_ = await session.ExecuteAsync("begin", cancellationToken: Token);
		_ = await session.ExecuteAsync($"insert into {table} values (1)", cancellationToken: Token);
		int backend = int.Parse(await ValueAsync(session, "select pg_backend_pid()"), System.Globalization.CultureInfo.InvariantCulture);

		await ServerActivity.TerminateAsync(pg, backend);

		PostgreSqlException lost = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ExecuteAsync("select 1", cancellationToken: Token));

		Assert.AreEqual(PostgreSqlFailureReason.ConnectionLost, lost.Reason);
		Assert.IsTrue(session.IsBroken);
		Assert.AreEqual(PostgreSqlTransactionState.Idle, session.TransactionState, "the transaction is gone with the connection");

		PostgreSqlException again = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ExecuteAsync("select 2", cancellationToken: Token));

		Assert.AreEqual(PostgreSqlFailureReason.ConnectionLost, again.Reason, "the session does not take another connection and run the request outside the transaction");
		_ = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ConnectAsync(Token));
		Assert.AreEqual(0, await ServerActivity.CountBackendsAsync(pg, application), "no connection of the session is left, and none was made");
		Assert.AreEqual("0", await ValueAsync(other, $"select count(*) from {table}"), "what the transaction did was rolled back by the server");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_connection_that_the_server_ends_for_an_idle_transaction_says_why()
	{
		string application = PgTest.UniqueName("fq");

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, dedicated: true, applicationName: application));
		_ = await session.ExecuteAsync("set idle_in_transaction_session_timeout = '1s'", cancellationToken: Token);
		_ = await session.ExecuteAsync("begin", cancellationToken: Token);

		Stopwatch waited = Stopwatch.StartNew();
		while (await ServerActivity.CountBackendsAsync(pg, application) > 0)
		{
			Assert.IsLessThan(30_000L, waited.ElapsedMilliseconds, "the server never ended the idle transaction");
			await Task.Delay(200, Token);
		}

		PostgreSqlException lost = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ExecuteAsync("select 1", cancellationToken: Token));

		Assert.AreEqual(PostgreSqlFailureReason.ConnectionLost, lost.Reason);
		Assert.AreEqual("25P03", lost.SqlState, "idle_in_transaction_session_timeout");
		Assert.Contains("idle-in-transaction", lost.Message, StringComparison.Ordinal);
		Assert.IsTrue(session.IsBroken);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Closing_a_session_that_has_a_transaction_open_rolls_it_back_and_closes_the_connection()
	{
		string table = PgTest.UniqueName("closed");
		string application = PgTest.UniqueName("fq");

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession other = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: true));
		_ = await other.ExecuteAsync($"create table {table} (id int)", cancellationToken: Token);

		PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: true, dedicated: true, applicationName: application));
		_ = await session.ExecuteAsync("begin", cancellationToken: Token);
		_ = await session.ExecuteAsync($"insert into {table} values (1)", cancellationToken: Token);
		Assert.AreEqual(1, await ServerActivity.CountBackendsAsync(pg, application));

		await session.DisposeAsync();

		Stopwatch waited = Stopwatch.StartNew();
		while (await ServerActivity.CountBackendsAsync(pg, application) > 0)
		{
			Assert.IsLessThan(15_000L, waited.ElapsedMilliseconds, "the connection of the closed session is still there");
			await Task.Delay(100, Token);
		}

		Assert.AreEqual("0", await ValueAsync(other, $"select count(*) from {table}"), "what was not committed is not there");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Closing_a_session_stops_the_request_that_runs()
	{
		const string Fragment = "pg_sleep(73)";
		string application = PgTest.UniqueName("fq");

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, dedicated: true, applicationName: application));
		Task<QueryExecutionResult> running = session.ExecuteAsync($"select {Fragment}", cancellationToken: Token);
		Assert.IsTrue(await ServerActivity.BecomesActiveAsync(pg, Fragment, TimeSpan.FromSeconds(15)), "the request never started on the server, so closing proves nothing");

		Stopwatch stopwatch = Stopwatch.StartNew();
		await session.DisposeAsync();
		stopwatch.Stop();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => running.WaitAsync(TimeSpan.FromSeconds(15), Token));
		Assert.IsLessThan(10_000L, stopwatch.ElapsedMilliseconds);
		Assert.IsTrue(await ServerActivity.BecomesIdleAsync(pg, Fragment, TimeSpan.FromSeconds(15)), "the server is still sleeping in the request of a closed session");

		// The connection was in use when the session was closed, and nothing gives it back to the pool, so the session itself has to end it.
		Stopwatch waited = Stopwatch.StartNew();
		while (await ServerActivity.CountBackendsAsync(pg, application) > 0)
		{
			Assert.IsLessThan(15_000L, waited.ElapsedMilliseconds, "the connection of the closed session is still there");
			await Task.Delay(100, Token);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_request_that_ends_in_a_comment_still_releases_its_savepoint()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, dedicated: true));
		_ = await session.ExecuteAsync("begin", cancellationToken: Token);
		_ = await session.ExecuteAsync("select 1 -- and nothing after it", cancellationToken: Token);

		// The savepoint of a request is the session's own and is gone when the request is over, so that the person has nothing of it to release.
		PostgreSqlException missing = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ExecuteAsync("release savepoint filenq_request", cancellationToken: Token));

		Assert.AreEqual("3B001", missing.SqlState);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_savepoint_of_a_request_that_failed_is_gone_when_the_block_is_usable_again()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, dedicated: true));
		_ = await session.ExecuteAsync("begin", cancellationToken: Token);
		_ = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ExecuteAsync("select 1/0", cancellationToken: Token));
		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, session.TransactionState);

		PostgreSqlException missing = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ExecuteAsync("release savepoint filenq_request", cancellationToken: Token));

		Assert.AreEqual("3B001", missing.SqlState);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_begin_that_the_server_refuses_does_not_open_a_transaction_in_the_belief_of_the_session()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, dedicated: true));

		PostgreSqlException refused = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ExecuteAsync("begin isolation level nonsense", cancellationToken: Token));

		Assert.AreEqual("42601", refused.SqlState);
		Assert.AreEqual(PostgreSqlTransactionState.Idle, session.TransactionState, "nothing began, and the words of the request alone must not say otherwise when it failed");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_log_of_a_dedicated_session_tells_each_change_of_the_transaction_once_and_never_a_statement()
	{
		const string Secret = "value-that-must-not-be-logged-731";
		CapturingLogger logger = new();

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, dedicated: true, logger: logger));
		_ = await session.ExecuteAsync($"select '{Secret}'", cancellationToken: Token);
		_ = await session.ExecuteAsync("begin", cancellationToken: Token);
		_ = await session.ExecuteAsync($"select '{Secret}'", cancellationToken: Token);
		_ = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ExecuteAsync($"select 1/0 -- {Secret}", cancellationToken: Token));
		_ = await session.ExecuteAsync("commit", cancellationToken: Token);

		string[] changes = [.. logger.Messages.Where(static message => message.Contains("The transaction of the session is now", StringComparison.Ordinal))];

		Assert.HasCount(2, changes, "the transaction began and ended; a request that left it as it was is not a change, and neither is a request that failed and was undone");
		Assert.Contains("InTransaction", changes[0], StringComparison.Ordinal);
		Assert.Contains("Idle", changes[1], StringComparison.Ordinal);
		Assert.Contains("connection established", logger.AllText, StringComparison.Ordinal);
		Assert.DoesNotContain(Secret, logger.AllText, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Closing_a_session_says_in_the_log_that_a_transaction_was_open_only_when_one_was()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();

		CapturingLogger withTransaction = new();
		PostgreSqlSession open = PostgreSqlSession.Create(PgTest.Options(pg, dedicated: true, logger: withTransaction));
		_ = await open.ExecuteAsync("begin", cancellationToken: Token);
		await open.DisposeAsync();

		CapturingLogger withoutTransaction = new();
		PostgreSqlSession idle = PostgreSqlSession.Create(PgTest.Options(pg, dedicated: true, logger: withoutTransaction));
		_ = await idle.ExecuteAsync("select 1", cancellationToken: Token);
		await idle.DisposeAsync();

		Assert.Contains("closed while a transaction was open", withTransaction.AllText, StringComparison.Ordinal);
		Assert.DoesNotContain("closed while a transaction was open", withoutTransaction.AllText, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_log_of_a_lost_connection_says_whether_a_transaction_was_open()
	{
		string withTransaction = await LogOfALossAsync(transactionOpen: true);
		string withoutTransaction = await LogOfALossAsync(transactionOpen: false);

		Assert.Contains("a transaction was open: True", withTransaction, StringComparison.Ordinal);
		Assert.Contains("a transaction was open: False", withoutTransaction, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_statement_that_turns_the_read_only_guard_off_keeps_it_off_for_the_rest_of_the_session()
	{
		// Documents a limit on purpose: the session is the person's, so what a statement sets lasts, the read-only default included (the guard was never a boundary).
		string table = PgTest.UniqueName("guard");

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: false, dedicated: true));

		PostgreSqlException refused = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ExecuteAsync($"create table {table} (id int)", cancellationToken: Token));

		Assert.AreEqual("25006", refused.SqlState, "read-only until a statement says otherwise");

		_ = await session.ExecuteAsync("set default_transaction_read_only = off", cancellationToken: Token);
		_ = await session.ExecuteAsync($"create table {table} (id int)", cancellationToken: Token);
		_ = await session.ExecuteAsync($"drop table {table}", cancellationToken: Token);
	}

	private async Task<string> LogOfALossAsync(bool transactionOpen)
	{
		CapturingLogger logger = new();

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, dedicated: true, logger: logger));

		if (transactionOpen)
			_ = await session.ExecuteAsync("begin", cancellationToken: Token);

		int backend = int.Parse(await ValueAsync(session, "select pg_backend_pid()"), System.Globalization.CultureInfo.InvariantCulture);

		await ServerActivity.TerminateAsync(pg, backend);
		_ = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ExecuteAsync("select 1", cancellationToken: Token));

		return logger.AllText;
	}

	private async Task<string> ValueAsync(PostgreSqlSession session, string sql)
		=> PgTest.Only(await session.ExecuteAsync(sql, cancellationToken: Token));
}
