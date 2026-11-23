// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Concurrent;
using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases.Tests;

/// <summary>
/// The object explorer of a SQL window: it follows the connection of the window, wherever the window connects, loses, replaces or ends it, and reads beside whatever the window does.
/// The connections are fakes whose catalog a test controls; the same behavior against a real server is in <see cref="SqlWorkbenchExplorerServerTests"/>.
/// </summary>
[TestClass]
public sealed class SqlWorkbenchExplorerTests
{
	private static readonly string[] SalesOpen =
	[
		"[+] public",
		"[-] sales",
		"  [-] Tables (2)",
		"    customers",
		"    orders (partitioned)",
		"  [-] Views (1)",
		"    orders_view (View)",
	];

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	public async Task A_window_that_is_not_connected_has_an_explorer_with_nothing_in_it()
	{
		await using WorkbenchHarness h = new();

		ObjectExplorer explorer = h.Workbench.Explorer;

		Assert.AreEqual(ObjectExplorerState.NotConnected, explorer.Snapshot.State);
		Assert.IsEmpty(explorer.Snapshot.Rows);

		h.Connector.OnConnect = static (_, _, _, _) => Task.FromException<IDatabaseConnection>(new DatabaseConnectionException(DatabaseFailureReason.AuthenticationFailed, "The server refused the login."));

		Assert.AreEqual(SqlConnectOutcome.Failed, await h.Workbench.ConnectAsync(cancellationToken: Token));
		Assert.AreEqual(ObjectExplorerState.NotConnected, explorer.Snapshot.State, "a connection that was not made has no objects");
		Assert.IsEmpty(h.Connector.Connections);
		Assert.AreSame(explorer, h.Workbench.Explorer, "it is one explorer for as long as the window lives");
	}

	[TestMethod]
	public async Task The_explorer_reads_the_schemas_of_the_connection_when_the_window_becomes_ready_and_never_as_a_statement_of_the_window()
	{
		await using WorkbenchHarness h = new();

		Serve(h);

		FakeDatabaseConnection connection = await h.ReadyAsync(cancellationToken: Token);

		Assert.AreEqual(ObjectExplorerState.Ready, h.Workbench.Explorer.Snapshot.State);
		CollectionAssert.AreEqual(new[] { "[+] public", "[+] sales" }, ExplorerText.Render(h.Workbench.Explorer.Snapshot).ToArray());
		Assert.HasCount(1, connection.Catalog.Calls);
		Assert.AreEqual(CatalogCallKind.Schemas, connection.Catalog.Calls[0].Kind);
		Assert.IsEmpty(connection.Statements, "the objects are read beside the window, and what the window sends is only what the person typed");
	}

	[TestMethod]
	public async Task The_explorer_logs_through_the_logger_of_the_window()
	{
		await using WorkbenchHarness h = new();

		Serve(h);

		_ = await h.ReadyAsync(cancellationToken: Token);

		Assert.Contains("The explorer read schemas: Succeeded", h.Logger.AllText, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task A_handler_of_the_explorer_may_ask_the_window_from_another_thread_while_the_explorer_is_told_of_a_connection()
	{
		await using WorkbenchHarness h = new();

		Serve(h);

		int unanswered = 0;

		h.Workbench.Explorer.Changed += (_, _) =>
		{
			if (!Task.Run(() => h.Workbench.Snapshot, CancellationToken.None).Wait(TimeSpan.FromSeconds(10)))
				_ = Interlocked.Increment(ref unanswered);
		};

		FakeDatabaseConnection first = await h.ReadyAsync(cancellationToken: Token);

		first.RaiseLost("The SSH connection was closed.");

		Assert.AreEqual(SqlConnectOutcome.Connected, await h.Workbench.ConnectAsync(cancellationToken: Token));
		Assert.AreEqual(0, unanswered, "the window is not locked while the explorer is told, so what the explorer announces may ask the window");
	}

	[TestMethod]
	public async Task The_explorer_is_emptied_when_the_connection_is_lost_and_what_was_opened_comes_back_with_the_next_connection()
	{
		await using WorkbenchHarness h = new();

		Serve(h);

		FakeDatabaseConnection first = await h.ReadyAsync(cancellationToken: Token);
		ObjectExplorer explorer = h.Workbench.Explorer;

		await explorer.SetExpandedAsync(ObjectNodeKey.ForSchema("sales"), true);
		await explorer.SelectAsync(ObjectNodeKey.ForRelation("sales", "orders"));

		string[] before = [.. ExplorerText.Render(explorer.Snapshot)];

		Assert.Contains("    orders (partitioned) *", before);
		Assert.AreEqual(ObjectDetailsState.Loaded, explorer.Snapshot.Details.State);

		first.RaiseLost("The SSH connection was closed.");

		Assert.AreEqual(SqlWorkbenchState.Lost, h.Workbench.Snapshot.State);
		Assert.AreEqual(ObjectExplorerState.NotConnected, explorer.Snapshot.State);
		Assert.IsEmpty(explorer.Snapshot.Rows);
		Assert.AreEqual(ObjectDetailsState.None, explorer.Snapshot.Details.State);
		Assert.AreEqual(ObjectNodeKey.ForRelation("sales", "orders"), explorer.Snapshot.Selection, "what was selected is remembered for the next connection");

		int asked = first.Catalog.Calls.Count;

		Assert.AreEqual(SqlConnectOutcome.Connected, await h.Workbench.ConnectAsync(cancellationToken: Token));

		FakeDatabaseConnection second = h.Connector.Connections[^1];

		Assert.AreNotSame(first, second);
		CollectionAssert.AreEqual(before, ExplorerText.Render(explorer.Snapshot).ToArray(), "the schema that was open is open again, with the same selection");
		Assert.AreEqual(ObjectDetailsState.Loaded, explorer.Snapshot.Details.State);
		Assert.HasCount(asked, first.Catalog.Calls, "the connection that was lost is not asked again");
		Assert.HasCount(1, second.Catalog.CallsOf(CatalogCallKind.Schemas));
		Assert.HasCount(1, second.Catalog.CallsOf(CatalogCallKind.Relations));
		Assert.HasCount(1, second.Catalog.CallsOf(CatalogCallKind.Describe));
	}

	[TestMethod]
	public async Task A_connection_is_not_closed_before_the_explorer_has_been_told_to_stop_asking_it()
	{
		await using WorkbenchHarness h = new();

		Serve(h, static catalog => catalog.Holds = static call => call.Kind is CatalogCallKind.Relations);

		FakeDatabaseConnection first = await h.ReadyAsync(cancellationToken: Token);
		Task opening = h.Workbench.Explorer.SetExpandedAsync(ObjectNodeKey.ForSchema("sales"), true);
		CatalogCall held = first.Catalog.Waiting.Single();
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

		Assert.AreEqual(ObjectExplorerState.Ready, h.Workbench.Explorer.Snapshot.State);
		Assert.HasCount(1, h.Connector.Connections[^1].Catalog.Waiting, "the schema that is open is read again, on the new connection");
	}

	[TestMethod]
	public async Task A_connection_that_cannot_be_made_leaves_the_explorer_empty_and_the_old_connection_closed()
	{
		await using WorkbenchHarness h = new();

		Serve(h);

		FakeDatabaseConnection first = await h.ReadyAsync(cancellationToken: Token);

		await h.Workbench.Explorer.SetExpandedAsync(ObjectNodeKey.ForSchema("sales"), true);
		await h.Workbench.Explorer.SelectAsync(ObjectNodeKey.ForRelation("sales", "orders"));

		h.Connector.OnConnect = static (_, _, _, _) => Task.FromException<IDatabaseConnection>(new DatabaseConnectionException(DatabaseFailureReason.ConnectTimeout, "The server did not answer."));

		Assert.AreEqual(SqlConnectOutcome.Failed, await h.Workbench.ConnectAsync(cancellationToken: Token));
		Assert.AreEqual(SqlWorkbenchState.Disconnected, h.Workbench.Snapshot.State);
		Assert.AreEqual(1, first.Disposals);
		Assert.AreEqual(ObjectExplorerState.NotConnected, h.Workbench.Explorer.Snapshot.State);
		Assert.IsEmpty(h.Workbench.Explorer.Snapshot.Rows);
		Assert.AreEqual(ObjectNodeKey.ForRelation("sales", "orders"), h.Workbench.Explorer.Snapshot.Selection);
	}

	[TestMethod]
	public async Task The_explorer_is_off_the_connection_while_the_next_one_is_made_and_is_not_attached_to_the_one_that_it_replaced()
	{
		await using WorkbenchHarness h = new();

		Serve(h);

		FakeDatabaseConnection first = await h.ReadyAsync(cancellationToken: Token);

		TaskCompletionSource<IDatabaseConnection> second = new();

		h.Connector.OnConnect = (_, _, _, _) => second.Task;

		Task<SqlConnectOutcome> reconnecting = h.Workbench.ConnectAsync(cancellationToken: Token);

		Assert.AreEqual(SqlWorkbenchState.Connecting, h.Workbench.Snapshot.State);
		Assert.AreEqual(ObjectExplorerState.NotConnected, h.Workbench.Explorer.Snapshot.State, "while the window connects it has no connection to read on");

		FakeDatabaseConnection made = h.Connector.Make(h.Profile, h.Endpoint, null);

		Fill(made.Catalog);
		second.SetResult(made);

		Assert.AreEqual(SqlConnectOutcome.Connected, await reconnecting);
		Assert.AreEqual(ObjectExplorerState.Ready, h.Workbench.Explorer.Snapshot.State);
		Assert.HasCount(1, first.Catalog.Calls, "the first connection was only asked for its schemas");
		Assert.HasCount(1, made.Catalog.Calls);
	}

	[TestMethod]
	public async Task A_connect_that_ends_after_a_newer_one_has_begun_does_not_attach_the_explorer_to_what_the_newer_one_replaced()
	{
		await using WorkbenchHarness h = new();

		TaskCompletionSource<IDatabaseConnection> newer = new();
		FakeDatabaseConnection? older = null;
		int connects = 0;
		Task<SqlConnectOutcome>? again = null;

		h.Connector.OnConnect = (profile, endpoint, options, _) =>
		{
			if (Interlocked.Increment(ref connects) is not 1)
				return newer.Task;

			older = h.Connector.Make(profile, endpoint, options);
			Fill(older.Catalog);

			return Task.FromResult<IDatabaseConnection>(older);
		};

		// The window is announced as ready, and before the connect that made it ready goes on, a newer connect begins and has not ended.
		h.Workbench.Changed += (_, e) =>
		{
			if (e.Snapshot.State is SqlWorkbenchState.Ready && again is null)
				again = h.Workbench.ConnectAsync(cancellationToken: Token);
		};

		Assert.AreEqual(SqlConnectOutcome.Connected, await h.Workbench.ConnectAsync(cancellationToken: Token));
		Assert.IsNotNull(again, "the newer connect began from inside the announcement");
		Assert.AreEqual(SqlWorkbenchState.Connecting, h.Workbench.Snapshot.State);
		Assert.AreEqual(ObjectExplorerState.NotConnected, h.Workbench.Explorer.Snapshot.State);
		Assert.IsEmpty(older!.Catalog.Calls, "the connection that the newer one replaced was never asked anything");

		FakeDatabaseConnection made = h.Connector.Make(h.Profile, h.Endpoint, null);

		Fill(made.Catalog);
		newer.SetResult(made);

		Assert.AreEqual(SqlConnectOutcome.Connected, await again);
		Assert.AreEqual(ObjectExplorerState.Ready, h.Workbench.Explorer.Snapshot.State);
		Assert.HasCount(1, made.Catalog.Calls);
		Assert.IsEmpty(older.Catalog.Calls);
	}

	[TestMethod]
	public async Task A_loss_that_comes_while_the_window_is_announced_as_ready_leaves_the_explorer_off_a_connection_that_is_gone()
	{
		await using WorkbenchHarness h = new();

		Serve(h);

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
		Assert.AreEqual(ObjectExplorerState.NotConnected, h.Workbench.Explorer.Snapshot.State);
		Assert.IsEmpty(h.Connector.Connections[^1].Catalog.Calls, "nothing is asked of a connection that was lost before anything could be");
	}

	[TestMethod]
	public async Task A_statement_that_runs_does_not_take_the_explorer_off_the_connection_and_the_explorer_does_not_wait_for_it()
	{
		await using WorkbenchHarness h = new();

		Serve(h);

		FakeDatabaseConnection connection = await h.ReadyAsync(cancellationToken: Token);
		TaskCompletionSource<QueryExecutionResult> statement = new();

		connection.OnExecute = (_, _, _) => statement.Task;

		Task<SqlRun> run = h.Workbench.RunAsync("select pg_sleep(60)", Token);

		Assert.AreEqual(SqlWorkbenchState.Running, h.Workbench.Snapshot.State);

		await h.Workbench.Explorer.SetExpandedAsync(ObjectNodeKey.ForSchema("sales"), true);

		CollectionAssert.AreEqual(SalesOpen, ExplorerText.Render(h.Workbench.Explorer.Snapshot).ToArray(), "the objects are read while the statement runs");

		h.Workbench.Cancel();

		Assert.AreEqual(SqlWorkbenchState.Canceling, h.Workbench.Snapshot.State);

		await h.Workbench.Explorer.SelectAsync(ObjectNodeKey.ForRelation("sales", "orders"));

		Assert.AreEqual(ObjectDetailsState.Loaded, h.Workbench.Explorer.Snapshot.Details.State, "and while it is asked to stop");

		statement.SetResult(SqlTestResults.Empty());

		Assert.AreEqual(SqlRunOutcome.Succeeded, (await run).Outcome);
		Assert.AreEqual(SqlWorkbenchState.Ready, h.Workbench.Snapshot.State);
		Assert.HasCount(1, connection.Catalog.CallsOf(CatalogCallKind.Schemas), "the explorer was not taken off the connection and put back by a statement");
		Assert.HasCount(1, connection.Statements, "and the only statement that the connection ran is the person's");
	}

	[TestMethod]
	public async Task A_statement_that_begins_while_the_window_is_announced_as_ready_does_not_leave_the_explorer_off_the_connection()
	{
		await using WorkbenchHarness h = new();

		Serve(h);

		TaskCompletionSource<QueryExecutionResult> statement = new();
		Task<SqlRun>? run = null;

		h.Workbench.Changed += (_, e) =>
		{
			if (e.Snapshot.State is SqlWorkbenchState.Ready && run is null)
			{
				h.Connector.Connections[^1].OnExecute = (_, _, _) => statement.Task;
				run = h.Workbench.RunAsync("select 1", Token);
			}
		};

		Assert.AreEqual(SqlConnectOutcome.Connected, await h.Workbench.ConnectAsync(cancellationToken: Token));
		Assert.AreEqual(SqlWorkbenchState.Running, h.Workbench.Snapshot.State, "the statement began from inside the announcement");
		Assert.AreEqual(ObjectExplorerState.Ready, h.Workbench.Explorer.Snapshot.State, "a window that runs a statement has a connection to read on");

		statement.SetResult(SqlTestResults.Empty());

		Assert.AreEqual(SqlRunOutcome.Succeeded, (await run!).Outcome);
	}

	[TestMethod]
	public async Task A_statement_that_is_asked_to_stop_while_the_window_is_announced_as_ready_does_not_leave_the_explorer_off_the_connection()
	{
		await using WorkbenchHarness h = new();

		Serve(h);

		TaskCompletionSource<QueryExecutionResult> statement = new();
		Task<SqlRun>? run = null;

		h.Workbench.Changed += (_, e) =>
		{
			if (e.Snapshot.State is SqlWorkbenchState.Ready && run is null)
			{
				h.Connector.Connections[^1].OnExecute = (_, _, _) => statement.Task;
				run = h.Workbench.RunAsync("select pg_sleep(60)", Token);
				h.Workbench.Cancel();
			}
		};

		Assert.AreEqual(SqlConnectOutcome.Connected, await h.Workbench.ConnectAsync(cancellationToken: Token));
		Assert.AreEqual(SqlWorkbenchState.Canceling, h.Workbench.Snapshot.State);
		Assert.AreEqual(ObjectExplorerState.Ready, h.Workbench.Explorer.Snapshot.State, "a window that stops a statement has a connection to read on");

		statement.SetResult(SqlTestResults.Empty());

		_ = await run!;
	}

	[TestMethod]
	public async Task A_statement_that_ends_because_the_connection_is_gone_empties_the_explorer()
	{
		await using WorkbenchHarness h = new();

		Serve(h);

		FakeDatabaseConnection connection = await h.ReadyAsync(cancellationToken: Token);

		await h.Workbench.Explorer.SetExpandedAsync(ObjectNodeKey.ForSchema("sales"), true);

		connection.OnExecute = (_, _, _) =>
		{
			connection.IsBroken = true;

			return Task.FromException<QueryExecutionResult>(new PostgreSqlException(PostgreSqlFailureReason.ConnectionLost, "The server closed the connection: terminating connection due to administrator command"));
		};

		SqlRun run = await h.Workbench.RunAsync("select 1", Token);

		Assert.AreEqual(SqlRunOutcome.Failed, run.Outcome);
		Assert.AreEqual(SqlWorkbenchState.Lost, h.Workbench.Snapshot.State);
		Assert.AreEqual(ObjectExplorerState.NotConnected, h.Workbench.Explorer.Snapshot.State);
		Assert.IsEmpty(h.Workbench.Explorer.Snapshot.Rows);
	}

	[TestMethod]
	public async Task Closing_the_window_stops_what_the_explorer_asked_before_the_connection_is_closed_and_ends_the_explorer()
	{
		await using WorkbenchHarness h = new();

		Serve(h, static catalog => catalog.Holds = static call => call.Kind is CatalogCallKind.Relations);

		FakeDatabaseConnection connection = await h.ReadyAsync(cancellationToken: Token);
		ConcurrentQueue<ObjectExplorerSnapshot> events = [];

		h.Workbench.Explorer.Changed += (_, e) => events.Enqueue(e.Snapshot);

		Task opening = h.Workbench.Explorer.SetExpandedAsync(ObjectNodeKey.ForSchema("sales"), true);
		CatalogCall held = connection.Catalog.Waiting.Single();
		bool canceledWhenClosed = false;

		connection.OnDispose = () =>
		{
			canceledWhenClosed = held.IsCanceled;

			return ValueTask.CompletedTask;
		};

		await h.Workbench.DisposeAsync();
		await opening;

		Assert.IsTrue(canceledWhenClosed, "the explorer was told to stop before the connection was closed under it");
		Assert.AreEqual(ObjectExplorerState.Disposed, h.Workbench.Explorer.Snapshot.State);

		int announced = events.Count;

		await Task.Delay(Until.Absence, Token);

		Assert.HasCount(announced, events, "the explorer says nothing more once the window has ended");
		Assert.AreEqual(1, connection.Disposals);
	}

	[TestMethod]
	public async Task A_window_that_ends_without_ever_connecting_ends_its_explorer()
	{
		WorkbenchHarness h = new();

		await h.DisposeAsync();

		Assert.AreEqual(ObjectExplorerState.Disposed, h.Workbench.Explorer.Snapshot.State);
		Assert.AreEqual(SqlConnectOutcome.Canceled, await h.Workbench.ConnectAsync(cancellationToken: Token));
		Assert.AreEqual(ObjectExplorerState.Disposed, h.Workbench.Explorer.Snapshot.State);
		Assert.AreEqual(0, h.Connector.Calls);
	}

	/// <summary>The connections that the connector makes have the catalog of <see cref="Fill"/>, and then what the test says.</summary>
	private static void Serve(WorkbenchHarness h, Action<FakeCatalog>? change = null)
		=> h.Connector.OnConnect = (profile, endpoint, options, _) =>
		{
			FakeDatabaseConnection connection = h.Connector.Make(profile, endpoint, options);

			Fill(connection.Catalog);
			change?.Invoke(connection.Catalog);

			return Task.FromResult<IDatabaseConnection>(connection);
		};

	private static void Fill(FakeCatalog catalog)
	{
		PostgreSqlRelationInfo orders = Cat.Rel("sales", "orders", PostgreSqlRelationKind.PartitionedTable);

		catalog.Schemas.Add(Cat.Schema("public"));
		catalog.Schemas.Add(Cat.Schema("sales"));
		catalog.Relations["sales"] = [Cat.Rel("sales", "customers"), orders, Cat.Rel("sales", "orders_view", PostgreSqlRelationKind.View)];
		catalog.Details[("sales", "orders")] = Cat.Detail(orders, "id", "placed_at");
	}
}
