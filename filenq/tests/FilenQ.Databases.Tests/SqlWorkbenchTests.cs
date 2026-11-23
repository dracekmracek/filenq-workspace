// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;
using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases.Tests;

/// <summary>
/// The logic of a SQL window, with connections that fail, hang and are lost exactly when a test says so. Whether the real connector and a real server do the same is
/// shown by <see cref="SqlWorkbenchServerTests"/>.
/// </summary>
[TestClass]
public sealed class SqlWorkbenchTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	public async Task A_new_window_is_disconnected_and_nothing_can_run()
	{
		await using WorkbenchHarness harness = new();

		SqlWorkbenchSnapshot snapshot = harness.Workbench.Snapshot;

		Assert.AreEqual(0, snapshot.Revision);
		Assert.AreEqual(SqlWorkbenchState.Disconnected, snapshot.State);
		Assert.IsNull(snapshot.Target);
		Assert.IsNull(snapshot.Server);
		Assert.IsFalse(snapshot.AllowsWrites);
		Assert.IsNull(snapshot.ConnectionFailure);
		Assert.IsNull(snapshot.LastRun);
		Assert.IsTrue(snapshot.CanConnect);
		Assert.IsFalse(snapshot.CanRun);
		Assert.IsFalse(snapshot.CanCancel);
		Assert.AreEqual(SqlTestHosts.ProfileName, harness.Workbench.ProfileName);
		Assert.AreEqual(HostEnvironment.Development, harness.Workbench.Environment);
	}

	[TestMethod]
	public async Task A_statement_is_not_sent_before_a_connection_exists_and_nothing_changes()
	{
		await using WorkbenchHarness harness = new();

		SqlRun run = await harness.Workbench.RunAsync("select 1", Token);

		Assert.AreEqual(SqlRunOutcome.Rejected, run.Outcome);
		Assert.AreEqual(SqlRejection.NotReady, run.Rejection);
		Assert.AreEqual(0, run.Number, "a rejection is not counted");
		Assert.AreEqual(TimeSpan.Zero, run.Elapsed);
		Assert.IsNull(run.Result);
		Assert.IsNull(run.Failure);
		Assert.IsEmpty(harness.Events, "nothing changed, so nothing was announced");
		Assert.AreEqual(0, harness.Workbench.Snapshot.Revision);
		Assert.IsNull(harness.Workbench.Snapshot.LastRun, "a rejection is no run");
	}

	[TestMethod]
	public async Task Connecting_announces_each_step_in_order_and_leaves_the_window_ready_with_what_the_connection_says_of_itself()
	{
		await using WorkbenchHarness harness = new();

		SqlConnectOutcome outcome = await harness.Workbench.ConnectAsync(cancellationToken: Token);

		Assert.AreEqual(SqlConnectOutcome.Connected, outcome);
		CollectionAssert.AreEqual(new[] { SqlWorkbenchState.Connecting, SqlWorkbenchState.Ready }, harness.States.ToArray());
		CollectionAssert.AreEqual(new long[] { 1, 2 }, harness.Events.Select(static snapshot => snapshot.Revision).ToArray());

		FakeDatabaseConnection connection = harness.Connector.Connections.Single();
		SqlWorkbenchSnapshot ready = harness.Workbench.Snapshot;

		Assert.AreEqual(harness.Events[1], ready);
		Assert.AreEqual(connection.Target, ready.Target);
		Assert.AreEqual(connection.Server, ready.Server);
		Assert.IsFalse(ready.AllowsWrites);
		Assert.IsNull(ready.ConnectionFailure);
		Assert.IsTrue(ready.CanRun);
		Assert.IsTrue(ready.CanConnect, "a connection can be made again");
		Assert.IsFalse(ready.CanCancel);

		SqlWorkbenchSnapshot connecting = harness.Events[0];

		Assert.IsNull(connecting.Target, "nothing is known of the connection while it is made");
		Assert.IsNull(connecting.Server);
		Assert.IsTrue(connecting.CanCancel);
		Assert.IsFalse(connecting.CanRun);
		Assert.IsFalse(connecting.CanConnect);
	}

	[TestMethod]
	public async Task The_connector_is_asked_for_a_read_only_connection_with_the_settings_of_the_window()
	{
		SqlWorkbenchOptions options = new() { ConnectTimeout = TimeSpan.FromSeconds(3), MaxConnections = 5 };
		await using WorkbenchHarness harness = new(options: options);

		_ = await harness.ReadyAsync(cancellationToken: Token);

		DatabaseConnectOptions asked = harness.Connector.Options.Single()!;

		Assert.IsFalse(asked.AllowWrites);
		Assert.AreEqual(TimeSpan.FromSeconds(3), asked.ConnectTimeout);
		Assert.AreEqual(5, asked.MaxConnections);
	}

	[TestMethod]
	public async Task The_settings_that_are_not_given_are_the_ones_of_a_connection_that_is_made_without_a_window()
	{
		await using WorkbenchHarness harness = new();

		_ = await harness.ReadyAsync(cancellationToken: Token);

		DatabaseConnectOptions asked = harness.Connector.Options.Single()!;
		DatabaseConnectOptions defaults = new();

		Assert.AreEqual(defaults.ConnectTimeout, asked.ConnectTimeout);
		Assert.AreEqual(defaults.MaxConnections, asked.MaxConnections);
		Assert.AreEqual(DatabaseConnectOptions.DefaultMaxConnections, asked.MaxConnections);
	}

	[TestMethod]
	public async Task A_consent_makes_the_connection_one_that_may_change_data()
	{
		await using WorkbenchHarness harness = new();

		Assert.IsTrue(SqlWritePolicy.TryConsent(harness.Profile, null, out SqlWriteConsent? consent));

		FakeDatabaseConnection connection = await harness.ReadyAsync(consent, Token);

		Assert.IsTrue(harness.Connector.Options.Single()!.AllowWrites);
		Assert.IsTrue(connection.AllowsWrites);
		Assert.IsTrue(harness.Workbench.Snapshot.AllowsWrites);
	}

	[TestMethod]
	public async Task A_consent_that_was_made_for_another_host_is_refused_before_anything_happens()
	{
		await using WorkbenchHarness harness = new();
		(HostProfile other, _) = SqlTestHosts.Make();

		Assert.IsTrue(SqlWritePolicy.TryConsent(other, null, out SqlWriteConsent? consent));

		ArgumentException failure = await Assert.ThrowsAsync<ArgumentException>(() => harness.Workbench.ConnectAsync(consent, Token));

		Assert.AreEqual("writeConsent", failure.ParamName);
		Assert.AreEqual(0, harness.Connector.Calls, "the other host's database was not contacted");
		Assert.IsEmpty(harness.Events);
		Assert.AreEqual(SqlWorkbenchState.Disconnected, harness.Workbench.Snapshot.State);
	}

	[TestMethod]
	public async Task A_connection_that_was_made_without_consent_does_not_become_one_that_may_change_data_by_connecting_again_without_it()
	{
		await using WorkbenchHarness harness = new();

		Assert.IsTrue(SqlWritePolicy.TryConsent(harness.Profile, null, out SqlWriteConsent? consent));

		_ = await harness.ReadyAsync(consent, Token);
		Assert.IsTrue(harness.Workbench.Snapshot.AllowsWrites);

		_ = await harness.ReadyAsync(cancellationToken: Token);

		Assert.IsFalse(harness.Connector.Options[1]!.AllowWrites, "the agreement belongs to one connection and is not remembered");
		Assert.IsFalse(harness.Workbench.Snapshot.AllowsWrites);
	}

	[TestMethod]
	public async Task A_connection_that_fails_leaves_the_window_disconnected_with_the_words_for_the_person_and_a_second_try_clears_them()
	{
		await using WorkbenchHarness harness = new();
		DatabaseConnectionException failure = new(DatabaseFailureReason.AuthenticationFailed, "The server refused the login of app.", sqlState: "28P01");
		int calls = 0;

		harness.Connector.OnConnect = (profile, endpoint, options, _) => Interlocked.Increment(ref calls) is 1
			? Task.FromException<IDatabaseConnection>(failure)
			: Task.FromResult<IDatabaseConnection>(harness.Connector.Make(profile, endpoint, options));

		SqlConnectOutcome first = await harness.Workbench.ConnectAsync(cancellationToken: Token);

		Assert.AreEqual(SqlConnectOutcome.Failed, first);

		SqlWorkbenchSnapshot snapshot = harness.Workbench.Snapshot;

		Assert.AreEqual(SqlWorkbenchState.Disconnected, snapshot.State);
		Assert.AreEqual(DatabaseFailureDescription.Describe(failure), snapshot.ConnectionFailure);
		Assert.AreEqual("The server refused the login", snapshot.ConnectionFailure?.Title);
		Assert.IsNull(snapshot.Target);
		Assert.IsTrue(snapshot.CanConnect);
		Assert.IsFalse(snapshot.CanRun);
		CollectionAssert.AreEqual(new[] { SqlWorkbenchState.Connecting, SqlWorkbenchState.Disconnected }, harness.States.ToArray());

		SqlConnectOutcome second = await harness.Workbench.ConnectAsync(cancellationToken: Token);

		Assert.AreEqual(SqlConnectOutcome.Connected, second);
		Assert.IsNull(harness.Workbench.Snapshot.ConnectionFailure, "the failure of the first try is gone");
	}

	[TestMethod]
	public async Task A_failure_that_nobody_foresaw_is_a_failure_in_general_words_and_the_log_has_its_type_and_not_its_text()
	{
		await using WorkbenchHarness harness = new();

		harness.Connector.OnConnect = static (_, _, _, _) => Task.FromException<IDatabaseConnection>(new InvalidOperationException("SECRET-DETAIL-4711"));

		SqlConnectOutcome outcome = await harness.Workbench.ConnectAsync(cancellationToken: Token);

		Assert.AreEqual(SqlConnectOutcome.Failed, outcome);
		Assert.AreEqual(DatabaseFailureDescription.Describe(new InvalidOperationException()), harness.Workbench.Snapshot.ConnectionFailure);
		Assert.DoesNotContain("SECRET-DETAIL-4711", harness.Workbench.Snapshot.ConnectionFailure?.Message ?? string.Empty, StringComparison.Ordinal);
		Assert.Contains("System.InvalidOperationException", harness.Logger.AllText, StringComparison.Ordinal);
		Assert.DoesNotContain("SECRET-DETAIL-4711", harness.Logger.AllText, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task A_failure_that_the_connector_describes_is_not_logged_as_unexpected()
	{
		await using WorkbenchHarness harness = new();

		harness.Connector.OnConnect = static (_, _, _, _) => Task.FromException<IDatabaseConnection>(new DatabaseConnectionException(DatabaseFailureReason.ConnectionFailed, "The server cannot be reached."));

		_ = await harness.Workbench.ConnectAsync(cancellationToken: Token);

		Assert.DoesNotContain("failed with", harness.Logger.AllText, StringComparison.Ordinal, "nothing unexpected is logged");
	}

	[TestMethod]
	public async Task Canceling_the_attempt_ends_it_as_canceled_without_a_failure()
	{
		await using WorkbenchHarness harness = new();
		TaskCompletionSource asked = new(TaskCreationOptions.RunContinuationsAsynchronously);

		harness.Connector.OnConnect = async (_, _, _, cancellationToken) =>
		{
			asked.SetResult();

			await Task.Delay(Timeout.Infinite, cancellationToken);

			throw new InvalidOperationException("never");
		};

		Task<SqlConnectOutcome> connecting = harness.Workbench.ConnectAsync(cancellationToken: Token);

		await asked.Task.WaitAsync(Until.Patience, Token);

		Assert.AreEqual(SqlWorkbenchState.Connecting, harness.Workbench.Snapshot.State);
		Assert.IsTrue(harness.Workbench.Snapshot.CanCancel);

		harness.Workbench.Cancel();

		Assert.AreEqual(SqlConnectOutcome.Canceled, await connecting);
		Assert.AreEqual(SqlWorkbenchState.Disconnected, harness.Workbench.Snapshot.State);
		Assert.IsNull(harness.Workbench.Snapshot.ConnectionFailure, "canceling is no failure");
		CollectionAssert.AreEqual(new[] { SqlWorkbenchState.Connecting, SqlWorkbenchState.Disconnected }, harness.States.ToArray());
	}

	[TestMethod]
	public async Task The_token_of_the_caller_ends_the_attempt_too()
	{
		await using WorkbenchHarness harness = new();
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
		TaskCompletionSource asked = new(TaskCreationOptions.RunContinuationsAsynchronously);

		harness.Connector.OnConnect = async (_, _, _, cancellationToken) =>
		{
			asked.SetResult();

			await Task.Delay(Timeout.Infinite, cancellationToken);

			throw new InvalidOperationException("never");
		};

		Task<SqlConnectOutcome> connecting = harness.Workbench.ConnectAsync(cancellationToken: cancel.Token);

		await asked.Task.WaitAsync(Until.Patience, Token);
		await cancel.CancelAsync();

		Assert.AreEqual(SqlConnectOutcome.Canceled, await connecting);
		Assert.AreEqual(SqlWorkbenchState.Disconnected, harness.Workbench.Snapshot.State);
		Assert.IsNull(harness.Workbench.Snapshot.ConnectionFailure);
	}

	[TestMethod]
	public async Task A_question_that_the_person_cancels_is_a_cancellation_and_not_an_error_though_nobody_asked_the_window_to_cancel()
	{
		await using WorkbenchHarness harness = new();

		harness.Connector.OnConnect = static (_, _, _, _) => Task.FromException<IDatabaseConnection>(new OperationCanceledException("the person closed the password box"));

		Assert.AreEqual(SqlConnectOutcome.Canceled, await harness.Workbench.ConnectAsync(cancellationToken: Token));
		Assert.AreEqual(SqlWorkbenchState.Disconnected, harness.Workbench.Snapshot.State);
		Assert.IsNull(harness.Workbench.Snapshot.ConnectionFailure);
		Assert.DoesNotContain("failed with", harness.Logger.AllText, StringComparison.Ordinal, "nothing unexpected is logged");
	}

	[TestMethod]
	public async Task A_connection_cannot_be_asked_for_while_one_is_being_made_and_the_one_that_is_being_made_is_not_disturbed()
	{
		await using WorkbenchHarness harness = new();
		TaskCompletionSource asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

		harness.Connector.OnConnect = async (profile, endpoint, options, _) =>
		{
			asked.SetResult();

			await release.Task;

			return harness.Connector.Make(profile, endpoint, options);
		};

		Task<SqlConnectOutcome> first = harness.Workbench.ConnectAsync(cancellationToken: Token);

		await asked.Task.WaitAsync(Until.Patience, Token);

		_ = await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Workbench.ConnectAsync(cancellationToken: Token));

		Assert.AreEqual(1, harness.Connector.Calls, "the second request never reached the connector");
		Assert.AreEqual(SqlWorkbenchState.Connecting, harness.Workbench.Snapshot.State);

		release.SetResult();

		Assert.AreEqual(SqlConnectOutcome.Connected, await first);
		Assert.AreEqual(SqlWorkbenchState.Ready, harness.Workbench.Snapshot.State);
	}

	[TestMethod]
	public async Task A_statement_is_run_and_its_result_kept_and_the_window_goes_through_running_and_back_to_ready()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		QueryExecutionResult result = SqlTestResults.Table(["n"], ["42"]);

		connection.OnExecute = (_, _, _) => Task.FromResult(result);

		SqlRun run = await harness.Workbench.RunAsync("select 42", Token);

		Assert.AreEqual(SqlRunOutcome.Succeeded, run.Outcome);
		Assert.AreEqual(1, run.Number);
		Assert.AreSame(result, run.Result);
		Assert.IsNull(run.Failure);
		Assert.IsNull(run.Rejection);
		Assert.IsGreaterThanOrEqualTo(TimeSpan.Zero, run.Elapsed);
		CollectionAssert.AreEqual(new[] { "select 42" }, connection.Statements.ToArray());
		CollectionAssert.AreEqual(
			new[] { SqlWorkbenchState.Connecting, SqlWorkbenchState.Ready, SqlWorkbenchState.Running, SqlWorkbenchState.Ready },
			harness.States.ToArray());
		Assert.AreEqual(run, harness.Workbench.Snapshot.LastRun);
		Assert.AreEqual(run, harness.Events[^1].LastRun);
		Assert.IsNull(harness.Events[2].LastRun, "while it runs, the last run is still the one before");
		Assert.IsTrue(harness.Events[2].CanCancel);
		Assert.IsFalse(harness.Events[2].CanRun);
		Assert.IsFalse(harness.Events[2].CanConnect);
	}

	[TestMethod]
	public async Task The_limits_of_the_window_are_what_the_statement_is_run_with_and_the_wait_is_five_minutes_unless_the_window_says_otherwise()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);

		_ = await harness.Workbench.RunAsync("select 1", Token);

		Assert.AreEqual(TimeSpan.FromMinutes(5), connection.Limits.Single()!.CommandTimeout);

		QueryLimits custom = new() { MaxRows = 7, CommandTimeout = TimeSpan.FromSeconds(9) };
		await using WorkbenchHarness other = new(options: new SqlWorkbenchOptions { Limits = custom });
		FakeDatabaseConnection second = await other.ReadyAsync(cancellationToken: Token);

		_ = await other.Workbench.RunAsync("select 1", Token);

		Assert.AreSame(custom, second.Limits.Single());
	}

	[TestMethod]
	public async Task Statements_are_numbered_from_one_and_the_last_one_is_kept()
	{
		await using WorkbenchHarness harness = new();

		_ = await harness.ReadyAsync(cancellationToken: Token);

		SqlRun first = await harness.Workbench.RunAsync("select 1", Token);
		SqlRun second = await harness.Workbench.RunAsync("select 2", Token);

		Assert.AreEqual(1, first.Number);
		Assert.AreEqual(2, second.Number);
		Assert.AreEqual(second, harness.Workbench.Snapshot.LastRun);
	}

	[TestMethod]
	public async Task The_numbers_go_on_after_a_new_connection()
	{
		await using WorkbenchHarness harness = new();

		_ = await harness.ReadyAsync(cancellationToken: Token);
		_ = await harness.Workbench.RunAsync("select 1", Token);
		_ = await harness.ReadyAsync(cancellationToken: Token);

		Assert.AreEqual(2, (await harness.Workbench.RunAsync("select 2", Token)).Number);
	}

	[TestMethod]
	public async Task Only_one_statement_runs_at_a_time_and_a_second_is_refused_without_a_change()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

		connection.OnExecute = async (_, _, _) =>
		{
			started.SetResult();

			await release.Task;

			return SqlTestResults.Empty();
		};

		Task<SqlRun> first = harness.Workbench.RunAsync("select pg_sleep(1)", Token);

		await started.Task.WaitAsync(Until.Patience, Token);

		int events = harness.Events.Count;
		SqlRun second = await harness.Workbench.RunAsync("select 2", Token);

		Assert.AreEqual(SqlRunOutcome.Rejected, second.Outcome);
		Assert.AreEqual(SqlRejection.NotReady, second.Rejection);
		Assert.AreEqual(events, harness.Events.Count, "a refusal changes nothing");
		Assert.AreEqual(1, connection.Statements.Count, "the second statement never reached the connection");

		release.SetResult();

		Assert.AreEqual(SqlRunOutcome.Succeeded, (await first).Outcome);
		Assert.AreEqual(1, (await first).Number);
	}

	[TestMethod]
	[DataRow("")]
	[DataRow("   ")]
	[DataRow("\r\n\t ")]
	public async Task A_statement_that_is_nothing_is_not_sent(string sql)
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		int events = harness.Events.Count;

		SqlRun run = await harness.Workbench.RunAsync(sql, Token);

		Assert.AreEqual(SqlRunOutcome.Rejected, run.Outcome);
		Assert.AreEqual(SqlRejection.NothingToRun, run.Rejection);
		Assert.IsEmpty(connection.Statements);
		Assert.AreEqual(events, harness.Events.Count);
		Assert.AreEqual(SqlWorkbenchState.Ready, harness.Workbench.Snapshot.State);
	}

	[TestMethod]
	public async Task A_statement_that_is_longer_than_the_limit_is_not_sent_and_one_that_is_exactly_as_long_is()
	{
		await using WorkbenchHarness harness = new(options: new SqlWorkbenchOptions { MaxStatementChars = 20 });
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);

		SqlRun tooLong = await harness.Workbench.RunAsync("select 1" + new string(' ', 12) + ";", Token);

		Assert.AreEqual(SqlRunOutcome.Rejected, tooLong.Outcome);
		Assert.AreEqual(SqlRejection.TooLong, tooLong.Rejection);
		Assert.IsEmpty(connection.Statements);

		SqlRun exact = await harness.Workbench.RunAsync("select 1" + new string(' ', 11) + ";", Token);

		Assert.AreEqual(SqlRunOutcome.Succeeded, exact.Outcome);
		Assert.HasCount(1, connection.Statements);
	}

	[TestMethod]
	public async Task The_statement_is_sent_as_it_was_typed_with_its_white_space()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);

		_ = await harness.Workbench.RunAsync("\n  select 1;\n  select 2;  \n", Token);

		Assert.AreEqual("\n  select 1;\n  select 2;  \n", connection.Statements.Single());
	}

	[TestMethod]
	public async Task A_statement_must_be_given_and_the_largest_limit_must_make_sense()
	{
		await using WorkbenchHarness harness = new();

		_ = await harness.ReadyAsync(cancellationToken: Token);

		_ = await Assert.ThrowsAsync<ArgumentNullException>(() => harness.Workbench.RunAsync(null!, Token));
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => new SqlWorkbench(harness.Connector, harness.Profile, harness.Endpoint, new SqlWorkbenchOptions { MaxStatementChars = 0 }));
		_ = Assert.Throws<ArgumentNullException>(() => new SqlWorkbench(null!, harness.Profile, harness.Endpoint));
		_ = Assert.Throws<ArgumentNullException>(() => new SqlWorkbench(harness.Connector, null!, harness.Endpoint));
		_ = Assert.Throws<ArgumentNullException>(() => new SqlWorkbench(harness.Connector, harness.Profile, null!));
	}

	[TestMethod]
	public async Task A_window_needs_two_connections_one_for_its_own_session_and_one_for_what_runs_beside_it()
	{
		await using WorkbenchHarness harness = new();

		ArgumentOutOfRangeException one = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new SqlWorkbench(harness.Connector, harness.Profile, harness.Endpoint, new SqlWorkbenchOptions { MaxConnections = 1 }));

		Assert.Contains("MaxConnections", one.ParamName!, StringComparison.Ordinal);
		Assert.AreEqual(1, one.ActualValue);

		await using SqlWorkbench two = new(harness.Connector, harness.Profile, harness.Endpoint, new SqlWorkbenchOptions { MaxConnections = 2 });

		Assert.AreEqual(SqlWorkbenchState.Disconnected, two.Snapshot.State);
	}

	[TestMethod]
	public async Task A_statement_that_the_server_rejects_is_a_failure_with_the_servers_words_and_the_window_is_ready_again()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		PostgreSqlException error = new(PostgreSqlFailureReason.ServerError, "relation \"missing\" does not exist", "42P01");

		connection.OnExecute = (_, _, _) => Task.FromException<QueryExecutionResult>(error);

		SqlRun run = await harness.Workbench.RunAsync("select * from missing", Token);

		Assert.AreEqual(SqlRunOutcome.Failed, run.Outcome);
		Assert.AreEqual(DatabaseFailureDescription.DescribeStatement(error), run.Failure);
		Assert.Contains("42P01", run.Failure!.Message, StringComparison.Ordinal);
		Assert.IsNull(run.Result);
		Assert.AreEqual(SqlWorkbenchState.Ready, harness.Workbench.Snapshot.State);
		Assert.AreEqual(run, harness.Workbench.Snapshot.LastRun);
		Assert.DoesNotContain("failed with", harness.Logger.AllText, StringComparison.Ordinal, "nothing unexpected is logged");
	}

	[TestMethod]
	public async Task A_failure_of_a_statement_that_nobody_foresaw_is_in_general_words_and_the_log_has_its_type_and_not_its_text()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);

		connection.OnExecute = static (_, _, _) => Task.FromException<QueryExecutionResult>(new InvalidOperationException("SECRET-DETAIL-0815"));

		SqlRun run = await harness.Workbench.RunAsync("select 1", Token);

		Assert.AreEqual(SqlRunOutcome.Failed, run.Outcome);
		Assert.AreEqual(DatabaseFailureDescription.DescribeStatement(new InvalidOperationException()), run.Failure);
		Assert.DoesNotContain("SECRET-DETAIL-0815", run.Failure!.Message, StringComparison.Ordinal);
		Assert.Contains("System.InvalidOperationException", harness.Logger.AllText, StringComparison.Ordinal);
		Assert.DoesNotContain("SECRET-DETAIL-0815", harness.Logger.AllText, StringComparison.Ordinal);
		Assert.AreEqual(SqlWorkbenchState.Ready, harness.Workbench.Snapshot.State);
	}

	[TestMethod]
	public async Task A_statement_that_is_stopped_by_the_person_ends_as_canceled_and_the_window_says_so_while_it_stops()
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

		harness.Workbench.Cancel();

		SqlRun run = await running;

		Assert.AreEqual(SqlRunOutcome.Canceled, run.Outcome);
		Assert.IsNull(run.Failure, "stopping is no failure");
		Assert.IsNull(run.Result);
		Assert.AreEqual(1, run.Number);
		CollectionAssert.AreEqual(
			new[] { SqlWorkbenchState.Connecting, SqlWorkbenchState.Ready, SqlWorkbenchState.Running, SqlWorkbenchState.Canceling, SqlWorkbenchState.Ready },
			harness.States.ToArray());
		Assert.IsFalse(harness.Events[3].CanCancel, "it is being stopped already");
		Assert.IsFalse(harness.Events[3].CanRun);
		Assert.AreEqual(run, harness.Workbench.Snapshot.LastRun);
		Assert.IsTrue(harness.Workbench.Snapshot.CanRun, "the window can run the next statement");
	}

	[TestMethod]
	public async Task Asking_twice_to_stop_changes_nothing_the_second_time()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

		connection.OnExecute = async (_, _, _) =>
		{
			started.SetResult();

			await release.Task;

			return SqlTestResults.Empty();
		};

		Task<SqlRun> running = harness.Workbench.RunAsync("select 1", Token);

		await started.Task.WaitAsync(Until.Patience, Token);

		harness.Workbench.Cancel();

		int events = harness.Events.Count;

		harness.Workbench.Cancel();

		Assert.AreEqual(events, harness.Events.Count, "a second request to stop is not announced");
		Assert.AreEqual(SqlWorkbenchState.Canceling, harness.Workbench.Snapshot.State);

		release.SetResult();

		Assert.AreEqual(SqlRunOutcome.Succeeded, (await running).Outcome, "a statement that did not look at its token and finished has a result");
		Assert.AreEqual(SqlWorkbenchState.Ready, harness.Workbench.Snapshot.State);
	}

	[TestMethod]
	public async Task The_token_of_the_caller_stops_the_statement_too()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
		TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);

		connection.OnExecute = async (_, _, cancellationToken) =>
		{
			started.SetResult();

			await Task.Delay(Timeout.Infinite, cancellationToken);

			return SqlTestResults.Empty();
		};

		Task<SqlRun> running = harness.Workbench.RunAsync("select pg_sleep(60)", cancel.Token);

		await started.Task.WaitAsync(Until.Patience, Token);
		await cancel.CancelAsync();

		SqlRun run = await running;

		Assert.AreEqual(SqlRunOutcome.Canceled, run.Outcome);
		Assert.AreEqual(SqlWorkbenchState.Ready, harness.Workbench.Snapshot.State);
	}

	[TestMethod]
	public async Task A_cancellation_that_nobody_asked_for_is_a_failure_and_is_logged()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);

		connection.OnExecute = static (_, _, _) => Task.FromException<QueryExecutionResult>(new OperationCanceledException("something inside gave up"));

		SqlRun run = await harness.Workbench.RunAsync("select 1", Token);

		Assert.AreEqual(SqlRunOutcome.Failed, run.Outcome, "the window did not ask for it, so it is not the person's cancellation");
		Assert.Contains("System.OperationCanceledException", harness.Logger.AllText, StringComparison.Ordinal);
		Assert.AreEqual(SqlWorkbenchState.Ready, harness.Workbench.Snapshot.State);
	}

	[TestMethod]
	public async Task Stopping_when_nothing_runs_does_nothing_and_says_nothing()
	{
		await using WorkbenchHarness harness = new();

		harness.Workbench.Cancel();
		Assert.IsEmpty(harness.Events);

		_ = await harness.ReadyAsync(cancellationToken: Token);

		int events = harness.Events.Count;

		harness.Workbench.Cancel();

		Assert.AreEqual(events, harness.Events.Count);
		Assert.AreEqual(SqlWorkbenchState.Ready, harness.Workbench.Snapshot.State);
	}

	[TestMethod]
	public async Task A_connection_that_is_lost_while_the_window_is_ready_is_told_in_words_and_the_only_way_on_is_a_new_connection()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);

		connection.RaiseLost("The SSH connection to jump.example.test that carried the database connection was lost.");

		SqlWorkbenchSnapshot lost = harness.Workbench.Snapshot;

		Assert.AreEqual(SqlWorkbenchState.Lost, lost.State);
		Assert.AreEqual(DatabaseFailureDescription.DescribeLost("The SSH connection to jump.example.test that carried the database connection was lost."), lost.ConnectionFailure);
		Assert.AreEqual(connection.Target, lost.Target, "what the window was connected to stays on the screen");
		Assert.IsFalse(lost.CanRun);
		Assert.IsTrue(lost.CanConnect);
		Assert.AreEqual(lost, harness.Events[^1]);

		SqlRun run = await harness.Workbench.RunAsync("select 1", Token);

		Assert.AreEqual(SqlRejection.NotReady, run.Rejection);
		Assert.IsEmpty(connection.Statements, "nothing is sent on a connection that is gone");
	}

	[TestMethod]
	public async Task A_window_whose_connection_was_lost_connects_again_closes_the_old_connection_once_and_ignores_it_from_then_on()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection old = await harness.ReadyAsync(cancellationToken: Token);

		old.RaiseLost("Lost.");

		FakeDatabaseConnection replacement = await harness.ReadyAsync(cancellationToken: Token);

		Assert.AreNotSame(old, replacement);
		Assert.AreEqual(1, old.Disposals, "the connection that was lost is closed when it is replaced");
		Assert.AreEqual(0, replacement.Disposals);
		Assert.AreEqual(SqlWorkbenchState.Ready, harness.Workbench.Snapshot.State);
		Assert.IsNull(harness.Workbench.Snapshot.ConnectionFailure, "the loss belongs to the old connection");
		Assert.AreEqual(replacement.Target, harness.Workbench.Snapshot.Target);

		int events = harness.Events.Count;
		long revision = harness.Workbench.Snapshot.Revision;

		old.RaiseLost("Lost once more, said by a connection that has been replaced.");

		Assert.AreEqual(events, harness.Events.Count);
		Assert.AreEqual(revision, harness.Workbench.Snapshot.Revision);
		Assert.AreEqual(SqlWorkbenchState.Ready, harness.Workbench.Snapshot.State);
	}

	[TestMethod]
	public async Task A_window_that_is_connected_again_while_it_is_ready_closes_the_connection_it_had()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection first = await harness.ReadyAsync(cancellationToken: Token);
		FakeDatabaseConnection second = await harness.ReadyAsync(cancellationToken: Token);

		Assert.AreEqual(1, first.Disposals);
		Assert.AreEqual(0, second.Disposals);
		Assert.AreEqual(second.Target, harness.Workbench.Snapshot.Target);

		first.RaiseLost("Lost.");

		Assert.AreEqual(SqlWorkbenchState.Ready, harness.Workbench.Snapshot.State, "the one that was replaced does not speak for the window");
	}

	[TestMethod]
	public async Task A_connection_that_fails_to_close_when_it_is_replaced_is_logged_by_its_type_and_costs_nothing_else()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection first = await harness.ReadyAsync(cancellationToken: Token);

		first.OnDispose = static () => throw new InvalidOperationException("SECRET-CLOSE-1");

		FakeDatabaseConnection second = await harness.ReadyAsync(cancellationToken: Token);

		Assert.AreEqual(SqlWorkbenchState.Ready, harness.Workbench.Snapshot.State);
		Assert.AreEqual(second.Target, harness.Workbench.Snapshot.Target);
		Assert.Contains("System.InvalidOperationException", harness.Logger.AllText, StringComparison.Ordinal);
		Assert.DoesNotContain("SECRET-CLOSE-1", harness.Logger.AllText, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task A_connection_that_is_lost_while_a_statement_runs_stops_the_statement_and_says_it_may_or_may_not_have_been_carried_out()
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

		Task<SqlRun> running = harness.Workbench.RunAsync("update accounts set balance = 0", Token);

		await started.Task.WaitAsync(Until.Patience, Token);

		connection.RaiseLost("The SSH connection to jump.example.test was lost.");

		Assert.AreEqual(SqlWorkbenchState.Lost, harness.Workbench.Snapshot.State, "the window knows at once");

		SqlRun run = await running;

		Assert.AreEqual(SqlRunOutcome.Failed, run.Outcome, "the statement did not end because the person asked");
		Assert.AreEqual(DatabaseFailureDescription.DescribeLostDuringStatement("The SSH connection to jump.example.test was lost."), run.Failure);
		Assert.Contains("may or may not have been carried out", run.Failure!.Message, StringComparison.Ordinal);
		Assert.Contains("The SSH connection to jump.example.test was lost.", run.Failure.Message, StringComparison.Ordinal);
		Assert.AreEqual(SqlWorkbenchState.Lost, harness.Workbench.Snapshot.State, "the run does not make the window ready again");
		Assert.AreEqual(run, harness.Workbench.Snapshot.LastRun);
		CollectionAssert.AreEqual(
			new[] { SqlWorkbenchState.Connecting, SqlWorkbenchState.Ready, SqlWorkbenchState.Running, SqlWorkbenchState.Lost, SqlWorkbenchState.Lost },
			harness.States.ToArray());
	}

	[TestMethod]
	public async Task A_connection_that_is_lost_while_a_statement_is_being_stopped_still_says_it_was_lost()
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

		harness.Workbench.Cancel();
		connection.RaiseLost("Gone.");

		SqlRun run = await running;

		Assert.AreEqual(SqlRunOutcome.Failed, run.Outcome);
		Assert.Contains("may or may not have been carried out", run.Failure!.Message, StringComparison.Ordinal);
		Assert.AreEqual(SqlWorkbenchState.Lost, harness.Workbench.Snapshot.State);
	}

	[TestMethod]
	public async Task A_statement_that_failed_because_the_connection_went_away_leaves_the_window_lost_when_the_loss_was_told()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource fail = new(TaskCreationOptions.RunContinuationsAsynchronously);

		connection.OnExecute = async (_, _, _) =>
		{
			started.SetResult();

			await fail.Task;

			throw new PostgreSqlException(PostgreSqlFailureReason.ConnectionFailed, "The connection was closed.");
		};

		Task<SqlRun> running = harness.Workbench.RunAsync("insert into t values (1)", Token);

		await started.Task.WaitAsync(Until.Patience, Token);

		connection.RaiseLost("Gone.");
		fail.SetResult();

		SqlRun run = await running;

		Assert.AreEqual(SqlRunOutcome.Failed, run.Outcome);
		Assert.AreEqual(DatabaseFailureDescription.DescribeStatement(new PostgreSqlException(PostgreSqlFailureReason.ConnectionFailed, "x")), run.Failure);
		Assert.AreEqual(SqlWorkbenchState.Lost, harness.Workbench.Snapshot.State);
	}

	[TestMethod]
	public async Task A_window_that_is_disposed_while_a_statement_runs_stops_it_closes_the_connection_and_announces_nothing_more()
	{
		WorkbenchHarness harness = new();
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

		int events = harness.Events.Count;

		await harness.DisposeAsync();

		SqlRun run = await running;

		Assert.AreEqual(SqlRunOutcome.Canceled, run.Outcome);
		Assert.AreEqual(1, connection.Disposals);
		Assert.AreEqual(SqlWorkbenchState.Disposed, harness.Workbench.Snapshot.State);
		Assert.AreEqual(events, harness.Events.Count, "nothing is announced after the window was disposed");
		Assert.IsNull(harness.Workbench.Snapshot.LastRun, "the window is gone: nobody looks at what the run came to");
	}

	[TestMethod]
	public async Task A_window_that_is_disposed_is_refused_every_request_and_disposing_twice_is_fine()
	{
		WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);

		await harness.DisposeAsync();
		await harness.DisposeAsync();

		Assert.AreEqual(1, connection.Disposals, "the connection is closed once");
		Assert.AreEqual(SqlWorkbenchState.Disposed, harness.Workbench.Snapshot.State);
		Assert.IsFalse(harness.Workbench.Snapshot.CanConnect);
		Assert.IsFalse(harness.Workbench.Snapshot.CanRun);
		Assert.IsFalse(harness.Workbench.Snapshot.CanCancel);
		Assert.AreEqual(SqlConnectOutcome.Canceled, await harness.Workbench.ConnectAsync(cancellationToken: Token));
		Assert.AreEqual(1, harness.Connector.Calls, "the connector was not asked again");

		SqlRun run = await harness.Workbench.RunAsync("select 1", Token);

		Assert.AreEqual(SqlRejection.NotReady, run.Rejection);

		harness.Workbench.Cancel();

		Assert.AreEqual(SqlWorkbenchState.Disposed, harness.Workbench.Snapshot.State);
	}

	[TestMethod]
	public async Task A_loss_that_is_told_after_the_window_was_disposed_is_not_heard()
	{
		WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);

		await harness.DisposeAsync();

		int events = harness.Events.Count;

		connection.RaiseLost("Lost after the window was gone.");

		Assert.AreEqual(events, harness.Events.Count);
		Assert.AreEqual(SqlWorkbenchState.Disposed, harness.Workbench.Snapshot.State);
	}

	[TestMethod]
	public async Task A_window_that_is_disposed_while_it_connects_ends_the_attempt_as_canceled_and_closes_a_connection_that_arrives_late()
	{
		WorkbenchHarness harness = new();
		TaskCompletionSource asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
		FakeDatabaseConnection? late = null;

		harness.Connector.OnConnect = async (profile, endpoint, options, _) =>
		{
			asked.SetResult();

			// A connector that did not look at its token: the connection arrives although nobody wants it.
			await release.Task;

			late = harness.Connector.Make(profile, endpoint, options);

			return late;
		};

		Task<SqlConnectOutcome> connecting = harness.Workbench.ConnectAsync(cancellationToken: Token);

		await asked.Task.WaitAsync(Until.Patience, Token);

		int events = harness.Events.Count;

		await harness.DisposeAsync();

		release.SetResult();

		Assert.AreEqual(SqlConnectOutcome.Canceled, await connecting);
		Assert.IsNotNull(late);
		Assert.AreEqual(1, late.Disposals, "a connection that nobody wants is closed and not leaked");
		Assert.AreEqual(events, harness.Events.Count);
		Assert.AreEqual(SqlWorkbenchState.Disposed, harness.Workbench.Snapshot.State);
	}

	[TestMethod]
	public async Task A_window_that_is_disposed_while_it_connects_and_whose_connector_obeys_its_token_ends_the_attempt_as_canceled()
	{
		WorkbenchHarness harness = new();
		TaskCompletionSource asked = new(TaskCreationOptions.RunContinuationsAsynchronously);

		harness.Connector.OnConnect = async (_, _, _, cancellationToken) =>
		{
			asked.SetResult();

			await Task.Delay(Timeout.Infinite, cancellationToken);

			throw new InvalidOperationException("never");
		};

		Task<SqlConnectOutcome> connecting = harness.Workbench.ConnectAsync(cancellationToken: Token);

		await asked.Task.WaitAsync(Until.Patience, Token);
		await harness.DisposeAsync();

		Assert.AreEqual(SqlConnectOutcome.Canceled, await connecting);
		Assert.AreEqual(SqlWorkbenchState.Disposed, harness.Workbench.Snapshot.State);
	}

	[TestMethod]
	public async Task A_handler_that_throws_does_not_keep_the_others_from_being_told_and_is_logged_by_its_type()
	{
		await using WorkbenchHarness harness = new();
		List<SqlWorkbenchState> heard = [];

		harness.Workbench.Changed += static (_, _) => throw new InvalidOperationException("SECRET-HANDLER-5");
		harness.Workbench.Changed += (_, e) => heard.Add(e.Snapshot.State);

		_ = await harness.ReadyAsync(cancellationToken: Token);
		_ = await harness.Workbench.RunAsync("select 1", Token);

		CollectionAssert.AreEqual(
			new[] { SqlWorkbenchState.Connecting, SqlWorkbenchState.Ready, SqlWorkbenchState.Running, SqlWorkbenchState.Ready },
			heard.ToArray());
		Assert.Contains("System.InvalidOperationException", harness.Logger.AllText, StringComparison.Ordinal);
		Assert.DoesNotContain("SECRET-HANDLER-5", harness.Logger.AllText, StringComparison.Ordinal);
		Assert.AreEqual(SqlWorkbenchState.Ready, harness.Workbench.Snapshot.State);
	}

	[TestMethod]
	public async Task A_handler_may_use_the_window_from_inside_the_announcement_because_no_lock_is_held()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		SqlWorkbenchState? seen = null;

		connection.OnExecute = static async (_, _, cancellationToken) =>
		{
			await Task.Delay(Timeout.Infinite, cancellationToken);

			return SqlTestResults.Empty();
		};

		harness.Workbench.Changed += (_, e) =>
		{
			if (e.Snapshot.State is SqlWorkbenchState.Running)
			{
				seen = harness.Workbench.Snapshot.State;
				harness.Workbench.Cancel();
			}
		};

		SqlRun run = await harness.Workbench.RunAsync("select pg_sleep(60)", Token).WaitAsync(Until.Patience, Token);

		Assert.AreEqual(SqlWorkbenchState.Running, seen);
		Assert.AreEqual(SqlRunOutcome.Canceled, run.Outcome);
	}

	[TestMethod]
	public async Task Revisions_grow_with_every_change_so_that_announcements_that_arrive_out_of_order_can_be_put_in_order()
	{
		await using WorkbenchHarness harness = new();

		_ = await harness.ReadyAsync(cancellationToken: Token);
		_ = await harness.Workbench.RunAsync("select 1", Token);
		_ = await harness.Workbench.RunAsync("select 2", Token);

		long[] revisions = [.. harness.Events.Select(static snapshot => snapshot.Revision)];

		CollectionAssert.AreEqual(Enumerable.Range(1, revisions.Length).Select(static number => (long)number).ToArray(), revisions);
		Assert.AreEqual(revisions[^1], harness.Workbench.Snapshot.Revision);
	}

	[TestMethod]
	public async Task The_snapshot_that_an_announcement_carries_is_the_state_after_the_change_and_does_not_change_afterwards()
	{
		await using WorkbenchHarness harness = new();

		_ = await harness.ReadyAsync(cancellationToken: Token);

		SqlWorkbenchSnapshot ready = harness.Events[^1];

		_ = await harness.Workbench.RunAsync("select 1", Token);

		Assert.AreEqual(SqlWorkbenchState.Ready, ready.State);
		Assert.IsNull(ready.LastRun, "a snapshot is a value, and a later change makes another one");
	}

	[TestMethod]
	public async Task Nothing_that_was_typed_or_returned_is_ever_logged_whatever_happens_to_the_statement()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);

		connection.OnExecute = (sql, _, _) => sql switch
		{
			"select 'SECRET-SQL-TEXT-1'" => Task.FromResult(SqlTestResults.Table(["SECRET-COLUMN-1"], ["SECRET-CELL-1"])),
			"select 'SECRET-SQL-TEXT-2'" => Task.FromException<QueryExecutionResult>(new PostgreSqlException(PostgreSqlFailureReason.ServerError, "SECRET-SERVER-TEXT-2", "22012")),
			_ => Task.FromException<QueryExecutionResult>(new InvalidOperationException("SECRET-DETAIL-3")),
		};

		_ = await harness.Workbench.RunAsync("select 'SECRET-SQL-TEXT-1'", Token);
		_ = await harness.Workbench.RunAsync("select 'SECRET-SQL-TEXT-2'", Token);
		_ = await harness.Workbench.RunAsync("select 'SECRET-SQL-TEXT-3'", Token);
		_ = await harness.Workbench.RunAsync(string.Empty, Token);

		foreach (string secret in new[] { "SECRET-SQL-TEXT", "SECRET-COLUMN", "SECRET-CELL", "SECRET-SERVER-TEXT", "SECRET-DETAIL", "select" })
			Assert.DoesNotContain(secret, harness.Logger.AllText, StringComparison.Ordinal, $"the log holds {secret}");

		Assert.IsTrue(harness.Logger.Messages.Count > 0, "the log is not empty: it holds counts, outcomes and times");
	}

	[TestMethod]
	public async Task The_log_has_the_number_of_a_statement_how_long_it_was_and_how_it_ended()
	{
		await using WorkbenchHarness harness = new();

		_ = await harness.ReadyAsync(cancellationToken: Token);
		_ = await harness.Workbench.RunAsync("select 1", Token);

		string log = harness.Logger.AllText;

		Assert.Contains("Statement 1", log, StringComparison.Ordinal);
		Assert.Contains("Succeeded", log, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task A_window_whose_connector_throws_instead_of_returning_a_task_is_a_failed_connection_too()
	{
		await using WorkbenchHarness harness = new();

		harness.Connector.OnConnect = static (_, _, _, _) => throw new InvalidOperationException("SECRET-THROW-6");

		Assert.AreEqual(SqlConnectOutcome.Failed, await harness.Workbench.ConnectAsync(cancellationToken: Token));
		Assert.AreEqual(SqlWorkbenchState.Disconnected, harness.Workbench.Snapshot.State);
		Assert.DoesNotContain("SECRET-THROW-6", harness.Logger.AllText, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task Many_statements_one_after_the_other_leave_nothing_behind()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);

		for (int index = 1; index <= 200; index++)
		{
			SqlRun run = await harness.Workbench.RunAsync($"select {index}", Token);

			Assert.AreEqual(index, run.Number);
		}

		Assert.AreEqual(200, connection.Statements.Count);
		Assert.AreEqual(SqlWorkbenchState.Ready, harness.Workbench.Snapshot.State);
		Assert.AreEqual(2 + 200 * 2, harness.Workbench.Snapshot.Revision);
	}

	[TestMethod]
	public async Task Statements_asked_for_from_many_threads_at_once_run_one_at_a_time_and_the_rest_are_refused()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		int concurrent = 0;
		int highest = 0;

		connection.OnExecute = async (_, _, cancellationToken) =>
		{
			int now = Interlocked.Increment(ref concurrent);

			InterlockedMax(ref highest, now);

			await Task.Delay(20, cancellationToken);

			_ = Interlocked.Decrement(ref concurrent);

			return SqlTestResults.Empty();
		};

		SqlRun[] runs = await Task.WhenAll(Enumerable.Range(0, 16).Select(index => Task.Run(() => harness.Workbench.RunAsync($"select {index}", Token))));

		Assert.AreEqual(1, highest, "never two at once");
		Assert.IsGreaterThanOrEqualTo(1, runs.Count(static run => run.Outcome is SqlRunOutcome.Succeeded));
		Assert.AreEqual(runs.Length, runs.Count(static run => run.Outcome is SqlRunOutcome.Succeeded or SqlRunOutcome.Rejected));
		Assert.AreEqual(runs.Count(static run => run.Outcome is SqlRunOutcome.Succeeded), connection.Statements.Count);
		Assert.AreEqual(SqlWorkbenchState.Ready, harness.Workbench.Snapshot.State);
	}

	[TestMethod]
	public async Task A_loss_told_from_another_thread_while_statements_run_leaves_a_consistent_window()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);

		connection.OnExecute = static async (_, _, cancellationToken) =>
		{
			await Task.Delay(5, cancellationToken);

			return SqlTestResults.Empty();
		};

		Task<SqlRun[]> runs = Task.Run(async () =>
		{
			List<SqlRun> all = [];

			for (int index = 0; index < 50; index++)
				all.Add(await harness.Workbench.RunAsync($"select {index}", Token));

			return all.ToArray();
		}, Token);

		await Until.Async(() => connection.Statements.Count >= 3, "a few statements", Token);

		connection.RaiseLost("Gone.");

		SqlRun[] done = await runs.WaitAsync(Until.Patience, Token);

		Assert.AreEqual(SqlWorkbenchState.Lost, harness.Workbench.Snapshot.State);
		Assert.IsTrue(done.All(static run => run.Outcome is SqlRunOutcome.Succeeded or SqlRunOutcome.Failed or SqlRunOutcome.Rejected));
		Assert.IsTrue(done.Where(static run => run.Outcome is SqlRunOutcome.Rejected).All(static run => run.Rejection is SqlRejection.NotReady));
		Assert.AreEqual(done.Count(static run => run.Outcome is not SqlRunOutcome.Rejected), connection.Statements.Count);
	}

	private static void InterlockedMax(ref int target, int value)
	{
		int current = Volatile.Read(ref target);

		while (value > current)
		{
			int seen = Interlocked.CompareExchange(ref target, value, current);

			if (seen == current)
				return;

			current = seen;
		}
	}
}
