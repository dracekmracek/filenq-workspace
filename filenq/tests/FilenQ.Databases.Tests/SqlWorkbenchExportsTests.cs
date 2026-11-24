// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Databases.Export;
using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases.Tests;

/// <summary>
/// The exporter of a SQL window: it follows the connection of the window, wherever the window connects, loses, replaces or ends it, and reads beside whatever the window does.
/// The connections are fakes whose rows a test controls; the same against a real server is in <see cref="ExportServerTests"/>.
/// </summary>
[TestClass]
public sealed class SqlWorkbenchExportsTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	public async Task A_window_has_one_exporter_for_as_long_as_it_lives_and_it_exports_nothing_until_the_window_is_ready()
	{
		await using WorkbenchHarness h = new();
		using ExportFolder folder = new();

		DataExporter exports = h.Workbench.Exports;

		Assert.AreSame(exports, h.Workbench.Exports);
		Assert.IsFalse(exports.Snapshot.Attached);

		ExportResult refused = await exports.ExportTableAsync("public", "orders", new ExportRequest(folder.File("a.csv")), Token);

		Assert.AreEqual(ExportFailureKind.NotConnected, refused.Failure!.Kind);

		h.Connector.OnConnect = static (_, _, _, _) => Task.FromException<IDatabaseConnection>(new DatabaseConnectionException(DatabaseFailureReason.AuthenticationFailed, "The server refused the login."));

		Assert.AreEqual(SqlConnectOutcome.Failed, await h.Workbench.ConnectAsync(cancellationToken: Token));
		Assert.IsFalse(exports.Snapshot.Attached, "a connection that was not made has nothing to read");
		Assert.IsEmpty(folder.Names());
	}

	[TestMethod]
	public async Task The_exporter_reads_on_the_connection_of_the_window_and_never_as_a_statement_of_the_window()
	{
		await using WorkbenchHarness h = new();
		using ExportFolder folder = new();

		FakeDatabaseConnection connection = await h.ReadyAsync(cancellationToken: Token);

		connection.Exports.Columns = ExportColumns.Of("id", "name");
		connection.Exports.Rows = [["1", "a"], ["2", "b"]];

		Assert.IsTrue(h.Workbench.Exports.Snapshot.Attached);

		ExportRequest tableRequest = new(folder.File("table.csv"));
		ExportRequest statementRequest = new(folder.File("statement.csv"));

		ExportResult table = await h.Workbench.Exports.ExportTableAsync("public", "orders", tableRequest, Token);
		ExportResult statement = await h.Workbench.Exports.ExportStatementAsync("select id, name from orders", statementRequest, Token);

		Assert.AreEqual(ExportOutcome.Completed, table.Outcome);
		Assert.AreEqual(ExportOutcome.Completed, statement.Outcome);
		Assert.AreEqual("id,name\r\n1,a\r\n2,b\r\n", ExportedFile.Text(tableRequest.Path));
		Assert.AreEqual("id,name\r\n1,a\r\n2,b\r\n", ExportedFile.Text(statementRequest.Path));
		Assert.HasCount(2, connection.Exports.Calls);
		Assert.AreEqual(ExportSourceKind.Table, connection.Exports.Calls[0].Kind);
		Assert.AreEqual(ExportSourceKind.Statement, connection.Exports.Calls[1].Kind);
		Assert.AreEqual("select id, name from orders", connection.Exports.Calls[1].Sql);
		Assert.IsEmpty(connection.Statements, "the rows are read beside the window, and what the window sends is only what the person typed");
		Assert.AreEqual(SqlWorkbenchState.Ready, h.Workbench.Snapshot.State);
	}

	[TestMethod]
	public async Task An_export_runs_beside_a_statement_of_the_window_and_neither_stops_the_other()
	{
		await using WorkbenchHarness h = new();
		using ExportFolder folder = new();
		TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource finish = new(TaskCreationOptions.RunContinuationsAsynchronously);

		FakeDatabaseConnection connection = await h.ReadyAsync(cancellationToken: Token);

		connection.Exports.Columns = ExportColumns.Of("a");
		connection.Exports.Rows = [["1"]];
		connection.OnExecute = async (_, _, _) =>
		{
			started.TrySetResult();
			await finish.Task;

			return SqlTestResults.Empty();
		};

		Task<SqlRun> statement = h.Workbench.RunAsync("select pg_sleep(60)", Token);

		await started.Task.WaitAsync(Until.Patience, Token);

		Assert.AreEqual(SqlWorkbenchState.Running, h.Workbench.Snapshot.State);
		Assert.IsTrue(h.Workbench.Exports.Snapshot.Attached, "a window that runs a statement still has its connection");

		ExportResult export = await h.Workbench.Exports.ExportTableAsync("public", "orders", new ExportRequest(folder.File("out.csv")), Token);

		Assert.AreEqual(ExportOutcome.Completed, export.Outcome);
		Assert.IsFalse(statement.IsCompleted, "the statement is still running");

		finish.SetResult();

		Assert.AreEqual(SqlRunOutcome.Succeeded, (await statement).Outcome);
	}

	[TestMethod]
	public async Task A_connection_that_is_lost_stops_the_export_that_runs_and_the_next_connection_is_the_one_that_exports()
	{
		await using WorkbenchHarness h = new();
		using ExportFolder folder = new();
		TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

		FakeDatabaseConnection first = await h.ReadyAsync(cancellationToken: Token);

		first.Exports.Columns = ExportColumns.Of("a");
		first.Exports.Rows = [["1"]];
		first.Exports.BeforeServing = async token =>
		{
			entered.TrySetResult();
			await release.Task.WaitAsync(token);
		};

		Task<ExportResult> running = h.Workbench.Exports.ExportTableAsync("public", "orders", new ExportRequest(folder.File("lost.csv")), Token);

		await entered.Task.WaitAsync(Until.Patience, Token);

		first.RaiseLost("The SSH connection was closed.");

		ExportResult stopped = await running;

		Assert.AreEqual(SqlWorkbenchState.Lost, h.Workbench.Snapshot.State);
		Assert.AreEqual(ExportFailureKind.ConnectionEnded, stopped.Failure!.Kind);
		Assert.IsFalse(h.Workbench.Exports.Snapshot.Attached);
		Assert.IsEmpty(folder.Names(), "what was being written is gone");

		ExportResult refused = await h.Workbench.Exports.ExportTableAsync("public", "orders", new ExportRequest(folder.File("refused.csv")), Token);

		Assert.AreEqual(ExportFailureKind.NotConnected, refused.Failure!.Kind);

		Assert.AreEqual(SqlConnectOutcome.Connected, await h.Workbench.ConnectAsync(cancellationToken: Token));

		FakeDatabaseConnection second = h.Connector.Connections[^1];

		second.Exports.Columns = ExportColumns.Of("a");
		second.Exports.Rows = [["2"]];

		ExportResult again = await h.Workbench.Exports.ExportTableAsync("public", "orders", new ExportRequest(folder.File("again.csv")), Token);

		Assert.AreEqual(ExportOutcome.Completed, again.Outcome);
		Assert.AreEqual("a\r\n2\r\n", ExportedFile.Text(folder.File("again.csv")));
		Assert.HasCount(1, second.Exports.Calls);
		Assert.HasCount(1, first.Exports.Calls, "the connection that was lost is not asked again");
	}

	[TestMethod]
	public async Task A_new_connection_attempt_stops_the_export_that_runs_on_the_connection_it_replaces()
	{
		await using WorkbenchHarness h = new();
		using ExportFolder folder = new();
		TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

		FakeDatabaseConnection first = await h.ReadyAsync(cancellationToken: Token);

		first.Exports.Columns = ExportColumns.Of("a");
		first.Exports.Rows = [["1"]];
		first.Exports.BeforeServing = async token =>
		{
			entered.TrySetResult();
			await release.Task.WaitAsync(token);
		};

		Task<ExportResult> running = h.Workbench.Exports.ExportStatementAsync("select 1", new ExportRequest(folder.File("old.csv")), Token);

		await entered.Task.WaitAsync(Until.Patience, Token);

		Assert.AreEqual(SqlConnectOutcome.Connected, await h.Workbench.ConnectAsync(cancellationToken: Token));

		ExportResult stopped = await running;

		Assert.AreEqual(ExportFailureKind.ConnectionEnded, stopped.Failure!.Kind);
		Assert.IsTrue(h.Workbench.Exports.Snapshot.Attached, "the new connection is the one that is attached");
		Assert.IsEmpty(folder.Names());
		Assert.AreEqual(1, first.Disposals);
	}

	[TestMethod]
	public async Task Ending_the_window_stops_the_export_that_runs_and_closes_the_exporter()
	{
		WorkbenchHarness h = new();
		using ExportFolder folder = new();
		TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

		FakeDatabaseConnection connection = await h.ReadyAsync(cancellationToken: Token);

		connection.Exports.Columns = ExportColumns.Of("a");
		connection.Exports.Rows = [["1"]];
		connection.Exports.BeforeServing = async token =>
		{
			entered.TrySetResult();
			await release.Task.WaitAsync(token);
		};

		DataExporter exports = h.Workbench.Exports;
		Task<ExportResult> running = exports.ExportTableAsync("public", "orders", new ExportRequest(folder.File("out.csv")), Token);

		await entered.Task.WaitAsync(Until.Patience, Token);
		await h.DisposeAsync();

		ExportResult result = await running;

		Assert.AreEqual(ExportOutcome.Canceled, result.Outcome);
		Assert.AreEqual(ExportState.Disposed, exports.Snapshot.State);
		Assert.IsEmpty(folder.Names());

		_ = await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => exports.ExportTableAsync("public", "orders", new ExportRequest(folder.File("late.csv")), Token));
	}
}
