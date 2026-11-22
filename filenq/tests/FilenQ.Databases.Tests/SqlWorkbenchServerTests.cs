// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Globalization;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Sql.PostgreSql;
using FilenQ.TestSupport;

namespace FilenQ.Databases.Tests;

/// <summary>
/// The logic of a SQL window against a real PostgreSQL server with TLS, directly and through an SSH server: what the fake connections of <see cref="SqlWorkbenchTests"/> say a
/// server does is what a server does. Every statement that must have run on the server is checked from outside, with <c>psql</c>.
/// </summary>
[TestClass]
public sealed class SqlWorkbenchServerTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_window_connects_runs_a_statement_with_every_kind_of_cell_and_closes_the_connection_when_it_is_disposed()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path, environment: HostEnvironment.Test, withSavedPassword: true);
		await harness.CountingSecrets.SaveAsync(TestDatabases.PasswordOf(profile, endpoint), pg.AppPassword, Token);
		SqlWorkbench workbench = new(harness.Connector, profile, endpoint, logger: harness.Logger);
		List<SqlWorkbenchState> states = [];

		workbench.Changed += (_, e) => states.Add(e.Snapshot.State);

		long mark = pg.LogMark;

		Assert.AreEqual(SqlConnectOutcome.Connected, await workbench.ConnectAsync(cancellationToken: Token));

		SqlWorkbenchSnapshot ready = workbench.Snapshot;

		Assert.AreEqual(SqlWorkbenchState.Ready, ready.State);
		Assert.AreEqual(new DatabaseTarget(TestDatabases.ProfileName, "app", HostEnvironment.Test, "127.0.0.1", pg.Port, PostgreSqlFixture.DatabaseName, PostgreSqlFixture.AppUser, null), ready.Target);
		Assert.IsNotNull(ready.Server?.TlsProtocol, "the connection is encrypted and the window can say so");
		Assert.IsFalse(ready.AllowsWrites);
		Assert.AreEqual(0, harness.Interaction.Questions, "the saved password was used");

		SqlRun run = await workbench.RunAsync("select 6 * 7 as answer, null::text as nothing, 'a' || chr(10) || 'b' as lines, 'NULL' as the_word", Token);

		Assert.AreEqual(SqlRunOutcome.Succeeded, run.Outcome);
		Assert.AreEqual(1, run.Number);

		QueryResultSet set = run.Result!.ResultSets.Single();
		IReadOnlyList<QueryCell> row = set.Rows.Single();

		CollectionAssert.AreEqual(new[] { "answer", "nothing", "lines", "the_word" }, set.Columns.Select(static column => column.Name).ToArray());
		Assert.AreEqual("42", row[0].Text);
		Assert.IsNull(row[1].Text);
		Assert.AreEqual("a\nb", row[2].Text);
		Assert.AreEqual(new SqlCellView("NULL", SqlCellKind.Null, false), SqlCellText.Preview(row[1]));
		Assert.AreEqual(new SqlCellView("a\\nb", SqlCellKind.Value, false), SqlCellText.Preview(row[2]), "a line break in a value does not make the row taller");
		Assert.AreEqual(new SqlCellView("NULL", SqlCellKind.Value, false), SqlCellText.Preview(row[3]), "the text NULL is not a NULL");
		Assert.AreEqual(SqlResultNote.None, SqlResultNotes.For(run.Result, 0, allowsWrites: false));
		Assert.AreEqual("42\t\t\"a\nb\"\tNULL", SqlResultExport.ToTabSeparated(set, [0], includeHeader: false));

		await workbench.DisposeAsync();

		Assert.IsTrue(await pg.WaitForLogAsync("disconnection:", mark, TimeSpan.FromSeconds(10)), "the server did not see the connection close. Log:" + Environment.NewLine + pg.ReadLogSince(mark));
		CollectionAssert.AreEqual(new[] { SqlWorkbenchState.Connecting, SqlWorkbenchState.Ready, SqlWorkbenchState.Running, SqlWorkbenchState.Ready }, states.ToArray());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_window_is_read_only_until_the_person_agrees_and_the_agreement_belongs_to_one_connection()
	{
		string table = "workbench_writes_" + Guid.NewGuid().ToString("N");
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path, withSavedPassword: true);
		await harness.CountingSecrets.SaveAsync(TestDatabases.PasswordOf(profile, endpoint), pg.AppPassword, Token);
		await using SqlWorkbench workbench = new(harness.Connector, profile, endpoint, logger: harness.Logger);

		Assert.AreEqual(SqlConnectOutcome.Connected, await workbench.ConnectAsync(cancellationToken: Token));

		SqlRun refused = await workbench.RunAsync($"create table {table} (id int)", Token);

		Assert.AreEqual(SqlRunOutcome.Failed, refused.Outcome);
		Assert.AreEqual("The database rejected the statement", refused.Failure?.Title);
		Assert.Contains("SQLSTATE 25006", refused.Failure!.Message, StringComparison.Ordinal, "the server's own word: read_only_sql_transaction");
		Assert.AreEqual(SqlWorkbenchState.Ready, workbench.Snapshot.State, "a statement that the server rejects does not end the connection");

		Assert.AreEqual(SqlWriteQuestionKind.Confirm, SqlWritePolicy.Question(profile).Kind);
		Assert.IsTrue(SqlWritePolicy.TryConsent(profile, null, out SqlWriteConsent? consent));
		Assert.AreEqual(SqlConnectOutcome.Connected, await workbench.ConnectAsync(consent, Token));
		Assert.IsTrue(workbench.Snapshot.AllowsWrites);

		Assert.AreEqual(SqlRunOutcome.Succeeded, (await workbench.RunAsync($"create table {table} (id int)", Token)).Outcome);

		SqlRun inserted = await workbench.RunAsync($"insert into {table} values (1), (2), (3)", Token);

		Assert.AreEqual(SqlRunOutcome.Succeeded, inserted.Outcome);
		Assert.AreEqual(3L, inserted.Result!.RowsAffected);
		Assert.IsEmpty(inserted.Result.ResultSets);
		Assert.AreEqual(SqlResultNote.NoRowsReturned, SqlResultNotes.For(inserted.Result, 0, allowsWrites: true));
		Assert.AreEqual("3", await CountAsync(pg, table), "seen from outside the window: the rows are there");

		Assert.AreEqual(SqlConnectOutcome.Connected, await workbench.ConnectAsync(cancellationToken: Token));
		Assert.IsFalse(workbench.Snapshot.AllowsWrites, "the agreement was for the connection that was replaced");

		SqlRun again = await workbench.RunAsync($"insert into {table} values (4)", Token);

		Assert.AreEqual(SqlRunOutcome.Failed, again.Outcome);
		Assert.Contains("SQLSTATE 25006", again.Failure!.Message, StringComparison.Ordinal);
		Assert.AreEqual("3", await CountAsync(pg, table));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_production_host_gives_the_consent_only_for_its_name_and_the_consent_it_gives_makes_a_connection_that_changes_data()
	{
		string table = "workbench_production_" + Guid.NewGuid().ToString("N");
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path, environment: HostEnvironment.Production, withSavedPassword: true);
		await harness.CountingSecrets.SaveAsync(TestDatabases.PasswordOf(profile, endpoint), pg.AppPassword, Token);
		await using SqlWorkbench workbench = new(harness.Connector, profile, endpoint, logger: harness.Logger);

		Assert.AreEqual(HostEnvironment.Production, workbench.Environment);
		Assert.AreEqual(SqlWriteQuestionKind.TypeName, SqlWritePolicy.Question(profile).Kind);
		Assert.IsFalse(SqlWritePolicy.TryConsent(profile, "yes", out _));
		Assert.IsFalse(SqlWritePolicy.TryConsent(profile, TestDatabases.ProfileName.ToUpperInvariant(), out _));
		Assert.IsTrue(SqlWritePolicy.TryConsent(profile, TestDatabases.ProfileName, out SqlWriteConsent? consent));

		Assert.AreEqual(SqlConnectOutcome.Connected, await workbench.ConnectAsync(consent, Token));
		Assert.AreEqual(HostEnvironment.Production, workbench.Snapshot.Target?.Environment, "the window can show that it is production");
		Assert.AreEqual(SqlRunOutcome.Succeeded, (await workbench.RunAsync($"create table {table} (id int); insert into {table} values (1)", Token)).Outcome);
		Assert.AreEqual("1", await CountAsync(pg, table));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_statement_that_runs_long_is_stopped_on_the_server_when_the_person_cancels_and_the_next_statement_runs_at_once()
	{
		const string Fragment = "pg_sleep(61.7)";

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path, withSavedPassword: true);
		await harness.CountingSecrets.SaveAsync(TestDatabases.PasswordOf(profile, endpoint), pg.AppPassword, Token);
		await using SqlWorkbench workbench = new(harness.Connector, profile, endpoint, logger: harness.Logger);

		Assert.AreEqual(SqlConnectOutcome.Connected, await workbench.ConnectAsync(cancellationToken: Token));

		Task<SqlRun> running = workbench.RunAsync($"select {Fragment}", Token);

		Assert.IsTrue(await WaitForActivityAsync(pg, Fragment, active: true), "the statement never started on the server, so stopping it proves nothing");
		Assert.AreEqual(SqlWorkbenchState.Running, workbench.Snapshot.State);

		Stopwatch stopwatch = Stopwatch.StartNew();

		workbench.Cancel();

		SqlRun run = await running.WaitAsync(TimeSpan.FromSeconds(30), Token);

		Assert.AreEqual(SqlRunOutcome.Canceled, run.Outcome);
		Assert.IsLessThan(30_000L, stopwatch.ElapsedMilliseconds, "the server did not wait for the statement to finish");
		Assert.IsTrue(await WaitForActivityAsync(pg, Fragment, active: false), "the statement still runs on the server after the person stopped it");
		Assert.AreEqual(SqlWorkbenchState.Ready, workbench.Snapshot.State);

		SqlRun next = await workbench.RunAsync("select 1", Token);

		Assert.AreEqual(SqlRunOutcome.Succeeded, next.Outcome, "the connection is usable after the stop");
		Assert.AreEqual("1", next.Result!.ResultSets.Single().Rows.Single().Single().Text);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_window_that_is_disposed_while_a_statement_runs_stops_it_on_the_server()
	{
		const string Fragment = "pg_sleep(62.9)";

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path, withSavedPassword: true);
		await harness.CountingSecrets.SaveAsync(TestDatabases.PasswordOf(profile, endpoint), pg.AppPassword, Token);
		SqlWorkbench workbench = new(harness.Connector, profile, endpoint, logger: harness.Logger);

		Assert.AreEqual(SqlConnectOutcome.Connected, await workbench.ConnectAsync(cancellationToken: Token));

		Task<SqlRun> running = workbench.RunAsync($"select {Fragment}", Token);

		Assert.IsTrue(await WaitForActivityAsync(pg, Fragment, active: true), "the statement never started on the server");

		await workbench.DisposeAsync();

		SqlRun run = await running.WaitAsync(TimeSpan.FromSeconds(30), Token);

		Assert.AreEqual(SqlRunOutcome.Canceled, run.Outcome);
		Assert.IsTrue(await WaitForActivityAsync(pg, Fragment, active: false), "the statement still runs on the server after the window was closed");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_statement_that_the_server_rejects_is_reported_in_its_own_words_and_the_next_one_runs()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path, withSavedPassword: true);
		await harness.CountingSecrets.SaveAsync(TestDatabases.PasswordOf(profile, endpoint), pg.AppPassword, Token);
		await using SqlWorkbench workbench = new(harness.Connector, profile, endpoint, logger: harness.Logger);

		Assert.AreEqual(SqlConnectOutcome.Connected, await workbench.ConnectAsync(cancellationToken: Token));

		SqlRun bad = await workbench.RunAsync("selct 1", Token);

		Assert.AreEqual(SqlRunOutcome.Failed, bad.Outcome);
		Assert.AreEqual("The database rejected the statement", bad.Failure?.Title);
		Assert.Contains("syntax error", bad.Failure!.Message, StringComparison.Ordinal);
		Assert.Contains("SQLSTATE 42601", bad.Failure.Message, StringComparison.Ordinal);
		Assert.AreEqual(SqlWorkbenchState.Ready, workbench.Snapshot.State);

		SqlRun good = await workbench.RunAsync("select 2", Token);

		Assert.AreEqual(SqlRunOutcome.Succeeded, good.Outcome);
		Assert.AreEqual(2, good.Number);
		Assert.AreEqual(good, workbench.Snapshot.LastRun);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Several_statements_in_one_request_come_back_as_several_result_sets_in_order()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path, withSavedPassword: true);
		await harness.CountingSecrets.SaveAsync(TestDatabases.PasswordOf(profile, endpoint), pg.AppPassword, Token);
		await using SqlWorkbench workbench = new(harness.Connector, profile, endpoint, logger: harness.Logger);

		Assert.AreEqual(SqlConnectOutcome.Connected, await workbench.ConnectAsync(cancellationToken: Token));

		SqlRun run = await workbench.RunAsync("select 1 as first; select 'two' as second, 3 as third", Token);

		Assert.AreEqual(SqlRunOutcome.Succeeded, run.Outcome);
		Assert.HasCount(2, run.Result!.ResultSets);
		CollectionAssert.AreEqual(new[] { "first" }, run.Result.ResultSets[0].Columns.Select(static column => column.Name).ToArray());
		CollectionAssert.AreEqual(new[] { "second", "third" }, run.Result.ResultSets[1].Columns.Select(static column => column.Name).ToArray());
		Assert.AreEqual(SqlResultNote.None, SqlResultNotes.For(run.Result, 1, allowsWrites: false));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_result_that_is_larger_than_the_limits_is_cut_and_noted_and_for_a_connection_that_changes_data_the_note_says_what_the_stop_means()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path, withSavedPassword: true);
		await harness.CountingSecrets.SaveAsync(TestDatabases.PasswordOf(profile, endpoint), pg.AppPassword, Token);
		SqlWorkbenchOptions options = new() { Limits = new QueryLimits { MaxRows = 50, CommandTimeout = TimeSpan.FromMinutes(1) } };
		await using SqlWorkbench workbench = new(harness.Connector, profile, endpoint, options, harness.Logger);

		Assert.AreEqual(SqlConnectOutcome.Connected, await workbench.ConnectAsync(cancellationToken: Token));

		SqlRun run = await workbench.RunAsync("select g, repeat('x', 5000) as wide from generate_series(1, 100000) as g", Token);

		Assert.AreEqual(SqlRunOutcome.Succeeded, run.Outcome);

		QueryResultSet set = run.Result!.ResultSets.Single();

		Assert.HasCount(50, set.Rows);
		Assert.IsTrue(set.RowsTruncated);
		Assert.IsTrue(set.HasTruncatedCells, "the 5000 characters of the column are cut at the limit of a cell");
		Assert.AreEqual(SqlResultNote.RowsCut | SqlResultNote.ValuesCut, SqlResultNotes.For(run.Result, 0, allowsWrites: false));
		Assert.IsTrue(SqlCellText.Preview(set.Rows[0][1]).IsCut);
		Assert.AreEqual(SqlWorkbenchState.Ready, workbench.Snapshot.State);

		Assert.IsTrue(SqlWritePolicy.TryConsent(profile, null, out SqlWriteConsent? consent));
		Assert.AreEqual(SqlConnectOutcome.Connected, await workbench.ConnectAsync(consent, Token));

		SqlRun writable = await workbench.RunAsync("select g from generate_series(1, 100000) as g", Token);

		Assert.AreEqual(SqlResultNote.RowsCut | SqlResultNote.StoppedAfterLimitWhileWritable, SqlResultNotes.For(writable.Result!, 0, allowsWrites: true));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_password_that_the_server_refuses_three_times_is_a_failed_connection_and_the_next_try_with_the_right_one_works()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path);
		await using SqlWorkbench workbench = new(harness.Connector, profile, endpoint, logger: harness.Logger);

		harness.Interaction.Answer("Synthetic-Wrong-1", "Synthetic-Wrong-2", "Synthetic-Wrong-3");

		Assert.AreEqual(SqlConnectOutcome.Failed, await workbench.ConnectAsync(cancellationToken: Token));
		Assert.AreEqual(SqlWorkbenchState.Disconnected, workbench.Snapshot.State);
		Assert.AreEqual("The server refused the login", workbench.Snapshot.ConnectionFailure?.Title);
		Assert.HasCount(3, harness.Interaction.Prompts);

		harness.Interaction.Answer(pg.AppPassword);

		Assert.AreEqual(SqlConnectOutcome.Connected, await workbench.ConnectAsync(cancellationToken: Token));
		Assert.IsNull(workbench.Snapshot.ConnectionFailure);
		Assert.AreEqual(SqlRunOutcome.Succeeded, (await workbench.RunAsync("select 1", Token)).Outcome);
		Assert.DoesNotContain("Synthetic-Wrong", harness.Logger.AllText, StringComparison.Ordinal);
		Assert.DoesNotContain(pg.AppPassword, harness.Logger.AllText, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_person_who_declines_the_password_cancels_the_connection_without_an_error_and_can_connect_again()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path);
		await using SqlWorkbench workbench = new(harness.Connector, profile, endpoint, logger: harness.Logger);

		harness.Interaction.Answer((string?)null);

		Assert.AreEqual(SqlConnectOutcome.Canceled, await workbench.ConnectAsync(cancellationToken: Token));
		Assert.AreEqual(SqlWorkbenchState.Disconnected, workbench.Snapshot.State);
		Assert.IsNull(workbench.Snapshot.ConnectionFailure, "declining is no failure: the person knows what they did");
		Assert.IsTrue(workbench.Snapshot.CanConnect);

		harness.Interaction.Answer(pg.AppPassword);

		Assert.AreEqual(SqlConnectOutcome.Connected, await workbench.ConnectAsync(cancellationToken: Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Cancel_while_the_password_is_asked_for_ends_the_connection_without_an_error()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path);
		await using SqlWorkbench workbench = new(harness.Connector, profile, endpoint, logger: harness.Logger);
		TaskCompletionSource asked = new(TaskCreationOptions.RunContinuationsAsynchronously);

		// What a dialog does when the window that asked closes: the question ends with the token that it was given.
		harness.Interaction.OnPassword = async (_, cancellationToken) =>
		{
			asked.TrySetResult();
			await Task.Delay(Timeout.Infinite, cancellationToken);

			return null;
		};

		Task<SqlConnectOutcome> connecting = workbench.ConnectAsync(cancellationToken: Token);

		await asked.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);
		Assert.AreEqual(SqlWorkbenchState.Connecting, workbench.Snapshot.State);
		Assert.IsTrue(workbench.Snapshot.CanCancel);

		workbench.Cancel();

		Assert.AreEqual(SqlConnectOutcome.Canceled, await connecting.WaitAsync(TimeSpan.FromSeconds(30), Token));
		Assert.AreEqual(SqlWorkbenchState.Disconnected, workbench.Snapshot.State);
		Assert.IsNull(workbench.Snapshot.ConnectionFailure);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Nothing_that_was_typed_or_returned_or_said_by_the_server_is_logged_by_a_window()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path, withSavedPassword: true);
		await harness.CountingSecrets.SaveAsync(TestDatabases.PasswordOf(profile, endpoint), pg.AppPassword, Token);
		await using SqlWorkbench workbench = new(harness.Connector, profile, endpoint, logger: harness.Logger);

		Assert.AreEqual(SqlConnectOutcome.Connected, await workbench.ConnectAsync(cancellationToken: Token));

		_ = await workbench.RunAsync("select 'synthetic_cell_value_77' as synthetic_column_77", Token);
		_ = await workbench.RunAsync("select * from synthetic_missing_table_77", Token);

		string log = harness.Logger.AllText;

		Assert.Contains("Statement 1 finished", log, StringComparison.Ordinal, "the log says what happened, or the checks below prove nothing");
		Assert.DoesNotContain("synthetic_cell_value_77", log, StringComparison.Ordinal);
		Assert.DoesNotContain("synthetic_column_77", log, StringComparison.Ordinal);
		Assert.DoesNotContain("synthetic_missing_table_77", log, StringComparison.Ordinal, "the server quotes the statement in its error, and that is not logged");
		Assert.DoesNotContain(pg.AppPassword, log, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_window_whose_ssh_server_goes_away_is_lost_at_once_says_so_and_a_new_connection_is_refused_in_words()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [pg.Port] }));
		DbHarness harness = new();
		harness.Ssh.OnHostKey = _ => true;
		harness.Interaction.Answer(pg.AppPassword);
		(HostProfile profile, PostgreSqlEndpoint endpoint, SshEndpoint ssh) = TestDatabases.Tunneled(pg, sshd, authority.Path);
		await using SqlWorkbench workbench = new(harness.Connector, profile, endpoint, logger: harness.Logger);

		TaskCompletionSource<SqlWorkbenchSnapshot> told = new(TaskCreationOptions.RunContinuationsAsynchronously);

		harness.Know(profile);
		workbench.Changed += (_, e) =>
		{
			if (e.Snapshot.State is SqlWorkbenchState.Lost)
				told.TrySetResult(e.Snapshot);
		};

		Assert.AreEqual(SqlConnectOutcome.Connected, await workbench.ConnectAsync(cancellationToken: Token));
		Assert.AreEqual(ssh.Host, workbench.Snapshot.Target?.SshHost, "the window can say that the connection runs through a server");
		Assert.AreEqual(SqlRunOutcome.Succeeded, (await workbench.RunAsync("select 1", Token)).Outcome);

		await sshd.KillServerAsync();

		SqlWorkbenchSnapshot lost = await told.Task.WaitAsync(TimeSpan.FromSeconds(60), Token);

		Assert.AreEqual("The connection was lost", lost.ConnectionFailure?.Title);
		Assert.Contains("Connect again", lost.ConnectionFailure!.Message, StringComparison.Ordinal);
		Assert.IsFalse(lost.CanRun);
		Assert.AreEqual(SqlRejection.NotReady, (await workbench.RunAsync("select 1", Token)).Rejection);

		Assert.AreEqual(SqlConnectOutcome.Failed, await workbench.ConnectAsync(cancellationToken: Token), "the server is gone, so a new connection cannot be made");
		Assert.AreEqual(SqlWorkbenchState.Disconnected, workbench.Snapshot.State);
		Assert.IsFalse(string.IsNullOrWhiteSpace(workbench.Snapshot.ConnectionFailure?.Title));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_statement_that_runs_when_the_ssh_server_goes_away_ends_as_a_failure_that_says_it_may_or_may_not_have_been_carried_out()
	{
		const string Fragment = "pg_sleep(63.4)";

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [pg.Port] }));
		DbHarness harness = new();
		harness.Ssh.OnHostKey = _ => true;
		harness.Interaction.Answer(pg.AppPassword);
		(HostProfile profile, PostgreSqlEndpoint endpoint, _) = TestDatabases.Tunneled(pg, sshd, authority.Path);
		await using SqlWorkbench workbench = new(harness.Connector, profile, endpoint, logger: harness.Logger);

		harness.Know(profile);

		Assert.AreEqual(SqlConnectOutcome.Connected, await workbench.ConnectAsync(cancellationToken: Token));

		Task<SqlRun> running = workbench.RunAsync($"select {Fragment}", Token);

		Assert.IsTrue(await WaitForActivityAsync(pg, Fragment, active: true), "the statement never started on the server");

		await sshd.KillServerAsync();

		SqlRun run = await running.WaitAsync(TimeSpan.FromSeconds(90), Token);

		Assert.AreEqual(SqlRunOutcome.Failed, run.Outcome);
		Assert.Contains("may or may not have been carried out", run.Failure!.Message, StringComparison.Ordinal);
		Assert.AreEqual(SqlWorkbenchState.Lost, workbench.Snapshot.State);
	}

	/// <summary>Counts the rows of a table as the database's administrator sees them, so that a test does not take the word of the window that wrote them.</summary>
	private static async Task<string> CountAsync(PostgreSqlFixture pg, string table)
		=> (await pg.RunPsqlAsync($"select count(*) from {table}", database: PostgreSqlFixture.DatabaseName)).Trim();

	/// <summary>Looks at the server from the outside, with <c>psql</c>, so that a test never takes the word of the code under test about a statement that is still running.</summary>
	private async Task<bool> WaitForActivityAsync(PostgreSqlFixture pg, string fragment, bool active)
	{
		string escaped = fragment.Replace("'", "''", StringComparison.Ordinal);
		Stopwatch stopwatch = Stopwatch.StartNew();

		while (true)
		{
			string output = await pg.RunPsqlAsync($"select count(*) from pg_stat_activity where state = 'active' and pid <> pg_backend_pid() and query like '%{escaped}%'");
			bool isActive = int.Parse(output.Trim(), CultureInfo.InvariantCulture) > 0;

			if (isActive == active)
				return true;

			if (stopwatch.Elapsed > TimeSpan.FromSeconds(20))
				return false;

			await Task.Delay(100, Token);
		}
	}
}
