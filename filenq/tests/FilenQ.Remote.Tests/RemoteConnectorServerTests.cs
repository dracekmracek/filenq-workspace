// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Secrets;
using FilenQ.Sftp;
using FilenQ.TestSupport;

namespace FilenQ.Remote.Tests;

/// <summary>
/// The connector against a real OpenSSH server (with the SFTP subsystem) that accepts the test keys and refuses everything else, passwords included:
/// the questions that are asked and when, what is trusted and what is stored, what is read from the secret store, and what a person can and cannot
/// settle with a "yes". A successful password login cannot be tested because the unprivileged test server cannot check a password (see
/// docs/KNOWN_LIMITATIONS.md); the refusal paths and the questions around it can.
/// </summary>
[TestClass]
public sealed class RemoteConnectorServerTests
{
	private const string StoredSecret = "stored-secret-4d71c0e2";
	private const string TypedSecret = "typed-secret-b83a19f6";

	private static readonly HostPublicKey OtherKey = TestKeys.Key(7);

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	// ---- A server that is not known: the person decides, once, before anything is sent ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_new_server_is_asked_about_once_and_a_yes_trusts_its_key_for_good()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		using TempDirectory directory = new("known-hosts");
		FileHostKeyStore store = new(directory.Combine("known.json"));
		Harness harness = new(store);
		harness.Interaction.OnHostKey = _ => true;
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd);

		RemoteSftpConnection connection = await harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token);
		await using SftpSession session = connection.Session;

		Assert.HasCount(1, harness.Interaction.HostKeyPrompts);
		HostKeyPrompt prompt = harness.Interaction.HostKeyPrompts[0];
		Assert.AreEqual(TestProfiles.EndpointOf(sshd), prompt.Endpoint);
		Assert.AreEqual(sshd.HostKey, prompt.Key);
		Assert.AreEqual(sshd.HostKeyFingerprintFromSshKeygen, prompt.Key.FingerprintSha256, "the person is shown the fingerprint that ssh-keygen prints");
		Assert.AreEqual(TestProfiles.ProfileName, prompt.ProfileName);
		Assert.AreEqual(1, harness.Interaction.Questions, "nothing else is asked: the key needs no password");

		IReadOnlyList<TrustedHostKey> trusted = await new FileHostKeyStore(store.FilePath).ListAsync(Token);
		Assert.HasCount(1, trusted, "the answer is written to the file, not only remembered");
		Assert.AreEqual(TestProfiles.EndpointOf(sshd), trusted[0].Host);
		Assert.AreEqual(sshd.HostKey, trusted[0].Key);
		Assert.AreEqual(Harness.Now, trusted[0].AddedAtUtc, "with the time the connector's clock says");

		Assert.AreEqual(session.InitialDirectory, connection.StartPath);
		Assert.IsFalse(connection.StartPathFellBack);
		Assert.AreEqual(SftpEntryKind.Directory, (await session.StatAsync(connection.StartPath, Token)).Kind, "the session works");

		await using SftpSession again = (await harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token)).Session;
		Assert.AreEqual(1, harness.Interaction.Questions, "the next connection asks nothing");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_no_trusts_nothing_connects_nothing_and_is_not_asked_again()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		harness.Interaction.OnHostKey = _ => false;
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.HostKeyDeclined, failure.Reason);
		Assert.AreEqual(TestProfiles.EndpointOf(sshd), failure.Endpoint);
		Assert.AreEqual(HostKeyTrust.UnknownHost, failure.HostKeyVerdict?.Trust);
		Assert.AreEqual(sshd.HostKey, failure.HostKeyVerdict?.Presented);
		Assert.IsEmpty(await harness.HostKeys.GetKeysAsync(TestProfiles.EndpointOf(sshd), Token));
		Assert.AreEqual(1, harness.Interaction.Questions);
		await ServerAssert.NothingWasSentAsync(sshd);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_key_is_asked_about_before_the_user_name_and_before_the_password()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		List<string> order = [];
		harness.Interaction.OnHostKey = _ => { order.Add("host key"); return true; };
		harness.Interaction.OnUserName = _ => { order.Add("user name"); return sshd.UserName; };
		harness.Interaction.OnPassword = _ => { order.Add("password"); return null; };

		await Assert.ThrowsAsync<OperationCanceledException>(() => harness.Connector.ConnectSftpAsync(RemoteUrl.CreateSftp("127.0.0.1", sshd.Port), cancellationToken: Token));

		CollectionAssert.AreEqual(new[] { "host key", "user name", "password" }, order, "a person must not type a password for a server they have not yet recognised");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_key_that_has_changed_is_refused_without_a_question_and_forgetting_the_host_allows_a_new_decision()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		HostEndpoint host = TestProfiles.EndpointOf(sshd);
		await harness.HostKeys.AddAsync(new TrustedHostKey(host, OtherKey, Harness.Now), Token);
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.HostKeyChanged, failure.Reason);
		Assert.AreEqual(HostKeyTrust.KeyChanged, failure.HostKeyVerdict?.Trust);
		Assert.AreEqual(sshd.HostKey, failure.HostKeyVerdict?.Presented, "the person can see both keys");
		Assert.HasCount(1, failure.HostKeyVerdict!.Expected);
		Assert.AreEqual(OtherKey, failure.HostKeyVerdict.Expected[0]);
		Assert.AreEqual(0, harness.Interaction.Questions, "a changed key is never a question that a yes settles");
		CollectionAssert.AreEqual(new[] { OtherKey }, (await harness.HostKeys.GetKeysAsync(host, Token)).ToArray(), "and the trusted key is left alone");
		await ServerAssert.NothingWasSentAsync(sshd);

		Assert.AreEqual(1, await harness.Connector.ForgetHostKeyAsync(host, Token));
		harness.Interaction.OnHostKey = _ => true;

		await using SftpSession session = (await harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token)).Session;

		Assert.HasCount(1, harness.Interaction.HostKeyPrompts, "after the person chose to forget the host, the server is a new server");
		CollectionAssert.AreEqual(new[] { sshd.HostKey }, (await harness.HostKeys.GetKeysAsync(host, Token)).ToArray());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_pinned_fingerprint_decides_without_a_question_and_nothing_is_stored()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, context => context.Base with { HostKeyPin = sshd.HostKey.FingerprintSha256 });

		await using SftpSession session = (await harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token)).Session;

		Assert.AreEqual(0, harness.Interaction.Questions);
		Assert.IsEmpty(await harness.HostKeys.GetKeysAsync(TestProfiles.EndpointOf(sshd), Token), "a pin is not a trusted key");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_pin_that_does_not_match_is_refused_even_when_the_key_is_trusted_and_nobody_is_asked()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, context => context.Base with { HostKeyPin = "SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" });

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.HostKeyPinMismatch, failure.Reason);
		Assert.AreEqual(HostKeyTrust.PinMismatch, failure.HostKeyVerdict?.Trust);
		Assert.AreEqual(sshd.HostKey, failure.HostKeyVerdict?.Presented);
		Assert.AreEqual(0, harness.Interaction.Questions);
		await ServerAssert.NothingWasSentAsync(sshd);
	}

	// ---- The user name ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_missing_user_name_is_asked_for_once_and_what_is_given_is_used_without_the_spaces_around_it()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		harness.Interaction.OnUserName = _ => "  " + sshd.UserName + " \t";
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, context => context.Base with { UserName = null });

		await using SftpSession session = (await harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token)).Session;

		Assert.HasCount(1, harness.Interaction.UserNamePrompts);
		Assert.AreEqual(TestProfiles.EndpointOf(sshd), harness.Interaction.UserNamePrompts[0].Endpoint);
		Assert.AreEqual(TestProfiles.ProfileName, harness.Interaction.UserNamePrompts[0].ProfileName);
		Assert.AreEqual(1, harness.Interaction.Questions);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_blank_user_name_in_the_profile_counts_as_missing()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		harness.Interaction.OnUserName = _ => sshd.UserName;
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, context => context.Base with { UserName = "   " });

		await using SftpSession session = (await harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token)).Session;

		Assert.HasCount(1, harness.Interaction.UserNamePrompts);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Declining_the_user_name_is_a_cancellation_and_nothing_further_is_asked_or_sent()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		int baseline = await ServerAssert.BaselineAsync(sshd);
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		harness.Interaction.OnUserName = _ => null;
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, context => context.Base with { UserName = null });

		await Assert.ThrowsAsync<OperationCanceledException>(() => harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(1, harness.Interaction.Questions);
		await ServerAssert.NoConnectionAsync(sshd, baseline);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	[DataRow("")]
	[DataRow("   ")]
	[DataRow("a\nb")]
	[DataRow("a\0b")]
	[DataRow("\tx\u001Fy")]
	public async Task A_user_name_that_cannot_be_one_is_a_problem_and_nothing_is_sent(string answer)
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		int baseline = await ServerAssert.BaselineAsync(sshd);
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		harness.Interaction.OnUserName = _ => answer;
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, context => context.Base with { UserName = null });

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.InvalidProfile, failure.Reason);
		await ServerAssert.NoConnectionAsync(sshd, baseline);
	}

	// ---- Key login ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_key_the_server_does_not_know_is_an_authentication_failure_that_nobody_is_asked_about()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, context => context.Base with { PrivateKeyPath = sshd.UnauthorizedClientKeyPath });

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.AuthenticationFailed, failure.Reason);
		Assert.AreEqual(0, harness.Interaction.Questions, "a key that is refused cannot be mended by asking for a password");
		Assert.DoesNotContain(sshd.UnauthorizedClientKeyPath, failure.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_key_file_that_is_missing_or_is_not_a_key_is_a_key_failure_that_names_no_folder()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		using TempDirectory directory = new("keys");
		string garbage = directory.Combine("id_garbage");
		await File.WriteAllTextAsync(garbage, "this is not a key\n", Token);
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);

		foreach (string path in new[] { garbage, directory.Combine("id_missing") })
		{
			(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, context => context.Base with { PrivateKeyPath = path });

			RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token));

			Assert.AreEqual(RemoteConnectionFailure.KeyLoadFailed, failure.Reason, path);
			Assert.DoesNotContain(directory.Path, failure.Message, StringComparison.Ordinal);
		}

		Assert.AreEqual(0, harness.Interaction.Questions);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_key_path_may_name_an_environment_variable()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		const string variable = "FILENQ_REMOTE_TEST_KEY_PATH";
		string? before = Environment.GetEnvironmentVariable(variable);

		try
		{
			Environment.SetEnvironmentVariable(variable, sshd.AuthorizedClientKeyPath);
			(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, context => context.Base with { PrivateKeyPath = $"%{variable}%" });

			await using SftpSession session = (await harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token)).Session;

			Assert.AreEqual(0, harness.Interaction.Questions);
		}
		finally
		{
			Environment.SetEnvironmentVariable(variable, before);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_stored_passphrase_opens_the_key_without_a_question_and_is_read_once()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, context => WithProtectedKey(context, sshd));
		await harness.Secrets.SetAsync(endpoint.KeyPassphrase!.Value, sshd.Passphrase, Token);

		await using SftpSession session = (await harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token)).Session;

		Assert.AreEqual(0, harness.Interaction.Questions);
		Assert.AreEqual(1, harness.CountingSecrets.Reads);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_passphrase_that_is_not_stored_is_asked_for_by_the_name_of_the_key_file_only()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		harness.Interaction.OnPassphrase = _ => sshd.Passphrase;
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, context => WithProtectedKey(context, sshd));

		await using SftpSession session = (await harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token)).Session;

		Assert.HasCount(1, harness.Interaction.PassphrasePrompts);
		PassphrasePrompt prompt = harness.Interaction.PassphrasePrompts[0];
		Assert.AreEqual(Path.GetFileName(sshd.PassphraseProtectedClientKeyPath), prompt.KeyFileName);
		Assert.AreEqual(TestProfiles.ProfileName, prompt.ProfileName);
		Assert.AreEqual(TestProfiles.EndpointOf(sshd), prompt.Endpoint);
		Assert.IsFalse(prompt.PreviousWasRefused);
		Assert.AreEqual(1, harness.Interaction.Questions);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_stored_passphrase_that_is_wrong_leads_to_a_question_that_says_so()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		harness.Interaction.OnPassphrase = _ => sshd.Passphrase;
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, context => WithProtectedKey(context, sshd));
		await harness.Secrets.SetAsync(endpoint.KeyPassphrase!.Value, StoredSecret, Token);

		await using SftpSession session = (await harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token)).Session;

		Assert.HasCount(1, harness.Interaction.PassphrasePrompts);
		Assert.IsTrue(harness.Interaction.PassphrasePrompts[0].PreviousWasRefused);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Declining_the_passphrase_is_a_cancellation_and_not_an_error()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		int baseline = await ServerAssert.BaselineAsync(sshd);
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		harness.Interaction.OnPassphrase = _ => null;
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, context => WithProtectedKey(context, sshd));

		await Assert.ThrowsAsync<OperationCanceledException>(() => harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token));

		Assert.HasCount(1, harness.Interaction.PassphrasePrompts, "nobody is asked again");
		await ServerAssert.NoConnectionAsync(sshd, baseline);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Three_wrong_passphrases_make_the_key_unusable_and_the_secrets_stay_out_of_the_error_and_the_log()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		harness.Interaction.OnPassphrase = _ => TypedSecret;
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, context => WithProtectedKey(context, sshd));
		await harness.Secrets.SetAsync(endpoint.KeyPassphrase!.Value, StoredSecret, Token);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.KeyLoadFailed, failure.Reason);
		Assert.AreEqual(3, harness.Interaction.PassphrasePrompts.Count);
		Assert.IsTrue(harness.Interaction.PassphrasePrompts.All(prompt => prompt.PreviousWasRefused), "the stored one was refused before the first question");
		ServerAssert.NoSecretIsIn(failure.ToString(), harness.Logger.All, sshd.PassphraseProtectedClientKeyPath, StoredSecret, TypedSecret, sshd.Passphrase);
	}

	// ---- Password login: the server refuses every password, which shows what is asked and what is kept ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_address_that_was_typed_asks_for_the_user_name_and_for_a_password_three_times_at_most()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		harness.Interaction.OnUserName = _ => sshd.UserName;
		harness.Interaction.OnPassword = _ => TypedSecret;

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(RemoteUrl.CreateSftp("127.0.0.1", sshd.Port), cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.AuthenticationFailed, failure.Reason);
		Assert.HasCount(1, harness.Interaction.UserNamePrompts);
		Assert.IsNull(harness.Interaction.UserNamePrompts[0].ProfileName, "an address that was typed belongs to no profile");
		CollectionAssert.AreEqual(new[] { false, true, true }, harness.Interaction.PasswordPrompts.Select(prompt => prompt.PreviousWasRefused).ToArray());
		Assert.IsTrue(harness.Interaction.PasswordPrompts.All(prompt => prompt.UserName == sshd.UserName && prompt.ProfileName is null));
		Assert.AreEqual(RemoteConnector.MaxPasswordAttempts, harness.Interaction.PasswordPrompts.Count);
		ServerAssert.NoSecretIsIn(failure.ToString(), harness.Logger.All, null, TypedSecret);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_address_with_a_user_name_does_not_ask_for_it_again()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		harness.Interaction.OnPassword = _ => null;

		await Assert.ThrowsAsync<OperationCanceledException>(() => harness.Connector.ConnectSftpAsync(RemoteUrl.CreateSftp("127.0.0.1", sshd.Port, sshd.UserName), cancellationToken: Token));

		Assert.IsEmpty(harness.Interaction.UserNamePrompts);
		Assert.HasCount(1, harness.Interaction.PasswordPrompts);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Declining_the_second_password_is_a_cancellation_after_two_questions()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		harness.Interaction.OnPassword = prompt => prompt.PreviousWasRefused ? null : TypedSecret;

		await Assert.ThrowsAsync<OperationCanceledException>(() => harness.Connector.ConnectSftpAsync(RemoteUrl.CreateSftp("127.0.0.1", sshd.Port, sshd.UserName), cancellationToken: Token));

		Assert.AreEqual(2, harness.Interaction.PasswordPrompts.Count);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_stored_password_is_tried_first_without_a_question_and_the_vault_is_read_once()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		harness.Interaction.OnPassword = _ => TypedSecret;
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, WithStoredPassword);
		await harness.Secrets.SetAsync(endpoint.Password!.Value, StoredSecret, Token);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.AuthenticationFailed, failure.Reason);
		CollectionAssert.AreEqual(new[] { true, true }, harness.Interaction.PasswordPrompts.Select(prompt => prompt.PreviousWasRefused).ToArray(), "the stored password was the first of three tries");
		Assert.AreEqual(1, harness.CountingSecrets.Reads, "it is read from the vault once, not for every try");
		Assert.AreEqual(TestProfiles.ProfileName, harness.Interaction.PasswordPrompts[0].ProfileName);
		ServerAssert.NoSecretIsIn(failure.ToString(), harness.Logger.All, null, StoredSecret, TypedSecret);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_password_that_is_referred_to_but_not_stored_is_asked_for()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		harness.Interaction.OnPassword = _ => TypedSecret;
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, WithStoredPassword);

		await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token));

		CollectionAssert.AreEqual(new[] { false, true, true }, harness.Interaction.PasswordPrompts.Select(prompt => prompt.PreviousWasRefused).ToArray());
		Assert.AreEqual(1, harness.CountingSecrets.Reads);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_reference_to_nothing_is_the_same_as_no_reference()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		harness.Interaction.OnPassword = _ => null;
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, context => context.Base with
		{
			Authentication = SshAuthMethod.Password,
			Password = default(SecretRef),
		});

		await Assert.ThrowsAsync<OperationCanceledException>(() => harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(0, harness.CountingSecrets.Reads, "an empty reference refers to nothing; the vault is not asked");
		Assert.HasCount(1, harness.Interaction.PasswordPrompts);
	}

	// ---- The folder to show first ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_folder_that_was_asked_for_is_shown_when_it_is_there_and_the_servers_own_when_it_is_not()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		using TempDirectory directory = new("start");
		Directory.CreateDirectory(directory.Combine("sub"));
		await File.WriteAllTextAsync(directory.Combine("file.txt"), "x", Token);
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		string folder = directory.Path.Replace('\\', '/');

		(string Asked, string? Expected)[] cases =
		[
			(folder, folder),
			(folder + "/sub", folder + "/sub"),
			(folder + "//sub/./", folder + "/sub"),
			(folder + "/missing", null),
			(folder + "/file.txt", null),
			(folder + "/sub/../missing", null),
			("~", ""),
			("~/filenq-no-such-folder-4f2a", null),
			("filenq-no-such-folder-4f2a", null),
			("/a\0b", null),
			("/" + new string('x', SftpPath.MaxPathBytes + 1), null),
		];

		foreach ((string asked, string? expected) in cases)
		{
			(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, context => context.Base with { DefaultRemoteFolder = asked });

			RemoteSftpConnection connection = await harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token);
			await using SftpSession session = connection.Session;

			if (expected is null)
			{
				Assert.IsTrue(connection.StartPathFellBack, $"'{asked}' cannot be shown");
				Assert.AreEqual(session.InitialDirectory, connection.StartPath, $"'{asked}'");
			}
			else
			{
				Assert.IsFalse(connection.StartPathFellBack, $"'{asked}'");
				Assert.AreEqual(expected.Length is 0 ? session.InitialDirectory : expected, connection.StartPath, $"'{asked}'");
			}
		}

		Assert.AreEqual(0, harness.Interaction.Questions);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Without_a_folder_the_session_starts_where_the_server_puts_it()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, context => context.Base with { DefaultRemoteFolder = "  " });

		RemoteSftpConnection connection = await harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token);
		await using SftpSession session = connection.Session;

		Assert.AreEqual(session.InitialDirectory, connection.StartPath);
		Assert.IsFalse(connection.StartPathFellBack);
	}

	// ---- Old algorithms ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_needs_an_old_cipher_is_reached_only_when_the_endpoint_says_so()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync(new SshdFixtureOptions { EnableSftp = true, Ciphers = "aes128-cbc" });
		Harness harness = new();
		harness.Interaction.OnHostKey = _ => true;
		(HostProfile modern, SshEndpoint modernEndpoint) = TestProfiles.Make(sshd);
		(HostProfile legacy, SshEndpoint legacyEndpoint) = TestProfiles.Make(sshd, context => context.Base with { LegacyAlgorithms = LegacySshAlgorithms.CbcCiphers });

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(modern, modernEndpoint, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.NoCommonAlgorithm, failure.Reason);
		Assert.AreEqual(0, harness.Interaction.Questions, "there is no key to ask about when no algorithm is shared");

		await using SftpSession session = (await harness.Connector.ConnectSftpAsync(legacy, legacyEndpoint, cancellationToken: Token)).Session;

		Assert.HasCount(1, harness.Interaction.HostKeyPrompts);
		Assert.Contains("aes128-cbc", session.Negotiated.ClientCipher, StringComparison.Ordinal);
	}

	// ---- What cannot be used ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_vault_that_cannot_be_read_is_a_failure_of_its_own_and_nothing_is_sent()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		int baseline = await ServerAssert.BaselineAsync(sshd);
		Harness harness = new(secrets: new BrokenSecretStore());
		await harness.TrustAsync(sshd, Token);
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, context => WithProtectedKey(context, sshd));

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.SecretStoreFailed, failure.Reason);
		Assert.IsInstanceOfType<SecretStoreException>(failure.InnerException);
		Assert.AreEqual(0, harness.Interaction.Questions);
		await ServerAssert.NoConnectionAsync(sshd, baseline);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_of_host_keys_that_cannot_be_used_is_a_failure_of_its_own_and_nothing_is_asked_or_sent()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		int baseline = await ServerAssert.BaselineAsync(sshd);
		using TempDirectory directory = new("known-hosts");
		string path = directory.Combine("known.json");
		await File.WriteAllTextAsync(path, "{ this is not what a file of host keys looks like", Token);
		Harness harness = new(new FileHostKeyStore(path));
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.HostKeyStoreUnusable, failure.Reason);
		Assert.IsInstanceOfType<HostKeyStoreCorruptException>(failure.InnerException);
		Assert.AreEqual(0, harness.Interaction.Questions, "nothing can be trusted without the file, so nobody is asked to trust");
		await ServerAssert.NoConnectionAsync(sshd, baseline);
		Assert.AreEqual("{ this is not what a file of host keys looks like", await File.ReadAllTextAsync(path, Token), "and the file is left for the person to repair");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_cannot_be_reached_is_a_connection_failure_and_nobody_is_asked()
	{
		int closedPort;
		using (System.Net.Sockets.TcpListener probe = new(System.Net.IPAddress.Loopback, 0))
		{
			probe.Start();
			closedPort = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
		}

		Harness harness = new();

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(RemoteUrl.CreateSftp("127.0.0.1", closedPort, "u"), cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.ConnectionFailed, failure.Reason);
		Assert.AreEqual(0, harness.Interaction.Questions, "nobody is asked for a password for a server that is not there");
	}

	// ---- Cancellation ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Canceling_while_a_question_is_open_ends_the_connection_before_anything_is_sent()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		using CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(Token);
		Harness harness = new();
		harness.Interaction.OnHostKey = _ =>
		{
			source.Cancel();
			return true;
		};
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd);

		await Assert.ThrowsAsync<OperationCanceledException>(() => harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: source.Token));

		Assert.AreEqual(1, harness.Interaction.Questions);
		await ServerAssert.NothingWasSentAsync(sshd);
	}

	// ---- The profile, not the endpoint, may carry the address ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_endpoint_without_an_address_uses_the_address_of_its_profile()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, context => context.Base with { Host = null });

		await using SftpSession session = (await harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token)).Session;

		Assert.AreEqual(TestProfiles.EndpointOf(sshd), session.Endpoint);
	}

	private static SshEndpoint WithProtectedKey(ProfileContext context, SshdFixture sshd)
		=> context.Base with
		{
			PrivateKeyPath = sshd.PassphraseProtectedClientKeyPath,
			KeyPassphrase = context.Secret(SecretPurpose.KeyPassphrase),
		};

	private static SshEndpoint WithStoredPassword(ProfileContext context)
		=> context.Base with
		{
			Authentication = SshAuthMethod.Password,
			Password = context.Secret(SecretPurpose.Password),
		};
}

internal static class ServerAssert
{
	/// <summary>
	/// Waits until the server has logged the connection that the fixture itself opens to see that the port is open (it is logged a moment later), and
	/// returns the length of the log from then on. Whatever the log gains afterwards is the connector's doing.
	/// </summary>
	public static async Task<int> BaselineAsync(SshdFixture sshd)
	{
		// The check opens the port and closes it without a word. The server of macOS ends that connection with "[preauth]"; OpenSSH 9.6 (Ubuntu) leaves it out ("Connection closed by ...").
		Assert.IsTrue(
			await sshd.WaitForLogAsync(static log => log.Contains("[preauth]", StringComparison.Ordinal) || log.Contains("Connection closed by", StringComparison.Ordinal) || log.Contains("Connection reset by", StringComparison.Ordinal), TimeSpan.FromSeconds(10)),
			"the server never logged the fixture's own readiness check. Log:" + Environment.NewLine + sshd.Log);

		await Task.Delay(200);

		return sshd.Log.Length;
	}

	/// <summary>
	/// Waits until the server has logged a connection of the connector (besides the one of the fixture) and its end, so that "nothing was sent" is
	/// meaningful, and checks that the server saw no login attempt and no user name.
	/// </summary>
	public static async Task NothingWasSentAsync(SshdFixture sshd)
	{
		for (int attempt = 0; attempt < 100 && CountConnections(sshd.Log) < 2; attempt++)
			await Task.Delay(100);

		Assert.IsGreaterThanOrEqualTo(2, CountConnections(sshd.Log), "the server never logged the connection of the connector. Log:" + Environment.NewLine + sshd.Log);
		await Task.Delay(300);

		foreach (string marker in new[] { "Accepted publickey", "Failed publickey", "Postponed publickey", "Accepted password", "Failed password", "Invalid user" })
			Assert.DoesNotContain(marker, sshd.Log, StringComparison.Ordinal, "the server saw a login attempt although the host key was not trusted");
	}

	private static int CountConnections(string log)
		=> log.Split("Connection from", StringSplitOptions.None).Length - 1;

	/// <summary>Waits a moment and requires that the server logged nothing since <paramref name="baseline"/>: no connection was opened.</summary>
	public static async Task NoConnectionAsync(SshdFixture sshd, int baseline)
	{
		await Task.Delay(300);

		Assert.AreEqual(baseline, sshd.Log.Length, "the server saw a connection that should not have been opened. Log:" + Environment.NewLine + sshd.Log);
	}

	public static void NoSecretIsIn(string errorText, string logText, string? privatePath, params string[] secrets)
	{
		foreach (string secret in secrets)
		{
			Assert.DoesNotContain(secret, errorText, StringComparison.Ordinal, "a secret is in the error");
			Assert.DoesNotContain(secret, logText, StringComparison.Ordinal, "a secret is in the log");
		}

		if (privatePath is not null)
			Assert.DoesNotContain(Path.GetDirectoryName(privatePath)!, logText, StringComparison.Ordinal, "the folder of the key file is in the log");
	}
}
