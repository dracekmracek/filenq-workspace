// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Sockets;
using FilenQ.TestSupport;
using static FilenQ.Ftp.Tests.FtpTestHelpers;

namespace FilenQ.Ftp.Tests;

/// <summary>
/// The encryption and the checking of the certificate, against a real FTP server, with a recording of the control connection as the witness of what travels in the clear. Every claim
/// that something was not sent has a control experiment that shows the recording would have caught it.
/// </summary>
[TestClass]
public sealed class FtpTlsTests
{
	public TestContext TestContext { get; set; } = null!;

	// ------------------------------------------------------------------ what travels in the clear

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Control_experiment_without_encryption_the_recording_shows_the_user_name_and_the_password()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Plain }));
		await using TcpRecordingProxy proxy = new(server.Fixture.Port);

		await using (FtpSession session = await FtpSession.ConnectAsync(server.Connection(port: proxy.Port), FtpTestServer.QuietOptions, TestContext.CancellationToken))
		{
			Assert.IsFalse(session.IsEncrypted);
		}

		StringAssert.Contains(proxy.ClientText, "USER " + FtpServerFixture.UserName);
		StringAssert.Contains(proxy.ClientText, "PASS " + server.Fixture.Password);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Explicit_TLS_sends_neither_the_password_nor_the_login_in_the_clear_and_encrypts_every_data_connection()
	{
		// The server insists on both: it refuses a login on a control connection that is not encrypted, and a transfer on a data connection that is not.
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Explicit, RequireTlsControl = true, RequireTlsData = true }));
		await File.WriteAllTextAsync(server.Path("a.txt"), "content", TestContext.CancellationToken);
		await using TcpRecordingProxy proxy = new(server.Fixture.Port);

		await using (FtpSession session = await FtpSession.ConnectAsync(server.Connection(port: proxy.Port), FtpTestServer.QuietOptions, TestContext.CancellationToken))
		{
			Assert.IsTrue(session.IsEncrypted);
			Assert.AreEqual(FtpSessionState.Connected, session.State);

			List<FtpEntry> entries = await session.ListAsync("/", TestContext.CancellationToken).ReadAsync(TestContext.CancellationToken);

			CollectionAssert.AreEqual(new[] { "a.txt" }, Names(entries));
		}

		string clear = proxy.ClientText;

		Assert.DoesNotContain(server.Fixture.Password, clear, StringComparison.Ordinal);
		Assert.DoesNotContain("PASS", clear, StringComparison.Ordinal);
		Assert.DoesNotContain("USER", clear, StringComparison.Ordinal);
		Assert.DoesNotContain(FtpServerFixture.UserName, clear, StringComparison.Ordinal);

		IReadOnlyList<string> log = server.Fixture.ReadLog();
		int auth = IndexOf(log, "CMD AUTH TLS");
		int user = IndexOf(log, "CMD USER");
		int firstData = log.ToList().FindIndex(static line => line.StartsWith("DATA", StringComparison.Ordinal));

		Assert.IsGreaterThanOrEqualTo(0, auth, "the client must ask for TLS");
		Assert.IsGreaterThan(auth, user, "the login comes after the encryption was agreed");
		Assert.IsGreaterThan(IndexOf(log, "CMD PROT P"), firstData, "the data connections are asked to be encrypted before the first one is made");
		Assert.IsNotEmpty(log.Where(static line => line.StartsWith("DATA", StringComparison.Ordinal)));
		Assert.IsTrue(log.Where(static line => line.StartsWith("DATA", StringComparison.Ordinal)).All(static line => line == "DATA secure=1"), string.Join("; ", log));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Implicit_TLS_starts_with_the_handshake_and_never_with_a_command()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Implicit }));
		await File.WriteAllTextAsync(server.Path("a.txt"), "content", TestContext.CancellationToken);
		await using TcpRecordingProxy proxy = new(server.Fixture.Port);

		await using (FtpSession session = await FtpSession.ConnectAsync(server.Connection(port: proxy.Port), FtpTestServer.QuietOptions, TestContext.CancellationToken))
		{
			Assert.IsTrue(session.IsEncrypted);

			CollectionAssert.AreEqual(new[] { "a.txt" }, Names(await session.ListAsync("/", TestContext.CancellationToken).ReadAsync(TestContext.CancellationToken)));
		}

		Assert.DoesNotContain(server.Fixture.Password, proxy.ClientText, StringComparison.Ordinal);
		Assert.DoesNotContain("PASS", proxy.ClientText, StringComparison.Ordinal);
		Assert.DoesNotContain("220", proxy.ServerText[..Math.Min(3, proxy.ServerText.Length)], StringComparison.Ordinal);
		Assert.IsEmpty(Received(server.Fixture, "AUTH"), "Implicit TLS needs no command to start the encryption.");
		Assert.IsTrue(server.Fixture.ReadLog().Where(static line => line.StartsWith("DATA", StringComparison.Ordinal)).All(static line => line == "DATA secure=1"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Without_encryption_asked_for_the_session_is_not_encrypted_even_when_the_server_could_be()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Explicit }));

		await using FtpSession session = await FtpSession.ConnectAsync(server.Connection(encryption: FtpEncryption.None), FtpTestServer.QuietOptions, TestContext.CancellationToken);

		Assert.IsFalse(session.IsEncrypted);
		Assert.IsEmpty(Received(server.Fixture, "AUTH"));
		Assert.IsEmpty(await session.ListAsync("/", TestContext.CancellationToken).ReadAsync(TestContext.CancellationToken));
	}

	// ------------------------------------------------------------------ a server that cannot or will not encrypt

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_without_TLS_is_refused_when_encryption_is_asked_for_and_no_credential_is_sent()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Plain }));
		await using TcpRecordingProxy proxy = new(server.Fixture.Port);

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(
			() => FtpSession.ConnectAsync(server.Connection(encryption: FtpEncryption.Explicit, port: proxy.Port), FtpTestServer.QuietOptions, TestContext.CancellationToken));

		Assert.AreEqual(FtpFailureReason.EncryptionNotAvailable, failure.Reason);
		Assert.IsEmpty(Received(server.Fixture, "USER"));
		Assert.IsEmpty(Received(server.Fixture, "PASS"));
		Assert.DoesNotContain(server.Fixture.Password, proxy.ClientText, StringComparison.Ordinal);
		Assert.DoesNotContain("PASS", proxy.ClientText, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_refuses_the_encryption_of_data_connections_never_gets_a_transfer_in_the_clear()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Explicit, DisabledCommands = ["PROT"] }));
		await File.WriteAllTextAsync(server.Path("a.txt"), "content", TestContext.CancellationToken);

		// Either the connection or the first listing fails; what must not happen is a data connection that is not encrypted.
		try
		{
			await using FtpSession session = await FtpSession.ConnectAsync(server.Connection(), FtpTestServer.QuietOptions, TestContext.CancellationToken);

			_ = await Assert.ThrowsAsync<FtpOperationException>(async () => _ = await session.ListAsync("/", TestContext.CancellationToken).ReadAsync(TestContext.CancellationToken));
		}
		catch (FtpOperationException failure)
		{
			Assert.AreEqual(FtpFailureReason.EncryptionNotAvailable, failure.Reason);
		}

		Assert.IsFalse(server.Fixture.ReadLog().Contains("DATA secure=0"), string.Join("; ", server.Fixture.ReadLog()));
	}

	[TestMethod]
	[DataRow("AUTH")]
	[DataRow("PBSZ")]
	[DataRow("PROT")]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_does_not_know_a_command_that_sets_up_the_encryption_is_one_that_does_not_offer_it(string command)
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Explicit, DisabledCommands = [command] }));

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(
			() => FtpSession.ConnectAsync(server.Connection(), FtpTestServer.QuietOptions, TestContext.CancellationToken));

		Assert.AreEqual(FtpFailureReason.EncryptionNotAvailable, failure.Reason, failure.ToString());
		Assert.IsFalse(server.Fixture.ReadLog().Contains("DATA secure=0"), string.Join("; ", server.Fixture.ReadLog()));
	}

	// ------------------------------------------------------------------ the certificate

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_certificate_of_an_authority_that_is_not_trusted_is_refused_before_any_credential_is_sent()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync());
		await using TcpRecordingProxy proxy = new(server.Fixture.Port);

		FtpCertificateException failure = await Assert.ThrowsAsync<FtpCertificateException>(
			() => FtpSession.ConnectAsync(server.Connection(trustAuthority: false, port: proxy.Port), FtpTestServer.QuietOptions, TestContext.CancellationToken));

		Assert.AreEqual(FtpFailureReason.CertificateNotTrusted, failure.Reason);
		Assert.IsTrue(failure.Problems.HasFlag(FtpCertificateProblems.UnknownAuthority), failure.Problems.ToString());
		Assert.AreEqual(server.ServerFingerprint, failure.Certificate!.FingerprintSha256, "A person has to be shown the certificate that was refused.");
		Assert.IsEmpty(Received(server.Fixture, "USER"));
		Assert.IsEmpty(Received(server.Fixture, "PASS"));
		Assert.DoesNotContain(server.Fixture.Password, proxy.ClientText, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_certificate_for_another_name_is_refused_even_though_the_authority_is_trusted()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync());

		// The host is the address 127.0.0.1, which the certificate (it has DNS names only) does not list.
		FtpCertificateException failure = await Assert.ThrowsAsync<FtpCertificateException>(
			() => FtpSession.ConnectAsync(server.Connection(nameTheServer: false), FtpTestServer.QuietOptions, TestContext.CancellationToken));

		Assert.AreEqual(FtpCertificateProblems.NameMismatch, failure.Problems);
		Assert.IsEmpty(Received(server.Fixture, "USER"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_pinned_certificate_is_accepted_without_trusting_the_authority_or_the_name()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(new FtpServerOptions { RequireTlsData = true }));
		await File.WriteAllTextAsync(server.Path("a.txt"), "content", TestContext.CancellationToken);

		await using FtpSession session = await FtpSession.ConnectAsync(
			server.Connection(trustAuthority: false, nameTheServer: false, pins: [server.ServerFingerprint]),
			FtpTestServer.QuietOptions,
			TestContext.CancellationToken);

		Assert.IsTrue(session.IsEncrypted);

		// The data connection presents the same certificate, which the pin covers as well.
		CollectionAssert.AreEqual(new[] { "a.txt" }, Names(await session.ListAsync("/", TestContext.CancellationToken).ReadAsync(TestContext.CancellationToken)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_pin_of_another_certificate_does_not_open_the_connection()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync());

		FtpCertificateException failure = await Assert.ThrowsAsync<FtpCertificateException>(
			() => FtpSession.ConnectAsync(
				server.Connection(trustAuthority: false, nameTheServer: false, pins: [FtpCertificateFingerprint.Compute(new byte[] { 1, 2, 3 })]),
				FtpTestServer.QuietOptions,
				TestContext.CancellationToken));

		Assert.IsTrue(failure.Problems.HasFlag(FtpCertificateProblems.UnknownAuthority));
		Assert.IsEmpty(Received(server.Fixture, "USER"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_certificate_that_passes_every_check_is_refused_when_only_another_one_may_be_accepted()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync());
		await using TcpRecordingProxy proxy = new(server.Fixture.Port);

		// The authority is trusted and the name is listed: without the requirement this connection opens (the other tests of this file show it).
		FtpCertificateException failure = await Assert.ThrowsAsync<FtpCertificateException>(
			() => FtpSession.ConnectAsync(
				server.Connection(pins: [FtpCertificateFingerprint.Compute(new byte[] { 1, 2, 3 })], requirePinned: true, port: proxy.Port),
				FtpTestServer.QuietOptions,
				TestContext.CancellationToken));

		Assert.AreEqual(FtpCertificateProblems.NotPinned, failure.Problems);
		Assert.AreEqual(server.ServerFingerprint, failure.Certificate!.FingerprintSha256, "A person has to be shown the certificate that was refused.");
		Assert.IsEmpty(Received(server.Fixture, "USER"));
		Assert.IsEmpty(Received(server.Fixture, "PASS"));
		Assert.DoesNotContain(server.Fixture.Password, proxy.ClientText, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_pinned_certificate_opens_the_connection_and_its_data_connections_when_only_a_pinned_one_may_be_accepted()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(new FtpServerOptions { RequireTlsData = true }));
		await File.WriteAllTextAsync(server.Path("a.txt"), "content", TestContext.CancellationToken);

		await using FtpSession session = await FtpSession.ConnectAsync(
			server.Connection(trustAuthority: false, nameTheServer: false, pins: [server.ServerFingerprint], requirePinned: true),
			FtpTestServer.QuietOptions,
			TestContext.CancellationToken);

		Assert.IsTrue(session.IsEncrypted);
		CollectionAssert.AreEqual(new[] { "a.txt" }, Names(await session.ListAsync("/", TestContext.CancellationToken).ReadAsync(TestContext.CancellationToken)));
	}

	// ------------------------------------------------------------------ login and reaching the server

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_wrong_password_is_a_failed_login_and_the_password_is_nowhere_in_what_is_logged_or_thrown()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync());
		CapturingLogger logger = new();
		const string Wrong = "definitely-not-the-password-1234";

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(
			() => FtpSession.ConnectAsync(server.Connection(password: Wrong, logger: logger), FtpTestServer.QuietOptions, TestContext.CancellationToken));

		Assert.AreEqual(FtpFailureReason.LoginFailed, failure.Reason);
		Assert.DoesNotContain(Wrong, failure.ToString(), StringComparison.Ordinal);
		Assert.DoesNotContain(server.Fixture.Password, failure.ToString(), StringComparison.Ordinal);
		Assert.IsFalse(logger.Messages.Any(static message => message.Contains("definitely", StringComparison.Ordinal)));
		Assert.IsTrue(server.Fixture.ReadLog().Contains("CMD PASS ***"), "The server's log of the password is masked, as is the fixture's own.");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_closed_port_is_a_failed_connection_not_a_lost_one()
	{
		FtpConnectionOptions options = new()
		{
			Host = FtpServerFixture.Host,
			Port = TestPorts.GetFreeTcpPort(),
			UserName = "u",
			Password = "p",
			Encryption = FtpEncryption.None,
			ConnectTimeout = TimeSpan.FromSeconds(10),
		};

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(
			() => FtpSession.ConnectAsync(options, FtpTestServer.QuietOptions, TestContext.CancellationToken));

		Assert.AreEqual(FtpFailureReason.ConnectionFailed, failure.Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Implicit_TLS_to_a_server_that_does_not_speak_it_is_a_missing_encryption_and_no_credential_is_sent()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();

		FtpConnectionOptions options = new()
		{
			Host = FtpServerFixture.Host,
			Port = server.Port,
			UserName = "u",
			Password = "p",
			Encryption = FtpEncryption.Implicit,
			ConnectTimeout = TimeSpan.FromSeconds(10),
		};

		Exception? ended = null;

		try
		{
			_ = await FtpSession.ConnectAsync(options, FtpTestServer.QuietOptions, TestContext.CancellationToken);
		}
		catch (Exception ex)
		{
			ended = ex;
		}

		Assert.IsNotNull(ended, "The connect to a server that does not speak TLS did not fail.");
		FtpOperationException failure = Assert.IsInstanceOfType<FtpOperationException>(ended, ended.ToString());

		Assert.AreEqual(FtpFailureReason.EncryptionNotAvailable, failure.Reason, failure.ToString());
		Assert.IsFalse(server.Commands.Any(static line => line.StartsWith("USER", StringComparison.Ordinal) || line.StartsWith("PASS", StringComparison.Ordinal)), "A credential was sent to a server that does not speak TLS.");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_never_greets_ends_the_connect_at_the_timeout()
	{
		await using SilentTcpServer silent = new();

		FtpConnectionOptions options = new()
		{
			Host = FtpServerFixture.Host,
			Port = silent.Port,
			UserName = "u",
			Password = "p",
			Encryption = FtpEncryption.None,
			ConnectTimeout = TimeSpan.FromSeconds(1.5),
		};

		System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();

		// Not Assert.ThrowsAsync: when this test fails, the exception that was thrown instead has to be in the message.
		Exception? ended = null;

		try
		{
			_ = await FtpSession.ConnectAsync(options, FtpTestServer.QuietOptions, TestContext.CancellationToken);
		}
		catch (Exception ex)
		{
			ended = ex;
		}

		Assert.IsNotNull(ended, "The connect to a server that never greets did not fail.");
		FtpOperationException failure = Assert.IsInstanceOfType<FtpOperationException>(ended, ended.ToString());

		Assert.AreEqual(FtpFailureReason.OperationTimedOut, failure.Reason, failure.ToString());
		Assert.IsLessThan(20_000L, clock.ElapsedMilliseconds);
		Assert.IsTrue(await silent.AllClientsClosedAsync(TimeSpan.FromSeconds(10)), "The connection of a connect that failed must be closed (the call took " + clock.ElapsedMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + " ms).");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_resets_the_connection_before_it_has_said_a_word_is_a_connection_that_could_not_be_made()
	{
		using TcpListener listener = new(IPAddress.Loopback, 0);
		listener.Start();

		Task acceptAndClose = Task.Run(
			async () =>
			{
				try
				{
					while (true)
					{
						// Closed with a reset: the library does not tell an orderly close from a slow server, and waits for its whole time limit for the greeting, but it does see a reset.
						// The zero timeout of Close sends one on every system; a client that is only disposed after a zero linger ends in an orderly close on Windows.
						using TcpClient client = await listener.AcceptTcpClientAsync(TestContext.CancellationToken).ConfigureAwait(false);

						client.Client.Close(0);
					}
				}
				catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
				{
					// The test is over.
				}
			},
			CancellationToken.None);

		FtpConnectionOptions options = new()
		{
			Host = FtpServerFixture.Host,
			Port = ((IPEndPoint)listener.LocalEndpoint).Port,
			UserName = "u",
			Password = "p",
			Encryption = FtpEncryption.None,
			ConnectTimeout = TimeSpan.FromSeconds(10),
		};

		try
		{
			FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => FtpSession.ConnectAsync(options, FtpTestServer.QuietOptions, TestContext.CancellationToken));

			Assert.AreEqual(FtpFailureReason.ConnectionFailed, failure.Reason, failure.ToString());
		}
		finally
		{
			listener.Stop();
			await acceptAndClose;
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Canceling_the_connect_ends_it_at_once_and_closes_the_connection()
	{
		await using SilentTcpServer silent = new();

		FtpConnectionOptions options = new()
		{
			Host = FtpServerFixture.Host,
			Port = silent.Port,
			UserName = "u",
			Password = "p",
			Encryption = FtpEncryption.None,
			ConnectTimeout = TimeSpan.FromSeconds(60),
		};

		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		Task<FtpSession> connecting = FtpSession.ConnectAsync(options, FtpTestServer.QuietOptions, cancel.Token);

		Assert.IsTrue(await silent.WaitForAcceptedAsync(1, TimeSpan.FromSeconds(10)));

		await cancel.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(() => connecting);
		Assert.IsTrue(await silent.AllClientsClosedAsync(TimeSpan.FromSeconds(10)));
	}

	private static int IndexOf(IReadOnlyList<string> log, string prefix)
	{
		for (int i = 0; i < log.Count; i++)
		{
			if (log[i].StartsWith(prefix, StringComparison.Ordinal))
				return i;
		}

		return -1;
	}
}
