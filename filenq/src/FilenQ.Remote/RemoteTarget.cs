// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using FilenQ.Connections.HostKeys;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;

namespace FilenQ.Remote;

/// <summary>
/// One login to one server: an SSH endpoint of a saved profile, or an address that was typed. Two targets with the same <see cref="Key"/> are the same
/// login, so they share their connection and what the person typed for it. The folder in an address is not part of the login.
/// </summary>
public sealed class RemoteTarget : IEquatable<RemoteTarget>
{
	private RemoteTarget(string key, string displayName, HostEndpoint? server, HostProfile? profile, SshEndpoint? endpoint, SftpUrl? url)
	{
		Key = key;
		DisplayName = displayName;
		Server = server;
		Profile = profile;
		ProfileEndpoint = endpoint;
		Url = url;
	}

	/// <summary>What identifies the login; it contains no secret.</summary>
	public string Key { get; }

	/// <summary>A name for lists and messages: the profile's name, or the address without its folder.</summary>
	public string DisplayName { get; }

	/// <summary>
	/// The host and port of the server, which is how the stores of trusted host keys and certificates know it. <see langword="null"/> for a saved endpoint whose address is not valid
	/// (a profile that passed validation has none); connecting to it fails with <see cref="RemoteConnectionFailure.InvalidProfile"/>.
	/// </summary>
	public HostEndpoint? Server { get; }

	internal HostProfile? Profile { get; }

	internal SshEndpoint? ProfileEndpoint { get; }

	internal SftpUrl? Url { get; }

	/// <summary>The login that an SSH endpoint of a saved profile describes.</summary>
	/// <exception cref="ArgumentException"><paramref name="endpoint"/> is not an endpoint of <paramref name="profile"/>.</exception>
	public static RemoteTarget ForProfile(HostProfile profile, SshEndpoint endpoint)
	{
		ArgumentNullException.ThrowIfNull(profile);
		ArgumentNullException.ThrowIfNull(endpoint);

		if (!profile.Endpoints.Any(candidate => candidate.Id == endpoint.Id))
			throw new ArgumentException("The endpoint does not belong to the profile.", nameof(endpoint));

		// The address, the user and the jump host belong to the key: a profile that was edited to point somewhere else, or to go through another server, is another login.
		string host = (endpoint.Host ?? profile.Address).Trim().ToLowerInvariant();
		string via = endpoint.JumpHost is { IsEmpty: false } jump ? string.Create(CultureInfo.InvariantCulture, $":via:{jump.ProfileId:N}:{jump.EndpointId:N}") : string.Empty;
		string key = string.Create(CultureInfo.InvariantCulture, $"profile:{profile.Id:N}:{endpoint.Id:N}:{host}:{endpoint.Port}:{endpoint.UserName}{via}");
		string name = string.IsNullOrWhiteSpace(endpoint.Name) ? profile.Name : $"{profile.Name} ({endpoint.Name})";

		return new RemoteTarget(key, name, TryCreateServer(host, endpoint.Port), profile, endpoint, url: null);
	}

	/// <summary>The login that an address describes. There is no profile, so the person is asked for the password (and for the user name when the address has none).</summary>
	public static RemoteTarget ForUrl(SftpUrl url)
	{
		ArgumentNullException.ThrowIfNull(url);

		string key = string.Create(CultureInfo.InvariantCulture, $"url:{url.UserName}@{url.Endpoint}");

		return new RemoteTarget(key, url.WithPath(null).ToString(), url.Endpoint, profile: null, endpoint: null, url);
	}

	/// <summary>The address of the server of this login, with its user (when it has one) and port, and no folder: what <see cref="RemoteTargets.Resolve"/> turns back into this login.</summary>
	/// <exception cref="ArgumentException">The address or the port of a saved endpoint is not valid (a profile that passed validation has none).</exception>
	internal SftpUrl ToServerUrl()
		=> Url is { } url
			? url.WithPath(null)
			: RemoteTargets.ToUrl(Profile ?? throw new InvalidOperationException("A target has an address or a profile."), ProfileEndpoint ?? throw new InvalidOperationException("A target of a profile has an endpoint."));

	private static HostEndpoint? TryCreateServer(string host, int port)
	{
		if (port is < 1 or > 65535 || !HostAddress.TryNormalize(host, out string? normalized, out _))
			return null;

		try
		{
			return new HostEndpoint(normalized, port);
		}
		catch (ArgumentException)
		{
			return null;
		}
	}

	public bool Equals(RemoteTarget? other)
		=> other is not null && string.Equals(Key, other.Key, StringComparison.Ordinal);

	public override bool Equals(object? obj)
		=> Equals(obj as RemoteTarget);

	public override int GetHashCode()
		=> StringComparer.Ordinal.GetHashCode(Key);

	public override string ToString()
		=> DisplayName;
}
