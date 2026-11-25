// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Globalization;
using FilenQ.Connections.HostKeys;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Remote;
using FilenQ.Sql.PostgreSql;
using FilenQ.TestSupport;

namespace FilenQ.Databases.Tests;

/// <summary>
/// A database behind an SSH server, against a real OpenSSH server that allows the forward to the database and nothing else, and a real PostgreSQL server. The SSH
/// server is asked to connect to the database, so a statement that runs has passed through the forward; a server that does not allow it makes the same connection fail,
/// which is the proof that the forward is the way and not a side road. The questions are those of every SSH connection: the key of the server first, nothing sent before
/// it is trusted, a key that has changed is never a question.
/// </summary>
[TestClass]
public sealed class DatabaseConnectorTunnelTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_database_behind_an_ssh_server_is_reached_through_a_forward_after_the_key_of_the_server_is_trusted_and_then_the_password_is_asked()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [pg.Port] }));
		DbHarness harness = new();
		List<string> order = [];
		harness.Ssh.OnHostKey = _ =>
		{
			order.Add("the key of the server");

			return true;
		};
		harness.Interaction.OnPassword = (_, _) =>
		{
			order.Add("the password");

			return ValueTask.FromResult<string?>(pg.AppPassword);
		};
		(HostProfile profile, PostgreSqlEndpoint endpoint, SshEndpoint ssh) = TestDatabases.Tunneled(pg, sshd, authority.Path);

		await using DatabaseConnection connection = await harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token);

		CollectionAssert.AreEqual(new[] { "the key of the server", "the password" }, order, "the server is trusted before anything else is asked");
		Assert.AreEqual(sshd.HostKey, harness.Ssh.HostKeyPrompts[0].Key);
		Assert.AreEqual("127.0.0.1", connection.Target.SshHost);
		Assert.AreEqual(ssh.Host, connection.Target.SshHost);
		Assert.IsNotNull(connection.Server.TlsProtocol, "the database is verified end to end, behind the forward as well");
		Assert.AreEqual("42", Only(await connection.ExecuteAsync("select 6 * 7", cancellationToken: Token)));
		Assert.AreNotEqual(pg.Port, Forwards.PortOf(harness.Logger), "the connection dials the port of the forward, not the one of the database");
		Assert.HasCount(1, await harness.HostKeys.GetKeysAsync(new HostEndpoint("127.0.0.1", sshd.Port), Token), "the answer about the key was kept");

		harness.Interaction.Answer(pg.AppPassword);
		int firstForward = Forwards.PortOf(harness.Logger);

		await using DatabaseConnection second = await harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token);

		Assert.AreEqual(1, harness.Ssh.Questions, "the next connection through the same server asks nothing about it");
		Assert.AreNotEqual(firstForward, Forwards.PortOf(harness.Logger), "each connection has a forward of its own");
		Assert.AreEqual("43", Only(await second.ExecuteAsync("select 43", cancellationToken: Token)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_forward_that_the_ssh_server_does_not_allow_ends_the_connection_promptly_and_the_forward_is_closed_again()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);

		// The server allows another port only, so it refuses the channel to the database.
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [pg.Port + 1] }));
		DbHarness harness = new();
		harness.Ssh.OnHostKey = _ => true;
		(HostProfile profile, PostgreSqlEndpoint endpoint, _) = TestDatabases.Tunneled(pg, sshd, authority.Path);

		long mark = pg.LogMark;
		Stopwatch stopwatch = Stopwatch.StartNew();
		DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token));
		stopwatch.Stop();

		Assert.AreEqual(DatabaseFailureReason.ConnectionFailed, failure.Reason, "a refused forward is a problem of getting there, not of the certificate");
		Assert.Contains("through the SSH server", failure.Message, StringComparison.Ordinal);
		Assert.IsLessThan(10_000L, stopwatch.ElapsedMilliseconds, "a refused forward fails at once and does not wait for the timeout");
		Assert.AreEqual(0, harness.Interaction.Questions, "nobody is asked for a password for a database that cannot be reached");
		Assert.IsTrue(await sshd.WaitForLogAsync("but the request was denied", TimeSpan.FromSeconds(10)), "the server must have refused the channel. Log:" + Environment.NewLine + sshd.Log);
		Assert.AreEqual(0, pg.CountInLog("connection received", mark), "the database must never have been contacted. Log:" + Environment.NewLine + pg.ReadLogSince(mark));
		await Forwards.AssertClosedAsync(Forwards.PortOf(harness.Logger), Token);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_database_that_the_ssh_server_cannot_reach_is_a_failure_to_reach_it_and_the_forward_is_closed_again()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		int closedPort = TestDatabases.ClosedPort();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [closedPort] }));
		DbHarness harness = new();
		harness.Ssh.OnHostKey = _ => true;
		(HostProfile profile, PostgreSqlEndpoint endpoint, _) = TestDatabases.Tunneled(pg, sshd, authority.Path, customize: endpoint => endpoint with { Port = closedPort });

		DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(DatabaseFailureReason.ConnectionFailed, failure.Reason);
		Assert.Contains($"127.0.0.1:{closedPort}", failure.Message, StringComparison.Ordinal, "the address that the SSH server was asked for is named");
		Assert.AreEqual(0, harness.Interaction.Questions);
		await Forwards.AssertClosedAsync(Forwards.PortOf(harness.Logger), Token);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_key_that_is_not_trusted_ends_the_connection_as_a_failure_of_the_ssh_connection_and_nothing_reaches_the_database()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [pg.Port] }));
		DbHarness harness = new();
		harness.Ssh.OnHostKey = _ => false;
		(HostProfile profile, PostgreSqlEndpoint endpoint, _) = TestDatabases.Tunneled(pg, sshd, authority.Path);

		long mark = pg.LogMark;
		DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(DatabaseFailureReason.TunnelFailed, failure.Reason);
		Assert.AreEqual(RemoteConnectionFailure.HostKeyDeclined, failure.TunnelFailure?.Reason);
		Assert.AreEqual(new HostEndpoint("127.0.0.1", sshd.Port), failure.TunnelFailure?.Endpoint);
		Assert.AreEqual(1, harness.Ssh.Questions);
		Assert.AreEqual(0, harness.Interaction.Questions, "no password is asked through a server that was not trusted");
		await SshServerAssert.NothingWasSentAsync(sshd);
		Assert.AreEqual(0, pg.CountInLog("connection received", mark), "the database was not contacted");

		DatabaseFailureDescription description = DatabaseFailureDescription.Describe(failure);

		Assert.AreEqual("The server was not trusted", description.Title);
		Assert.Contains("Connect again to be asked once more", description.Message, StringComparison.Ordinal);
		Assert.IsNotNull(description.Tunnel?.KeyVerdict, "the key that was shown is kept for a window that wants to show it again");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_key_of_the_ssh_server_that_has_changed_is_refused_without_a_question()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [pg.Port] }));
		DbHarness harness = new();
		await harness.HostKeys.AddAsync(new TrustedHostKey(new HostEndpoint("127.0.0.1", sshd.Port), TestKeys.Key(7), DbHarness.Now), Token);
		(HostProfile profile, PostgreSqlEndpoint endpoint, _) = TestDatabases.Tunneled(pg, sshd, authority.Path);

		DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(DatabaseFailureReason.TunnelFailed, failure.Reason);
		Assert.AreEqual(RemoteConnectionFailure.HostKeyChanged, failure.TunnelFailure?.Reason);
		Assert.AreEqual(0, harness.Ssh.Questions, "a changed key is never a question that a yes settles");
		Assert.AreEqual(0, harness.Interaction.Questions);
		await SshServerAssert.NothingWasSentAsync(sshd);
		Assert.AreEqual("The key of the server has changed", DatabaseFailureDescription.Describe(failure).Title);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_ssh_login_may_be_in_another_profile_and_the_database_is_reached_through_it()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [pg.Port] }));
		DbHarness harness = new();
		harness.Ssh.OnHostKey = _ => true;
		harness.Interaction.Answer(pg.AppPassword);
		SshEndpoint ssh = TestDatabases.SshLogin(sshd);
		HostProfile jumpHost = harness.Know(new HostProfile { Id = Guid.NewGuid(), Name = "bastion", Address = "127.0.0.1", Endpoints = [ssh] });
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path, customize: endpoint => endpoint with { Tunnel = new EndpointRef(jumpHost.Id, ssh.Id) });

		await using DatabaseConnection connection = await harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token);

		Assert.AreEqual("127.0.0.1", connection.Target.SshHost);
		Assert.AreEqual("db-test", connection.Target.ProfileName, "the connection is the database's, not the jump host's");
		Assert.AreEqual("1", Only(await connection.ExecuteAsync("select 1", cancellationToken: Token)));
		Assert.AreNotEqual(0, Forwards.PortOf(harness.Logger));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_behind_the_forward_that_cannot_prove_who_it_is_is_refused_and_the_forward_is_closed_again()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [pg.Port] }));
		DbHarness harness = new();
		harness.Ssh.OnHostKey = _ => true;
		(HostProfile profile, PostgreSqlEndpoint endpoint, _) = TestDatabases.Tunneled(pg, sshd, authorityPath: null, withSavedPassword: true);
		await harness.CountingSecrets.SaveAsync(TestDatabases.PasswordOf(profile, endpoint), pg.AppPassword, Token);

		long mark = pg.LogMark;
		DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(DatabaseFailureReason.TlsVerificationFailed, failure.Reason, "the SSH server was trusted, and the database behind it still has to prove who it is");
		Assert.AreEqual(0, harness.CountingSecrets.Reads, "no password is read for a database that has not proved who it is");
		Assert.AreEqual(0, harness.Interaction.Questions);
		Assert.IsTrue(await pg.WaitForAnyLogAsync(["could not receive data from client", "could not accept SSL connection"], mark, TimeSpan.FromSeconds(10)), "the database never saw the aborted handshake, so the attempt did not travel through the forward. Log:" + Environment.NewLine + pg.ReadLogSince(mark));
		Assert.DoesNotContain("connection authorized", pg.ReadLogSince(mark), StringComparison.Ordinal);
		await Forwards.AssertClosedAsync(Forwards.PortOf(harness.Logger), Token);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Disposing_a_connection_closes_the_forward_with_it_and_a_connection_that_was_closed_on_purpose_was_not_lost()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [pg.Port] }));
		DbHarness harness = new();
		harness.Ssh.OnHostKey = _ => true;
		harness.Interaction.Answer(pg.AppPassword);
		(HostProfile profile, PostgreSqlEndpoint endpoint, _) = TestDatabases.Tunneled(pg, sshd, authority.Path);
		int lost = 0;

		DatabaseConnection connection = await harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token);
		connection.Lost += (_, _) => Interlocked.Increment(ref lost);
		int forward = Forwards.PortOf(harness.Logger);
		Assert.AreEqual("1", Only(await connection.ExecuteAsync("select 1", cancellationToken: Token)));

		await connection.DisposeAsync();
		await connection.DisposeAsync();

		await Forwards.AssertClosedAsync(forward, Token);
		await Task.Delay(500, Token);
		Assert.AreEqual(0, lost);
		await Assert.ThrowsAsync<ObjectDisposedException>(() => connection.ExecuteAsync("select 1", cancellationToken: Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_statement_that_runs_when_the_connection_is_disposed_is_stopped_at_the_server_through_the_forward_before_the_forward_closes()
	{
		const string Fragment = "pg_sleep(65.3)";

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [pg.Port] }));
		DbHarness harness = new();
		harness.Ssh.OnHostKey = _ => true;
		harness.Interaction.Answer(pg.AppPassword);
		(HostProfile profile, PostgreSqlEndpoint endpoint, _) = TestDatabases.Tunneled(pg, sshd, authority.Path);
		DatabaseConnection connection = await harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token);
		long mark = pg.LogMark;

		Task<QueryExecutionResult> running = connection.ExecuteAsync($"select {Fragment}", cancellationToken: Token);

		Assert.IsTrue(await WaitForActivityAsync(pg, Fragment, active: true), "the statement never started on the server, so stopping it proves nothing");

		Stopwatch stopwatch = Stopwatch.StartNew();
		await connection.DisposeAsync();
		await Assert.ThrowsAsync<OperationCanceledException>(() => running);

		// The request to stop it is a connection of its own, and it has to pass through the forward, which is why the forward closes last.
		Assert.IsTrue(await WaitForActivityAsync(pg, Fragment, active: false), "the statement still runs on the server after the connection was closed. Server log:" + Environment.NewLine + pg.ReadLogSince(mark));
		Assert.IsLessThan(30_000L, stopwatch.ElapsedMilliseconds);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Losing_the_ssh_server_is_told_once_and_a_statement_fails_as_a_lost_connection_and_disposing_still_works()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [pg.Port] }));
		DbHarness harness = new();
		harness.Ssh.OnHostKey = _ => true;
		harness.Interaction.Answer(pg.AppPassword);
		(HostProfile profile, PostgreSqlEndpoint endpoint, _) = TestDatabases.Tunneled(pg, sshd, authority.Path);
		await using DatabaseConnection connection = await harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token);

		int lost = 0;
		TaskCompletionSource<DatabaseConnectionLostEventArgs> told = new(TaskCreationOptions.RunContinuationsAsynchronously);
		connection.Lost += (_, e) =>
		{
			Interlocked.Increment(ref lost);
			told.TrySetResult(e);
		};
		Assert.AreEqual("1", Only(await connection.ExecuteAsync("select 1", cancellationToken: Token)));

		await sshd.KillServerAsync();

		DatabaseConnectionLostEventArgs args = await told.Task.WaitAsync(TimeSpan.FromSeconds(60), Token);

		Assert.Contains("127.0.0.1", args.Message, StringComparison.Ordinal, "the message names the server that was lost");
		await Task.Delay(500, Token);
		Assert.AreEqual(1, lost, "the loss is told exactly once");

		PostgreSqlException failure = await Assert.ThrowsAsync<PostgreSqlException>(() => connection.ExecuteAsync("select 1", cancellationToken: Token));

		Assert.AreEqual(PostgreSqlFailureReason.ConnectionFailed, failure.Reason);
		Assert.Contains("may or may not have been carried out", DatabaseFailureDescription.DescribeStatement(failure).Message, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_handler_of_the_lost_event_that_throws_does_not_keep_the_next_handler_from_being_told_and_only_its_type_is_logged()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [pg.Port] }));
		DbHarness harness = new();
		harness.Ssh.OnHostKey = _ => true;
		harness.Interaction.Answer(pg.AppPassword);
		(HostProfile profile, PostgreSqlEndpoint endpoint, _) = TestDatabases.Tunneled(pg, sshd, authority.Path);
		DatabaseConnection connection = await harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token);
		TaskCompletionSource<bool> second = new(TaskCreationOptions.RunContinuationsAsynchronously);

		connection.Lost += static (_, _) => throw new InvalidOperationException("a window that was already closed");
		connection.Lost += (_, _) => second.TrySetResult(true);

		await sshd.KillServerAsync();

		await second.Task.WaitAsync(TimeSpan.FromSeconds(60), Token);

		Assert.Contains("threw System.InvalidOperationException", harness.Logger.AllText, StringComparison.Ordinal, "the failure of the handler is logged");
		Assert.DoesNotContain("a window that was already closed", harness.Logger.AllText, StringComparison.Ordinal, "the text of a handler's exception is not logged, only its type");

		await connection.DisposeAsync();
	}

	private static string Only(QueryExecutionResult result)
	{
		Assert.HasCount(1, result.ResultSets);
		Assert.HasCount(1, result.ResultSets[0].Rows);
		Assert.HasCount(1, result.ResultSets[0].Rows[0]);

		return result.ResultSets[0].Rows[0][0].Text ?? "<NULL>";
	}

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
