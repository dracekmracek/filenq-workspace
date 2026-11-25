// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Sockets;
using FilenQ.Connections.Certificates;
using FilenQ.Ftp;
using FilenQ.TestSupport;

namespace FilenQ.Remote.Tests;

/// <summary>
/// An FTP address that was typed or followed: there is no saved login, so the person is asked for what a login would have held, and the scheme says how the connection is protected. The
/// witnesses are the questions that were asked and the commands that the server received.
/// </summary>
[TestClass]
public sealed class RemoteConnectorFtpUrlTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	private static int UnusedPort()
	{
		using TcpListener listener = new(IPAddress.Loopback, 0);
		listener.Start();

		return ((IPEndPoint)listener.LocalEndpoint).Port;
	}

	/// <summary>The address of a test server the way a person writes it: the scheme of the protection that the server was started for.</summary>
	private static RemoteUrl UrlOf(FtpServerFixture server, string? userName = FtpServerFixture.UserName, string? path = null)
		=> RemoteUrl.Create(
			server.Options.Mode switch
			{
				FtpServerMode.Plain => RemoteUrlScheme.FtpPlain,
				FtpServerMode.Implicit => RemoteUrlScheme.FtpImplicit,
				_ => RemoteUrlScheme.FtpExplicit,
			},
			FtpServerFixture.Host,
			server.Port,
			userName,
			path);

	// ---- The certificate is decided first, then the person is asked for the rest ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_typed_ftpes_address_asks_about_the_certificate_and_only_then_for_the_password()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		using TempDirectory directory = new("trusted-certificates");
		FileCertificateStore store = new(directory.Combine("certificates.json"));
		Harness harness = new(certificates: store);
		List<string> order = [];
		harness.Interaction.OnCertificate = _ =>
		{
			order.Add("certificate");

			return true;
		};
		harness.Interaction.OnPassword = _ =>
		{
			order.Add("password");

			return server.Password;
		};

		RemoteFtpConnection connection = await harness.Connector.ConnectFtpAsync(UrlOf(server), cancellationToken: Token);
		await using FtpSession session = connection.Session;

		CollectionAssert.AreEqual(new[] { "certificate", "password" }, order, "nobody types a password for a server that is not recognised");
		Assert.HasCount(1, harness.Interaction.CertificatePrompts);
		CertificatePrompt prompt = harness.Interaction.CertificatePrompts[0];
		Assert.AreEqual(FtpTestProfiles.EndpointOf(server), prompt.Endpoint);
		Assert.AreEqual(FtpTestProfiles.Fingerprint(server), prompt.Certificate.FingerprintSha256);
		Assert.IsTrue(prompt.Problems.HasFlag(CertificateProblems.UnknownAuthority), $"the test authority is not known: {prompt.Problems}");
		Assert.AreEqual(FtpServerFixture.Host, prompt.ServerName, "an address names no other name for the server than itself");
		Assert.IsNull(prompt.ProfileName, "an address that was typed belongs to no saved login");

		Assert.IsEmpty(harness.Interaction.UserNamePrompts, "the address names the user");
		Assert.HasCount(1, harness.Interaction.PasswordPrompts);
		Assert.AreEqual(FtpServerFixture.UserName, harness.Interaction.PasswordPrompts[0].UserName);
		Assert.IsNull(harness.Interaction.PasswordPrompts[0].ProfileName);
		Assert.IsFalse(harness.Interaction.PasswordPrompts[0].PreviousWasRefused);

		IReadOnlyList<TrustedCertificate> trusted = await new FileCertificateStore(store.FilePath).ListAsync(Token);
		Assert.HasCount(1, trusted, "a yes is written to the file");
		Assert.AreEqual(FtpTestProfiles.Fingerprint(server), trusted[0].FingerprintSha256);

		Assert.AreEqual(session.InitialDirectory, connection.StartPath);
		Assert.IsFalse(connection.StartPathFellBack);
		await FtpTestProfiles.AssertWorksAsync(server, session, Token);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_typed_ftps_address_is_connected_with_implicit_TLS()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Implicit });
		Harness harness = new();
		harness.Interaction.OnCertificate = _ => true;
		harness.Interaction.OnPassword = _ => server.Password;

		RemoteUrl url = UrlOf(server);

		Assert.AreEqual(RemoteUrlScheme.FtpImplicit, url.Scheme);

		await using FtpSession session = (await harness.Connector.ConnectFtpAsync(url, cancellationToken: Token)).Session;

		Assert.HasCount(1, harness.Interaction.CertificatePrompts);
		Assert.AreEqual(FtpTestProfiles.Fingerprint(server), harness.Interaction.CertificatePrompts[0].Certificate.FingerprintSha256);
		await FtpTestProfiles.AssertWorksAsync(server, session, Token);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_user_is_asked_for_when_the_address_names_none()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		Harness harness = new();
		harness.Interaction.OnCertificate = _ => true;
		harness.Interaction.OnUserName = _ => FtpServerFixture.UserName;
		harness.Interaction.OnPassword = _ => server.Password;

		await using FtpSession session = (await harness.Connector.ConnectFtpAsync(UrlOf(server, userName: null), cancellationToken: Token)).Session;

		Assert.HasCount(1, harness.Interaction.UserNamePrompts);
		Assert.AreEqual(FtpTestProfiles.EndpointOf(server), harness.Interaction.UserNamePrompts[0].Endpoint);
		Assert.IsNull(harness.Interaction.UserNamePrompts[0].ProfileName);
		Assert.AreEqual(FtpServerFixture.UserName, harness.Interaction.PasswordPrompts[0].UserName);
		await FtpTestProfiles.AssertWorksAsync(server, session, Token);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_certificate_that_was_trusted_is_not_asked_about_again_and_the_password_is_still_asked_for_every_connection()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		Harness harness = new();
		harness.Interaction.OnCertificate = _ => true;
		harness.Interaction.OnPassword = _ => server.Password;

		await using FtpSession first = (await harness.Connector.ConnectFtpAsync(UrlOf(server), cancellationToken: Token)).Session;
		await using FtpSession second = (await harness.Connector.ConnectFtpAsync(UrlOf(server), cancellationToken: Token)).Session;

		Assert.HasCount(1, harness.Interaction.CertificatePrompts, "the second connection trusts what the first one was told");
		Assert.HasCount(2, harness.Interaction.PasswordPrompts, "no saved login holds the password of an address that was typed");
		await FtpTestProfiles.AssertWorksAsync(server, second, Token);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_no_to_the_certificate_of_a_typed_address_connects_nothing_and_sends_no_password()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		Harness harness = new();
		harness.Interaction.OnCertificate = _ => false;

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectFtpAsync(UrlOf(server), cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.CertificateDeclined, failure.Reason);
		Assert.IsEmpty(harness.Interaction.PasswordPrompts);
		Assert.IsEmpty(await harness.Certificates.ListAsync(Token));
		Assert.IsFalse(FtpTestProfiles.LoggedIn(server), "no user name and no password reached a server that was not trusted: " + string.Join("; ", server.ReadCommands()));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Another_certificate_than_the_one_that_was_trusted_ends_the_connection_before_any_password_is_asked_for()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		Harness harness = new();
		await harness.Certificates.AddAsync(FtpTestProfiles.Trusted(FtpTestProfiles.EndpointOf(server), FtpTestProfiles.OtherFingerprint()), Token);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectFtpAsync(UrlOf(server), cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.CertificateChanged, failure.Reason);
		Assert.AreEqual(0, harness.Interaction.Questions, "a changed certificate is not a question and no password is asked for");
		Assert.IsFalse(FtpTestProfiles.LoggedIn(server));
	}

	// ---- The folder of the address ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_folder_of_the_address_is_shown_when_it_is_there_and_given_up_when_it_is_not()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		Directory.CreateDirectory(Path.Combine(server.RootDirectory, "docs"));
		File.WriteAllText(Path.Combine(server.RootDirectory, "readme.txt"), "text");
		Harness harness = new();
		harness.Interaction.OnCertificate = _ => true;
		harness.Interaction.OnPassword = _ => server.Password;

		RemoteFtpConnection inDocs = await harness.Connector.ConnectFtpAsync(UrlOf(server, path: "/docs"), cancellationToken: Token);
		await using FtpSession first = inDocs.Session;
		RemoteFtpConnection inMissing = await harness.Connector.ConnectFtpAsync(UrlOf(server, path: "/not-there"), cancellationToken: Token);
		await using FtpSession second = inMissing.Session;
		RemoteFtpConnection inFile = await harness.Connector.ConnectFtpAsync(UrlOf(server, path: "/readme.txt"), cancellationToken: Token);
		await using FtpSession third = inFile.Session;

		Assert.AreEqual("/docs", inDocs.StartPath);
		Assert.IsFalse(inDocs.StartPathFellBack);
		Assert.AreEqual(second.InitialDirectory, inMissing.StartPath);
		Assert.IsTrue(inMissing.StartPathFellBack);
		Assert.AreEqual(third.InitialDirectory, inFile.StartPath);
		Assert.IsTrue(inFile.StartPathFellBack);
	}

	// ---- What an address never does ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_address_that_asks_for_no_encryption_is_refused_before_anything_is_sent_or_asked()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Plain });
		Harness harness = new();
		RemoteUrl url = UrlOf(server);

		Assert.AreEqual(RemoteUrlScheme.FtpPlain, url.Scheme);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectFtpAsync(url, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.InvalidProfile, failure.Reason);
		Assert.AreEqual(FtpTestProfiles.EndpointOf(server), failure.Endpoint);
		Assert.Contains("ftpes://", failure.Message, StringComparison.Ordinal, "the message says what to use instead");
		Assert.AreEqual(0, harness.Interaction.Questions);
		Assert.IsEmpty(server.ReadCommands(), "the server did not hear from the connector at all");
		Assert.IsFalse(FtpTestProfiles.LoggedIn(server));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_address_of_the_other_protocol_is_refused_as_an_argument_before_anything_happens()
	{
		Harness harness = new();
		RemoteUrl sftp = RemoteUrl.CreateSftp(FtpServerFixture.Host, UnusedPort(), "tester");
		RemoteUrl ftp = RemoteUrl.Create(RemoteUrlScheme.FtpExplicit, FtpServerFixture.Host, UnusedPort(), "tester");

		ArgumentException notFtp = await Assert.ThrowsAsync<ArgumentException>(() => harness.Connector.ConnectFtpAsync(sftp, cancellationToken: Token));
		ArgumentException notSftp = await Assert.ThrowsAsync<ArgumentException>(() => harness.Connector.ConnectSftpAsync(ftp, cancellationToken: Token));

		Assert.AreEqual("url", notFtp.ParamName);
		Assert.AreEqual("url", notSftp.ParamName);
		Assert.AreEqual(0, harness.Interaction.Questions);
		await Assert.ThrowsAsync<ArgumentNullException>(() => harness.Connector.ConnectFtpAsync((RemoteUrl)null!, cancellationToken: Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_is_not_there_is_a_failed_connection_for_an_address_too()
	{
		Harness harness = new();
		RemoteUrl url = RemoteUrl.Create(RemoteUrlScheme.FtpExplicit, FtpServerFixture.Host, UnusedPort(), FtpServerFixture.UserName);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectFtpAsync(url, cancellationToken: Token));

		Assert.AreEqual(RemoteConnectionFailure.ConnectionFailed, failure.Reason);
		Assert.AreEqual(0, harness.Interaction.Questions, "nobody is asked for a password for a server that is not there");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_canceled_connection_stops_before_anything_is_asked()
	{
		Harness harness = new();
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();
		RemoteUrl url = RemoteUrl.Create(RemoteUrlScheme.FtpExplicit, FtpServerFixture.Host, UnusedPort(), FtpServerFixture.UserName);

		await Assert.ThrowsAsync<OperationCanceledException>(() => harness.Connector.ConnectFtpAsync(url, cancellationToken: canceled.Token));

		Assert.AreEqual(0, harness.Interaction.Questions);
	}
}
