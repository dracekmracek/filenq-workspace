// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Security.Authentication;
using FluentFTP;

namespace FilenQ.UpstreamCharacterization.Tests;

/// <summary>
/// What the FTP client library that upstream Files uses does on the wire, observed against a synthetic local server.
///
/// Upstream builds every client as <c>new AsyncFtpClient(host, credentials, port)</c> with no further configuration
/// (src/Files.App/Utils/Storage/StorageItems/FtpStorageFolder.cs and FtpStorageFile.cs, method GetFtpClient; the static tests
/// in <see cref="UpstreamFtpSourceTests"/> pin that). These tests build the client the same way and look at the network.
/// The timeouts set below only make a hang fail fast; they have nothing to do with encryption.
///
/// Scope of what this proves: the library as pinned here, driven by this construction, on the platform running the tests.
/// It does not run the Files app. The positive controls exist so that no "rejected" or "encrypted" result is read as proof
/// unless the same setup demonstrably behaves differently when the condition is lifted.
/// </summary>
[TestClass]
public sealed class FtpTlsCharacterizationTests
{
	// Recognizable inside a byte capture. It is not, and never was, a secret.
	private const string DummyPassword = "DUMMY-NOT-A-SECRET-7f3a91";
	private const int Timeout = 60_000;

	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	public void The_pinned_library_defaults_to_no_encryption_but_strict_certificate_validation()
	{
		using AsyncFtpClient client = NewClient(990);

		TestContext.WriteLine($"FluentFTP assembly {typeof(AsyncFtpClient).Assembly.GetName().Version}");
		Assert.AreEqual(FtpEncryptionMode.None, client.Config.EncryptionMode, "the default encryption mode");
		Assert.IsFalse(client.Config.ValidateAnyCertificate, "certificate validation is not switched off by default");
	}

	// The scheme the user types (ftp, ftps, ftpes) never reaches the library: upstream only uses it to pick a default port.
	// So whatever the scheme, the client behaves as configured above, even when the server offers TLS.
	[TestMethod]
	[DataRow(FakeFtpMode.PlainOnly)]
	[DataRow(FakeFtpMode.ExplicitTlsOffered)]
	[Timeout(Timeout)]
	public async Task A_client_built_the_way_Files_builds_it_sends_the_password_in_cleartext_and_never_asks_for_TLS(FakeFtpMode serverMode)
	{
		await using FakeFtpServer server = FakeFtpServer.Start(serverMode);
		using AsyncFtpClient client = NewClient(server.Port);

		await client.Connect(TestContext.CancellationToken);
		await client.Disconnect(TestContext.CancellationToken);
		await server.WaitForSessionEndAsync(TestContext.CancellationToken);

		Assert.IsTrue(server.Commands.Contains($"PASS {DummyPassword}"), $"the server should have read the password as a command; it read: {string.Join(" | ", server.Commands)}");
		Assert.IsFalse(server.Commands.Any(command => command.StartsWith("AUTH", StringComparison.OrdinalIgnoreCase)), "the client must not have asked for TLS");
		Assert.IsTrue(server.WireContains(DummyPassword), "the password must be visible in the raw bytes on the wire, i.e. unencrypted");
	}

	// Once TLS is switched on by the caller, an untrusted certificate is refused and nothing secret is sent.
	[TestMethod]
	[DataRow(FtpEncryptionMode.Explicit, FakeFtpMode.ExplicitTlsOffered)]
	[DataRow(FtpEncryptionMode.Implicit, FakeFtpMode.ImplicitTls)]
	[Timeout(Timeout)]
	public async Task With_TLS_enabled_an_untrusted_certificate_is_rejected_before_any_credential_is_sent(FtpEncryptionMode encryptionMode, FakeFtpMode serverMode)
	{
		await using FakeFtpServer server = FakeFtpServer.Start(serverMode);
		using AsyncFtpClient client = NewClient(server.Port);
		client.Config.EncryptionMode = encryptionMode;

		Exception? failure = null;
		try
		{
			await client.Connect(TestContext.CancellationToken);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			failure = ex;
		}

		Assert.IsNotNull(failure, "Connect() must not succeed against a self-signed certificate nobody trusts");
		Assert.IsTrue(
			HasInChain<AuthenticationException>(failure),
			$"expected a certificate/authentication failure but got {failure.GetType().FullName}: {failure.Message}");

		await server.WaitForSessionEndAsync(TestContext.CancellationToken);
		Assert.IsFalse(
			server.Commands.Any(command => command.StartsWith("USER ", StringComparison.OrdinalIgnoreCase) || command.StartsWith("PASS ", StringComparison.OrdinalIgnoreCase)),
			$"no credentials may be sent before the certificate is accepted; the server read: {string.Join(" | ", server.Commands)}");
		Assert.IsFalse(server.WireContains(DummyPassword), "the password must not appear on the wire at all");
	}

	// Controls for the test above: identical setup, but the caller explicitly accepts the certificate. If this did not connect
	// and send credentials (encrypted), the rejection above could be caused by something other than certificate validation.
	[TestMethod]
	[DataRow(FtpEncryptionMode.Explicit, FakeFtpMode.ExplicitTlsOffered)]
	[DataRow(FtpEncryptionMode.Implicit, FakeFtpMode.ImplicitTls)]
	[Timeout(Timeout)]
	public async Task Positive_control_accepting_the_certificate_connects_and_the_password_is_encrypted_on_the_wire(FtpEncryptionMode encryptionMode, FakeFtpMode serverMode)
	{
		await using FakeFtpServer server = FakeFtpServer.Start(serverMode);
		using AsyncFtpClient client = NewClient(server.Port);
		client.Config.EncryptionMode = encryptionMode;
		client.ValidateCertificate += (_, e) => e.Accept = true; // deliberately unsafe: a control, never a pattern

		await client.Connect(TestContext.CancellationToken);
		await client.Disconnect(TestContext.CancellationToken);
		await server.WaitForSessionEndAsync(TestContext.CancellationToken);

		Assert.IsTrue(server.Commands.Contains($"PASS {DummyPassword}"), $"the server should have decrypted the password; it read: {string.Join(" | ", server.Commands)}");
		Assert.IsFalse(server.WireContains(DummyPassword), "inside TLS the password must not be readable in the raw bytes");
	}

	private static AsyncFtpClient NewClient(int port)
	{
		// The construction upstream uses (FtpStorageFolder.cs GetFtpClient: "return new(host, credentials, port);").
		AsyncFtpClient client = new("127.0.0.1", new NetworkCredential("user", DummyPassword), port);
		client.Config.ConnectTimeout = 15_000;
		client.Config.ReadTimeout = 15_000;
		return client;
	}

	private static bool HasInChain<T>(Exception exception)
		where T : Exception
	{
		for (Exception? current = exception; current is not null; current = current.InnerException)
		{
			if (current is T)
			{
				return true;
			}
		}

		return false;
	}
}
