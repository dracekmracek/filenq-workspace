// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics.CodeAnalysis;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;

namespace FilenQ.Databases;

/// <summary>Why the host or the endpoint of a SQL tab was not found.</summary>
public enum SqlTargetProblem
{
	/// <summary>The saved host was removed after the tab was saved.</summary>
	ProfileGone,

	/// <summary>The host is there, but it has no PostgreSQL endpoint with the identity of the tab: it was removed, or it is an endpoint of another kind.</summary>
	EndpointGone,
}

/// <summary>The host and the endpoint that a SQL tab belongs to, as the saved hosts have them now.</summary>
public sealed record SqlTargetFound(HostProfile Profile, PostgreSqlEndpoint Endpoint);

/// <summary>Finds what a SQL tab is about among the saved hosts. A tab keeps identities, not addresses, so a host that was renamed or an endpoint that was edited is still found.</summary>
public static class SqlTargetLookup
{
	/// <summary>Looks for the host and the PostgreSQL endpoint of <paramref name="target"/>.</summary>
	/// <param name="profiles">The saved hosts.</param>
	/// <param name="target">What the tab keeps.</param>
	/// <param name="found">What was found; <see langword="null"/> when not.</param>
	/// <param name="problem">Why not, when nothing was found.</param>
	public static bool TryFind(IEnumerable<HostProfile> profiles, SqlTabTarget target, [NotNullWhen(true)] out SqlTargetFound? found, out SqlTargetProblem problem)
	{
		ArgumentNullException.ThrowIfNull(profiles);
		ArgumentNullException.ThrowIfNull(target);

		found = null;
		problem = SqlTargetProblem.ProfileGone;

		HostProfile? profile = profiles.FirstOrDefault(candidate => candidate.Id == target.ProfileId);

		if (profile is null)
			return false;

		PostgreSqlEndpoint? endpoint = PostgreSqlEndpoints.Of(profile).FirstOrDefault(candidate => candidate.Id == target.EndpointId);

		if (endpoint is null)
		{
			problem = SqlTargetProblem.EndpointGone;

			return false;
		}

		found = new SqlTargetFound(profile, endpoint);

		return true;
	}
}
