// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.Ftp;

namespace FilenQ.Remote.Tests;

/// <summary>What the connector makes of an address before anything is connected: the encryption that the scheme asks for, the folder, and what an address never gets. Pure logic: no server, no clock.</summary>
[TestClass]
public sealed class RemoteConnectorFtpUrlPlanTests
{
	public static IEnumerable<(RemoteUrlScheme Scheme, FtpEncryption Encryption)> Protections { get; } =
	[
		(RemoteUrlScheme.FtpExplicit, FtpEncryption.Explicit),
		(RemoteUrlScheme.FtpImplicit, FtpEncryption.Implicit),
	];

	[TestMethod]
	[DynamicData(nameof(Protections))]
	public void The_scheme_of_an_address_becomes_the_encryption_of_the_connection(RemoteUrlScheme scheme, FtpEncryption encryption)
	{
		RemoteUrl url = RemoteUrl.Create(scheme, "Files.Example", 2121, "alice", "/pub/x");

		RemoteConnector.FtpPlan plan = RemoteConnector.CreateFtpPlan(url, withStartFolder: true);

		Assert.AreEqual(encryption, plan.Encryption);
		Assert.AreEqual(new HostEndpoint("files.example", 2121), plan.Address);
		Assert.AreEqual("alice", plan.UserName);
		Assert.AreEqual("/pub/x", plan.StartFolder);
		Assert.IsNull(plan.ProfileName, "an address that was typed belongs to no profile");
		Assert.IsNull(plan.Password, "an address never holds a password");
		Assert.IsNull(plan.ServerName, "an address names no other name for the server than itself");
		Assert.IsNull(plan.RootCertificatePath, "an address carries no authority of its own");
		Assert.IsNull(plan.CertificatePin, "an address pins nothing: the person decides about the certificate that is shown");
	}

	[TestMethod]
	public void Every_scheme_of_an_ftp_address_is_decided_here_so_that_a_new_one_is_noticed()
	{
		List<RemoteUrlScheme> decided = [RemoteUrlScheme.Sftp, RemoteUrlScheme.FtpPlain, .. Protections.Select(static pair => pair.Scheme)];

		CollectionAssert.AreEquivalent(Enum.GetValues<RemoteUrlScheme>(), decided, "a new scheme needs a decision here and in the connector");
	}

	[TestMethod]
	public void The_start_folder_is_asked_for_only_when_the_connection_is_for_showing_it()
	{
		RemoteUrl url = RemoteUrl.Parse("ftpes://alice@files.example/pub");

		Assert.AreEqual("/pub", RemoteConnector.CreateFtpPlan(url, withStartFolder: true).StartFolder);
		Assert.IsNull(RemoteConnector.CreateFtpPlan(url, withStartFolder: false).StartFolder, "a session that serves a transfer does not go anywhere");
		Assert.IsNull(RemoteConnector.CreateFtpPlan(RemoteUrl.Parse("ftpes://alice@files.example"), withStartFolder: true).StartFolder, "an address without a folder means the folder the server starts in");
		Assert.AreEqual("/", RemoteConnector.CreateFtpPlan(RemoteUrl.Parse("ftpes://alice@files.example/"), withStartFolder: true).StartFolder);
	}

	[TestMethod]
	public void An_address_without_a_user_leaves_the_asking_to_the_person()
	{
		RemoteConnector.FtpPlan plan = RemoteConnector.CreateFtpPlan(RemoteUrl.Parse("ftps://files.example"), withStartFolder: true);

		Assert.IsNull(plan.UserName);
		Assert.AreEqual(new HostEndpoint("files.example", 990), plan.Address);
		Assert.AreEqual(FtpEncryption.Implicit, plan.Encryption);
	}

	[TestMethod]
	public void An_address_that_asks_for_no_encryption_is_an_invalid_login_that_says_what_to_use()
	{
		RemoteUrl url = RemoteUrl.Parse("ftp-insecure://alice@files.example:2121/pub");

		RemoteConnectionException failure = Assert.Throws<RemoteConnectionException>(() => RemoteConnector.CreateFtpPlan(url, withStartFolder: true));

		Assert.AreEqual(RemoteConnectionFailure.InvalidProfile, failure.Reason);
		Assert.AreEqual(new HostEndpoint("files.example", 2121), failure.Endpoint);
		Assert.Contains("ftpes://", failure.Message, StringComparison.Ordinal);
		Assert.Contains("ftps://", failure.Message, StringComparison.Ordinal);
		Assert.DoesNotContain("alice", failure.Message, StringComparison.Ordinal, "a user name is nobody's business but the person's");
		Assert.DoesNotContain("/pub", failure.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void An_address_of_the_other_protocol_is_refused_whichever_way_it_is_asked()
	{
		RemoteUrl sftp = RemoteUrl.CreateSftp("files.example", 22, "alice", "/pub");
		RemoteUrl ftp = RemoteUrl.Parse("ftpes://alice@files.example/pub");

		Assert.AreEqual("url", Assert.Throws<ArgumentException>(() => RemoteConnector.CreateFtpPlan(sftp, withStartFolder: true)).ParamName);
		Assert.AreEqual("url", Assert.Throws<ArgumentException>(() => RemoteConnector.CreatePlan(ftp, withStartFolder: true)).ParamName);
	}

	[TestMethod]
	public void An_sftp_address_still_makes_the_plan_of_an_ssh_login_with_a_password()
	{
		RemoteConnector.Plan plan = RemoteConnector.CreatePlan(RemoteUrl.Parse("sftp://alice@files.example:2222/pub"), withStartFolder: true);

		Assert.AreEqual(new HostEndpoint("files.example", 2222), plan.Address);
		Assert.AreEqual("alice", plan.UserName);
		Assert.AreEqual("/pub", plan.StartFolder);
		Assert.IsNull(RemoteConnector.CreatePlan(RemoteUrl.Parse("sftp://alice@files.example/pub"), withStartFolder: false).StartFolder);
	}
}
