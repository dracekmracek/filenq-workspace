// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using FilenQ.TestSupport;
using Renci.SshNet;

namespace FilenQ.Connections.Tests;

/// <summary>
/// What can be tested of password login with the unprivileged OpenSSH server, which has no way to check a password. A password that is right, the exact bytes that
/// reach the server, a slow server and the like are in <see cref="SshPasswordLoginTests"/>, against a server that does check it; these tests cover the parts around it:
/// when the password is requested, what happens when none is given, how a refusal is reported, and that the password never reaches a log.
/// </summary>
[TestClass]
public sealed class SshPasswordAuthenticationTests
{
	private const string SecretPassword = "correct horse battery staple 7fa3c1";

	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task No_password_fails_before_anything_is_sent_to_the_server()
	{
		await using SilentTcpServer silent = new();
		int asked = 0;

		SshConnectionOptions options = Make("127.0.0.1", silent.Port, new InMemoryHostKeyStore(), _ =>
		{
			asked++;
			return ValueTask.FromResult<string?>(null);
		});

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(() => ConnectAsync(options, TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.AuthenticationFailed, failure.Reason);
		Assert.AreEqual(1, asked, "the password is asked for exactly once");

		await Task.Delay(200, TestContext.CancellationToken);
		Assert.AreEqual(0, silent.AcceptedConnections, "no connection may be opened when there is nothing to authenticate with");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_does_not_take_passwords_is_reported_as_an_authentication_failure_and_the_password_is_not_logged()
	{
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync());
		InMemoryHostKeyStore store = new();
		await TunnelTestHelpers.TrustAsync(store, sshd, TestContext.CancellationToken);
		CapturingLogger logger = new();

		SshConnectionOptions options = Make("127.0.0.1", sshd.Port, store, _ => ValueTask.FromResult<string?>(SecretPassword), sshd.UserName, logger);

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(() => ConnectAsync(options, TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.AuthenticationFailed, failure.Reason);
		Assert.IsNotInstanceOfType<SshHostKeyVerificationException>(failure);
		Assert.DoesNotContain(SecretPassword, failure.ToString(), StringComparison.Ordinal);
		Assert.DoesNotContain(SecretPassword, string.Join('\n', logger.Messages), StringComparison.Ordinal);
		Assert.DoesNotContain("Accepted password", sshd.Log, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_untrusted_server_never_receives_the_password()
	{
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync());
		int asked = 0;

		// The provider runs before the connection, because SSH.NET takes the password when the authentication method is created; the host key
		// check happens during the handshake, before the credential is used. What matters is that an untrusted server never receives it.
		SshConnectionOptions options = Make("127.0.0.1", sshd.Port, new InMemoryHostKeyStore(), _ =>
		{
			asked++;
			return ValueTask.FromResult<string?>(SecretPassword);
		}, sshd.UserName);

		await Assert.ThrowsAsync<SshHostKeyVerificationException>(() => ConnectAsync(options, TestContext.CancellationToken));

		Assert.AreEqual(1, asked);
		await TunnelTestHelpers.AssertNoAuthenticationAttemptAsync(sshd);
	}

	[TestMethod]
	public void A_password_provider_is_required()
		=> Assert.ThrowsExactly<ArgumentNullException>(() => _ = new PasswordAuthentication(null!));

	private static SshConnectionOptions Make(
		string host,
		int port,
		IHostKeyStore store,
		Func<CancellationToken, ValueTask<string?>> provider,
		string userName = "admin",
		Microsoft.Extensions.Logging.ILogger? logger = null)
	{
		return new SshConnectionOptions
		{
			Host = host,
			Port = port,
			UserName = userName,
			Authentication = new PasswordAuthentication(provider),
			HostKeys = store,
			ConnectTimeout = TimeSpan.FromSeconds(5),
			Logger = logger,
		};
	}

	private static Task<SshConnection<SshClient>> ConnectAsync(SshConnectionOptions options, CancellationToken cancellationToken)
	{
		options.Validate();
		return SshConnector.ConnectAsync(options, static info => new SshClient(info), static _ => { }, cancellationToken);
	}
}
