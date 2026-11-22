// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Sql.PostgreSql;
using FilenQ.TestSupport;

namespace FilenQ.Databases.Tests;

/// <summary>
/// A database that is dialed directly, against a real PostgreSQL server with TLS and passwords, as the product reaches one that needs no forward. The certificate of the
/// server carries a name and no address, so that every connection here is also a check that the address that is dialed is not the name that is verified. The server
/// refuses a login only when the password is wrong, so a refused login is the server's own word.
/// </summary>
[TestClass]
public sealed class DatabaseConnectorServerTests
{
	private const string AuthorizedTlsConnection = "database=filenq_test application_name=FilenQ SSL enabled";

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_database_is_connected_by_its_address_with_the_name_its_certificate_carries_and_a_saved_password_is_used()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path, environment: HostEnvironment.Test, withSavedPassword: true);
		await harness.CountingSecrets.SaveAsync(TestDatabases.PasswordOf(profile, endpoint), pg.AppPassword, Token);

		long mark = pg.LogMark;
		await using DatabaseConnection connection = await harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token);

		Assert.AreEqual(
			new DatabaseTarget(TestDatabases.ProfileName, "app", HostEnvironment.Test, "127.0.0.1", pg.Port, PostgreSqlFixture.DatabaseName, PostgreSqlFixture.AppUser, null),
			connection.Target);
		Assert.IsFalse(connection.AllowsWrites);
		Assert.IsNotNull(connection.Server.TlsProtocol, "the connection is encrypted");
		Assert.AreEqual(0, harness.Interaction.Questions, "a saved password is not asked for");
		Assert.AreEqual(0, harness.Ssh.Questions);
		Assert.AreEqual(1, harness.CountingSecrets.Reads, "the saved password was read once, when the server asked for it");
		Assert.AreEqual(0, harness.CountingSecrets.Writes);

		Assert.AreEqual("42", Only(await connection.ExecuteAsync("select 6 * 7", cancellationToken: Token)));
		Assert.IsTrue(await pg.WaitForLogAsync(AuthorizedTlsConnection, mark, TimeSpan.FromSeconds(10)), "the server did not log an authorized TLS connection. Log:" + Environment.NewLine + pg.ReadLogSince(mark));
		Assert.AreEqual(1, harness.Logger.Messages.Count(message => message.StartsWith("Connected to database filenq_test on 127.0.0.1:", StringComparison.Ordinal)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_password_that_is_not_saved_is_asked_for_with_what_it_is_for_and_what_was_typed_is_not_kept_for_the_next_connection()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path);
		harness.Interaction.Answer(pg.AppPassword);

		await using (DatabaseConnection first = await harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token))
			Assert.AreEqual("1", Only(await first.ExecuteAsync("select 1", cancellationToken: Token)));

		Assert.HasCount(1, harness.Interaction.Prompts);
		Assert.AreEqual(
			new DatabasePasswordPrompt("127.0.0.1", pg.Port, PostgreSqlFixture.DatabaseName, PostgreSqlFixture.AppUser, TestDatabases.ProfileName, PreviousWasRefused: false, PreviousWasSaved: false),
			harness.Interaction.Prompts[0]);
		Assert.AreEqual(0, harness.CountingSecrets.Reads, "there is nothing saved to read");
		Assert.AreEqual(0, harness.CountingSecrets.Writes, "what the person typed is not saved");

		harness.Interaction.Answer(pg.AppPassword);

		await using (DatabaseConnection second = await harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token))
			Assert.AreEqual("2", Only(await second.ExecuteAsync("select 2", cancellationToken: Token)));

		Assert.HasCount(2, harness.Interaction.Prompts, "the next connection asks again: a typed password lives as long as its connection");
		Assert.AreEqual(0, harness.CountingSecrets.Writes);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_saved_password_that_the_server_refuses_is_followed_by_a_question_that_says_it_was_not_right()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path, withSavedPassword: true);
		await harness.CountingSecrets.SaveAsync(TestDatabases.PasswordOf(profile, endpoint), "Synthetic-Saved-But-Old-1", Token);
		harness.Interaction.Answer(pg.AppPassword);

		long mark = pg.LogMark;
		await using DatabaseConnection connection = await harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token);

		Assert.AreEqual(1, harness.CountingSecrets.Reads, "the saved password is tried once");
		Assert.HasCount(1, harness.Interaction.Prompts);
		Assert.IsTrue(harness.Interaction.Prompts[0].PreviousWasRefused, "the person is told that the password that was tried was refused");
		Assert.IsTrue(harness.Interaction.Prompts[0].PreviousWasSaved, "and that it was the saved one, which stays saved until it is replaced in the form of the endpoint");
		Assert.AreEqual(1, pg.CountInLog("password authentication failed", mark), "the server refused the saved password, and only that");
		Assert.AreEqual("1", Only(await connection.ExecuteAsync("select 1", cancellationToken: Token)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Three_refused_passwords_end_the_connection_as_a_refused_login_and_a_fourth_is_not_asked_for()
	{
		string[] wrong = ["Synthetic-Wrong-1", "Synthetic-Wrong-2", "Synthetic-Wrong-3"];
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path);
		harness.Interaction.Answer(wrong);

		long mark = pg.LogMark;
		DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(DatabaseFailureReason.AuthenticationFailed, failure.Reason);
		Assert.AreEqual("28P01", failure.SqlState, "invalid_password, the server's own word");
		CollectionAssert.AreEqual(new[] { false, true, true }, harness.Interaction.Prompts.Select(static prompt => prompt.PreviousWasRefused).ToArray(), "only the first question is not about a refusal");
		Assert.IsTrue(harness.Interaction.Prompts.All(static prompt => !prompt.PreviousWasSaved), "what was refused had been typed, and nothing was saved");
		Assert.AreEqual(3, pg.CountInLog("password authentication failed", mark), "each of the three attempts reached the server");

		foreach (string password in wrong)
		{
			Assert.DoesNotContain(password, failure.ToString(), StringComparison.Ordinal, "a password is in the failure");
			Assert.DoesNotContain(password, harness.Logger.AllText, StringComparison.Ordinal, "a password is in the log");
		}

		Assert.Contains("AuthenticationFailed", harness.Logger.AllText, StringComparison.Ordinal, "the failure itself is logged, or the checks above prove nothing");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_saved_password_counts_as_one_of_the_three_attempts()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path, withSavedPassword: true);
		await harness.CountingSecrets.SaveAsync(TestDatabases.PasswordOf(profile, endpoint), "Synthetic-Saved-But-Old-2", Token);
		harness.Interaction.Answer("Synthetic-Wrong-2", "Synthetic-Wrong-3");

		long mark = pg.LogMark;
		DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(DatabaseFailureReason.AuthenticationFailed, failure.Reason);
		Assert.AreEqual(1, harness.CountingSecrets.Reads);
		Assert.HasCount(2, harness.Interaction.Prompts, "the saved password and two typed ones make three");
		Assert.IsTrue(harness.Interaction.Prompts.All(static prompt => prompt.PreviousWasRefused));
		CollectionAssert.AreEqual(new[] { true, false }, harness.Interaction.Prompts.Select(static prompt => prompt.PreviousWasSaved).ToArray(), "only the first refusal was of the saved password");
		Assert.AreEqual(3, pg.CountInLog("password authentication failed", mark));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_reference_that_has_no_secret_behind_it_asks_and_a_refusal_of_what_was_typed_is_not_about_a_saved_password()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path, withSavedPassword: true);
		harness.Interaction.Answer("Synthetic-Wrong-1", pg.AppPassword);

		await using DatabaseConnection connection = await harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token);

		Assert.AreEqual(1, harness.CountingSecrets.Reads, "the reference was looked up, and nothing was there");
		CollectionAssert.AreEqual(new[] { false, true }, harness.Interaction.Prompts.Select(static prompt => prompt.PreviousWasRefused).ToArray());
		Assert.IsTrue(harness.Interaction.Prompts.All(static prompt => !prompt.PreviousWasSaved), "nothing saved was ever tried");
		Assert.AreEqual("1", Only(await connection.ExecuteAsync("select 1", cancellationToken: Token)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Declining_the_question_for_the_password_is_a_cancellation_and_not_an_error_and_nothing_is_authorized()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path);
		harness.Interaction.Answer((string?)null);

		long mark = pg.LogMark;
		OperationCanceledException canceled = await Assert.ThrowsAsync<OperationCanceledException>(() => harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token));

		Assert.IsNotInstanceOfType<DatabaseConnectionException>(canceled);
		Assert.HasCount(1, harness.Interaction.Prompts);
		Assert.AreEqual(0, pg.CountInLog("connection authorized", mark), "the server authorized nobody");
		Assert.Contains("declined", harness.Logger.AllText, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Declining_the_second_question_after_a_refusal_is_a_cancellation_too()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path);
		harness.Interaction.Answer("Synthetic-Wrong-1", null);

		await Assert.ThrowsAsync<OperationCanceledException>(() => harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token));

		Assert.HasCount(2, harness.Interaction.Prompts);
		Assert.IsTrue(harness.Interaction.Prompts[1].PreviousWasRefused);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_question_that_is_open_when_the_token_is_canceled_ends_the_connection_as_a_cancellation()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path);
		TaskCompletionSource asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
		harness.Interaction.OnPassword = async (_, token) =>
		{
			asked.SetResult();
			await Task.Delay(Timeout.Infinite, token);

			return null;
		};
		using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);

		Task<DatabaseConnection> connecting = harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: cancellation.Token);

		await asked.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);
		await cancellation.CancelAsync();

		OperationCanceledException canceled = await Assert.ThrowsAsync<OperationCanceledException>(() => connecting);

		Assert.IsNotInstanceOfType<DatabaseConnectionException>(canceled);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_secret_store_that_cannot_be_read_is_a_failure_of_its_own_and_nobody_is_asked_in_its_place()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DbHarness harness = new(new BrokenSecretStore());
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path, withSavedPassword: true);

		DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(DatabaseFailureReason.SecretStoreFailed, failure.Reason);
		Assert.IsInstanceOfType<FilenQ.Profiles.Secrets.SecretStoreException>(failure.InnerException);
		Assert.AreEqual(0, harness.Interaction.Questions, "a locked vault is not a reason to ask for a password that the person has saved");
		Assert.AreEqual("A saved password could not be read", DatabaseFailureDescription.Describe(failure).Title);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_whose_authority_is_not_known_is_refused_before_the_saved_password_is_read_and_the_message_says_where_the_authority_goes()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authorityPath: null, withSavedPassword: true);
		await harness.CountingSecrets.SaveAsync(TestDatabases.PasswordOf(profile, endpoint), pg.AppPassword, Token);

		long mark = pg.LogMark;
		DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(DatabaseFailureReason.TlsVerificationFailed, failure.Reason);
		Assert.Contains("authority of your own", failure.Message, StringComparison.Ordinal);
		Assert.Contains(PostgreSqlFixture.ServerName, failure.Message, StringComparison.Ordinal, "the name that the certificate was checked for is named");
		Assert.AreEqual(0, harness.CountingSecrets.Reads, "a password is not read for a server that has not proved who it is");
		Assert.AreEqual(0, harness.Interaction.Questions);
		await AssertNoneAuthorizedAsync(pg, mark);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_certificate_that_another_authority_signed_is_refused_even_though_a_file_of_authorities_is_given()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using TestPki other = TestPki.Create("Another synthetic CA", PostgreSqlFixture.ServerName);
		using AuthorityFile authority = new(other.RootCertificatePem);
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path, withSavedPassword: true);
		await harness.CountingSecrets.SaveAsync(TestDatabases.PasswordOf(profile, endpoint), pg.AppPassword, Token);

		long mark = pg.LogMark;
		DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(DatabaseFailureReason.TlsVerificationFailed, failure.Reason);
		Assert.DoesNotContain("authority of your own", failure.Message, StringComparison.Ordinal, "a file was given, so the message does not tell the person to give one");
		Assert.AreEqual(0, harness.CountingSecrets.Reads);
		await AssertNoneAuthorizedAsync(pg, mark);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Every_authority_in_the_file_counts_and_the_right_one_may_come_last()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using TestPki other = TestPki.Create("Another synthetic CA", PostgreSqlFixture.ServerName);
		using AuthorityFile authority = new(other.RootCertificatePem + "\n" + pg.Pki.RootCertificatePem);
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path);
		harness.Interaction.Answer(pg.AppPassword);

		await using DatabaseConnection connection = await harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token);

		Assert.AreEqual("1", Only(await connection.ExecuteAsync("select 1", cancellationToken: Token)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_name_that_the_certificate_does_not_carry_is_refused_even_when_the_authority_is_right()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path, customize: endpoint => endpoint with { ServerName = "other.filenq.test" });

		long mark = pg.LogMark;
		DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(DatabaseFailureReason.TlsVerificationFailed, failure.Reason);
		Assert.Contains("other.filenq.test", failure.Message, StringComparison.Ordinal);
		Assert.AreEqual(0, harness.Interaction.Questions, "no password is asked for a server that has not proved who it is");
		await AssertNoneAuthorizedAsync(pg, mark);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Without_a_server_name_the_address_that_is_dialed_is_the_name_that_is_checked_and_this_certificate_does_not_carry_it()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path, customize: endpoint => endpoint with { ServerName = null });

		long mark = pg.LogMark;
		DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(DatabaseFailureReason.TlsVerificationFailed, failure.Reason);
		Assert.Contains("127.0.0.1", failure.Message, StringComparison.Ordinal);
		Assert.AreEqual(0, harness.Interaction.Questions);
		await AssertNoneAuthorizedAsync(pg, mark);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_host_name_is_dialed_as_it_stands_while_the_certificate_is_checked_for_the_server_name()
	{
		// localhost is not in the certificate, and the driver resolves it to each address it has: only the server name can make this connection pass.
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path, customize: endpoint => endpoint with { Host = "localhost" });
		harness.Interaction.Answer(pg.AppPassword);

		await using DatabaseConnection connection = await harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token);

		Assert.AreEqual("localhost", connection.Target.Host);
		Assert.AreEqual("1", Only(await connection.ExecuteAsync("select 1", cancellationToken: Token)));

		(HostProfile unnamedProfile, PostgreSqlEndpoint unnamed) = TestDatabases.Direct(pg, authority.Path, customize: endpoint => endpoint with { Host = "localhost", ServerName = null });

		DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => harness.Connector.ConnectPostgreSqlAsync(unnamedProfile, unnamed, cancellationToken: Token));

		Assert.AreEqual(DatabaseFailureReason.TlsVerificationFailed, failure.Reason, "without the server name, localhost is the name that is checked");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_host_name_that_cannot_be_resolved_is_a_failure_to_reach_the_server_whichever_name_is_checked()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DbHarness harness = new();

		foreach (string? serverName in new[] { PostgreSqlFixture.ServerName, null })
		{
			(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path, customize: endpoint => endpoint with { Host = "no-such-host.filenq.invalid", ServerName = serverName });

			DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token));

			Assert.AreEqual(DatabaseFailureReason.ConnectionFailed, failure.Reason, $"server name {serverName}");
			Assert.Contains("no-such-host.filenq.invalid", failure.Message, StringComparison.Ordinal);
		}

		Assert.AreEqual(0, harness.Interaction.Questions);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_database_that_does_not_exist_is_the_servers_own_error_with_its_state_after_a_good_login()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path, customize: endpoint => endpoint with { Database = "no_such_database" });
		harness.Interaction.Answer(pg.AppPassword);

		DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(DatabaseFailureReason.ServerError, failure.Reason);
		Assert.AreEqual("3D000", failure.SqlState, "invalid_catalog_name");
		Assert.Contains("no_such_database", failure.Message, StringComparison.Ordinal);
		Assert.AreEqual("The database server reported an error", DatabaseFailureDescription.Describe(failure).Title);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_port_on_which_nothing_listens_is_a_failure_to_reach_the_server_that_names_the_address()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DbHarness harness = new();
		int port = TestDatabases.ClosedPort();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path, customize: endpoint => endpoint with { Port = port });

		DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(DatabaseFailureReason.ConnectionFailed, failure.Reason);
		Assert.Contains($"127.0.0.1:{port}", failure.Message, StringComparison.Ordinal);
		Assert.AreEqual(0, harness.Interaction.Questions);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_connection_does_not_change_data_unless_it_is_asked_to_and_says_which_it_is()
	{
		string table = "databases_readonly_" + Guid.NewGuid().ToString("N");
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path);
		harness.Interaction.Answer(pg.AppPassword, pg.AppPassword);

		await using (DatabaseConnection readOnly = await harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token))
		{
			Assert.IsFalse(readOnly.AllowsWrites);

			PostgreSqlException refused = await Assert.ThrowsAsync<PostgreSqlException>(() => readOnly.ExecuteAsync($"create table {table} (id int)", cancellationToken: Token));

			Assert.AreEqual("25006", refused.SqlState, "read_only_sql_transaction");
		}

		await using DatabaseConnection writable = await harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, new DatabaseConnectOptions { AllowWrites = true }, Token);

		Assert.IsTrue(writable.AllowsWrites);
		_ = await writable.ExecuteAsync($"create table {table} (id int)", cancellationToken: Token);
		Assert.AreEqual("0", Only(await writable.ExecuteAsync($"select count(*) from {table}", cancellationToken: Token)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Nothing_that_is_secret_or_belongs_to_the_person_is_logged()
	{
		const string Marker = "synthetic_marker_text_in_a_statement";

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem, "synthetic-private-authority-name.pem");
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path);
		harness.Interaction.Answer("Synthetic-Wrong-Typed-1", pg.AppPassword);

		await using DatabaseConnection connection = await harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token);
		_ = await connection.ExecuteAsync($"select '{Marker}'", cancellationToken: Token);

		string log = harness.Logger.AllText;

		Assert.Contains("Connecting to database filenq_test on 127.0.0.1:", log, StringComparison.Ordinal, "the log says what was connected, or the checks below prove nothing");
		Assert.DoesNotContain(pg.AppPassword, log, StringComparison.Ordinal);
		Assert.DoesNotContain("Synthetic-Wrong-Typed-1", log, StringComparison.Ordinal);
		Assert.DoesNotContain(Marker, log, StringComparison.Ordinal, "the text of a statement is not logged");
		Assert.DoesNotContain("synthetic-private-authority-name", log, StringComparison.Ordinal, "the file of authorities is not logged");
		Assert.DoesNotContain(authority.Path, log, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_connection_that_is_disposed_is_closed_at_the_server_is_not_usable_and_disposing_again_does_nothing()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path);
		harness.Interaction.Answer(pg.AppPassword);
		int lost = 0;

		long mark = pg.LogMark;
		DatabaseConnection connection = await harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token);
		connection.Lost += (_, _) => Interlocked.Increment(ref lost);
		Assert.AreEqual("1", Only(await connection.ExecuteAsync("select 1", cancellationToken: Token)));

		await connection.DisposeAsync();
		await connection.DisposeAsync();

		Assert.IsTrue(await pg.WaitForLogAsync("disconnection:", mark, TimeSpan.FromSeconds(10)), "the server did not see the connection close. Log:" + Environment.NewLine + pg.ReadLogSince(mark));
		await Assert.ThrowsAsync<ObjectDisposedException>(() => connection.ExecuteAsync("select 1", cancellationToken: Token));
		Assert.AreEqual(0, lost, "a connection that was closed on purpose was not lost");
	}

	private static string Only(QueryExecutionResult result)
	{
		Assert.HasCount(1, result.ResultSets);
		Assert.HasCount(1, result.ResultSets[0].Rows);
		Assert.HasCount(1, result.ResultSets[0].Rows[0]);

		return result.ResultSets[0].Rows[0][0].Text ?? "<NULL>";
	}

	/// <summary>
	/// Positive control first (the attempt reached the server and the server saw the handshake die), then what matters: nobody was authorized and no password was
	/// checked.
	/// </summary>
	private static async Task AssertNoneAuthorizedAsync(PostgreSqlFixture pg, long mark)
	{
		Assert.IsTrue(
			await pg.WaitForAnyLogAsync(["could not receive data from client", "could not accept SSL connection"], mark, TimeSpan.FromSeconds(10)),
			"the server never noticed the aborted handshake, so the checks below would prove nothing. Log:" + Environment.NewLine + pg.ReadLogSince(mark));

		string log = pg.ReadLogSince(mark);

		Assert.DoesNotContain("connection authorized", log, StringComparison.Ordinal, "the server authorized a connection although verification failed");
		Assert.DoesNotContain("password authentication", log, StringComparison.Ordinal);
	}
}
