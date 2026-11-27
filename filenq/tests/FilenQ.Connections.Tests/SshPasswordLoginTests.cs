// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using FilenQ.Connections.Ssh;
using FilenQ.TestSupport;
using Renci.SshNet;
using static FilenQ.Connections.Tests.SshOracleTestHelpers;

namespace FilenQ.Connections.Tests;

/// <summary>
/// Password login against a server that checks passwords: the throwaway SSH server of <see cref="SshOracleFixture"/> (paramiko). The OpenSSH server of the other tests runs
/// without privileges and cannot check a password, so this is the first evidence that a password that is right logs in at all (docs/KNOWN_LIMITATIONS.md, H1).
/// </summary>
[TestClass]
public sealed class SshPasswordLoginTests
{
	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_correct_password_logs_in_and_the_connection_works()
	{
		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync());

		using SshConnection<SshClient> connection = await ConnectAsync(Options(oracle, new PasswordAuthentication(_ => ValueTask.FromResult<string?>(oracle.Password))), TestContext.CancellationToken);

		Assert.IsTrue(connection.Client.IsConnected);
		Assert.AreEqual("ran:hello\n", Run(connection, "hello"));

		SshOracleEvent attempt = Assert.ContainsSingle(oracle.ReadAttempts().Where(static a => a.Method == "password"));
		Assert.AreEqual(SshOracleFixture.UserName, attempt.User);
		Assert.AreEqual(true, attempt.Accepted);
		Assert.AreEqual(oracle.Password.Length, attempt.Length, "the server received a password as long as the one that was given");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_wrong_password_is_an_authentication_failure_and_no_password_is_logged_or_put_in_the_exception()
	{
		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync());
		const string Wrong = "not the password 4c1e9d";
		CapturingLogger logger = new();

		SshConnectionOptions options = Options(oracle, new PasswordAuthentication(_ => ValueTask.FromResult<string?>(Wrong)), logger);

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(() => ConnectAsync(options, TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.AuthenticationFailed, failure.Reason);
		Assert.IsNotInstanceOfType<SshHostKeyVerificationException>(failure);
		Assert.Contains(SshOracleFixture.UserName, failure.Message, StringComparison.Ordinal);

		string everything = failure + "\n" + string.Join('\n', logger.Messages);
		Assert.DoesNotContain(Wrong, everything, StringComparison.Ordinal);
		Assert.DoesNotContain(oracle.Password, everything, StringComparison.Ordinal);

		SshOracleEvent attempt = Assert.ContainsSingle(oracle.ReadAttempts().Where(static a => a.Method == "password"));
		Assert.AreEqual(false, attempt.Accepted);
		Assert.AreEqual(Wrong.Length, attempt.Length);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_right_password_for_another_user_is_refused()
	{
		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync());

		SshConnectionOptions options = Options(oracle, new PasswordAuthentication(_ => ValueTask.FromResult<string?>(oracle.Password)), userName: "somebody-else");

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(() => ConnectAsync(options, TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.AuthenticationFailed, failure.Reason);

		SshOracleEvent attempt = Assert.ContainsSingle(oracle.ReadAttempts().Where(static a => a.Method == "password"));
		Assert.AreEqual("somebody-else", attempt.User);
		Assert.AreEqual(false, attempt.Accepted);
	}

	[TestMethod]
	[DataRow("pässwörd with spaces")]
	[DataRow("日本語のパスワード")]
	[DataRow("emoji \U0001F510 password")]
	[DataRow("  leading and trailing  ")]
	[DataRow("quote\"back\\slash'dollar$percent%")]
	[DataRow("Zażółć gęślą jaźń")]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_password_reaches_the_server_exactly_as_it_was_given(string password)
	{
		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(new SshOracleOptions { Password = password }));

		using SshConnection<SshClient> connection = await ConnectAsync(Options(oracle, new PasswordAuthentication(_ => ValueTask.FromResult<string?>(password))), TestContext.CancellationToken);

		Assert.IsTrue(connection.Client.IsConnected);
		Assert.AreEqual(true, Assert.ContainsSingle(oracle.ReadAttempts().Where(static a => a.Method == "password")).Accepted);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_very_long_password_reaches_the_server_exactly()
	{
		string password = new string('x', 1024) + "end";

		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(new SshOracleOptions { Password = password }));

		using SshConnection<SshClient> connection = await ConnectAsync(Options(oracle, new PasswordAuthentication(_ => ValueTask.FromResult<string?>(password))), TestContext.CancellationToken);

		Assert.IsTrue(connection.Client.IsConnected);
		Assert.AreEqual(password.Length, Assert.ContainsSingle(oracle.ReadAttempts().Where(static a => a.Method == "password")).Length);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_password_is_asked_for_again_for_every_connection()
	{
		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync());
		int asked = 0;

		// The first password is wrong, the second is right: what a user does who mistyped and tries again.
		PasswordAuthentication authentication = new(_ => ValueTask.FromResult<string?>(++asked is 1 ? "mistyped" : oracle.Password));
		SshConnectionOptions options = Options(oracle, authentication);

		await Assert.ThrowsAsync<SshConnectionFailedException>(() => ConnectAsync(options, TestContext.CancellationToken));
		using SshConnection<SshClient> connection = await ConnectAsync(options, TestContext.CancellationToken);

		Assert.AreEqual(2, asked);
		Assert.IsTrue(connection.Client.IsConnected);
		CollectionAssert.AreEqual(new[] { false, true }, oracle.ReadAttempts().Where(static a => a.Method == "password").Select(static a => a.Accepted ?? false).ToArray());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_pinned_fingerprint_that_does_not_match_stops_the_login_before_the_password_is_sent()
	{
		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync());
		string other = "SHA256:" + new string('A', 43);

		SshConnectionOptions options = Options(oracle, new PasswordAuthentication(_ => ValueTask.FromResult<string?>(oracle.Password)), pins: [other]);

		await Assert.ThrowsAsync<SshHostKeyVerificationException>(() => ConnectAsync(options, TestContext.CancellationToken));

		Assert.IsTrue(await oracle.WaitForDisconnectsAsync(1, TimeSpan.FromSeconds(10)), "the server never saw the connection end");
		Assert.DoesNotContain(static a => a.Method == "password", oracle.ReadAttempts(), "the password was offered to a server that was not the pinned one");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_password_login_that_waits_for_a_slow_server_can_be_canceled_at_once()
	{
		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(new SshOracleOptions { AuthenticationDelay = TimeSpan.FromSeconds(20) }));

		SshConnectionOptions options = Options(oracle, new PasswordAuthentication(_ => ValueTask.FromResult<string?>(oracle.Password)), connectTimeout: TimeSpan.FromSeconds(60));
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		cancel.CancelAfter(TimeSpan.FromMilliseconds(500));

		Stopwatch watch = Stopwatch.StartNew();

		await Assert.ThrowsAsync<OperationCanceledException>(() => ConnectAsync(options, cancel.Token));

		Assert.IsLessThan(TimeSpan.FromSeconds(10), watch.Elapsed, "canceling did not end the wait for the server");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_does_not_answer_the_login_ends_with_the_connect_timeout()
	{
		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(new SshOracleOptions { AuthenticationDelay = TimeSpan.FromSeconds(30) }));

		SshConnectionOptions options = Options(oracle, new PasswordAuthentication(_ => ValueTask.FromResult<string?>(oracle.Password)), connectTimeout: TimeSpan.FromSeconds(2));

		Stopwatch watch = Stopwatch.StartNew();
		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(() => ConnectAsync(options, TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.ConnectTimeout, failure.Reason);
		Assert.IsLessThan(TimeSpan.FromSeconds(20), watch.Elapsed, "the timeout did not apply to the login");
	}
}
