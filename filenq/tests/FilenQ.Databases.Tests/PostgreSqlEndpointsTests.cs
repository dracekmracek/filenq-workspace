// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;

namespace FilenQ.Databases.Tests;

/// <summary>How the PostgreSQL endpoints of a host are found, shown in a list, named in a tab, and looked up again from what a tab keeps.</summary>
[TestClass]
public sealed class PostgreSqlEndpointsTests
{
	[TestMethod]
	public void The_endpoints_of_a_host_are_its_postgresql_endpoints_in_the_order_the_host_keeps_them()
	{
		PostgreSqlEndpoint first = Endpoint("first");
		PostgreSqlEndpoint second = Endpoint("second");
		HostProfile host = Host(new SshEndpoint { Id = HostProfile.NewId(), Port = 22 }, first, new RdpEndpoint { Id = HostProfile.NewId(), Port = 3389 }, second, new SqlServerEndpoint { Id = HostProfile.NewId(), Port = 1433 });

		PostgreSqlEndpoint[] found = [.. PostgreSqlEndpoints.Of(host)];

		Assert.HasCount(2, found);
		Assert.AreSame(first, found[0]);
		Assert.AreSame(second, found[1]);
	}

	[TestMethod]
	public void A_host_without_a_list_of_endpoints_has_no_postgresql_endpoints()
		=> Assert.IsEmpty(PostgreSqlEndpoints.Of(Host() with { Endpoints = default }));

	[TestMethod]
	[DataRow("db", 5432, "app", "appdb", "app@db/appdb")]
	[DataRow("db", 6432, "app", "appdb", "app@db:6432/appdb")]
	[DataRow("db", 5432, null, "appdb", "db/appdb")]
	[DataRow("db", 5432, "app", null, "app@db")]
	[DataRow("db", 5432, "  app ", " appdb ", "app@db/appdb")]
	[DataRow("db", 5432, null, null, "db")]
	[DataRow("db", 5432, "   ", "appdb", "db/appdb")]
	[DataRow("db", 5432, "app", "   ", "app@db")]
	[DataRow("fe80::1", 5432, "app", "appdb", "app@[fe80::1]/appdb")]
	[DataRow("fe80::1", 5433, "app", "appdb", "app@[fe80::1]:5433/appdb")]
	public void The_address_of_an_endpoint_reads_as_account_server_port_and_database(string host, int port, string? user, string? database, string expected)
	{
		HostProfile profile = Host() with { Address = host };
		PostgreSqlEndpoint endpoint = Endpoint(null) with { Port = port, UserName = user, Database = database! };

		Assert.AreEqual(expected, PostgreSqlEndpoints.Address(profile, endpoint));
	}

	[TestMethod]
	public void The_address_of_an_endpoint_that_names_its_own_server_is_that_server_and_not_the_host()
	{
		PostgreSqlEndpoint endpoint = Endpoint(null) with { Host = "10.0.0.5", UserName = "app", Database = "appdb" };

		Assert.AreEqual("app@10.0.0.5/appdb", PostgreSqlEndpoints.Address(Host(), endpoint));
	}

	[TestMethod]
	public void A_list_shows_the_name_and_the_address_or_just_the_address()
	{
		HostProfile host = Host();

		Assert.AreEqual("reports (app@db.example.test/appdb)", PostgreSqlEndpoints.Label(host, Endpoint(" reports ")));
		Assert.AreEqual("app@db.example.test/appdb", PostgreSqlEndpoints.Label(host, Endpoint(null)));
		Assert.AreEqual("app@db.example.test/appdb", PostgreSqlEndpoints.Label(host, Endpoint("  ")));
	}

	[TestMethod]
	public void A_tab_is_called_after_the_database_and_the_host()
	{
		Assert.AreEqual("appdb @ db-host", PostgreSqlEndpoints.TabTitle(Host(), Endpoint(null)));
		Assert.AreEqual("appdb @ db-host", PostgreSqlEndpoints.TabTitle(Host(), Endpoint("reports") with { Database = " appdb " }));
		Assert.AreEqual("db-host", PostgreSqlEndpoints.TabTitle(Host(), Endpoint(null) with { Database = " " }));
	}

	[TestMethod]
	public void A_tab_that_keeps_identities_finds_the_host_and_the_endpoint_it_belongs_to_even_after_they_were_renamed()
	{
		PostgreSqlEndpoint wanted = Endpoint("reports");
		PostgreSqlEndpoint other = Endpoint("other");
		HostProfile host = Host(other, wanted);
		HostProfile unrelated = Host() with { Id = HostProfile.NewId(), Name = "unrelated" };
		SqlTabTarget target = new(host.Id, wanted.Id, "reports @ before the rename");

		bool found = SqlTargetLookup.TryFind([unrelated, host with { Name = "renamed" }], target, out SqlTargetFound? result, out _);

		Assert.IsTrue(found);
		Assert.IsNotNull(result);
		Assert.AreEqual("renamed", result.Profile.Name);
		Assert.AreSame(wanted, result.Endpoint);
	}

	[TestMethod]
	public void A_tab_whose_host_is_gone_says_the_host_is_gone()
	{
		PostgreSqlEndpoint wanted = Endpoint("reports");
		HostProfile host = Host(wanted);

		bool found = SqlTargetLookup.TryFind([Host() with { Id = HostProfile.NewId(), Name = "unrelated" }], new SqlTabTarget(host.Id, wanted.Id), out SqlTargetFound? result, out SqlTargetProblem problem);

		Assert.IsFalse(found);
		Assert.IsNull(result);
		Assert.AreEqual(SqlTargetProblem.ProfileGone, problem);
	}

	[TestMethod]
	public void A_tab_whose_endpoint_is_gone_or_is_an_endpoint_of_another_kind_says_the_endpoint_is_gone()
	{
		SqlServerEndpoint sqlServer = new() { Id = HostProfile.NewId(), Port = 1433 };
		HostProfile host = Host(Endpoint("reports"), sqlServer);

		foreach (Guid endpointId in new[] { Guid.NewGuid(), sqlServer.Id })
		{
			bool found = SqlTargetLookup.TryFind([host], new SqlTabTarget(host.Id, endpointId), out SqlTargetFound? result, out SqlTargetProblem problem);

			Assert.IsFalse(found);
			Assert.IsNull(result);
			Assert.AreEqual(SqlTargetProblem.EndpointGone, problem);
		}
	}

	[TestMethod]
	public void No_hosts_at_all_means_the_host_is_gone()
	{
		bool found = SqlTargetLookup.TryFind([], new SqlTabTarget(Guid.NewGuid(), Guid.NewGuid()), out _, out SqlTargetProblem problem);

		Assert.IsFalse(found);
		Assert.AreEqual(SqlTargetProblem.ProfileGone, problem);
	}

	private static HostProfile Host(params ProfileEndpoint[] endpoints)
		=> new() { Id = HostProfile.NewId(), Name = "db-host", Address = "db.example.test", Endpoints = [.. endpoints] };

	private static PostgreSqlEndpoint Endpoint(string? name)
		=> new() { Id = HostProfile.NewId(), Name = name, Port = 5432, UserName = "app", Database = "appdb" };
}
