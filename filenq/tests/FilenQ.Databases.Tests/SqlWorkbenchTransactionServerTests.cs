// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Sql.PostgreSql;
using FilenQ.TestSupport;

namespace FilenQ.Databases.Tests;

/// <summary>
/// The transaction of a SQL window against a real PostgreSQL server with TLS: what the fake connections of <see cref="SqlWorkbenchTransactionTests"/> say a session does is what a
/// session does. Every effect is checked from outside with <c>psql</c> (see <see cref="ServerLook"/>), never on the word of the window.
/// </summary>
[TestClass]
public sealed class SqlWorkbenchTransactionServerTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_transaction_keeps_the_statements_of_a_window_together_and_nobody_sees_them_before_the_commit()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		string table = NewTable();
		string marker = await window.MarkSessionAsync(Token);

		await window.SucceedAsync($"create table {table} (id int)", Token);

		SqlRun begun = await window.Workbench.BeginAsync(Token);

		Assert.AreEqual(SqlRunOutcome.Succeeded, begun.Outcome);
		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, window.Workbench.Snapshot.Transaction);

		await window.SucceedAsync($"insert into {table} values (1)", Token);
		await window.SucceedAsync($"insert into {table} values (2)", Token);

		SqlRun inside = await window.SucceedAsync($"select count(*) from {table}", Token);

		Assert.AreEqual("2", Only(inside), "the window sees what it did");
		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, window.Workbench.Snapshot.Transaction, "statements do not end the transaction");
		Assert.AreEqual("0", await ServerLook.CountRowsAsync(window.Pg, table), "nobody else sees it yet");
		Assert.AreEqual(1, await ServerLook.CountSessionsAsync(window.Pg, marker, "idle in transaction"), "the server agrees: one session, between two statements of a transaction");
		Assert.AreEqual(1, await ServerLook.CountSessionsAsync(window.Pg, marker), "and all the statements ran on that one session");

		SqlRun committed = await window.Workbench.CommitAsync(Token);

		Assert.AreEqual(SqlRunOutcome.Succeeded, committed.Outcome);
		Assert.AreEqual(PostgreSqlTransactionState.Idle, window.Workbench.Snapshot.Transaction);
		Assert.AreEqual("2", await ServerLook.CountRowsAsync(window.Pg, table), "now they are there");
		Assert.AreEqual(1, await ServerLook.CountSessionsAsync(window.Pg, marker, "idle"));
		Assert.DoesNotContain(table, window.Harness.Logger.AllText, StringComparison.Ordinal, "what was typed is not logged");

		Assert.AreEqual(SqlConnectOutcome.Connected, await window.Workbench.ConnectAsync(cancellationToken: Token), "with no transaction open, a new connection is allowed");
		Assert.AreEqual(PostgreSqlTransactionState.Idle, window.Workbench.Snapshot.Transaction);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_rollback_leaves_nothing_of_what_the_transaction_did()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		string table = NewTable();
		string marker = await window.MarkSessionAsync(Token);

		await window.SucceedAsync($"create table {table} (id int)", Token);
		await window.SucceedAsync($"insert into {table} values (1)", Token);
		_ = await window.Workbench.BeginAsync(Token);
		await window.SucceedAsync($"insert into {table} values (2), (3)", Token);
		await window.SucceedAsync($"delete from {table} where id = 1", Token);

		Assert.AreEqual("2", Only(await window.SucceedAsync($"select count(*) from {table}", Token)));

		SqlRun rolledBack = await window.Workbench.RollbackAsync(Token);

		Assert.AreEqual(SqlRunOutcome.Succeeded, rolledBack.Outcome);
		Assert.AreEqual(PostgreSqlTransactionState.Idle, window.Workbench.Snapshot.Transaction);
		Assert.AreEqual("1", await ServerLook.CountRowsAsync(window.Pg, table), "only the row from before the transaction is left");
		Assert.AreEqual("1", Only(await window.SucceedAsync($"select count(*) from {table}", Token)));
		Assert.AreEqual(1, await ServerLook.CountSessionsAsync(window.Pg, marker, "idle"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_statement_that_fails_in_the_middle_of_a_transaction_undoes_itself_and_not_the_transaction()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		string table = NewTable();

		await window.SucceedAsync($"create table {table} (id int)", Token);
		_ = await window.Workbench.BeginAsync(Token);
		await window.SucceedAsync($"insert into {table} values (1)", Token);

		SqlRun failed = await window.Workbench.RunAsync("select 1/0", Token);

		Assert.AreEqual(SqlRunOutcome.Failed, failed.Outcome);
		Assert.Contains("SQLSTATE 22012", failed.Failure!.Message, StringComparison.Ordinal, "the server's own word: division_by_zero");
		Assert.AreEqual(SqlWorkbenchState.Ready, window.Workbench.Snapshot.State);
		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, window.Workbench.Snapshot.Transaction, "the block is open, and not failed");
		Assert.IsTrue(window.Workbench.Snapshot.CanCommit);

		SqlRun halfDone = await window.Workbench.RunAsync($"insert into {table} values (3); select 1/0", Token);

		Assert.AreEqual(SqlRunOutcome.Failed, halfDone.Outcome);
		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, window.Workbench.Snapshot.Transaction);

		await window.SucceedAsync($"insert into {table} values (2)", Token);
		_ = await window.Workbench.CommitAsync(Token);

		Assert.AreEqual("2", await ServerLook.CountRowsAsync(window.Pg, table), "the rows 1 and 2: a request that failed took nothing with it but itself");
		Assert.AreEqual("1,2", (await window.Pg.RunPsqlAsync($"select string_agg(id::text, ',' order by id) from {table}", database: PostgreSqlFixture.DatabaseName)).Trim());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_transaction_that_the_person_lets_fail_is_a_failed_transaction_and_only_a_rollback_gets_out_of_it()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		string table = NewTable();

		await window.SucceedAsync($"create table {table} (id int)", Token);

		SqlRun failed = await window.Workbench.RunAsync($"begin; insert into {table} values (1); select 1/0", Token);

		Assert.AreEqual(SqlRunOutcome.Failed, failed.Outcome);

		SqlWorkbenchSnapshot snapshot = window.Workbench.Snapshot;

		Assert.AreEqual(PostgreSqlTransactionState.InFailedTransaction, snapshot.Transaction, "the server says that the block is failed");
		Assert.IsFalse(snapshot.CanCommit);
		Assert.IsTrue(snapshot.CanRollback);
		Assert.IsFalse(snapshot.CanConnect);

		SqlRun refused = await window.Workbench.RunAsync("select 1", Token);

		Assert.AreEqual(SqlRunOutcome.Failed, refused.Outcome);
		Assert.Contains("SQLSTATE 25P02", refused.Failure!.Message, StringComparison.Ordinal, "the server's own word: in_failed_sql_transaction");
		Assert.AreEqual(PostgreSqlTransactionState.InFailedTransaction, window.Workbench.Snapshot.Transaction);
		Assert.AreEqual(SqlRejection.TransactionFailed, (await window.Workbench.CommitAsync(Token)).Rejection);

		SqlRun rolledBack = await window.Workbench.RollbackAsync(Token);

		Assert.AreEqual(SqlRunOutcome.Succeeded, rolledBack.Outcome);
		Assert.AreEqual(PostgreSqlTransactionState.Idle, window.Workbench.Snapshot.Transaction);
		Assert.AreEqual("0", await ServerLook.CountRowsAsync(window.Pg, table));
		Assert.AreEqual("1", Only(await window.SucceedAsync("select 1", Token)), "the window is as it was");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_statement_that_is_stopped_inside_a_transaction_undoes_itself_and_the_transaction_goes_on()
	{
		const string Fragment = "pg_sleep(64.1)";

		await using Window window = await Window.OpenAsync(writes: true, Token);
		string table = NewTable();

		await window.SucceedAsync($"create table {table} (id int)", Token);
		_ = await window.Workbench.BeginAsync(Token);
		await window.SucceedAsync($"insert into {table} values (1)", Token);

		Task<SqlRun> running = window.Workbench.RunAsync($"insert into {table} values (9); select {Fragment}", Token);

		Assert.IsTrue(await ServerLook.WaitForActivityAsync(window.Pg, Fragment, active: true, Token), "the statement never started on the server, so stopping it proves nothing");

		window.Workbench.Cancel();

		SqlRun run = await running.WaitAsync(TimeSpan.FromSeconds(30), Token);

		Assert.AreEqual(SqlRunOutcome.Canceled, run.Outcome);
		Assert.IsTrue(await ServerLook.WaitForActivityAsync(window.Pg, Fragment, active: false, Token));
		Assert.AreEqual(SqlWorkbenchState.Ready, window.Workbench.Snapshot.State);
		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, window.Workbench.Snapshot.Transaction, "the stop took the statement and not the transaction");

		await window.SucceedAsync($"insert into {table} values (2)", Token);
		_ = await window.Workbench.CommitAsync(Token);

		Assert.AreEqual("1,2", (await window.Pg.RunPsqlAsync($"select string_agg(id::text, ',' order by id) from {table}", database: PostgreSqlFixture.DatabaseName)).Trim(), "the row of the stopped request was undone with it");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_transaction_that_the_person_writes_in_sql_is_followed_like_one_that_the_buttons_make()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		string table = NewTable();

		await window.SucceedAsync($"create table {table} (id int)", Token);
		await window.SucceedAsync("begin", Token);

		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, window.Workbench.Snapshot.Transaction);

		await window.SucceedAsync($"insert into {table} values (1)", Token);
		await window.SucceedAsync("rollback", Token);

		Assert.AreEqual(PostgreSqlTransactionState.Idle, window.Workbench.Snapshot.Transaction);
		Assert.AreEqual("0", await ServerLook.CountRowsAsync(window.Pg, table));

		await window.SucceedAsync("start transaction; insert into " + table + " values (5); commit", Token);

		Assert.AreEqual(PostgreSqlTransactionState.Idle, window.Workbench.Snapshot.Transaction);
		Assert.AreEqual("1", await ServerLook.CountRowsAsync(window.Pg, table));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_new_connection_cannot_be_made_while_a_transaction_is_open_and_the_transaction_is_still_there_afterwards()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		string table = NewTable();

		await window.SucceedAsync($"create table {table} (id int)", Token);
		_ = await window.Workbench.BeginAsync(Token);
		await window.SucceedAsync($"insert into {table} values (1)", Token);

		_ = await Assert.ThrowsAsync<InvalidOperationException>(() => window.Workbench.ConnectAsync(cancellationToken: Token));

		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, window.Workbench.Snapshot.Transaction);
		Assert.AreEqual("1", Only(await window.SucceedAsync($"select count(*) from {table}", Token)), "the same session, with its transaction");
		Assert.AreEqual("0", await ServerLook.CountRowsAsync(window.Pg, table));

		_ = await window.Workbench.CommitAsync(Token);

		Assert.AreEqual("1", await ServerLook.CountRowsAsync(window.Pg, table));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_window_that_may_only_read_can_still_begin_and_end_a_transaction_and_cannot_change_data_in_it()
	{
		await using Window window = await Window.OpenAsync(writes: false, Token);
		string table = NewTable();

		SqlRun begun = await window.Workbench.BeginAsync(Token);

		Assert.AreEqual(SqlRunOutcome.Succeeded, begun.Outcome);
		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, window.Workbench.Snapshot.Transaction);

		SqlRun refused = await window.Workbench.RunAsync($"create table {table} (id int)", Token);

		Assert.AreEqual(SqlRunOutcome.Failed, refused.Outcome);
		Assert.Contains("SQLSTATE 25006", refused.Failure!.Message, StringComparison.Ordinal, "the server's own word: read_only_sql_transaction");
		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, window.Workbench.Snapshot.Transaction, "the refusal did not fail the block");
		Assert.AreEqual("1", Only(await window.SucceedAsync("select 1", Token)));

		SqlRun rolledBack = await window.Workbench.RollbackAsync(Token);

		Assert.AreEqual(SqlRunOutcome.Succeeded, rolledBack.Outcome);
		Assert.AreEqual(PostgreSqlTransactionState.Idle, window.Workbench.Snapshot.Transaction);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_window_that_is_closed_with_a_transaction_open_rolls_it_back_and_the_server_forgets_the_session()
	{
		Window window = await Window.OpenAsync(writes: true, Token);
		string table = NewTable();
		string marker = await window.MarkSessionAsync(Token);

		try
		{
			await window.SucceedAsync($"create table {table} (id int)", Token);
			_ = await window.Workbench.BeginAsync(Token);
			await window.SucceedAsync($"insert into {table} values (1)", Token);

			Assert.AreEqual(1, await ServerLook.CountSessionsAsync(window.Pg, marker, "idle in transaction"));
		}
		finally
		{
			await window.DisposeAsync();
		}

		Assert.IsTrue(await ServerLook.WaitForSessionsAsync(window.Pg, marker, null, 0, Token), "the session is still on the server after the window was closed");
		Assert.AreEqual("0", await ServerLook.CountRowsAsync(window.Pg, table), "what was not committed is gone");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_transaction_whose_session_the_server_ended_is_gone_and_the_window_says_so_and_connects_again_with_none()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		string table = NewTable();
		string marker = await window.MarkSessionAsync(Token);

		await window.SucceedAsync($"create table {table} (id int)", Token);
		_ = await window.Workbench.BeginAsync(Token);
		await window.SucceedAsync($"insert into {table} values (1)", Token);
		await ServerLook.TerminateSessionsAsync(window.Pg, marker);

		Assert.IsTrue(await ServerLook.WaitForSessionsAsync(window.Pg, marker, null, 0, Token), "the server did not end the session");

		SqlRun run = await window.Workbench.RunAsync("select 1", Token);

		Assert.AreEqual(SqlRunOutcome.Failed, run.Outcome);
		Assert.AreEqual("The connection was lost", run.Failure!.Title);
		Assert.Contains("terminating connection due to administrator command", run.Failure.Message, StringComparison.Ordinal, "what the server said");
		Assert.Contains("transaction that was open is gone", run.Failure.Message, StringComparison.Ordinal);

		SqlWorkbenchSnapshot lost = window.Workbench.Snapshot;

		Assert.AreEqual(SqlWorkbenchState.Lost, lost.State);
		Assert.AreEqual(PostgreSqlTransactionState.Idle, lost.Transaction);
		Assert.Contains("transaction that was open is gone", lost.ConnectionFailure!.Message, StringComparison.Ordinal);
		Assert.IsTrue(lost.CanConnect);
		Assert.AreEqual(SqlRejection.NotReady, (await window.Workbench.RunAsync("select 1", Token)).Rejection, "the window does not run anything on a session that is gone");
		Assert.AreEqual("0", await ServerLook.CountRowsAsync(window.Pg, table), "the server rolled it back");

		Assert.AreEqual(SqlConnectOutcome.Connected, await window.Workbench.ConnectAsync(cancellationToken: Token));
		Assert.AreEqual(SqlWorkbenchState.Ready, window.Workbench.Snapshot.State);
		Assert.AreEqual(PostgreSqlTransactionState.Idle, window.Workbench.Snapshot.Transaction);
		Assert.AreEqual("1", Only(await window.SucceedAsync("select 1", Token)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_that_the_server_ended_with_no_transaction_open_is_lost_in_the_same_way_without_a_word_about_one()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		string marker = await window.MarkSessionAsync(Token);

		await ServerLook.TerminateSessionsAsync(window.Pg, marker);

		Assert.IsTrue(await ServerLook.WaitForSessionsAsync(window.Pg, marker, null, 0, Token));

		SqlRun run = await window.Workbench.RunAsync("select 1", Token);

		Assert.AreEqual(SqlRunOutcome.Failed, run.Outcome);
		Assert.AreEqual(SqlWorkbenchState.Lost, window.Workbench.Snapshot.State);
		Assert.DoesNotContain("transaction", run.Failure!.Message, StringComparison.OrdinalIgnoreCase);
		Assert.DoesNotContain("transaction", window.Workbench.Snapshot.ConnectionFailure!.Message, StringComparison.OrdinalIgnoreCase);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_transaction_that_goes_through_an_ssh_server_lasts_over_statements_and_is_gone_when_that_server_goes_away()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [pg.Port] }));
		DbHarness harness = new();
		harness.Ssh.OnHostKey = _ => true;
		harness.Interaction.Answer(pg.AppPassword);
		(HostProfile profile, PostgreSqlEndpoint endpoint, _) = TestDatabases.Tunneled(pg, sshd, authority.Path);
		await using SqlWorkbench workbench = new(harness.Connector, profile, endpoint, logger: harness.Logger);
		string table = NewTable();
		string marker = "tx-" + Guid.NewGuid().ToString("N");
		TaskCompletionSource<SqlWorkbenchSnapshot> told = new(TaskCreationOptions.RunContinuationsAsynchronously);

		harness.Know(profile);
		workbench.Changed += (_, e) =>
		{
			if (e.Snapshot.State is SqlWorkbenchState.Lost)
				told.TrySetResult(e.Snapshot);
		};

		Assert.IsTrue(SqlWritePolicy.TryConsent(profile, null, out SqlWriteConsent? consent));
		Assert.AreEqual(SqlConnectOutcome.Connected, await workbench.ConnectAsync(consent, Token));

		await SucceedAsync(workbench, $"set application_name = '{marker}'");
		await SucceedAsync(workbench, $"create table {table} (id int)");
		Assert.AreEqual(SqlRunOutcome.Succeeded, (await workbench.BeginAsync(Token)).Outcome);
		await SucceedAsync(workbench, $"insert into {table} values (1)");

		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, workbench.Snapshot.Transaction);
		Assert.AreEqual(1, await ServerLook.CountSessionsAsync(pg, marker, "idle in transaction"), "one session, between two statements of a transaction, through the forward");
		Assert.AreEqual("0", await ServerLook.CountRowsAsync(pg, table), "nobody else sees the row yet");

		await sshd.KillServerAsync();

		SqlWorkbenchSnapshot lost = await told.Task.WaitAsync(TimeSpan.FromSeconds(60), Token);

		Assert.AreEqual(PostgreSqlTransactionState.Idle, lost.Transaction);
		Assert.Contains("transaction that was open is gone", lost.ConnectionFailure!.Message, StringComparison.Ordinal);
		Assert.IsTrue(lost.CanConnect);
		Assert.IsTrue(await ServerLook.WaitForSessionsAsync(pg, marker, null, 0, Token), "the server still has the session");
		Assert.AreEqual("0", await ServerLook.CountRowsAsync(pg, table), "what was not committed is gone");
	}

	private static async Task SucceedAsync(SqlWorkbench workbench, string sql)
	{
		SqlRun run = await workbench.RunAsync(sql, CancellationToken.None);

		Assert.AreEqual(SqlRunOutcome.Succeeded, run.Outcome, run.Failure?.Message);
	}

	private static string NewTable()
		=> "workbench_tx_" + Guid.NewGuid().ToString("N");

	private static string Only(SqlRun run)
		=> run.Result!.ResultSets.Single().Rows.Single().Single().Text!;

	/// <summary>A window with a real connection to the shared server and the means to look at the server from outside.</summary>
	private sealed class Window : IAsyncDisposable
	{
		private readonly AuthorityFile _authority;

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

		public static async Task<Window> OpenAsync(bool writes, CancellationToken cancellationToken)
		{
			PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
			AuthorityFile authority = new(pg.Pki.RootCertificatePem);
			DbHarness harness = new();
			(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path, withSavedPassword: true);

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
			string marker = "tx-" + Guid.NewGuid().ToString("N");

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
			await Workbench.DisposeAsync();
			_authority.Dispose();
		}
	}
}
