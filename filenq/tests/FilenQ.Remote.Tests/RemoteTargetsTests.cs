// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.RemoteFiles;

namespace FilenQ.Remote.Tests;

/// <summary>Which saved login an address names. Pure logic: no server, no clock.</summary>
[TestClass]
public sealed class RemoteTargetsTests
{
	/// <summary>An identity that sorts by <paramref name="rank"/>, so that a test can tell an order by identity from any other order.</summary>
	private static Guid Rank(byte rank)
		=> new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, rank);

	private static SshEndpoint Ssh(string? host = "server.example", int port = 22, string? user = "alice", Guid? id = null)
		=> new()
		{
			Id = id ?? Guid.NewGuid(),
			Host = host,
			Port = port,
			UserName = user,
			Authentication = SshAuthMethod.PrivateKey,
			PrivateKeyPath = "~/.ssh/id_ed25519",
		};

	private static FtpEndpoint Ftp(string? host = "server.example", int port = 21, string? user = "alice", FtpSecurity security = FtpSecurity.ExplicitTls, Guid? id = null)
		=> new()
		{
			Id = id ?? Guid.NewGuid(),
			Name = "files",
			Host = host,
			Port = port,
			UserName = user,
			Security = security,
		};

	private static HostProfile Profile(string name, string address = "server.example", params ProfileEndpoint[] endpoints)
		=> ProfileWithId(Guid.NewGuid(), name, address, endpoints);

	private static HostProfile ProfileWithId(Guid id, string name, string address = "server.example", params ProfileEndpoint[] endpoints)
		=> new()
		{
			Id = id,
			Name = name,
			Address = address,
			Endpoints = [.. endpoints],
		};

	private static void AssertResolvesTo(RemoteTarget expected, RemoteUrl url, params HostProfile[] profiles)
	{
		Assert.AreEqual(expected, RemoteTargets.Resolve(url, profiles));
		Assert.AreEqual(expected, RemoteTargets.Resolve(url, profiles.Reverse().ToArray()), "the order of the list does not change the choice");
	}

	[TestMethod]
	public void An_address_that_names_a_saved_login_is_that_login()
	{
		SshEndpoint endpoint = Ssh();
		HostProfile profile = Profile("web", "server.example", endpoint);
		RemoteUrl url = RemoteUrl.CreateSftp("server.example", 22, "alice", "/var/www");

		Assert.IsTrue(RemoteTargets.TryFind(url, [profile], out HostProfile? foundProfile, out SshEndpoint? foundEndpoint));
		Assert.AreSame(profile, foundProfile);
		Assert.AreSame(endpoint, foundEndpoint);
		Assert.AreEqual(RemoteTarget.ForProfile(profile, endpoint), RemoteTargets.Resolve(url, [profile]));
	}

	[TestMethod]
	public void An_address_that_names_no_saved_login_is_the_address_itself()
	{
		RemoteUrl url = RemoteUrl.CreateSftp("server.example", 22, "alice");
		HostProfile other = Profile("other", "other.example", Ssh("other.example"));

		Assert.IsFalse(RemoteTargets.TryFind(url, [], out HostProfile? none, out SshEndpoint? noEndpoint));
		Assert.IsNull(none);
		Assert.IsNull(noEndpoint);
		Assert.AreEqual(RemoteTarget.ForUrl(url), RemoteTargets.Resolve(url, []));
		Assert.AreEqual(RemoteTarget.ForUrl(url), RemoteTargets.Resolve(url, [other]));
		Assert.AreEqual(RemoteTarget.ForUrl(url), RemoteTargets.Resolve(url, [Profile("empty", "server.example")]), "a profile without an SSH endpoint names nothing");
	}

	[TestMethod]
	public void The_host_is_compared_in_its_canonical_form()
	{
		SshEndpoint upper = Ssh("SERVER.Example");
		HostProfile profile = Profile("web", "elsewhere.example", upper);

		AssertResolvesTo(RemoteTarget.ForProfile(profile, upper), RemoteUrl.CreateSftp("server.example", 22, "alice"), profile);
		AssertResolvesTo(RemoteTarget.ForProfile(profile, upper), RemoteUrl.Parse("sftp://alice@Server.EXAMPLE/"), profile);

		SshEndpoint v6 = Ssh("0:0:0:0:0:0:0:1");
		HostProfile loopback = Profile("loopback", "elsewhere.example", v6);

		AssertResolvesTo(RemoteTarget.ForProfile(loopback, v6), RemoteUrl.Parse("sftp://alice@[::1]/"), loopback);
	}

	[TestMethod]
	public void The_host_of_the_endpoint_wins_over_the_address_of_the_profile()
	{
		SshEndpoint own = Ssh("server.example");
		SshEndpoint inherited = Ssh(host: null, user: "bob");
		HostProfile profile = Profile("web", "other.example", own, inherited);

		AssertResolvesTo(RemoteTarget.ForProfile(profile, own), RemoteUrl.CreateSftp("server.example", 22, "alice"), profile);
		AssertResolvesTo(RemoteTarget.ForProfile(profile, inherited), RemoteUrl.CreateSftp("other.example", 22, "bob"), profile);
		AssertResolvesTo(RemoteTarget.ForUrl(RemoteUrl.CreateSftp("server.example", 22, "bob")), RemoteUrl.CreateSftp("server.example", 22, "bob"), profile);
	}

	[TestMethod]
	public void An_endpoint_with_an_address_that_is_not_valid_names_nothing_and_does_not_fail()
	{
		SshEndpoint broken = Ssh("not a host !!");
		HostProfile profile = Profile("web", "server.example", broken);
		RemoteUrl url = RemoteUrl.CreateSftp("server.example", 22, "alice");

		Assert.AreEqual(RemoteTarget.ForUrl(url), RemoteTargets.Resolve(url, [profile]));
	}

	[TestMethod]
	public void The_port_must_be_the_same()
	{
		SshEndpoint endpoint = Ssh(port: 2222);
		HostProfile profile = Profile("web", "server.example", endpoint);

		AssertResolvesTo(RemoteTarget.ForUrl(RemoteUrl.CreateSftp("server.example", 22, "alice")), RemoteUrl.CreateSftp("server.example", 22, "alice"), profile);
		AssertResolvesTo(RemoteTarget.ForProfile(profile, endpoint), RemoteUrl.CreateSftp("server.example", 2222, "alice"), profile);
	}

	[TestMethod]
	public void The_user_name_must_be_the_same_down_to_the_case()
	{
		SshEndpoint endpoint = Ssh(user: "alice");
		HostProfile profile = Profile("web", "server.example", endpoint);

		AssertResolvesTo(RemoteTarget.ForUrl(RemoteUrl.CreateSftp("server.example", 22, "Alice")), RemoteUrl.CreateSftp("server.example", 22, "Alice"), profile);
		AssertResolvesTo(RemoteTarget.ForUrl(RemoteUrl.CreateSftp("server.example", 22, "bob")), RemoteUrl.CreateSftp("server.example", 22, "bob"), profile);
		AssertResolvesTo(RemoteTarget.ForProfile(profile, endpoint), RemoteUrl.CreateSftp("server.example", 22, "alice"), profile);
	}

	[TestMethod]
	public void An_address_with_a_user_does_not_match_an_endpoint_that_names_none()
	{
		SshEndpoint endpoint = Ssh(user: null);
		HostProfile profile = Profile("web", "server.example", endpoint);
		RemoteUrl withUser = RemoteUrl.CreateSftp("server.example", 22, "alice");
		RemoteUrl withoutUser = RemoteUrl.CreateSftp("server.example");

		AssertResolvesTo(RemoteTarget.ForUrl(withUser), withUser, profile);
		AssertResolvesTo(RemoteTarget.ForProfile(profile, endpoint), withoutUser, profile);
	}

	[TestMethod]
	public void An_address_without_a_user_is_the_only_saved_login_of_the_server()
	{
		SshEndpoint endpoint = Ssh(user: "alice");
		HostProfile profile = Profile("web", "server.example", endpoint);

		AssertResolvesTo(RemoteTarget.ForProfile(profile, endpoint), RemoteUrl.CreateSftp("server.example"), profile);
	}

	[TestMethod]
	public void An_address_without_a_user_does_not_choose_between_users()
	{
		SshEndpoint alice = Ssh(user: "alice");
		SshEndpoint bob = Ssh(user: "bob");
		HostProfile profile = Profile("web", "server.example", alice, bob);
		RemoteUrl anyone = RemoteUrl.CreateSftp("server.example");

		AssertResolvesTo(RemoteTarget.ForUrl(anyone), anyone, profile);
		AssertResolvesTo(RemoteTarget.ForProfile(profile, bob), RemoteUrl.CreateSftp("server.example", 22, "bob"), profile);

		SshEndpoint nobody = Ssh(user: null);
		HostProfile mixed = Profile("mixed", "server.example", alice, nobody);

		AssertResolvesTo(RemoteTarget.ForUrl(anyone), anyone, mixed);
	}

	[TestMethod]
	public void An_address_without_a_user_does_not_choose_between_users_whose_names_differ_only_in_case()
	{
		SshEndpoint upper = Ssh(user: "Bob");
		SshEndpoint lower = Ssh(user: "bob");
		HostProfile profile = Profile("web", "server.example", upper, lower);
		RemoteUrl anyone = RemoteUrl.CreateSftp("server.example");

		AssertResolvesTo(RemoteTarget.ForUrl(anyone), anyone, profile);
		AssertResolvesTo(RemoteTarget.ForProfile(profile, upper), RemoteUrl.CreateSftp("server.example", 22, "Bob"), profile);
		AssertResolvesTo(RemoteTarget.ForProfile(profile, lower), RemoteUrl.CreateSftp("server.example", 22, "bob"), profile);
	}

	[TestMethod]
	public void A_blank_user_name_is_no_user_name_when_the_address_has_none()
	{
		SshEndpoint blank = Ssh(user: "  ");
		SshEndpoint none = Ssh(user: null);
		HostProfile profile = Profile("web", "server.example", blank, none);

		Assert.IsTrue(RemoteTargets.TryFind(RemoteUrl.CreateSftp("server.example"), [profile], out _, out _), "two ways to say 'no user' are not two users");
	}

	[TestMethod]
	public void Several_saved_logins_of_the_same_server_are_chosen_by_name_whatever_the_order()
	{
		SshEndpoint first = Ssh();
		SshEndpoint second = Ssh();
		HostProfile zeta = Profile("Zeta", "server.example", first);
		HostProfile alpha = Profile("alpha", "server.example", second);
		RemoteUrl url = RemoteUrl.CreateSftp("server.example", 22, "alice");

		AssertResolvesTo(RemoteTarget.ForProfile(alpha, second), url, zeta, alpha);

		HostProfile upper = Profile("A", "server.example", first);
		HostProfile lower = Profile("a", "server.example", second);

		AssertResolvesTo(RemoteTarget.ForProfile(upper, first), url, lower, upper);
	}

	[TestMethod]
	public void Names_that_differ_only_in_case_are_told_apart_by_their_case_and_not_by_identity()
	{
		// The lower case name has the identity that sorts first, so a choice by identity would pick it.
		SshEndpoint upperEndpoint = Ssh(id: Rank(2));
		SshEndpoint lowerEndpoint = Ssh(id: Rank(1));
		HostProfile upper = ProfileWithId(Rank(2), "Web", "server.example", upperEndpoint);
		HostProfile lower = ProfileWithId(Rank(1), "web", "server.example", lowerEndpoint);

		AssertResolvesTo(RemoteTarget.ForProfile(upper, upperEndpoint), RemoteUrl.CreateSftp("server.example", 22, "alice"), lower, upper);
	}

	[TestMethod]
	public void Profiles_with_the_same_name_are_told_apart_by_the_identity_of_the_profile()
	{
		// The profile that sorts first has the endpoint that sorts last, so a choice by the identity of the endpoint would pick the other one.
		SshEndpoint firstEndpoint = Ssh(id: Rank(9));
		SshEndpoint secondEndpoint = Ssh(id: Rank(3));
		HostProfile first = ProfileWithId(Rank(1), "web", "server.example", firstEndpoint);
		HostProfile second = ProfileWithId(Rank(2), "web", "server.example", secondEndpoint);

		AssertResolvesTo(RemoteTarget.ForProfile(first, firstEndpoint), RemoteUrl.CreateSftp("server.example", 22, "alice"), second, first);
	}

	[TestMethod]
	public void Endpoints_of_one_profile_that_name_the_same_login_are_told_apart_by_their_identity_whatever_their_order()
	{
		SshEndpoint small = Ssh(id: Rank(1));
		SshEndpoint large = Ssh(id: Rank(2));
		RemoteUrl url = RemoteUrl.CreateSftp("server.example", 22, "alice");
		Guid id = Guid.NewGuid();

		HostProfile largeFirst = ProfileWithId(id, "web", "server.example", large, small);
		HostProfile smallFirst = ProfileWithId(id, "web", "server.example", small, large);

		Assert.AreEqual(RemoteTarget.ForProfile(largeFirst, small), RemoteTargets.Resolve(url, [largeFirst]));
		Assert.AreEqual(RemoteTarget.ForProfile(smallFirst, small), RemoteTargets.Resolve(url, [smallFirst]));
	}

	[TestMethod]
	public void Endpoints_that_are_not_ssh_name_nothing()
	{
		RdpEndpoint rdp = new() { Id = Guid.NewGuid(), Port = 22, UserName = "alice" };
		HostProfile profile = Profile("desktop", "server.example", rdp);
		RemoteUrl url = RemoteUrl.CreateSftp("server.example", 22, "alice");

		Assert.AreEqual(RemoteTarget.ForUrl(url), RemoteTargets.Resolve(url, [profile]));
	}

	[TestMethod]
	public void An_address_is_made_from_an_endpoint_and_resolves_back_to_it()
	{
		SshEndpoint endpoint = Ssh(port: 2222);
		HostProfile profile = Profile("web", "server.example", endpoint);

		RemoteUrl url = RemoteTargets.ToUrl(profile, endpoint, "/etc/nginx");

		Assert.AreEqual("server.example", url.Host);
		Assert.AreEqual(2222, url.Port);
		Assert.AreEqual("alice", url.UserName);
		Assert.AreEqual("/etc/nginx", url.Path);
		Assert.AreEqual(RemoteTarget.ForProfile(profile, endpoint), RemoteTargets.Resolve(url, [profile]));
		Assert.IsNull(RemoteTargets.ToUrl(profile, endpoint).Path, "no folder unless one is given");
	}

	[TestMethod]
	public void The_address_of_an_endpoint_uses_the_address_of_the_profile_and_leaves_out_a_blank_user()
	{
		SshEndpoint endpoint = Ssh(host: null, user: "  ");
		HostProfile profile = Profile("web", "server.example", endpoint);

		RemoteUrl url = RemoteTargets.ToUrl(profile, endpoint);

		Assert.AreEqual("server.example", url.Host);
		Assert.IsNull(url.UserName);
	}

	[TestMethod]
	public void The_address_of_an_endpoint_that_is_not_valid_is_refused()
	{
		SshEndpoint endpoint = Ssh("not a host !!");
		HostProfile profile = Profile("web", "server.example", endpoint);

		Assert.Throws<ArgumentException>(() => RemoteTargets.ToUrl(profile, endpoint));
	}

	[TestMethod]
	public void Arguments_are_checked()
	{
		SshEndpoint endpoint = Ssh();
		HostProfile profile = Profile("web", "server.example", endpoint);
		RemoteUrl url = RemoteUrl.CreateSftp("server.example");

		Assert.Throws<ArgumentNullException>(() => RemoteTargets.Resolve(null!, [profile]));
		Assert.Throws<ArgumentNullException>(() => RemoteTargets.Resolve(url, null!));
		Assert.Throws<ArgumentNullException>(() => RemoteTargets.TryFind(null!, [profile], out _, out _));
		Assert.Throws<ArgumentNullException>(() => RemoteTargets.TryFind(url, null!, out _, out _));
		Assert.Throws<ArgumentNullException>(() => RemoteTargets.ToUrl(null!, endpoint));
		Assert.Throws<ArgumentNullException>(() => RemoteTargets.ToUrl(profile, (SshEndpoint)null!));

		FtpEndpoint ftp = Ftp();
		HostProfile ftpProfile = Profile("files", "server.example", ftp);
		RemoteUrl ftpUrl = RemoteUrl.Create(RemoteUrlScheme.FtpExplicit, "server.example");

		Assert.Throws<ArgumentNullException>(() => RemoteTargets.TryFindFtp(null!, [ftpProfile], out _, out _));
		Assert.Throws<ArgumentNullException>(() => RemoteTargets.TryFindFtp(ftpUrl, null!, out _, out _));
		Assert.Throws<ArgumentNullException>(() => RemoteTargets.ToUrl(null!, ftp));
		Assert.Throws<ArgumentNullException>(() => RemoteTargets.ToUrl(ftpProfile, (FtpEndpoint)null!));
		Assert.Throws<ArgumentNullException>(() => RemoteTargets.Resolve(ftpUrl, null!));
	}

	// ---- FTP ----

	[TestMethod]
	public void An_ftp_address_that_names_a_saved_ftp_login_is_that_login()
	{
		FtpEndpoint endpoint = Ftp();
		HostProfile profile = Profile("files", "server.example", endpoint);
		RemoteUrl url = RemoteUrl.Create(RemoteUrlScheme.FtpExplicit, "server.example", null, "alice", "/pub");

		Assert.IsTrue(RemoteTargets.TryFindFtp(url, [profile], out HostProfile? foundProfile, out FtpEndpoint? foundEndpoint));
		Assert.AreSame(profile, foundProfile);
		Assert.AreSame(endpoint, foundEndpoint);
		AssertResolvesTo(RemoteTarget.ForProfile(profile, endpoint), url, profile);
		Assert.AreEqual(RemoteProtocol.Ftp, RemoteTargets.Resolve(url, [profile]).Protocol);
	}

	[TestMethod]
	public void An_ftp_address_that_names_no_saved_login_is_the_address_itself()
	{
		RemoteUrl url = RemoteUrl.Create(RemoteUrlScheme.FtpExplicit, "server.example", null, "alice");
		HostProfile other = Profile("other", "other.example", Ftp("other.example"));

		Assert.IsFalse(RemoteTargets.TryFindFtp(url, [], out HostProfile? none, out FtpEndpoint? noEndpoint));
		Assert.IsNull(none);
		Assert.IsNull(noEndpoint);
		Assert.AreEqual(RemoteTarget.ForUrl(url), RemoteTargets.Resolve(url, []));
		Assert.AreEqual(RemoteTarget.ForUrl(url), RemoteTargets.Resolve(url, [other]));
		Assert.AreEqual(RemoteProtocol.Ftp, RemoteTargets.Resolve(url, []).Protocol);
		Assert.AreEqual(RemoteTarget.ForUrl(url), RemoteTargets.Resolve(url, [Profile("web", "server.example", Ssh())]), "an SSH login of the same server names no FTP login");
	}

	public static IEnumerable<(RemoteUrlScheme Scheme, FtpSecurity Security)> Pairs { get; } =
		(from scheme in new[] { RemoteUrlScheme.FtpExplicit, RemoteUrlScheme.FtpImplicit, RemoteUrlScheme.FtpPlain }
		 from security in Enum.GetValues<FtpSecurity>()
		 select (scheme, security)).ToList();

	[TestMethod]
	[DynamicData(nameof(Pairs))]
	public void An_address_finds_a_login_only_when_the_login_protects_the_connection_the_way_the_scheme_says(RemoteUrlScheme scheme, FtpSecurity security)
	{
		FtpEndpoint endpoint = Ftp(port: 2121, security: security);
		HostProfile profile = Profile("files", "server.example", endpoint);
		RemoteUrl url = RemoteUrl.Create(scheme, "server.example", 2121, "alice");
		bool same = (scheme, security) is (RemoteUrlScheme.FtpExplicit, FtpSecurity.ExplicitTls) or (RemoteUrlScheme.FtpImplicit, FtpSecurity.ImplicitTls) or (RemoteUrlScheme.FtpPlain, FtpSecurity.None);

		Assert.AreEqual(same, RemoteTargets.TryFindFtp(url, [profile], out _, out _), $"{scheme} against {security}");
		Assert.AreEqual(same ? RemoteTarget.ForProfile(profile, endpoint) : RemoteTarget.ForUrl(url), RemoteTargets.Resolve(url, [profile]));
	}

	[TestMethod]
	public void A_protection_that_this_version_does_not_know_is_found_by_no_address()
	{
		FtpEndpoint unknown = Ftp(port: 2121, security: (FtpSecurity)99);
		HostProfile profile = Profile("files", "server.example", unknown);

		foreach (RemoteUrlScheme scheme in new[] { RemoteUrlScheme.FtpExplicit, RemoteUrlScheme.FtpImplicit, RemoteUrlScheme.FtpPlain })
			Assert.IsFalse(RemoteTargets.TryFindFtp(RemoteUrl.Create(scheme, "server.example", 2121, "alice"), [profile], out _, out _), scheme.ToString());
	}

	[TestMethod]
	public void An_ftp_address_written_as_ftp_finds_the_login_with_explicit_protection()
	{
		FtpEndpoint endpoint = Ftp(security: FtpSecurity.ExplicitTls);
		HostProfile profile = Profile("files", "server.example", endpoint);

		AssertResolvesTo(RemoteTarget.ForProfile(profile, endpoint), RemoteUrl.Parse("ftp://alice@server.example/x"), profile);
	}

	[TestMethod]
	public void The_port_the_host_and_the_user_must_be_the_same_for_an_ftp_login_too()
	{
		FtpEndpoint endpoint = Ftp("Server.Example", 2121, "alice");
		HostProfile profile = Profile("files", "ignored.example", endpoint);

		Assert.IsTrue(RemoteTargets.TryFindFtp(RemoteUrl.Parse("ftpes://alice@server.example:2121/"), [profile], out _, out _), "the host in its canonical form");
		Assert.IsFalse(RemoteTargets.TryFindFtp(RemoteUrl.Parse("ftpes://alice@server.example/"), [profile], out _, out _), "another port");
		Assert.IsFalse(RemoteTargets.TryFindFtp(RemoteUrl.Parse("ftpes://alice@other.example:2121/"), [profile], out _, out _), "another host");
		Assert.IsFalse(RemoteTargets.TryFindFtp(RemoteUrl.Parse("ftpes://Alice@server.example:2121/"), [profile], out _, out _), "another user: case matters");
		Assert.IsFalse(RemoteTargets.TryFindFtp(RemoteUrl.Parse("ftpes://bob@server.example:2121/"), [profile], out _, out _));
		Assert.IsTrue(RemoteTargets.TryFindFtp(RemoteUrl.Parse("ftpes://server.example:2121/"), [profile], out _, out _), "an address without a user names the only login of the server");
	}

	[TestMethod]
	public void An_ftp_address_without_a_user_does_not_choose_between_users()
	{
		FtpEndpoint alice = Ftp(user: "alice");
		FtpEndpoint bob = Ftp(user: "bob");
		HostProfile profile = Profile("files", "server.example", alice, bob);
		RemoteUrl noUser = RemoteUrl.Parse("ftpes://server.example/");

		Assert.IsFalse(RemoteTargets.TryFindFtp(noUser, [profile], out _, out _));
		Assert.AreEqual(RemoteTarget.ForUrl(noUser), RemoteTargets.Resolve(noUser, [profile]));
		Assert.AreEqual(RemoteTarget.ForProfile(profile, bob), RemoteTargets.Resolve(RemoteUrl.Parse("ftpes://bob@server.example/"), [profile]));
	}

	[TestMethod]
	public void Several_saved_ftp_logins_of_the_same_server_are_chosen_by_name_whatever_the_order()
	{
		FtpEndpoint inA = Ftp();
		FtpEndpoint inB = Ftp();
		HostProfile a = Profile("a", "server.example", inA);
		HostProfile b = Profile("b", "server.example", inB);
		RemoteUrl url = RemoteUrl.Parse("ftpes://alice@server.example/");

		AssertResolvesTo(RemoteTarget.ForProfile(a, inA), url, a, b);
	}

	[TestMethod]
	public void An_ssh_login_and_an_ftp_login_of_one_profile_are_found_each_by_its_own_protocol()
	{
		SshEndpoint ssh = Ssh();
		FtpEndpoint ftp = Ftp();
		HostProfile profile = Profile("web", "server.example", ssh, ftp);

		AssertResolvesTo(RemoteTarget.ForProfile(profile, ssh), RemoteUrl.Parse("sftp://alice@server.example/"), profile);
		AssertResolvesTo(RemoteTarget.ForProfile(profile, ftp), RemoteUrl.Parse("ftpes://alice@server.example/"), profile);
	}

	[TestMethod]
	public void An_address_never_finds_a_login_of_the_other_protocol_even_when_the_server_the_port_and_the_user_are_the_same()
	{
		FtpEndpoint ftpOnTheSshPort = Ftp(port: 22);
		SshEndpoint sshOnTheFtpPort = Ssh(port: 21);
		HostProfile ftpProfile = Profile("files", "server.example", ftpOnTheSshPort);
		HostProfile sshProfile = Profile("web", "server.example", sshOnTheFtpPort);
		RemoteUrl sftp = RemoteUrl.Parse("sftp://alice@server.example:22/");
		RemoteUrl ftp = RemoteUrl.Parse("ftpes://alice@server.example:21/");

		Assert.IsFalse(RemoteTargets.TryFind(sftp, [ftpProfile], out _, out _));
		Assert.IsFalse(RemoteTargets.TryFindFtp(ftp, [sshProfile], out _, out _));
		Assert.IsFalse(RemoteTargets.TryFind(ftp, [sshProfile], out _, out _), "an FTP address is not looked for among SSH logins");
		Assert.IsFalse(RemoteTargets.TryFindFtp(sftp, [ftpProfile], out _, out _), "an SFTP address is not looked for among FTP logins");
		Assert.AreEqual(RemoteTarget.ForUrl(sftp), RemoteTargets.Resolve(sftp, [ftpProfile]));
		Assert.AreEqual(RemoteTarget.ForUrl(ftp), RemoteTargets.Resolve(ftp, [sshProfile]));
	}

	[TestMethod]
	public void The_address_of_an_ftp_endpoint_names_its_protection_and_resolves_back_to_it()
	{
		foreach ((FtpSecurity security, string text) in new[]
		{
			(FtpSecurity.ExplicitTls, "ftpes://alice@server.example/etc"),
			(FtpSecurity.ImplicitTls, "ftps://alice@server.example/etc"),
			(FtpSecurity.None, "ftp-insecure://alice@server.example/etc"),
		})
		{
			FtpEndpoint endpoint = Ftp(port: RemoteUrl.DefaultPortOf(security switch { FtpSecurity.ImplicitTls => RemoteUrlScheme.FtpImplicit, _ => RemoteUrlScheme.FtpExplicit }), security: security);
			HostProfile profile = Profile("files", "server.example", endpoint);

			RemoteUrl url = RemoteTargets.ToUrl(profile, endpoint, "/etc");

			Assert.AreEqual(text, url.ToString(), security.ToString());
			Assert.AreEqual(RemoteTarget.ForProfile(profile, endpoint), RemoteTargets.Resolve(url, [profile]), security.ToString());
			Assert.IsNull(RemoteTargets.ToUrl(profile, endpoint).Path, "no folder unless one is given");
		}
	}

	[TestMethod]
	public void The_address_of_an_ftp_endpoint_keeps_a_port_that_is_not_the_default_of_its_scheme()
	{
		FtpEndpoint endpoint = Ftp(port: 990, security: FtpSecurity.ExplicitTls);
		HostProfile profile = Profile("files", "server.example", endpoint);

		Assert.AreEqual("ftpes://alice@server.example:990", RemoteTargets.ToUrl(profile, endpoint).ToString(), "990 is the port of implicit TLS, not of explicit TLS");
	}

	[TestMethod]
	public void The_address_of_an_ftp_endpoint_uses_the_address_of_the_profile_and_leaves_out_a_blank_user()
	{
		FtpEndpoint endpoint = Ftp(host: null, user: "  ");
		HostProfile profile = Profile("files", "server.example", endpoint);

		RemoteUrl url = RemoteTargets.ToUrl(profile, endpoint);

		Assert.AreEqual("server.example", url.Host);
		Assert.IsNull(url.UserName);
	}

	[TestMethod]
	public void The_address_of_an_ftp_endpoint_that_is_not_valid_is_refused()
	{
		FtpEndpoint badHost = Ftp("not a host !!");
		FtpEndpoint badPort = Ftp(port: 0);
		FtpEndpoint unknownProtection = Ftp(security: (FtpSecurity)99);

		Assert.Throws<ArgumentException>(() => RemoteTargets.ToUrl(Profile("files", "server.example", badHost), badHost));
		Assert.Throws<ArgumentOutOfRangeException>(() => RemoteTargets.ToUrl(Profile("files", "server.example", badPort), badPort));
		Assert.AreEqual("endpoint", Assert.Throws<ArgumentException>(() => RemoteTargets.ToUrl(Profile("files", "server.example", unknownProtection), unknownProtection)).ParamName);
	}
}
