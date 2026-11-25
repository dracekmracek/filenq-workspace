// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;

namespace FilenQ.Remote.Tests;

/// <summary>Which targets are the same login: the ones that share a connection and what the person typed for it, and no others.</summary>
[TestClass]
public sealed class RemoteTargetTests
{
	private static SshEndpoint Endpoint(string host = "server.example", int port = 22, string? user = "root", string? name = "main")
		=> new()
		{
			Id = Guid.NewGuid(),
			Name = name,
			Host = host,
			Port = port,
			UserName = user,
			Authentication = SshAuthMethod.Password,
		};

	private static HostProfile Profile(Guid? id = null, string name = "Production", params SshEndpoint[] endpoints)
		=> new()
		{
			Id = id ?? Guid.NewGuid(),
			Name = name,
			Address = "server.example",
			Endpoints = [.. endpoints],
		};

	// ---- Profiles ----

	[TestMethod]
	public void The_same_endpoint_of_the_same_profile_is_the_same_login()
	{
		SshEndpoint endpoint = Endpoint();
		HostProfile profile = Profile(endpoints: endpoint);

		RemoteTarget first = RemoteTarget.ForProfile(profile, endpoint);
		RemoteTarget second = RemoteTarget.ForProfile(profile, endpoint);

		Assert.AreEqual(first, second);
		Assert.AreEqual(first.Key, second.Key);
		Assert.AreEqual(first.GetHashCode(), second.GetHashCode());
		Assert.IsTrue(first.Equals((object)second));
		Assert.IsFalse(first.Equals(null));
		Assert.IsFalse(first.Equals("text"));
	}

	[TestMethod]
	public void Another_endpoint_of_the_profile_is_another_login()
	{
		SshEndpoint first = Endpoint();
		SshEndpoint second = Endpoint();
		HostProfile profile = Profile(endpoints: [first, second]);

		Assert.AreNotEqual(RemoteTarget.ForProfile(profile, first), RemoteTarget.ForProfile(profile, second));
	}

	[TestMethod]
	public void The_same_endpoint_of_another_profile_is_another_login()
	{
		SshEndpoint endpoint = Endpoint();

		Assert.AreNotEqual(
			RemoteTarget.ForProfile(Profile(endpoints: endpoint), endpoint),
			RemoteTarget.ForProfile(Profile(endpoints: endpoint), endpoint));
	}

	[TestMethod]
	public void An_endpoint_that_was_edited_to_point_elsewhere_is_another_login()
	{
		SshEndpoint before = Endpoint();
		HostProfile profile = Profile(endpoints: before);
		RemoteTarget original = RemoteTarget.ForProfile(profile, before);

		foreach (SshEndpoint edited in new[] { before with { Host = "other.example" }, before with { Port = 2222 }, before with { UserName = "admin" } })
		{
			HostProfile editedProfile = profile with { Endpoints = [edited] };

			Assert.AreNotEqual(original, RemoteTarget.ForProfile(editedProfile, edited), $"{edited.Host}:{edited.Port} {edited.UserName}");
		}
	}

	[TestMethod]
	public void An_endpoint_that_was_edited_to_go_through_another_server_is_another_login()
	{
		SshEndpoint direct = Endpoint();
		EndpointRef firstJump = new(Guid.NewGuid(), Guid.NewGuid());
		EndpointRef otherJump = new(Guid.NewGuid(), Guid.NewGuid());
		HostProfile profile = Profile(endpoints: direct);

		RemoteTarget straight = RemoteTarget.ForProfile(profile, direct);
		RemoteTarget viaFirst = RemoteTarget.ForProfile(profile with { Endpoints = [direct with { JumpHost = firstJump }] }, direct with { JumpHost = firstJump });
		RemoteTarget viaOther = RemoteTarget.ForProfile(profile with { Endpoints = [direct with { JumpHost = otherJump }] }, direct with { JumpHost = otherJump });
		RemoteTarget viaFirstAgain = RemoteTarget.ForProfile(profile with { Endpoints = [direct with { JumpHost = firstJump }] }, direct with { JumpHost = firstJump });
		RemoteTarget viaNothing = RemoteTarget.ForProfile(profile with { Endpoints = [direct with { JumpHost = default(EndpointRef) }] }, direct with { JumpHost = default(EndpointRef) });

		Assert.AreNotEqual(straight, viaFirst, "a connection through a jump host is not the connection that goes straight");
		Assert.AreNotEqual(viaFirst, viaOther, "nor is it one through another jump host");
		Assert.AreEqual(viaFirst, viaFirstAgain);
		Assert.AreEqual(straight, viaNothing, "an empty reference is no jump host");
	}

	[TestMethod]
	public void The_name_of_the_host_is_compared_without_regard_to_case_and_spaces()
	{
		SshEndpoint endpoint = Endpoint(host: "Server.Example");
		HostProfile profile = Profile(endpoints: endpoint);
		SshEndpoint shouted = endpoint with { Host = "  SERVER.EXAMPLE " };

		Assert.AreEqual(RemoteTarget.ForProfile(profile, endpoint), RemoteTarget.ForProfile(profile with { Endpoints = [shouted] }, shouted));
	}

	[TestMethod]
	public void An_endpoint_without_a_host_uses_the_address_of_the_profile()
	{
		SshEndpoint withHost = Endpoint(host: "server.example");
		SshEndpoint withoutHost = withHost with { Host = null };
		HostProfile profile = Profile(endpoints: withHost);

		Assert.AreEqual(RemoteTarget.ForProfile(profile, withHost), RemoteTarget.ForProfile(profile with { Endpoints = [withoutHost] }, withoutHost));
	}

	[TestMethod]
	public void The_name_is_the_name_of_the_profile_and_of_the_endpoint_when_it_has_one()
	{
		SshEndpoint named = Endpoint(name: "backup");
		SshEndpoint unnamed = Endpoint(name: null);
		SshEndpoint blank = Endpoint(name: "  ");
		HostProfile profile = Profile(name: "Production", endpoints: [named, unnamed, blank]);

		Assert.AreEqual("Production (backup)", RemoteTarget.ForProfile(profile, named).DisplayName);
		Assert.AreEqual("Production", RemoteTarget.ForProfile(profile, unnamed).DisplayName);
		Assert.AreEqual("Production", RemoteTarget.ForProfile(profile, blank).DisplayName);
		Assert.AreEqual("Production (backup)", RemoteTarget.ForProfile(profile, named).ToString());
	}

	[TestMethod]
	public void An_endpoint_that_is_not_the_profiles_is_refused()
	{
		HostProfile profile = Profile(endpoints: Endpoint());

		ArgumentException failure = Assert.Throws<ArgumentException>(() => RemoteTarget.ForProfile(profile, Endpoint()));

		Assert.AreEqual("endpoint", failure.ParamName);
	}

	[TestMethod]
	public void Arguments_are_checked()
	{
		SshEndpoint endpoint = Endpoint();

		Assert.Throws<ArgumentNullException>(() => RemoteTarget.ForProfile(null!, endpoint));
		Assert.Throws<ArgumentNullException>(() => RemoteTarget.ForProfile(Profile(endpoints: endpoint), (SshEndpoint)null!));
		Assert.Throws<ArgumentNullException>(() => RemoteTarget.ForProfile(Profile(endpoints: endpoint), (FtpEndpoint)null!));
		Assert.Throws<ArgumentNullException>(() => RemoteTarget.ForUrl(null!));
	}

	// ---- Addresses ----

	[TestMethod]
	public void The_folder_in_an_address_is_not_part_of_the_login()
	{
		RemoteTarget home = RemoteTarget.ForUrl(RemoteUrl.CreateSftp("server.example", 22, "root"));
		RemoteTarget deep = RemoteTarget.ForUrl(RemoteUrl.CreateSftp("server.example", 22, "root", "/var/www/site"));

		Assert.AreEqual(home, deep);
	}

	[TestMethod]
	public void Another_user_port_or_host_in_an_address_is_another_login()
	{
		RemoteTarget baseline = RemoteTarget.ForUrl(RemoteUrl.CreateSftp("server.example", 22, "root"));

		Assert.AreNotEqual(baseline, RemoteTarget.ForUrl(RemoteUrl.CreateSftp("server.example", 22, "admin")));
		Assert.AreNotEqual(baseline, RemoteTarget.ForUrl(RemoteUrl.CreateSftp("server.example", 2222, "root")));
		Assert.AreNotEqual(baseline, RemoteTarget.ForUrl(RemoteUrl.CreateSftp("other.example", 22, "root")));
	}

	[TestMethod]
	public void User_names_are_compared_as_written_because_a_server_tells_Root_from_root()
	{
		RemoteTarget lower = RemoteTarget.ForUrl(RemoteUrl.CreateSftp("server.example", 22, "root"));
		RemoteTarget upper = RemoteTarget.ForUrl(RemoteUrl.CreateSftp("server.example", 22, "Root"));

		Assert.AreNotEqual(lower, upper);
		Assert.AreNotEqual(lower.Key, upper.Key);
		Assert.IsFalse(lower.Equals((object)upper));
	}

	[TestMethod]
	public void An_address_without_a_user_is_not_the_login_of_the_same_address_with_one()
	{
		Assert.AreNotEqual(
			RemoteTarget.ForUrl(RemoteUrl.CreateSftp("server.example")),
			RemoteTarget.ForUrl(RemoteUrl.CreateSftp("server.example", userName: "root")));
	}

	[TestMethod]
	public void Addresses_that_name_the_same_server_in_another_spelling_are_the_same_login()
	{
		Assert.AreEqual(
			RemoteTarget.ForUrl(RemoteUrl.Parse("sftp://root@Server.Example/")),
			RemoteTarget.ForUrl(RemoteUrl.Parse("sftp://root@server.example:22/srv")));
	}

	[TestMethod]
	public void The_name_of_an_address_is_the_address_without_its_folder()
	{
		RemoteTarget target = RemoteTarget.ForUrl(RemoteUrl.CreateSftp("server.example", 2222, "root", "/var/www"));

		Assert.AreEqual(RemoteUrl.CreateSftp("server.example", 2222, "root").ToString(), target.DisplayName);
		Assert.DoesNotContain("www", target.DisplayName, StringComparison.Ordinal);
		Assert.AreEqual(target.DisplayName, target.ToString());
	}

	[TestMethod]
	public void A_profile_and_an_address_are_never_the_same_login()
	{
		SshEndpoint endpoint = Endpoint();
		HostProfile profile = Profile(endpoints: endpoint);

		Assert.AreNotEqual(RemoteTarget.ForProfile(profile, endpoint), RemoteTarget.ForUrl(RemoteUrl.CreateSftp("server.example", 22, "root")));
	}

	// ---- The address of the server of a login ----

	[TestMethod]
	[DataRow("Server.Example", 22, "root", "sftp://root@server.example", DisplayName = "the host in its canonical form, and no port that is the default")]
	[DataRow("  server.example ", 2222, "admin", "sftp://admin@server.example:2222", DisplayName = "another port")]
	[DataRow("server.example", 22, null, "sftp://server.example", DisplayName = "no user")]
	[DataRow("server.example", 22, "  ", "sftp://server.example", DisplayName = "a blank user is no user")]
	[DataRow("::1", 2200, "root", "sftp://root@[::1]:2200", DisplayName = "an IPv6 address")]
	public void The_server_address_of_a_saved_login_names_its_host_port_and_user_and_leads_back_to_the_login(string host, int port, string? user, string expected)
	{
		SshEndpoint endpoint = Endpoint(host: host, port: port, user: user);
		HostProfile profile = Profile(endpoints: endpoint);
		RemoteTarget target = RemoteTarget.ForProfile(profile, endpoint);

		RemoteUrl url = target.ToServerUrl();

		Assert.AreEqual(expected, url.ToString());
		Assert.IsNull(url.Path, "the folder of an address is not part of the login");
		Assert.AreEqual(target, RemoteTargets.Resolve(RemoteUrl.Parse(url.ToString()), [profile]), "the address of a login is read back as that login");
	}

	[TestMethod]
	public void The_server_address_of_an_endpoint_without_a_host_is_that_of_the_address_of_the_profile()
	{
		SshEndpoint endpoint = Endpoint(host: "server.example") with { Host = null };
		HostProfile profile = Profile(endpoints: endpoint);

		Assert.AreEqual("sftp://root@server.example", RemoteTarget.ForProfile(profile, endpoint).ToServerUrl().ToString());
	}

	[TestMethod]
	public void The_server_address_of_a_typed_address_is_the_address_without_its_folder_and_leads_back_to_the_login()
	{
		RemoteTarget target = RemoteTarget.ForUrl(RemoteUrl.Parse("sftp://root@Server.Example:2200/var/www/site"));

		RemoteUrl url = target.ToServerUrl();

		Assert.AreEqual("sftp://root@server.example:2200", url.ToString());
		Assert.AreEqual(target, RemoteTargets.Resolve(url, []));
	}

	[TestMethod]
	public void A_saved_login_whose_address_cannot_be_written_has_no_server_address()
	{
		SshEndpoint endpoint = Endpoint(host: "not a host name");
		HostProfile profile = Profile(endpoints: endpoint);

		_ = RemoteTarget.ForProfile(profile, endpoint);

		Assert.Throws<ArgumentException>(() => RemoteTarget.ForProfile(profile, endpoint).ToServerUrl());
	}
}
