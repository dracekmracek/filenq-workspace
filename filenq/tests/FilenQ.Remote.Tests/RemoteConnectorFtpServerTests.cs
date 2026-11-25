// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Sockets;
using FilenQ.Connections.Certificates;
using FilenQ.Connections.HostKeys;
using FilenQ.Ftp;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.RemoteFiles;
using FilenQ.TestSupport;

namespace FilenQ.Remote.Tests;

/// <summary>
/// The connector against a real FTP server (pyftpdlib) with a certificate that is made for each run: which certificates are asked about, when and how often, what a yes and a no
/// settle, what is refused without a question, the order of the questions, the passwords, and that a login which asks for encryption never gets a plain connection. The witnesses are
/// the server's own log of the commands it received and the store that the connector fills.
/// </summary>
[TestClass]
public sealed class RemoteConnectorFtpServerTests
{
	private const string WrongPassword = "wrong-password-5c0e91d2";
	private const string TypedPassword = "typed-password-71a4f3b8";

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	private static int UnusedPort()
	{
		using TcpListener listener = new(IPAddress.Loopback, 0);
		listener.Start();

		return ((IPEndPoint)listener.LocalEndpoint).Port;
	}

	// ---- A certificate that this computer cannot vouch for: the person decides, once, before anything is sent ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_unknown_certificate_is_asked_about_once_and_a_yes_trusts_it_for_good()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		using TempDirectory directory = new("trusted-certificates");
		FileCertificateStore store = new(directory.Combine("certificates.json"));
		Harness harness = new(certificates: store);
		harness.Interaction.OnCertificate = _ => true;
		(HostProfile profile, FtpEndpoint endpoint) = await FtpTestProfiles.MakeWithSavedPasswordAsync(server, harness);
		string fingerprint = FtpTestProfiles.Fingerprint(server);

		RemoteFtpConnection connection = await harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token);
		await using FtpSession session = connection.Session;

		Assert.HasCount(1, harness.Interaction.CertificatePrompts);
		CertificatePrompt prompt = harness.Interaction.CertificatePrompts[0];
		Assert.AreEqual(FtpTestProfiles.EndpointOf(server), prompt.Endpoint);
		Assert.AreEqual(fingerprint, prompt.Certificate.FingerprintSha256, "the person is shown the fingerprint of the certificate that the server presented");
		Assert.AreEqual(CertificateProblems.UnknownAuthority, prompt.Problems, "the test authority is not known, and the name that the login names is listed");
		Assert.AreEqual(server.CertificateName, prompt.ServerName);
		Assert.AreEqual(TestProfiles.ProfileName, prompt.ProfileName);
		CollectionAssert.Contains(prompt.Certificate.Names.ToList(), server.CertificateName);
		Assert.IsFalse(string.IsNullOrWhiteSpace(prompt.Certificate.Subject));
		Assert.AreEqual(1, harness.Interaction.Questions, "nothing else is asked: the password is saved");

		IReadOnlyList<TrustedCertificate> trusted = await new FileCertificateStore(store.FilePath).ListAsync(Token);
		Assert.HasCount(1, trusted, "the answer is written to the file, not only remembered");
		Assert.AreEqual(FtpTestProfiles.EndpointOf(server), trusted[0].Host);
		Assert.AreEqual(fingerprint, trusted[0].FingerprintSha256);
		Assert.AreEqual(Harness.Now, trusted[0].AddedAtUtc, "with the time the connector's clock says");
		Assert.AreEqual(prompt.Certificate.NotAfter.ToUniversalTime(), trusted[0].NotAfterUtc);

		Assert.AreEqual(session.InitialDirectory, connection.StartPath);
		Assert.IsFalse(connection.StartPathFellBack);
		await FtpTestProfiles.AssertWorksAsync(server, session, Token);

		await using FtpSession again = (await harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token)).Session;
		Assert.AreEqual(1, harness.Interaction.Questions, "the next connection asks nothing");
		Assert.IsTrue(harness.Logger.Messages.Any(static message => message.Contains("trusted the certificate", StringComparison.Ordinal)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_unknown_certificate_is_asked_about_with_implicit_TLS_as_well()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Implicit });
		Harness harness = new();
		harness.Interaction.OnCertificate = _ => true;
		(HostProfile profile, FtpEndpoint endpoint) = await FtpTestProfiles.MakeWithSavedPasswordAsync(server, harness);

		await using FtpSession session = (await harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token)).Session;

		Assert.HasCount(1, harness.Interaction.CertificatePrompts);
		Assert.AreEqual(FtpTestProfiles.Fingerprint(server), harness.Interaction.CertificatePrompts[0].Certificate.FingerprintSha256);
		await FtpTestProfiles.AssertWorksAsync(server, session, Token);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_no_trusts_nothing_connects_nothing_and_is_asked_again_next_time()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		Harness harness = new();
		harness.Interaction.OnCertificate = _ => false;
		(HostProfile profile, FtpEndpoint endpoint) = await FtpTestProfiles.MakeWithSavedPasswordAsync(server, harness);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.CertificateDeclined, failure.Reason);
		Assert.AreEqual(FtpTestProfiles.EndpointOf(server), failure.Endpoint);
		Assert.AreEqual(FtpTestProfiles.Fingerprint(server), failure.CertificateVerdict?.Presented?.FingerprintSha256, "the person can see which certificate they declined");
		Assert.IsNull(failure.CertificateVerdict?.Trusted);
		Assert.IsEmpty(await harness.Certificates.ListAsync(Token));
		Assert.AreEqual(1, harness.Interaction.Questions);
		Assert.IsFalse(FtpTestProfiles.LoggedIn(server), "no user name and no password reached a server that was not trusted: " + string.Join("; ", server.ReadCommands()));
		Assert.IsTrue(harness.Logger.Messages.Any(static message => message.Contains("did not trust the certificate", StringComparison.Ordinal)));

		await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token));

		Assert.HasCount(2, harness.Interaction.CertificatePrompts, "a no is not remembered");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_certificate_is_asked_about_before_the_user_name_and_before_the_password()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		Harness harness = new();
		List<string> order = [];
		bool loggedInWhenAsked = true;
		harness.Interaction.OnCertificate = _ =>
		{
			loggedInWhenAsked = FtpTestProfiles.LoggedIn(server);
			order.Add("certificate");

			return true;
		};
		harness.Interaction.OnUserName = _ =>
		{
			order.Add("user name");

			return FtpServerFixture.UserName;
		};
		harness.Interaction.OnPassword = _ =>
		{
			order.Add("password");

			return server.Password;
		};
		(HostProfile profile, FtpEndpoint endpoint) = FtpTestProfiles.Make(server, context => context.Base with { UserName = null });

		await using FtpSession session = (await harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token)).Session;

		CollectionAssert.AreEqual(new[] { "certificate", "user name", "password" }, order, "a person must not type a password for a server they have not yet recognised");
		Assert.IsFalse(loggedInWhenAsked, "nothing of a login had been sent when the person was asked");
		Assert.IsTrue(FtpTestProfiles.LoggedIn(server), "control experiment: the log of the server does show a login when there is one");
		await FtpTestProfiles.AssertWorksAsync(server, session, Token);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_certificate_that_has_changed_is_refused_without_a_question_and_forgetting_the_host_allows_a_new_decision()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		Harness harness = new();
		HostEndpoint host = FtpTestProfiles.EndpointOf(server);
		string other = FtpTestProfiles.OtherFingerprint();
		await harness.Certificates.AddAsync(FtpTestProfiles.Trusted(host, other), Token);
		(HostProfile profile, FtpEndpoint endpoint) = await FtpTestProfiles.MakeWithSavedPasswordAsync(server, harness);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.CertificateChanged, failure.Reason);
		Assert.AreEqual(FtpTestProfiles.Fingerprint(server), failure.CertificateVerdict?.Presented?.FingerprintSha256, "the person can see both certificates");
		Assert.AreEqual(other, failure.CertificateVerdict?.Trusted?.FingerprintSha256);
		Assert.IsNull(failure.CertificateVerdict?.PinnedFingerprint);
		Assert.AreEqual(0, harness.Interaction.Questions, "a changed certificate is never a question that a yes settles");
		Assert.AreEqual(other, (await harness.Certificates.FindAsync(host, Token))?.FingerprintSha256, "and the trusted certificate is left alone");
		Assert.IsFalse(FtpTestProfiles.LoggedIn(server));

		Assert.IsTrue(await harness.Connector.ForgetCertificateAsync(host, Token));
		Assert.IsFalse(await harness.Connector.ForgetCertificateAsync(host, Token), "there is nothing left to forget");
		harness.Interaction.OnCertificate = _ => true;

		await using FtpSession session = (await harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token)).Session;

		Assert.HasCount(1, harness.Interaction.CertificatePrompts, "after the person chose to forget the host, the server is a new server");
		Assert.AreEqual(FtpTestProfiles.Fingerprint(server), (await harness.Certificates.FindAsync(host, Token))?.FingerprintSha256);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_certificate_that_has_changed_is_refused_before_the_person_is_asked_for_a_password()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		Harness harness = new();
		await harness.Certificates.AddAsync(FtpTestProfiles.Trusted(FtpTestProfiles.EndpointOf(server), FtpTestProfiles.OtherFingerprint()), Token);
		(HostProfile profile, FtpEndpoint endpoint) = FtpTestProfiles.Make(server);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.CertificateChanged, failure.Reason);
		Assert.AreEqual(0, harness.Interaction.Questions, "nobody typed a password for a server that is not the one that was trusted");
		Assert.IsFalse(FtpTestProfiles.LoggedIn(server));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_certificate_that_somebody_else_trusted_meanwhile_is_a_changed_certificate_and_the_yes_is_not_kept()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		Harness harness = new();
		HostEndpoint host = FtpTestProfiles.EndpointOf(server);
		string other = FtpTestProfiles.OtherFingerprint();
		harness.Interaction.OnCertificate = _ =>
		{
			harness.Certificates.AddAsync(FtpTestProfiles.Trusted(host, other), CancellationToken.None).AsTask().GetAwaiter().GetResult();

			return true;
		};
		(HostProfile profile, FtpEndpoint endpoint) = await FtpTestProfiles.MakeWithSavedPasswordAsync(server, harness);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.CertificateChanged, failure.Reason);
		Assert.AreEqual(other, failure.CertificateVerdict?.Trusted?.FingerprintSha256);
		Assert.AreEqual(FtpTestProfiles.Fingerprint(server), failure.CertificateVerdict?.Presented?.FingerprintSha256);
		Assert.IsInstanceOfType<CertificateConflictException>(failure.InnerException);
		Assert.AreEqual(other, (await harness.Certificates.FindAsync(host, Token))?.FingerprintSha256, "the other one stays trusted");
		Assert.IsFalse(FtpTestProfiles.LoggedIn(server));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_certificate_of_the_authority_that_the_login_names_is_accepted_without_a_question()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		using TempDirectory directory = new("authority");
		string authority = FtpTestProfiles.WriteAuthority(server, directory);
		Harness harness = new();
		(HostProfile profile, FtpEndpoint endpoint) = await FtpTestProfiles.MakeWithSavedPasswordAsync(server, harness, context => context.Base with { RootCertificatePath = authority });

		RemoteFtpConnection connection = await harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token);
		await using FtpSession session = connection.Session;

		Assert.AreEqual(0, harness.Interaction.Questions);
		Assert.IsEmpty(await harness.Certificates.ListAsync(Token), "a certificate that nobody was asked about is not recorded as trusted");
		await FtpTestProfiles.AssertWorksAsync(server, session, Token);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_certificate_that_does_not_name_the_server_is_put_to_the_person_with_that_problem_alone()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		using TempDirectory directory = new("authority");
		string authority = FtpTestProfiles.WriteAuthority(server, directory);
		Harness harness = new();
		harness.Interaction.OnCertificate = _ => true;
		(HostProfile profile, FtpEndpoint endpoint) = await FtpTestProfiles.MakeWithSavedPasswordAsync(server, harness, context => context.Base with { RootCertificatePath = authority, ServerName = null });

		await using FtpSession session = (await harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token)).Session;

		Assert.HasCount(1, harness.Interaction.CertificatePrompts);
		Assert.AreEqual(CertificateProblems.NameMismatch, harness.Interaction.CertificatePrompts[0].Problems, "the authority is known; only the name is wrong");
		Assert.AreEqual(FtpServerFixture.Host, harness.Interaction.CertificatePrompts[0].ServerName, "without a name in the login, the name that must be listed is the address");
		await FtpTestProfiles.AssertWorksAsync(server, session, Token);
	}

	// ---- A pin decides alone ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_pinned_certificate_decides_without_a_question_and_nothing_is_stored()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		Harness harness = new();
		string pin = FtpTestProfiles.Fingerprint(server);
		(HostProfile profile, FtpEndpoint endpoint) = await FtpTestProfiles.MakeWithSavedPasswordAsync(server, harness, context => context.Base with { CertificatePin = pin });

		await using FtpSession session = (await harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token)).Session;

		Assert.AreEqual(0, harness.Interaction.Questions, "the authority is not known and nobody is asked: the pin says which certificate is the right one");
		Assert.IsEmpty(await harness.Certificates.ListAsync(Token));
		await FtpTestProfiles.AssertWorksAsync(server, session, Token);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_pinned_certificate_is_checked_before_the_person_is_asked_for_a_password()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		Harness harness = new();
		bool loggedInWhenAsked = true;
		harness.Interaction.OnPassword = _ =>
		{
			loggedInWhenAsked = FtpTestProfiles.LoggedIn(server);

			return server.Password;
		};
		string pin = FtpTestProfiles.Fingerprint(server);
		(HostProfile profile, FtpEndpoint endpoint) = FtpTestProfiles.Make(server, context => context.Base with { CertificatePin = pin });

		await using FtpSession session = (await harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token)).Session;

		Assert.HasCount(1, harness.Interaction.PasswordPrompts);
		Assert.AreEqual(0, harness.Interaction.CertificatePrompts.Count, "the pin answered the question about the certificate");
		Assert.IsFalse(loggedInWhenAsked);
		Assert.IsTrue(FtpTestProfiles.LoggedIn(server), "control experiment: the log of the server does show a login when there is one");
		await FtpTestProfiles.AssertWorksAsync(server, session, Token);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_certificate_that_is_not_the_pinned_one_is_refused_without_a_question_even_when_it_is_trusted_otherwise()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		using TempDirectory directory = new("authority");
		string authority = FtpTestProfiles.WriteAuthority(server, directory);
		Harness harness = new();
		HostEndpoint host = FtpTestProfiles.EndpointOf(server);
		await harness.Certificates.AddAsync(FtpTestProfiles.Trusted(host, FtpTestProfiles.Fingerprint(server)), Token);
		string pin = FtpTestProfiles.OtherFingerprint();
		(HostProfile profile, FtpEndpoint endpoint) = FtpTestProfiles.Make(server, context => context.Base with { CertificatePin = pin, RootCertificatePath = authority });

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.CertificatePinMismatch, failure.Reason, "the pin takes the place of the authority and of the list of trusted certificates");
		Assert.AreEqual(pin, failure.CertificateVerdict?.PinnedFingerprint);
		Assert.AreEqual(FtpTestProfiles.Fingerprint(server), failure.CertificateVerdict?.Presented?.FingerprintSha256);
		Assert.IsNull(failure.CertificateVerdict?.Trusted);
		Assert.AreEqual(0, harness.Interaction.Questions);
		Assert.IsFalse(FtpTestProfiles.LoggedIn(server));
		Assert.IsTrue(harness.Logger.Messages.Any(static message => message.Contains("is not the trusted one", StringComparison.Ordinal)));
	}

	// ---- The store ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_list_of_trusted_certificates_that_cannot_be_used_ends_the_connection_before_anything_is_sent()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		Harness harness = new(certificates: new BrokenCertificateStore());
		(HostProfile profile, FtpEndpoint endpoint) = await FtpTestProfiles.MakeWithSavedPasswordAsync(server, harness);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.CertificateStoreUnusable, failure.Reason);
		Assert.IsInstanceOfType<CertificateStoreException>(failure.InnerException);
		Assert.DoesNotContain("trusted-certificates.json", failure.Message, StringComparison.Ordinal, "the path of the file is in the inner exception, not in the words that are shown");
		Assert.AreEqual(0, harness.Interaction.Questions, "a list that cannot be read is not an empty list");
		Assert.IsFalse(FtpTestProfiles.LoggedIn(server));
	}

	// ---- Encryption is not optional ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_without_encryption_is_refused_when_the_login_asks_for_it_and_nothing_is_sent()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Plain });
		Harness harness = new();
		(HostProfile profile, FtpEndpoint endpoint) = await FtpTestProfiles.MakeWithSavedPasswordAsync(server, harness, context => context.Base with { Security = FtpSecurity.ExplicitTls });

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.EncryptionNotAvailable, failure.Reason);
		Assert.AreEqual(FtpTestProfiles.EndpointOf(server), failure.Endpoint);
		Assert.IsInstanceOfType<FtpOperationException>(failure.InnerException);
		Assert.AreEqual(0, harness.Interaction.Questions);
		Assert.IsFalse(FtpTestProfiles.LoggedIn(server), "the login did not fall back to plain FTP: " + string.Join("; ", server.ReadCommands()));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_without_encryption_is_found_out_before_the_person_is_asked_for_a_password()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Plain });
		Harness harness = new();
		(HostProfile profile, FtpEndpoint endpoint) = FtpTestProfiles.Make(server, context => context.Base with { Security = FtpSecurity.ExplicitTls });

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.EncryptionNotAvailable, failure.Reason);
		Assert.AreEqual(0, harness.Interaction.Questions, "nobody types a password for a server that would take it in the clear");
		Assert.IsFalse(FtpTestProfiles.LoggedIn(server));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_login_that_asks_for_no_encryption_connects_in_plain_FTP_without_a_certificate_and_says_so_in_the_log()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Plain });
		Harness harness = new();
		(HostProfile profile, FtpEndpoint endpoint) = await FtpTestProfiles.MakeWithSavedPasswordAsync(server, harness);
		Assert.AreEqual(FtpSecurity.None, endpoint.Security);

		await using FtpSession session = (await harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token)).Session;

		Assert.AreEqual(0, harness.Interaction.Questions, "there is no certificate to ask about");
		Assert.IsEmpty(await harness.Certificates.ListAsync(Token));
		Assert.IsTrue(harness.Logger.Messages.Any(static message => message.Contains("no encryption", StringComparison.Ordinal) && message.Contains("in the clear", StringComparison.Ordinal)), "the log says that this connection is not protected");
		await FtpTestProfiles.AssertWorksAsync(server, session, Token);
	}

	// ---- Passwords ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_saved_password_logs_in_and_the_vault_is_read_once()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		using TempDirectory directory = new("authority");
		Harness harness = new();
		(HostProfile profile, FtpEndpoint endpoint) = await FtpTestProfiles.MakeWithSavedPasswordAsync(server, harness, context => context.Base with { RootCertificatePath = FtpTestProfiles.WriteAuthority(server, directory) });

		await using FtpSession session = (await harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token)).Session;

		Assert.AreEqual(1, harness.CountingSecrets.Reads);
		Assert.AreEqual(0, harness.Interaction.Questions);
		await FtpTestProfiles.AssertWorksAsync(server, session, Token);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_saved_password_that_the_server_refuses_is_followed_by_a_question_that_says_so()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		using TempDirectory directory = new("authority");
		Harness harness = new();
		harness.Interaction.OnPassword = _ => server.Password;
		(HostProfile profile, FtpEndpoint endpoint) = await FtpTestProfiles.MakeWithSavedPasswordAsync(server, harness, context => context.Base with { RootCertificatePath = FtpTestProfiles.WriteAuthority(server, directory) }, WrongPassword);

		await using FtpSession session = (await harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token)).Session;

		Assert.HasCount(1, harness.Interaction.PasswordPrompts);
		PasswordPrompt prompt = harness.Interaction.PasswordPrompts[0];
		Assert.IsTrue(prompt.PreviousWasRefused, "the dialog can say that the saved password was wrong");
		Assert.AreEqual(FtpServerFixture.UserName, prompt.UserName);
		Assert.AreEqual(FtpTestProfiles.EndpointOf(server), prompt.Endpoint);
		Assert.AreEqual(TestProfiles.ProfileName, prompt.ProfileName);
		Assert.AreEqual(1, harness.CountingSecrets.Reads, "the vault is read once, not for every try");
		await FtpTestProfiles.AssertWorksAsync(server, session, Token);
		Assert.DoesNotContain(WrongPassword, harness.Logger.All, StringComparison.Ordinal);
		Assert.DoesNotContain(server.Password, harness.Logger.All, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_password_that_the_server_refuses_again_and_again_ends_in_a_refused_login_after_the_allowed_number_of_tries()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		using TempDirectory directory = new("authority");
		Harness harness = new();
		harness.Interaction.OnPassword = _ => WrongPassword;
		(HostProfile profile, FtpEndpoint endpoint) = await FtpTestProfiles.MakeWithSavedPasswordAsync(server, harness, context => context.Base with { RootCertificatePath = FtpTestProfiles.WriteAuthority(server, directory) }, WrongPassword);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.AuthenticationFailed, failure.Reason);
		Assert.HasCount(RemoteConnector.MaxPasswordAttempts - 1, harness.Interaction.PasswordPrompts, "the saved password was the first try");
		Assert.IsTrue(harness.Interaction.PasswordPrompts.All(static prompt => prompt.PreviousWasRefused));
		Assert.DoesNotContain(WrongPassword, harness.Logger.All, StringComparison.Ordinal);
		Assert.DoesNotContain(WrongPassword, failure.Message, StringComparison.Ordinal);
		Assert.AreEqual(RemoteConnector.MaxPasswordAttempts, server.ReadCommands().Count(static command => command.StartsWith("PASS", StringComparison.Ordinal)), "and the server saw exactly that many");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_person_can_cancel_the_question_for_the_password_and_nothing_is_sent_for_it()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		using TempDirectory directory = new("authority");
		Harness harness = new();
		harness.Interaction.OnPassword = _ => null;
		(HostProfile profile, FtpEndpoint endpoint) = FtpTestProfiles.Make(server, context => context.Base with { RootCertificatePath = FtpTestProfiles.WriteAuthority(server, directory) });

		await Assert.ThrowsAsync<OperationCanceledException>(() => harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token));

		Assert.HasCount(1, harness.Interaction.PasswordPrompts);
		Assert.IsFalse(FtpTestProfiles.LoggedIn(server));
		Assert.IsTrue(harness.Logger.Messages.Any(static message => message.Contains("canceled the question for the password", StringComparison.Ordinal)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_login_without_a_user_name_asks_for_one_and_the_person_can_cancel_or_give_a_blank()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		using TempDirectory directory = new("authority");
		Harness harness = new();
		(HostProfile profile, FtpEndpoint endpoint) = FtpTestProfiles.Make(server, context => context.Base with { UserName = null, RootCertificatePath = FtpTestProfiles.WriteAuthority(server, directory) });

		harness.Interaction.OnUserName = _ => null;
		await Assert.ThrowsAsync<OperationCanceledException>(() => harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token));

		harness.Interaction.OnUserName = _ => "  ";
		RemoteConnectionException blank = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token));
		Assert.AreEqual(RemoteConnectionFailure.InvalidProfile, blank.Reason);

		harness.Interaction.OnUserName = _ => "line\nbreak";
		RemoteConnectionException control = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token));
		Assert.AreEqual(RemoteConnectionFailure.InvalidProfile, control.Reason);

		Assert.HasCount(3, harness.Interaction.UserNamePrompts);
		Assert.AreEqual(FtpTestProfiles.EndpointOf(server), harness.Interaction.UserNamePrompts[0].Endpoint);
		Assert.AreEqual(TestProfiles.ProfileName, harness.Interaction.UserNamePrompts[0].ProfileName);
		Assert.AreEqual(0, harness.Interaction.PasswordPrompts.Count, "a password is not asked for a user name that was not given");
		Assert.IsFalse(FtpTestProfiles.LoggedIn(server));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_typed_user_name_and_password_log_in()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		using TempDirectory directory = new("authority");
		Harness harness = new();
		harness.Interaction.OnUserName = _ => " " + FtpServerFixture.UserName + " ";
		harness.Interaction.OnPassword = _ => server.Password;
		(HostProfile profile, FtpEndpoint endpoint) = FtpTestProfiles.Make(server, context => context.Base with { UserName = null, RootCertificatePath = FtpTestProfiles.WriteAuthority(server, directory) });

		await using FtpSession session = (await harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token)).Session;

		Assert.AreEqual(1, harness.Interaction.UserNamePrompts.Count);
		Assert.AreEqual(1, harness.Interaction.PasswordPrompts.Count);
		Assert.IsFalse(harness.Interaction.PasswordPrompts[0].PreviousWasRefused);
		Assert.AreEqual(FtpServerFixture.UserName, harness.Interaction.PasswordPrompts[0].UserName, "the blanks around the user name are not part of it");
		await FtpTestProfiles.AssertWorksAsync(server, session, Token);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_password_that_cannot_be_sent_is_an_invalid_login_and_not_a_refused_one()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		using TempDirectory directory = new("authority");
		Harness harness = new();
		harness.Interaction.OnPassword = _ => "pass\r\nQUIT";
		(HostProfile profile, FtpEndpoint endpoint) = FtpTestProfiles.Make(server, context => context.Base with { RootCertificatePath = FtpTestProfiles.WriteAuthority(server, directory) });

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.InvalidProfile, failure.Reason);
		Assert.HasCount(1, harness.Interaction.PasswordPrompts, "the person is not asked again for what could not be sent");
		Assert.DoesNotContain("QUIT", failure.Message, StringComparison.Ordinal);
		Assert.IsFalse(FtpTestProfiles.LoggedIn(server), "a command was not smuggled into the login");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_broken_vault_ends_the_connection_with_that_reason_before_anything_is_sent()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		using TempDirectory directory = new("authority");
		Harness harness = new(secrets: new BrokenSecretStore());
		(HostProfile profile, FtpEndpoint endpoint) = FtpTestProfiles.Make(server, context => context.Base with
		{
			Password = context.Secret(FilenQ.Profiles.Secrets.SecretPurpose.Password),
			RootCertificatePath = FtpTestProfiles.WriteAuthority(server, directory),
		});

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.SecretStoreFailed, failure.Reason);
		Assert.AreEqual(0, harness.Interaction.Questions);
		Assert.IsFalse(FtpTestProfiles.LoggedIn(server));
	}

	// ---- The folder to start in ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_folder_of_the_login_is_shown_when_it_is_there_and_given_up_when_it_is_not()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		using TempDirectory directory = new("authority");
		string authority = FtpTestProfiles.WriteAuthority(server, directory);
		Directory.CreateDirectory(Path.Combine(server.RootDirectory, "docs"));
		File.WriteAllText(Path.Combine(server.RootDirectory, "readme.txt"), "text");
		Harness harness = new();
		(HostProfile docsProfile, FtpEndpoint docs) = await FtpTestProfiles.MakeWithSavedPasswordAsync(server, harness, context => context.Base with { RootCertificatePath = authority, DefaultRemoteFolder = "/docs" });
		(HostProfile missingProfile, FtpEndpoint missing) = await FtpTestProfiles.MakeWithSavedPasswordAsync(server, harness, context => context.Base with { RootCertificatePath = authority, DefaultRemoteFolder = "/not-there" });
		(HostProfile fileProfile, FtpEndpoint file) = await FtpTestProfiles.MakeWithSavedPasswordAsync(server, harness, context => context.Base with { RootCertificatePath = authority, DefaultRemoteFolder = "/readme.txt" });

		RemoteFtpConnection inDocs = await harness.Connector.ConnectFtpAsync(docsProfile, docs, cancellationToken: Token);
		await using FtpSession first = inDocs.Session;
		RemoteFtpConnection inMissing = await harness.Connector.ConnectFtpAsync(missingProfile, missing, cancellationToken: Token);
		await using FtpSession second = inMissing.Session;
		RemoteFtpConnection inFile = await harness.Connector.ConnectFtpAsync(fileProfile, file, cancellationToken: Token);
		await using FtpSession third = inFile.Session;

		Assert.AreEqual("/docs", inDocs.StartPath);
		Assert.IsFalse(inDocs.StartPathFellBack);
		Assert.AreEqual(second.InitialDirectory, inMissing.StartPath);
		Assert.IsTrue(inMissing.StartPathFellBack, "a folder that is not there is given up in favour of the folder the server starts in");
		Assert.AreEqual(third.InitialDirectory, inFile.StartPath);
		Assert.IsTrue(inFile.StartPathFellBack, "so is a path that leads to a file");
	}

	// ---- Failures that are not about trust ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_is_not_there_is_a_failed_connection_whether_or_not_a_question_was_due()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		int port = UnusedPort();
		Harness harness = new();
		(HostProfile savedProfile, FtpEndpoint saved) = await FtpTestProfiles.MakeWithSavedPasswordAsync(server, harness, context => context.Base with { Port = port });
		(HostProfile askingProfile, FtpEndpoint asking) = FtpTestProfiles.Make(server, context => context.Base with { Port = port });

		RemoteConnectionException direct = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectFtpAsync(savedProfile, saved, cancellationToken: Token));
		RemoteConnectionException beforeAsking = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectFtpAsync(askingProfile, asking, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.ConnectionFailed, direct.Reason);
		Assert.AreEqual(RemoteConnectionFailure.ConnectionFailed, beforeAsking.Reason);
		Assert.AreEqual(0, harness.Interaction.Questions, "nobody is asked for a password for a server that cannot be reached");
		Assert.AreEqual(new HostEndpoint(FtpServerFixture.Host, port), direct.Endpoint);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_that_was_opened_and_could_not_be_finished_is_closed_and_a_cancel_stays_a_cancel()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		using TempDirectory directory = new("authority");
		Harness harness = new();
		(HostProfile profile, FtpEndpoint endpoint) = await FtpTestProfiles.MakeWithSavedPasswordAsync(server, harness, context => context.Base with { RootCertificatePath = FtpTestProfiles.WriteAuthority(server, directory) });
		FtpSession? opened = null;
		harness.Connector.AfterFtpSessionOpened = session =>
		{
			opened = session;

			throw new InvalidOperationException("The test makes the last step fail.");
		};

		await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token));

		Assert.IsNotNull(opened);
		Assert.AreEqual(FtpSessionState.Closed, opened.State, "the session that was not handed over was disposed");

		harness.Connector.AfterFtpSessionOpened = session =>
		{
			opened = session;

			throw new OperationCanceledException();
		};

		await Assert.ThrowsAsync<OperationCanceledException>(() => harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(FtpSessionState.Closed, opened.State);
	}

	[TestMethod]
	public async Task A_canceled_call_connects_nothing_and_arguments_are_checked()
	{
		Harness harness = new();
		(HostProfile profile, FtpEndpoint endpoint) = FtpTestProfiles.MakeFor(UnusedPort());
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(() => harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: canceled.Token));
		await Assert.ThrowsAsync<ArgumentNullException>(() => harness.Connector.ConnectFtpAsync(null!, endpoint, cancellationToken: Token));
		await Assert.ThrowsAsync<ArgumentNullException>(() => harness.Connector.ConnectFtpAsync(profile, null!, cancellationToken: Token));
		await Assert.ThrowsAsync<ArgumentNullException>(async () => await harness.Connector.ForgetCertificateAsync(null!, Token));
	}
}
