// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using FilenQ.TestSupport;
using static FilenQ.Ftp.Tests.FtpTestHelpers;

namespace FilenQ.Ftp.Tests;

/// <summary>
/// The check of a server's certificate without a login: it gives the answer that a session would, against a real server and against servers that say what no real one does, and it never sends a
/// user name or a password. The witnesses are the recording of the clear part of the connection and the server's own log of the commands it received (with a control experiment that shows the log
/// would have caught a login).
/// </summary>
[TestClass]
public sealed class FtpCertificateProbeTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	private static bool LoggedIn(FtpServerFixture server)
		=> server.ReadCommands().Any(static command => command.StartsWith("USER", StringComparison.Ordinal) || command.StartsWith("PASS", StringComparison.Ordinal));

	// ---- A certificate that is accepted ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_certificate_that_is_accepted_is_returned_and_nothing_of_a_login_is_sent_with_explicit_TLS()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Explicit, RequireTlsControl = true }));
		await using TcpRecordingProxy proxy = new(server.Fixture.Port);

		FtpCertificateInfo? certificate = await FtpCertificateProbe.CheckAsync(server.Connection(port: proxy.Port), Token);

		Assert.IsNotNull(certificate);
		Assert.AreEqual(server.ServerFingerprint, certificate.FingerprintSha256);
		Assert.Contains("AUTH TLS", proxy.ClientText, StringComparison.Ordinal);
		Assert.DoesNotContain("USER", proxy.ClientText, StringComparison.Ordinal);
		Assert.DoesNotContain(server.Fixture.Password, proxy.ClientText, StringComparison.Ordinal);
		Assert.IsFalse(LoggedIn(server.Fixture), "no login reached the server: " + string.Join("; ", server.Fixture.ReadCommands()));
		Assert.HasCount(1, Received(server.Fixture, "QUIT"), "the connection was ended with a farewell");

		// Control experiment: a session that does log in is seen in the same log.
		await using (await FtpSession.ConnectAsync(server.Connection(), FtpTestServer.QuietOptions, Token))
		{
			Assert.IsTrue(LoggedIn(server.Fixture), "the log shows a login when there is one");
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_certificate_that_is_accepted_is_returned_with_implicit_TLS_as_well()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Implicit }));

		FtpCertificateInfo? certificate = await FtpCertificateProbe.CheckAsync(server.Connection(), Token);

		Assert.IsNotNull(certificate);
		Assert.AreEqual(server.ServerFingerprint, certificate.FingerprintSha256);
		Assert.IsFalse(LoggedIn(server.Fixture), string.Join("; ", server.Fixture.ReadCommands()));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_certificate_that_is_returned_says_who_it_is_for_and_how_long_it_is_valid()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync());

		FtpCertificateInfo certificate = (await FtpCertificateProbe.CheckAsync(server.Connection(), Token))!;

		CollectionAssert.Contains(certificate.Names.ToList(), server.Fixture.CertificateName);
		Assert.IsLessThan(DateTimeOffset.UtcNow, certificate.NotBefore);
		Assert.IsGreaterThan(DateTimeOffset.UtcNow, certificate.NotAfter);
		Assert.IsFalse(string.IsNullOrWhiteSpace(certificate.Subject));
		Assert.IsFalse(string.IsNullOrWhiteSpace(certificate.Issuer));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_pinned_certificate_is_accepted_whatever_the_authority_is()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync());

		FtpCertificateInfo? certificate = await FtpCertificateProbe.CheckAsync(server.Connection(trustAuthority: false, nameTheServer: false, pins: [server.ServerFingerprint]), Token);

		Assert.AreEqual(server.ServerFingerprint, certificate?.FingerprintSha256);
	}

	// ---- A certificate that is not accepted ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_certificate_of_an_unknown_authority_is_refused_with_the_certificate_and_nothing_of_a_login_was_sent()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Explicit }));
		CapturingLogger logger = new();

		FtpCertificateException failure = await Assert.ThrowsAsync<FtpCertificateException>(() => FtpCertificateProbe.CheckAsync(server.Connection(trustAuthority: false, logger: logger), Token));

		Assert.AreEqual(FtpFailureReason.CertificateNotTrusted, failure.Reason);
		Assert.AreEqual(FtpCertificateProblems.UnknownAuthority, failure.Problems);
		Assert.AreEqual(server.ServerFingerprint, failure.Certificate?.FingerprintSha256);
		Assert.IsFalse(LoggedIn(server.Fixture));
		Assert.IsTrue(logger.Messages.Any(message => message.Contains(server.ServerFingerprint, StringComparison.Ordinal) && message.Contains("refused", StringComparison.Ordinal)), string.Join("; ", logger.Messages));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_certificate_that_does_not_name_the_server_is_refused_for_that_reason_alone()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync());

		FtpCertificateException failure = await Assert.ThrowsAsync<FtpCertificateException>(() => FtpCertificateProbe.CheckAsync(server.Connection(nameTheServer: false), Token));

		Assert.AreEqual(FtpCertificateProblems.NameMismatch, failure.Problems);
		Assert.AreEqual(server.ServerFingerprint, failure.Certificate?.FingerprintSha256);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_certificate_is_refused_with_implicit_TLS_in_the_same_way()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Implicit }));

		FtpCertificateException failure = await Assert.ThrowsAsync<FtpCertificateException>(() => FtpCertificateProbe.CheckAsync(server.Connection(trustAuthority: false), Token));

		Assert.AreEqual(FtpCertificateProblems.UnknownAuthority, failure.Problems);
		Assert.IsFalse(LoggedIn(server.Fixture));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task When_only_a_pinned_certificate_is_accepted_another_one_is_refused_even_if_an_authority_signed_it()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync());
		string other = FtpCertificateFingerprint.Compute(new byte[] { 1, 2, 3 });

		FtpCertificateException failure = await Assert.ThrowsAsync<FtpCertificateException>(() => FtpCertificateProbe.CheckAsync(server.Connection(pins: [other], requirePinned: true), Token));

		Assert.AreEqual(FtpCertificateProblems.NotPinned, failure.Problems);
		Assert.AreEqual(server.ServerFingerprint, failure.Certificate?.FingerprintSha256);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_check_and_a_session_decide_alike()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync());

		foreach (bool trust in new[] { true, false })
		{
			FtpConnectionOptions options = server.Connection(trustAuthority: trust);
			Exception? probe = null;
			Exception? session = null;

			try
			{
				await FtpCertificateProbe.CheckAsync(options, Token);
			}
			catch (FtpCertificateException ex)
			{
				probe = ex;
			}

			try
			{
				await using FtpSession opened = await FtpSession.ConnectAsync(options, FtpTestServer.QuietOptions, Token);
			}
			catch (FtpCertificateException ex)
			{
				session = ex;
			}

			Assert.AreEqual(trust, probe is null, "the check with trust: " + trust);
			Assert.AreEqual(trust, session is null, "the session with trust: " + trust);

			if (!trust)
				Assert.AreEqual(((FtpCertificateException)session!).Problems, ((FtpCertificateException)probe!).Problems);
		}
	}

	// ---- No encryption: nothing to check ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Without_encryption_there_is_no_certificate_and_nobody_is_connected()
	{
		int unusedPort = UnusedPort();
		FtpConnectionOptions plain = new() { Host = FtpServerFixture.Host, Port = unusedPort, UserName = "placeholder", Password = string.Empty, Encryption = FtpEncryption.None };

		Assert.IsNull(await FtpCertificateProbe.CheckAsync(plain, Token));

		// Control experiment: with encryption the same address is connected to, and nobody is there.
		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => FtpCertificateProbe.CheckAsync(Placeholder(unusedPort), Token));

		Assert.AreEqual(FtpFailureReason.ConnectionFailed, failure.Reason);
	}

	// ---- A server that does not do what was asked ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_without_encryption_is_refused_as_one_that_does_not_offer_it_and_nothing_of_a_login_was_sent()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Plain }));
		CapturingLogger logger = new();

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => FtpCertificateProbe.CheckAsync(server.Connection(encryption: FtpEncryption.Explicit, logger: logger), Token));

		Assert.AreEqual(FtpFailureReason.EncryptionNotAvailable, failure.Reason);
		Assert.IsNotNull(failure.ReplyCode, "the code that the server refused with");
		Assert.IsFalse(LoggedIn(server.Fixture), string.Join("; ", server.Fixture.ReadCommands()));
		Assert.IsTrue(logger.Messages.Any(static message => message.Contains("does not offer encryption", StringComparison.Ordinal)), string.Join("; ", logger.Messages));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_is_not_there_is_a_failed_connection()
	{
		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => FtpCertificateProbe.CheckAsync(Placeholder(UnusedPort()), Token));

		Assert.AreEqual(FtpFailureReason.ConnectionFailed, failure.Reason);
		Assert.IsNotInstanceOfType<FtpCertificateException>(failure);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_says_nothing_is_a_timeout_and_the_caller_can_cancel_it_earlier()
	{
		await using ScriptedServer silent = new(static async (_, token) => await Task.Delay(Timeout.Infinite, token));
		Stopwatch clock = Stopwatch.StartNew();

		FtpOperationException timeout = await Assert.ThrowsAsync<FtpOperationException>(() => FtpCertificateProbe.CheckAsync(Placeholder(silent.Port, TimeSpan.FromSeconds(1)), Token));

		Assert.AreEqual(FtpFailureReason.OperationTimedOut, timeout.Reason);
		Assert.IsLessThan(TimeSpan.FromSeconds(10), clock.Elapsed);

		// The one connection that the server takes is used up; this one waits in its queue and is as silent.
		using CancellationTokenSource canceling = CancellationTokenSource.CreateLinkedTokenSource(Token);
		Task<FtpCertificateInfo?> running = FtpCertificateProbe.CheckAsync(Placeholder(silent.Port), canceling.Token);
		await Task.Delay(300, Token);
		await canceling.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(() => running);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_has_too_many_users_is_unavailable()
	{
		await using ScriptedServer busy = new(static async (stream, token) => await Say(stream, "421 Too many users, try later.\r\n", token));

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => FtpCertificateProbe.CheckAsync(Placeholder(busy.Port), Token));

		Assert.AreEqual(FtpFailureReason.ServiceUnavailable, failure.Reason);
		Assert.AreEqual(421, failure.ReplyCode);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_greets_with_a_refusal_is_not_taken_for_one_that_is_busy()
	{
		await using ScriptedServer refusing = new(static async (stream, token) => await Say(stream, "554 No service for you.\r\n", token));

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => FtpCertificateProbe.CheckAsync(Placeholder(refusing.Port), Token));

		Assert.AreEqual(FtpFailureReason.ConnectionFailed, failure.Reason);
		Assert.AreEqual(554, failure.ReplyCode);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_greeting_of_several_lines_is_read_to_its_end_before_encryption_is_asked_for()
	{
		await using ScriptedServer server = new(static async (stream, token) =>
		{
			await Say(stream, "220-Welcome\r\n  220 is not the end of this\r\n220-still going\r\n220 ready\r\n", token);

			Assert.AreEqual("AUTH TLS", await ReadLine(stream, token), "the request for encryption comes after the whole greeting");

			await Say(stream, "504 Not today.\r\n", token);
		});

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => FtpCertificateProbe.CheckAsync(Placeholder(server.Port), Token));

		Assert.AreEqual(FtpFailureReason.EncryptionNotAvailable, failure.Reason);
		Assert.AreEqual(504, failure.ReplyCode);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_agrees_to_encrypt_and_then_speaks_in_the_clear_does_not_offer_the_encryption()
	{
		await using ScriptedServer server = new(static async (stream, token) =>
		{
			await Say(stream, "220 ready\r\n", token);
			_ = await ReadLine(stream, token);
			await Say(stream, "234 Go ahead.\r\n", token);
			await Say(stream, "This is not a TLS handshake, though it is long enough for the other side to try one.\r\n", token);
			await Task.Delay(Timeout.Infinite, token);
		});

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => FtpCertificateProbe.CheckAsync(Placeholder(server.Port), Token));

		Assert.AreEqual(FtpFailureReason.EncryptionNotAvailable, failure.Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_agrees_to_encrypt_and_then_says_nothing_is_a_timeout()
	{
		await using ScriptedServer server = new(static async (stream, token) =>
		{
			await Say(stream, "220 ready\r\n", token);
			_ = await ReadLine(stream, token);
			await Say(stream, "234 Go ahead.\r\n", token);
			await Task.Delay(Timeout.Infinite, token);
		});

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => FtpCertificateProbe.CheckAsync(Placeholder(server.Port, TimeSpan.FromSeconds(1)), Token));

		Assert.AreEqual(FtpFailureReason.OperationTimedOut, failure.Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	[DataRow("hello there\r\n", "not a code")]
	[DataRow("22\r\n", "too short")]
	[DataRow("2200 x\r\n", "code of four digits")]
	[DataRow("220?x\r\n", "no separator after the code")]
	[DataRow("999 x\r\n", "a code that no reply has")]
	public async Task A_greeting_that_is_not_the_reply_of_an_FTP_server_is_a_failed_connection(string greeting, string why)
	{
		await using ScriptedServer server = new(async (stream, token) => await Say(stream, greeting, token));

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => FtpCertificateProbe.CheckAsync(Placeholder(server.Port), Token));

		Assert.AreEqual(FtpFailureReason.ConnectionFailed, failure.Reason, why);

		// The message names the port, a number that the system picked, and the greeting "22" is part of it for some ports (65522): the port is taken out first.
		string withoutPort = failure.Message.Replace(server.Port.ToString(CultureInfo.InvariantCulture), string.Empty, StringComparison.Ordinal);
		Assert.DoesNotContain(greeting.Trim(), withoutPort, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_greeting_that_never_ends_is_given_up_on_instead_of_read_for_ever()
	{
		await using ScriptedServer endless = new(static async (stream, token) =>
		{
			await Say(stream, new string('x', 10_000), token);
			await Task.Delay(Timeout.Infinite, token);
		});
		await using ScriptedServer many = new(static async (stream, token) =>
		{
			await Say(stream, string.Concat(Enumerable.Repeat("220-more\r\n", 200)), token);
			await Task.Delay(Timeout.Infinite, token);
		});

		FtpOperationException longLine = await Assert.ThrowsAsync<FtpOperationException>(() => FtpCertificateProbe.CheckAsync(Placeholder(endless.Port), Token));
		FtpOperationException manyLines = await Assert.ThrowsAsync<FtpOperationException>(() => FtpCertificateProbe.CheckAsync(Placeholder(many.Port), Token));

		Assert.AreEqual(FtpFailureReason.ConnectionFailed, longLine.Reason);
		Assert.AreEqual(FtpFailureReason.ConnectionFailed, manyLines.Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_hangs_up_while_greeting_is_a_failed_connection()
	{
		await using ScriptedServer server = new(static (_, _) => Task.CompletedTask);

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => FtpCertificateProbe.CheckAsync(Placeholder(server.Port), Token));

		Assert.AreEqual(FtpFailureReason.ConnectionFailed, failure.Reason);
	}

	// ---- What the caller gives ----

	[TestMethod]
	public async Task Options_that_no_session_would_take_are_refused_before_anything_is_connected()
	{
		await Assert.ThrowsAsync<ArgumentNullException>(() => FtpCertificateProbe.CheckAsync(null!, Token));
		await Assert.ThrowsAsync<ArgumentException>(() => FtpCertificateProbe.CheckAsync(new FtpConnectionOptions { Host = "127.0.0.1", Port = 21, UserName = " ", Password = string.Empty }, Token));
		await Assert.ThrowsAsync<ArgumentException>(() => FtpCertificateProbe.CheckAsync(new FtpConnectionOptions { Host = "127.0.0.1", Port = 21, UserName = "u", Password = string.Empty, RequirePinnedCertificate = true }, Token));
	}

	// ---- Helpers ----

	/// <summary>Options for a server that is not a test server of the fixture: the account is a placeholder, which the check never sends.</summary>
	private static FtpConnectionOptions Placeholder(int port, TimeSpan? connectTimeout = null)
		=> new() { Host = FtpServerFixture.Host, Port = port, UserName = "placeholder", Password = string.Empty, ConnectTimeout = connectTimeout ?? TimeSpan.FromSeconds(15) };

	private static int UnusedPort()
	{
		using TcpListener listener = new(IPAddress.Loopback, 0);
		listener.Start();

		return ((IPEndPoint)listener.LocalEndpoint).Port;
	}

	private static async Task Say(Stream stream, string text, CancellationToken token)
	{
		await stream.WriteAsync(Encoding.ASCII.GetBytes(text), token);
		await stream.FlushAsync(token);
	}

	private static async Task<string> ReadLine(Stream stream, CancellationToken token)
	{
		StringBuilder line = new();
		byte[] one = new byte[1];

		while (await stream.ReadAsync(one, token) is 1 && one[0] is not (byte)'\n')
			line.Append((char)one[0]);

		return line.ToString().TrimEnd('\r');
	}

	/// <summary>A server that is not an FTP server: it accepts one connection and runs the script on it.</summary>
	private sealed class ScriptedServer : IAsyncDisposable
	{
		private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
		private readonly CancellationTokenSource _stop = new();
		private readonly Task _serving;

		public ScriptedServer(Func<NetworkStream, CancellationToken, Task> script)
		{
			_listener.Start();
			Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
			_serving = Serve(script);
		}

		public int Port { get; }

		private async Task Serve(Func<NetworkStream, CancellationToken, Task> script)
		{
			try
			{
				using TcpClient client = await _listener.AcceptTcpClientAsync(_stop.Token);
				await script(client.GetStream(), _stop.Token);
			}
			catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
			{
				// The test ended, or the client went away.
			}
		}

		public async ValueTask DisposeAsync()
		{
			await _stop.CancelAsync();
			_listener.Stop();
			await _serving;
			_stop.Dispose();
		}
	}
}
