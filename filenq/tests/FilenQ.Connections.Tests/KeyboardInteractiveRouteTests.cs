// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using FilenQ.TestSupport;
using static FilenQ.Connections.Tests.SshOracleTestHelpers;

namespace FilenQ.Connections.Tests;

/// <summary>
/// A server that asks questions on the way to another server (<c>ssh -J</c>), and one that asks them behind a jump host: against the throwaway SSH server of <see cref="SshOracleFixture"/>,
/// which relays connections to the loopback address, and an OpenSSH server that does not ask. Each server on the way asks its own questions of its own login, and the person is asked
/// for no more than the servers that ask.
/// </summary>
[TestClass]
public sealed class KeyboardInteractiveRouteTests
{
	private const string Code = "492817";

	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_jump_host_that_asks_questions_is_asked_and_the_server_behind_it_is_reached_over_it()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture target = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		await using SshOracleFixture jump = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(OneQuestion() with { Forwarding = true }));
		List<KeyboardInteractiveRequest> seen = [];
		InMemoryHostKeyStore store = new();
		await TunnelTestHelpers.TrustAsync(store, target, TestContext.CancellationToken);

		await using SshJumpRoute route = await SshJumpRoute.OpenAsync(Options(jump, Responding(seen, [Code])), TestContext.CancellationToken);

		Assert.AreEqual(1, route.Depth);
		Assert.AreEqual(new KeyboardInteractivePrompt("Code: ", false), Assert.ContainsSingle(Assert.ContainsSingle(seen).Prompts));

		SshTunnelOptions tunnelOptions = SshTunnelOptions.From(ToSshd(target, store, route), "127.0.0.1", echo.Port);

		await using SshTunnel tunnel = await SshTunnel.StartAsync(tunnelOptions, TestContext.CancellationToken);

		await TunnelTestHelpers.AssertEchoAsync(tunnel.LocalEndPoint, 32 * 1024, TestContext.CancellationToken);
		Assert.HasCount(1, seen, "the server behind the jump host does not ask, so the person is not asked again");
		Assert.AreEqual(1, echo.AcceptedConnections);
		Assert.Contains("Accepted publickey", target.Log, "the server behind the jump host was logged in to with its own key");

		SshOracleEvent forward = Assert.ContainsSingle(jump.ReadEvents().Where(static e => e.Event == "forward"));
		Assert.AreEqual("127.0.0.1", forward.Host);
		Assert.AreEqual(target.Port, forward.Port, "the jump host was asked to open a connection to the server and to nothing else");
		Assert.AreEqual(true, forward.Accepted);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_asks_questions_behind_a_jump_host_is_asked_for_by_itself_and_the_jump_host_is_not_asked()
	{
		await using TcpEchoServer echo = new();
		await using SshOracleFixture target = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(OneQuestion() with { Forwarding = true }));
		await using SshdFixture jump = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [target.Port] }));
		List<KeyboardInteractiveRequest> seen = [];
		InMemoryHostKeyStore store = new();
		await TunnelTestHelpers.TrustAsync(store, jump, TestContext.CancellationToken);

		await using SshJumpRoute route = await SshJumpRoute.OpenAsync(ToSshd(jump, store, via: null), TestContext.CancellationToken);

		Assert.IsEmpty(seen, "the jump host does not ask");

		SshTunnelOptions tunnelOptions = SshTunnelOptions.From(Options(target, Responding(seen, [Code]), via: route), "127.0.0.1", echo.Port);

		await using SshTunnel tunnel = await SshTunnel.StartAsync(tunnelOptions, TestContext.CancellationToken);

		await TunnelTestHelpers.AssertEchoAsync(tunnel.LocalEndPoint, 32 * 1024, TestContext.CancellationToken);

		KeyboardInteractiveRequest request = Assert.ContainsSingle(seen);
		Assert.AreEqual(new KeyboardInteractivePrompt("Code: ", false), Assert.ContainsSingle(request.Prompts));
		Assert.AreEqual(true, Assert.ContainsSingle(target.ReadAttempts().Where(static e => e.Method == "keyboard-interactive")).Accepted);
		Assert.AreEqual(1, echo.AcceptedConnections);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_chain_of_two_jump_hosts_that_both_ask_questions_asks_each_for_itself_in_the_order_of_the_chain()
	{
		await using TcpEchoServer echo = new();
		await using SshOracleFixture target = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(OneQuestion("target code", "Target code: ") with { Forwarding = true }));
		await using SshOracleFixture second = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(OneQuestion("second code", "Second code: ") with { Forwarding = true }));
		await using SshOracleFixture first = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(OneQuestion("first code", "First code: ") with { Forwarding = true }));
		List<string> order = [];

		KeyboardInteractiveAuthentication Asking(string name, string answer)
		{
			return new KeyboardInteractiveAuthentication((request, _) =>
			{
				lock (order)
					order.Add($"{name}: {request.Prompts[0].Text}");

				return ValueTask.FromResult<IReadOnlyList<string>?>([answer]);
			});
		}

		await using SshJumpRoute firstRoute = await SshJumpRoute.OpenAsync(Options(first, Asking("first", "first code")), TestContext.CancellationToken);
		await using SshJumpRoute secondRoute = await SshJumpRoute.OpenAsync(Options(second, Asking("second", "second code"), via: firstRoute), TestContext.CancellationToken);

		Assert.AreEqual(2, secondRoute.Depth);

		await using SshTunnel tunnel = await SshTunnel.StartAsync(SshTunnelOptions.From(Options(target, Asking("target", "target code"), via: secondRoute), "127.0.0.1", echo.Port), TestContext.CancellationToken);

		await TunnelTestHelpers.AssertEchoAsync(tunnel.LocalEndPoint, 8 * 1024, TestContext.CancellationToken);
		CollectionAssert.AreEqual(new[] { "first: First code: ", "second: Second code: ", "target: Target code: " }, order, "every server asked in its turn, and what one answered was never offered to another");
		CollectionAssert.AreEqual(
			new[] { second.Port, target.Port },
			first.ReadEvents().Where(static e => e.Event == "forward").Select(static e => e.Port!.Value).Concat(second.ReadEvents().Where(static e => e.Event == "forward").Select(static e => e.Port!.Value)).ToArray(),
			"the first jump host opened the way to the second, the second the way to the target");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_jump_host_whose_questions_the_person_declines_ends_the_route_before_anything_is_sent_behind_it()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture target = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		await using SshOracleFixture jump = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(OneQuestion() with { Forwarding = true }));
		KeyboardInteractiveAuthentication nobody = new((_, _) => ValueTask.FromResult<IReadOnlyList<string>?>(null));

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(() => SshJumpRoute.OpenAsync(Options(jump, nobody), TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.AuthenticationFailed, failure.Reason);
		Assert.AreEqual(new HostEndpoint(SshOracleFixture.Host, jump.Port), failure.Server);
		Assert.IsEmpty(jump.ReadEvents().Where(static e => e.Event is "forward"), "no connection was asked for behind a jump host that the person did not log in to");
		Assert.AreEqual(0, await target.CountConnectionsAsync(), "the server behind it was never contacted");
		Assert.IsEmpty(jump.ReadEvents().Where(static e => e.Event is "answer"), "declining sends nothing to the server");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_jump_host_that_does_not_allow_forwarding_refuses_the_way_and_the_failure_names_it()
	{
		await using TcpEchoServer echo = new();
		await using SshOracleFixture jump = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(OneQuestion()));
		await using SshOracleFixture target = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(OneQuestion()));
		List<KeyboardInteractiveRequest> seen = [];

		await using SshJumpRoute route = await SshJumpRoute.OpenAsync(Options(jump, Responding(seen, [Code])), TestContext.CancellationToken);

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => SshTunnel.StartAsync(SshTunnelOptions.From(Options(target, Responding(seen, [Code]), via: route), "127.0.0.1", echo.Port), TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.ForwardFailed, failure.Reason, "the way was refused; nobody was asked for the code of the server behind it");
		Assert.Contains($"The jump host {new HostEndpoint(SshOracleFixture.Host, jump.Port)}", failure.Message, "the person is told which jump host refused");
		Assert.HasCount(1, seen, "only the jump host asked");
		Assert.AreEqual(false, Assert.ContainsSingle(jump.ReadEvents().Where(static e => e.Event == "forward")).Accepted);
	}

	private static SshOracleOptions OneQuestion(string answer = Code, string prompt = "Code: ")
		=> KeyboardInteractive(Round(string.Empty, string.Empty, new SshOraclePrompt(prompt, false, answer)));

	/// <summary>A connection to the OpenSSH server that logs in with the key that it authorizes, directly or through <paramref name="via"/>.</summary>
	private static SshConnectionOptions ToSshd(SshdFixture sshd, IHostKeyStore store, SshJumpRoute? via)
	{
		return new SshConnectionOptions
		{
			Host = "127.0.0.1",
			Port = sshd.Port,
			UserName = sshd.UserName,
			Authentication = new PrivateKeyAuthentication(sshd.AuthorizedClientKeyPath),
			HostKeys = store,
			JumpRoute = via,
			ConnectTimeout = TimeSpan.FromSeconds(10),
			KeepAliveInterval = TimeSpan.Zero,
		};
	}
}
