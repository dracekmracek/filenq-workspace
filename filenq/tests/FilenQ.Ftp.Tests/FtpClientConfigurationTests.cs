// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using FluentFTP;

namespace FilenQ.Ftp.Tests;

/// <summary>
/// The settings that the session gives the client library, read from the client object. Every one of them is said out loud so that none depends on what the library defaults to. Some can be told by what a
/// session does (the tests of the encryption and of the certificates do), the others cannot on a machine that has only servers of today: the protocols that a server could be made to speak, what the library
/// would write into a log, whether it would connect again by itself. For these the setting itself is the thing to pin.
/// </summary>
[TestClass]
public sealed class FtpClientConfigurationTests
{
	private static readonly string[] s_names = ["ftp.test.local"];

	private static readonly FtpOptions s_options = new()
	{
		OperationTimeout = TimeSpan.FromSeconds(11),
		KeepAliveInterval = TimeSpan.FromSeconds(13),
		BufferSize = 32 * 1024,
	};

	private static AsyncFtpClient Create(FtpEncryption encryption = FtpEncryption.Explicit, FtpOptions? options = null)
		=> FtpSession.CreateClient(
			new FtpConnectionOptions { Host = "ftp.test.local", UserName = "tester", Password = "not-a-secret", Encryption = encryption, ConnectTimeout = TimeSpan.FromSeconds(7) },
			options ?? s_options,
			new FtpCertificateValidator("ftp.test.local", null, null));

	[TestMethod]
	[DataRow(FtpEncryption.Explicit, FtpEncryptionMode.Explicit, true)]
	[DataRow(FtpEncryption.Implicit, FtpEncryptionMode.Implicit, true)]
	[DataRow(FtpEncryption.None, FtpEncryptionMode.None, false)]
	public void The_encryption_that_was_asked_for_is_the_encryption_of_the_control_and_the_data_connections(FtpEncryption asked, FtpEncryptionMode mode, bool dataEncrypted)
	{
		using AsyncFtpClient client = Create(asked);

		Assert.AreEqual(mode, client.Config.EncryptionMode);
		Assert.AreEqual(dataEncrypted, client.Config.DataConnectionEncryption);
		Assert.IsFalse(client.Config.EncryptAuthenticationOnly, "Only the login would be encrypted and the data would go in the clear.");
	}

	[TestMethod]
	public void Only_TLS_1_2_and_later_is_spoken_and_every_certificate_is_left_to_the_validator()
	{
		using AsyncFtpClient client = Create();

		Assert.AreEqual(SslProtocols.Tls12 | SslProtocols.Tls13, client.Config.SslProtocols);
		Assert.IsFalse(client.Config.ValidateAnyCertificate, "The switch of the library that accepts every certificate is on.");
		Assert.AreEqual(0, client.Config.SslSessionLength, "The library would resume a TLS session on another connection.");
	}

	[TestMethod]
	public void The_library_logs_neither_the_password_nor_the_user_nor_the_host()
	{
		using AsyncFtpClient client = Create();

		Assert.IsFalse(client.Config.LogPassword);
		Assert.IsFalse(client.Config.LogUserName);
		Assert.IsFalse(client.Config.LogHost);
	}

	[TestMethod]
	public void The_library_never_connects_again_by_itself_and_never_changes_a_name_on_its_way_to_the_server()
	{
		using AsyncFtpClient client = Create();

		Assert.AreEqual(FtpSelfConnectMode.Never, client.Config.SelfConnectMode);
		Assert.AreEqual(FtpSanitize.Disabled, client.Config.SanitizeMode);
	}

	[TestMethod]
	public void The_limits_of_time_and_the_sizes_of_blocks_are_those_of_the_options()
	{
		using AsyncFtpClient client = Create();

		Assert.AreEqual(7_000, client.Config.ConnectTimeout);
		Assert.AreEqual(7_000, client.Config.DataConnectionConnectTimeout);
		Assert.AreEqual(11_000, client.Config.ReadTimeout);
		Assert.AreEqual(11_000, client.Config.DataConnectionReadTimeout);
		Assert.IsTrue(client.Config.SocketKeepAlive);
		Assert.AreEqual(32 * 1024, client.Config.TransferChunkSize);
		Assert.AreEqual(32 * 1024, client.Config.LocalFileBufferSize);
	}

	[TestMethod]
	public void The_library_sends_noop_during_a_transfer_when_a_keep_alive_interval_is_set_and_never_when_it_is_not()
	{
		using AsyncFtpClient with = Create();
		using AsyncFtpClient without = Create(options: new FtpOptions { KeepAliveInterval = TimeSpan.Zero });

		Assert.IsTrue(with.Config.Noop);
		Assert.AreEqual(13_000, with.Config.NoopInterval);
		Assert.IsFalse(without.Config.Noop);
	}

	[TestMethod]
	public void The_certificate_of_a_data_connection_is_accepted_only_when_it_is_the_one_of_the_control_connection()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("authority");
		using X509Certificate2 root = TestCertificates.PublicPart(authority);
		using X509Certificate2 control = TestCertificates.CreateLeaf(authority, "ftp.test.local", s_names);
		using X509Certificate2 other = TestCertificates.CreateLeaf(authority, "ftp.test.local", s_names);
		FtpCertificateValidator validator = new("ftp.test.local", [root], null);

		FtpSslValidationEventArgs forControl = new() { Certificate = control, IsDataConnection = false };
		FtpSslValidationEventArgs sameForData = new() { Certificate = control, IsDataConnection = true };
		FtpSslValidationEventArgs otherForData = new() { Certificate = other, IsDataConnection = true };

		FtpSession.AcceptCertificate(validator, forControl);
		FtpSession.AcceptCertificate(validator, sameForData);
		FtpSession.AcceptCertificate(validator, otherForData);

		Assert.IsTrue(forControl.Accept, "The certificate of the control connection was refused.");
		Assert.IsTrue(sameForData.Accept, "The same certificate on a data connection was refused.");
		Assert.IsFalse(otherForData.Accept, "Another certificate on a data connection was accepted, though it is valid for the name: the data of a transfer would go to a party that is not the one that was logged in to.");
	}

	[TestMethod]
	public void A_certificate_that_the_validator_refuses_is_refused()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("authority");
		using X509Certificate2 otherAuthority = TestCertificates.CreateAuthority("other");
		using X509Certificate2 otherRoot = TestCertificates.PublicPart(otherAuthority);
		using X509Certificate2 leaf = TestCertificates.CreateLeaf(authority, "ftp.test.local", s_names);
		FtpSslValidationEventArgs args = new() { Certificate = leaf, Accept = true };

		FtpSession.AcceptCertificate(new FtpCertificateValidator("ftp.test.local", [otherRoot], null), args);

		Assert.IsFalse(args.Accept, "A certificate of an authority that is not trusted was accepted because the library had accepted it.");
	}
}
