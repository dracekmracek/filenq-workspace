// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Reflection;
using System.Text.Json.Serialization;
using FilenQ.Profiles.Endpoints;
using FilenQ.Workspace.Binding;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

[TestClass]
public sealed class TileEndpointKindsTests
{
	[TestMethod]
	public void Each_tool_works_on_the_endpoints_that_its_session_needs_and_the_preferred_kind_comes_first()
	{
		CollectionAssert.AreEqual(new[] { "ssh", "ftp" }, TileEndpointKinds.For(TileKind.Files).ToArray());
		CollectionAssert.AreEqual(new[] { "ssh" }, TileEndpointKinds.For(TileKind.Terminal).ToArray());
		CollectionAssert.AreEqual(new[] { "postgresql" }, TileEndpointKinds.For(TileKind.Sql).ToArray());
		CollectionAssert.AreEqual(new[] { "rdp" }, TileEndpointKinds.For(TileKind.RemoteDesktop).ToArray());
	}

	[TestMethod]
	[DataRow(TileKind.Empty)]
	[DataRow(TileKind.Hosts)]
	[DataRow(TileKind.Transfers)]
	public void A_tool_that_has_no_host_works_on_no_endpoint(TileKind kind)
		=> Assert.IsTrue(TileEndpointKinds.For(kind).IsEmpty);

	[TestMethod]
	public void Exactly_the_tools_that_work_on_a_host_have_endpoints()
	{
		foreach (TileKindInfo info in TileKinds.All)
			Assert.AreEqual(info.Host != HostUse.Never, !TileEndpointKinds.For(info.Kind).IsEmpty, info.Name);
	}

	[TestMethod]
	public void A_kind_that_is_not_a_kind_of_tile_is_refused()
	{
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => TileEndpointKinds.For((TileKind)42));
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => TileEndpointKinds.Serves((TileKind)(-1), H.Ssh(1)));
		Assert.ThrowsExactly<ArgumentNullException>(() => TileEndpointKinds.Serves(TileKind.Files, null!));
	}

	[TestMethod]
	public void Serves_says_whether_the_tool_can_work_on_the_endpoint()
	{
		ProfileEndpoint[] endpoints = [H.Ssh(1), H.Ftp(2), H.Postgres(3), H.SqlServer(4), H.Rdp(5), H.Tunnel(6, 1)];
		(TileKind Kind, string[] Served)[] expected =
		[
			(TileKind.Files, ["ssh", "ftp"]),
			(TileKind.Terminal, ["ssh"]),
			(TileKind.Sql, ["postgresql"]),
			(TileKind.RemoteDesktop, ["rdp"]),
			(TileKind.Empty, []),
			(TileKind.Hosts, []),
			(TileKind.Transfers, []),
		];

		foreach ((TileKind kind, string[] served) in expected)
		{
			foreach (ProfileEndpoint endpoint in endpoints)
				Assert.AreEqual(served.Contains(endpoint.Kind), TileEndpointKinds.Serves(kind, endpoint), kind + " " + endpoint.Kind);
		}
	}

	[TestMethod]
	public void Every_kind_of_endpoint_that_a_profile_can_hold_is_either_worked_on_by_a_tool_or_said_to_be_unused()
	{
		string[] kinds = KindsOfAllEndpoints();
		string[] used = TileKinds.All.SelectMany(info => TileEndpointKinds.For(info.Kind)).Distinct().ToArray();

		Assert.AreEqual(6, kinds.Length, "A kind of endpoint was added or removed: say which tool works on it, or that none does.");

		foreach (string kind in kinds)
			Assert.AreEqual(1, (used.Contains(kind) ? 1 : 0) + (TileEndpointKinds.Unused.Contains(kind) ? 1 : 0), kind);

		foreach (string kind in used.Concat(TileEndpointKinds.Unused))
			Assert.IsTrue(kinds.Contains(kind), kind + " is not a kind of endpoint of a profile.");
	}

	/// <summary>The kinds that the file of profiles names, from the attributes that the endpoint type carries: the set is closed, and a new member is a new attribute.</summary>
	private static string[] KindsOfAllEndpoints()
		=> [.. typeof(ProfileEndpoint).GetCustomAttributes<JsonDerivedTypeAttribute>().Select(attribute => (string)attribute.TypeDiscriminator!)];
}
