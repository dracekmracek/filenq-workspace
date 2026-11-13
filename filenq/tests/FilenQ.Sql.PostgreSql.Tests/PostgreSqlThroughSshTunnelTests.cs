// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using FilenQ.TestSupport;

namespace FilenQ.Sql.PostgreSql.Tests;

/// <summary>
/// The whole chain the product uses for a database behind a jump host: PostgreSQL session, TLS verified end to end against the
/// logical name, SSH tunnel with a pinned host key, real <c>sshd</c> with <c>PermitOpen</c>, real PostgreSQL. The session dials
/// only the tunnel's own loopback port, so a successful query is proof that the traffic was forwarded.
/// </summary>
[TestClass]
public sealed class PostgreSqlThroughSshTunnelTests
{
	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_through_the_tunnel_is_verified_against_the_logical_name_and_runs_queries()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TunneledPostgres tunneled = await TunneledPostgres.StartAsync(pg, [pg.Port], TestContext.CancellationToken);
		Assert.AreNotEqual(pg.Port, tunneled.Tunnel.LocalEndPoint.Port, "the session must dial the tunnel's own port, otherwise this test says nothing about forwarding");

		long mark = pg.LogMark;
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, connectEndpoint: tunneled.Tunnel.LocalEndPoint));

		PostgreSqlServerInfo info = await session.ConnectAsync(TestContext.CancellationToken);
		Assert.IsNotNull(info.TlsProtocol, "the server must report TLS for a session that came through the tunnel");

		QueryExecutionResult result = await session.ExecuteAsync("select 6 * 7", cancellationToken: TestContext.CancellationToken);
		Assert.AreEqual("42", PgTest.Only(result));

		Assert.IsTrue(
			await pg.WaitForLogAsync("database=filenq_test application_name=FilenQ SSL enabled", mark, TimeSpan.FromSeconds(10)),
			"the server did not log an authorized TLS connection. Log:" + Environment.NewLine + pg.ReadLogSince(mark));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_behind_the_tunnel_that_cannot_prove_its_identity_is_rejected_before_any_credential_is_sent()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TunneledPostgres tunneled = await TunneledPostgres.StartAsync(pg, [pg.Port], TestContext.CancellationToken);

		// Positive control: through this very tunnel the correct trust works, so the failure below is caused by the trust alone.
		await using (PostgreSqlSession trusted = PostgreSqlSession.Create(PgTest.Options(pg, connectEndpoint: tunneled.Tunnel.LocalEndPoint)))
		{
			QueryExecutionResult ok = await trusted.ExecuteAsync("select 1", cancellationToken: TestContext.CancellationToken);
			Assert.AreEqual("1", PgTest.Only(ok));
		}

		// The tunnel authenticates the jump host, not the database. Whoever sits behind it must still prove its identity.
		using TestPki other = TestPki.Create("Another synthetic CA", PostgreSqlFixture.ServerName);
		int passwordRequests = 0;
		await using PostgreSqlSession untrusting = PostgreSqlSession.Create(
			PgTest.Options(pg, connectEndpoint: tunneled.Tunnel.LocalEndPoint, trust: PgTest.TrustOf(other), onPasswordRequested: () => Interlocked.Increment(ref passwordRequests)));

		long mark = pg.LogMark;
		PostgreSqlException failure = await Assert.ThrowsAsync<PostgreSqlException>(() => untrusting.ConnectAsync(TestContext.CancellationToken));

		Assert.AreEqual(PostgreSqlFailureReason.TlsVerificationFailed, failure.Reason);
		Assert.AreEqual(0, passwordRequests, "the password provider must not be called before the server is verified");
		Assert.IsTrue(
			await pg.WaitForAnyLogAsync(["could not receive data from client", "could not accept SSL connection"], mark, TimeSpan.FromSeconds(10)),
			"the server never saw the aborted handshake, so the attempt did not travel through the tunnel. Log:" + Environment.NewLine + pg.ReadLogSince(mark));
		Assert.DoesNotContain("connection authorized", pg.ReadLogSince(mark), StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_destination_the_ssh_server_refuses_fails_promptly_as_a_connection_failure_and_never_reaches_the_database()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();

		// PermitOpen allows another port only, so sshd refuses the channel to PostgreSQL.
		await using TunneledPostgres tunneled = await TunneledPostgres.StartAsync(pg, [pg.Port + 1], TestContext.CancellationToken);

		// Positive control: the database itself is up, so the failure below belongs to the tunnel.
		Assert.AreEqual("1", (await pg.RunPsqlAsync("select 1", user: PostgreSqlFixture.AppUser, database: PostgreSqlFixture.DatabaseName)).Trim());

		int passwordRequests = 0;
		await using PostgreSqlSession session = PostgreSqlSession.Create(
			PgTest.Options(pg, connectEndpoint: tunneled.Tunnel.LocalEndPoint, onPasswordRequested: () => Interlocked.Increment(ref passwordRequests)));

		long mark = pg.LogMark;
		Stopwatch stopwatch = Stopwatch.StartNew();
		PostgreSqlException failure = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ConnectAsync(TestContext.CancellationToken));
		stopwatch.Stop();

		Assert.AreEqual(PostgreSqlFailureReason.ConnectionFailed, failure.Reason, "a refused forward is a connectivity problem, not a certificate problem");
		Assert.IsLessThan(8_000L, stopwatch.ElapsedMilliseconds, "a refused forward must fail fast and must not wait for the connect timeout");
		Assert.AreEqual(0, passwordRequests);

		Assert.IsTrue(
			await tunneled.Sshd.WaitForLogAsync("but the request was denied", TimeSpan.FromSeconds(10)),
			"sshd must have refused the channel (PermitOpen). Server log:" + Environment.NewLine + tunneled.Sshd.Log);
		Assert.AreEqual(0, pg.CountInLog("connection received", mark), "the database must never have been contacted. Log:" + Environment.NewLine + pg.ReadLogSince(mark));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Canceling_a_query_through_the_tunnel_stops_it_on_the_server()
	{
		const string Fragment = "pg_sleep(65.1)";

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using TunneledPostgres tunneled = await TunneledPostgres.StartAsync(pg, [pg.Port], TestContext.CancellationToken);
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, connectEndpoint: tunneled.Tunnel.LocalEndPoint));

		// The cancel request is a second connection to the same address, so it has to be forwarded and verified as well.
		long mark = pg.LogMark;
		using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		Task<QueryExecutionResult> running = session.ExecuteAsync($"select {Fragment}", cancellationToken: cts.Token);

		Assert.IsTrue(await ServerActivity.BecomesActiveAsync(pg, Fragment, TimeSpan.FromSeconds(15)), "the query never started on the server, so canceling it proves nothing");

		Stopwatch stopwatch = Stopwatch.StartNew();
		await cts.CancelAsync();
		await Assert.ThrowsAsync<OperationCanceledException>(() => running.WaitAsync(TimeSpan.FromSeconds(15), TestContext.CancellationToken));
		stopwatch.Stop();

		Assert.IsLessThan(10_000L, stopwatch.ElapsedMilliseconds);
		Assert.IsTrue(await ServerActivity.BecomesIdleAsync(pg, Fragment, TimeSpan.FromSeconds(15)), "the query is still running on the server");
		Assert.IsTrue(
			await pg.WaitForLogAsync("canceling statement due to user request", mark, TimeSpan.FromSeconds(10)),
			"the server did not record a user cancel. Log:" + Environment.NewLine + pg.ReadLogSince(mark));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Closing_the_tunnel_while_a_query_runs_fails_the_call_promptly_instead_of_waiting_for_the_statement()
	{
		// The statement would run for another eight seconds. A call that is only released when it ends proves the loss went unnoticed.
		const string Fragment = "pg_sleep(8.1)";

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		TunneledPostgres tunneled = await TunneledPostgres.StartAsync(pg, [pg.Port], TestContext.CancellationToken);
		try
		{
			await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, connectEndpoint: tunneled.Tunnel.LocalEndPoint));
			Task<QueryExecutionResult> running = session.ExecuteAsync($"select {Fragment}", cancellationToken: TestContext.CancellationToken);

			Assert.IsTrue(await ServerActivity.BecomesActiveAsync(pg, Fragment, TimeSpan.FromSeconds(15)), "the query never started, so closing the tunnel proves nothing");

			Stopwatch stopwatch = Stopwatch.StartNew();
			await tunneled.Tunnel.DisposeAsync();
			PostgreSqlException failure = await Assert.ThrowsAsync<PostgreSqlException>(() => running.WaitAsync(TimeSpan.FromSeconds(20), TestContext.CancellationToken));
			stopwatch.Stop();

			Assert.AreEqual(PostgreSqlFailureReason.ConnectionFailed, failure.Reason);
			Assert.IsLessThan(6_000L, stopwatch.ElapsedMilliseconds, "the loss of the tunnel must be noticed while the statement is still running");
		}
		finally
		{
			await tunneled.DisposeAsync();
		}

		// The server may keep executing the abandoned statement until it ends (PostgreSQL only notices a closed client socket when
		// it sends something). Wait for it so that no test leaks a busy backend into the next one.
		Assert.IsTrue(await ServerActivity.BecomesIdleAsync(pg, Fragment, TimeSpan.FromSeconds(20)), "the abandoned statement never ended");
	}
}
