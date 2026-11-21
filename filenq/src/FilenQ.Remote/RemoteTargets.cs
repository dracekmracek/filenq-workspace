// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics.CodeAnalysis;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;

namespace FilenQ.Remote;

/// <summary>
/// Connects an address that was typed (or followed) to the saved host that describes the same server, so that the login of a saved host (its key
/// file, its pinned host key, its old-algorithm opt-in, its saved password) is used when somebody opens the address of that host.
/// </summary>
public static class RemoteTargets
{
	/// <summary>The login that an address names: the saved SSH endpoint that matches it (<see cref="TryFind"/>), or else the address itself.</summary>
	public static RemoteTarget Resolve(SftpUrl url, IEnumerable<HostProfile> profiles)
	{
		ArgumentNullException.ThrowIfNull(url);
		ArgumentNullException.ThrowIfNull(profiles);

		return TryFind(url, profiles, out HostProfile? profile, out SshEndpoint? endpoint)
			? RemoteTarget.ForProfile(profile, endpoint)
			: RemoteTarget.ForUrl(url);
	}

	/// <summary>
	/// Finds the SSH endpoint of a saved profile that an address names. The host is compared in its canonical form (the rule of <see cref="HostAddress"/>, which the
	/// address uses as well), the port exactly, and the user name exactly (case matters on the server). An address with a user name matches only an endpoint with that
	/// user. An address without one matches an endpoint when that is the only candidate, or when all candidates have the same user: with several different users
	/// the address does not say which one is meant, so nothing matches and the person is asked. When several profiles describe the same login, the one whose name
	/// sorts first wins, so the choice does not depend on the order of the list.
	/// </summary>
	public static bool TryFind(SftpUrl url, IEnumerable<HostProfile> profiles, [NotNullWhen(true)] out HostProfile? profile, [NotNullWhen(true)] out SshEndpoint? endpoint)
	{
		ArgumentNullException.ThrowIfNull(url);
		ArgumentNullException.ThrowIfNull(profiles);

		List<(HostProfile Profile, SshEndpoint Endpoint)> matches = [];

		foreach (HostProfile candidate in profiles)
		{
			foreach (ProfileEndpoint item in candidate.Endpoints)
			{
				if (item is SshEndpoint ssh && Describes(url, candidate, ssh))
					matches.Add((candidate, ssh));
			}
		}

		if (matches.Count == 0)
		{
			profile = null;
			endpoint = null;

			return false;
		}

		if (url.UserName is null && matches.Select(match => string.IsNullOrWhiteSpace(match.Endpoint.UserName) ? string.Empty : match.Endpoint.UserName).Distinct(StringComparer.Ordinal).Count() > 1)
		{
			profile = null;
			endpoint = null;

			return false;
		}

		(profile, endpoint) = matches
			.OrderBy(match => match.Profile.Name, StringComparer.OrdinalIgnoreCase)
			.ThenBy(match => match.Profile.Name, StringComparer.Ordinal)
			.ThenBy(match => match.Profile.Id)
			.ThenBy(match => match.Endpoint.Id)
			.First();

		return true;
	}

	/// <summary>The address of an SSH endpoint, with the user it logs in as and, when given, a folder.</summary>
	/// <exception cref="ArgumentException">The address or the port of the endpoint is not valid (a profile that passed validation has none).</exception>
	public static SftpUrl ToUrl(HostProfile profile, SshEndpoint endpoint, string? path = null)
	{
		ArgumentNullException.ThrowIfNull(profile);
		ArgumentNullException.ThrowIfNull(endpoint);

		return SftpUrl.Create(endpoint.Host ?? profile.Address, endpoint.Port, string.IsNullOrWhiteSpace(endpoint.UserName) ? null : endpoint.UserName, path);
	}

	private static bool Describes(SftpUrl url, HostProfile profile, SshEndpoint endpoint)
	{
		if (endpoint.Port != url.Port)
			return false;

		if (!HostAddress.TryNormalize(endpoint.Host ?? profile.Address, out string? host, out _) || !string.Equals(host, url.Host, StringComparison.Ordinal))
			return false;

		return url.UserName is null || string.Equals(url.UserName, endpoint.UserName, StringComparison.Ordinal);
	}
}
