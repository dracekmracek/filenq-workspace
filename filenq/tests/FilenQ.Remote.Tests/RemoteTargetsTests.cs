// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;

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

	private static void AssertResolvesTo(RemoteTarget expected, SftpUrl url, params HostProfile[] profiles)
	{
		Assert.AreEqual(expected, RemoteTargets.Resolve(url, profiles));
		Assert.AreEqual(expected, RemoteTargets.Resolve(url, profiles.Reverse().ToArray()), "the order of the list does not change the choice");
	}

	[TestMethod]
	public void An_address_that_names_a_saved_login_is_that_login()
	{
		SshEndpoint endpoint = Ssh();
		HostProfile profile = Profile("web", "server.example", endpoint);
		SftpUrl url = SftpUrl.Create("server.example", 22, "alice", "/var/www");

		Assert.IsTrue(RemoteTargets.TryFind(url, [profile], out HostProfile? foundProfile, out SshEndpoint? foundEndpoint));
		Assert.AreSame(profile, foundProfile);
		Assert.AreSame(endpoint, foundEndpoint);
		Assert.AreEqual(RemoteTarget.ForProfile(profile, endpoint), RemoteTargets.Resolve(url, [profile]));
	}

	[TestMethod]
	public void An_address_that_names_no_saved_login_is_the_address_itself()
	{
		SftpUrl url = SftpUrl.Create("server.example", 22, "alice");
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

		AssertResolvesTo(RemoteTarget.ForProfile(profile, upper), SftpUrl.Create("server.example", 22, "alice"), profile);
		AssertResolvesTo(RemoteTarget.ForProfile(profile, upper), SftpUrl.Parse("sftp://alice@Server.EXAMPLE/"), profile);

		SshEndpoint v6 = Ssh("0:0:0:0:0:0:0:1");
		HostProfile loopback = Profile("loopback", "elsewhere.example", v6);

		AssertResolvesTo(RemoteTarget.ForProfile(loopback, v6), SftpUrl.Parse("sftp://alice@[::1]/"), loopback);
	}

	[TestMethod]
	public void The_host_of_the_endpoint_wins_over_the_address_of_the_profile()
	{
		SshEndpoint own = Ssh("server.example");
		SshEndpoint inherited = Ssh(host: null, user: "bob");
		HostProfile profile = Profile("web", "other.example", own, inherited);

		AssertResolvesTo(RemoteTarget.ForProfile(profile, own), SftpUrl.Create("server.example", 22, "alice"), profile);
		AssertResolvesTo(RemoteTarget.ForProfile(profile, inherited), SftpUrl.Create("other.example", 22, "bob"), profile);
		AssertResolvesTo(RemoteTarget.ForUrl(SftpUrl.Create("server.example", 22, "bob")), SftpUrl.Create("server.example", 22, "bob"), profile);
	}

	[TestMethod]
	public void An_endpoint_with_an_address_that_is_not_valid_names_nothing_and_does_not_fail()
	{
		SshEndpoint broken = Ssh("not a host !!");
		HostProfile profile = Profile("web", "server.example", broken);
		SftpUrl url = SftpUrl.Create("server.example", 22, "alice");

		Assert.AreEqual(RemoteTarget.ForUrl(url), RemoteTargets.Resolve(url, [profile]));
	}

	[TestMethod]
	public void The_port_must_be_the_same()
	{
		SshEndpoint endpoint = Ssh(port: 2222);
		HostProfile profile = Profile("web", "server.example", endpoint);

		AssertResolvesTo(RemoteTarget.ForUrl(SftpUrl.Create("server.example", 22, "alice")), SftpUrl.Create("server.example", 22, "alice"), profile);
		AssertResolvesTo(RemoteTarget.ForProfile(profile, endpoint), SftpUrl.Create("server.example", 2222, "alice"), profile);
	}

	[TestMethod]
	public void The_user_name_must_be_the_same_down_to_the_case()
	{
		SshEndpoint endpoint = Ssh(user: "alice");
		HostProfile profile = Profile("web", "server.example", endpoint);

		AssertResolvesTo(RemoteTarget.ForUrl(SftpUrl.Create("server.example", 22, "Alice")), SftpUrl.Create("server.example", 22, "Alice"), profile);
		AssertResolvesTo(RemoteTarget.ForUrl(SftpUrl.Create("server.example", 22, "bob")), SftpUrl.Create("server.example", 22, "bob"), profile);
		AssertResolvesTo(RemoteTarget.ForProfile(profile, endpoint), SftpUrl.Create("server.example", 22, "alice"), profile);
	}

	[TestMethod]
	public void An_address_with_a_user_does_not_match_an_endpoint_that_names_none()
	{
		SshEndpoint endpoint = Ssh(user: null);
		HostProfile profile = Profile("web", "server.example", endpoint);
		SftpUrl withUser = SftpUrl.Create("server.example", 22, "alice");
		SftpUrl withoutUser = SftpUrl.Create("server.example");

		AssertResolvesTo(RemoteTarget.ForUrl(withUser), withUser, profile);
		AssertResolvesTo(RemoteTarget.ForProfile(profile, endpoint), withoutUser, profile);
	}

	[TestMethod]
	public void An_address_without_a_user_is_the_only_saved_login_of_the_server()
	{
		SshEndpoint endpoint = Ssh(user: "alice");
		HostProfile profile = Profile("web", "server.example", endpoint);

		AssertResolvesTo(RemoteTarget.ForProfile(profile, endpoint), SftpUrl.Create("server.example"), profile);
	}

	[TestMethod]
	public void An_address_without_a_user_does_not_choose_between_users()
	{
		SshEndpoint alice = Ssh(user: "alice");
		SshEndpoint bob = Ssh(user: "bob");
		HostProfile profile = Profile("web", "server.example", alice, bob);
		SftpUrl anyone = SftpUrl.Create("server.example");

		AssertResolvesTo(RemoteTarget.ForUrl(anyone), anyone, profile);
		AssertResolvesTo(RemoteTarget.ForProfile(profile, bob), SftpUrl.Create("server.example", 22, "bob"), profile);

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
		SftpUrl anyone = SftpUrl.Create("server.example");

		AssertResolvesTo(RemoteTarget.ForUrl(anyone), anyone, profile);
		AssertResolvesTo(RemoteTarget.ForProfile(profile, upper), SftpUrl.Create("server.example", 22, "Bob"), profile);
		AssertResolvesTo(RemoteTarget.ForProfile(profile, lower), SftpUrl.Create("server.example", 22, "bob"), profile);
	}

	[TestMethod]
	public void A_blank_user_name_is_no_user_name_when_the_address_has_none()
	{
		SshEndpoint blank = Ssh(user: "  ");
		SshEndpoint none = Ssh(user: null);
		HostProfile profile = Profile("web", "server.example", blank, none);

		Assert.IsTrue(RemoteTargets.TryFind(SftpUrl.Create("server.example"), [profile], out _, out _), "two ways to say 'no user' are not two users");
	}

	[TestMethod]
	public void Several_saved_logins_of_the_same_server_are_chosen_by_name_whatever_the_order()
	{
		SshEndpoint first = Ssh();
		SshEndpoint second = Ssh();
		HostProfile zeta = Profile("Zeta", "server.example", first);
		HostProfile alpha = Profile("alpha", "server.example", second);
		SftpUrl url = SftpUrl.Create("server.example", 22, "alice");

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

		AssertResolvesTo(RemoteTarget.ForProfile(upper, upperEndpoint), SftpUrl.Create("server.example", 22, "alice"), lower, upper);
	}

	[TestMethod]
	public void Profiles_with_the_same_name_are_told_apart_by_the_identity_of_the_profile()
	{
		// The profile that sorts first has the endpoint that sorts last, so a choice by the identity of the endpoint would pick the other one.
		SshEndpoint firstEndpoint = Ssh(id: Rank(9));
		SshEndpoint secondEndpoint = Ssh(id: Rank(3));
		HostProfile first = ProfileWithId(Rank(1), "web", "server.example", firstEndpoint);
		HostProfile second = ProfileWithId(Rank(2), "web", "server.example", secondEndpoint);

		AssertResolvesTo(RemoteTarget.ForProfile(first, firstEndpoint), SftpUrl.Create("server.example", 22, "alice"), second, first);
	}

	[TestMethod]
	public void Endpoints_of_one_profile_that_name_the_same_login_are_told_apart_by_their_identity_whatever_their_order()
	{
		SshEndpoint small = Ssh(id: Rank(1));
		SshEndpoint large = Ssh(id: Rank(2));
		SftpUrl url = SftpUrl.Create("server.example", 22, "alice");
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
		SftpUrl url = SftpUrl.Create("server.example", 22, "alice");

		Assert.AreEqual(RemoteTarget.ForUrl(url), RemoteTargets.Resolve(url, [profile]));
	}

	[TestMethod]
	public void An_address_is_made_from_an_endpoint_and_resolves_back_to_it()
	{
		SshEndpoint endpoint = Ssh(port: 2222);
		HostProfile profile = Profile("web", "server.example", endpoint);

		SftpUrl url = RemoteTargets.ToUrl(profile, endpoint, "/etc/nginx");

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

		SftpUrl url = RemoteTargets.ToUrl(profile, endpoint);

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
		SftpUrl url = SftpUrl.Create("server.example");

		Assert.Throws<ArgumentNullException>(() => RemoteTargets.Resolve(null!, [profile]));
		Assert.Throws<ArgumentNullException>(() => RemoteTargets.Resolve(url, null!));
		Assert.Throws<ArgumentNullException>(() => RemoteTargets.TryFind(null!, [profile], out _, out _));
		Assert.Throws<ArgumentNullException>(() => RemoteTargets.TryFind(url, null!, out _, out _));
		Assert.Throws<ArgumentNullException>(() => RemoteTargets.ToUrl(null!, endpoint));
		Assert.Throws<ArgumentNullException>(() => RemoteTargets.ToUrl(profile, null!));
	}
}
