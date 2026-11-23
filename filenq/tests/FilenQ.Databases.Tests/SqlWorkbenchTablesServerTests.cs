// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Globalization;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Sql.PostgreSql;
using FilenQ.TestSupport;

namespace FilenQ.Databases.Tests;

/// <summary>
/// The table viewer of a SQL window against a real PostgreSQL server with TLS: what the fake readers of <see cref="SqlWorkbenchTablesTests"/> say the viewer does beside a window is what
/// it does beside a session with a transaction and locks. Every effect is checked from outside with <c>psql</c> (see <see cref="ServerLook"/>).
/// </summary>
[TestClass]
public sealed class SqlWorkbenchTablesServerTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_viewer_pages_through_a_real_table_in_the_order_of_its_key_on_connections_of_its_own()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		string schema = NewSchema();
		string marker = await window.MarkSessionAsync(Token);

		try
		{
			await window.SucceedAsync($"create schema {schema}", Token);
			await window.SucceedAsync($"create table {schema}.items (id int primary key, label text)", Token);
			await window.SucceedAsync($"insert into {schema}.items select g, 'item ' || g from generate_series(25, 1, -1) g", Token);

			TableViewer tables = window.Workbench.Tables;

			await tables.SetPageSizeAsync(7);
			await tables.OpenAsync(schema, "items");

			TableViewerSnapshot first = tables.Snapshot;

			Assert.AreEqual(TableViewerState.Ready, first.State, first.Failure?.Message);
			Assert.AreEqual("1,2,3,4,5,6,7", Pages.Ids(first.Page), "rows that were inserted from 25 down to 1 come back in the order of the key, as many as the page size says");
			Assert.AreEqual(PostgreSqlPageOrder.PrimaryKey, first.Page!.Order);
			CollectionAssert.AreEqual(new[] { "id" }, first.Page.OrderColumns.ToArray());
			Assert.IsTrue(first.CanGoForward);
			Assert.AreEqual("item 1", first.Page.Result.Rows[0][1].Text);

			await tables.NextAsync();

			Assert.AreEqual("8,9,10,11,12,13,14", Pages.Ids(tables.Snapshot.Page));

			await tables.NextAsync();

			Assert.AreEqual("15,16,17,18,19,20,21", Pages.Ids(tables.Snapshot.Page));

			await tables.NextAsync();

			Assert.AreEqual("22,23,24,25", Pages.Ids(tables.Snapshot.Page));
			Assert.IsFalse(tables.Snapshot.CanGoForward, "the last page");

			await tables.PreviousAsync();

			Assert.AreEqual("15,16,17,18,19,20,21", Pages.Ids(tables.Snapshot.Page));

			await tables.FirstAsync();

			Assert.AreEqual("1,2,3,4,5,6,7", Pages.Ids(tables.Snapshot.Page));

			// The window's own session ran nothing of this: the last thing it did is the last statement that was typed, and it is in no transaction.
			string lastQuery = (await window.Pg.RunPsqlAsync($"select query from pg_stat_activity where application_name = '{marker}'")).Trim();

			Assert.StartsWith("insert into", lastQuery, StringComparison.Ordinal);
			Assert.AreEqual(PostgreSqlTransactionState.Idle, window.Workbench.Snapshot.Transaction);
			Assert.AreEqual(1, await ServerLook.CountSessionsAsync(window.Pg, marker, "idle"));
			Assert.DoesNotContain(schema, window.Harness.Logger.AllText, StringComparison.Ordinal, "what was read is not logged");
			Assert.DoesNotContain("item 1", window.Harness.Logger.AllText, StringComparison.Ordinal, "no value is logged");
		}
		finally
		{
			await DropAsync(window, schema);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_viewer_does_not_disturb_a_transaction_and_does_not_see_rows_that_are_not_committed()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		string schema = NewSchema();
		string marker = await window.MarkSessionAsync(Token);

		try
		{
			await window.SucceedAsync($"create schema {schema}", Token);
			await window.SucceedAsync($"create table {schema}.items (id int primary key)", Token);
			await window.SucceedAsync($"insert into {schema}.items select g from generate_series(1, 5) g", Token);

			TableViewer tables = window.Workbench.Tables;

			await tables.OpenAsync(schema, "items");

			Assert.AreEqual("1,2,3,4,5", Pages.Ids(tables.Snapshot.Page));

			SqlRun begun = await window.Workbench.BeginAsync(Token);

			Assert.AreEqual(SqlRunOutcome.Succeeded, begun.Outcome);

			await window.SucceedAsync($"insert into {schema}.items values (6)", Token);
			await tables.RefreshAsync();

			Assert.AreEqual("1,2,3,4,5", Pages.Ids(tables.Snapshot.Page), "the row of the transaction is not committed, and the viewer reads like any other session");
			Assert.AreEqual(PostgreSqlTransactionState.InTransaction, window.Workbench.Snapshot.Transaction);
			Assert.AreEqual(1, await ServerLook.CountSessionsAsync(window.Pg, marker, "idle in transaction"), "the session of the window waits in its transaction, undisturbed");

			SqlRun committed = await window.Workbench.CommitAsync(Token);

			Assert.AreEqual(SqlRunOutcome.Succeeded, committed.Outcome);

			await tables.RefreshAsync();

			Assert.AreEqual("1,2,3,4,5,6", Pages.Ids(tables.Snapshot.Page), "after the commit a refresh shows it");
		}
		finally
		{
			await DropAsync(window, schema);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_lock_that_the_window_holds_on_the_table_is_told_within_seconds_and_does_not_hold_up_the_window()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		string schema = NewSchema();

		try
		{
			await window.SucceedAsync($"create schema {schema}", Token);
			await window.SucceedAsync($"create table {schema}.locked (id int primary key)", Token);
			await window.SucceedAsync($"insert into {schema}.locked values (1), (2)", Token);

			TableViewer tables = window.Workbench.Tables;

			_ = await window.Workbench.BeginAsync(Token);

			await window.SucceedAsync($"lock table {schema}.locked in access exclusive mode", Token);

			Stopwatch waited = Stopwatch.StartNew();
			Task opening = tables.OpenAsync(schema, "locked");

			Assert.AreEqual(TableViewerState.Loading, tables.Snapshot.State);
			Assert.IsTrue(tables.Snapshot.IsBusy);
			Assert.IsTrue(await WaitForLockWaiterAsync(window.Pg, Token), "the server never showed the request of the viewer waiting for the lock");

			SqlRun other = await window.SucceedAsync("select 1", Token);

			Assert.AreEqual(SqlRunOutcome.Succeeded, other.Outcome);
			Assert.AreEqual(SqlWorkbenchState.Ready, window.Workbench.Snapshot.State, "the window goes on while the viewer waits on the lock that the window holds");
			Assert.AreEqual(TableViewerState.Loading, tables.Snapshot.State, "and the viewer is still waiting: the lock is not given up for it");

			await opening;
			waited.Stop();

			TableViewerSnapshot failed = tables.Snapshot;

			Assert.AreEqual(TableViewerState.Failed, failed.State);
			Assert.Contains("Another session holds a lock on this relation", failed.Failure!.Message, StringComparison.Ordinal);
			Assert.IsLessThan(15_000, waited.ElapsedMilliseconds, "the wait is bounded by the lock timeout of the request, not by the lock");
			Assert.AreEqual(PostgreSqlTransactionState.InTransaction, window.Workbench.Snapshot.Transaction, "the transaction of the window is as it was");

			SqlRun rolledBack = await window.Workbench.RollbackAsync(Token);

			Assert.AreEqual(SqlRunOutcome.Succeeded, rolledBack.Outcome);

			await tables.RefreshAsync();

			Assert.AreEqual(TableViewerState.Ready, tables.Snapshot.State, "once the lock is gone the page is read");
			Assert.AreEqual("1,2", Pages.Ids(tables.Snapshot.Page));
		}
		finally
		{
			await DropAsync(window, schema);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Closing_the_table_stops_a_read_that_waits_for_a_lock_at_the_server_at_once_instead_of_leaving_it_to_the_lock_timeout()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		string schema = NewSchema();

		try
		{
			await window.SucceedAsync($"create schema {schema}", Token);
			await window.SucceedAsync($"create table {schema}.locked (id int primary key)", Token);
			await window.SucceedAsync($"insert into {schema}.locked values (1), (2)", Token);

			TableViewer tables = window.Workbench.Tables;

			_ = await window.Workbench.BeginAsync(Token);

			await window.SucceedAsync($"lock table {schema}.locked in access exclusive mode", Token);

			Task opening = tables.OpenAsync(schema, "locked");

			Assert.IsTrue(await WaitForLockWaiterAsync(window.Pg, Token), "the server never showed the request of the viewer waiting for the lock");

			Stopwatch stopped = Stopwatch.StartNew();

			tables.Close();

			await opening.WaitAsync(TimeSpan.FromSeconds(5), Token);
			stopped.Stop();

			Assert.AreEqual(TableViewerState.Closed, tables.Snapshot.State);
			Assert.IsLessThan(5_000, stopped.ElapsedMilliseconds, "the request ended");
			Assert.IsTrue(await WaitForLockWaiterAsync(window.Pg, Token, expectWaiter: false), "the server shows no request of the application waiting for the lock any more");
			Assert.AreEqual(PostgreSqlTransactionState.InTransaction, window.Workbench.Snapshot.Transaction, "the transaction of the window is as it was");
			Assert.IsFalse(window.Harness.Logger.Entries.Any(static entry => entry.EventId is 520), "stopping a request is not a failure");

			// The request has a lock timeout of its own (two seconds), which would end it as a failure. That it ended as a request that was stopped says that the stop reached the server.
			Assert.Contains("The table viewer read a page: Canceled, result used: False", window.Harness.Logger.AllText, StringComparison.Ordinal);
			Assert.DoesNotContain("The table viewer read a page: Failed", window.Harness.Logger.AllText, StringComparison.Ordinal);
		}
		finally
		{
			await DropAsync(window, schema);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_table_that_the_login_may_not_read_is_told_in_the_words_of_the_server()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		string schema = NewSchema();

		try
		{
			await window.SucceedAsync($"create schema {schema}", Token);
			await window.SucceedAsync($"create table {schema}.secret (id int)", Token);
			await window.SucceedAsync($"revoke all on {schema}.secret from {PostgreSqlFixture.AppUser}", Token);

			TableViewer tables = window.Workbench.Tables;

			await tables.OpenAsync(schema, "secret");

			TableViewerSnapshot failed = tables.Snapshot;

			Assert.AreEqual(TableViewerState.Failed, failed.State);
			Assert.AreEqual("The database rejected the request", failed.Failure!.Title);
			Assert.Contains("permission denied for table secret", failed.Failure.Message, StringComparison.Ordinal);
			Assert.Contains("(SQLSTATE 42501)", failed.Failure.Message, StringComparison.Ordinal);
			Assert.IsFalse(tables.Snapshot.IsBusy);

			await window.SucceedAsync($"grant select on {schema}.secret to {PostgreSqlFixture.AppUser}", Token);
			await tables.RefreshAsync();

			Assert.AreEqual(TableViewerState.Ready, tables.Snapshot.State, "once the person may read it, a refresh shows it");
			Assert.IsEmpty(tables.Snapshot.Page!.Result.Rows);
			Assert.IsFalse(tables.Snapshot.Page.HasMore);
		}
		finally
		{
			await DropAsync(window, schema);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_table_that_is_dropped_while_it_is_open_is_missing_and_one_that_has_no_key_says_it_has_no_order()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		string schema = NewSchema();

		try
		{
			await window.SucceedAsync($"create schema {schema}", Token);
			await window.SucceedAsync($"create table {schema}.heap (n int)", Token);
			await window.SucceedAsync($"insert into {schema}.heap values (3), (1), (2)", Token);

			TableViewer tables = window.Workbench.Tables;

			await tables.OpenAsync(schema, "heap");

			Assert.AreEqual(TableViewerState.Ready, tables.Snapshot.State);
			Assert.AreEqual(PostgreSqlPageOrder.None, tables.Snapshot.Page!.Order, "no key: the rows come in the order of the file, and the page says so");
			CollectionAssert.AreEquivalent(new[] { "1", "2", "3" }, tables.Snapshot.Page.Result.Rows.Select(static row => row[0].Text).ToArray());

			await window.SucceedAsync($"drop table {schema}.heap", Token);
			await tables.RefreshAsync();

			Assert.AreEqual(TableViewerState.Missing, tables.Snapshot.State);
			Assert.IsNull(tables.Snapshot.Page);
			Assert.IsNull(tables.Snapshot.Failure);

			await window.SucceedAsync($"create table {schema}.heap (n int)", Token);
			await tables.RefreshAsync();

			Assert.AreEqual(TableViewerState.Ready, tables.Snapshot.State, "a table of the same name is the table that is open");
			Assert.IsEmpty(tables.Snapshot.Page!.Result.Rows);
		}
		finally
		{
			await DropAsync(window, schema);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Pages_of_very_wide_rows_are_cut_by_the_budget_and_walking_them_covers_every_row_once()
	{
		await using Window window = await Window.OpenAsync(writes: true, Token);
		string schema = NewSchema();

		try
		{
			string columns = string.Join(", ", Enumerable.Range(1, 25).Select(static index => $"repeat('x', 5000) as c{index}"));

			await window.SucceedAsync($"create schema {schema}", Token);
			await window.SucceedAsync($"create view {schema}.wide as select g as id, {columns} from generate_series(1, 90) g", Token);

			TableViewer tables = window.Workbench.Tables;

			await tables.SetPageSizeAsync(PostgreSqlTablePageLimits.MaxPageSize);
			await tables.OpenAsync(schema, "wide");

			List<int> ids = [];
			int pages = 0;

			while (true)
			{
				TableViewerSnapshot snapshot = tables.Snapshot;

				Assert.AreEqual(TableViewerState.Ready, snapshot.State, snapshot.Failure?.Message);
				Assert.IsLessThan(PostgreSqlTablePageLimits.MaxPageSize, snapshot.Page!.Result.Rows.Count, "a page is cut by the budget of characters long before the thousand rows that were asked for");

				ids.AddRange(snapshot.Page.Result.Rows.Select(static row => int.Parse(row[0].Text!, CultureInfo.InvariantCulture)));
				pages++;

				if (!snapshot.CanGoForward)
					break;

				Assert.AreEqual(ids.Count, snapshot.Page.NextOffset);

				await tables.NextAsync();
			}

			Assert.IsGreaterThan(1, pages, "ninety rows of this width do not fit in one page");
			CollectionAssert.AreEqual(Enumerable.Range(1, 90).ToArray(), ids.ToArray(), "every row was shown once, in order, with none lost between pages");
		}
		finally
		{
			await DropAsync(window, schema);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_that_the_server_ends_empties_the_viewer_and_the_next_connection_reads_the_same_page_again()
	{
		await using Window window = await Window.OpenAsync(writes: false, Token);
		string schema = NewSchema();
		string marker = await window.MarkSessionAsync(Token);

		try
		{
			// The window is read-only, so the application role makes the table from outside, and owns it.
			_ = await window.Pg.RunPsqlAsync($"create schema {schema}", user: PostgreSqlFixture.AppUser, database: PostgreSqlFixture.DatabaseName);
			_ = await window.Pg.RunPsqlAsync($"create table {schema}.kept (id int primary key)", user: PostgreSqlFixture.AppUser, database: PostgreSqlFixture.DatabaseName);
			_ = await window.Pg.RunPsqlAsync($"insert into {schema}.kept select g from generate_series(1, 30) g", user: PostgreSqlFixture.AppUser, database: PostgreSqlFixture.DatabaseName);

			TableViewer tables = window.Workbench.Tables;

			await tables.SetPageSizeAsync(10);
			await tables.OpenAsync(schema, "kept");
			await tables.NextAsync();

			Assert.AreEqual("11,12,13,14,15,16,17,18,19,20", Pages.Ids(tables.Snapshot.Page));

			await ServerLook.TerminateSessionsAsync(window.Pg, marker);

			SqlRun run = await window.Workbench.RunAsync("select 1", Token);

			Assert.AreEqual(SqlRunOutcome.Failed, run.Outcome);
			Assert.AreEqual(SqlWorkbenchState.Lost, window.Workbench.Snapshot.State);
			Assert.AreEqual(TableViewerState.NotConnected, tables.Snapshot.State, "a connection that is gone has no rows to show");
			Assert.IsNull(tables.Snapshot.Page);

			Assert.AreEqual(SqlConnectOutcome.Connected, await window.Workbench.ConnectAsync(cancellationToken: Token));

			await Until.Async(() => tables.Snapshot is { State: TableViewerState.Ready, IsBusy: false }, "the viewer to read the page again", Token);

			Assert.AreEqual("11,12,13,14,15,16,17,18,19,20", Pages.Ids(tables.Snapshot.Page), "the same page is on show again");

			await tables.PreviousAsync();

			Assert.AreEqual("1,2,3,4,5,6,7,8,9,10", Pages.Ids(tables.Snapshot.Page), "and the way back was kept");
		}
		finally
		{
			await DropAsync(window, schema);
		}
	}

	private static string NewSchema()
		=> "tables_" + Guid.NewGuid().ToString("N")[..12];

	/// <summary>Waits until the server shows a connection of the application that waits for a lock, or, with <paramref name="expectWaiter"/> false, until it shows none.</summary>
	/// <returns>Whether the server showed what was waited for.</returns>
	private static async Task<bool> WaitForLockWaiterAsync(PostgreSqlFixture pg, CancellationToken cancellationToken, bool expectWaiter = true)
	{
		Stopwatch stopwatch = Stopwatch.StartNew();

		while (stopwatch.Elapsed < TimeSpan.FromSeconds(20))
		{
			string output = await pg.RunPsqlAsync("select count(*) from pg_stat_activity where application_name = 'FilenQ' and wait_event_type = 'Lock'");

			if ((int.Parse(output.Trim(), CultureInfo.InvariantCulture) > 0) == expectWaiter)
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
			string marker = "tables-" + Guid.NewGuid().ToString("N");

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
