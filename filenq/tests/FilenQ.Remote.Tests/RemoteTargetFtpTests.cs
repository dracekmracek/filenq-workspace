// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Secrets;
using FilenQ.RemoteFiles;
using FilenQ.TestSupport;

namespace FilenQ.Remote.Tests;

/// <summary>The login that an FTP endpoint of a saved profile is: what is the same login and what is another, so that connections are shared only between logins that were checked the same way.</summary>
[TestClass]
public sealed class RemoteTargetFtpTests
{
	private static readonly string Pin = new('a', 64);

	private static RemoteTarget TargetOf(Func<FtpProfileContext, FtpEndpoint>? customize = null, int port = 21)
	{
		(HostProfile profile, FtpEndpoint endpoint) = FtpTestProfiles.MakeFor(port, customize: customize);

		return RemoteTarget.ForProfile(profile, endpoint);
	}

	/// <summary>The key of a login that is an edit of <paramref name="endpoint"/> in its own profile, so that only the edit can make a difference.</summary>
	private static string KeyOfEdit(HostProfile profile, FtpEndpoint edited)
		=> RemoteTarget.ForProfile(profile with { Endpoints = [edited] }, edited).Key;

	[TestMethod]
	public void A_login_with_an_FTP_endpoint_speaks_FTP_and_is_known_by_its_server()
	{
		(HostProfile profile, FtpEndpoint endpoint) = FtpTestProfiles.MakeFor(2121, customize: context => context.Base with { Host = "Files.Example.Test", Name = "work" });

		RemoteTarget target = RemoteTarget.ForProfile(profile, endpoint);

		Assert.AreEqual(RemoteProtocol.Ftp, target.Protocol);
		Assert.AreEqual(new HostEndpoint("files.example.test", 2121), target.Server);
		Assert.AreEqual($"{TestProfiles.ProfileName} (work)", target.DisplayName);
		Assert.AreSame(profile, target.Profile);
		Assert.AreSame(endpoint, target.ProfileFtpEndpoint);
		Assert.IsNull(target.ProfileEndpoint);
		Assert.IsNull(target.Url);
	}

	[TestMethod]
	public void A_login_without_a_name_of_its_endpoint_is_named_like_its_profile()
	{
		(HostProfile profile, FtpEndpoint endpoint) = FtpTestProfiles.MakeFor(21, customize: context => context.Base with { Name = " " });

		Assert.AreEqual(profile.Name, RemoteTarget.ForProfile(profile, endpoint).DisplayName);
	}

	[TestMethod]
	public void A_login_whose_address_is_not_valid_has_no_server_and_still_has_a_key()
	{
		RemoteTarget badHost = TargetOf(context => context.Base with { Host = "not a host" });
		RemoteTarget badPort = TargetOf(context => context.Base with { Port = 0 });

		Assert.IsNull(badHost.Server);
		Assert.IsNull(badPort.Server);
		Assert.IsFalse(string.IsNullOrEmpty(badHost.Key));
	}

	[TestMethod]
	public void The_same_endpoint_is_the_same_login_and_the_key_holds_no_secret()
	{
		(HostProfile profile, FtpEndpoint endpoint) = FtpTestProfiles.MakeFor(21, customize: context => context.Base with { CertificatePin = Pin });

		RemoteTarget first = RemoteTarget.ForProfile(profile, endpoint);
		RemoteTarget second = RemoteTarget.ForProfile(profile, endpoint);

		Assert.AreEqual(first, second);
		Assert.AreEqual(first.GetHashCode(), second.GetHashCode());
		Assert.IsTrue(first.Equals((object)second));
		Assert.AreEqual(first.Key, second.Key);
		Assert.AreEqual(first.DisplayName, first.ToString());
		Assert.IsFalse(first.Equals(null));
		Assert.IsFalse(first.Equals((object?)"a login"));
	}

	[TestMethod]
	public void What_is_not_about_how_to_connect_is_not_part_of_the_login()
	{
		(HostProfile profile, FtpEndpoint endpoint) = FtpTestProfiles.MakeFor(21);
		string original = KeyOfEdit(profile, endpoint);

		Assert.AreEqual(original, KeyOfEdit(profile, endpoint with { Password = new SecretRef(profile.Id, endpoint.Id, SecretPurpose.Password) }), "saving a password does not make another login");
		Assert.AreEqual(original, KeyOfEdit(profile, endpoint with { DefaultRemoteFolder = "/pub" }), "the folder to start in is not part of the login");
		Assert.AreEqual(original, KeyOfEdit(profile, endpoint with { Name = "renamed" }), "the name of an endpoint is for the person");
	}

	[TestMethod]
	public void Two_endpoints_of_the_same_profile_are_two_logins()
	{
		(HostProfile profile, FtpEndpoint endpoint) = FtpTestProfiles.MakeFor(21);
		FtpEndpoint other = endpoint with { Id = Guid.NewGuid() };
		HostProfile both = profile with { Endpoints = [endpoint, other] };

		Assert.AreNotEqual(RemoteTarget.ForProfile(both, endpoint), RemoteTarget.ForProfile(both, other));
	}

	[TestMethod]
	public void Whatever_makes_a_connection_safe_or_another_one_is_part_of_the_login()
	{
		(HostProfile profile, FtpEndpoint endpoint) = FtpTestProfiles.MakeFor(21);
		string original = KeyOfEdit(profile, endpoint);

		Assert.AreNotEqual(original, KeyOfEdit(profile, endpoint with { UserName = "somebody-else" }), "user name");
		Assert.AreNotEqual(original, KeyOfEdit(profile, endpoint with { Host = "other.example.test" }), "host");
		Assert.AreNotEqual(original, KeyOfEdit(profile, endpoint with { Port = 2121 }), "port");
		Assert.AreNotEqual(original, KeyOfEdit(profile, endpoint with { Security = FtpSecurity.ImplicitTls }), "encryption");
		Assert.AreNotEqual(original, KeyOfEdit(profile, endpoint with { Security = FtpSecurity.None }), "no encryption");
		Assert.AreNotEqual(original, KeyOfEdit(profile, endpoint with { ServerName = "ftp.example.test" }), "name of the server");
		Assert.AreNotEqual(original, KeyOfEdit(profile, endpoint with { RootCertificatePath = "/somewhere/authority.pem" }), "authority");
		Assert.AreNotEqual(original, KeyOfEdit(profile, endpoint with { CertificatePin = Pin }), "pin");
		Assert.AreNotEqual(KeyOfEdit(profile, endpoint with { CertificatePin = Pin }), KeyOfEdit(profile, endpoint with { CertificatePin = new string('b', 64) }), "another pin");
		Assert.AreNotEqual(KeyOfEdit(profile, endpoint with { ServerName = "ftp.example.test" }), KeyOfEdit(profile, endpoint with { ServerName = "ftp.other.test" }), "another name of the server");
		Assert.AreNotEqual(KeyOfEdit(profile, endpoint with { RootCertificatePath = "/a.pem" }), KeyOfEdit(profile, endpoint with { RootCertificatePath = "/b.pem" }), "another authority");
		Assert.AreNotEqual(KeyOfEdit(profile, endpoint with { Security = FtpSecurity.ImplicitTls }), KeyOfEdit(profile, endpoint with { Security = FtpSecurity.None }), "two kinds of protection");
	}

	[TestMethod]
	public void What_is_written_in_another_case_or_with_blanks_around_it_is_the_same_login()
	{
		(HostProfile profile, FtpEndpoint endpoint) = FtpTestProfiles.MakeFor(21, customize: context => context.Base with { Host = "Files.Example.Test", ServerName = "FTP.Example.Test", CertificatePin = Pin, RootCertificatePath = "/a.pem" });
		string original = KeyOfEdit(profile, endpoint);

		Assert.AreEqual(original, KeyOfEdit(profile, endpoint with { Host = " files.example.test " }));
		Assert.AreEqual(original, KeyOfEdit(profile, endpoint with { ServerName = " ftp.example.test" }));
		Assert.AreEqual(original, KeyOfEdit(profile, endpoint with { CertificatePin = " " + Pin + " " }));
		Assert.AreEqual(original, KeyOfEdit(profile, endpoint with { RootCertificatePath = " /a.pem " }));
	}

	[TestMethod]
	public void The_address_of_the_profile_is_the_address_of_an_endpoint_without_one()
	{
		(HostProfile profile, FtpEndpoint endpoint) = FtpTestProfiles.MakeFor(21, customize: context => context.Base with { Host = null });

		Assert.AreEqual(new HostEndpoint(FtpServerFixture.Host, 21), RemoteTarget.ForProfile(profile, endpoint).Server);
		Assert.AreNotEqual(RemoteTarget.ForProfile(profile, endpoint).Key, RemoteTarget.ForProfile(profile with { Address = "elsewhere.example.test" }, endpoint).Key, "a profile that was edited to point somewhere else is another login");
	}

	[TestMethod]
	public void An_FTP_login_and_an_SSH_login_of_the_same_server_are_never_the_same()
	{
		(HostProfile profile, FtpEndpoint endpoint) = FtpTestProfiles.MakeFor(22, FtpSecurity.None);
		SshEndpoint ssh = new() { Id = Guid.NewGuid(), Name = endpoint.Name, Host = endpoint.Host, Port = endpoint.Port, UserName = endpoint.UserName };
		HostProfile both = profile with { Endpoints = [endpoint, ssh] };

		RemoteTarget ftpTarget = RemoteTarget.ForProfile(both, endpoint);
		RemoteTarget sshTarget = RemoteTarget.ForProfile(both, ssh);

		Assert.AreNotEqual(ftpTarget, sshTarget);
		Assert.AreEqual(RemoteProtocol.Sftp, sshTarget.Protocol);
		Assert.AreEqual(ftpTarget.Server, sshTarget.Server, "the same server by address and port, in the stores of trusted keys and certificates");
	}

	[TestMethod]
	public void An_endpoint_that_is_not_the_profiles_is_refused_and_so_is_nothing()
	{
		(HostProfile profile, _) = FtpTestProfiles.MakeFor(21);
		(_, FtpEndpoint stranger) = FtpTestProfiles.MakeFor(21);

		ArgumentException refused = Assert.Throws<ArgumentException>(() => RemoteTarget.ForProfile(profile, stranger));

		Assert.AreEqual("endpoint", refused.ParamName);
		Assert.Throws<ArgumentNullException>(() => RemoteTarget.ForProfile(null!, stranger));
		Assert.Throws<ArgumentNullException>(() => RemoteTarget.ForProfile(profile, (FtpEndpoint)null!));
	}

	[TestMethod]
	[DataRow(FtpSecurity.ExplicitTls, "ftpes://tester@127.0.0.1:2121")]
	[DataRow(FtpSecurity.ImplicitTls, "ftps://tester@127.0.0.1:2121")]
	[DataRow(FtpSecurity.None, "ftp-insecure://tester@127.0.0.1:2121")]
	public void An_FTP_login_has_the_address_that_names_its_protection(FtpSecurity security, string expected)
	{
		(HostProfile profile, FtpEndpoint endpoint) = FtpTestProfiles.MakeFor(2121, security);

		Assert.AreEqual(expected, RemoteTarget.ForProfile(profile, endpoint).ToServerUrl().ToString());
	}

	[TestMethod]
	public void A_login_that_is_an_address_speaks_the_protocol_of_its_scheme_and_is_known_by_its_server()
	{
		RemoteUrl url = RemoteUrl.Parse("ftps://Alice@Files.Example:2121/pub/x");

		RemoteTarget target = RemoteTarget.ForUrl(url);

		Assert.AreEqual(RemoteProtocol.Ftp, target.Protocol);
		Assert.AreEqual(new HostEndpoint("files.example", 2121), target.Server);
		Assert.AreEqual("ftps://Alice@files.example:2121", target.DisplayName, "the place is not part of the login");
		Assert.AreEqual(url, target.Url);
		Assert.IsNull(target.Profile);
		Assert.IsNull(target.ProfileFtpEndpoint);
		Assert.IsNull(target.ProfileEndpoint);
		Assert.AreEqual("ftps://Alice@files.example:2121", target.ToServerUrl().ToString());
		Assert.AreEqual(RemoteProtocol.Sftp, RemoteTarget.ForUrl(RemoteUrl.Parse("sftp://alice@files.example")).Protocol);
	}

	[TestMethod]
	public void The_same_address_is_the_same_login_whatever_the_folder_and_the_way_the_scheme_is_written()
	{
		RemoteTarget explicitTls = RemoteTarget.ForUrl(RemoteUrl.Parse("ftpes://alice@files.example/a"));

		Assert.AreEqual(explicitTls, RemoteTarget.ForUrl(RemoteUrl.Parse("ftp://alice@FILES.example:21/b")));
		Assert.AreEqual(explicitTls.Key, RemoteTarget.ForUrl(RemoteUrl.Parse("FTPES://alice@files.example")).Key);
		Assert.AreEqual(explicitTls.GetHashCode(), RemoteTarget.ForUrl(RemoteUrl.Parse("ftp://alice@files.example")).GetHashCode());
	}

	[TestMethod]
	public void The_same_server_with_another_scheme_another_user_or_another_port_is_another_login()
	{
		string key = RemoteTarget.ForUrl(RemoteUrl.Parse("ftpes://alice@files.example")).Key;

		Assert.AreNotEqual(key, RemoteTarget.ForUrl(RemoteUrl.Parse("ftps://alice@files.example:21")).Key, "another protection");
		Assert.AreNotEqual(key, RemoteTarget.ForUrl(RemoteUrl.Parse("ftp-insecure://alice@files.example")).Key, "no protection");
		Assert.AreNotEqual(key, RemoteTarget.ForUrl(RemoteUrl.Parse("sftp://alice@files.example:21")).Key, "another protocol");
		Assert.AreNotEqual(key, RemoteTarget.ForUrl(RemoteUrl.Parse("ftpes://bob@files.example")).Key, "another user");
		Assert.AreNotEqual(key, RemoteTarget.ForUrl(RemoteUrl.Parse("ftpes://Alice@files.example")).Key, "user names are case sensitive");
		Assert.AreNotEqual(key, RemoteTarget.ForUrl(RemoteUrl.Parse("ftpes://files.example")).Key, "no user");
		Assert.AreNotEqual(key, RemoteTarget.ForUrl(RemoteUrl.Parse("ftpes://alice@files.example:2121")).Key, "another port");
		Assert.AreNotEqual(key, RemoteTarget.ForUrl(RemoteUrl.Parse("ftpes://alice@other.example")).Key, "another server");
	}

	[TestMethod]
	public void An_address_is_never_the_login_of_a_saved_endpoint()
	{
		(HostProfile profile, FtpEndpoint endpoint) = FtpTestProfiles.MakeFor(21);
		RemoteTarget saved = RemoteTarget.ForProfile(profile, endpoint);
		RemoteTarget typed = RemoteTarget.ForUrl(saved.ToServerUrl());

		Assert.AreNotEqual(saved, typed, "a saved login brings its own pin, authority and password; the address brings none of them");
	}
}
