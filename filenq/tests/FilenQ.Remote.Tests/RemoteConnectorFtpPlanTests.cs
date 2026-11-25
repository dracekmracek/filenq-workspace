// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Sockets;
using FilenQ.Connections.HostKeys;
using FilenQ.Ftp;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Secrets;
using FilenQ.TestSupport;

namespace FilenQ.Remote.Tests;

/// <summary>What the connector makes of an FTP endpoint before anything is connected: the plan, what is refused as an invalid login, the words for the failures of the FTP library, and the file with the certificate of an authority.</summary>
[TestClass]
public sealed class RemoteConnectorFtpPlanTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	private static readonly string Pin = FtpCertificateFingerprint.Compute(new byte[] { 1, 2, 3, 4 });

	private static (HostProfile Profile, FtpEndpoint Endpoint) Make(Func<FtpProfileContext, FtpEndpoint>? customize = null, int port = 21)
		=> FtpTestProfiles.MakeFor(port, customize: customize);

	private static int UnusedPort()
	{
		using TcpListener listener = new(IPAddress.Loopback, 0);
		listener.Start();

		return ((IPEndPoint)listener.LocalEndpoint).Port;
	}

	// ---- The plan ----

	public static IEnumerable<(FtpSecurity Security, FtpEncryption Encryption)> Protections { get; } =
	[
		(FtpSecurity.ExplicitTls, FtpEncryption.Explicit),
		(FtpSecurity.ImplicitTls, FtpEncryption.Implicit),
		(FtpSecurity.None, FtpEncryption.None),
	];

	[TestMethod]
	public void Every_protection_of_an_endpoint_is_decided_here_so_that_a_new_one_is_noticed()
		=> CollectionAssert.AreEquivalent(Enum.GetValues<FtpSecurity>(), Protections.Select(static pair => pair.Security).ToList(), "a new way to protect a connection needs a decision here and in the connector");

	[TestMethod]
	[DynamicData(nameof(Protections))]
	public void The_protection_of_an_endpoint_becomes_the_encryption_of_the_connection(FtpSecurity security, FtpEncryption encryption)
	{
		(HostProfile profile, FtpEndpoint endpoint) = Make(context => context.Base with { Security = security, CertificatePin = null });

		Assert.AreEqual(encryption, RemoteConnector.CreateFtpPlan(profile, endpoint, withStartFolder: false).Encryption);
	}

	[TestMethod]
	public void A_protection_that_this_version_does_not_know_is_an_invalid_login_and_not_a_plain_one()
	{
		(HostProfile profile, FtpEndpoint endpoint) = Make(context => context.Base with { Security = (FtpSecurity)99 });

		RemoteConnectionException failure = Assert.Throws<RemoteConnectionException>(() => RemoteConnector.CreateFtpPlan(profile, endpoint, withStartFolder: false));

		Assert.AreEqual(RemoteConnectionFailure.InvalidProfile, failure.Reason);
		Assert.AreEqual(new HostEndpoint(FtpServerFixture.Host, 21), failure.Endpoint);
	}

	[TestMethod]
	public void An_endpoint_that_is_not_the_profiles_is_refused()
	{
		(HostProfile profile, _) = Make();
		(_, FtpEndpoint stranger) = Make();

		RemoteConnectionException failure = Assert.Throws<RemoteConnectionException>(() => RemoteConnector.CreateFtpPlan(profile, stranger, withStartFolder: false));

		Assert.AreEqual(RemoteConnectionFailure.InvalidProfile, failure.Reason);
	}

	[TestMethod]
	public void The_address_is_the_one_of_the_endpoint_and_otherwise_the_one_of_the_profile()
	{
		(HostProfile profile, FtpEndpoint endpoint) = Make(context => context.Base with { Host = null, Port = 2121 });

		RemoteConnector.FtpPlan plan = RemoteConnector.CreateFtpPlan(profile with { Address = "Files.Example.Test" }, endpoint, withStartFolder: false);

		Assert.AreEqual(new HostEndpoint("files.example.test", 2121), plan.Address);
	}

	[TestMethod]
	[DataRow("files.example.test", 0)]
	[DataRow("files.example.test", 65536)]
	[DataRow("", 21)]
	[DataRow("not a host", 21)]
	public void An_address_or_a_port_that_is_not_valid_is_an_invalid_login(string host, int port)
	{
		(HostProfile profile, FtpEndpoint endpoint) = Make(context => context.Base with { Host = host, Port = port });

		RemoteConnectionException failure = Assert.Throws<RemoteConnectionException>(() => RemoteConnector.CreateFtpPlan(profile, endpoint, withStartFolder: false));

		Assert.AreEqual(RemoteConnectionFailure.InvalidProfile, failure.Reason);
	}

	[TestMethod]
	public void A_pin_that_is_not_a_fingerprint_is_an_invalid_login_and_so_is_a_pin_without_encryption()
	{
		(HostProfile badProfile, FtpEndpoint bad) = Make(context => context.Base with { CertificatePin = "SHA256:short" });
		(HostProfile plainProfile, FtpEndpoint plain) = Make(context => context.Base with { CertificatePin = Pin, Security = FtpSecurity.None });

		Assert.AreEqual(RemoteConnectionFailure.InvalidProfile, Assert.Throws<RemoteConnectionException>(() => RemoteConnector.CreateFtpPlan(badProfile, bad, withStartFolder: false)).Reason);
		Assert.AreEqual(RemoteConnectionFailure.InvalidProfile, Assert.Throws<RemoteConnectionException>(() => RemoteConnector.CreateFtpPlan(plainProfile, plain, withStartFolder: false)).Reason);
	}

	[TestMethod]
	public void What_is_blank_is_not_given_and_the_pin_is_trimmed()
	{
		(HostProfile blankProfile, FtpEndpoint blank) = Make(context => context.Base with { UserName = "  ", ServerName = " ", RootCertificatePath = " ", CertificatePin = " ", DefaultRemoteFolder = " ", Password = default });
		(HostProfile givenProfile, FtpEndpoint given) = Make(context => context.Base with { ServerName = " ftp.example.test ", CertificatePin = " " + Pin + " ", RootCertificatePath = "~/authority.pem", DefaultRemoteFolder = "/pub" });

		RemoteConnector.FtpPlan none = RemoteConnector.CreateFtpPlan(blankProfile, blank, withStartFolder: true);
		RemoteConnector.FtpPlan all = RemoteConnector.CreateFtpPlan(givenProfile, given, withStartFolder: true);

		Assert.IsNull(none.UserName);
		Assert.IsNull(none.ServerName);
		Assert.IsNull(none.RootCertificatePath);
		Assert.IsNull(none.CertificatePin);
		Assert.IsNull(none.StartFolder);
		Assert.IsNull(none.Password);
		Assert.AreEqual("tester", all.UserName);
		Assert.AreEqual("ftp.example.test", all.ServerName);
		Assert.AreEqual(Pin, all.CertificatePin);
		Assert.AreEqual("~/authority.pem", all.RootCertificatePath);
		Assert.AreEqual("/pub", all.StartFolder);
	}

	[TestMethod]
	public void The_folder_of_the_login_is_only_a_start_folder_when_one_is_wanted()
	{
		(HostProfile profile, FtpEndpoint endpoint) = Make(context => context.Base with { DefaultRemoteFolder = "/pub" });

		Assert.AreEqual("/pub", RemoteConnector.CreateFtpPlan(profile, endpoint, withStartFolder: true).StartFolder);
		Assert.IsNull(RemoteConnector.CreateFtpPlan(profile, endpoint, withStartFolder: false).StartFolder, "a shared session is navigated by its caller");
	}

	[TestMethod]
	public void The_saved_password_is_a_reference_and_an_empty_reference_is_none()
	{
		(HostProfile savedProfile, FtpEndpoint saved) = Make(context => context.Base with { Password = context.Secret(SecretPurpose.Password) });
		(HostProfile emptyProfile, FtpEndpoint empty) = Make(context => context.Base with { Password = default(SecretRef) });

		Assert.AreEqual(saved.Password, RemoteConnector.CreateFtpPlan(savedProfile, saved, withStartFolder: false).Password);
		Assert.IsNull(RemoteConnector.CreateFtpPlan(emptyProfile, empty, withStartFolder: false).Password);
	}

	// ---- The words for what the FTP library says ----

	public static IEnumerable<(FtpFailureReason Reason, RemoteConnectionFailure Expected)> Failures { get; } =
	[
		(FtpFailureReason.NotFound, RemoteConnectionFailure.ConnectionFailed),
		(FtpFailureReason.PermissionDenied, RemoteConnectionFailure.ConnectionFailed),
		(FtpFailureReason.AlreadyExists, RemoteConnectionFailure.ConnectionFailed),
		(FtpFailureReason.NotAFile, RemoteConnectionFailure.ConnectionFailed),
		(FtpFailureReason.NotADirectory, RemoteConnectionFailure.ConnectionFailed),
		(FtpFailureReason.ConnectionLost, RemoteConnectionFailure.ConnectionFailed),
		(FtpFailureReason.OperationTimedOut, RemoteConnectionFailure.ConnectTimeout),
		(FtpFailureReason.Conflict, RemoteConnectionFailure.ConnectionFailed),
		(FtpFailureReason.Unsupported, RemoteConnectionFailure.ConnectionFailed),
		(FtpFailureReason.EncryptionNotAvailable, RemoteConnectionFailure.EncryptionNotAvailable),
		(FtpFailureReason.CertificateNotTrusted, RemoteConnectionFailure.ConnectionFailed),
		(FtpFailureReason.LoginFailed, RemoteConnectionFailure.AuthenticationFailed),
		(FtpFailureReason.ServiceUnavailable, RemoteConnectionFailure.ConnectionFailed),
		(FtpFailureReason.ConnectionFailed, RemoteConnectionFailure.ConnectionFailed),
		(FtpFailureReason.FolderTooLarge, RemoteConnectionFailure.ConnectionFailed),
		(FtpFailureReason.InsufficientStorage, RemoteConnectionFailure.ConnectionFailed),
		(FtpFailureReason.Failure, RemoteConnectionFailure.ConnectionFailed),
	];

	[TestMethod]
	public void Every_failure_of_the_FTP_library_is_decided_here_so_that_a_new_one_is_noticed()
		=> CollectionAssert.AreEquivalent(Enum.GetValues<FtpFailureReason>(), Failures.Select(static pair => pair.Reason).ToList(), "a new reason of the FTP library needs a decision here and in the connector");

	[TestMethod]
	[DynamicData(nameof(Failures))]
	public void A_failure_of_the_FTP_library_ends_the_connection_for_the_reason_that_fits(FtpFailureReason reason, RemoteConnectionFailure expected)
	{
		HostEndpoint endpoint = new("files.example.test", 21);
		FtpOperationException original = new(reason, "Library words.", replyCode: 530, serverMessage: "The server's own secret words.");

		RemoteConnectionException mapped = RemoteConnector.Map(original, endpoint);

		Assert.AreEqual(expected, mapped.Reason);
		Assert.AreEqual(endpoint, mapped.Endpoint);
		Assert.AreSame(original, mapped.InnerException, "what the server said is kept for the log");
		Assert.DoesNotContain("secret words", mapped.Message, StringComparison.Ordinal, "and is not in the words that are shown");
		Assert.DoesNotContain("Library words", mapped.Message, StringComparison.Ordinal);
		Assert.Contains("files.example.test", mapped.Message, StringComparison.Ordinal);
		Assert.IsNull(mapped.CertificateVerdict);
		Assert.IsNull(mapped.HostKeyVerdict);
	}

	[TestMethod]
	public void A_server_that_is_busy_is_told_as_one_that_is_not_available_at_the_moment()
		=> Assert.Contains("not available at the moment", RemoteConnector.Map(new FtpOperationException(FtpFailureReason.ServiceUnavailable, "Busy.", replyCode: 421), new HostEndpoint("files.example.test", 21)).Message, StringComparison.Ordinal);

	// ---- The file with the certificate of the authority ----

	/// <summary>The PEM with blank lines behind it, so that the file is exactly <paramref name="length"/> bytes long and still holds the same certificate.</summary>
	private static string PaddedTo(string pem, long length)
	{
		string content = pem.TrimEnd();

		return content + new string('\n', checked((int)(length - content.Length)));
	}

	private static async Task<RemoteConnectionFailure?> ConnectWithAuthorityFileAsync(Harness harness, string path, int port, CancellationToken token)
	{
		(HostProfile profile, FtpEndpoint endpoint) = FtpTestProfiles.MakeFor(port, customize: context => context.Base with { RootCertificatePath = path, Password = context.Secret(SecretPurpose.Password) });
		await harness.Secrets.SetAsync(endpoint.Password!.Value, "never-sent-password-3e7a", token);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectFtpAsync(profile, endpoint, cancellationToken: token));

		Assert.DoesNotContain(path, failure.Message, StringComparison.Ordinal, "the path of the person's file is not in the words that are shown");
		Assert.DoesNotContain("never-sent-password", harness.Logger.All, StringComparison.Ordinal);

		return failure.Reason;
	}

	[TestMethod]
	public async Task A_file_with_the_certificate_of_the_authority_that_cannot_be_used_is_an_invalid_login_and_nothing_is_connected()
	{
		using TempDirectory directory = new("authority-files");
		using TestPki pki = TestPki.Create("Test Authority", "files.test.local");
		int port = UnusedPort();
		Harness harness = new();

		string empty = directory.Combine("empty.pem");
		File.WriteAllText(empty, string.Empty);
		string garbage = directory.Combine("garbage.pem");
		File.WriteAllText(garbage, "-----BEGIN CERTIFICATE-----\nnot a certificate at all\n-----END CERTIFICATE-----\n");
		string text = directory.Combine("text.pem");
		File.WriteAllText(text, "this is a note and not a certificate");
		string many = directory.Combine("many.pem");
		File.WriteAllText(many, string.Concat(Enumerable.Repeat(pki.RootCertificatePem + "\n", RemoteConnector.MaxRootCertificates + 1)));
		string huge = directory.Combine("huge.pem");
		File.WriteAllText(huge, PaddedTo(pki.RootCertificatePem, RemoteConnector.MaxRootCertificateFileBytes + 1));
		string folder = directory.Combine("a-folder");
		Directory.CreateDirectory(folder);

		foreach (string path in new[] { directory.Combine("missing.pem"), empty, garbage, text, many, huge, folder })
			Assert.AreEqual(RemoteConnectionFailure.InvalidProfile, await ConnectWithAuthorityFileAsync(harness, path, port, Token), path);

		Assert.AreEqual(0, harness.Interaction.Questions);
	}

	[TestMethod]
	public async Task A_file_with_the_certificates_of_an_authority_is_used_and_the_connection_goes_on_to_the_server()
	{
		using TempDirectory directory = new("authority-files");
		using TestPki pki = TestPki.Create("Test Authority", "files.test.local");
		string one = directory.Combine("one.pem");
		File.WriteAllText(one, pki.RootCertificatePem);
		string sixteen = directory.Combine("sixteen.pem");
		File.WriteAllText(sixteen, string.Concat(Enumerable.Repeat(pki.RootCertificatePem + "\n", RemoteConnector.MaxRootCertificates)));
		string longest = directory.Combine("longest.pem");
		File.WriteAllText(longest, PaddedTo(pki.RootCertificatePem, RemoteConnector.MaxRootCertificateFileBytes));
		Harness harness = new();

		// Nobody is listening, so a file that was accepted ends in a failed connection, which is how the test sees that it was loaded.
		Assert.AreEqual(RemoteConnectionFailure.ConnectionFailed, await ConnectWithAuthorityFileAsync(harness, one, UnusedPort(), Token));
		Assert.AreEqual(RemoteConnectionFailure.ConnectionFailed, await ConnectWithAuthorityFileAsync(harness, sixteen, UnusedPort(), Token), "as many certificates as a file of an authority may hold");
		Assert.AreEqual(RemoteConnectionFailure.ConnectionFailed, await ConnectWithAuthorityFileAsync(harness, longest, UnusedPort(), Token), "as long as a file of an authority may be");
	}
}
