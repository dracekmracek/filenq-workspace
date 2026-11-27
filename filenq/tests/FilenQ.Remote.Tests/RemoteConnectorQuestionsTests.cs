// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net.Sockets;
using System.Text;
using FilenQ.Connections.Ssh;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.TestSupport;
using static FilenQ.Remote.Tests.QuestionsTestHelpers;

namespace FilenQ.Remote.Tests;

/// <summary>
/// Logins in which the server asks questions (keyboard-interactive), opened through the connector against the throwaway SSH server of <see cref="SshOracleFixture"/> (paramiko, a second
/// implementation of the protocol; the OpenSSH server of the other tests runs without privileges and cannot ask). What the person is asked, in which order, what is kept of the answers
/// (nothing), what a refusal and a wrong answer do, and that a jump host and the server behind it each ask for themselves. The forward of a tunnel is the session that is opened,
/// because the server relays it to an echo server and so proves that the login really went through.
/// </summary>
[TestClass]
public sealed class RemoteConnectorQuestionsTests
{
	private const string Code = "492817";
	private const string Wrong = "wrong-canary-5c1e";

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_question_of_the_server_is_put_to_the_person_with_the_server_the_account_and_the_profile_and_the_forward_opens()
	{
		await using TcpEchoServer echo = new();
		await using SshOracleFixture oracle = await StartAsync(Asking(Round("Two-step login", "Enter the code from your app.", new SshOraclePrompt("Verification code: ", true, Code))));
		Harness harness = new();
		harness.Interaction.OnQuestions = _ => [Code];
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(oracle);

		await using SshTunnel tunnel = await harness.Connector.ConnectTunnelAsync(profile, endpoint, "127.0.0.1", echo.Port, Token);

		QuestionsPrompt prompt = Assert.ContainsSingle(harness.Interaction.QuestionsPrompts);
		Assert.AreEqual(TestProfiles.EndpointOf(oracle), prompt.Endpoint);
		Assert.AreEqual(SshOracleFixture.UserName, prompt.UserName);
		Assert.AreEqual(TestProfiles.ProfileName, prompt.ProfileName);
		Assert.AreEqual(1, prompt.Request.Round);
		Assert.AreEqual("Enter the code from your app.", prompt.Request.Instruction);
		Assert.AreEqual(new KeyboardInteractivePrompt("Verification code: ", true), Assert.ContainsSingle(prompt.Request.Prompts));
		Assert.AreEqual(1, harness.Interaction.Questions, "the key is pinned and the account is known: nothing else was asked");

		Assert.AreEqual(SshTunnelState.Running, tunnel.State);
		Assert.AreEqual("through the login that asked", await EchoAsync(tunnel, "through the login that asked", Token));
		Assert.AreEqual(true, Assert.ContainsSingle(oracle.ReadEvents().Where(static e => e.Event == "answer")).Accepted);
		ServerAssert.NoSecretIsIn(string.Empty, harness.Logger.All, privatePath: null, Code);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_asks_in_several_rounds_is_answered_one_round_at_a_time()
	{
		await using TcpEchoServer echo = new();
		await using SshOracleFixture oracle = await StartAsync(Asking(
			Round("password", "Password check.", new SshOraclePrompt("Password: ", false, "pw-canary-77")),
			Round("code", "Second factor.", new SshOraclePrompt("Code: ", true, Code))));
		Harness harness = new();
		harness.Interaction.OnQuestions = prompt => prompt.Request.Round == 1 ? ["pw-canary-77"] : [Code];
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(oracle);

		await using SshTunnel tunnel = await harness.Connector.ConnectTunnelAsync(profile, endpoint, "127.0.0.1", echo.Port, Token);

		Assert.HasCount(2, harness.Interaction.QuestionsPrompts);
		Assert.AreEqual(1, harness.Interaction.QuestionsPrompts[0].Request.Round);
		Assert.AreEqual("Password check.", harness.Interaction.QuestionsPrompts[0].Request.Instruction);
		Assert.AreEqual(new KeyboardInteractivePrompt("Password: ", false), Assert.ContainsSingle(harness.Interaction.QuestionsPrompts[0].Request.Prompts), "a password is not to be shown while it is typed");
		Assert.AreEqual(2, harness.Interaction.QuestionsPrompts[1].Request.Round);
		Assert.AreEqual(new KeyboardInteractivePrompt("Code: ", true), Assert.ContainsSingle(harness.Interaction.QuestionsPrompts[1].Request.Prompts));
		Assert.AreEqual("both rounds", await EchoAsync(tunnel, "both rounds", Token));
		ServerAssert.NoSecretIsIn(string.Empty, harness.Logger.All, privatePath: null, "pw-canary-77", Code);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_person_who_declines_the_questions_ends_the_connection_without_an_error_and_nothing_is_sent_to_the_server()
	{
		await using SshOracleFixture oracle = await StartAsync(Asking(Round(string.Empty, string.Empty, new SshOraclePrompt("Code: ", true, Code))));
		Harness harness = new();
		harness.Interaction.OnQuestions = _ => null;
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(oracle);

		OperationCanceledException canceled = await Assert.ThrowsAsync<OperationCanceledException>(() => harness.Connector.ConnectTunnelAsync(profile, endpoint, "127.0.0.1", 5432, Token));

		Assert.AreEqual("The question for the login questions was canceled.", canceled.Message);
		Assert.Contains("canceled the question for the login questions", harness.Logger.All, "the log says that the person said no, and not that the server failed");
		Assert.HasCount(1, harness.Interaction.QuestionsPrompts, "a no is not asked again");
		Assert.IsTrue(await oracle.WaitForDisconnectsAsync(1, TimeSpan.FromSeconds(10)), "the connection did not end");
		Assert.IsEmpty(oracle.ReadEvents().Where(static e => e.Event == "answer"), "declining sends nothing to the server");
		Assert.IsEmpty(harness.Interaction.PasswordPrompts, "and a person who declined is not asked for a password instead");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Answers_that_the_server_refuses_end_the_connection_as_a_refused_login_and_the_person_is_not_asked_again()
	{
		await using SshOracleFixture oracle = await StartAsync(Asking(Round(string.Empty, string.Empty, new SshOraclePrompt("Code: ", true, Code))));
		Harness harness = new();
		harness.Interaction.OnQuestions = _ => [Wrong];
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(oracle);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectTunnelAsync(profile, endpoint, "127.0.0.1", 5432, Token));

		Assert.AreEqual(RemoteConnectionFailure.AuthenticationFailed, failure.Reason);
		Assert.AreEqual(TestProfiles.EndpointOf(oracle), failure.Endpoint);
		Assert.HasCount(1, harness.Interaction.QuestionsPrompts, "a code is good once, so the same questions are not put again as a password is");
		Assert.IsEmpty(harness.Interaction.PasswordPrompts);
		Assert.AreEqual(false, Assert.ContainsSingle(oracle.ReadEvents().Where(static e => e.Event == "answer")).Accepted);
		ServerAssert.NoSecretIsIn(failure.ToString(), harness.Logger.All, privatePath: null, Wrong);
		Assert.AreEqual("The server refused the login", RemoteFailureDescription.Describe(failure).Title);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Every_connection_of_the_login_asks_again_because_what_was_typed_is_never_kept()
	{
		await using TcpEchoServer echo = new();
		await using SshOracleFixture oracle = await StartAsync(Asking(Round(string.Empty, string.Empty, new SshOraclePrompt("Code: ", true, Code))));
		Harness harness = new();
		harness.Interaction.OnQuestions = _ => [Code];
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(oracle);

		await using SshTunnel first = await harness.Connector.ConnectTunnelAsync(profile, endpoint, "127.0.0.1", echo.Port, Token);
		await using SshTunnel second = await harness.Connector.ConnectTunnelAsync(profile, endpoint, "127.0.0.1", echo.Port, Token);

		Assert.HasCount(2, harness.Interaction.QuestionsPrompts, "each connection logs in on its own, and the code of the first is spent");
		Assert.AreEqual(0, harness.CountingSecrets.Reads, "nothing is read from the secret store for questions that a server asks");
		Assert.AreEqual("two", await EchoAsync(second, "two", Token));
		Assert.AreEqual("one", await EchoAsync(first, "one", Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_account_is_asked_for_first_when_the_login_has_none_and_the_questions_are_put_for_that_account()
	{
		await using TcpEchoServer echo = new();
		await using SshOracleFixture oracle = await StartAsync(Asking(Round(string.Empty, string.Empty, new SshOraclePrompt("Code: ", true, Code))));
		List<string> order = [];
		Harness harness = new();
		harness.Interaction.OnUserName = _ =>
		{
			order.Add("account");

			return SshOracleFixture.UserName;
		};
		harness.Interaction.OnQuestions = _ =>
		{
			order.Add("questions");

			return [Code];
		};
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(oracle, customize: context => context.Base with { UserName = null });

		await using SshTunnel tunnel = await harness.Connector.ConnectTunnelAsync(profile, endpoint, "127.0.0.1", echo.Port, Token);

		CollectionAssert.AreEqual(new[] { "account", "questions" }, order);
		Assert.AreEqual(SshOracleFixture.UserName, Assert.ContainsSingle(harness.Interaction.QuestionsPrompts).UserName);
		Assert.AreEqual("typed account", await EchoAsync(tunnel, "typed account", Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_questions_are_put_only_after_the_key_of_the_server_was_trusted_and_not_at_all_when_it_was_not()
	{
		await using TcpEchoServer echo = new();
		await using SshOracleFixture oracle = await StartAsync(Asking(Round(string.Empty, string.Empty, new SshOraclePrompt("Code: ", true, Code))));
		List<string> order = [];
		Harness harness = new();
		harness.Interaction.OnQuestions = _ =>
		{
			order.Add("questions");

			return [Code];
		};
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(oracle, pinned: false);

		harness.Interaction.OnHostKey = _ =>
		{
			order.Add("key declined");

			return false;
		};

		RemoteConnectionException declined = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectTunnelAsync(profile, endpoint, "127.0.0.1", echo.Port, Token));

		Assert.AreEqual(RemoteConnectionFailure.HostKeyDeclined, declined.Reason);
		Assert.IsEmpty(harness.Interaction.QuestionsPrompts, "nobody is asked to answer a server that is not trusted");
		Assert.IsTrue(await oracle.WaitForDisconnectsAsync(1, TimeSpan.FromSeconds(10)));
		Assert.IsEmpty(oracle.ReadEvents().Where(static e => e.Event is "auth" or "query" or "answer"), "nothing of the login was sent to the server");

		harness.Interaction.OnHostKey = _ =>
		{
			order.Add("key trusted");

			return true;
		};

		await using SshTunnel tunnel = await harness.Connector.ConnectTunnelAsync(profile, endpoint, "127.0.0.1", echo.Port, Token);

		CollectionAssert.AreEqual(new[] { "key declined", "key trusted", "questions" }, order);
		Assert.AreEqual("after the key", await EchoAsync(tunnel, "after the key", Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_jump_host_that_asks_questions_is_asked_for_itself_and_the_server_behind_it_is_reached()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture target = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		await using SshOracleFixture jump = await StartAsync(Asking(Round(string.Empty, "Jump host.", new SshOraclePrompt("Code: ", true, Code))));
		Harness harness = new();
		harness.Interaction.OnQuestions = _ => [Code];
		harness.Interaction.OnHostKey = _ => true;
		(HostProfile jumpHost, SshEndpoint jumpLogin) = Save(harness, "jump", TestProfiles.Make(jump, profileName: "jump"));
		(HostProfile targetHost, SshEndpoint targetLogin) = Save(harness, "target", TestProfiles.Make(target, context => context.Base with { JumpHost = new EndpointRef(jumpHost.Id, jumpLogin.Id) }));

		await using SshTunnel tunnel = await harness.Connector.ConnectTunnelAsync(targetHost, targetLogin, "127.0.0.1", echo.Port, Token);

		QuestionsPrompt prompt = Assert.ContainsSingle(harness.Interaction.QuestionsPrompts);
		Assert.AreEqual(TestProfiles.EndpointOf(jump), prompt.Endpoint, "the questions are the jump host's, and the person is told whose they are");
		Assert.AreEqual("jump", prompt.ProfileName);
		Assert.AreEqual("Jump host.", prompt.Request.Instruction);
		Assert.HasCount(1, harness.Interaction.HostKeyPrompts, "the key of the jump host is pinned; the server behind it is asked about as itself");
		Assert.AreEqual(TestProfiles.EndpointOf(target), harness.Interaction.HostKeyPrompts[0].Endpoint);

		// The key of the server behind is looked at once before it is trusted and once more for the connection: both go over the one login of the jump host, which asked once.
		SshOracleEvent[] forwards = [.. jump.ReadEvents().Where(static e => e.Event == "forward")];

		Assert.IsNotEmpty(forwards);
		Assert.IsTrue(forwards.All(forward => forward.Port == target.Port && forward.Accepted == true), "the jump host was asked to open the way to the server behind it and to nothing else");
		Assert.AreEqual("behind the jump host", await EchoAsync(tunnel, "behind the jump host", Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_asks_questions_behind_a_jump_host_is_asked_under_its_own_address()
	{
		await using TcpEchoServer echo = new();
		await using SshOracleFixture target = await StartAsync(Asking(Round(string.Empty, string.Empty, new SshOraclePrompt("Code: ", true, Code))));
		await using SshdFixture jump = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [target.Port] }));
		Harness harness = new();
		harness.Interaction.OnQuestions = _ => [Code];
		harness.Interaction.OnHostKey = _ => true;
		(HostProfile jumpHost, SshEndpoint jumpLogin) = Save(harness, "jump", TestProfiles.Make(jump));
		(HostProfile targetHost, SshEndpoint targetLogin) = Save(harness, "target", TestProfiles.Make(target, profileName: "target", customize: context => context.Base with { JumpHost = new EndpointRef(jumpHost.Id, jumpLogin.Id) }));

		await using SshTunnel tunnel = await harness.Connector.ConnectTunnelAsync(targetHost, targetLogin, "127.0.0.1", echo.Port, Token);

		QuestionsPrompt prompt = Assert.ContainsSingle(harness.Interaction.QuestionsPrompts);
		Assert.AreEqual(TestProfiles.EndpointOf(target), prompt.Endpoint, "the person answers the server that asks and not the jump host that carries it");
		Assert.AreEqual("target", prompt.ProfileName);
		Assert.AreEqual("through the jump host", await EchoAsync(tunnel, "through the jump host", Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_chain_of_logins_that_all_ask_is_asked_in_the_order_of_the_chain_each_for_itself()
	{
		await using TcpEchoServer echo = new();
		await using SshOracleFixture third = await StartAsync(Asking(Round(string.Empty, string.Empty, new SshOraclePrompt("Code: ", true, "code-three"))));
		await using SshOracleFixture second = await StartAsync(Asking(Round(string.Empty, string.Empty, new SshOraclePrompt("Code: ", true, "code-two"))));
		await using SshOracleFixture first = await StartAsync(Asking(Round(string.Empty, string.Empty, new SshOraclePrompt("Code: ", true, "code-one"))));
		List<string> order = [];
		Harness harness = new();
		harness.Interaction.OnQuestions = prompt =>
		{
			order.Add(prompt.ProfileName!);

			return [prompt.ProfileName == "first" ? "code-one" : prompt.ProfileName == "second" ? "code-two" : "code-three"];
		};
		(HostProfile firstHost, SshEndpoint firstLogin) = Save(harness, "first", TestProfiles.Make(first, profileName: "first"));
		(HostProfile secondHost, SshEndpoint secondLogin) = Save(harness, "second", TestProfiles.Make(second, profileName: "second", customize: context => context.Base with { JumpHost = new EndpointRef(firstHost.Id, firstLogin.Id) }));
		(HostProfile thirdHost, SshEndpoint thirdLogin) = Save(harness, "third", TestProfiles.Make(third, profileName: "third", customize: context => context.Base with { JumpHost = new EndpointRef(secondHost.Id, secondLogin.Id) }));

		await using SshTunnel tunnel = await harness.Connector.ConnectTunnelAsync(thirdHost, thirdLogin, "127.0.0.1", echo.Port, Token);

		CollectionAssert.AreEqual(new[] { "first", "second", "third" }, order, "the jump host in front is asked first, and each question names its own server");
		CollectionAssert.AreEqual(
			new[] { TestProfiles.EndpointOf(first), TestProfiles.EndpointOf(second), TestProfiles.EndpointOf(third) },
			harness.Interaction.QuestionsPrompts.Select(static prompt => prompt.Endpoint).ToArray());
		Assert.AreEqual("through three", await EchoAsync(tunnel, "through three", Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_person_who_declines_the_questions_of_a_jump_host_ends_the_connection_and_nothing_is_sent_behind_it()
	{
		await using SshdFixture target = await Integration.RequireAsync(() => SshdFixture.StartAsync());
		await using SshOracleFixture jump = await StartAsync(Asking(Round(string.Empty, string.Empty, new SshOraclePrompt("Code: ", true, Code))));
		int baseline = await ServerAssert.BaselineAsync(target);
		Harness harness = new();
		harness.Interaction.OnQuestions = _ => null;
		harness.Interaction.OnHostKey = _ => true;
		(HostProfile jumpHost, SshEndpoint jumpLogin) = Save(harness, "jump", TestProfiles.Make(jump, profileName: "jump"));
		(HostProfile targetHost, SshEndpoint targetLogin) = Save(harness, "target", TestProfiles.Make(target, context => context.Base with { JumpHost = new EndpointRef(jumpHost.Id, jumpLogin.Id) }));

		OperationCanceledException canceled = await Assert.ThrowsAsync<OperationCanceledException>(() => harness.Connector.ConnectTunnelAsync(targetHost, targetLogin, "127.0.0.1", 5432, Token));

		Assert.AreEqual("The question for the login questions was canceled.", canceled.Message);
		Assert.IsEmpty(harness.Interaction.HostKeyPrompts, "the person was not asked about the server behind a jump host that they did not log in to");
		Assert.IsEmpty(jump.ReadEvents().Where(static e => e.Event is "forward"));
		await ServerAssert.NoConnectionAsync(target, baseline);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_login_that_asks_nothing_is_let_in_and_the_person_is_asked_for_nothing()
	{
		// The server finishes the method without a question, as a server that is set up to accept anybody does.
		await using TcpEchoServer echo = new();
		await using SshOracleFixture oracle = await StartAsync(new SshOracleOptions { Steps = [["keyboard-interactive"]], KeyboardInteractive = [], Forwarding = true });
		Harness harness = new();
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(oracle);

		await using SshTunnel tunnel = await harness.Connector.ConnectTunnelAsync(profile, endpoint, "127.0.0.1", echo.Port, Token);

		Assert.AreEqual(0, harness.Interaction.Questions);
		Assert.AreEqual("no questions", await EchoAsync(tunnel, "no questions", Token));
	}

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

internal static class QuestionsTestHelpers
{
	/// <summary>A server that asks these rounds of questions, and that opens connections to the loopback address on behalf of a client (a jump host, the server of a tunnel).</summary>
	public static SshOracleOptions Asking(params SshOracleRound[] rounds)
		=> new() { Steps = [["keyboard-interactive"]], KeyboardInteractive = rounds, Forwarding = true };

	public static SshOracleRound Round(string name, string instruction, params SshOraclePrompt[] prompts)
		=> new(name, instruction, prompts);

	public static Task<SshOracleFixture> StartAsync(SshOracleOptions options)
		=> Integration.RequireAsync(() => SshOracleFixture.StartAsync(options));

	/// <summary>Saves a host in the harness, so that a login that goes through it finds it.</summary>
	public static (HostProfile Host, SshEndpoint Login) Save(Harness harness, string name, (HostProfile Profile, SshEndpoint Endpoint) made)
	{
		HostProfile host = made.Profile with { Name = name };

		harness.Saved.Add(host);

		return (host, made.Endpoint);
	}
}
