// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Workspace.Binding;

namespace FilenQ.Workspace.Tests;

/// <summary>What the tests of the binding share: host profiles with the endpoints that a test names, and identities that are easy to read in a failure.</summary>
internal static class H
{
	/// <summary>An identity that is made of a number, so that a failure says which one it was: <c>0000000a-0000-0000-0000-000000000000</c> is 10.</summary>
	public static Guid G(int number)
		=> new(number, 0, 0, [0, 0, 0, 0, 0, 0, 0, 0]);

	public static HostProfile Host(int number, HostEnvironment environment = HostEnvironment.Unspecified, params ProfileEndpoint[] endpoints)
		=> new()
		{
			Id = G(number),
			Name = "host-" + number,
			Address = "host" + number + ".example.test",
			Environment = environment,
			Endpoints = [.. endpoints],
		};

	public static SshEndpoint Ssh(int number)
		=> new() { Id = G(number) };

	public static FtpEndpoint Ftp(int number)
		=> new() { Id = G(number) };

	public static PostgreSqlEndpoint Postgres(int number, string database = "app")
		=> new() { Id = G(number), Database = database };

	public static SqlServerEndpoint SqlServer(int number)
		=> new() { Id = G(number) };

	public static RdpEndpoint Rdp(int number)
		=> new() { Id = G(number) };

	public static TunnelEndpoint Tunnel(int number, int via)
		=> new() { Id = G(number), Via = new EndpointRef(G(1), G(via)) };

	public static HostDirectory Directory(params HostProfile[] hosts)
		=> new(hosts);

	public static ImmutableArray<ProfileEndpoint> Endpoints(params ProfileEndpoint[] endpoints)
		=> [.. endpoints];
}
