// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using FilenQ.Connections.Agent;
using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Sftp;
using FilenQ.Terminal;
using FilenQ.TestSupport;

namespace FilenQ.Remote.Tests;

/// <summary>
/// Logins that sign in with an SSH agent, through the connector, against a real OpenSSH <c>ssh-agent</c> that the test starts and real OpenSSH servers that accept
/// only the keys that the test authorizes (see docs/KNOWN_LIMITATIONS.md for why no password login runs here): the agent signs and nothing secret is held,
/// nothing is asked besides the key of the server, the optional key file names the one key to offer, and a failure says whether it is the agent or the server.
/// Every test gives the connector the socket of its own agent; the agent of the person who runs the tests is never touched.
/// </summary>
[TestClass]
public sealed class RemoteConnectorAgentTests
{
	private const string Program = """
		stty -echo -imaxbel
		printf 'READY\n'
		while IFS= read -r line; do
			printf 'GOT %s\n' "$line"
		done
		""";

	private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	// ---- A login that works ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Files_are_opened_with_a_key_of_the_agent_and_nothing_is_asked_but_the_key_of_the_server_and_nothing_secret_is_read_or_logged()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		await using AgentRig rig = await AgentRig.StartAsync();
		AgentTestKey key = await rig.AddKeyAsync("ops-laptop-9f3c", authorizedBy: [sshd]);
		rig.Harness.Interaction.OnHostKey = _ => true;
		(HostProfile profile, SshEndpoint login) = AgentLogin(sshd);

		RemoteSftpConnection connection = await rig.Harness.Connector.ConnectSftpAsync(profile, login, cancellationToken: Token);
		await using SftpSession session = connection.Session;

		Assert.HasCount(1, rig.Harness.Interaction.HostKeyPrompts);
		Assert.AreEqual(1, rig.Harness.Interaction.Questions, "nothing else is asked: no password, no passphrase");
		Assert.AreEqual(0, rig.Harness.CountingSecrets.Reads, "an agent login holds no secret, so none is read");
		Assert.AreEqual(SftpEntryKind.Directory, (await session.StatAsync(connection.StartPath, Token)).Kind, "the session works");
		await AssertAcceptedAsync(sshd, key);

		string log = rig.Harness.Logger.All;
		Assert.Contains("Offering 1 keys of the SSH agent", log, "the log says what was offered");
		Assert.Contains("Asking the SSH agent to sign with", log);
		AssertNothingOfTheAgentIsLogged(rig, key);

		await using SftpSession again = (await rig.Harness.Connector.ConnectSftpAsync(profile, login, cancellationToken: Token)).Session;

		Assert.AreEqual(1, rig.Harness.Interaction.Questions, "the next connection asks nothing");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_terminal_is_opened_with_a_key_of_the_agent_and_works()
	{
		using TempDirectory directory = new("filenq-remote-agent-terminal");
		string script = directory.Combine("program.sh");
		await File.WriteAllTextAsync(script, Program.ReplaceLineEndings("\n") + "\n", Token);
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { TerminalScript = script }));
		await using AgentRig rig = await AgentRig.StartAsync();
		AgentTestKey key = await rig.AddKeyAsync("terminal-key", authorizedBy: [sshd]);
		await rig.Harness.TrustAsync(sshd, Token);
		(HostProfile profile, SshEndpoint login) = AgentLogin(sshd);

		await using SshTerminalSession session = await rig.Harness.Connector.ConnectTerminalAsync(profile, login, new TerminalSize(100, 30), cancellationToken: Token);

		await ReadUntilAsync(session, "READY");
		await session.WriteAsync("hello\r"u8.ToArray(), Token);
		await ReadUntilAsync(session, "GOT hello");
		Assert.AreEqual(0, rig.Harness.Interaction.Questions, "the server was known and the agent asks nothing");
		await AssertAcceptedAsync(sshd, key);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_forward_for_a_database_is_opened_with_a_key_of_the_agent_and_carries_data()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		await using AgentRig rig = await AgentRig.StartAsync();
		AgentTestKey key = await rig.AddKeyAsync("forward-key", authorizedBy: [sshd]);
		await rig.Harness.TrustAsync(sshd, Token);
		(HostProfile profile, SshEndpoint login) = AgentLogin(sshd);

		await using SshTunnel tunnel = await rig.Harness.Connector.ConnectTunnelAsync(profile, login, "127.0.0.1", echo.Port, Token);

		Assert.AreEqual("through the agent", await EchoAsync(tunnel, "through the agent"));
		Assert.AreEqual(0, rig.Harness.Interaction.Questions, "nothing is asked");
		await AssertAcceptedAsync(sshd, key);
		AssertNothingOfTheAgentIsLogged(rig, key);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	[DataRow(true, true)]
	[DataRow(true, false)]
	[DataRow(false, true)]
	public async Task A_login_with_an_agent_goes_through_a_jump_host_and_may_be_one(bool jumpHostUsesAgent, bool targetUsesAgent)
	{
		await using SshdFixture target = await Integration.StartSftpServerAsync();
		await using SshdFixture bastion = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [target.Port] }));
		await using AgentRig rig = await AgentRig.StartAsync();
		AgentTestKey key = await rig.AddKeyAsync("chain-key", authorizedBy: [bastion, target]);
		await rig.Harness.TrustAsync(bastion, Token);
		await rig.Harness.TrustAsync(target, Token);
		(HostProfile Host, SshEndpoint Login) bastionLogin = Save(rig.Harness, "bastion", bastion, jumpHostUsesAgent);
		(HostProfile targetHost, SshEndpoint targetLogin) = Save(rig.Harness, "target", target, targetUsesAgent, via: bastionLogin);

		RemoteSftpConnection connection = await rig.Harness.Connector.ConnectSftpAsync(targetHost, targetLogin, cancellationToken: Token);
		await using SftpSession session = connection.Session;

		Assert.AreEqual(SftpEntryKind.Directory, (await session.StatAsync(connection.StartPath, Token)).Kind, "the session works, through the jump host");
		Assert.AreEqual(0, rig.Harness.Interaction.Questions, "both servers were known and no secret is needed");
		Assert.Contains("Accepted publickey", bastion.Log, "the jump host logged the login to itself");
		Assert.Contains("Accepted publickey", target.Log, "and the server behind it logged the login to it");

		if (jumpHostUsesAgent)
			await AssertAcceptedAsync(bastion, key);

		if (targetUsesAgent)
			await AssertAcceptedAsync(target, key);

		AssertNothingOfTheAgentIsLogged(rig, key);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_login_that_names_the_key_to_use_offers_that_key_and_one_that_does_not_name_it_runs_out_of_tries_among_many_keys()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		await using AgentRig rig = await AgentRig.StartAsync();

		for (int i = 0; i < 4; i++)
			await rig.AddKeyAsync($"stranger-{i}", authorizedBy: []);

		AgentTestKey wanted = await rig.AddKeyAsync("wanted-5b1e", authorizedBy: [sshd]);
		await rig.Harness.TrustAsync(sshd, Token);

		(HostProfile profile, SshEndpoint login) = AgentLogin(sshd);
		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => rig.Harness.Connector.ConnectSftpAsync(profile, login, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.TooManyAttempts, failure.Reason, "the server stops asking after its limit, so the last key of the agent is never tried");
		Assert.Contains("too many credentials were refused", failure.Message);
		Assert.DoesNotContain("Accepted publickey", sshd.Log, StringComparison.Ordinal);
		Assert.AreEqual(0, rig.Harness.Interaction.Questions, "the person is not asked for a password because of it");

		RemoteFailureDescription description = RemoteFailureDescription.Describe(failure);

		Assert.Contains("name the key to use", description.Message, "and is told what to do");

		(HostProfile byPublic, SshEndpoint publicLogin) = AgentLogin(sshd, keyFile: wanted.PublicPath);
		await AssertSessionWorksAsync(await rig.Harness.Connector.ConnectSftpAsync(byPublic, publicLogin, cancellationToken: Token));

		(HostProfile byPrivate, SshEndpoint privateLogin) = AgentLogin(sshd, keyFile: wanted.PrivatePath);
		await AssertSessionWorksAsync(await rig.Harness.Connector.ConnectSftpAsync(byPrivate, privateLogin, cancellationToken: Token));

		await AssertAcceptedAsync(sshd, wanted);
		AssertNothingOfTheAgentIsLogged(rig, wanted);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_key_file_of_an_agent_login_may_name_an_environment_variable_like_the_file_of_a_key_login()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		await using AgentRig rig = await AgentRig.StartAsync();

		for (int i = 0; i < 4; i++)
			await rig.AddKeyAsync($"stranger-{i}", authorizedBy: []);

		AgentTestKey wanted = await rig.AddKeyAsync("wanted-by-variable", authorizedBy: [sshd]);
		await rig.Harness.TrustAsync(sshd, Token);
		const string variable = "FILENQ_REMOTE_TEST_AGENT_KEY_FILE";
		string? before = Environment.GetEnvironmentVariable(variable);

		try
		{
			Environment.SetEnvironmentVariable(variable, wanted.PublicPath);
			(HostProfile profile, SshEndpoint login) = AgentLogin(sshd, keyFile: $"%{variable}%");

			await AssertSessionWorksAsync(await rig.Harness.Connector.ConnectSftpAsync(profile, login, cancellationToken: Token));
			await AssertAcceptedAsync(sshd, wanted);
		}
		finally
		{
			Environment.SetEnvironmentVariable(variable, before);
		}
	}

	// ---- The agent is not asked to sign for a server that the person did not accept ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_agent_is_asked_to_sign_only_after_the_person_accepted_the_key_of_the_server()
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The agent fixture is not available on Windows.");

			return;
		}

		using TempDirectory scripts = TempDirectory.CreateShort("fqs");
		string asked = scripts.Combine("asked.log");
		string askPass = await WriteAskScriptAsync(scripts, $"echo asked >> '{asked}'\nexit 0");
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		await using AgentRig rig = await AgentRig.StartAsync(askPass);
		AgentTestKey key = await rig.AddKeyAsync("confirm-key", confirmEachUse: true, authorizedBy: [sshd]);
		(HostProfile profile, SshEndpoint login) = AgentLogin(sshd);
		rig.Harness.Interaction.OnHostKey = _ => false;

		RemoteConnectionException declined = await Assert.ThrowsAsync<RemoteConnectionException>(() => rig.Harness.Connector.ConnectSftpAsync(profile, login, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.HostKeyDeclined, declined.Reason);
		await ServerAssert.NothingWasSentAsync(sshd);
		Assert.IsFalse(File.Exists(asked), "the agent was not asked for a signature, so the person was not asked to confirm the key either");

		rig.Harness.Interaction.OnHostKey = _ => true;

		await using SftpSession session = (await rig.Harness.Connector.ConnectSftpAsync(profile, login, cancellationToken: Token)).Session;

		Assert.AreEqual(1, (await File.ReadAllLinesAsync(asked, Token)).Length, "once the server was accepted, the agent asked for the confirmation of the key once");
		await AssertAcceptedAsync(sshd, key);
	}

	// ---- What cannot work is said before the server is bothered, and says whose fault it is ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_agent_that_cannot_be_reached_is_the_failure_and_the_server_is_not_contacted()
	{
		using TempDirectory folder = TempDirectory.CreateShort("fqn");
		using TcpListener listener = Listen();
		Harness harness = new(agent: new UnixSocketAgentTransport(folder.Combine("no-agent-here")));
		(HostProfile profile, SshEndpoint login) = AgentLogin(((IPEndPoint)listener.LocalEndpoint).Port);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(profile, login, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.AgentUnavailable, failure.Reason);
		Assert.AreEqual(0, harness.Interaction.Questions);
		Assert.Contains("failed: AgentUnavailable", harness.Logger.All, StringComparison.Ordinal, "the failure is logged like every other failure to connect");
		Assert.DoesNotContain(folder.Path, failure.Message, StringComparison.Ordinal, "the message does not tell where the agent was looked for");
		Assert.DoesNotContain(folder.Path, harness.Logger.All, StringComparison.Ordinal, "and neither does the log");
		await Task.Delay(200, Token);
		Assert.IsFalse(listener.Pending(), "nothing may be sent to the server");

		RemoteConnectionException terminal = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectTerminalAsync(profile, login, TerminalSize.Default, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.AgentUnavailable, terminal.Reason, "a terminal is told the same");
		Assert.IsFalse(listener.Pending());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_agent_that_cannot_be_used_for_a_jump_host_is_told_before_anybody_is_asked_and_before_any_server_is_contacted()
	{
		await using AgentRig rig = await AgentRig.StartAsync();
		using TcpListener hopListener = Listen();
		using TcpListener targetListener = Listen();
		int hopPort = ((IPEndPoint)hopListener.LocalEndpoint).Port;
		int targetPort = ((IPEndPoint)targetListener.LocalEndpoint).Port;
		(HostProfile hopHost, SshEndpoint hopLogin) = AgentLogin(hopPort);
		rig.Harness.Saved.Add(hopHost);
		SshEndpoint targetLogin = new()
		{
			Id = Guid.NewGuid(),
			Name = "main",
			Host = "127.0.0.1",
			Port = targetPort,
			UserName = "u",
			Authentication = SshAuthMethod.PrivateKey,
			PrivateKeyPath = "/keys/k",
			JumpHost = new EndpointRef(hopHost.Id, hopLogin.Id),
		};
		HostProfile targetHost = new() { Id = Guid.NewGuid(), Name = "target", Address = "127.0.0.1", Endpoints = [targetLogin] };

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => rig.Harness.Connector.ConnectSftpAsync(targetHost, targetLogin, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.AgentUnavailable, failure.Reason);
		Assert.AreEqual(new HostEndpoint("127.0.0.1", hopPort), failure.Endpoint, "the failure says which login of the chain has the agent that cannot be used");
		Assert.AreEqual(0, rig.Harness.Interaction.Questions);
		Assert.Contains($"Connecting to {failure.Endpoint} failed: AgentUnavailable", rig.Harness.Logger.All, StringComparison.Ordinal, "and the log says it of that login");
		await Task.Delay(200, Token);
		Assert.IsFalse(hopListener.Pending(), "nothing may be sent to the jump host");
		Assert.IsFalse(targetListener.Pending(), "nothing may be sent to the server");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_agent_that_holds_no_key_or_is_locked_is_told_as_such_and_works_again_when_it_is_unlocked()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		await using AgentRig rig = await AgentRig.StartAsync();
		await rig.Harness.TrustAsync(sshd, Token);
		(HostProfile profile, SshEndpoint login) = AgentLogin(sshd);

		RemoteConnectionException empty = await Assert.ThrowsAsync<RemoteConnectionException>(() => rig.Harness.Connector.ConnectSftpAsync(profile, login, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.AgentUnavailable, empty.Reason);
		Assert.Contains("holds no key", empty.Message);

		AgentTestKey key = await rig.AddKeyAsync("lockable", authorizedBy: [sshd]);
		await rig.Agent.LockAsync("not-a-real-passphrase");

		RemoteConnectionException locked = await Assert.ThrowsAsync<RemoteConnectionException>(() => rig.Harness.Connector.ConnectSftpAsync(profile, login, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.AgentUnavailable, locked.Reason);
		Assert.Contains("may be locked", locked.Message, "the person is told what to try");
		Assert.DoesNotContain("Accepted publickey", sshd.Log, StringComparison.Ordinal);

		await rig.Agent.UnlockAsync("not-a-real-passphrase");

		await using SftpSession session = (await rig.Harness.Connector.ConnectSftpAsync(profile, login, cancellationToken: Token)).Session;

		await AssertAcceptedAsync(sshd, key);
		Assert.AreEqual(0, rig.Harness.Interaction.Questions);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_key_file_that_names_a_key_that_the_agent_does_not_hold_or_cannot_be_read_is_the_failure_of_the_agent_and_names_the_file_and_not_its_folder()
	{
		await using AgentRig rig = await AgentRig.StartAsync();
		using TcpListener listener = Listen();
		int port = ((IPEndPoint)listener.LocalEndpoint).Port;
		_ = await rig.AddKeyAsync("held", authorizedBy: []);
		AgentTestKey notHeld = await AgentKeys.GenerateAsync(rig.Agent.Folder, "not-held", "ed25519");
		string missing = Path.Combine(rig.Agent.Folder, "missing-file.pub");

		(HostProfile profile, SshEndpoint login) = AgentLogin(port, keyFile: notHeld.PublicPath);
		RemoteConnectionException wrongKey = await Assert.ThrowsAsync<RemoteConnectionException>(() => rig.Harness.Connector.ConnectSftpAsync(profile, login, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.AgentUnavailable, wrongKey.Reason);
		Assert.Contains("does not hold the key that was chosen", wrongKey.Message);

		(HostProfile missingProfile, SshEndpoint missingLogin) = AgentLogin(port, keyFile: missing);
		RemoteConnectionException unreadable = await Assert.ThrowsAsync<RemoteConnectionException>(() => rig.Harness.Connector.ConnectSftpAsync(missingProfile, missingLogin, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.AgentUnavailable, unreadable.Reason);
		Assert.Contains("missing-file.pub", unreadable.Message, "the file is named");
		Assert.DoesNotContain(rig.Agent.Folder, unreadable.Message, StringComparison.Ordinal, "and its folder is not");
		Assert.DoesNotContain(rig.Agent.Folder, rig.Harness.Logger.All, StringComparison.Ordinal);
		Assert.AreEqual(0, rig.Harness.Interaction.Questions);
		await Task.Delay(200, Token);
		Assert.IsFalse(listener.Pending(), "nothing may be sent to the server");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_key_that_the_server_does_not_know_is_a_refused_login_and_the_person_is_not_asked_for_a_password()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		await using AgentRig rig = await AgentRig.StartAsync();
		_ = await rig.AddKeyAsync("stranger", authorizedBy: []);
		await rig.Harness.TrustAsync(sshd, Token);
		(HostProfile profile, SshEndpoint login) = AgentLogin(sshd);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => rig.Harness.Connector.ConnectSftpAsync(profile, login, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.AuthenticationFailed, failure.Reason);
		Assert.AreEqual(0, rig.Harness.Interaction.Questions, "an agent login has nothing to ask for again");
		Assert.AreEqual(0, rig.Harness.CountingSecrets.Reads);
		Assert.DoesNotContain("Accepted publickey", sshd.Log, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_login_by_key_file_does_not_involve_the_agent_at_all()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		(HostProfile profile, SshEndpoint login) = TestProfiles.Make(sshd);

		await AssertSessionWorksAsync(await harness.Connector.ConnectSftpAsync(profile, login, cancellationToken: Token));

		Assert.DoesNotContain("SSH agent", harness.Logger.All, StringComparison.Ordinal, "a login by key file does not involve the agent");
	}

	// ---- Helpers ----

	private static (HostProfile Profile, SshEndpoint Login) AgentLogin(SshdFixture sshd, string? keyFile = null)
		=> TestProfiles.Make(sshd, context => context.Base with { Authentication = SshAuthMethod.Agent, PrivateKeyPath = keyFile });

	private static (HostProfile Profile, SshEndpoint Login) AgentLogin(int port, string? keyFile = null)
	{
		SshEndpoint login = new()
		{
			Id = Guid.NewGuid(),
			Name = "main",
			Host = "127.0.0.1",
			Port = port,
			UserName = "u",
			Authentication = SshAuthMethod.Agent,
			PrivateKeyPath = keyFile,
		};

		return (new HostProfile { Id = Guid.NewGuid(), Name = "n", Address = "127.0.0.1", Endpoints = [login] }, login);
	}

	/// <summary>Saves a host with one login to <paramref name="sshd"/> in the harness, by agent or by the key file that the server accepts; the login goes through <paramref name="via"/> when that is given.</summary>
	private static (HostProfile Host, SshEndpoint Login) Save(Harness harness, string name, SshdFixture sshd, bool useAgent, (HostProfile Host, SshEndpoint Login)? via = null)
	{
		(HostProfile made, SshEndpoint login) = TestProfiles.Make(sshd, context =>
		{
			SshEndpoint endpoint = context.Base with { JumpHost = via is { } hop ? new EndpointRef(hop.Host.Id, hop.Login.Id) : null };

			return useAgent ? endpoint with { Authentication = SshAuthMethod.Agent, PrivateKeyPath = null } : endpoint;
		});
		HostProfile host = made with { Name = name };

		harness.Saved.Add(host);

		return (host, login);
	}

	private static TcpListener Listen()
	{
		TcpListener listener = new(IPAddress.Loopback, 0);
		listener.Start();

		return listener;
	}

	private async Task AssertSessionWorksAsync(RemoteSftpConnection connection)
	{
		await using SftpSession session = connection.Session;

		Assert.AreEqual(SftpEntryKind.Directory, (await session.StatAsync(connection.StartPath, Token)).Kind, "the session works");
	}

	[UnsupportedOSPlatform("windows")]
	private async Task<string> WriteAskScriptAsync(TempDirectory directory, string body)
	{
		string path = directory.Combine("ask.sh");

		await File.WriteAllTextAsync(path, "#!/bin/sh\n" + body + "\n", Token);
		File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

		return path;
	}

	/// <summary>The log of the server says that it accepted this key, and which one: the fingerprint is on the line of the acceptance, not on a line about a refusal.</summary>
	private static async Task AssertAcceptedAsync(SshdFixture sshd, AgentTestKey key)
	{
		Assert.IsTrue(await sshd.WaitForLogAsync("Accepted publickey", TimeSpan.FromSeconds(10)), "the server never accepted a key. Log:" + Environment.NewLine + sshd.Log);

		string accepted = $@"Accepted publickey for \S+ from \S+ port \d+ ssh2: \S+ {Regex.Escape(key.Public.FingerprintSha256)}";
		Assert.IsTrue(
			Regex.IsMatch(sshd.Log, accepted, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)),
			"the server accepted another key. Log:" + Environment.NewLine + sshd.Log);
	}

	/// <summary>The log carries counts, types and fingerprints. It never carries where the agent is, the name that the agent keeps with a key, or where the key files are.</summary>
	private static void AssertNothingOfTheAgentIsLogged(AgentRig rig, AgentTestKey key)
	{
		string log = rig.Harness.Logger.All;

		Assert.DoesNotContain(rig.Agent.SocketPath, log, StringComparison.Ordinal, "where the agent is");
		Assert.DoesNotContain(rig.Agent.Folder, log, StringComparison.Ordinal, "where the key files are");
		Assert.DoesNotContain(Path.GetFileName(key.PrivatePath), log, StringComparison.Ordinal, "the name that the agent keeps with the key");
		Assert.DoesNotContain(key.PublicLine.Split(' ')[1], log, StringComparison.Ordinal, "the key itself");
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

	/// <summary>An agent that the test started, and a connector that reaches that agent and no other.</summary>
	private sealed class AgentRig : IAsyncDisposable
	{
		private AgentRig(SshAgentFixture agent)
		{
			Agent = agent;
			Harness = new Harness(agent: new UnixSocketAgentTransport(agent.SocketPath));
		}

		public SshAgentFixture Agent { get; }

		public Harness Harness { get; }

		public static async Task<AgentRig> StartAsync(string? askPassScript = null)
			=> new(await Integration.RequireAsync(() => SshAgentFixture.StartAsync(askPassScript)));

		/// <summary>Makes a key, puts it into the agent and lets the servers accept it.</summary>
		public async Task<AgentTestKey> AddKeyAsync(string name, IReadOnlyList<SshdFixture> authorizedBy, bool confirmEachUse = false)
		{
			AgentTestKey key = await AgentKeys.GenerateAsync(Agent.Folder, name, "ed25519");
			await Agent.AddAsync(key.PrivatePath, confirmEachUse);

			foreach (SshdFixture server in authorizedBy)
				await server.AuthorizeAsync(key.PublicLine);

			return key;
		}

		public ValueTask DisposeAsync()
			=> Agent.DisposeAsync();
	}
}
