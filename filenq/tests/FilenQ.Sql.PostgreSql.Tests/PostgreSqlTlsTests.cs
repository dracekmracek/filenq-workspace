// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Reflection;
using FilenQ.TestSupport;

namespace FilenQ.Sql.PostgreSql.Tests;

[TestClass]
public sealed class PostgreSqlTlsTests
{
	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_verified_session_is_encrypted_and_the_server_says_so()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		long mark = pg.LogMark;

		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));
		PostgreSqlServerInfo info = await session.ConnectAsync(TestContext.CancellationToken);

		Assert.IsNotNull(info.TlsProtocol, "the server must report TLS for this session");
		StringAssert.StartsWith(info.TlsProtocol, "TLSv1.");
		Assert.IsFalse(string.IsNullOrEmpty(info.TlsCipher));
		Assert.IsFalse(string.IsNullOrEmpty(info.ServerVersion));

		// Independent evidence from the server's own log, not from the client's report.
		Assert.IsTrue(
			await pg.WaitForLogAsync("database=filenq_test application_name=FilenQ SSL enabled", mark, TimeSpan.FromSeconds(10)),
			"the server did not log an authorized TLS connection. Log:" + Environment.NewLine + pg.ReadLogSince(mark));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_certificate_from_an_untrusted_authority_is_rejected_before_any_credential_is_requested()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using TestPki other = TestPki.Create("Another synthetic CA", PostgreSqlFixture.ServerName);

		int passwordRequests = 0;
		await using PostgreSqlSession session = PostgreSqlSession.Create(
			PgTest.Options(pg, trust: PgTest.TrustOf(other), onPasswordRequested: () => Interlocked.Increment(ref passwordRequests)));

		long mark = pg.LogMark;
		PostgreSqlException failure = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ConnectAsync(TestContext.CancellationToken));

		Assert.AreEqual(PostgreSqlFailureReason.TlsVerificationFailed, failure.Reason);
		await AssertRejectedWithoutAuthenticationAsync(pg, mark, passwordRequests);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_name_that_is_not_in_the_certificate_is_rejected_even_when_the_authority_is_trusted()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();

		int passwordRequests = 0;
		await using PostgreSqlSession session = PostgreSqlSession.Create(
			PgTest.Options(pg, host: "other.example", onPasswordRequested: () => Interlocked.Increment(ref passwordRequests)));

		long mark = pg.LogMark;
		PostgreSqlException failure = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ConnectAsync(TestContext.CancellationToken));

		Assert.AreEqual(PostgreSqlFailureReason.TlsVerificationFailed, failure.Reason);
		await AssertRejectedWithoutAuthenticationAsync(pg, mark, passwordRequests);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Dialing_an_address_the_certificate_does_not_cover_fails_when_no_logical_name_is_given()
	{
		// The fixture's certificate carries a DNS name only. Without a separate logical host the name check sees 127.0.0.1,
		// which proves the name check is applied to IP addresses too and is what the other tests rely on.
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();

		int passwordRequests = 0;
		PostgreSqlConnectionOptions options = new()
		{
			Host = "127.0.0.1",
			Port = pg.Port,
			Database = PostgreSqlFixture.DatabaseName,
			UserName = PostgreSqlFixture.AppUser,
			PasswordProvider = _ =>
			{
				Interlocked.Increment(ref passwordRequests);
				return ValueTask.FromResult(pg.AppPassword);
			},
			TlsTrust = PgTest.TrustOf(pg.Pki),
		};

		await using PostgreSqlSession session = PostgreSqlSession.Create(options);

		long mark = pg.LogMark;
		PostgreSqlException failure = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ConnectAsync(TestContext.CancellationToken));

		Assert.AreEqual(PostgreSqlFailureReason.TlsVerificationFailed, failure.Reason);
		await AssertRejectedWithoutAuthenticationAsync(pg, mark, passwordRequests);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_host_that_is_dialed_can_differ_from_the_name_that_is_verified()
	{
		// localhost is a name that the certificate does not list and that the driver resolves itself, to each address it has (the server listens on one of them).
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();

		foreach (string connectHost in new[] { "localhost", "127.0.0.1" })
		{
			long mark = pg.LogMark;
			await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, connectHost: connectHost));

			PostgreSqlServerInfo info = await session.ConnectAsync(TestContext.CancellationToken);

			Assert.IsNotNull(info.TlsProtocol, connectHost);
			Assert.AreEqual("42", PgTest.Only(await session.ExecuteAsync("select 6 * 7", cancellationToken: TestContext.CancellationToken)), connectHost);
			Assert.IsTrue(
				await pg.WaitForLogAsync("database=filenq_test application_name=FilenQ SSL enabled", mark, TimeSpan.FromSeconds(10)),
				$"the server did not log an authorized TLS connection for {connectHost}. Log:" + Environment.NewLine + pg.ReadLogSince(mark));
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_host_that_is_dialed_is_never_the_name_that_is_verified()
	{
		// The same dialing as above reaches the server, so what fails here is the check of the name that the certificate must carry.
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();

		int passwordRequests = 0;
		await using PostgreSqlSession session = PostgreSqlSession.Create(
			PgTest.Options(pg, host: "other.example", connectHost: "localhost", onPasswordRequested: () => Interlocked.Increment(ref passwordRequests)));

		long mark = pg.LogMark;
		PostgreSqlException failure = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ConnectAsync(TestContext.CancellationToken));

		Assert.AreEqual(PostgreSqlFailureReason.TlsVerificationFailed, failure.Reason);
		await AssertRejectedWithoutAuthenticationAsync(pg, mark, passwordRequests);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_host_that_cannot_be_resolved_is_a_connection_failure_and_not_a_certificate_failure()
	{
		// The name that is verified would be dialed and fail the certificate check, if the host to dial were ignored: the failure that is expected says which of them was dialed.
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();

		int passwordRequests = 0;
		await using PostgreSqlSession session = PostgreSqlSession.Create(
			PgTest.Options(pg, host: "localhost", connectHost: "no-such-host.filenq.invalid", onPasswordRequested: () => Interlocked.Increment(ref passwordRequests)));

		PostgreSqlException failure = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ConnectAsync(TestContext.CancellationToken));

		Assert.AreEqual(PostgreSqlFailureReason.ConnectionFailed, failure.Reason);
		Assert.AreEqual(0, passwordRequests);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_wrong_password_is_reported_as_authentication_failure_and_never_appears_in_errors_or_logs()
	{
		const string WrongPassword = "Synthetic-Wrong-Password-ZZ9";

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		CapturingLogger logger = new();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, password: WrongPassword, logger: logger));

		PostgreSqlException failure = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ConnectAsync(TestContext.CancellationToken));

		Assert.AreEqual(PostgreSqlFailureReason.AuthenticationFailed, failure.Reason);
		Assert.AreEqual("28P01", failure.SqlState);
		Assert.DoesNotContain(WrongPassword, failure.ToString(), StringComparison.Ordinal, "the exception chain must not contain the password");
		Assert.DoesNotContain(WrongPassword, logger.AllText, StringComparison.Ordinal, "logs must not contain the password");
		StringAssert.Contains(logger.AllText, "AuthenticationFailed", "the failure itself must still be logged, otherwise the assertion above proves nothing");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_cancellation_while_the_password_provider_waits_is_a_cancellation_and_not_a_failed_connection()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		TaskCompletionSource asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
		PostgreSqlConnectionOptions waiting = new()
		{
			Host = PostgreSqlFixture.ServerName,
			ConnectEndpoint = pg.Endpoint,
			Port = pg.Port,
			Database = PostgreSqlFixture.DatabaseName,
			UserName = PostgreSqlFixture.AppUser,
			TlsTrust = PgTest.TrustOf(pg.Pki),
			PasswordProvider = async token =>
			{
				asked.SetResult();
				await Task.Delay(Timeout.Infinite, token);

				return string.Empty;
			},
		};
		await using PostgreSqlSession session = PostgreSqlSession.Create(waiting);
		using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);

		Task<PostgreSqlServerInfo> connecting = session.ConnectAsync(cancellation.Token);

		await asked.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.CancellationToken);
		await cancellation.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(() => connecting);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_correct_password_comes_from_the_provider_for_each_new_connection()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();

		int passwordRequests = 0;
		await using PostgreSqlSession session = PostgreSqlSession.Create(
			PgTest.Options(pg, onPasswordRequested: () => Interlocked.Increment(ref passwordRequests)));

		_ = await session.ConnectAsync(TestContext.CancellationToken);

		Assert.IsGreaterThanOrEqualTo(1, passwordRequests, "authentication must go through the provider; there is nowhere else the password could come from");
	}

	[TestMethod]
	public void No_public_option_can_weaken_certificate_or_name_verification()
	{
		// A design rule, enforced mechanically: if someone adds a "trust anything" switch, this fails and forces a conscious decision.
		string[] forbidden = ["SslMode", "TrustServerCertificate", "Insecure", "SkipVerification", "SkipCertificate", "AcceptAnyCertificate", "DisableTls", "DisableSsl", "NoTls", "ValidationCallback"];

		foreach (Type type in typeof(PostgreSqlSession).Assembly.GetExportedTypes())
		{
			foreach (MemberInfo member in type.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
			{
				foreach (string word in forbidden)
					Assert.DoesNotContain(word, member.Name, StringComparison.OrdinalIgnoreCase, $"{type.Name}.{member.Name} looks like a way to weaken TLS verification");
			}
		}
	}

	[TestMethod]
	public void Options_describe_the_target_without_any_secret()
	{
		PostgreSqlConnectionOptions options = new()
		{
			Host = "db.example.test",
			Port = 6543,
			Database = "sales",
			UserName = "reporter",
			PasswordProvider = _ => ValueTask.FromResult("Synthetic-Secret-QQ1"),
		};

		Assert.AreEqual("reporter@db.example.test:6543/sales", options.ToString());
	}

	[TestMethod]
	public void Invalid_options_are_rejected_before_any_network_use()
	{
		PostgreSqlConnectionOptions Make(string host = "db.example.test", int port = 5432, string database = "d", string user = "u", int maxConnections = 4, TimeSpan? connectTimeout = null, string? connectHost = null, IPEndPoint? connectEndpoint = null)
			=> new()
			{
				Host = host,
				ConnectHost = connectHost,
				ConnectEndpoint = connectEndpoint,
				Port = port,
				Database = database,
				UserName = user,
				MaxConnections = maxConnections,
				ConnectTimeout = connectTimeout ?? TimeSpan.FromSeconds(10),
				PasswordProvider = _ => ValueTask.FromResult("x"),
			};

		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PostgreSqlSession.Create(Make(port: 0)));
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PostgreSqlSession.Create(Make(port: 70_000)));
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PostgreSqlSession.Create(Make(maxConnections: 0)));
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PostgreSqlSession.Create(Make(connectTimeout: TimeSpan.Zero)));
		Assert.ThrowsExactly<ArgumentException>(() => PostgreSqlSession.Create(Make(host: "")));
		Assert.ThrowsExactly<ArgumentException>(() => PostgreSqlSession.Create(Make(host: "db host")));
		Assert.ThrowsExactly<ArgumentException>(() => PostgreSqlSession.Create(Make(database: "d\nx")));
		Assert.ThrowsExactly<ArgumentException>(() => PostgreSqlSession.Create(Make(user: " ")));
		Assert.ThrowsExactly<ArgumentException>(() => PostgreSqlSession.Create(Make(connectHost: "")));
		Assert.ThrowsExactly<ArgumentException>(() => PostgreSqlSession.Create(Make(connectHost: "db host")));
		Assert.ThrowsExactly<ArgumentException>(() => PostgreSqlSession.Create(Make(connectHost: "db\nhost")));
		Assert.ThrowsExactly<ArgumentException>(() => PostgreSqlSession.Create(Make(connectHost: new string('a', 254))));
		Assert.ThrowsExactly<ArgumentException>(() => PostgreSqlSession.Create(Make(connectHost: "10.0.0.5", connectEndpoint: new IPEndPoint(IPAddress.Loopback, 5432))), "where to dial is said twice");
		Assert.ThrowsExactly<ArgumentException>(() => PostgreSqlTlsTrust.CustomRoots([]));
	}

	/// <summary>
	/// Positive control first (the attempt really reached the server and the server saw the handshake die), then the claims
	/// that matter: nobody was authorized, the password provider was never asked for the password, and there was exactly one
	/// connection attempt (no fallback to a weaker transport).
	/// </summary>
	private static async Task AssertRejectedWithoutAuthenticationAsync(PostgreSqlFixture pg, long mark, int passwordRequests)
	{
		// A client that rejects the certificate aborts the connection; depending on platform and TLS library the server words
		// that as a reset or as a failed handshake.
		Assert.IsTrue(
			await pg.WaitForAnyLogAsync(["could not receive data from client", "could not accept SSL connection"], mark, TimeSpan.FromSeconds(10)),
			"the server never noticed the aborted handshake, so the checks below would prove nothing. Log:" + Environment.NewLine + pg.ReadLogSince(mark));

		string log = pg.ReadLogSince(mark);
		Assert.DoesNotContain("connection authorized", log, StringComparison.Ordinal, "the server authorized a connection although verification failed");
		Assert.DoesNotContain("password authentication", log, StringComparison.Ordinal);
		Assert.AreEqual(0, passwordRequests, "the password provider must not be called before the server is verified");
		Assert.AreEqual(1, pg.CountInLog("connection received", mark), "a failed verification must not be retried over another transport. Log:" + Environment.NewLine + log);
	}
}
