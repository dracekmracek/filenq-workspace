// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Sockets;
using System.Text;
using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Sftp;
using FilenQ.Terminal;
using FilenQ.TestSupport;

namespace FilenQ.Remote.Tests;

/// <summary>
/// A login that goes through jump hosts, against real OpenSSH servers on the loopback address: the saved host of each jump host is found by the reference
/// that the login keeps, each server is asked about and logged in to in the order of the chain (its key before anything is sent to it, then its own
/// secrets), a failure says which server it is about, and what was opened lives and ends together with the session that needed it. The servers
/// accept keys only (see docs/KNOWN_LIMITATIONS.md), so the logins here are by key; the refusals that need no server run against closed ports.
/// </summary>
[TestClass]
public sealed class RemoteConnectorJumpHostTests
{
	private const string Program = """
		stty -echo -imaxbel
		printf 'READY\n'
		while IFS= read -r line; do
			printf 'GOT %s\n' "$line"
		done
		""";

	private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

	private static readonly HostPublicKey OtherKey = TestKeys.Key(7);

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	// ---- Through one jump host ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Files_are_opened_behind_a_jump_host_and_each_server_is_asked_about_once_in_the_order_of_the_chain()
	{
		await using SshdFixture target = await Integration.StartSftpServerAsync();
		await using SshdFixture bastion = await StartJumpHostAsync(target);
		Harness harness = new();
		harness.Interaction.OnHostKey = _ => true;
		(HostProfile Host, SshEndpoint Login) bastionLogin = Save(harness, "bastion", bastion);
		(HostProfile targetHost, SshEndpoint targetLogin) = Save(harness, "target", target, via: bastionLogin);

		RemoteSftpConnection connection = await harness.Connector.ConnectSftpAsync(targetHost, targetLogin, cancellationToken: Token);
		await using SftpSession session = connection.Session;

		Assert.HasCount(2, harness.Interaction.HostKeyPrompts);
		Assert.AreEqual(new HostKeyPrompt(EndpointOf(bastion), bastion.HostKey, "bastion"), harness.Interaction.HostKeyPrompts[0], "the jump host is asked about first, with its own key and the name of its own host");
		Assert.AreEqual(new HostKeyPrompt(EndpointOf(target), target.HostKey, "target"), harness.Interaction.HostKeyPrompts[1], "then the server behind it, at its own address and with its own key");
		Assert.AreEqual(2, harness.Interaction.Questions, "nothing else is asked: the keys need no password");

		CollectionAssert.AreEqual(new[] { bastion.HostKey }, (await harness.HostKeys.GetKeysAsync(EndpointOf(bastion), Token)).ToArray(), "a key is trusted for the server that showed it");
		CollectionAssert.AreEqual(new[] { target.HostKey }, (await harness.HostKeys.GetKeysAsync(EndpointOf(target), Token)).ToArray());

		Assert.AreEqual(SftpEntryKind.Directory, (await session.StatAsync(connection.StartPath, Token)).Kind, "the session works");
		Assert.Contains("Accepted publickey", bastion.Log, "the jump host logged the login to itself");
		Assert.Contains("Accepted publickey", target.Log, "and the server behind it logged the login to it");
		Assert.IsTrue(harness.Logger.Messages.Any(static message => message.Contains("a jump host", StringComparison.Ordinal)), "the log says that a connection is to a jump host");

		await using SftpSession again = (await harness.Connector.ConnectSftpAsync(targetHost, targetLogin, cancellationToken: Token)).Session;

		Assert.AreEqual(2, harness.Interaction.Questions, "the next connection asks nothing, for either server");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_behind_a_jump_host_keeps_the_jump_host_connected_and_ends_it_when_it_ends()
	{
		await using SshdFixture target = await Integration.StartSftpServerAsync();
		await using SshdFixture bastion = await StartJumpHostAsync(target);
		Harness harness = new();
		await harness.TrustAsync(bastion, Token);
		await harness.TrustAsync(target, Token);
		(HostProfile Host, SshEndpoint Login) bastionLogin = Save(harness, "bastion", bastion);
		(HostProfile targetHost, SshEndpoint targetLogin) = Save(harness, "target", target, via: bastionLogin);

		RemoteSftpConnection connection = await harness.Connector.ConnectSftpAsync(targetHost, targetLogin, cancellationToken: Token);
		await using SftpSession session = connection.Session;

		await Task.Delay(500, Token);

		Assert.IsGreaterThanOrEqualTo(1, await bastion.CountConnectionsAsync(), "the handle that the connector opened the jump host with is gone, and the session still holds it");
		Assert.AreEqual(SftpEntryKind.Directory, (await session.StatAsync(connection.StartPath, Token)).Kind, "so the session still works");
		Assert.AreEqual(0, harness.Interaction.Questions, "both servers were known");

		await session.DisposeAsync();

		await WaitUntilAsync(async () => await bastion.CountConnectionsAsync() == 0, "the jump host to be disconnected after the session ended");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Losing_the_jump_host_loses_the_session_behind_it_which_proves_that_the_session_goes_through_it()
	{
		await using SshdFixture target = await Integration.StartSftpServerAsync();
		await using SshdFixture bastion = await StartJumpHostAsync(target);
		Harness harness = new();
		await harness.TrustAsync(bastion, Token);
		await harness.TrustAsync(target, Token);
		(HostProfile Host, SshEndpoint Login) bastionLogin = Save(harness, "bastion", bastion);
		(HostProfile targetHost, SshEndpoint targetLogin) = Save(harness, "target", target, via: bastionLogin);

		RemoteSftpConnection connection = await harness.Connector.ConnectSftpAsync(targetHost, targetLogin, cancellationToken: Token);
		await using SftpSession session = connection.Session;
		TaskCompletionSource<SftpSessionFaultedEventArgs> faulted = new(TaskCreationOptions.RunContinuationsAsynchronously);
		session.Faulted += (_, e) => faulted.TrySetResult(e);

		Assert.AreEqual(SftpEntryKind.Directory, (await session.StatAsync(connection.StartPath, Token)).Kind);

		// The server behind the jump host stays up: only the jump host goes away.
		await bastion.KillServerAsync();

		SftpSessionFaultedEventArgs fault = await faulted.Task.WaitAsync(Patience, Token);

		Assert.AreEqual(SftpFailureReason.ConnectionLost, fault.Exception.Reason);
		Assert.AreEqual(SftpSessionState.Faulted, session.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_jump_host_that_does_not_allow_the_forward_is_the_failure_and_the_server_behind_it_is_never_reached()
	{
		await using SshdFixture target = await Integration.StartSftpServerAsync();
		await using SshdFixture bastion = await StartJumpHostAsync();
		Harness harness = new();
		harness.Interaction.OnHostKey = _ => true;
		(HostProfile Host, SshEndpoint Login) bastionLogin = Save(harness, "bastion", bastion);
		(HostProfile targetHost, SshEndpoint targetLogin) = Save(harness, "target", target, via: bastionLogin);
		int baseline = await ServerAssert.BaselineAsync(target);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(targetHost, targetLogin, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.JumpHostFailed, failure.Reason);
		Assert.AreEqual(EndpointOf(target), failure.Endpoint, "the failure is about the server that was to be reached");
		Assert.Contains(EndpointOf(bastion).ToString(), failure.Message, "and it names the jump host that did not connect on");
		Assert.Contains(EndpointOf(target).ToString(), failure.Message);
		Assert.HasCount(1, harness.Interaction.HostKeyPrompts, "only the jump host was asked about: the server behind it was never reached");
		Assert.Contains("Accepted publickey", bastion.Log, "the login to the jump host itself worked");
		await ServerAssert.NoConnectionAsync(target, baseline);
		await WaitUntilAsync(async () => await bastion.CountConnectionsAsync() == 0, "the jump host to be disconnected after the failure");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_jump_host_that_refuses_the_login_is_the_failure_and_nothing_goes_on()
	{
		await using SshdFixture target = await Integration.StartSftpServerAsync();
		await using SshdFixture bastion = await StartJumpHostAsync(target);
		Harness harness = new();
		harness.Interaction.OnHostKey = _ => true;
		(HostProfile Host, SshEndpoint Login) bastionLogin = Save(harness, "bastion", bastion, customize: login => login with { PrivateKeyPath = bastion.UnauthorizedClientKeyPath });
		(HostProfile targetHost, SshEndpoint targetLogin) = Save(harness, "target", target, via: bastionLogin);
		int baseline = await ServerAssert.BaselineAsync(target);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(targetHost, targetLogin, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.AuthenticationFailed, failure.Reason);
		Assert.AreEqual(EndpointOf(bastion), failure.Endpoint, "it is the jump host that refused, and the failure says so");
		Assert.HasCount(1, harness.Interaction.HostKeyPrompts);
		await ServerAssert.NoConnectionAsync(target, baseline);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_no_to_the_key_of_the_jump_host_sends_nothing_to_it_and_nothing_to_the_server_behind_it()
	{
		await using SshdFixture target = await Integration.StartSftpServerAsync();
		await using SshdFixture bastion = await StartJumpHostAsync(target);
		Harness harness = new();
		harness.Interaction.OnHostKey = _ => false;
		(HostProfile Host, SshEndpoint Login) bastionLogin = Save(harness, "bastion", bastion);
		(HostProfile targetHost, SshEndpoint targetLogin) = Save(harness, "target", target, via: bastionLogin);
		int baseline = await ServerAssert.BaselineAsync(target);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(targetHost, targetLogin, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.HostKeyDeclined, failure.Reason);
		Assert.AreEqual(EndpointOf(bastion), failure.Endpoint);
		Assert.AreEqual(1, harness.Interaction.Questions);
		await ServerAssert.NothingWasSentAsync(bastion);
		await ServerAssert.NoConnectionAsync(target, baseline);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_no_to_the_key_of_the_server_behind_stops_there_sends_it_nothing_and_closes_the_jump_host()
	{
		await using SshdFixture target = await Integration.StartSftpServerAsync();
		await using SshdFixture bastion = await StartJumpHostAsync(target);
		Harness harness = new();
		await harness.TrustAsync(bastion, Token);
		harness.Interaction.OnHostKey = _ => false;
		(HostProfile Host, SshEndpoint Login) bastionLogin = Save(harness, "bastion", bastion);
		(HostProfile targetHost, SshEndpoint targetLogin) = Save(harness, "target", target, via: bastionLogin);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(targetHost, targetLogin, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.HostKeyDeclined, failure.Reason);
		Assert.AreEqual(EndpointOf(target), failure.Endpoint, "the key that was refused is the one of the server behind the jump host");
		Assert.AreEqual(target.HostKey, failure.HostKeyVerdict?.Presented);
		Assert.HasCount(1, harness.Interaction.HostKeyPrompts, "the jump host was known; only the server behind it was asked about");
		Assert.Contains("Accepted publickey", bastion.Log, "the jump host was logged in to, because the key of the server behind it can only be seen through it");
		await ServerAssert.NothingWasSentAsync(target);
		await WaitUntilAsync(async () => await bastion.CountConnectionsAsync() == 0, "the jump host to be disconnected after the refusal");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_changed_key_of_the_jump_host_is_refused_without_a_question_before_anything_is_sent_to_it()
	{
		await using SshdFixture target = await Integration.StartSftpServerAsync();
		await using SshdFixture bastion = await StartJumpHostAsync(target);
		Harness harness = new();
		await harness.HostKeys.AddAsync(new TrustedHostKey(EndpointOf(bastion), OtherKey, Harness.Now), Token);
		(HostProfile Host, SshEndpoint Login) bastionLogin = Save(harness, "bastion", bastion);
		(HostProfile targetHost, SshEndpoint targetLogin) = Save(harness, "target", target, via: bastionLogin);
		int baseline = await ServerAssert.BaselineAsync(target);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(targetHost, targetLogin, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.HostKeyChanged, failure.Reason);
		Assert.AreEqual(EndpointOf(bastion), failure.Endpoint);
		Assert.AreEqual(0, harness.Interaction.Questions, "a key that changed is not a question");
		await ServerAssert.NothingWasSentAsync(bastion);
		await ServerAssert.NoConnectionAsync(target, baseline);
	}

	// ---- What the person is asked, and what is remembered ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_passphrase_of_the_key_of_a_jump_host_is_asked_after_its_host_key_and_before_the_server_behind_it_is_asked_about()
	{
		await using SshdFixture target = await Integration.StartSftpServerAsync();
		await using SshdFixture bastion = await StartJumpHostAsync(target);
		Harness harness = new();
		List<string> order = [];
		harness.Interaction.OnHostKey = prompt => { order.Add("host key " + prompt.Endpoint); return true; };
		harness.Interaction.OnPassphrase = prompt => { order.Add("passphrase " + prompt.Endpoint); return bastion.Passphrase; };
		(HostProfile Host, SshEndpoint Login) bastionLogin = Save(harness, "bastion", bastion, customize: login => login with { PrivateKeyPath = bastion.PassphraseProtectedClientKeyPath });
		(HostProfile targetHost, SshEndpoint targetLogin) = Save(harness, "target", target, via: bastionLogin);

		await using SftpSession session = (await harness.Connector.ConnectSftpAsync(targetHost, targetLogin, cancellationToken: Token)).Session;

		CollectionAssert.AreEqual(
			new[] { "host key " + EndpointOf(bastion), "passphrase " + EndpointOf(bastion), "host key " + EndpointOf(target) },
			order,
			"nobody types a passphrase for a server they have not recognised, and the server behind is asked about after the jump host was signed in to");
		PassphrasePrompt prompt = harness.Interaction.PassphrasePrompts[0];
		Assert.AreEqual("bastion", prompt.ProfileName, "the question says which host it is for");
		Assert.AreEqual(Path.GetFileName(bastion.PassphraseProtectedClientKeyPath), prompt.KeyFileName);
		Assert.IsFalse(prompt.PreviousWasRefused);
		Assert.DoesNotContain(bastion.Passphrase, harness.Logger.All, "what was typed is never logged");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task What_was_typed_for_a_jump_host_is_remembered_by_the_login_that_goes_through_it_and_by_no_other()
	{
		await using SshdFixture target = await Integration.StartSftpServerAsync();
		await using SshdFixture bastion = await StartJumpHostAsync(target);
		Harness harness = new();
		await harness.TrustAsync(bastion, Token);
		await harness.TrustAsync(target, Token);
		harness.Interaction.OnPassphrase = _ => bastion.Passphrase;
		(HostProfile Host, SshEndpoint Login) bastionLogin = Save(harness, "bastion", bastion, customize: login => login with { PrivateKeyPath = bastion.PassphraseProtectedClientKeyPath });
		(HostProfile targetHost, SshEndpoint targetLogin) = Save(harness, "target", target, via: bastionLogin);
		RemoteTarget login = RemoteTarget.ForProfile(targetHost, targetLogin);
		RemoteCredentialCache cache = new();

		await using SftpSession first = await harness.Connector.ConnectSftpSessionAsync(login, null, cache, Token);

		Assert.HasCount(1, harness.Interaction.PassphrasePrompts);
		Assert.IsFalse(cache.IsEmpty, "what was typed for the jump host is kept with the login");

		await using SftpSession second = await harness.Connector.ConnectSftpSessionAsync(login, null, cache, Token);

		Assert.HasCount(1, harness.Interaction.PassphrasePrompts, "the next connection of the login does not ask again");

		cache.Clear();

		Assert.IsTrue(cache.IsEmpty, "clearing the login clears what was kept for its jump hosts");

		await using SftpSession third = await harness.Connector.ConnectSftpSessionAsync(login, null, cache, Token);

		Assert.HasCount(2, harness.Interaction.PassphrasePrompts, "a forgotten passphrase is asked for again");

		await using SftpSession other = await harness.Connector.ConnectSftpSessionAsync(login, null, new RemoteCredentialCache(), Token);

		Assert.HasCount(3, harness.Interaction.PassphrasePrompts, "another login that goes through the same jump host has a memory of its own");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_wrong_passphrase_for_the_key_of_a_jump_host_is_asked_again_and_is_not_logged()
	{
		await using SshdFixture target = await Integration.StartSftpServerAsync();
		await using SshdFixture bastion = await StartJumpHostAsync(target);
		Harness harness = new();
		await harness.TrustAsync(bastion, Token);
		await harness.TrustAsync(target, Token);
		harness.Interaction.OnPassphrase = prompt => prompt.PreviousWasRefused ? bastion.Passphrase : "not-the-passphrase";
		(HostProfile Host, SshEndpoint Login) bastionLogin = Save(harness, "bastion", bastion, customize: login => login with { PrivateKeyPath = bastion.PassphraseProtectedClientKeyPath });
		(HostProfile targetHost, SshEndpoint targetLogin) = Save(harness, "target", target, via: bastionLogin);

		await using SftpSession session = (await harness.Connector.ConnectSftpAsync(targetHost, targetLogin, cancellationToken: Token)).Session;

		Assert.HasCount(2, harness.Interaction.PassphrasePrompts);
		Assert.IsTrue(harness.Interaction.PassphrasePrompts[1].PreviousWasRefused, "the second question says that the first answer was refused");
		Assert.DoesNotContain("not-the-passphrase", harness.Logger.All, "what was typed is never logged");
	}

	// ---- Through two jump hosts, and through a jump host to something other than files ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Two_jump_hosts_are_opened_one_through_the_other_and_are_asked_about_in_order_and_both_end_with_the_session()
	{
		await using SshdFixture target = await Integration.StartSftpServerAsync();
		await using SshdFixture second = await StartJumpHostAsync(target);
		await using SshdFixture first = await StartJumpHostAsync(second);
		Harness harness = new();
		harness.Interaction.OnHostKey = _ => true;
		(HostProfile Host, SshEndpoint Login) firstLogin = Save(harness, "first", first);
		(HostProfile Host, SshEndpoint Login) secondLogin = Save(harness, "second", second, via: firstLogin);
		(HostProfile targetHost, SshEndpoint targetLogin) = Save(harness, "target", target, via: secondLogin);

		RemoteSftpConnection connection = await harness.Connector.ConnectSftpAsync(targetHost, targetLogin, cancellationToken: Token);
		await using SftpSession session = connection.Session;

		CollectionAssert.AreEqual(
			new[] { EndpointOf(first), EndpointOf(second), EndpointOf(target) },
			harness.Interaction.HostKeyPrompts.Select(static prompt => prompt.Endpoint).ToArray(),
			"the outermost jump host first, the server last");
		CollectionAssert.AreEqual(new[] { "first", "second", "target" }, harness.Interaction.HostKeyPrompts.Select(static prompt => prompt.ProfileName).ToArray());
		Assert.AreEqual(SftpEntryKind.Directory, (await session.StatAsync(connection.StartPath, Token)).Kind);
		Assert.IsGreaterThanOrEqualTo(1, await first.CountConnectionsAsync());
		Assert.IsGreaterThanOrEqualTo(1, await second.CountConnectionsAsync());

		await session.DisposeAsync();

		await WaitUntilAsync(async () => await first.CountConnectionsAsync() == 0 && await second.CountConnectionsAsync() == 0, "both jump hosts to be disconnected after the session ended");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Losing_the_first_of_two_jump_hosts_loses_the_session_behind_the_chain_and_ends_the_second()
	{
		await using SshdFixture target = await Integration.StartSftpServerAsync();
		await using SshdFixture second = await StartJumpHostAsync(target);
		await using SshdFixture first = await StartJumpHostAsync(second);
		Harness harness = new();
		await harness.TrustAsync(first, Token);
		await harness.TrustAsync(second, Token);
		await harness.TrustAsync(target, Token);
		(HostProfile Host, SshEndpoint Login) firstLogin = Save(harness, "first", first);
		(HostProfile Host, SshEndpoint Login) secondLogin = Save(harness, "second", second, via: firstLogin);
		(HostProfile targetHost, SshEndpoint targetLogin) = Save(harness, "target", target, via: secondLogin);

		RemoteSftpConnection connection = await harness.Connector.ConnectSftpAsync(targetHost, targetLogin, cancellationToken: Token);
		await using SftpSession session = connection.Session;
		TaskCompletionSource<SftpSessionFaultedEventArgs> faulted = new(TaskCreationOptions.RunContinuationsAsynchronously);
		session.Faulted += (_, e) => faulted.TrySetResult(e);

		Assert.AreEqual(SftpEntryKind.Directory, (await session.StatAsync(connection.StartPath, Token)).Kind);

		// The second jump host and the server stay up: only the outermost jump host goes away, and everything that was reached through it goes with it.
		await first.KillServerAsync();

		SftpSessionFaultedEventArgs fault = await faulted.Task.WaitAsync(Patience, Token);

		Assert.AreEqual(SftpFailureReason.ConnectionLost, fault.Exception.Reason);
		await WaitUntilAsync(async () => await second.CountConnectionsAsync() == 0, "the second jump host to lose its connection when the first jump host was lost");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_behind_a_jump_host_that_refuses_the_login_is_the_failure_and_the_jump_host_is_closed()
	{
		await using SshdFixture target = await Integration.StartSftpServerAsync();
		await using SshdFixture bastion = await StartJumpHostAsync(target);
		Harness harness = new();
		await harness.TrustAsync(bastion, Token);
		await harness.TrustAsync(target, Token);
		(HostProfile Host, SshEndpoint Login) bastionLogin = Save(harness, "bastion", bastion);
		(HostProfile targetHost, SshEndpoint targetLogin) = Save(harness, "target", target, via: bastionLogin, customize: login => login with { PrivateKeyPath = target.UnauthorizedClientKeyPath });

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(targetHost, targetLogin, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.AuthenticationFailed, failure.Reason);
		Assert.AreEqual(EndpointOf(target), failure.Endpoint, "it is the server behind the jump host that refused");
		Assert.Contains("Accepted publickey", bastion.Log, "the jump host itself was logged in to");
		await WaitUntilAsync(async () => await bastion.CountConnectionsAsync() == 0, "the jump host to be disconnected after the server behind it refused the login");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_terminal_is_opened_behind_a_jump_host_and_works()
	{
		using TempDirectory directory = new("filenq-remote-jump");
		string script = directory.Combine("program.sh");

		// LF, as the shell wants, whatever the checkout did to this source file.
		await File.WriteAllTextAsync(script, Program.ReplaceLineEndings("\n") + "\n", Token);

		await using SshdFixture target = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { TerminalScript = script }));
		await using SshdFixture bastion = await StartJumpHostAsync(target);
		Harness harness = new();
		harness.Interaction.OnHostKey = _ => true;
		(HostProfile Host, SshEndpoint Login) bastionLogin = Save(harness, "bastion", bastion);
		(HostProfile targetHost, SshEndpoint targetLogin) = Save(harness, "target", target, via: bastionLogin);

		await using SshTerminalSession session = await harness.Connector.ConnectTerminalAsync(targetHost, targetLogin, TerminalSize.Default, cancellationToken: Token);

		Assert.HasCount(2, harness.Interaction.HostKeyPrompts);
		await ReadUntilAsync(session, "READY");
		await session.WriteAsync("hello\r"u8.ToArray(), Token);
		await ReadUntilAsync(session, "GOT hello");

		await session.DisposeAsync();

		await WaitUntilAsync(async () => await bastion.CountConnectionsAsync() == 0, "the jump host to be disconnected after the terminal ended");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_forward_is_opened_behind_a_jump_host_and_carries_bytes_to_the_end_of_the_chain()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture target = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		await using SshdFixture bastion = await StartJumpHostAsync(target);
		Harness harness = new();
		harness.Interaction.OnHostKey = _ => true;
		(HostProfile Host, SshEndpoint Login) bastionLogin = Save(harness, "bastion", bastion);
		(HostProfile targetHost, SshEndpoint targetLogin) = Save(harness, "target", target, via: bastionLogin);

		SshTunnel tunnel = await harness.Connector.ConnectTunnelAsync(targetHost, targetLogin, "127.0.0.1", echo.Port, Token);

		Assert.HasCount(2, harness.Interaction.HostKeyPrompts);
		Assert.AreEqual("through two servers", await EchoAsync(tunnel, "through two servers"));

		await tunnel.DisposeAsync();

		await WaitUntilAsync(async () => await bastion.CountConnectionsAsync() == 0, "the jump host to be disconnected after the forward ended");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_request_that_is_canceled_after_the_jump_host_was_opened_closes_it()
	{
		await using SshdFixture target = await Integration.StartSftpServerAsync();
		await using SshdFixture bastion = await StartJumpHostAsync(target);
		Harness harness = new();
		await harness.TrustAsync(bastion, Token);
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
		harness.Interaction.OnHostKey = _ =>
		{
			// The question about the server behind the jump host is answered with a yes, and the request is withdrawn while the jump host is open.
			cancel.Cancel();

			return true;
		};
		(HostProfile Host, SshEndpoint Login) bastionLogin = Save(harness, "bastion", bastion);
		(HostProfile targetHost, SshEndpoint targetLogin) = Save(harness, "target", target, via: bastionLogin);

		await Assert.ThrowsAsync<OperationCanceledException>(() => harness.Connector.ConnectSftpAsync(targetHost, targetLogin, cancellationToken: cancel.Token));

		Assert.HasCount(1, harness.Interaction.HostKeyPrompts, "only the server behind the jump host was asked about");
		Assert.Contains("Accepted publickey", bastion.Log, "the jump host was opened");
		await WaitUntilAsync(async () => await bastion.CountConnectionsAsync() == 0, "the jump host to be disconnected after the request was canceled");
	}

	// ---- What cannot be connected, said before anything is sent ----

	[TestMethod]
	public async Task A_chain_of_jump_hosts_that_goes_round_in_a_circle_is_a_problem_of_the_profile()
	{
		Harness harness = new();
		(HostProfile Host, SshEndpoint Login) hop = Offline(harness, "hop", 1);
		(HostProfile targetHost, SshEndpoint targetLogin) = Offline(harness, "target", 2, via: hop);

		// The jump host is made to go through the server that goes through it.
		SshEndpoint circular = hop.Login with { JumpHost = new EndpointRef(targetHost.Id, targetLogin.Id) };
		harness.Saved[harness.Saved.FindIndex(host => host.Id == hop.Host.Id)] = hop.Host with { Endpoints = [circular] };

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(targetHost, targetLogin, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.InvalidProfile, failure.Reason);
		Assert.Contains("cycle", failure.Message);
		Assert.AreEqual(0, harness.Interaction.Questions);
	}

	[TestMethod]
	public async Task An_empty_jump_host_reference_is_no_jump_host_and_the_login_goes_straight_to_its_server()
	{
		Harness harness = new();
		int port = FreePort();
		(HostProfile host, SshEndpoint login) = Offline(harness, "target", port);
		SshEndpoint empty = login with { JumpHost = default(EndpointRef) };
		HostProfile emptyHost = host with { Endpoints = [empty] };

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(emptyHost, empty, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.ConnectionFailed, failure.Reason, "it was connected to, and nobody listens: not a problem of the profile");
		Assert.AreEqual(new HostEndpoint("127.0.0.1", port), failure.Endpoint);
	}

	[TestMethod]
	public void A_failure_that_the_connection_layer_attributes_to_another_server_is_about_that_server()
	{
		HostEndpoint hop = new("bastion.example.test", 22);
		HostEndpoint server = new("server.example.test", 22);

		RemoteConnectionException lost = RemoteConnector.Map(new SshConnectionFailedException(SshConnectionFailureReason.ConnectionFailed, "lost", server: hop), server);
		RemoteConnectionException own = RemoteConnector.Map(new SshConnectionFailedException(SshConnectionFailureReason.ConnectionFailed, "own"), server);
		RemoteConnectionException forward = RemoteConnector.Map(new SshConnectionFailedException(SshConnectionFailureReason.ForwardFailed, "The jump host did not connect on.", server: server), server);

		Assert.AreEqual(hop, lost.Endpoint, "the jump host that was lost is the one that the failure names");
		Assert.Contains(hop.ToString(), lost.Message);
		Assert.AreEqual(server, own.Endpoint, "a failure that names no server is about the one that was asked for");
		Assert.AreEqual(RemoteConnectionFailure.JumpHostFailed, forward.Reason);
		Assert.AreEqual("The jump host did not connect on.", forward.Message, "the words of the layer below, which name both servers, are kept");
		Assert.AreEqual(server, forward.Endpoint);
	}

	[TestMethod]
	public async Task A_jump_host_that_goes_through_itself_is_a_problem_of_the_profile()
	{
		Harness harness = new();
		(HostProfile targetHost, SshEndpoint targetLogin) = Offline(harness, "target", 2);
		SshEndpoint selfish = targetLogin with { JumpHost = new EndpointRef(targetHost.Id, targetLogin.Id) };
		HostProfile selfishHost = targetHost with { Endpoints = [selfish] };
		harness.Saved[0] = selfishHost;

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(selfishHost, selfish, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.InvalidProfile, failure.Reason);
		Assert.AreEqual(0, harness.Interaction.Questions);
	}

	[TestMethod]
	public async Task A_jump_host_that_is_not_among_the_saved_hosts_is_a_problem_of_the_profile()
	{
		Harness harness = new();
		(HostProfile hop, SshEndpoint hopLogin) = Offline(harness, "hop", 1);
		(HostProfile targetHost, SshEndpoint targetLogin) = Offline(harness, "target", 2, via: (hop, hopLogin));

		foreach (EndpointRef reference in new[] { new EndpointRef(Guid.NewGuid(), Guid.NewGuid()), new EndpointRef(hop.Id, Guid.NewGuid()) })
		{
			SshEndpoint lost = targetLogin with { JumpHost = reference };
			HostProfile lostHost = targetHost with { Endpoints = [lost] };

			RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(lostHost, lost, cancellationToken: Token));

			Assert.AreEqual(RemoteConnectionFailure.InvalidProfile, failure.Reason, reference.ToString());
			Assert.Contains("not among the saved hosts", failure.Message);
		}

		Assert.AreEqual(0, harness.Interaction.Questions);
	}

	[TestMethod]
	public async Task The_saved_hosts_are_asked_when_the_login_is_connected_so_a_jump_host_that_was_removed_since_is_found_out()
	{
		Harness harness = new();
		(HostProfile hop, SshEndpoint hopLogin) = Offline(harness, "hop", FreePort());
		(HostProfile targetHost, SshEndpoint targetLogin) = Offline(harness, "target", 2, via: (hop, hopLogin));

		RemoteConnectionException reached = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(targetHost, targetLogin, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.ConnectionFailed, reached.Reason, "the jump host is found, and nobody listens at its address");

		_ = harness.Saved.RemoveAll(host => host.Id == hop.Id);

		RemoteConnectionException removed = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(targetHost, targetLogin, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.InvalidProfile, removed.Reason, "the jump host is gone from the saved hosts now");
	}

	[TestMethod]
	public async Task A_chain_of_more_than_five_jump_hosts_is_a_problem_of_the_profile_and_one_of_five_is_not()
	{
		foreach (int length in new[] { 5, 6 })
		{
			Harness harness = new();
			List<TcpListener> listeners = [];

			try
			{
				// Every jump host has a port of its own, and a listener holds it until all of them are chosen.
				for (int number = 1; number <= length; number++)
					listeners.Add(Listen());

				int[] ports = [.. listeners.Select(static listener => ((IPEndPoint)listener.LocalEndpoint).Port)];
				(HostProfile Host, SshEndpoint Login)? previous = null;

				for (int number = 1; number <= length; number++)
					previous = Offline(harness, "hop " + number, ports[number - 1], via: previous);

				(HostProfile targetHost, SshEndpoint targetLogin) = Offline(harness, "target", 2, via: previous);

				if (length <= 5)
					listeners[0].Stop();

				RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(targetHost, targetLogin, cancellationToken: Token));

				if (length > 5)
				{
					Assert.AreEqual(RemoteConnectionFailure.InvalidProfile, failure.Reason, "six jump hosts are too many");
					Assert.IsFalse(listeners.Any(static listener => listener.Pending()), "nothing was connected");
				}
				else
				{
					// The chain is accepted, and it fails where it starts: nobody listens at the address of the outermost jump host any more.
					Assert.AreEqual(RemoteConnectionFailure.ConnectionFailed, failure.Reason, "five jump hosts are the most that is allowed: " + failure.Message);
					Assert.AreEqual(new HostEndpoint("127.0.0.1", ports[0]), failure.Endpoint, "it is the outermost jump host that is connected to first");
				}

				Assert.AreEqual(0, harness.Interaction.Questions);
			}
			finally
			{
				foreach (TcpListener listener in listeners)
					listener.Stop();
			}
		}
	}

	[TestMethod]
	public async Task A_connector_that_cannot_look_up_the_saved_hosts_cannot_connect_a_login_that_goes_through_a_jump_host()
	{
		Harness harness = new();
		(HostProfile hop, SshEndpoint hopLogin) = Offline(harness, "hop", 1);
		(HostProfile targetHost, SshEndpoint targetLogin) = Offline(harness, "target", 2, via: (hop, hopLogin));
		RemoteConnector connector = new(harness.HostKeys, harness.Secrets, harness.Interaction);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => connector.ConnectSftpAsync(targetHost, targetLogin, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.InvalidProfile, failure.Reason);
		Assert.Contains("cannot look up saved hosts", failure.Message, "the person is told why, and not that the jump host is missing");
		Assert.AreEqual(0, harness.Interaction.Questions);
	}

	[TestMethod]
	[DataRow(SshAuthMethod.KeyboardInteractive)]
	public async Task A_jump_host_with_a_login_that_this_version_cannot_do_is_refused_before_anything_is_asked_or_sent_to_any_server(SshAuthMethod method)
	{
		using TcpListener hopListener = Listen();
		using TcpListener targetListener = Listen();
		Harness harness = new();
		(HostProfile hop, SshEndpoint hopLogin) = Offline(harness, "hop", ((IPEndPoint)hopListener.LocalEndpoint).Port, method: method);
		(HostProfile targetHost, SshEndpoint targetLogin) = Offline(harness, "target", ((IPEndPoint)targetListener.LocalEndpoint).Port, via: (hop, hopLogin));

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(targetHost, targetLogin, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.NotSupported, failure.Reason);
		Assert.AreEqual(new HostEndpoint("127.0.0.1", ((IPEndPoint)hopListener.LocalEndpoint).Port), failure.Endpoint, "the failure says which login of the chain it cannot use");
		Assert.AreEqual(0, harness.Interaction.Questions);
		await Task.Delay(100, Token);
		Assert.IsFalse(hopListener.Pending(), "nothing may be sent to the jump host");
		Assert.IsFalse(targetListener.Pending(), "nothing may be sent to the server");
	}

	// ---- Helpers ----

	private static HostEndpoint EndpointOf(SshdFixture sshd)
		=> TestProfiles.EndpointOf(sshd);

	/// <summary>A server that permits forwarding to the servers given, and to nothing else: a jump host.</summary>
	private static Task<SshdFixture> StartJumpHostAsync(params SshdFixture[] permitted)
		=> Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [.. permitted.Select(static server => server.Port)] }));

	/// <summary>Saves a host with one login to <paramref name="sshd"/> in the harness; the login goes through <paramref name="via"/> when that is given.</summary>
	private static (HostProfile Host, SshEndpoint Login) Save(
		Harness harness,
		string name,
		SshdFixture sshd,
		(HostProfile Host, SshEndpoint Login)? via = null,
		Func<SshEndpoint, SshEndpoint>? customize = null)
	{
		(HostProfile made, SshEndpoint login) = TestProfiles.Make(sshd, context =>
		{
			SshEndpoint endpoint = context.Base with { JumpHost = via is { } hop ? new EndpointRef(hop.Host.Id, hop.Login.Id) : null };

			return customize?.Invoke(endpoint) ?? endpoint;
		});
		HostProfile host = made with { Name = name };

		harness.Saved.Add(host);

		return (host, login);
	}

	/// <summary>Saves a host whose login is to <paramref name="port"/> on the loopback address, where no server needs to run.</summary>
	private static (HostProfile Host, SshEndpoint Login) Offline(
		Harness harness,
		string name,
		int port,
		(HostProfile Host, SshEndpoint Login)? via = null,
		SshAuthMethod method = SshAuthMethod.PrivateKey)
	{
		SshEndpoint login = new()
		{
			Id = Guid.NewGuid(),
			Name = "main",
			Host = "127.0.0.1",
			Port = port,
			UserName = "u",
			Authentication = method,
			PrivateKeyPath = "/keys/k",
			JumpHost = via is { } hop ? new EndpointRef(hop.Host.Id, hop.Login.Id) : null,
		};
		HostProfile host = new() { Id = Guid.NewGuid(), Name = name, Address = "127.0.0.1", Endpoints = [login] };

		harness.Saved.Add(host);

		return (host, login);
	}

	private static TcpListener Listen()
	{
		TcpListener listener = new(IPAddress.Loopback, 0);
		listener.Start();

		return listener;
	}

	/// <summary>A port that nobody listens at.</summary>
	private static int FreePort()
	{
		using TcpListener listener = Listen();

		return ((IPEndPoint)listener.LocalEndpoint).Port;
	}

	private async Task<string> ReadUntilAsync(SshTerminalSession session, string marker)
	{
		StringBuilder text = new();
		byte[] buffer = new byte[4096];

		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
		timeout.CancelAfter(Patience);

		while (!text.ToString().Contains(marker, StringComparison.Ordinal))
		{
			int read = await session.ReadAsync(buffer, timeout.Token);

			if (read is 0)
				throw new InvalidOperationException($"The output ended before '{marker}'. What was printed: {text}");

			_ = text.Append(Encoding.UTF8.GetString(buffer, 0, read));
		}

		return text.ToString();
	}

	private async Task<string> EchoAsync(SshTunnel tunnel, string text)
	{
		using TcpClient client = new();
		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);

		timeout.CancelAfter(Patience);
		await client.ConnectAsync(tunnel.LocalEndPoint, timeout.Token);

		NetworkStream stream = client.GetStream();
		byte[] sent = Encoding.UTF8.GetBytes(text);
		byte[] received = new byte[sent.Length];

		await stream.WriteAsync(sent, timeout.Token);
		await stream.ReadExactlyAsync(received, timeout.Token);

		return Encoding.UTF8.GetString(received);
	}

	private async Task WaitUntilAsync(Func<Task<bool>> condition, string what)
	{
		DateTime until = DateTime.UtcNow + Patience;

		while (!await condition())
		{
			if (DateTime.UtcNow > until)
				throw new TimeoutException($"Waited {Patience} for: {what}");

			await Task.Delay(100, Token);
		}
	}
}
