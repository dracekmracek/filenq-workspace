// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;

namespace FilenQ.Remote.Tests;

/// <summary>What a connection is planned from: which folder is shown first, and when there is none to show (a session that the registry opens leaves navigation to its caller).</summary>
[TestClass]
public sealed class RemoteConnectorPlanTests
{
	private static (HostProfile Profile, SshEndpoint Endpoint) Profile(string? folder)
	{
		SshEndpoint endpoint = new()
		{
			Id = Guid.NewGuid(),
			Host = "server.example",
			Port = 2222,
			UserName = "root",
			Authentication = SshAuthMethod.Password,
			DefaultRemoteFolder = folder,
		};

		return (new HostProfile { Id = Guid.NewGuid(), Name = "Production", Address = "server.example", Endpoints = [endpoint] }, endpoint);
	}

	[TestMethod]
	public void The_folder_in_an_address_is_the_folder_to_show_when_the_connection_wants_one()
	{
		RemoteUrl url = RemoteUrl.CreateSftp("server.example", 2222, "root", "/var/www");

		Assert.AreEqual("/var/www", RemoteConnector.CreatePlan(url, withStartFolder: true).StartFolder);
		Assert.IsNull(RemoteConnector.CreatePlan(url, withStartFolder: false).StartFolder, "a session for the registry has no folder to show");
		Assert.IsNull(RemoteConnector.CreatePlan(RemoteUrl.CreateSftp("server.example", 2222, "root"), withStartFolder: true).StartFolder, "an address without a folder names none");
	}

	[TestMethod]
	public void The_default_folder_of_an_endpoint_is_the_folder_to_show_when_the_connection_wants_one()
	{
		(HostProfile profile, SshEndpoint endpoint) = Profile("/srv/app");

		Assert.AreEqual("/srv/app", RemoteConnector.CreatePlan(profile, endpoint, withStartFolder: true).StartFolder);
		Assert.IsNull(RemoteConnector.CreatePlan(profile, endpoint, withStartFolder: false).StartFolder, "a session for the registry has no folder to show");
	}

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow("   ")]
	public void A_blank_default_folder_is_no_folder(string? folder)
	{
		(HostProfile profile, SshEndpoint endpoint) = Profile(folder);

		Assert.IsNull(RemoteConnector.CreatePlan(profile, endpoint, withStartFolder: true).StartFolder);
	}

	[TestMethod]
	public void An_endpoint_without_a_host_is_planned_at_the_address_of_the_profile()
	{
		(HostProfile profile, SshEndpoint endpoint) = Profile(null);
		SshEndpoint inheriting = endpoint with { Host = null };
		HostProfile inheritingProfile = new() { Id = profile.Id, Name = profile.Name, Address = "profile.example", Endpoints = [inheriting] };

		Assert.AreEqual(new HostEndpoint("profile.example", 2222), RemoteConnector.CreatePlan(inheritingProfile, inheriting, withStartFolder: false).Address);
	}

	[TestMethod]
	public void The_plan_of_an_endpoint_carries_what_the_endpoint_says()
	{
		(HostProfile profile, SshEndpoint endpoint) = Profile("/srv/app");

		RemoteConnector.Plan plan = RemoteConnector.CreatePlan(profile, endpoint with { HostKeyPin = "  ", UserName = "  " }, withStartFolder: true);

		Assert.AreEqual("Production", plan.ProfileName);
		Assert.AreEqual(new HostEndpoint("server.example", 2222), plan.Address);
		Assert.IsNull(plan.HostKeyPin, "a blank pin is no pin");
		Assert.IsNull(plan.UserName, "a blank user name is none");
		Assert.AreEqual(SshAuthMethod.Password, plan.Authentication);
	}
}
