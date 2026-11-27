// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using FilenQ.TestSupport;
using Renci.SshNet;
using static FilenQ.Connections.Tests.SshOracleTestHelpers;

namespace FilenQ.Connections.Tests;

/// <summary>
/// The time that a login may take when a person answers its questions (<see cref="SshConnectionOptions.LoginTimeout"/>): it is longer than the connect timeout, it starts only when the
/// server has spoken, and the connection goes back to the connect timeout when the login is over.
/// </summary>
[TestClass]
public sealed class SshLoginTimeoutTests
{
	private const string Secret = "tr0ub4dor&3-canary";

	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[DataRow(10.0, 5.0, true)]
	[DataRow(10.0, 9.999, true)]
	[DataRow(10.0, 10.0, false)]
	[DataRow(10.0, 300.0, false)]
	[DataRow(10.0, 300.001, true)]
	public void The_login_timeout_is_at_least_the_connect_timeout_and_at_most_five_minutes(double connectSeconds, double loginSeconds, bool refused)
	{
		SshConnectionOptions options = WithoutServer(TimeSpan.FromSeconds(connectSeconds), TimeSpan.FromSeconds(loginSeconds));

		if (refused)
			Assert.AreEqual("LoginTimeout", Assert.Throws<ArgumentOutOfRangeException>(options.Validate).ParamName);
		else
			options.Validate();
	}

	[TestMethod]
	public void Without_a_login_timeout_the_connect_timeout_is_the_limit_of_the_whole_login()
	{
		SshConnectionOptions options = WithoutServer(TimeSpan.FromSeconds(15), null);

		Assert.IsNull(options.LoginTimeout);
		Assert.IsNull(new SshConnectionOptions { Host = "h", UserName = "u", Authentication = options.Authentication, HostKeys = options.HostKeys }.LoginTimeout, "the default is no login timeout");
		options.Validate();
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_person_who_takes_longer_than_the_connect_timeout_can_log_in_within_the_login_timeout_and_the_connection_goes_back_to_the_connect_timeout()
	{
		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(Question()));

		// The same person, who needs three seconds, fails when only the connect timeout of one second is there: so the three seconds are really longer than it.
		SshConnectionFailedException refused = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => ConnectAsync(Options(oracle, TakingSeconds(3), connectTimeout: TimeSpan.FromSeconds(1)), TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.ConnectTimeout, refused.Reason);

		using SshConnection<SshClient> connection = await ConnectAsync(
			Options(oracle, TakingSeconds(3), connectTimeout: TimeSpan.FromSeconds(1), loginTimeout: TimeSpan.FromSeconds(30)),
			TestContext.CancellationToken);

		Assert.AreEqual("ran:hi\n", Run(connection, "hi"));
		Assert.AreEqual(TimeSpan.FromSeconds(1), connection.Client.ConnectionInfo.Timeout, "once the login is accepted the connection waits as long as every other connection does");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_login_timeout_ends_a_login_that_takes_longer_and_the_responder_is_told()
	{
		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(Question()));
		CancellationToken seenToken = default;

		KeyboardInteractiveAuthentication nobody = new(async (_, token) =>
		{
			seenToken = token;
			await Task.Delay(Timeout.Infinite, token);

			return null;
		});

		Stopwatch watch = Stopwatch.StartNew();
		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => ConnectAsync(Options(oracle, nobody, connectTimeout: TimeSpan.FromSeconds(1), loginTimeout: TimeSpan.FromSeconds(3)), TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.ConnectTimeout, failure.Reason);
		Assert.IsGreaterThan(TimeSpan.FromSeconds(2.5), watch.Elapsed, "the login was given the login timeout of three seconds, not the connect timeout of one");
		Assert.IsLessThan(TimeSpan.FromSeconds(30), watch.Elapsed);
		Assert.IsTrue(await TestWait.UntilAsync(() => seenToken.IsCancellationRequested, TimeSpan.FromSeconds(10)), "the responder was not told that the attempt had ended");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_login_timeout_does_not_lengthen_the_wait_for_a_server_that_says_nothing()
	{
		// The server stays silent for four seconds after it was reached. With the login timeout from the start of the connection, this login would succeed after the four seconds.
		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(Question() with { StartupDelay = TimeSpan.FromSeconds(4) }));

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => ConnectAsync(Options(oracle, TakingSeconds(0), connectTimeout: TimeSpan.FromSeconds(1), loginTimeout: TimeSpan.FromSeconds(30)), TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.ConnectTimeout, failure.Reason, "a server that does not speak is given up on after the connect timeout, whatever the login timeout is");
	}

	private static SshOracleOptions Question()
		=> KeyboardInteractive(Round(string.Empty, string.Empty, new SshOraclePrompt("Password: ", false, Secret)));

	private static KeyboardInteractiveAuthentication TakingSeconds(int seconds)
		=> new(async (_, token) =>
		{
			if (seconds > 0)
				await Task.Delay(TimeSpan.FromSeconds(seconds), token);

			return [Secret];
		});

	private static SshConnectionOptions WithoutServer(TimeSpan connectTimeout, TimeSpan? loginTimeout)
		=> new()
		{
			Host = "server.example.test",
			UserName = "tester",
			Authentication = new PasswordAuthentication(static _ => ValueTask.FromResult<string?>("not used")),
			HostKeys = new InMemoryHostKeyStore(),
			ConnectTimeout = connectTimeout,
			LoginTimeout = loginTimeout,
		};
}
