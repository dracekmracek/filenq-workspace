// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net.Sockets;
using System.Text;
using FilenQ.Connections.Agent;
using FilenQ.Connections.Ssh;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.TestSupport;
using static FilenQ.Remote.Tests.QuestionsTestHelpers;

namespace FilenQ.Remote.Tests;

/// <summary>
/// Logins that a server wants in two steps, a password, a key or an agent and then a code (<see cref="SshEndpoint.ThenQuestions"/>), opened through the connector against the throwaway SSH
/// server of <see cref="SshOracleFixture"/> (paramiko; the OpenSSH server of the other tests runs without privileges and cannot ask). In which order the server hears the parts, what the
/// person is asked and how often, what a refused password does before the questions and what a refused code does after them, and that a server that does not ask is not answered.
/// </summary>
[TestClass]
public sealed class RemoteConnectorCombinedLoginTests
{
	private const string Code = "731904";
	private const string Wrong = "wrong-canary-8d2a";

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_password_and_then_the_code_log_in_in_that_order_and_each_is_asked_once()
	{
		await using TcpEchoServer echo = new();
		await using SshOracleFixture oracle = await StartAsync(PasswordThenCode());
		Harness harness = new();
		harness.Interaction.OnPassword = _ => oracle.Password;
		harness.Interaction.OnQuestions = _ => [Code];
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(oracle, customize: context => context.Base with { Authentication = SshAuthMethod.Password, ThenQuestions = true });

		await using SshTunnel tunnel = await harness.Connector.ConnectTunnelAsync(profile, endpoint, "127.0.0.1", echo.Port, Token);

		PasswordPrompt password = Assert.ContainsSingle(harness.Interaction.PasswordPrompts);
		Assert.IsFalse(password.PreviousWasRefused);
		QuestionsPrompt questions = Assert.ContainsSingle(harness.Interaction.QuestionsPrompts);
		Assert.AreEqual("Enter the code from your app.", questions.Request.Instruction);
		Assert.AreEqual(2, harness.Interaction.Questions, "the key of the server is pinned and the account is known: nothing but the password and the code was asked");

		CollectionAssert.AreEqual(new[] { "password", "keyboard-interactive" }, AcceptedMethods(oracle));
		Assert.AreEqual("both parts", await EchoAsync(tunnel, "both parts", Token));
		ServerAssert.NoSecretIsIn(string.Empty, harness.Logger.All, privatePath: null, oracle.Password, Code);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_key_and_then_the_code_log_in_in_that_order_and_nothing_but_the_code_is_asked()
	{
		using TempDirectory directory = new("filenq-combined-login");
		AgentTestKey key = await Integration.GenerateKeyAsync(directory.Path, "client", "ed25519");
		await using TcpEchoServer echo = new();
		await using SshOracleFixture oracle = await StartAsync(KeyThenCode(key));
		Harness harness = new();
		harness.Interaction.OnQuestions = _ => [Code];
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(oracle, customize: context => context.Base with { Authentication = SshAuthMethod.PrivateKey, PrivateKeyPath = key.PrivatePath, ThenQuestions = true });

		await using SshTunnel tunnel = await harness.Connector.ConnectTunnelAsync(profile, endpoint, "127.0.0.1", echo.Port, Token);

		Assert.ContainsSingle(harness.Interaction.QuestionsPrompts);
		Assert.AreEqual(1, harness.Interaction.Questions, "an unencrypted key and a pinned server: only the code was asked");
		Assert.AreEqual(0, harness.CountingSecrets.Reads);

		CollectionAssert.AreEqual(new[] { "publickey", "keyboard-interactive" }, AcceptedMethods(oracle));
		Assert.AreEqual(key.Public.FingerprintSha256, oracle.ReadAttempts().First(static a => a.Method == "publickey").Fingerprint);
		Assert.AreEqual("key and code", await EchoAsync(tunnel, "key and code", Token));
		ServerAssert.NoSecretIsIn(string.Empty, harness.Logger.All, key.PrivatePath, Code);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_key_of_an_agent_and_then_the_code_log_in_and_the_private_key_is_never_read()
	{
		await using SshAgentFixture agent = await Integration.RequireAsync(() => SshAgentFixture.StartAsync());
		AgentTestKey key = await Integration.GenerateKeyAsync(agent.Folder, "from-agent", "ed25519");
		await agent.AddAsync(key.PrivatePath);
		await using TcpEchoServer echo = new();
		await using SshOracleFixture oracle = await StartAsync(KeyThenCode(key));
		Harness harness = new(agent: new UnixSocketAgentTransport(agent.SocketPath));
		harness.Interaction.OnQuestions = _ => [Code];
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(oracle, customize: context => context.Base with { Authentication = SshAuthMethod.Agent, ThenQuestions = true });

		await using SshTunnel tunnel = await harness.Connector.ConnectTunnelAsync(profile, endpoint, "127.0.0.1", echo.Port, Token);

		Assert.AreEqual(1, harness.Interaction.Questions);
		Assert.AreEqual(0, harness.CountingSecrets.Reads, "an agent holds the key, so nothing secret is read");
		CollectionAssert.AreEqual(new[] { "publickey", "keyboard-interactive" }, AcceptedMethods(oracle));
		Assert.AreEqual("agent and code", await EchoAsync(tunnel, "agent and code", Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_code_that_the_server_refuses_after_the_password_was_taken_is_a_refused_login_and_neither_is_asked_again()
	{
		await using SshOracleFixture oracle = await StartAsync(PasswordThenCode());
		Harness harness = new();
		harness.Interaction.OnPassword = _ => oracle.Password;
		harness.Interaction.OnQuestions = _ => [Wrong];
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(oracle, customize: context => context.Base with { Authentication = SshAuthMethod.Password, ThenQuestions = true });

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectTunnelAsync(profile, endpoint, "127.0.0.1", 5432, Token));

		Assert.AreEqual(RemoteConnectionFailure.AuthenticationFailed, failure.Reason);
		Assert.ContainsSingle(harness.Interaction.PasswordPrompts, "the password was taken, so it was not what the server refused, and it is not asked for again");
		Assert.ContainsSingle(harness.Interaction.QuestionsPrompts, "a code is good once");
		Assert.AreEqual(false, Assert.ContainsSingle(oracle.ReadEvents().Where(static e => e.Event == "answer")).Accepted);
		CollectionAssert.AreEqual(new[] { "password" }, AcceptedMethods(oracle), "the server took the password and never took the code");
		ServerAssert.NoSecretIsIn(failure.ToString(), harness.Logger.All, privatePath: null, oracle.Password, Wrong);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_password_that_the_server_refuses_is_asked_for_again_before_any_question_is_put()
	{
		await using TcpEchoServer echo = new();
		await using SshOracleFixture oracle = await StartAsync(PasswordThenCode());
		Harness harness = new();
		int typed = 0;
		harness.Interaction.OnPassword = _ => ++typed == 1 ? "wrong-password-canary-3e7b" : oracle.Password;
		harness.Interaction.OnQuestions = _ => [Code];
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(oracle, customize: context => context.Base with { Authentication = SshAuthMethod.Password, ThenQuestions = true });

		await using SshTunnel tunnel = await harness.Connector.ConnectTunnelAsync(profile, endpoint, "127.0.0.1", echo.Port, Token);

		Assert.HasCount(2, harness.Interaction.PasswordPrompts);
		Assert.IsFalse(harness.Interaction.PasswordPrompts[0].PreviousWasRefused);
		Assert.IsTrue(harness.Interaction.PasswordPrompts[1].PreviousWasRefused, "the person is told that the first one was refused");
		Assert.ContainsSingle(harness.Interaction.QuestionsPrompts, "the questions are put only on the connection that the password got through");
		CollectionAssert.AreEqual(new[] { false, true, true }, oracle.ReadAttempts().Where(static a => a.Method is "password" or "keyboard-interactive").Select(static a => a.Accepted == true).ToArray());
		Assert.AreEqual("second try", await EchoAsync(tunnel, "second try", Token));
		ServerAssert.NoSecretIsIn(string.Empty, harness.Logger.All, privatePath: null, "wrong-password-canary-3e7b", oracle.Password, Code);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_person_who_declines_the_code_after_the_key_ends_the_connection_without_an_error_and_sends_nothing()
	{
		using TempDirectory directory = new("filenq-combined-login");
		AgentTestKey key = await Integration.GenerateKeyAsync(directory.Path, "client", "ed25519");
		await using SshOracleFixture oracle = await StartAsync(KeyThenCode(key));
		Harness harness = new();
		harness.Interaction.OnQuestions = _ => null;
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(oracle, customize: context => context.Base with { Authentication = SshAuthMethod.PrivateKey, PrivateKeyPath = key.PrivatePath, ThenQuestions = true });

		OperationCanceledException canceled = await Assert.ThrowsAsync<OperationCanceledException>(() => harness.Connector.ConnectTunnelAsync(profile, endpoint, "127.0.0.1", 5432, Token));

		Assert.AreEqual("The question for the login questions was canceled.", canceled.Message);
		Assert.ContainsSingle(harness.Interaction.QuestionsPrompts, "a no is not asked again");
		Assert.IsTrue(await oracle.WaitForDisconnectsAsync(1, TimeSpan.FromSeconds(10)), "the connection did not end");
		Assert.IsEmpty(oracle.ReadEvents().Where(static e => e.Event == "answer"), "declining sends nothing to the server");
		Assert.IsEmpty(harness.Interaction.PasswordPrompts);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_key_that_the_server_refuses_ends_the_login_before_the_questions()
	{
		using TempDirectory directory = new("filenq-combined-login");
		AgentTestKey authorized = await Integration.GenerateKeyAsync(directory.Path, "authorized", "ed25519");
		AgentTestKey other = await Integration.GenerateKeyAsync(directory.Path, "other", "ed25519");
		await using SshOracleFixture oracle = await StartAsync(KeyThenCode(authorized));
		Harness harness = new();
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(oracle, customize: context => context.Base with { Authentication = SshAuthMethod.PrivateKey, PrivateKeyPath = other.PrivatePath, ThenQuestions = true });

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectTunnelAsync(profile, endpoint, "127.0.0.1", 5432, Token));

		Assert.AreEqual(RemoteConnectionFailure.AuthenticationFailed, failure.Reason);
		Assert.AreEqual(0, harness.Interaction.Questions, "nobody is asked for a code to a server that did not take the key");
		Assert.IsEmpty(oracle.ReadEvents().Where(static e => e.Event is "query" or "answer"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_wants_only_the_key_is_not_asked_for_a_code_that_it_never_asks_for()
	{
		using TempDirectory directory = new("filenq-combined-login");
		AgentTestKey key = await Integration.GenerateKeyAsync(directory.Path, "client", "ed25519");
		await using TcpEchoServer echo = new();
		await using SshOracleFixture oracle = await StartAsync(new SshOracleOptions { Steps = [["publickey"]], AuthorizedKeys = [key.PublicLine], Forwarding = true });
		Harness harness = new();
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(oracle, customize: context => context.Base with { Authentication = SshAuthMethod.PrivateKey, PrivateKeyPath = key.PrivatePath, ThenQuestions = true });

		await using SshTunnel tunnel = await harness.Connector.ConnectTunnelAsync(profile, endpoint, "127.0.0.1", echo.Port, Token);

		Assert.AreEqual(0, harness.Interaction.Questions);
		CollectionAssert.AreEqual(new[] { "publickey" }, AcceptedMethods(oracle));
		Assert.AreEqual("key only", await EchoAsync(tunnel, "key only", Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_takes_the_key_or_a_code_gets_the_key_and_the_person_is_not_asked_for_a_code_that_is_not_needed()
	{
		using TempDirectory directory = new("filenq-combined-login");
		AgentTestKey key = await Integration.GenerateKeyAsync(directory.Path, "client", "ed25519");
		await using TcpEchoServer echo = new();
		await using SshOracleFixture oracle = await StartAsync(new SshOracleOptions
		{
			Steps = [["publickey", "keyboard-interactive"]],
			AuthorizedKeys = [key.PublicLine],
			KeyboardInteractive = [Round(string.Empty, string.Empty, new SshOraclePrompt("Verification code: ", true, Code))],
			Forwarding = true,
		});
		Harness harness = new();
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(oracle, customize: context => context.Base with { Authentication = SshAuthMethod.PrivateKey, PrivateKeyPath = key.PrivatePath, ThenQuestions = true });

		await using SshTunnel tunnel = await harness.Connector.ConnectTunnelAsync(profile, endpoint, "127.0.0.1", echo.Port, Token);

		Assert.AreEqual(0, harness.Interaction.Questions, "the first login is tried first, and it was enough");
		CollectionAssert.AreEqual(new[] { "publickey" }, AcceptedMethods(oracle));
		Assert.AreEqual("key was enough", await EchoAsync(tunnel, "key was enough", Token));
	}

	private static SshOracleOptions PasswordThenCode()
		=> new()
		{
			Steps = [["password"], ["keyboard-interactive"]],
			KeyboardInteractive = [Round(string.Empty, "Enter the code from your app.", new SshOraclePrompt("Verification code: ", true, Code))],
			Forwarding = true,
		};

	private static SshOracleOptions KeyThenCode(AgentTestKey key)
		=> new()
		{
			Steps = [["publickey"], ["keyboard-interactive"]],
			AuthorizedKeys = [key.PublicLine],
			KeyboardInteractive = [Round(string.Empty, string.Empty, new SshOraclePrompt("Verification code: ", true, Code))],
			Forwarding = true,
		};

	/// <summary>The methods that the server took, in the order in which it took them.</summary>
	private static string?[] AcceptedMethods(SshOracleFixture oracle)
		=> [.. oracle.ReadAttempts().Where(static a => a.Accepted == true).Select(static a => a.Method)];

	private static async Task<string> EchoAsync(SshTunnel tunnel, string text, CancellationToken cancellationToken)
	{
		using TcpClient client = new();
		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

		timeout.CancelAfter(TimeSpan.FromSeconds(30));
		await client.ConnectAsync(tunnel.LocalEndPoint, timeout.Token);

		NetworkStream stream = client.GetStream();
		byte[] sent = Encoding.UTF8.GetBytes(text);
		byte[] received = new byte[sent.Length];

		await stream.WriteAsync(sent, timeout.Token);
		await stream.ReadExactlyAsync(received, timeout.Token);

		return Encoding.UTF8.GetString(received);
	}
}
