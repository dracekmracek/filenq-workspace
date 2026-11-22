// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases.Tests;

/// <summary>
/// The transaction of a SQL window, with a connection that says what a real session would say after a statement: begin, commit, rollback, a statement that fails inside the
/// transaction, and a connection that is lost with one open. Whether a real server and a real session do the same is shown by <see cref="SqlWorkbenchServerTests"/>.
/// </summary>
[TestClass]
public sealed class SqlWorkbenchTransactionTests
{
	private const string ServerEndedIt = "The server closed the connection: terminating connection due to administrator command";

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	[DataRow(SqlWorkbenchState.Disconnected, PostgreSqlTransactionState.Idle, true, false, false, false)]
	[DataRow(SqlWorkbenchState.Connecting, PostgreSqlTransactionState.Idle, false, false, false, false)]
	[DataRow(SqlWorkbenchState.Ready, PostgreSqlTransactionState.Idle, true, true, false, false)]
	[DataRow(SqlWorkbenchState.Ready, PostgreSqlTransactionState.InTransaction, false, false, true, true)]
	[DataRow(SqlWorkbenchState.Ready, PostgreSqlTransactionState.InFailedTransaction, false, false, false, true)]
	[DataRow(SqlWorkbenchState.Running, PostgreSqlTransactionState.Idle, false, false, false, false)]
	[DataRow(SqlWorkbenchState.Running, PostgreSqlTransactionState.InTransaction, false, false, false, false)]
	[DataRow(SqlWorkbenchState.Canceling, PostgreSqlTransactionState.InTransaction, false, false, false, false)]
	[DataRow(SqlWorkbenchState.Lost, PostgreSqlTransactionState.Idle, true, false, false, false)]
	[DataRow(SqlWorkbenchState.Disposed, PostgreSqlTransactionState.Idle, false, false, false, false)]
	public void What_may_be_done_depends_on_the_state_of_the_window_and_of_its_transaction(
		SqlWorkbenchState state,
		PostgreSqlTransactionState transaction,
		bool canConnect,
		bool canBegin,
		bool canCommit,
		bool canRollback)
	{
		SqlWorkbenchSnapshot snapshot = new(1, state, null, null, false, null, null, transaction);

		Assert.AreEqual(canConnect, snapshot.CanConnect, "connect");
		Assert.AreEqual(canBegin, snapshot.CanBegin, "begin");
		Assert.AreEqual(canCommit, snapshot.CanCommit, "commit");
		Assert.AreEqual(canRollback, snapshot.CanRollback, "rollback");
	}

	[TestMethod]
	public void A_snapshot_made_without_a_transaction_has_none()
		=> Assert.AreEqual(PostgreSqlTransactionState.Idle, new SqlWorkbenchSnapshot(0, SqlWorkbenchState.Disconnected, null, null, false, null, null).Transaction);

	[TestMethod]
	public async Task A_window_asks_for_a_session_of_its_own_so_that_a_transaction_can_last_from_one_statement_to_the_next()
	{
		await using WorkbenchHarness harness = new();

		_ = await harness.ReadyAsync(cancellationToken: Token);

		Assert.IsTrue(harness.Connector.Options.Single()!.DedicatedConnection);
		Assert.IsFalse(new DatabaseConnectOptions().DedicatedConnection, "a caller that only asks one question does not need it");
	}

	[TestMethod]
	public async Task A_connected_window_with_no_transaction_offers_to_begin_and_nothing_else()
	{
		await using WorkbenchHarness harness = new();

		SqlWorkbenchSnapshot before = harness.Workbench.Snapshot;

		Assert.AreEqual(PostgreSqlTransactionState.Idle, before.Transaction);
		Assert.IsFalse(before.CanBegin, "nothing can be begun before a connection exists");

		_ = await harness.ReadyAsync(cancellationToken: Token);
		SqlWorkbenchSnapshot ready = harness.Workbench.Snapshot;

		Assert.AreEqual(PostgreSqlTransactionState.Idle, ready.Transaction);
		Assert.IsTrue(ready.CanBegin);
		Assert.IsFalse(ready.CanCommit);
		Assert.IsFalse(ready.CanRollback);
	}

	[TestMethod]
	public async Task A_connection_is_shown_with_the_transaction_that_it_reports_when_it_is_made()
	{
		await using WorkbenchHarness harness = new();
		harness.Connector.OnConnect = (profile, endpoint, options, _) =>
		{
			FakeDatabaseConnection made = harness.Connector.Make(profile, endpoint, options);
			made.TransactionState = PostgreSqlTransactionState.InTransaction;

			return Task.FromResult<IDatabaseConnection>(made);
		};

		_ = await harness.ReadyAsync(cancellationToken: Token);

		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, harness.Workbench.Snapshot.Transaction);
		Assert.IsTrue(harness.Workbench.Snapshot.CanCommit);
	}

	[TestMethod]
	public async Task Beginning_sends_BEGIN_and_the_window_shows_the_transaction_that_the_connection_reports()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		BehaveLikeASession(connection);

		SqlRun run = await harness.Workbench.BeginAsync(Token);

		Assert.AreEqual(SqlRunOutcome.Succeeded, run.Outcome);
		CollectionAssert.AreEqual(new[] { "BEGIN" }, connection.Statements.ToArray());
		Assert.AreEqual(1, run.Number, "it is a statement like any other, and counted");

		SqlWorkbenchSnapshot open = harness.Workbench.Snapshot;

		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, open.Transaction);
		Assert.AreEqual(SqlWorkbenchState.Ready, open.State);
		Assert.AreEqual(run, open.LastRun);
		Assert.IsFalse(open.CanBegin);
		Assert.IsTrue(open.CanCommit);
		Assert.IsTrue(open.CanRollback);
		Assert.IsFalse(open.CanConnect, "a new connection would take the transaction with it");
		Assert.IsTrue(open.CanRun, "statements run inside the transaction");
		CollectionAssert.AreEqual(
			new[] { PostgreSqlTransactionState.Idle, PostgreSqlTransactionState.Idle, PostgreSqlTransactionState.Idle, PostgreSqlTransactionState.InTransaction },
			harness.Events.Select(static snapshot => snapshot.Transaction).ToArray(),
			"the transaction shows in the announcement that ends the statement, not before");
		Assert.Contains("now InTransaction", harness.Logger.AllText, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task Committing_sends_COMMIT_and_leaves_no_transaction()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		BehaveLikeASession(connection);
		_ = await harness.Workbench.BeginAsync(Token);

		SqlRun run = await harness.Workbench.CommitAsync(Token);

		Assert.AreEqual(SqlRunOutcome.Succeeded, run.Outcome);
		CollectionAssert.AreEqual(new[] { "BEGIN", "COMMIT" }, connection.Statements.ToArray());
		Assert.AreEqual(PostgreSqlTransactionState.Idle, harness.Workbench.Snapshot.Transaction);
		Assert.IsTrue(harness.Workbench.Snapshot.CanBegin);
		Assert.IsTrue(harness.Workbench.Snapshot.CanConnect);
		Assert.AreEqual(2, run.Number);
	}

	[TestMethod]
	public async Task Rolling_back_sends_ROLLBACK_and_leaves_no_transaction()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		BehaveLikeASession(connection);
		_ = await harness.Workbench.BeginAsync(Token);

		SqlRun run = await harness.Workbench.RollbackAsync(Token);

		Assert.AreEqual(SqlRunOutcome.Succeeded, run.Outcome);
		CollectionAssert.AreEqual(new[] { "BEGIN", "ROLLBACK" }, connection.Statements.ToArray());
		Assert.AreEqual(PostgreSqlTransactionState.Idle, harness.Workbench.Snapshot.Transaction);
	}

	[TestMethod]
	public async Task A_begin_a_commit_and_a_rollback_are_marked_as_made_by_the_window_and_a_statement_of_the_person_is_not()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		BehaveLikeASession(connection);

		SqlRun begun = await harness.Workbench.BeginAsync(Token);

		Assert.IsTrue(begun.IsTransactionControl);
		Assert.AreEqual(begun, harness.Workbench.Snapshot.LastRun);
		Assert.IsTrue((await harness.Workbench.CommitAsync(Token)).IsTransactionControl);

		_ = await harness.Workbench.BeginAsync(Token);

		Assert.IsTrue((await harness.Workbench.RollbackAsync(Token)).IsTransactionControl);

		SqlRun typed = await harness.Workbench.RunAsync("begin", Token);

		Assert.IsFalse(typed.IsTransactionControl, "the person typed it, and sees its result as that of any statement");
		Assert.IsFalse(harness.Workbench.Snapshot.LastRun!.IsTransactionControl);
		Assert.IsFalse((await harness.Workbench.BeginAsync(Token)).IsTransactionControl, "a rejection is not a statement");
	}

	[TestMethod]
	public async Task A_begin_that_fails_is_still_marked_as_made_by_the_window()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		connection.OnExecute = static (_, _, _) => Task.FromException<QueryExecutionResult>(new PostgreSqlException(PostgreSqlFailureReason.ServerError, "cannot begin", "25000"));

		SqlRun run = await harness.Workbench.BeginAsync(Token);

		Assert.AreEqual(SqlRunOutcome.Failed, run.Outcome);
		Assert.IsTrue(run.IsTransactionControl);
		Assert.AreEqual(PostgreSqlTransactionState.Idle, harness.Workbench.Snapshot.Transaction);
	}

	[TestMethod]
	public async Task A_transaction_that_the_person_opens_with_a_statement_of_their_own_is_shown_like_one_that_a_button_opened()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		BehaveLikeASession(connection);

		_ = await harness.Workbench.RunAsync("begin", Token);

		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, harness.Workbench.Snapshot.Transaction);
		Assert.IsTrue(harness.Workbench.Snapshot.CanCommit);
	}

	[TestMethod]
	public async Task A_transaction_cannot_be_begun_inside_another_and_nothing_is_sent_or_announced()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		BehaveLikeASession(connection);
		_ = await harness.Workbench.BeginAsync(Token);
		int events = harness.Events.Count;

		SqlRun run = await harness.Workbench.BeginAsync(Token);

		Assert.AreEqual(SqlRunOutcome.Rejected, run.Outcome);
		Assert.AreEqual(SqlRejection.AlreadyInTransaction, run.Rejection);
		Assert.AreEqual(0, run.Number);
		Assert.HasCount(1, connection.Statements);
		Assert.AreEqual(events, harness.Events.Count);
	}

	[TestMethod]
	public async Task A_commit_or_a_rollback_without_a_transaction_is_not_sent()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		int events = harness.Events.Count;

		SqlRun commit = await harness.Workbench.CommitAsync(Token);
		SqlRun rollback = await harness.Workbench.RollbackAsync(Token);

		Assert.AreEqual(SqlRejection.NoTransaction, commit.Rejection);
		Assert.AreEqual(SqlRejection.NoTransaction, rollback.Rejection);
		Assert.AreEqual(SqlRunOutcome.Rejected, commit.Outcome);
		Assert.AreEqual(SqlRunOutcome.Rejected, rollback.Outcome);
		Assert.IsEmpty(connection.Statements);
		Assert.AreEqual(events, harness.Events.Count);
	}

	[TestMethod]
	public async Task A_failed_transaction_cannot_be_committed_but_can_be_rolled_back()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		BehaveLikeASession(connection);
		_ = await harness.Workbench.BeginAsync(Token);
		connection.TransactionState = PostgreSqlTransactionState.InFailedTransaction;
		_ = await harness.Workbench.RunAsync("select 1", Token);

		SqlWorkbenchSnapshot failed = harness.Workbench.Snapshot;

		Assert.AreEqual(PostgreSqlTransactionState.InFailedTransaction, failed.Transaction);
		Assert.IsFalse(failed.CanCommit, "the server would roll it back and call it a commit");
		Assert.IsTrue(failed.CanRollback);
		Assert.IsFalse(failed.CanBegin);
		Assert.IsFalse(failed.CanConnect);

		SqlRun refused = await harness.Workbench.CommitAsync(Token);

		Assert.AreEqual(SqlRejection.TransactionFailed, refused.Rejection);
		Assert.DoesNotContain("COMMIT", connection.Statements, "nothing was sent");

		SqlRun rollback = await harness.Workbench.RollbackAsync(Token);

		Assert.AreEqual(SqlRunOutcome.Succeeded, rollback.Outcome);
		Assert.AreEqual(PostgreSqlTransactionState.Idle, harness.Workbench.Snapshot.Transaction);
	}

	[TestMethod]
	public async Task A_control_statement_is_refused_while_the_window_is_not_ready_whatever_the_transaction_says()
	{
		await using WorkbenchHarness harness = new();

		Assert.AreEqual(SqlRejection.NotReady, (await harness.Workbench.BeginAsync(Token)).Rejection);
		Assert.AreEqual(SqlRejection.NotReady, (await harness.Workbench.CommitAsync(Token)).Rejection);
		Assert.AreEqual(SqlRejection.NotReady, (await harness.Workbench.RollbackAsync(Token)).Rejection);
		Assert.IsEmpty(harness.Events);
	}

	[TestMethod]
	public async Task A_statement_that_fails_inside_a_transaction_leaves_the_transaction_as_the_connection_says()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		BehaveLikeASession(connection);
		_ = await harness.Workbench.BeginAsync(Token);
		connection.OnExecute = static (_, _, _) => Task.FromException<QueryExecutionResult>(new PostgreSqlException(PostgreSqlFailureReason.ServerError, "division by zero", "22012"));

		SqlRun run = await harness.Workbench.RunAsync("select 1/0", Token);

		Assert.AreEqual(SqlRunOutcome.Failed, run.Outcome);
		Assert.AreEqual(SqlWorkbenchState.Ready, harness.Workbench.Snapshot.State);
		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, harness.Workbench.Snapshot.Transaction, "the session undid the statement, and the block is open still");
	}

	[TestMethod]
	public async Task A_statement_that_is_stopped_inside_a_transaction_leaves_the_transaction_as_the_connection_says()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		BehaveLikeASession(connection);
		_ = await harness.Workbench.BeginAsync(Token);
		TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);

		connection.OnExecute = async (_, _, cancellationToken) =>
		{
			started.SetResult();

			try
			{
				await Task.Delay(Timeout.Infinite, cancellationToken);
			}
			finally
			{
				connection.TransactionState = PostgreSqlTransactionState.InFailedTransaction;
			}

			return SqlTestResults.Empty();
		};

		Task<SqlRun> running = harness.Workbench.RunAsync("select pg_sleep(60)", Token);

		await started.Task.WaitAsync(Until.Patience, Token);
		harness.Workbench.Cancel();

		SqlRun run = await running;

		Assert.AreEqual(SqlRunOutcome.Canceled, run.Outcome);
		Assert.AreEqual(PostgreSqlTransactionState.InFailedTransaction, harness.Workbench.Snapshot.Transaction, "what the connection says after a stop is what the window shows");
	}

	[TestMethod]
	public async Task A_new_connection_is_refused_while_a_transaction_is_open_and_allowed_when_it_has_ended()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		BehaveLikeASession(connection);
		_ = await harness.Workbench.BeginAsync(Token);
		int events = harness.Events.Count;

		InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Workbench.ConnectAsync(cancellationToken: Token));

		Assert.Contains("transaction", refused.Message, StringComparison.Ordinal);
		Assert.AreEqual(1, harness.Connector.Calls, "no second connection was asked for");
		Assert.AreEqual(0, connection.Disposals, "the connection that holds the transaction is not closed");
		Assert.AreEqual(events, harness.Events.Count);
		Assert.AreEqual(SqlWorkbenchState.Ready, harness.Workbench.Snapshot.State);

		_ = await harness.Workbench.RollbackAsync(Token);

		Assert.AreEqual(SqlConnectOutcome.Connected, await harness.Workbench.ConnectAsync(cancellationToken: Token));
		Assert.AreEqual(2, harness.Connector.Calls);
		Assert.AreEqual(1, connection.Disposals, "the old connection was closed once the transaction was over");
	}

	[TestMethod]
	public async Task A_new_connection_is_refused_while_a_transaction_has_failed_too()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		BehaveLikeASession(connection);
		_ = await harness.Workbench.BeginAsync(Token);
		connection.TransactionState = PostgreSqlTransactionState.InFailedTransaction;
		_ = await harness.Workbench.RunAsync("select 1", Token);

		_ = await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Workbench.ConnectAsync(cancellationToken: Token));

		Assert.AreEqual(1, harness.Connector.Calls);
	}

	[TestMethod]
	public async Task A_connection_that_the_server_ended_while_a_statement_ran_is_a_lost_connection_that_says_what_the_server_said_and_that_the_transaction_is_gone()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		BehaveLikeASession(connection);
		_ = await harness.Workbench.BeginAsync(Token);
		connection.OnExecute = (_, _, _) =>
		{
			connection.IsBroken = true;
			connection.TransactionState = PostgreSqlTransactionState.Idle;

			return Task.FromException<QueryExecutionResult>(new PostgreSqlException(PostgreSqlFailureReason.ConnectionLost, ServerEndedIt, "57P01"));
		};

		SqlRun run = await harness.Workbench.RunAsync("update accounts set balance = 0", Token);

		Assert.AreEqual(SqlRunOutcome.Failed, run.Outcome);
		Assert.AreEqual(DatabaseFailureDescription.DescribeLostDuringStatement(ServerEndedIt, transactionWasOpen: true), run.Failure);
		Assert.Contains("terminating connection due to administrator command", run.Failure!.Message, StringComparison.Ordinal);
		Assert.Contains("may or may not have been carried out", run.Failure.Message, StringComparison.Ordinal);
		Assert.Contains("transaction that was open is gone", run.Failure.Message, StringComparison.Ordinal);

		SqlWorkbenchSnapshot lost = harness.Workbench.Snapshot;

		Assert.AreEqual(SqlWorkbenchState.Lost, lost.State);
		Assert.AreEqual(DatabaseFailureDescription.DescribeLost(ServerEndedIt, transactionWasOpen: true), lost.ConnectionFailure);
		Assert.AreEqual(PostgreSqlTransactionState.Idle, lost.Transaction, "a connection that is gone has no transaction");
		Assert.IsFalse(lost.CanRun);
		Assert.IsFalse(lost.CanCommit);
		Assert.IsFalse(lost.CanRollback);
		Assert.IsTrue(lost.CanConnect);
		Assert.AreEqual(run, lost.LastRun);
		Assert.AreEqual(lost, harness.Events[^1]);
		Assert.AreEqual(connection.Target, lost.Target);
	}

	[TestMethod]
	public async Task A_connection_that_the_server_ended_with_no_transaction_open_does_not_mention_one()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		connection.OnExecute = (_, _, _) =>
		{
			connection.IsBroken = true;

			return Task.FromException<QueryExecutionResult>(new PostgreSqlException(PostgreSqlFailureReason.ConnectionLost, ServerEndedIt, "57P01"));
		};

		SqlRun run = await harness.Workbench.RunAsync("select 1", Token);

		Assert.AreEqual(DatabaseFailureDescription.DescribeLostDuringStatement(ServerEndedIt), run.Failure);
		Assert.DoesNotContain("transaction", run.Failure!.Message, StringComparison.OrdinalIgnoreCase);
		Assert.DoesNotContain("transaction", harness.Workbench.Snapshot.ConnectionFailure!.Message, StringComparison.OrdinalIgnoreCase);
		Assert.AreEqual(SqlWorkbenchState.Lost, harness.Workbench.Snapshot.State);
	}

	[TestMethod]
	public async Task A_loss_that_the_connection_does_not_explain_is_told_in_general_words()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);

		connection.OnExecute = async (_, _, cancellationToken) =>
		{
			started.SetResult();

			await Task.Delay(Timeout.Infinite, cancellationToken);

			return SqlTestResults.Empty();
		};

		Task<SqlRun> running = harness.Workbench.RunAsync("select pg_sleep(60)", Token);

		await started.Task.WaitAsync(Until.Patience, Token);
		connection.IsBroken = true;
		harness.Workbench.Cancel();

		SqlRun run = await running;

		Assert.AreEqual(SqlRunOutcome.Failed, run.Outcome, "the statement did not end because the person asked: the connection was lost");
		Assert.AreEqual(DatabaseFailureDescription.DescribeLostDuringStatement("The connection to the database was lost."), run.Failure);
		Assert.AreEqual(SqlWorkbenchState.Lost, harness.Workbench.Snapshot.State);
		Assert.AreEqual(DatabaseFailureDescription.DescribeLost("The connection to the database was lost."), harness.Workbench.Snapshot.ConnectionFailure);
	}

	[TestMethod]
	public async Task A_statement_that_succeeded_stays_a_success_when_the_connection_was_found_lost_after_it()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		connection.OnExecute = (_, _, _) =>
		{
			connection.IsBroken = true;

			return Task.FromResult(SqlTestResults.Table(["n"], ["1"]));
		};

		SqlRun run = await harness.Workbench.RunAsync("select 1", Token);

		Assert.AreEqual(SqlRunOutcome.Succeeded, run.Outcome, "the person has the result, and is told on the screen that the connection is gone");
		Assert.IsNotNull(run.Result);
		Assert.IsNull(run.Failure);
		Assert.AreEqual(SqlWorkbenchState.Lost, harness.Workbench.Snapshot.State);
		Assert.IsNotNull(harness.Workbench.Snapshot.ConnectionFailure);
	}

	[TestMethod]
	public async Task A_connection_that_is_broken_is_not_taken_for_lost_by_a_window_that_is_closing()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

		connection.OnExecute = async (_, _, _) =>
		{
			started.SetResult();

			await release.Task;
			connection.IsBroken = true;

			return SqlTestResults.Empty();
		};

		Task<SqlRun> running = harness.Workbench.RunAsync("select 1", Token);

		await started.Task.WaitAsync(Until.Patience, Token);
		await harness.Workbench.DisposeAsync();
		int events = harness.Events.Count;
		release.SetResult();
		_ = await running;

		Assert.AreEqual(SqlWorkbenchState.Disposed, harness.Workbench.Snapshot.State);
		Assert.AreEqual(events, harness.Events.Count, "nothing is announced by a window that was closed");
	}

	[TestMethod]
	public async Task A_connection_that_the_ssh_server_lost_takes_an_open_transaction_with_it_and_the_window_says_so()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		BehaveLikeASession(connection);
		_ = await harness.Workbench.BeginAsync(Token);

		connection.RaiseLost("The SSH connection to jump.example.test was lost.");

		SqlWorkbenchSnapshot lost = harness.Workbench.Snapshot;

		Assert.AreEqual(SqlWorkbenchState.Lost, lost.State);
		Assert.AreEqual(PostgreSqlTransactionState.Idle, lost.Transaction);
		Assert.AreEqual(DatabaseFailureDescription.DescribeLost("The SSH connection to jump.example.test was lost.", transactionWasOpen: true), lost.ConnectionFailure);
		Assert.IsFalse(lost.CanRollback, "there is nothing to roll back on a connection that is gone");
	}

	[TestMethod]
	public async Task A_connection_that_the_ssh_server_lost_while_a_statement_ran_in_a_transaction_says_so_in_the_failure_of_the_statement()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		BehaveLikeASession(connection);
		_ = await harness.Workbench.BeginAsync(Token);
		TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);

		connection.OnExecute = async (_, _, cancellationToken) =>
		{
			started.SetResult();

			await Task.Delay(Timeout.Infinite, cancellationToken);

			return SqlTestResults.Empty();
		};

		Task<SqlRun> running = harness.Workbench.RunAsync("update accounts set balance = 0", Token);

		await started.Task.WaitAsync(Until.Patience, Token);
		connection.RaiseLost("The SSH connection to jump.example.test was lost.");

		SqlRun run = await running;

		Assert.AreEqual(SqlRunOutcome.Failed, run.Outcome);
		Assert.AreEqual(DatabaseFailureDescription.DescribeLostDuringStatement("The SSH connection to jump.example.test was lost.", transactionWasOpen: true), run.Failure);
		Assert.AreEqual(PostgreSqlTransactionState.Idle, harness.Workbench.Snapshot.Transaction);
	}

	[TestMethod]
	public async Task A_loss_that_the_ssh_connection_told_is_the_one_that_stays_when_the_session_finds_its_connection_broken_afterwards()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

		connection.OnExecute = async (_, _, _) =>
		{
			started.SetResult();

			await release.Task;
			connection.IsBroken = true;

			throw new PostgreSqlException(PostgreSqlFailureReason.ConnectionLost, "The server closed the connection: terminating connection due to administrator command");
		};

		Task<SqlRun> running = harness.Workbench.RunAsync("select 1", Token);

		await started.Task.WaitAsync(Until.Patience, Token);
		connection.RaiseLost("The SSH connection to jump.example.test was lost.");
		release.SetResult();

		SqlRun run = await running;

		Assert.AreEqual(SqlRunOutcome.Failed, run.Outcome);
		Assert.AreEqual(SqlWorkbenchState.Lost, harness.Workbench.Snapshot.State);
		Assert.AreEqual(DatabaseFailureDescription.DescribeLost("The SSH connection to jump.example.test was lost."), harness.Workbench.Snapshot.ConnectionFailure, "the first word on the loss was the SSH connection's, and the notice keeps it");
	}

	[TestMethod]
	public async Task A_window_whose_connection_is_found_lost_has_no_transaction_whatever_the_connection_still_says()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		connection.OnExecute = (_, _, _) =>
		{
			connection.TransactionState = PostgreSqlTransactionState.InTransaction;
			connection.IsBroken = true;

			throw new PostgreSqlException(PostgreSqlFailureReason.ConnectionLost, "The connection to the database was lost.");
		};

		SqlRun run = await harness.Workbench.RunAsync("select 1", Token);

		Assert.AreEqual(SqlRunOutcome.Failed, run.Outcome);
		Assert.AreEqual(SqlWorkbenchState.Lost, harness.Workbench.Snapshot.State);
		Assert.AreEqual(PostgreSqlTransactionState.Idle, harness.Workbench.Snapshot.Transaction, "a connection that is gone has no transaction, whatever it reports");
	}

	[TestMethod]
	public async Task A_statement_that_ends_without_a_change_of_the_transaction_does_not_log_one()
	{
		await using WorkbenchHarness harness = new();
		_ = await harness.ReadyAsync(cancellationToken: Token);

		_ = await harness.Workbench.RunAsync("select 1", Token);

		Assert.DoesNotContain("transaction of the window", harness.Logger.AllText, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task Closing_a_window_with_a_transaction_open_closes_its_connection()
	{
		FakeDatabaseConnection connection;

		await using (WorkbenchHarness harness = new())
		{
			connection = await harness.ReadyAsync(cancellationToken: Token);
			BehaveLikeASession(connection);
			_ = await harness.Workbench.BeginAsync(Token);
		}

		Assert.AreEqual(1, connection.Disposals, "the server rolls back what was not committed when the connection ends");
	}

	/// <summary>Makes the connection say what a session says about its transaction after BEGIN, COMMIT and ROLLBACK.</summary>
	private static void BehaveLikeASession(FakeDatabaseConnection connection)
		=> connection.OnExecute = (sql, _, _) =>
		{
			switch (sql)
			{
				case "BEGIN" or "begin":
					connection.TransactionState = PostgreSqlTransactionState.InTransaction;
					break;
				case "COMMIT" or "ROLLBACK":
					connection.TransactionState = PostgreSqlTransactionState.Idle;
					break;
			}

			return Task.FromResult(SqlTestResults.Empty());
		};
}
