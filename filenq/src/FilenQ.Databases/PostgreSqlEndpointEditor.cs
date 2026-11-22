// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Secrets;
using FilenQ.Profiles.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilenQ.Databases;

/// <summary>What the form of a PostgreSQL endpoint does with the tunnel of the endpoint.</summary>
public enum PostgreSqlTunnelKind
{
	/// <summary>Leaves the tunnel as it is: none for a new endpoint, and for one that tunnels through a login of another host (which the form does not offer) that login.</summary>
	Keep = 0,

	/// <summary>The connection is made directly, without an SSH server in between.</summary>
	None,

	/// <summary>The connection is forwarded through an SSH login of the same host.</summary>
	Login,
}

/// <summary>Whether, and through which SSH login of the host, the connection to a database is forwarded.</summary>
/// <param name="Kind">What to do.</param>
/// <param name="LoginId">The identity of the SSH login of the host, for <see cref="PostgreSqlTunnelKind.Login"/>.</param>
public readonly record struct PostgreSqlTunnelInput(PostgreSqlTunnelKind Kind, Guid LoginId = default)
{
	/// <summary>Keeps the tunnel that the endpoint has.</summary>
	public static PostgreSqlTunnelInput Keep => default;

	/// <summary>No tunnel: the connection is direct.</summary>
	public static PostgreSqlTunnelInput None => new(PostgreSqlTunnelKind.None);

	/// <summary>Forwards the connection through the SSH login of the host with this identity.</summary>
	public static PostgreSqlTunnelInput Through(Guid loginId)
		=> new(PostgreSqlTunnelKind.Login, loginId);
}

/// <summary>
/// The entries of the form in which a PostgreSQL endpoint of a host is added or changed. Text is as it was typed: the profile store trims it and writes an address in its
/// canonical form. The password is asked for at every connection unless the person chooses to have it kept in the secret store (<see cref="Password"/>).
/// </summary>
public sealed record PostgreSqlEndpointInput
{
	/// <summary>Tells the endpoints of one host apart. Optional as long as the host has one PostgreSQL endpoint.</summary>
	public string? Name { get; init; }

	/// <summary>The address of the server when it is not the address of the host. Empty uses the address of the host. With a tunnel, the address as the SSH server sees it.</summary>
	public string? Host { get; init; }

	public int Port { get; init; } = PostgreSqlEndpoints.DefaultPort;

	/// <summary>The account to log in as. Required: a connection names the account, and only the password may be left to be asked for when it is made.</summary>
	public string? UserName { get; init; }

	/// <summary>The database to open. Required.</summary>
	public string? Database { get; init; }

	/// <summary>
	/// The name that the certificate of the server must carry, when it is not the address that is dialed (a server that is reached by its address, or by a name that its
	/// certificate does not list). Empty means the address. The certificate is always checked against a name; there is no way to skip that.
	/// </summary>
	public string? ServerName { get; init; }

	/// <summary>The file with the certificate authority that signed the certificate of the server, for a server that uses a private authority. Empty uses the authorities of the system.</summary>
	public string? RootCertificatePath { get; init; }

	public PostgreSqlTunnelInput Tunnel { get; init; }

	/// <summary>
	/// What to do with the password of the account: to be asked for it at every connection (the default, and what a form that has no entry for it means), or to have it kept in the
	/// secret store, with the password that was typed (empty keeps the one that is stored).
	/// </summary>
	public SecretInput Password { get; init; }

	/// <summary>The entries that describe an endpoint as it is, for a form to start from.</summary>
	public static PostgreSqlEndpointInput From(HostProfile profile, PostgreSqlEndpoint endpoint)
	{
		ArgumentNullException.ThrowIfNull(profile);
		ArgumentNullException.ThrowIfNull(endpoint);

		PostgreSqlTunnelInput tunnel = endpoint.Tunnel switch
		{
			null => PostgreSqlTunnelInput.None,
			{ IsEmpty: false } reference when reference.ProfileId == profile.Id => PostgreSqlTunnelInput.Through(reference.EndpointId),
			_ => PostgreSqlTunnelInput.Keep,
		};

		return new()
		{
			Name = endpoint.Name,
			Host = endpoint.Host,
			Port = endpoint.Port,
			UserName = endpoint.UserName,
			Database = endpoint.Database,
			ServerName = endpoint.ServerName,
			RootCertificatePath = endpoint.RootCertificatePath,
			Tunnel = tunnel,
			Password = new(endpoint.Password is not null),
		};
	}
}

/// <summary>What saving a PostgreSQL endpoint will do, worked out before anything is written.</summary>
/// <param name="Profile">The host as it will be stored: normalized, with the endpoint in place.</param>
/// <param name="Endpoint">The endpoint as it will be stored.</param>
/// <param name="Writes">The secrets to store before the host is.</param>
public sealed record PostgreSqlEndpointPlan(HostProfile Profile, PostgreSqlEndpoint Endpoint, ImmutableArray<SecretWrite> Writes);

/// <summary>An endpoint that was saved: the host as the store has it now, and the endpoint.</summary>
public sealed record PostgreSqlEndpointSaved(HostProfile Profile, PostgreSqlEndpoint Endpoint);

/// <summary>
/// Adds, changes and removes the PostgreSQL endpoints of a host. Everything a form needs that is not the form itself is here, so that it can be tested without a window: what
/// a person typed becomes an endpoint that passes the rules of the profile store, every problem is told, not only the first, and a password that is to be kept reaches the secret
/// store and no other place.
/// </summary>
/// <remarks>
/// The password is stored in the secret store, never in the profile file, which holds a reference only (<see cref="EndpointSecrets"/>). The store that is given to
/// <see cref="SaveAsync"/> must be the one the profile store was given too: the profile store deletes the password of an endpoint that was removed, and the one that a changed
/// endpoint does not keep.
/// </remarks>
public static class PostgreSqlEndpointEditor
{
	/// <summary>
	/// Works out the host as it would be stored with the endpoint of <paramref name="input"/>, and the password to store. Nothing is written.
	/// </summary>
	/// <param name="profile">The host, as it was last read from the store.</param>
	/// <param name="endpointId">The endpoint to change, or <see langword="null"/> to add one.</param>
	/// <exception cref="ArgumentException"><paramref name="endpointId"/> is not the identity of a PostgreSQL endpoint of the host.</exception>
	/// <exception cref="ProfileValidationException">The entries are not acceptable.</exception>
	public static PostgreSqlEndpointPlan Plan(HostProfile profile, Guid? endpointId, PostgreSqlEndpointInput input)
	{
		ArgumentNullException.ThrowIfNull(profile);
		ArgumentNullException.ThrowIfNull(input);

		ImmutableArray<ProfileEndpoint> endpoints = profile.Endpoints.IsDefault ? [] : profile.Endpoints;
		int index = endpointId is { } id ? IndexOf(endpoints, id) : endpoints.Length;
		PostgreSqlEndpoint? existing = endpointId is null ? null : (PostgreSqlEndpoint)endpoints[index];
		string path = $"Endpoints[{index}]";

		List<ProfileProblem> problems = [];
		List<SecretWrite> writes = [];
		EndpointRef? tunnel = PlanTunnel(profile, endpoints, existing, input.Tunnel, path, problems);

		Guid identity = existing?.Id ?? HostProfile.NewId();

		SecretRef? password = EndpointSecrets.Plan(
			new(profile.Id, identity, SecretPurpose.Password),
			true,
			existing?.Password,
			input.Password,
			$"{path}.Password",
			"password",
			problems,
			writes);

		// The connector refuses an endpoint without an account, so an endpoint that is saved without one could never be opened.
		if (string.IsNullOrWhiteSpace(input.UserName))
			problems.Add(new($"{path}.UserName", "Enter the user to log in as."));

		PostgreSqlEndpoint endpoint = (existing ?? new PostgreSqlEndpoint { Id = identity, Database = string.Empty }) with
		{
			Name = input.Name,
			Host = input.Host,
			Port = input.Port,
			UserName = input.UserName,
			Database = input.Database ?? string.Empty,
			Password = password,
			ServerName = input.ServerName,
			RootCertificatePath = input.RootCertificatePath,
			Tunnel = tunnel,
		};

		HostProfile candidate = ProfileValidator.Normalize(profile with { Endpoints = existing is null ? endpoints.Add(endpoint) : endpoints.SetItem(index, endpoint) });

		problems.AddRange(ProfileValidator.Validate(candidate));

		if (problems.Count > 0)
			throw new ProfileValidationException([.. problems]);

		return new PostgreSqlEndpointPlan(candidate, (PostgreSqlEndpoint)candidate.Endpoints[index], [.. writes]);
	}

	/// <summary>
	/// Saves an endpoint: the password that was typed is stored first, then the host is written with the endpoint in place. When the host is not saved, for whatever reason, the
	/// password is put back as it was, so that a failed save changes nothing a person can see.
	/// </summary>
	/// <param name="store">Where the hosts are kept.</param>
	/// <param name="secrets">Where the passwords are kept; the one that <paramref name="store"/> was given.</param>
	/// <param name="profile">The host, as it was last read from the store.</param>
	/// <param name="endpointId">The endpoint to change, or <see langword="null"/> to add one.</param>
	/// <exception cref="ProfileValidationException">The entries are not acceptable. Nothing was written.</exception>
	/// <exception cref="ProfileConflictException">The host was changed since <paramref name="profile"/> was read. Nothing was changed.</exception>
	/// <exception cref="SecretStoreException">The password could not be stored. Nothing was changed.</exception>
	public static async ValueTask<PostgreSqlEndpointSaved> SaveAsync(
		ProfileStore store,
		ISecretStore secrets,
		HostProfile profile,
		Guid? endpointId,
		PostgreSqlEndpointInput input,
		ILogger? logger = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(store);
		ArgumentNullException.ThrowIfNull(secrets);

		PostgreSqlEndpointPlan plan = Plan(profile, endpointId, input);
		HostProfile saved = await EndpointSecrets.CommitAsync(store, secrets, plan.Profile, plan.Writes, logger ?? NullLogger.Instance, cancellationToken).ConfigureAwait(false);

		return new PostgreSqlEndpointSaved(saved, saved.Endpoints.OfType<PostgreSqlEndpoint>().First(candidate => candidate.Id == plan.Endpoint.Id));
	}

	/// <summary>Removes an endpoint. The password that it kept, if it kept one, is deleted by the store.</summary>
	/// <exception cref="ArgumentException"><paramref name="endpointId"/> is not the identity of a PostgreSQL endpoint of the host.</exception>
	/// <exception cref="ProfileConflictException">The host was changed since <paramref name="profile"/> was read.</exception>
	public static ValueTask<HostProfile> RemoveAsync(ProfileStore store, HostProfile profile, Guid endpointId, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(store);
		ArgumentNullException.ThrowIfNull(profile);

		ImmutableArray<ProfileEndpoint> endpoints = profile.Endpoints.IsDefault ? [] : profile.Endpoints;

		return store.UpdateAsync(profile with { Endpoints = endpoints.RemoveAt(IndexOf(endpoints, endpointId)) }, cancellationToken);
	}

	private static EndpointRef? PlanTunnel(HostProfile profile, ImmutableArray<ProfileEndpoint> endpoints, PostgreSqlEndpoint? existing, PostgreSqlTunnelInput input, string path, List<ProfileProblem> problems)
	{
		switch (input.Kind)
		{
			case PostgreSqlTunnelKind.Keep:
				return existing?.Tunnel;

			case PostgreSqlTunnelKind.None:
				return null;

			case PostgreSqlTunnelKind.Login:
				if (endpoints.OfType<SshEndpoint>().Any(login => login.Id == input.LoginId))
					return new EndpointRef(profile.Id, input.LoginId);

				problems.Add(new($"{path}.Tunnel", "Choose one of the SSH logins of this host, or none."));

				return null;

			default:
				problems.Add(new($"{path}.Tunnel", "The way to connect is not one of the known values."));

				return null;
		}
	}

	private static int IndexOf(ImmutableArray<ProfileEndpoint> endpoints, Guid endpointId)
	{
		for (int index = 0; index < endpoints.Length; index++)
		{
			if (endpoints[index] is PostgreSqlEndpoint endpoint && endpoint.Id == endpointId)
				return index;
		}

		throw new ArgumentException("The host has no PostgreSQL endpoint with this identity.", nameof(endpointId));
	}
}
