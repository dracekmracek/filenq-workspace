// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text.RegularExpressions;
using FilenQ.Connections.Agent;
using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Keys;
using FilenQ.Connections.Ssh;
using FilenQ.TestSupport;
using Microsoft.Extensions.Logging;
using Renci.SshNet;

namespace FilenQ.Connections.Tests.Agent;

/// <summary>
/// Logging in to a real OpenSSH server with the keys of a real <c>ssh-agent</c>, and with an agent that is a script for what no real agent does. The proof that a login worked is the
/// log of the server (which key it accepted), not the client's own word.
/// </summary>
[TestClass]
public sealed class AgentAuthenticationTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	// ---- Logging in ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	[DataRow("ed25519", 0)]
	[DataRow("ecdsa", 256)]
	[DataRow("ecdsa", 384)]
	[DataRow("ecdsa", 521)]
	[DataRow("rsa", 3072)]
	public async Task A_key_of_the_agent_logs_in_and_the_server_says_which_key_it_accepted(string type, int bits)
	{
		await using Rig rig = await Rig.StartAsync();
		AgentTestKey key = await rig.AddKeyAsync("login-key", type, bits, authorize: true);

		using SshConnection<SshClient> connection = await rig.ConnectAsync(new AgentAuthentication(rig.Agent.Transport()), Token);

		Assert.IsTrue(connection.Client.IsConnected);
		await rig.AssertAcceptedAsync(key);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_rsa_key_is_offered_with_sha512_first_and_with_sha256_when_the_server_does_not_take_sha512()
	{
		await using Rig rig = await Rig.StartAsync(new SshdFixtureOptions { PubkeyAcceptedAlgorithms = "rsa-sha2-256" });
		AgentTestKey key = await rig.AddKeyAsync("rsa-key", "rsa", 3072, authorize: true);

		using SshConnection<SshClient> connection = await rig.ConnectAsync(new AgentAuthentication(rig.Agent.Transport()), Token);

		await rig.AssertAcceptedAsync(key);
		Assert.Contains("signature algorithm rsa-sha2-512 not in PubkeyAcceptedAlgorithms", rig.Sshd.Log, StringComparison.Ordinal, "the server was offered SHA-512 first and said it does not take it:" + Environment.NewLine + rig.Sshd.Log);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_rsa_key_logs_in_with_sha512_when_the_server_takes_only_that()
	{
		await using Rig rig = await Rig.StartAsync(new SshdFixtureOptions { PubkeyAcceptedAlgorithms = "rsa-sha2-512" });
		AgentTestKey key = await rig.AddKeyAsync("rsa-key", "rsa", 3072, authorize: true);

		using SshConnection<SshClient> connection = await rig.ConnectAsync(new AgentAuthentication(rig.Agent.Transport()), Token);

		await rig.AssertAcceptedAsync(key);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_takes_only_the_sha1_signature_of_rsa_refuses_the_key_because_that_signature_is_never_made()
	{
		await using Rig rig = await Rig.StartAsync(new SshdFixtureOptions { PubkeyAcceptedAlgorithms = "ssh-rsa" });
		await rig.AddKeyAsync("rsa-key", "rsa", 3072, authorize: true);

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(() => rig.ConnectAsync(new AgentAuthentication(rig.Agent.Transport()), Token));

		Assert.AreEqual(SshConnectionFailureReason.AuthenticationFailed, failure.Reason);
		Assert.DoesNotContain("Accepted publickey", rig.Sshd.Log, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_key_that_the_server_does_not_know_is_refused_like_any_other_credential()
	{
		await using Rig rig = await Rig.StartAsync();
		await rig.AddKeyAsync("stranger", "ed25519", 0, authorize: false);

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(() => rig.ConnectAsync(new AgentAuthentication(rig.Agent.Transport()), Token));

		Assert.AreEqual(SshConnectionFailureReason.AuthenticationFailed, failure.Reason);
		Assert.IsNotInstanceOfType<SshHostKeyVerificationException>(failure);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_key_that_the_server_knows_is_found_among_the_keys_of_the_agent()
	{
		await using Rig rig = await Rig.StartAsync();
		await rig.AddKeyAsync("stranger-1", "ed25519", 0, authorize: false);
		AgentTestKey known = await rig.AddKeyAsync("known", "ecdsa", 256, authorize: true);

		using SshConnection<SshClient> connection = await rig.ConnectAsync(new AgentAuthentication(rig.Agent.Transport()), Token);

		await rig.AssertAcceptedAsync(known);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Many_keys_use_up_the_tries_of_the_server_unless_the_key_to_use_is_chosen()
	{
		await using Rig rig = await Rig.StartAsync();

		for (int i = 0; i < 4; i++)
			await rig.AddKeyAsync($"stranger-{i}", "ed25519", 0, authorize: false);

		AgentTestKey known = await rig.AddKeyAsync("known", "ed25519", 0, authorize: true);

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(() => rig.ConnectAsync(new AgentAuthentication(rig.Agent.Transport()), Token));
		Assert.AreEqual(SshConnectionFailureReason.TooManyAttempts, failure.Reason, "the server stops asking after its limit, so the last key is never tried");
		Assert.DoesNotContain("Accepted publickey", rig.Sshd.Log, StringComparison.Ordinal);

		using SshConnection<SshClient> connection = await rig.ConnectAsync(new AgentAuthentication(rig.Agent.Transport(), onlyKeys: [known.Public]), Token);

		await rig.AssertAcceptedAsync(known);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_public_key_file_names_the_key_to_use_among_many_and_so_does_the_file_of_the_private_key_with_its_public_key_next_to_it()
	{
		await using Rig rig = await Rig.StartAsync();

		for (int i = 0; i < 4; i++)
			await rig.AddKeyAsync($"stranger-{i}", "ed25519", 0, authorize: false);

		AgentTestKey known = await rig.AddKeyAsync("known", "ed25519", 0, authorize: true);

		using (SshConnection<SshClient> byPublicFile = await rig.ConnectAsync(new AgentAuthentication(rig.Agent.Transport(), keyFile: known.PublicPath), Token))
			Assert.IsTrue(byPublicFile.Client.IsConnected);

		using SshConnection<SshClient> byPrivateFile = await rig.ConnectAsync(new AgentAuthentication(rig.Agent.Transport(), keyFile: known.PrivatePath), Token);

		Assert.IsTrue(byPrivateFile.Client.IsConnected);
		await rig.AssertAcceptedAsync(known);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_cannot_name_a_key_fails_at_once_names_the_file_and_not_its_folder_and_the_agent_and_the_server_are_not_bothered()
	{
		using TempDirectory folder = TempDirectory.CreateShort("fqk");
		await using SilentTcpServer silent = new();
		await using FakeAgentServer fake = FakeAgentServer.StartUnix(FakeAgentServer.AnswerWith(AgentTestData.IdentitiesAnswer([])));
		AgentTestKey stray = await Integration.GenerateKeyAsync(folder.Path, "stray", "ed25519");
		string privateWithoutPublic = folder.Combine("only-private");
		File.Copy(stray.PrivatePath, privateWithoutPublic);
		string garbage = folder.Combine("garbage.txt");
		await File.WriteAllTextAsync(garbage, "this is not a key", Token);
		string brokenNeighbour = folder.Combine("broken");
		await File.WriteAllTextAsync(brokenNeighbour, "not a key either", Token);
		await File.WriteAllTextAsync(brokenNeighbour + ".pub", "ssh-ed25519 AAAA", Token);

		string[] unusable = [folder.Combine("missing.pub"), folder.Path, garbage, privateWithoutPublic, brokenNeighbour];

		foreach (string path in unusable)
		{
			SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
				() => Rig.ConnectToAsync("127.0.0.1", silent.Port, new InMemoryHostKeyStore(), new AgentAuthentication(fake.Transport, keyFile: path), Token));

			Assert.AreEqual(SshConnectionFailureReason.AgentUnavailable, failure.Reason, path);
			Assert.Contains(Path.GetFileName(path), failure.Message, StringComparison.Ordinal, path);
			Assert.DoesNotContain(folder.Path, failure.Message, StringComparison.Ordinal, "only the name of the file is given");
		}

		Assert.AreEqual(0, fake.Accepted, "the agent is not asked while the file is unusable");
		Assert.AreEqual(0, silent.AcceptedConnections);
	}

	[TestMethod]
	public void The_keys_to_use_are_chosen_by_keys_or_by_a_file_and_a_file_has_a_name()
	{
		SshPublicKey key = AgentTestData.Key(AgentTestData.Ed25519Blob());

		Assert.ThrowsExactly<ArgumentException>(() => _ = new AgentAuthentication(onlyKeys: [key], keyFile: "key.pub"));
		Assert.ThrowsExactly<ArgumentException>(() => _ = new AgentAuthentication(keyFile: " "));
		Assert.ThrowsExactly<ArgumentException>(() => _ = new AgentAuthentication(keyFile: string.Empty));
		_ = new AgentAuthentication(keyFile: "key.pub");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task One_authentication_can_be_used_for_one_connection_after_the_other_and_for_two_at_once()
	{
		await using Rig rig = await Rig.StartAsync();
		AgentTestKey key = await rig.AddKeyAsync("login-key", "ed25519", 0, authorize: true);
		AgentAuthentication authentication = new(rig.Agent.Transport());

		using (SshConnection<SshClient> first = await rig.ConnectAsync(authentication, Token))
			Assert.IsTrue(first.Client.IsConnected);

		Task<SshConnection<SshClient>> a = rig.ConnectAsync(authentication, Token);
		Task<SshConnection<SshClient>> b = rig.ConnectAsync(authentication, Token);
		using SshConnection<SshClient> second = await a;
		using SshConnection<SshClient> third = await b;

		Assert.IsTrue(second.Client.IsConnected);
		Assert.IsTrue(third.Client.IsConnected);
		await rig.AssertAcceptedAsync(key);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_key_that_needs_a_confirmation_logs_in_when_the_person_agrees_and_is_the_agent_not_signing_when_the_person_declines()
	{
		using TempDirectory scripts = TempDirectory.CreateShort("fqs");
		string approval = scripts.Combine("yes");
		string askPass = scripts.Combine("ask.sh");

		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The agent fixture is not available on Windows.");

			return;
		}

		await File.WriteAllTextAsync(askPass, $"#!/bin/sh\n[ -f '{approval}' ]\n", Token);
		File.SetUnixFileMode(askPass, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

		await using Rig rig = await Rig.StartAsync(askPassScript: askPass);
		AgentTestKey key = await rig.AddKeyAsync("confirm-key", "ed25519", 0, authorize: true, confirmEachUse: true);

		SshConnectionFailedException declined = await Assert.ThrowsAsync<SshConnectionFailedException>(() => rig.ConnectAsync(new AgentAuthentication(rig.Agent.Transport()), Token));
		Assert.AreEqual(SshConnectionFailureReason.AgentUnavailable, declined.Reason);
		Assert.DoesNotContain("Accepted publickey", rig.Sshd.Log, StringComparison.Ordinal);

		await File.WriteAllTextAsync(approval, "yes", Token);

		using SshConnection<SshClient> connection = await rig.ConnectAsync(new AgentAuthentication(rig.Agent.Transport()), Token);

		await rig.AssertAcceptedAsync(key);
	}

	// ---- Nothing to log in with: the server is never contacted ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_agent_without_keys_fails_at_once_and_the_server_is_not_contacted()
	{
		await using SshAgentFixture agent = await Integration.RequireAsync(() => SshAgentFixture.StartAsync());
		await using SilentTcpServer silent = new();

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => Rig.ConnectToAsync("127.0.0.1", silent.Port, new InMemoryHostKeyStore(), new AgentAuthentication(agent.Transport()), Token));

		Assert.AreEqual(SshConnectionFailureReason.AgentUnavailable, failure.Reason);
		Assert.Contains("holds no key", failure.Message, StringComparison.Ordinal);
		await Task.Delay(200, Token);
		Assert.AreEqual(0, silent.AcceptedConnections);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_locked_agent_is_an_agent_without_keys_and_says_it_may_be_locked()
	{
		await using SshAgentFixture agent = await Integration.RequireAsync(() => SshAgentFixture.StartAsync());
		await using SilentTcpServer silent = new();
		AgentTestKey key = await AgentKeys.GenerateAsync(agent.Folder, "locked-key", "ed25519");
		await agent.AddAsync(key.PrivatePath);
		await agent.LockAsync("lock-password-for-a-test");

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => Rig.ConnectToAsync("127.0.0.1", silent.Port, new InMemoryHostKeyStore(), new AgentAuthentication(agent.Transport()), Token));

		Assert.AreEqual(SshConnectionFailureReason.AgentUnavailable, failure.Reason);
		Assert.Contains("locked", failure.Message, StringComparison.Ordinal);
		Assert.AreEqual(0, silent.AcceptedConnections);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_check_finds_out_whether_a_login_can_be_tried_without_asking_the_agent_to_sign_and_without_any_server()
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The agent fixture is not available on Windows.");

			return;
		}

		using TempDirectory scripts = TempDirectory.CreateShort("fqs");
		string asked = scripts.Combine("asked.log");
		string askPass = scripts.Combine("ask.sh");
		await File.WriteAllTextAsync(askPass, $"#!/bin/sh\necho asked >> '{asked}'\nexit 0\n", Token);
		File.SetUnixFileMode(askPass, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

		await using SshAgentFixture agent = await Integration.RequireAsync(() => SshAgentFixture.StartAsync(askPass));
		CapturingLogger logger = new();
		AgentAuthentication nothingChosen = new(agent.Transport(), logger: logger);

		SshConnectionFailedException empty = await Assert.ThrowsAsync<SshConnectionFailedException>(() => nothingChosen.CheckAsync(Token));
		Assert.AreEqual(SshConnectionFailureReason.AgentUnavailable, empty.Reason);
		Assert.Contains("holds no key", empty.Message, StringComparison.Ordinal);

		AgentTestKey held = await AgentKeys.GenerateAsync(agent.Folder, "held", "ed25519");
		AgentTestKey notHeld = await AgentKeys.GenerateAsync(agent.Folder, "not-held", "ed25519");
		await agent.AddAsync(held.PrivatePath, confirmEachUse: true);

		await nothingChosen.CheckAsync(Token);
		await new AgentAuthentication(agent.Transport(), keyFile: held.PublicPath).CheckAsync(Token);
		await new AgentAuthentication(agent.Transport(), keyFile: held.PrivatePath).CheckAsync(Token);
		await new AgentAuthentication(agent.Transport(), onlyKeys: [held.Public]).CheckAsync(Token);

		SshConnectionFailedException notThere = await Assert.ThrowsAsync<SshConnectionFailedException>(() => new AgentAuthentication(agent.Transport(), keyFile: notHeld.PublicPath).CheckAsync(Token));
		Assert.AreEqual(SshConnectionFailureReason.AgentUnavailable, notThere.Reason);
		Assert.Contains("does not hold the key that was chosen", notThere.Message, StringComparison.Ordinal);

		SshConnectionFailedException unreadable = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => new AgentAuthentication(agent.Transport(), keyFile: Path.Combine(agent.Folder, "no-such-file.pub")).CheckAsync(Token));
		Assert.AreEqual(SshConnectionFailureReason.AgentUnavailable, unreadable.Reason);
		Assert.DoesNotContain(agent.Folder, unreadable.Message, StringComparison.Ordinal);

		Assert.IsFalse(File.Exists(asked), "a check never asks the agent to sign, so the person is never asked to confirm a key");
		Assert.DoesNotContain("Offering", string.Join('\n', logger.Messages), StringComparison.Ordinal, "and it is not an offer to a server, so it does not log one");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_check_that_is_canceled_is_canceled_and_not_a_failure_of_the_agent()
	{
		await using SshAgentFixture agent = await Integration.RequireAsync(() => SshAgentFixture.StartAsync());
		AgentTestKey key = await AgentKeys.GenerateAsync(agent.Folder, "held", "ed25519");
		await agent.AddAsync(key.PrivatePath);
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(() => new AgentAuthentication(agent.Transport()).CheckAsync(canceled.Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task No_agent_fails_at_once_and_the_server_is_not_contacted()
	{
		using TempDirectory folder = TempDirectory.CreateShort("fqn");
		await using SilentTcpServer silent = new();

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => Rig.ConnectToAsync("127.0.0.1", silent.Port, new InMemoryHostKeyStore(), new AgentAuthentication(new UnixSocketAgentTransport(folder.Combine("no-agent-here"))), Token));

		Assert.AreEqual(SshConnectionFailureReason.AgentUnavailable, failure.Reason);
		Assert.IsInstanceOfType<SshAgentException>(failure.InnerException);
		Assert.Contains("No SSH agent was found", failure.Message, StringComparison.Ordinal);
		Assert.DoesNotContain(folder.Path, failure.Message, StringComparison.Ordinal);
		await Task.Delay(200, Token);
		Assert.AreEqual(0, silent.AcceptedConnections);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_chosen_key_that_the_agent_does_not_hold_fails_at_once_and_names_the_key_by_its_fingerprint()
	{
		await using SshAgentFixture agent = await Integration.RequireAsync(() => SshAgentFixture.StartAsync());
		await using SilentTcpServer silent = new();
		AgentTestKey held = await AgentKeys.GenerateAsync(agent.Folder, "held", "ed25519");
		AgentTestKey chosen = await AgentKeys.GenerateAsync(agent.Folder, "chosen", "ed25519");
		await agent.AddAsync(held.PrivatePath);

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => Rig.ConnectToAsync("127.0.0.1", silent.Port, new InMemoryHostKeyStore(), new AgentAuthentication(agent.Transport(), onlyKeys: [chosen.Public]), Token));

		Assert.AreEqual(SshConnectionFailureReason.AgentUnavailable, failure.Reason);
		Assert.Contains(chosen.Public.FingerprintSha256, failure.Message, StringComparison.Ordinal);
		Assert.AreEqual(0, silent.AcceptedConnections);
	}

	// ---- An agent that does what no real agent does ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_agent_that_goes_away_when_it_is_asked_to_sign_is_reported_as_the_agent_and_the_connection_does_not_hang()
	{
		await using Rig rig = await Rig.StartAsync();
		AgentTestKey key = await AgentKeys.GenerateAsync(rig.Agent.Folder, "listed", "ed25519");
		await rig.Sshd.AuthorizeAsync(key.PublicLine);
		await using FakeAgentServer fake = FakeAgentServer.StartUnix(connection => ListsTheKeyThenAsync(connection, key, static _ => Task.CompletedTask));

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(() => rig.ConnectAsync(new AgentAuthentication(fake.Transport), Token));

		Assert.AreEqual(SshConnectionFailureReason.AgentUnavailable, failure.Reason);
		Assert.IsInstanceOfType<SshAgentException>(failure.InnerException);
		Assert.AreEqual(SshAgentFailureReason.Disconnected, ((SshAgentException)failure.InnerException).Reason);
		Assert.DoesNotContain("Accepted publickey", rig.Sshd.Log, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_sign_request_that_is_never_answered_ends_with_the_time_for_signing()
	{
		await using Rig rig = await Rig.StartAsync();
		AgentTestKey key = await AgentKeys.GenerateAsync(rig.Agent.Folder, "listed", "ed25519");
		await rig.Sshd.AuthorizeAsync(key.PublicLine);
		await using FakeAgentServer fake = FakeAgentServer.StartUnix(connection => ListsTheKeyThenAsync(connection, key, static c => Task.Delay(Timeout.Infinite, c.Stopped)));

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => rig.ConnectAsync(new AgentAuthentication(fake.Transport, signTimeout: TimeSpan.FromMilliseconds(700)), Token));

		Assert.AreEqual(SshConnectionFailureReason.AgentUnavailable, failure.Reason);
		Assert.IsInstanceOfType<SshAgentException>(failure.InnerException);
		Assert.AreEqual(SshAgentFailureReason.TimedOut, ((SshAgentException)failure.InnerException).Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_login_that_is_canceled_while_the_agent_is_asked_to_sign_ends_at_once()
	{
		await using Rig rig = await Rig.StartAsync();
		AgentTestKey key = await AgentKeys.GenerateAsync(rig.Agent.Folder, "listed", "ed25519");
		await rig.Sshd.AuthorizeAsync(key.PublicLine);
		await using FakeAgentServer fake = FakeAgentServer.StartUnix(connection => ListsTheKeyThenAsync(connection, key, static c => Task.Delay(Timeout.Infinite, c.Stopped)));
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);

		Task<SshConnection<SshClient>> login = rig.ConnectAsync(new AgentAuthentication(fake.Transport), cancel.Token);

		// The agent has seen the request to sign: the login is waiting for the person, who never answers.
		await WaitUntilAsync(() => fake.Requests.Any(static r => r[0] == 13), TimeSpan.FromSeconds(10));
		System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
		await cancel.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(() => login);

		Assert.IsLessThan(TimeSpan.FromSeconds(5), watch.Elapsed);
		Assert.DoesNotContain("Accepted publickey", rig.Sshd.Log, StringComparison.Ordinal);
	}

	// ---- What is logged ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_log_of_a_login_holds_the_fingerprint_and_never_the_comment_the_address_of_the_agent_or_a_signature()
	{
		await using Rig rig = await Rig.StartAsync();
		AgentTestKey key = await rig.AddKeyAsync("PRIVATE-NAME-OF-THE-KEY", "ed25519", 0, authorize: true);
		CapturingLogger logger = new();

		using SshConnection<SshClient> connection = await rig.ConnectAsync(new AgentAuthentication(rig.Agent.Transport(), logger: logger), Token, logger);

		string log = string.Join('\n', logger.Messages);
		Assert.Contains(key.Public.FingerprintSha256, log, StringComparison.Ordinal);
		Assert.DoesNotContain("PRIVATE-NAME-OF-THE-KEY", log, StringComparison.Ordinal);
		Assert.DoesNotContain(rig.Agent.SocketPath, log, StringComparison.Ordinal);
		Assert.DoesNotContain(rig.Agent.Folder, log, StringComparison.Ordinal);
		Assert.DoesNotContain(Convert.ToBase64String(key.Public.AsSpan().ToArray()), log, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task An_offer_to_a_server_is_logged_with_how_many_keys_are_offered_and_how_many_are_not_and_why()
	{
		byte[] first = AgentTestData.Ed25519Blob(1);
		byte[] second = AgentTestData.Ed25519Blob(2);
		byte[] answer = AgentTestData.IdentitiesAnswer([(first, "one"), (second, "two"), (AgentTestData.SecurityKeyBlob(), "security"), (AgentTestData.CertificateBlob(), "certificate")]);
		CapturingLogger everything = new();
		CapturingLogger chosen = new();

		using (await new AgentAuthentication(new ScriptedTransport(answer), logger: everything).PrepareAsync("user", Token))
		{
		}

		using (await new AgentAuthentication(new ScriptedTransport(answer), onlyKeys: [AgentTestData.Key(second)], logger: chosen).PrepareAsync("user", Token))
		{
		}

		Assert.Contains(
			"Offering 2 keys of the SSH agent to the server; 2 are not offered (certificates, keys in security keys and key types that are not taken).",
			string.Join('\n', everything.Messages),
			StringComparison.Ordinal);
		Assert.Contains(
			"Offering 1 keys of the SSH agent to the server; 3 are not offered (only the chosen key is offered).",
			string.Join('\n', chosen.Messages),
			StringComparison.Ordinal);
	}

	// ---- The authentication as a value ----

	[TestMethod]
	public void A_choice_of_keys_names_at_least_one_key()
	{
		Assert.ThrowsExactly<ArgumentException>(() => _ = new AgentAuthentication(onlyKeys: []));
		_ = new AgentAuthentication(onlyKeys: null);
		_ = new AgentAuthentication(onlyKeys: [AgentTestData.Key(AgentTestData.Ed25519Blob())]);
	}

	[TestMethod]
	public void The_keys_are_offered_in_the_order_of_the_agent_and_the_keys_of_security_keys_are_left_out()
	{
		SshPublicKey first = AgentTestData.Key(AgentTestData.Ed25519Blob(1));
		SshPublicKey securityKey = AgentTestData.Key(AgentTestData.SecurityKeyBlob());
		SshPublicKey second = AgentTestData.Key(AgentTestData.RsaBlob(3072, 2));

		IReadOnlyList<SshPublicKey> offered = AgentAuthentication.Choose(new SshAgentIdentities([first, securityKey, second], 0), null, out string? problem);

		CollectionAssert.AreEqual(new[] { first, second }, offered.ToArray());
		Assert.IsNull(problem);
	}

	[TestMethod]
	public void An_agent_without_keys_is_explained_as_one_that_may_be_locked()
	{
		IReadOnlyList<SshPublicKey> offered = AgentAuthentication.Choose(new SshAgentIdentities([], 0), null, out string? problem);

		Assert.IsEmpty(offered);
		Assert.IsNotNull(problem);
		Assert.Contains("holds no key", problem, StringComparison.Ordinal);
		Assert.Contains("locked", problem, StringComparison.Ordinal);
	}

	[TestMethod]
	public void An_agent_with_only_keys_in_security_keys_is_explained_as_one_whose_keys_cannot_be_used()
	{
		SshPublicKey securityKey = AgentTestData.Key(AgentTestData.SecurityKeyBlob());

		IReadOnlyList<SshPublicKey> offered = AgentAuthentication.Choose(new SshAgentIdentities([securityKey], 0), null, out string? problem);

		Assert.IsEmpty(offered);
		Assert.IsNotNull(problem);
		Assert.Contains("holds only keys that live in a security key", problem, StringComparison.Ordinal);
		Assert.DoesNotContain("certificates", problem, StringComparison.Ordinal);
	}

	[TestMethod]
	public void An_agent_with_a_key_in_a_security_key_and_a_certificate_is_explained_as_one_with_no_key_that_can_be_used()
	{
		SshPublicKey securityKey = AgentTestData.Key(AgentTestData.SecurityKeyBlob());

		IReadOnlyList<SshPublicKey> offered = AgentAuthentication.Choose(new SshAgentIdentities([securityKey], 1), null, out string? problem);

		Assert.IsEmpty(offered);
		Assert.IsNotNull(problem);
		Assert.Contains("certificates", problem, StringComparison.Ordinal);
		Assert.DoesNotContain("holds only keys that live in a security key", problem, StringComparison.Ordinal);
	}

	[TestMethod]
	public void An_agent_with_only_certificates_is_explained_as_one_with_no_key_that_can_be_used()
	{
		IReadOnlyList<SshPublicKey> offered = AgentAuthentication.Choose(new SshAgentIdentities([], 2), null, out string? problem);

		Assert.IsEmpty(offered);
		Assert.IsNotNull(problem);
		Assert.Contains("certificates", problem, StringComparison.Ordinal);
		Assert.DoesNotContain("holds no key.", problem, StringComparison.Ordinal);
	}

	[TestMethod]
	public void Only_the_chosen_keys_are_offered_and_a_key_that_the_agent_does_not_hold_is_no_error_while_another_is_held()
	{
		SshPublicKey a = AgentTestData.Key(AgentTestData.Ed25519Blob(1));
		SshPublicKey b = AgentTestData.Key(AgentTestData.Ed25519Blob(2));
		SshPublicKey c = AgentTestData.Key(AgentTestData.Ed25519Blob(3));

		IReadOnlyList<SshPublicKey> offered = AgentAuthentication.Choose(new SshAgentIdentities([a, b, c], 0), [c, a, AgentTestData.Key(AgentTestData.Ed25519Blob(9))], out string? problem);

		CollectionAssert.AreEqual(new[] { a, c }, offered.ToArray(), "in the order of the agent");
		Assert.IsNull(problem);
	}

	[TestMethod]
	public void A_choice_of_keys_none_of_which_is_held_names_the_key_when_it_is_one_and_says_so_when_there_are_several()
	{
		SshPublicKey held = AgentTestData.Key(AgentTestData.Ed25519Blob(1));
		SshPublicKey one = AgentTestData.Key(AgentTestData.Ed25519Blob(2));
		SshPublicKey two = AgentTestData.Key(AgentTestData.Ed25519Blob(3));

		Assert.IsEmpty(AgentAuthentication.Choose(new SshAgentIdentities([held], 0), [one], out string? single));
		Assert.IsEmpty(AgentAuthentication.Choose(new SshAgentIdentities([held], 0), [one, two], out string? several));

		Assert.IsNotNull(single);
		Assert.IsNotNull(several);
		Assert.Contains(one.FingerprintSha256, single, StringComparison.Ordinal);
		Assert.Contains("any of the keys", several, StringComparison.Ordinal);
		Assert.DoesNotContain(one.FingerprintSha256, several, StringComparison.Ordinal);
	}

	[TestMethod]
	public void A_chosen_key_in_a_security_key_is_not_offered()
	{
		SshPublicKey securityKey = AgentTestData.Key(AgentTestData.SecurityKeyBlob());

		IReadOnlyList<SshPublicKey> offered = AgentAuthentication.Choose(new SshAgentIdentities([securityKey], 0), [securityKey], out string? problem);

		Assert.IsEmpty(offered);
		Assert.IsNotNull(problem);
	}

	// ---- Helpers ----

	/// <summary>The fake agent lists this key (the server knows it) and hands the sign request to <paramref name="onSign"/>.</summary>
	private static async Task ListsTheKeyThenAsync(FakeAgentConnection connection, AgentTestKey key, Func<FakeAgentConnection, Task> onSign)
	{
		byte[] request = await connection.ReadRequestAsync();

		if (request[0] == 11)
			await connection.ReplyAsync(AgentTestData.IdentitiesAnswer([(key.Public.AsSpan().ToArray(), "listed")]));
		else
			await onSign(connection);
	}

	private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
	{
		DateTime end = DateTime.UtcNow + timeout;

		while (!condition())
		{
			Assert.IsLessThan(end, DateTime.UtcNow, "the awaited condition did not come true in time");
			await Task.Delay(25);
		}
	}

	/// <summary>A real agent and a real server that trusts the host key, for one test.</summary>
	private sealed class Rig : IAsyncDisposable
	{
		private readonly InMemoryHostKeyStore _store = new();

		private Rig(SshAgentFixture agent, SshdFixture sshd)
		{
			Agent = agent;
			Sshd = sshd;
		}

		public SshAgentFixture Agent { get; }

		public SshdFixture Sshd { get; }

		public static async Task<Rig> StartAsync(SshdFixtureOptions? server = null, string? askPassScript = null)
		{
			SshAgentFixture agent = await Integration.RequireAsync(() => SshAgentFixture.StartAsync(askPassScript));

			try
			{
				SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(server));
				Rig rig = new(agent, sshd);
				await TunnelTestHelpers.TrustAsync(rig._store, sshd, CancellationToken.None);

				return rig;
			}
			catch
			{
				await agent.DisposeAsync();
				throw;
			}
		}

		/// <summary>Makes a key, puts it into the agent and, if asked, lets the server accept it.</summary>
		public async Task<AgentTestKey> AddKeyAsync(string name, string type, int bits, bool authorize, bool confirmEachUse = false)
		{
			AgentTestKey key = await AgentKeys.GenerateAsync(Agent.Folder, name, type, bits);
			await Agent.AddAsync(key.PrivatePath, confirmEachUse);

			if (authorize)
				await Sshd.AuthorizeAsync(key.PublicLine);

			return key;
		}

		public Task<SshConnection<SshClient>> ConnectAsync(AgentAuthentication authentication, CancellationToken cancellationToken, ILogger? logger = null)
			=> ConnectToAsync("127.0.0.1", Sshd.Port, _store, authentication, cancellationToken, Sshd.UserName, logger);

		public static Task<SshConnection<SshClient>> ConnectToAsync(
			string host,
			int port,
			IHostKeyStore store,
			AgentAuthentication authentication,
			CancellationToken cancellationToken,
			string userName = "admin",
			ILogger? logger = null)
		{
			SshConnectionOptions options = new()
			{
				Host = host,
				Port = port,
				UserName = userName,
				Authentication = authentication,
				HostKeys = store,
				ConnectTimeout = TimeSpan.FromSeconds(10),
				Logger = logger,
			};

			options.Validate();

			return SshConnector.ConnectAsync(options, static info => new SshClient(info), static _ => { }, cancellationToken);
		}

		/// <summary>The server's own log says that it accepted this key, and which one: the fingerprint is on the line of the acceptance, not on a line about a refusal.</summary>
		public async Task AssertAcceptedAsync(AgentTestKey key)
		{
			Assert.IsTrue(await Sshd.WaitForLogAsync("Accepted publickey", TimeSpan.FromSeconds(10)), "the server never accepted a key. Log:" + Environment.NewLine + Sshd.Log);

			string accepted = $@"Accepted publickey for \S+ from \S+ port \d+ ssh2: \S+ {Regex.Escape(key.Public.FingerprintSha256)}";
			Assert.IsTrue(
				Regex.IsMatch(Sshd.Log, accepted, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)),
				"the server accepted another key. Log:" + Environment.NewLine + Sshd.Log);
		}

		public async ValueTask DisposeAsync()
		{
			await Sshd.DisposeAsync();
			await Agent.DisposeAsync();
		}
	}
}
