// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Concurrent;
using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases.Tests;

/// <summary>
/// The table viewer of a SQL window: it follows the connection of the window, wherever the window connects, loses, replaces or ends it, and reads beside whatever the window does.
/// The connections are fakes whose tables a test controls; the same behavior against a real server is in <see cref="SqlWorkbenchTablesServerTests"/>.
/// </summary>
[TestClass]
public sealed class SqlWorkbenchTablesTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	public async Task A_window_has_one_table_viewer_for_as_long_as_it_lives_and_it_shows_nothing_until_a_table_is_opened()
	{
		await using WorkbenchHarness h = new();

		TableViewer tables = h.Workbench.Tables;

		Assert.AreEqual(TableViewerState.Closed, tables.Snapshot.State);

		await tables.OpenAsync("public", "orders");

		Assert.AreEqual(TableViewerState.NotConnected, tables.Snapshot.State, "a window that is not connected has no rows to show");

		h.Connector.OnConnect = static (_, _, _, _) => Task.FromException<IDatabaseConnection>(new DatabaseConnectionException(DatabaseFailureReason.AuthenticationFailed, "The server refused the login."));

		Assert.AreEqual(SqlConnectOutcome.Failed, await h.Workbench.ConnectAsync(cancellationToken: Token));
		Assert.AreEqual(TableViewerState.NotConnected, tables.Snapshot.State, "a connection that was not made has no tables");
		Assert.AreSame(tables, h.Workbench.Tables);
		Assert.AreEqual("orders", tables.Snapshot.Relation);
	}

	[TestMethod]
	public async Task The_viewer_reads_the_table_that_was_open_when_the_window_becomes_ready_and_never_as_a_statement_of_the_window()
	{
		await using WorkbenchHarness h = new();

		Serve(h);

		await h.Workbench.Tables.SetPageSizeAsync(10);
		await h.Workbench.Tables.OpenAsync("public", "orders");

		FakeDatabaseConnection connection = await h.ReadyAsync(cancellationToken: Token);
		TableViewerSnapshot snapshot = h.Workbench.Tables.Snapshot;

		Assert.AreEqual(TableViewerState.Ready, snapshot.State);
		Assert.AreEqual("1,2,3,4,5,6,7,8,9,10", Pages.Ids(snapshot.Page));
		Assert.HasCount(1, connection.Tables.Calls);
		Assert.AreEqual(10, connection.Tables.Last.PageSize);
		Assert.IsEmpty(connection.Statements, "the rows are read beside the window, and what the window sends is only what the person typed");
	}

	[TestMethod]
	public async Task A_table_that_is_opened_while_the_window_is_ready_is_read_on_its_connection()
	{
		await using WorkbenchHarness h = new();

		Serve(h);

		FakeDatabaseConnection connection = await h.ReadyAsync(cancellationToken: Token);

		Assert.IsEmpty(connection.Tables.Calls, "nothing is open, so nothing is read");

		await h.Workbench.Tables.OpenAsync("public", "orders");
		await h.Workbench.Tables.NextAsync();

		Assert.AreEqual(TableViewerState.Ready, h.Workbench.Tables.Snapshot.State);
		Assert.AreEqual(200, connection.Tables.Last.PageSize);
		Assert.HasCount(1, connection.Tables.Calls, "the default page holds every row of this small table, so there is no next page");
		Assert.AreEqual(25, h.Workbench.Tables.Snapshot.Page!.Result.Rows.Count);
		Assert.IsEmpty(connection.Statements);
	}

	[TestMethod]
	public async Task The_viewer_is_emptied_when_the_connection_is_lost_and_the_same_page_is_read_on_the_next_connection()
	{
		await using WorkbenchHarness h = new();

		Serve(h);

		FakeDatabaseConnection first = await h.ReadyAsync(cancellationToken: Token);
		TableViewer tables = h.Workbench.Tables;

		await tables.SetPageSizeAsync(10);
		await tables.OpenAsync("public", "orders");
		await tables.NextAsync();

		Assert.AreEqual("11,12,13,14,15,16,17,18,19,20", Pages.Ids(tables.Snapshot.Page));

		first.RaiseLost("The SSH connection was closed.");

		Assert.AreEqual(SqlWorkbenchState.Lost, h.Workbench.Snapshot.State);
		Assert.AreEqual(TableViewerState.NotConnected, tables.Snapshot.State);
		Assert.IsNull(tables.Snapshot.Page, "what was read belongs to the connection that was lost");
		Assert.AreEqual(10, tables.Snapshot.Offset, "what was opened is remembered for the next connection");

		int asked = first.Tables.Calls.Count;

		Assert.AreEqual(SqlConnectOutcome.Connected, await h.Workbench.ConnectAsync(cancellationToken: Token));

		FakeDatabaseConnection second = h.Connector.Connections[^1];

		Assert.AreNotSame(first, second);
		Assert.AreEqual(TableViewerState.Ready, tables.Snapshot.State);
		Assert.AreEqual("11,12,13,14,15,16,17,18,19,20", Pages.Ids(tables.Snapshot.Page), "the same page, on the new connection");
		Assert.HasCount(asked, first.Tables.Calls, "the connection that was lost is not asked again");
		Assert.HasCount(1, second.Tables.Calls);
		Assert.AreEqual(10, second.Tables.Last.Offset);

		await tables.PreviousAsync();

		Assert.AreEqual(0, second.Tables.Last.Offset, "and the way back is still there");
	}

	[TestMethod]
	public async Task A_connection_is_not_closed_before_the_viewer_has_been_told_to_stop_asking_it()
	{
		await using WorkbenchHarness h = new();

		Serve(h, static connection => connection.Tables.Holds = static _ => true);

		FakeDatabaseConnection first = await h.ReadyAsync(cancellationToken: Token);
		Task opening = h.Workbench.Tables.OpenAsync("public", "orders");
		PageCall held = first.Tables.Waiting.Single();
		bool canceledWhenClosed = false;

		first.OnDispose = () =>
		{
			canceledWhenClosed = held.IsCanceled;

			return ValueTask.CompletedTask;
		};

		Assert.AreEqual(SqlConnectOutcome.Connected, await h.Workbench.ConnectAsync(cancellationToken: Token));
		Assert.AreEqual(1, first.Disposals);
		Assert.IsTrue(canceledWhenClosed, "what was asked of the old connection was asked to stop before the connection was closed under it");

		await opening;

		Assert.AreEqual(TableViewerState.Loading, h.Workbench.Tables.Snapshot.State);
		Assert.HasCount(1, h.Connector.Connections[^1].Tables.Waiting, "the table that is open is read again, on the new connection");
	}

	[TestMethod]
	public async Task A_connection_that_cannot_be_made_leaves_the_viewer_empty_and_the_old_connection_closed()
	{
		await using WorkbenchHarness h = new();

		Serve(h);

		FakeDatabaseConnection first = await h.ReadyAsync(cancellationToken: Token);

		await h.Workbench.Tables.OpenAsync("public", "orders");

		Assert.AreEqual(TableViewerState.Ready, h.Workbench.Tables.Snapshot.State);

		h.Connector.OnConnect = static (_, _, _, _) => Task.FromException<IDatabaseConnection>(new DatabaseConnectionException(DatabaseFailureReason.ConnectTimeout, "The server did not answer."));

		Assert.AreEqual(SqlConnectOutcome.Failed, await h.Workbench.ConnectAsync(cancellationToken: Token));
		Assert.AreEqual(SqlWorkbenchState.Disconnected, h.Workbench.Snapshot.State);
		Assert.AreEqual(1, first.Disposals);
		Assert.AreEqual(TableViewerState.NotConnected, h.Workbench.Tables.Snapshot.State);
		Assert.IsNull(h.Workbench.Tables.Snapshot.Page);
		Assert.AreEqual("orders", h.Workbench.Tables.Snapshot.Relation);
	}

	[TestMethod]
	public async Task A_loss_that_comes_while_the_window_is_announced_as_ready_leaves_the_viewer_off_a_connection_that_is_gone()
	{
		await using WorkbenchHarness h = new();

		Serve(h);

		await h.Workbench.Tables.OpenAsync("public", "orders");

		bool lost = false;

		h.Workbench.Changed += (_, e) =>
		{
			if (e.Snapshot.State is SqlWorkbenchState.Ready && !lost)
			{
				lost = true;
				h.Connector.Connections[^1].RaiseLost("The SSH connection was closed at once.");
			}
		};

		Assert.AreEqual(SqlConnectOutcome.Connected, await h.Workbench.ConnectAsync(cancellationToken: Token));
		Assert.AreEqual(SqlWorkbenchState.Lost, h.Workbench.Snapshot.State);
		Assert.AreEqual(TableViewerState.NotConnected, h.Workbench.Tables.Snapshot.State);
		Assert.IsEmpty(h.Connector.Connections[^1].Tables.Calls, "nothing is asked of a connection that was lost before anything could be");
	}

	[TestMethod]
	public async Task A_statement_that_runs_does_not_take_the_viewer_off_the_connection_and_the_viewer_does_not_wait_for_it()
	{
		await using WorkbenchHarness h = new();

		Serve(h);

		FakeDatabaseConnection connection = await h.ReadyAsync(cancellationToken: Token);
		TaskCompletionSource<QueryExecutionResult> statement = new();

		connection.OnExecute = (_, _, _) => statement.Task;

		Task<SqlRun> run = h.Workbench.RunAsync("select 1", Token);

		Assert.AreEqual(SqlWorkbenchState.Running, h.Workbench.Snapshot.State);

		await h.Workbench.Tables.OpenAsync("public", "orders");

		Assert.AreEqual(TableViewerState.Ready, h.Workbench.Tables.Snapshot.State, "the rows are read while the statement runs");
		Assert.AreEqual(SqlWorkbenchState.Running, h.Workbench.Snapshot.State);

		statement.SetResult(SqlTestResults.Empty());

		Assert.AreEqual(SqlRunOutcome.Succeeded, (await run).Outcome);
		Assert.AreEqual(TableViewerState.Ready, h.Workbench.Tables.Snapshot.State);
		Assert.HasCount(1, connection.Tables.Calls, "the viewer was not taken off the connection and put back by a statement");
		Assert.HasCount(1, connection.Statements, "and the only statement that the connection ran is the person's");
	}

	[TestMethod]
	public async Task A_statement_that_ends_because_the_connection_is_gone_empties_the_viewer()
	{
		await using WorkbenchHarness h = new();

		Serve(h);

		FakeDatabaseConnection connection = await h.ReadyAsync(cancellationToken: Token);

		await h.Workbench.Tables.OpenAsync("public", "orders");

		connection.OnExecute = (_, _, _) =>
		{
			connection.IsBroken = true;

			return Task.FromException<QueryExecutionResult>(new PostgreSqlException(PostgreSqlFailureReason.ConnectionLost, "The server closed the connection: terminating connection due to administrator command"));
		};

		SqlRun run = await h.Workbench.RunAsync("select 1", Token);

		Assert.AreEqual(SqlRunOutcome.Failed, run.Outcome);
		Assert.AreEqual(SqlWorkbenchState.Lost, h.Workbench.Snapshot.State);
		Assert.AreEqual(TableViewerState.NotConnected, h.Workbench.Tables.Snapshot.State);
		Assert.IsNull(h.Workbench.Tables.Snapshot.Page);
	}

	[TestMethod]
	public async Task The_viewer_and_the_explorer_follow_the_same_connection()
	{
		await using WorkbenchHarness h = new();

		Serve(h);

		FakeDatabaseConnection connection = await h.ReadyAsync(cancellationToken: Token);

		Assert.AreEqual(ObjectExplorerState.Ready, h.Workbench.Explorer.Snapshot.State);

		await h.Workbench.Tables.OpenAsync("public", "orders");

		Assert.AreEqual(TableViewerState.Ready, h.Workbench.Tables.Snapshot.State);

		connection.RaiseLost("The SSH connection was closed.");

		Assert.AreEqual(ObjectExplorerState.NotConnected, h.Workbench.Explorer.Snapshot.State);
		Assert.AreEqual(TableViewerState.NotConnected, h.Workbench.Tables.Snapshot.State);
	}

	[TestMethod]
	public async Task Closing_the_window_stops_what_the_viewer_asked_before_the_connection_is_closed_and_ends_the_viewer()
	{
		await using WorkbenchHarness h = new();

		Serve(h, static connection => connection.Tables.Holds = static _ => true);

		FakeDatabaseConnection connection = await h.ReadyAsync(cancellationToken: Token);
		ConcurrentQueue<TableViewerSnapshot> events = [];

		h.Workbench.Tables.Changed += (_, e) => events.Enqueue(e.Snapshot);

		Task opening = h.Workbench.Tables.OpenAsync("public", "orders");
		PageCall held = connection.Tables.Waiting.Single();
		bool canceledWhenClosed = false;

		connection.OnDispose = () =>
		{
			canceledWhenClosed = held.IsCanceled;

			return ValueTask.CompletedTask;
		};

		await h.Workbench.DisposeAsync();
		await opening;

		Assert.IsTrue(canceledWhenClosed, "the viewer was told to stop before the connection was closed under it");
		Assert.AreEqual(TableViewerState.Disposed, h.Workbench.Tables.Snapshot.State);

		int announced = events.Count;

		await Task.Delay(Until.Absence, Token);

		Assert.HasCount(announced, events, "the viewer says nothing more once the window has ended");
		Assert.AreEqual(1, connection.Disposals);
	}

	[TestMethod]
	public async Task A_window_that_ends_without_ever_connecting_ends_its_viewer()
	{
		WorkbenchHarness h = new();

		await h.DisposeAsync();

		Assert.AreEqual(TableViewerState.Disposed, h.Workbench.Tables.Snapshot.State);
		Assert.AreEqual(SqlConnectOutcome.Canceled, await h.Workbench.ConnectAsync(cancellationToken: Token));
		Assert.AreEqual(TableViewerState.Disposed, h.Workbench.Tables.Snapshot.State);
		Assert.AreEqual(0, h.Connector.Calls);
	}

	[TestMethod]
	public async Task The_viewer_logs_through_the_logger_of_the_window()
	{
		await using WorkbenchHarness h = new();

		Serve(h);

		_ = await h.ReadyAsync(cancellationToken: Token);

		await h.Workbench.Tables.OpenAsync("public", "orders");

		Assert.Contains("The table viewer read a page: Succeeded", h.Logger.AllText, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task A_handler_of_the_viewer_may_ask_the_window_from_another_thread_while_the_viewer_is_told_of_a_connection()
	{
		await using WorkbenchHarness h = new();

		Serve(h);

		int unanswered = 0;

		h.Workbench.Tables.Changed += (_, _) =>
		{
			if (!Task.Run(() => h.Workbench.Snapshot, CancellationToken.None).Wait(TimeSpan.FromSeconds(10)))
				_ = Interlocked.Increment(ref unanswered);
		};

		await h.Workbench.Tables.OpenAsync("public", "orders");

		FakeDatabaseConnection first = await h.ReadyAsync(cancellationToken: Token);

		first.RaiseLost("The SSH connection was closed.");

		Assert.AreEqual(SqlConnectOutcome.Connected, await h.Workbench.ConnectAsync(cancellationToken: Token));
		Assert.AreEqual(0, unanswered, "the window is not locked while the viewer is told, so what the viewer announces may ask the window");
	}

	/// <summary>The connections that the connector makes have <c>public.orders</c> of 25 rows, and then what the test says.</summary>
	private static void Serve(WorkbenchHarness h, Action<FakeDatabaseConnection>? change = null)
		=> h.Connector.OnConnect = (profile, endpoint, options, token) =>
		{
			FakeDatabaseConnection connection = h.Connector.Make(profile, endpoint, options);

			_ = connection.Tables.Put("public", "orders", 25);
			change?.Invoke(connection);

			return Task.FromResult<IDatabaseConnection>(connection);
		};
}
