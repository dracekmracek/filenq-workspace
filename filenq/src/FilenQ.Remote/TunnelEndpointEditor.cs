// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Storage;

namespace FilenQ.Remote;

/// <summary>What saving a tunnel will do, worked out before anything is written.</summary>
/// <param name="Profile">The host as it will be stored: normalized, with the tunnel in place.</param>
/// <param name="Tunnel">The tunnel as it will be stored.</param>
public sealed record TunnelEndpointPlan(HostProfile Profile, TunnelEndpoint Tunnel);

/// <summary>A tunnel that was saved: the host as the store has it now, and the tunnel.</summary>
public sealed record TunnelEndpointSaved(HostProfile Profile, TunnelEndpoint Tunnel);

/// <summary>One entry of the list from which the login that a tunnel goes through is chosen.</summary>
/// <param name="Login">The reference of the login: what the tunnel keeps.</param>
/// <param name="Label">The login as a list shows it (the host's name, then <see cref="SshLogins.Label"/>); <see langword="null"/> for a kept login that is not saved any more.</param>
/// <param name="Kept">True for the login that the tunnel goes through now, when it cannot be chosen any more: it stays what it is unless another entry is chosen.</param>
public sealed record TunnelViaItem(EndpointRef Login, string? Label, bool Kept);

/// <summary>
/// Adds, changes and removes the tunnels of a host. Everything a form needs that is not the form itself is here, so that it can be tested without a window: what a person typed becomes a
/// tunnel that passes the rules of the profile store, and the login that it goes through is one that exists and that this version can sign in to.
/// </summary>
/// <remarks>
/// A tunnel is an endpoint of a host of its own kind (<see cref="TunnelEndpoint"/>). It has no secret, so there is no secret store here: the password or the key that it needs is the one of the login
/// that it goes through. Whether a tunnel runs is not saved; <see cref="TunnelManager"/> knows that.
/// </remarks>
public static class TunnelEndpointEditor
{
	/// <summary>The tunnels of a host, in the order the host keeps them.</summary>
	public static ImmutableArray<TunnelEndpoint> Of(HostProfile profile)
	{
		ArgumentNullException.ThrowIfNull(profile);

		return profile.Endpoints.IsDefault ? [] : [.. profile.Endpoints.OfType<TunnelEndpoint>()];
	}

	/// <summary>The logins that a tunnel of <paramref name="profile"/> may go through: every saved SSH login that this version can sign in to, with the chain of jump hosts that it goes through (see <see cref="JumpHostChoices"/>).</summary>
	/// <param name="saved">The saved hosts.</param>
	/// <param name="profile">The host that holds the tunnel. It is used as it is given when it is not among the saved hosts, and in place of the saved one when it is.</param>
	public static ImmutableArray<JumpHostChoice> ViaChoices(IReadOnlyList<HostProfile> saved, HostProfile profile)
		=> JumpHostChoices.For(saved, profile, null);

	/// <summary>
	/// The list from which the login of a tunnel is chosen: <see cref="ViaChoices"/>, and a last entry for the login that the tunnel goes through now when that one is not among them (so that opening
	/// the dialog and saving it again changes nothing).
	/// </summary>
	/// <param name="existing">The tunnel that is changed, or <see langword="null"/> for one that is about to be added.</param>
	public static ImmutableArray<TunnelViaItem> ViaMenu(IReadOnlyList<HostProfile> saved, HostProfile profile, TunnelEndpoint? existing)
	{
		ImmutableArray<TunnelViaItem>.Builder items = ImmutableArray.CreateBuilder<TunnelViaItem>();

		foreach (JumpHostChoice choice in ViaChoices(saved, profile))
			items.Add(new TunnelViaItem(choice.Login, choice.Label, Kept: false));

		if (existing is { Via.IsEmpty: false } && !items.Any(item => item.Login == existing.Via))
			items.Add(new TunnelViaItem(existing.Via, JumpHostChoices.Find(saved, existing.Via)?.Label, Kept: true));

		return items.ToImmutable();
	}

	/// <summary>Works out the host as it would be stored with the tunnel of <paramref name="input"/>. Nothing is written.</summary>
	/// <param name="profile">The host, as it was last read from the store.</param>
	/// <param name="tunnelId">The tunnel to change, or <see langword="null"/> to add one.</param>
	/// <exception cref="ArgumentException"><paramref name="tunnelId"/> is not the identity of a tunnel of the host.</exception>
	/// <exception cref="ProfileValidationException">The entries are not acceptable. The text of a problem names the entry.</exception>
	public static TunnelEndpointPlan Plan(HostProfile profile, Guid? tunnelId, TunnelEndpointInput input)
	{
		ArgumentNullException.ThrowIfNull(profile);
		ArgumentNullException.ThrowIfNull(input);

		ImmutableArray<ProfileEndpoint> endpoints = profile.Endpoints.IsDefault ? [] : profile.Endpoints;
		int index = tunnelId is { } id ? IndexOfTunnel(endpoints, id) : endpoints.Length;
		TunnelEndpoint? existing = tunnelId is null ? null : (TunnelEndpoint)endpoints[index];

		TunnelEndpoint tunnel = (existing ?? new TunnelEndpoint { Id = HostProfile.NewId(), Via = input.Via }) with
		{
			Name = input.Name,
			Host = input.Host,
			Port = input.Port,
			LocalPort = input.LocalPort,
			Via = input.Via,
		};

		HostProfile candidate = ProfileValidator.Normalize(profile with { Endpoints = existing is null ? endpoints.Add(tunnel) : endpoints.SetItem(index, tunnel) });
		ImmutableArray<ProfileProblem> problems = ProfileValidator.Validate(candidate);

		if (problems.Length > 0)
			throw new ProfileValidationException(problems);

		return new TunnelEndpointPlan(candidate, (TunnelEndpoint)candidate.Endpoints[index]);
	}

	/// <summary>
	/// Saves a tunnel. The store checks, as it does for every host, that the login that the tunnel goes through exists and is an SSH login; it may belong to another host.
	/// </summary>
	/// <param name="store">Where the hosts are kept.</param>
	/// <param name="profile">The host, as it was last read from the store.</param>
	/// <param name="tunnelId">The tunnel to change, or <see langword="null"/> to add one.</param>
	/// <exception cref="ProfileValidationException">The entries are not acceptable, or the login that the tunnel goes through is not saved. Nothing was written.</exception>
	/// <exception cref="ProfileConflictException">The host was changed since <paramref name="profile"/> was read. Nothing was changed.</exception>
	public static async ValueTask<TunnelEndpointSaved> SaveAsync(ProfileStore store, HostProfile profile, Guid? tunnelId, TunnelEndpointInput input, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(store);

		TunnelEndpointPlan plan = Plan(profile, tunnelId, input);
		HostProfile saved = await store.UpdateAsync(plan.Profile, cancellationToken).ConfigureAwait(false);

		return new TunnelEndpointSaved(saved, plan.Tunnel);
	}

	/// <summary>Removes a tunnel. Nothing connects through a tunnel, so nothing stops its removal; a tunnel that runs has to be stopped by whoever started it.</summary>
	/// <exception cref="ArgumentException"><paramref name="tunnelId"/> is not the identity of a tunnel of the host.</exception>
	/// <exception cref="ProfileConflictException">The host was changed since <paramref name="profile"/> was read.</exception>
	public static ValueTask<HostProfile> RemoveAsync(ProfileStore store, HostProfile profile, Guid tunnelId, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(store);
		ArgumentNullException.ThrowIfNull(profile);

		ImmutableArray<ProfileEndpoint> endpoints = profile.Endpoints.IsDefault ? [] : profile.Endpoints;

		return store.UpdateAsync(profile with { Endpoints = endpoints.RemoveAt(IndexOfTunnel(endpoints, tunnelId)) }, cancellationToken);
	}

	private static int IndexOfTunnel(ImmutableArray<ProfileEndpoint> endpoints, Guid tunnelId)
	{
		for (int index = 0; index < endpoints.Length; index++)
		{
			if (endpoints[index] is TunnelEndpoint tunnel && tunnel.Id == tunnelId)
				return index;
		}

		throw new ArgumentException("The host has no tunnel with this identity.", nameof(tunnelId));
	}
}
