// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases.Tests;

/// <summary>
/// What a SQL window does at the edges of its states: when a connection is asked for at the wrong time, what it forgets when it connects again, which connection it listens to,
/// and what it says of a statement besides the result. Added after a mutation campaign found that nothing pinned these.
/// </summary>
[TestClass]
public sealed class SqlWorkbenchTransitionTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	public async Task A_connection_cannot_be_asked_for_while_a_statement_runs_or_is_being_stopped()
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

		_ = await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Workbench.ConnectAsync(cancellationToken: Token));
		Assert.AreEqual(SqlWorkbenchState.Running, harness.Workbench.Snapshot.State);

		harness.Workbench.Cancel();

		_ = await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Workbench.ConnectAsync(cancellationToken: Token));
		Assert.AreEqual(SqlWorkbenchState.Canceling, harness.Workbench.Snapshot.State);

		Assert.AreEqual(1, harness.Connector.Calls, "the connector was not asked a second time");
		Assert.AreEqual(0, connection.Disposals, "the connection that carries the statement was not closed");

		release.SetResult();

		_ = await running;

		Assert.AreEqual(SqlWorkbenchState.Ready, harness.Workbench.Snapshot.State);
	}

	[TestMethod]
	public async Task A_connection_that_is_made_again_forgets_what_the_one_before_said_of_itself_until_the_new_one_says_it()
	{
		await using WorkbenchHarness harness = new();

		Assert.IsTrue(SqlWritePolicy.TryConsent(harness.Profile, null, out SqlWriteConsent? consent));

		FakeDatabaseConnection first = await harness.ReadyAsync(consent, Token);
		SqlWorkbenchSnapshot before = harness.Workbench.Snapshot;

		Assert.IsNotNull(before.Target);
		Assert.IsNotNull(before.Server);
		Assert.IsTrue(before.AllowsWrites);

		TaskCompletionSource asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

		harness.Connector.OnConnect = async (profile, endpoint, options, _) =>
		{
			asked.SetResult();

			await release.Task;

			return harness.Connector.Make(profile, endpoint, options);
		};

		Task<SqlConnectOutcome> again = harness.Workbench.ConnectAsync(cancellationToken: Token);

		await asked.Task.WaitAsync(Until.Patience, Token);

		SqlWorkbenchSnapshot during = harness.Workbench.Snapshot;

		Assert.AreEqual(SqlWorkbenchState.Connecting, during.State);
		Assert.IsNull(during.Target, "nothing is known yet of the connection that is being made");
		Assert.IsNull(during.Server);
		Assert.IsFalse(during.AllowsWrites, "the agreement was for the connection that was closed");
		Assert.IsNull(during.ConnectionFailure);
		Assert.AreEqual(1, first.Disposals, "the connection that was replaced is closed before the new one is asked for");

		SqlWorkbenchSnapshot announced = harness.Events[^1];

		Assert.AreEqual(SqlWorkbenchState.Connecting, announced.State);
		Assert.IsNull(announced.Target);
		Assert.IsNull(announced.Server);
		Assert.IsFalse(announced.AllowsWrites);

		release.SetResult();

		Assert.AreEqual(SqlConnectOutcome.Connected, await again);
		Assert.IsNotNull(harness.Workbench.Snapshot.Target);
		Assert.IsFalse(harness.Workbench.Snapshot.AllowsWrites, "the new connection was made without the agreement");
	}

	[TestMethod]
	public async Task The_window_goes_by_what_the_connection_can_do_and_not_by_what_it_asked_for()
	{
		await using WorkbenchHarness harness = new();

		harness.Connector.OnConnect = (profile, endpoint, _, _)
			=> Task.FromResult<IDatabaseConnection>(harness.Connector.Make(profile, endpoint, new DatabaseConnectOptions { AllowWrites = true }));

		_ = await harness.ReadyAsync(cancellationToken: Token);

		Assert.IsFalse(harness.Connector.Options.Single()!.AllowWrites, "a read-only connection was asked for");
		Assert.IsTrue(harness.Workbench.Snapshot.AllowsWrites, "a connection that can change data is shown as one that can, whatever was asked for");

		Assert.IsTrue(SqlWritePolicy.TryConsent(harness.Profile, null, out SqlWriteConsent? consent));

		harness.Connector.OnConnect = (profile, endpoint, _, _)
			=> Task.FromResult<IDatabaseConnection>(harness.Connector.Make(profile, endpoint, new DatabaseConnectOptions { AllowWrites = false }));

		Assert.AreEqual(SqlConnectOutcome.Connected, await harness.Workbench.ConnectAsync(consent, Token));
		Assert.IsTrue(harness.Connector.Options[1]!.AllowWrites, "changes were allowed");
		Assert.IsFalse(harness.Workbench.Snapshot.AllowsWrites, "and the connection that came back cannot make them");
	}

	[TestMethod]
	public async Task A_statement_that_ends_with_a_disposed_object_after_it_was_stopped_is_a_stop_and_one_that_does_so_by_itself_is_a_failure()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

		connection.OnExecute = async (_, _, _) =>
		{
			started.SetResult();

			await release.Task;

			throw new ObjectDisposedException("the connection");
		};

		Task<SqlRun> stopped = harness.Workbench.RunAsync("select 1", Token);

		await started.Task.WaitAsync(Until.Patience, Token);

		harness.Workbench.Cancel();
		release.SetResult();

		SqlRun stop = await stopped;

		Assert.AreEqual(SqlRunOutcome.Canceled, stop.Outcome, "the connection went away because the statement was stopped");
		Assert.IsNull(stop.Failure);
		Assert.DoesNotContain("ObjectDisposedException", harness.Logger.AllText, StringComparison.Ordinal, "stopping a statement is not logged as something unexpected");

		connection.OnExecute = static (_, _, _) => Task.FromException<QueryExecutionResult>(new ObjectDisposedException("the connection"));

		SqlRun unasked = await harness.Workbench.RunAsync("select 2", Token);

		Assert.AreEqual(SqlRunOutcome.Failed, unasked.Outcome, "nobody asked for the stop");
		Assert.IsNotNull(unasked.Failure);
		Assert.Contains("System.ObjectDisposedException", harness.Logger.AllText, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task A_statement_says_how_long_it_took_whatever_became_of_it()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection connection = await harness.ReadyAsync(cancellationToken: Token);
		TimeSpan atLeast = TimeSpan.FromMilliseconds(60);

		connection.OnExecute = async (_, _, cancellationToken) =>
		{
			await Task.Delay(150, cancellationToken);

			return SqlTestResults.Empty();
		};

		SqlRun succeeded = await harness.Workbench.RunAsync("select 1", Token);

		Assert.AreEqual(SqlRunOutcome.Succeeded, succeeded.Outcome);
		Assert.IsGreaterThanOrEqualTo(atLeast, succeeded.Elapsed);
		Assert.AreEqual(succeeded.Elapsed, harness.Workbench.Snapshot.LastRun!.Elapsed, "the window keeps the same time that it tells");

		connection.OnExecute = async (_, _, cancellationToken) =>
		{
			await Task.Delay(150, cancellationToken);

			throw new InvalidOperationException("synthetic failure");
		};

		SqlRun failed = await harness.Workbench.RunAsync("select 2", Token);

		Assert.AreEqual(SqlRunOutcome.Failed, failed.Outcome);
		Assert.IsGreaterThanOrEqualTo(atLeast, failed.Elapsed);
		Assert.AreEqual(failed.Elapsed, harness.Workbench.Snapshot.LastRun!.Elapsed);

		TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);

		connection.OnExecute = async (_, _, cancellationToken) =>
		{
			started.SetResult();

			await Task.Delay(Timeout.Infinite, cancellationToken);

			return SqlTestResults.Empty();
		};

		Task<SqlRun> running = harness.Workbench.RunAsync("select pg_sleep(60)", Token);

		await started.Task.WaitAsync(Until.Patience, Token);
		await Task.Delay(150, Token);

		harness.Workbench.Cancel();

		SqlRun canceled = await running;

		Assert.AreEqual(SqlRunOutcome.Canceled, canceled.Outcome);
		Assert.IsGreaterThanOrEqualTo(atLeast, canceled.Elapsed);
		Assert.AreEqual(canceled.Elapsed, harness.Workbench.Snapshot.LastRun!.Elapsed);
	}

	[TestMethod]
	public async Task Disposing_a_window_that_was_disposed_changes_nothing()
	{
		WorkbenchHarness harness = new();
		_ = await harness.ReadyAsync(cancellationToken: Token);

		await harness.DisposeAsync();

		SqlWorkbenchSnapshot disposed = harness.Workbench.Snapshot;

		await harness.DisposeAsync();

		Assert.AreSame(disposed, harness.Workbench.Snapshot, "the second call did not make a new state");
	}

	[TestMethod]
	public async Task The_window_listens_to_the_connection_it_has_and_to_no_other()
	{
		WorkbenchHarness harness = new();
		FakeDatabaseConnection first = await harness.ReadyAsync(cancellationToken: Token);

		Assert.AreEqual(1, first.LostSubscribers);

		FakeDatabaseConnection second = await harness.ReadyAsync(cancellationToken: Token);

		Assert.AreEqual(0, first.LostSubscribers, "a connection that was replaced is no longer listened to");
		Assert.AreEqual(1, second.LostSubscribers);

		await harness.DisposeAsync();

		Assert.AreEqual(0, second.LostSubscribers, "nor one that the window is done with");
	}

	[TestMethod]
	public async Task A_loss_that_was_on_its_way_when_the_connection_was_replaced_does_not_speak_for_the_new_connection()
	{
		await using WorkbenchHarness harness = new();
		FakeDatabaseConnection first = await harness.ReadyAsync(cancellationToken: Token);
		FakeDatabaseConnection second = await harness.ReadyAsync(cancellationToken: Token);

		int events = harness.Events.Count;
		long revision = harness.Workbench.Snapshot.Revision;

		first.RaiseLostToEveryoneWhoEverListened("Said by a connection that has been replaced.");

		Assert.AreEqual(events, harness.Events.Count);
		Assert.AreEqual(revision, harness.Workbench.Snapshot.Revision);
		Assert.AreEqual(SqlWorkbenchState.Ready, harness.Workbench.Snapshot.State);
		Assert.AreEqual(second.Target, harness.Workbench.Snapshot.Target);

		second.RaiseLost("Said by the connection that the window has.");

		Assert.AreEqual(SqlWorkbenchState.Lost, harness.Workbench.Snapshot.State);
	}

	[TestMethod]
	public void The_largest_text_that_is_sent_at_once_is_a_million_characters_unless_the_window_says_otherwise()
	{
		Assert.AreEqual(1_000_000, SqlWorkbenchOptions.DefaultMaxStatementChars);
		Assert.AreEqual(SqlWorkbenchOptions.DefaultMaxStatementChars, new SqlWorkbenchOptions().MaxStatementChars);
	}
}
