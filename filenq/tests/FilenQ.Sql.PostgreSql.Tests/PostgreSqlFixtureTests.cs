// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.TestSupport;

namespace FilenQ.Sql.PostgreSql.Tests;

/// <summary>
/// Tests of the PostgreSQL fixture, using <c>psql</c> (libpq, a different TLS stack from .NET) as an independent oracle.
/// They pin down what a correct client must be able to do and what the server must refuse, so a later failure in the
/// code under test cannot be blamed on a misconfigured fixture, and a test that expects a rejection is meaningful.
/// </summary>
[TestClass]
public sealed class PostgreSqlFixtureTests
{
	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_client_that_verifies_certificate_and_name_connects_over_TLS()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();

		string output = await pg.RunPsqlAsync(
			"select ssl from pg_stat_ssl where pid = pg_backend_pid()",
			user: PostgreSqlFixture.AppUser,
			database: PostgreSqlFixture.DatabaseName);

		Assert.AreEqual("t", output.Trim(), "the server must report this very session as encrypted");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Plain_text_connections_are_rejected_by_the_server()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();

		InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
			pg.RunPsqlAsync("select 1", sslMode: "disable", user: PostgreSqlFixture.AppUser, database: PostgreSqlFixture.DatabaseName));

		StringAssert.Contains(failure.Message, "no encryption");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_wrong_password_is_rejected_by_the_server()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();

		InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
			pg.RunPsqlAsync("select 1", user: PostgreSqlFixture.AppUser, password: "not-the-password", database: PostgreSqlFixture.DatabaseName));

		StringAssert.Contains(failure.Message, "password authentication failed");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Verification_fails_for_a_name_that_is_not_in_the_certificate()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();

		InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
			pg.RunPsqlAsync("select 1", user: PostgreSqlFixture.AppUser, database: PostgreSqlFixture.DatabaseName, serverName: "other.example"));

		StringAssert.Contains(failure.Message, "does not match host name");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Verification_fails_when_the_certificate_is_not_signed_by_a_trusted_authority()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();

		using TempDirectory directory = new("filenq-otherca");
		using TestPki unrelated = TestPki.Create("Some other synthetic CA", PostgreSqlFixture.ServerName);
		string otherRoot = directory.Combine("other-root.crt");
		await File.WriteAllTextAsync(otherRoot, unrelated.RootCertificatePem, TestContext.CancellationToken);

		InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
			pg.RunPsqlAsync("select 1", user: PostgreSqlFixture.AppUser, database: PostgreSqlFixture.DatabaseName, rootCertificatePath: otherRoot));

		StringAssert.Contains(failure.Message, "certificate verify failed");
	}
}
