// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Globalization;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;

namespace FilenQ.Databases;

/// <summary>The PostgreSQL endpoints of a host, and how a list or a tab names them.</summary>
public static class PostgreSqlEndpoints
{
	/// <summary>The port of PostgreSQL, which a new endpoint starts with.</summary>
	public const int DefaultPort = 5432;

	/// <summary>The PostgreSQL endpoints of a host, in the order the host keeps them.</summary>
	public static ImmutableArray<PostgreSqlEndpoint> Of(HostProfile profile)
	{
		ArgumentNullException.ThrowIfNull(profile);

		return profile.Endpoints.IsDefault ? [] : [.. profile.Endpoints.OfType<PostgreSqlEndpoint>()];
	}

	/// <summary>
	/// The account, the server and the database of an endpoint, as one is used to read them: <c>user@host:port/database</c>, with the port when it is not the usual one and
	/// without the parts that are not set. The server is the address that the endpoint names, or the address of the host; with a tunnel it is the address as the SSH server sees it.
	/// </summary>
	public static string Address(HostProfile profile, PostgreSqlEndpoint endpoint)
	{
		ArgumentNullException.ThrowIfNull(profile);
		ArgumentNullException.ThrowIfNull(endpoint);

		string host = endpoint.Host ?? profile.Address;
		string text = host.Contains(':', StringComparison.Ordinal) ? $"[{host}]" : host;

		if (endpoint.Port != DefaultPort)
			text = string.Create(CultureInfo.InvariantCulture, $"{text}:{endpoint.Port}");

		if (!string.IsNullOrWhiteSpace(endpoint.Database))
			text = $"{text}/{endpoint.Database.Trim()}";

		return string.IsNullOrWhiteSpace(endpoint.UserName) ? text : $"{endpoint.UserName.Trim()}@{text}";
	}

	/// <summary>What a list shows for an endpoint: its name and, in brackets, <see cref="Address"/>; without a name, just the address.</summary>
	public static string Label(HostProfile profile, PostgreSqlEndpoint endpoint)
	{
		string address = Address(profile, endpoint);

		return string.IsNullOrWhiteSpace(endpoint.Name) ? address : $"{endpoint.Name.Trim()} ({address})";
	}

	/// <summary>What a SQL tab of an endpoint is called: the database and the host, <c>database @ host</c>; the host alone when the endpoint names no database.</summary>
	public static string TabTitle(HostProfile profile, PostgreSqlEndpoint endpoint)
	{
		ArgumentNullException.ThrowIfNull(profile);
		ArgumentNullException.ThrowIfNull(endpoint);

		return string.IsNullOrWhiteSpace(endpoint.Database) ? profile.Name : $"{endpoint.Database.Trim()} @ {profile.Name}";
	}
}
