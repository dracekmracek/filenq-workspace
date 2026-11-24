// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Globalization;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Sql.PostgreSql;
using FilenQ.TestSupport;

namespace FilenQ.Databases.Tests;

/// <summary>
/// The object explorer of a SQL window against a real PostgreSQL server with TLS: what the fake catalogs of <see cref="SqlWorkbenchExplorerTests"/> say the explorer does beside a
/// window is what it does beside a session with a transaction and locks. Every effect is checked from outside with <c>psql</c> (see <see cref="ServerLook"/>).
/// </summary>
[TestClass]
public sealed class SqlWorkbenchExplorerServerTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_explorer_lists_the_schemas_the_relations_and_the_details_of_a_real_database_on_connections_of_its_own()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		string schema = NewSchema();
		string marker = await window.MarkSessionAsync(Token);

		try
		{
			await window.SucceedAsync($"create schema {schema}", Token);
			await window.SucceedAsync($"create table {schema}.customers (id int primary key, name text not null)", Token);
			await window.SucceedAsync($"create view {schema}.customer_names as select name from {schema}.customers", Token);
			await window.SucceedAsync($"create sequence {schema}.numbers", Token);

			ObjectExplorer explorer = window.Workbench.Explorer;

			await Ready(explorer, Token);
			await explorer.RefreshAsync();
			await Idle(explorer, Token);

			Assert.IsTrue(explorer.Snapshot.Rows.Any(row => row.Schema?.Name == schema && !row.IsExpanded), "the schema that was created is listed, closed");
			Assert.IsTrue(explorer.Snapshot.Rows.Any(static row => row.Schema is { Name: "public" }));
			Assert.IsFalse(explorer.Snapshot.Rows.Any(static row => row.Schema is { IsSystem: true }), "the schemas of the server itself are not listed until the person asks");

			await explorer.SetExpandedAsync(ObjectNodeKey.ForSchema(schema), true);
			await Idle(explorer, Token);

			CollectionAssert.AreEqual(
				new[]
				{
					$"[-] {schema}",
					"  [-] Tables (1)",
					"    customers",
					"  [-] Views (1)",
					"    customer_names (View)",
					"  [+] Sequences (1)",
				},
				Block(explorer.Snapshot, schema));

			await explorer.SelectAsync(ObjectNodeKey.ForRelation(schema, "customers"));
			await Loaded(explorer, Token);

			PostgreSqlRelationDetails table = explorer.Snapshot.Details.Relation!;

			CollectionAssert.AreEqual(new[] { "id", "name" }, table.Columns.Select(static column => column.Name).ToArray());
			Assert.IsTrue(table.Columns[0].IsPrimaryKey);
			Assert.IsTrue(table.Columns[1].IsNotNull);
			Assert.IsTrue(table.Indexes.Single().IsPrimary);
			Assert.AreEqual(PostgreSqlConstraintKind.PrimaryKey, table.Constraints.Single().Kind);

			await explorer.SelectAsync(ObjectNodeKey.ForRelation(schema, "customer_names"));
			await Loaded(explorer, Token);

			Assert.Contains("customers", explorer.Snapshot.Details.Relation!.ViewDefinition!, StringComparison.Ordinal);

			// The window's own session ran nothing of this: the last thing it did is the last statement that was typed, and it is in no transaction.
			string lastQuery = (await window.Pg.RunPsqlAsync($"select query from pg_stat_activity where application_name = '{marker}'")).Trim();

			Assert.StartsWith("create sequence", lastQuery, StringComparison.Ordinal);
			Assert.AreEqual(PostgreSqlTransactionState.Idle, window.Workbench.Snapshot.Transaction);
			Assert.AreEqual(1, await ServerLook.CountSessionsAsync(window.Pg, marker, "idle"));
			Assert.DoesNotContain(schema, window.Harness.Logger.AllText, StringComparison.Ordinal, "what was read is not logged");
		}
		finally
		{
			await DropAsync(window, schema);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_explorer_does_not_disturb_a_transaction_and_does_not_see_what_it_created_before_it_is_committed()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		string schema = NewSchema();
		string marker = await window.MarkSessionAsync(Token);

		try
		{
			ObjectExplorer explorer = window.Workbench.Explorer;

			await Ready(explorer, Token);

			SqlRun begun = await window.Workbench.BeginAsync(Token);

			Assert.AreEqual(SqlRunOutcome.Succeeded, begun.Outcome);

			await window.SucceedAsync($"create schema {schema}", Token);
			await window.SucceedAsync($"create table {schema}.inside (id int)", Token);
			await explorer.RefreshAsync();
			await Idle(explorer, Token);

			Assert.IsFalse(explorer.Snapshot.Rows.Any(row => row.Schema?.Name == schema), "what the transaction created is not committed, and the explorer reads like any other session");
			Assert.AreEqual(PostgreSqlTransactionState.InTransaction, window.Workbench.Snapshot.Transaction);
			Assert.AreEqual(1, await ServerLook.CountSessionsAsync(window.Pg, marker, "idle in transaction"), "the session of the window waits in its transaction, undisturbed");

			SqlRun committed = await window.Workbench.CommitAsync(Token);

			Assert.AreEqual(SqlRunOutcome.Succeeded, committed.Outcome);

			await explorer.RefreshAsync();
			await Idle(explorer, Token);

			Assert.IsTrue(explorer.Snapshot.Rows.Any(row => row.Schema?.Name == schema), "after the commit a refresh shows it");
		}
		finally
		{
			await DropAsync(window, schema);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_lock_that_the_window_holds_on_the_selected_relation_is_told_within_seconds_and_does_not_hold_up_the_window()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		string schema = NewSchema();

		try
		{
			await window.SucceedAsync($"create schema {schema}", Token);
			await window.SucceedAsync($"create table {schema}.locked (id int)", Token);

			ObjectExplorer explorer = window.Workbench.Explorer;

			await Ready(explorer, Token);
			await explorer.RefreshAsync();
			await explorer.SetExpandedAsync(ObjectNodeKey.ForSchema(schema), true);
			await Idle(explorer, Token);

			_ = await window.Workbench.BeginAsync(Token);

			await window.SucceedAsync($"lock table {schema}.locked in access exclusive mode", Token);

			Stopwatch waited = Stopwatch.StartNew();
			Task selecting = explorer.SelectAsync(ObjectNodeKey.ForRelation(schema, "locked"));

			Assert.AreEqual(ObjectDetailsState.Loading, explorer.Snapshot.Details.State);
			Assert.IsTrue(await WaitForLockWaiterAsync(window.Pg, Token), "the server never showed the request of the explorer waiting for the lock");

			SqlRun other = await window.SucceedAsync("select 1", Token);

			Assert.AreEqual(SqlRunOutcome.Succeeded, other.Outcome);
			Assert.AreEqual(SqlWorkbenchState.Ready, window.Workbench.Snapshot.State, "the window goes on while the explorer waits on the lock that the window holds");
			Assert.AreEqual(ObjectDetailsState.Loading, explorer.Snapshot.Details.State, "and the explorer is still waiting: the lock is not given up for it");

			await selecting;
			waited.Stop();

			ObjectExplorerDetails failed = explorer.Snapshot.Details;

			Assert.AreEqual(ObjectDetailsState.Failed, failed.State);
			Assert.Contains("Another session holds a lock on this relation", failed.Failure!.Message, StringComparison.Ordinal);
			Assert.IsLessThan(15_000, waited.ElapsedMilliseconds, "the wait is bounded by the lock timeout of the catalog, not by the lock");
			Assert.AreEqual(PostgreSqlTransactionState.InTransaction, window.Workbench.Snapshot.Transaction, "the transaction of the window is as it was");

			SqlRun rolledBack = await window.Workbench.RollbackAsync(Token);

			Assert.AreEqual(SqlRunOutcome.Succeeded, rolledBack.Outcome);

			await explorer.SelectAsync(null);
			await explorer.SelectAsync(ObjectNodeKey.ForRelation(schema, "locked"));
			await Loaded(explorer, Token);

			Assert.AreEqual("locked", explorer.Snapshot.Details.Relation!.Relation.Name, "once the lock is gone the details are read");
		}
		finally
		{
			await DropAsync(window, schema);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task With_the_default_pool_the_list_of_another_schema_is_answered_while_the_details_of_a_relation_wait_for_a_lock()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		string schema = NewSchema();

		try
		{
			await window.SucceedAsync($"create schema {schema}", Token);
			await window.SucceedAsync($"create table {schema}.locked (id int)", Token);

			ObjectExplorer explorer = window.Workbench.Explorer;

			await Ready(explorer, Token);
			await explorer.RefreshAsync();
			await explorer.SetExpandedAsync(ObjectNodeKey.ForSchema(schema), true);
			await Idle(explorer, Token);

			_ = await window.Workbench.BeginAsync(Token);

			await window.SucceedAsync($"lock table {schema}.locked in access exclusive mode", Token);

			Task selecting = explorer.SelectAsync(ObjectNodeKey.ForRelation(schema, "locked"));

			Assert.IsTrue(await WaitForLockWaiterAsync(window.Pg, Token));

			Stopwatch statement = Stopwatch.StartNew();

			await window.SucceedAsync("select 1", Token);
			statement.Stop();

			Stopwatch opening = Stopwatch.StartNew();

			await explorer.SetExpandedAsync(ObjectNodeKey.ForSchema("public"), true);
			opening.Stop();

			Assert.IsFalse(selecting.IsCompleted, "the details still wait for the lock that the window holds");
			Assert.IsLessThan(1_000, statement.ElapsedMilliseconds, "the window is not held up");
			Assert.IsLessThan(1_000, opening.ElapsedMilliseconds, "the window keeps one connection, the details wait on another, and the list of the other schema has the third");

			await selecting;

			Assert.AreEqual(ObjectDetailsState.Failed, explorer.Snapshot.Details.State);
		}
		finally
		{
			await DropAsync(window, schema);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task With_a_pool_of_two_the_other_requests_of_the_explorer_wait_behind_the_details_of_a_relation_that_wait_for_a_lock_and_the_window_does_not()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token, maxConnections: 2);
		string schema = NewSchema();

		try
		{
			await window.SucceedAsync($"create schema {schema}", Token);
			await window.SucceedAsync($"create table {schema}.locked (id int)", Token);

			ObjectExplorer explorer = window.Workbench.Explorer;

			await Ready(explorer, Token);
			await explorer.RefreshAsync();
			await explorer.SetExpandedAsync(ObjectNodeKey.ForSchema(schema), true);
			await Idle(explorer, Token);

			_ = await window.Workbench.BeginAsync(Token);

			await window.SucceedAsync($"lock table {schema}.locked in access exclusive mode", Token);

			Task selecting = explorer.SelectAsync(ObjectNodeKey.ForRelation(schema, "locked"));

			Assert.IsTrue(await WaitForLockWaiterAsync(window.Pg, Token));

			Stopwatch statement = Stopwatch.StartNew();

			await window.SucceedAsync("select 1", Token);
			statement.Stop();

			Stopwatch opening = Stopwatch.StartNew();

			await explorer.SetExpandedAsync(ObjectNodeKey.ForSchema("public"), true);
			opening.Stop();

			Assert.IsLessThan(1_000, statement.ElapsedMilliseconds, "the window is not held up");
			Assert.IsGreaterThan(300, opening.ElapsedMilliseconds, "the list of another schema waited until the connection that the details held was free again");
			Assert.AreEqual(ObjectDetailsState.Failed, explorer.Snapshot.Details.State);

			await selecting;
		}
		finally
		{
			await DropAsync(window, schema);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_that_the_server_ends_empties_the_explorer_and_the_next_connection_brings_back_what_was_open()
	{
		await using Window window = await Window.OpenAsync(writes: false, Token);
		string schema = NewSchema();
		string marker = await window.MarkSessionAsync(Token);

		try
		{
			_ = await window.Pg.RunPsqlAsync($"create schema {schema}", database: PostgreSqlFixture.DatabaseName);
			_ = await window.Pg.RunPsqlAsync($"create table {schema}.kept (id int)", database: PostgreSqlFixture.DatabaseName);

			ObjectExplorer explorer = window.Workbench.Explorer;

			await Ready(explorer, Token);
			await explorer.RefreshAsync();
			await explorer.SetExpandedAsync(ObjectNodeKey.ForSchema(schema), true);
			await explorer.SelectAsync(ObjectNodeKey.ForRelation(schema, "kept"));
			await Loaded(explorer, Token);

			string[] before = Block(explorer.Snapshot, schema);

			await ServerLook.TerminateSessionsAsync(window.Pg, marker);

			SqlRun run = await window.Workbench.RunAsync("select 1", Token);

			Assert.AreEqual(SqlRunOutcome.Failed, run.Outcome);
			Assert.AreEqual(SqlWorkbenchState.Lost, window.Workbench.Snapshot.State);
			Assert.AreEqual(ObjectExplorerState.NotConnected, explorer.Snapshot.State, "a connection that is gone has no objects to show");
			Assert.IsEmpty(explorer.Snapshot.Rows);

			Assert.AreEqual(SqlConnectOutcome.Connected, await window.Workbench.ConnectAsync(cancellationToken: Token));

			await Ready(explorer, Token);
			await Loaded(explorer, Token);
			await Idle(explorer, Token);

			CollectionAssert.AreEqual(before, Block(explorer.Snapshot, schema), "the schema that was open is open again, and what was selected is selected");
			Assert.AreEqual("kept", explorer.Snapshot.Details.Relation!.Relation.Name);
		}
		finally
		{
			await DropAsync(window, schema);
		}
	}

	private static string NewSchema()
		=> "explorer_" + Guid.NewGuid().ToString("N")[..12];

	/// <summary>The explorer has read the schemas.</summary>
	private static Task Ready(ObjectExplorer explorer, CancellationToken cancellationToken)
		=> Until.Async(() => explorer.Snapshot.State is ObjectExplorerState.Ready, "the explorer to read the schemas", cancellationToken);

	/// <summary>The explorer has read the schemas and nothing is being read.</summary>
	private static Task Idle(ObjectExplorer explorer, CancellationToken cancellationToken)
		=> Until.Async(() => explorer.Snapshot is { State: ObjectExplorerState.Ready, IsBusy: false }, "the explorer to be quiet", cancellationToken);

	/// <summary>The details of the selected relation have been read.</summary>
	private static Task Loaded(ObjectExplorer explorer, CancellationToken cancellationToken)
		=> Until.Async(() => explorer.Snapshot.Details.State is ObjectDetailsState.Loaded, "the explorer to read the details", cancellationToken);

	/// <summary>The lines of one schema and what is under it, in the text of <see cref="ExplorerText"/>.</summary>
	private static string[] Block(ObjectExplorerSnapshot snapshot, string schema)
	{
		List<string> lines = [];
		bool inside = false;

		foreach (ObjectExplorerRow row in snapshot.Rows)
		{
			if (row.Depth is 0)
				inside = row.Schema?.Name == schema;

			if (inside)
				lines.Add(ExplorerText.Line(row));
		}

		return [.. lines];
	}

	/// <summary>Waits until the server shows a connection of the application that waits for a lock.</summary>
	private static async Task<bool> WaitForLockWaiterAsync(PostgreSqlFixture pg, CancellationToken cancellationToken)
	{
		Stopwatch stopwatch = Stopwatch.StartNew();

		while (stopwatch.Elapsed < TimeSpan.FromSeconds(20))
		{
			string output = await pg.RunPsqlAsync("select count(*) from pg_stat_activity where application_name = 'FilenQ' and wait_event_type = 'Lock'");

			if (int.Parse(output.Trim(), CultureInfo.InvariantCulture) > 0)
				return true;

			await Task.Delay(50, cancellationToken);
		}

		return false;
	}

	/// <summary>Closes the window first, so that a lock that its transaction holds does not hold up the drop, and then drops what the test created.</summary>
	private static async Task DropAsync(Window window, string schema)
	{
		await window.DisposeAsync();

		_ = await window.Pg.RunPsqlAsync($"drop schema if exists {schema} cascade", database: PostgreSqlFixture.DatabaseName);
	}

	/// <summary>A window with a real connection to the shared server and the means to look at the server from outside.</summary>
	private sealed class Window : IAsyncDisposable
	{
		private readonly AuthorityFile _authority;
		private int _disposed;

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

		public static async Task<Window> OpenAsync(bool writes, CancellationToken cancellationToken, int? maxConnections = null)
		{
			PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
			AuthorityFile authority = new(pg.Pki.RootCertificatePem);
			DbHarness harness = new();
			(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path, withSavedPassword: true);

			await harness.CountingSecrets.SaveAsync(TestDatabases.PasswordOf(profile, endpoint), pg.AppPassword, cancellationToken);

			SqlWorkbenchOptions? options = maxConnections is { } connections ? new SqlWorkbenchOptions { MaxConnections = connections } : null;
			SqlWorkbench workbench = new(harness.Connector, profile, endpoint, options, harness.Logger);
			SqlWriteConsent? consent = null;

			if (writes)
				Assert.IsTrue(SqlWritePolicy.TryConsent(profile, null, out consent));

			Assert.AreEqual(SqlConnectOutcome.Connected, await workbench.ConnectAsync(consent, cancellationToken));

			return new Window(pg, authority, harness, workbench);
		}

		/// <summary>Gives the session a name that only this test uses, so that the server can be asked about this session and no other.</summary>
		public async Task<string> MarkSessionAsync(CancellationToken cancellationToken)
		{
			string marker = "explorer-" + Guid.NewGuid().ToString("N");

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
			if (Interlocked.Exchange(ref _disposed, 1) is 1)
				return;

			await Workbench.DisposeAsync();
			_authority.Dispose();
		}
	}
}
