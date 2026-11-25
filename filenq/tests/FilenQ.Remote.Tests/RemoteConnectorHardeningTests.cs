// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.RemoteFiles;
using FilenQ.Sftp;
using FilenQ.TestSupport;

namespace FilenQ.Remote.Tests;

/// <summary>
/// What the connector writes to its log (events, never secrets), the cases that a store or a connection produces and a healthy server hardly ever does
/// (a key somebody else trusted a moment ago, a store that forgets, a connection lost while the start folder is looked at), a connection that was opened
/// and then not handed over, and the pure rules those paths are built on.
/// </summary>
[TestClass]
public sealed class RemoteConnectorHardeningTests
{
	private const string TypedSecret = "typed-secret-0c5e77d1";

	private static readonly HostPublicKey OtherKey = TestKeys.Key(9);

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	// ---- The log: what happened, with the numbers that tell it apart, and nothing secret ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_log_tells_that_a_connection_is_made_and_which_key_the_person_trusted()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		harness.Interaction.OnHostKey = _ => true;
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd);

		await using SftpSession session = (await harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token)).Session;

		string host = TestProfiles.EndpointOf(sshd).ToString();
		string log = harness.Logger.All;
		Assert.Contains($"Connecting to {host} over SFTP.", log, StringComparison.Ordinal);
		Assert.Contains($"The user trusted the host key of {host} ({sshd.HostKey.KeyType} {sshd.HostKey.FingerprintSha256}).", log, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_log_tells_that_the_person_did_not_trust_a_key()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		harness.Interaction.OnHostKey = _ => false;
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd);

		await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token));

		Assert.Contains($"The user did not trust the host key of {TestProfiles.EndpointOf(sshd)} ({sshd.HostKey.KeyType} {sshd.HostKey.FingerprintSha256}).", harness.Logger.All, StringComparison.Ordinal);
		Assert.DoesNotContain("The user trusted", harness.Logger.All, StringComparison.Ordinal, "a no is not logged as a yes");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_log_counts_the_passwords_the_server_refused_and_ends_with_the_failure()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		harness.Interaction.OnPassword = _ => TypedSecret;

		await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(RemoteUrl.CreateSftp("127.0.0.1", sshd.Port, sshd.UserName), cancellationToken: Token));

		string host = TestProfiles.EndpointOf(sshd).ToString();
		string log = harness.Logger.All;
		Assert.Contains($"The server {host} refused the password on attempt 1.", log, StringComparison.Ordinal);
		Assert.Contains($"The server {host} refused the password on attempt 2.", log, StringComparison.Ordinal);
		Assert.DoesNotContain("refused the password on attempt 3", log, StringComparison.Ordinal, "the third refusal ends the connection, it is not a reason to ask again");
		Assert.Contains($"Connecting to {host} failed: AuthenticationFailed.", log, StringComparison.Ordinal);
		ServerAssert.NoSecretIsIn(string.Empty, log, null, TypedSecret);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_log_tells_that_the_person_declined_the_password()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		harness.Interaction.OnPassword = _ => null;

		await Assert.ThrowsAsync<OperationCanceledException>(() => harness.Connector.ConnectSftpAsync(RemoteUrl.CreateSftp("127.0.0.1", sshd.Port, sshd.UserName), cancellationToken: Token));

		Assert.Contains($"The user canceled the question for the password of {TestProfiles.EndpointOf(sshd)}.", harness.Logger.All, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_log_tells_that_the_person_declined_the_user_name()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		harness.Interaction.OnUserName = _ => null;
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, context => context.Base with { UserName = null });

		await Assert.ThrowsAsync<OperationCanceledException>(() => harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token));

		Assert.Contains($"The user canceled the question for the user name of {TestProfiles.EndpointOf(sshd)}.", harness.Logger.All, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_log_tells_that_a_server_could_not_be_reached_before_anything_else_was_asked()
	{
		int closedPort;
		using (System.Net.Sockets.TcpListener probe = new(System.Net.IPAddress.Loopback, 0))
		{
			probe.Start();
			closedPort = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
		}

		Harness harness = new();

		await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(RemoteUrl.CreateSftp("127.0.0.1", closedPort, "u"), cancellationToken: Token));

		Assert.Contains($"Connecting to {new HostEndpoint("127.0.0.1", closedPort)} failed: ConnectionFailed.", harness.Logger.All, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_log_tells_that_the_folder_that_was_asked_for_was_replaced()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, context => context.Base with { DefaultRemoteFolder = "/filenq-no-such-folder-4f2a" });

		await using SftpSession session = (await harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token)).Session;

		Assert.Contains($"Connected to {TestProfiles.EndpointOf(sshd)}; the folder that was asked for cannot be shown", harness.Logger.All, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_log_does_not_say_that_a_folder_was_replaced_when_it_was_shown()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, context => context.Base with { DefaultRemoteFolder = "/" });

		await using SftpSession session = (await harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token)).Session;

		Assert.Contains($"Connecting to {TestProfiles.EndpointOf(sshd)} over SFTP.", harness.Logger.All, StringComparison.Ordinal);
		Assert.DoesNotContain("cannot be shown", harness.Logger.All, StringComparison.Ordinal);
	}

	// ---- A start folder that the server will not show ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_start_folder_below_a_folder_without_access_is_replaced_by_the_servers_own()
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("Folder permissions are a Unix matter, and the test server is Unix only.");

			return;
		}

		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		using TempDirectory directory = new("start-denied");
		string locked = directory.Combine("locked");
		Directory.CreateDirectory(locked);
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, context => context.Base with { DefaultRemoteFolder = directory.Path.Replace('\\', '/') + "/locked/inside" });

		File.SetUnixFileMode(locked, UnixFileMode.None);

		try
		{
			RemoteSftpConnection connection = await harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token);
			await using SftpSession session = connection.Session;

			Assert.IsTrue(connection.StartPathFellBack, "a folder the server refuses to look into cannot be shown, and that is not a failed connection");
			Assert.AreEqual(session.InitialDirectory, connection.StartPath);
			Assert.AreEqual(SftpEntryKind.Directory, (await session.StatAsync(connection.StartPath, Token)).Kind, "the session works");
		}
		finally
		{
			File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}
	}

	public static IEnumerable<(RemoteFailureReason Reason, bool LeavesSessionFine)> FolderFailures
		=>
		[
			(RemoteFailureReason.NotFound, true),
			(RemoteFailureReason.PermissionDenied, true),
			(RemoteFailureReason.NotADirectory, true),
			(RemoteFailureReason.Failure, true),
			(RemoteFailureReason.Unsupported, true),
			(RemoteFailureReason.AlreadyExists, false),
			(RemoteFailureReason.NotAFile, false),
			(RemoteFailureReason.ConnectionLost, false),
			(RemoteFailureReason.OperationTimedOut, false),
			(RemoteFailureReason.Conflict, false),
			(RemoteFailureReason.EncryptionNotAvailable, false),
			(RemoteFailureReason.CertificateNotTrusted, false),
			(RemoteFailureReason.LoginFailed, false),
			(RemoteFailureReason.ServiceUnavailable, false),
			(RemoteFailureReason.ConnectionFailed, false),
			(RemoteFailureReason.FolderTooLarge, false),
			(RemoteFailureReason.InsufficientStorage, false),
		];

	[TestMethod]
	[DynamicData(nameof(FolderFailures))]
	public void Only_a_failure_about_the_folder_leaves_the_session_fine(RemoteFailureReason reason, bool leavesSessionFine)
		=> Assert.AreEqual(leavesSessionFine, RemoteConnector.IsFolderProblem(new RemoteFileException(reason, "failure", "/x")), reason.ToString());

	[TestMethod]
	public void Every_failure_reason_is_decided_in_the_table_so_that_a_new_one_is_noticed()
		=> CollectionAssert.AreEquivalent(Enum.GetValues<RemoteFailureReason>(), FolderFailures.Select(row => row.Reason).ToArray(), "A new reason of failure must be added to the table, with whether it leaves the session fine.");

	[TestMethod]
	public void A_failure_of_the_old_kind_is_not_a_failure_about_the_folder()
		=> Assert.IsFalse(RemoteConnector.IsFolderProblem(new SftpOperationException(SftpFailureReason.NotFound, "failure", "/x")), "the neutral session reports neutral failures only");

	[TestMethod]
	public void A_path_no_server_could_take_leaves_the_session_fine_and_other_failures_do_not()
	{
		Assert.IsTrue(RemoteConnector.IsFolderProblem(new ArgumentException("a path that no server could take")));
		Assert.IsTrue(RemoteConnector.IsFolderProblem(new ArgumentOutOfRangeException("path")), "a kind of argument failure");
		Assert.IsFalse(RemoteConnector.IsFolderProblem(new OperationCanceledException()));
		Assert.IsFalse(RemoteConnector.IsFolderProblem(new IOException("the disk")));
		Assert.IsFalse(RemoteConnector.IsFolderProblem(new InvalidOperationException("the session was closed")));
	}

	[TestMethod]
	public void A_server_that_stops_answering_is_a_timeout_and_a_lost_connection_is_a_failure()
	{
		foreach (RemoteFailureReason reason in Enum.GetValues<RemoteFailureReason>())
		{
			RemoteConnectionFailure expected = reason is RemoteFailureReason.OperationTimedOut ? RemoteConnectionFailure.ConnectTimeout : RemoteConnectionFailure.ConnectionFailed;

			Assert.AreEqual(expected, RemoteConnector.LostConnectionReason(reason), reason.ToString());
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_connection_that_is_lost_while_the_start_folder_is_looked_at_is_a_failure_and_the_session_is_closed()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		await using LinkSimulator link = LinkSimulator.Start(sshd.Port);
		Harness harness = new();
		await harness.HostKeys.AddAsync(new TrustedHostKey(new HostEndpoint("127.0.0.1", link.Port), sshd.HostKey, Harness.Now), Token);
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, context => context.Base with { Port = link.Port, DefaultRemoteFolder = "/" });
		SftpSession? opened = null;
		harness.Connector.AfterSessionOpened = session =>
		{
			opened = session;
			link.CutConnections();

			return Task.CompletedTask;
		};

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.ConnectionFailed, failure.Reason);
		Assert.AreEqual(new HostEndpoint("127.0.0.1", link.Port), failure.Endpoint);
		Assert.Contains("failed: ConnectionFailed.", harness.Logger.All, StringComparison.Ordinal);
		Assert.IsNotNull(opened);
		Assert.AreEqual(SftpSessionState.Closed, opened.State, "a connection that nobody was given is not left open");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_stops_answering_while_the_start_folder_is_looked_at_is_a_timeout_and_the_session_is_closed()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, context => context.Base with { DefaultRemoteFolder = "/" });
		SftpSession? opened = null;
		harness.Connector.AfterSessionOpened = async session =>
		{
			opened = session;
			await sshd.FreezeServerAsync();
		};

		try
		{
			RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(
				() => harness.Connector.ConnectSftpAsync(profile, endpoint, new SftpOptions { OperationTimeout = TimeSpan.FromSeconds(2) }, Token));

			Assert.AreEqual(RemoteConnectionFailure.ConnectTimeout, failure.Reason, "a server that does not answer is a timeout and not a lost connection");
			Assert.AreEqual(TestProfiles.EndpointOf(sshd), failure.Endpoint);
			Assert.IsNotNull(opened);
			Assert.AreEqual(SftpSessionState.Closed, opened.State, "a connection that nobody was given is not left open");
		}
		finally
		{
			await sshd.ResumeServerAsync();
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_connection_that_was_opened_and_is_not_handed_over_is_closed()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		using CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(Token);
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, context => context.Base with { DefaultRemoteFolder = "/" });
		SftpSession? opened = null;
		harness.Connector.AfterSessionOpened = session =>
		{
			opened = session;
			source.Cancel();

			return Task.CompletedTask;
		};

		await Assert.ThrowsAsync<OperationCanceledException>(() => harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: source.Token));

		Assert.IsNotNull(opened);
		Assert.AreEqual(SftpSessionState.Closed, opened.State, "a connection that nobody was given is not left open");
	}

	// ---- Settling the key when the store and the person disagree ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_key_that_was_trusted_for_the_server_a_moment_ago_makes_the_offered_key_a_changed_key()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new(new ConflictingStore(OtherKey));
		harness.Interaction.OnHostKey = _ => true;
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.HostKeyChanged, failure.Reason);
		Assert.AreEqual(TestProfiles.EndpointOf(sshd), failure.Endpoint);
		Assert.AreEqual(HostKeyTrust.KeyChanged, failure.HostKeyVerdict?.Trust);
		Assert.AreEqual(sshd.HostKey, failure.HostKeyVerdict?.Presented, "what the server offered");
		Assert.HasCount(1, failure.HostKeyVerdict!.Expected);
		Assert.AreEqual(OtherKey, failure.HostKeyVerdict.Expected[0], "what is trusted");
		Assert.IsInstanceOfType<HostKeyConflictException>(failure.InnerException);
		Assert.Contains("(KeyChanged); the connection was refused.", harness.Logger.All, StringComparison.Ordinal);
		Assert.DoesNotContain("The user trusted", harness.Logger.All, StringComparison.Ordinal, "a key that was not kept is not logged as trusted");
		await ServerAssert.NothingWasSentAsync(sshd);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_store_that_does_not_keep_the_key_makes_the_server_untrusted_and_nothing_is_sent()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new(new ForgetfulStore());
		harness.Interaction.OnHostKey = _ => true;
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.HostKeyStoreUnusable, failure.Reason, "the person said yes and the store forgot: that is a problem with the store, not a changed key");
		Assert.AreEqual(HostKeyTrust.UnknownHost, failure.HostKeyVerdict?.Trust);
		Assert.AreEqual(1, harness.Interaction.Questions);
		await ServerAssert.NothingWasSentAsync(sshd);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_profile_with_a_blank_pin_is_a_profile_without_a_pin()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		harness.Interaction.OnHostKey = _ => true;
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, context => context.Base with { HostKeyPin = "   " });

		await using SftpSession session = (await harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token)).Session;

		Assert.HasCount(1, harness.Interaction.HostKeyPrompts, "without a pin the person decides");
	}

	// ---- Canceled before it started ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_call_that_is_canceled_before_it_starts_asks_nothing_and_opens_nothing()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		int baseline = await ServerAssert.BaselineAsync(sshd);
		Harness harness = new();
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd);
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(() => harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: canceled.Token));
		await Assert.ThrowsAsync<OperationCanceledException>(() => harness.Connector.ConnectSftpAsync(RemoteUrl.CreateSftp("127.0.0.1", sshd.Port, sshd.UserName), cancellationToken: canceled.Token));

		Assert.AreEqual(0, harness.Interaction.Questions);
		await ServerAssert.NoConnectionAsync(sshd, baseline);
	}

	[TestMethod]
	public async Task Forgetting_the_key_of_no_server_is_an_error()
	{
		Harness harness = new();

		await Assert.ThrowsAsync<ArgumentNullException>(async () => await harness.Connector.ForgetHostKeyAsync(null!));
	}

	// ---- Addresses, in the form every layer compares ----

	[TestMethod]
	[DataRow("0:0:0:0:0:0:0:1", "::1")]
	[DataRow("[2001:DB8:0:0:0:0:0:1]", "2001:db8::1")]
	[DataRow("Example.COM.", "example.com")]
	[DataRow("  host.example  ", "host.example")]
	[DataRow("bücher.example", "xn--bcher-kva.example")]
	public void An_address_is_taken_in_the_canonical_form_that_the_stores_compare(string address, string expected)
	{
		HostEndpoint endpoint = RemoteConnector.CreateEndpoint(address, 2222);

		Assert.AreEqual(expected, endpoint.Host);
		Assert.AreEqual(2222, endpoint.Port);
	}

	[TestMethod]
	[DataRow("", 22)]
	[DataRow("   ", 22)]
	[DataRow("a b", 22)]
	[DataRow("host:22", 22)]
	[DataRow("fe80::1%eth0", 22)]
	[DataRow("host", 0)]
	[DataRow("host", -1)]
	[DataRow("host", 65536)]
	public void An_address_or_a_port_that_cannot_be_used_is_a_problem_with_the_profile(string address, int port)
	{
		RemoteConnectionException failure = Assert.Throws<RemoteConnectionException>(() => RemoteConnector.CreateEndpoint(address, port));

		Assert.AreEqual(RemoteConnectionFailure.InvalidProfile, failure.Reason);
	}

	// ---- What the connection itself refuses, and what is not a reason to ask for a password again ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_log_tells_that_the_connection_refused_a_key_that_is_not_the_trusted_one_and_one_that_is_not_the_pinned_one()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();

		Harness changed = new();
		await changed.HostKeys.AddAsync(new TrustedHostKey(TestProfiles.EndpointOf(sshd), OtherKey, Harness.Now), Token);
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd);

		await Assert.ThrowsAsync<RemoteConnectionException>(() => changed.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token));

		Assert.Contains($"The host key of {TestProfiles.EndpointOf(sshd)} is not the trusted one (KeyChanged); the connection was refused.", changed.Logger.All, StringComparison.Ordinal);

		Harness pinned = new();
		(HostProfile pinnedProfile, SshEndpoint pinnedEndpoint) = TestProfiles.Make(sshd, context => context.Base with { HostKeyPin = "SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" });

		await Assert.ThrowsAsync<RemoteConnectionException>(() => pinned.Connector.ConnectSftpAsync(pinnedProfile, pinnedEndpoint, cancellationToken: Token));

		Assert.Contains($"The host key of {TestProfiles.EndpointOf(sshd)} is not the trusted one (PinMismatch); the connection was refused.", pinned.Logger.All, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_connection_that_fails_for_another_reason_than_a_refused_password_is_not_tried_again()
	{
		int closedPort = UnusedPort();
		HostEndpoint host = new("127.0.0.1", closedPort);
		Harness harness = new();
		harness.Interaction.OnPassword = _ => TypedSecret;

		// The key is known, so nothing is probed first: the failure happens in the connection itself, with passwords still to be asked for.
		await harness.HostKeys.AddAsync(new TrustedHostKey(host, TestKeys.Key(), Harness.Now), Token);

		using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(Token);
		limit.CancelAfter(TimeSpan.FromSeconds(10));

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(RemoteUrl.CreateSftp("127.0.0.1", closedPort, "someone"), cancellationToken: limit.Token));

		Assert.AreEqual(RemoteConnectionFailure.ConnectionFailed, failure.Reason);
		Assert.HasCount(1, harness.Interaction.PasswordPrompts, "the person is not asked again for a password that nobody refused");
		Assert.DoesNotContain("refused the password", harness.Logger.All, StringComparison.Ordinal, "a refused connection is not a refused password");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_store_that_fails_when_the_connection_reads_it_makes_the_server_untrusted_and_nothing_is_sent()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		int baseline = await ServerAssert.BaselineAsync(sshd);
		Harness harness = new(new StoreThatFailsFromTheSecondRead(sshd.HostKey));
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.HostKeyStoreUnusable, failure.Reason);
		Assert.IsInstanceOfType<HostKeyStoreException>(failure.InnerException);
		Assert.AreEqual(0, harness.Interaction.Questions);
		Assert.Contains("failed: HostKeyStoreUnusable.", harness.Logger.All, StringComparison.Ordinal);
		await ServerAssert.NoConnectionAsync(sshd, baseline);
	}

	private static int UnusedPort()
	{
		using System.Net.Sockets.TcpListener probe = new(System.Net.IPAddress.Loopback, 0);
		probe.Start();

		return ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
	}

	// ---- Stores that do what a real store does only in rare moments ----

	/// <summary>Trusts one key for every server the first time it is read, and is broken from then on: the file was damaged between the two reads.</summary>
	private sealed class StoreThatFailsFromTheSecondRead(HostPublicKey trusted) : IHostKeyStore
	{
		private int _reads;

		public ValueTask<IReadOnlyList<HostPublicKey>> GetKeysAsync(HostEndpoint host, CancellationToken cancellationToken)
			=> Interlocked.Increment(ref _reads) == 1
				? ValueTask.FromResult<IReadOnlyList<HostPublicKey>>([trusted])
				: throw new HostKeyStoreException("The file of trusted host keys was damaged.", "keys.json");

		public ValueTask AddAsync(TrustedHostKey key, CancellationToken cancellationToken)
			=> ValueTask.CompletedTask;

		public ValueTask<int> RemoveHostAsync(HostEndpoint host, CancellationToken cancellationToken)
			=> ValueTask.FromResult(0);
	}

	/// <summary>Knows no key, and when a key is trusted it turns out that somebody trusted another one of the same type in the meantime.</summary>
	private sealed class ConflictingStore(HostPublicKey trusted) : IHostKeyStore
	{
		public ValueTask<IReadOnlyList<HostPublicKey>> GetKeysAsync(HostEndpoint host, CancellationToken cancellationToken)
			=> ValueTask.FromResult<IReadOnlyList<HostPublicKey>>([]);

		public ValueTask AddAsync(TrustedHostKey key, CancellationToken cancellationToken)
			=> throw new HostKeyConflictException(key.Host, trusted, key.Key);

		public ValueTask<int> RemoveHostAsync(HostEndpoint host, CancellationToken cancellationToken)
			=> ValueTask.FromResult(0);
	}

	/// <summary>Accepts every key and keeps none.</summary>
	private sealed class ForgetfulStore : IHostKeyStore
	{
		public ValueTask<IReadOnlyList<HostPublicKey>> GetKeysAsync(HostEndpoint host, CancellationToken cancellationToken)
			=> ValueTask.FromResult<IReadOnlyList<HostPublicKey>>([]);

		public ValueTask AddAsync(TrustedHostKey key, CancellationToken cancellationToken)
			=> ValueTask.CompletedTask;

		public ValueTask<int> RemoveHostAsync(HostEndpoint host, CancellationToken cancellationToken)
			=> ValueTask.FromResult(0);
	}
}
