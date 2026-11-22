// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;

namespace FilenQ.Remote;

/// <summary>A saved SSH login that another login may go through.</summary>
/// <param name="Login">The reference of the login: what the profile keeps.</param>
/// <param name="Label">What a list shows: the name of the host, then the login as <see cref="SshLogins.Label"/> writes it.</param>
public sealed record JumpHostChoice(EndpointRef Login, string Label);

/// <summary>What an entry of the list from which a jump host is chosen is.</summary>
public enum JumpHostItemKind
{
	/// <summary>No jump host: the login connects directly.</summary>
	Direct = 0,

	/// <summary>A saved login that may be chosen (<see cref="JumpHostChoices.For"/>).</summary>
	Login,

	/// <summary>The login that the login goes through now, when it cannot be chosen: it stays what it is unless another entry is chosen.</summary>
	Kept,
}

/// <summary>One entry of the list from which the jump host of a login is chosen.</summary>
/// <param name="Kind">What the entry is.</param>
/// <param name="Input">What choosing the entry means for <see cref="SshLoginInput.JumpHost"/>.</param>
/// <param name="Label">The login as a list shows it; <see langword="null"/> for <see cref="JumpHostItemKind.Direct"/> and for a kept login that is not saved.</param>
public sealed record JumpHostItem(JumpHostItemKind Kind, SshJumpHostInput Input, string? Label);

/// <summary>The list from which the jump host of a login is chosen.</summary>
/// <param name="Items">The entries; the first is always <see cref="JumpHostItemKind.Direct"/>.</param>
/// <param name="Selected">The index of the entry that the list starts on.</param>
public sealed record JumpHostMenu(ImmutableArray<JumpHostItem> Items, int Selected);

/// <summary>
/// Which saved logins a login may go through as a jump host, worked out from the rules that the profile store enforces when a host is saved (the login
/// must exist and be an SSH login, may not be the login itself, may not lead back to it, and no chain may have more than
/// <see cref="ProfileLimits.MaxJumpHostDepth"/> jump hosts, which includes the chains of the logins that go through the one that is changed) and one
/// more: a login that signs in in a way this version cannot do (<see cref="SshLogins.LimitOf"/>), or that goes through one, cannot carry a connection.
/// </summary>
public static class JumpHostChoices
{
	/// <summary>The logins that the login <paramref name="loginId"/> of <paramref name="profile"/> may go through, in the order of the saved hosts.</summary>
	/// <param name="saved">The saved hosts.</param>
	/// <param name="profile">The host that the login belongs to. It is used as it is given when it is not among the saved hosts, and in place of the saved one when it is.</param>
	/// <param name="loginId">The login that gets a jump host, or <see langword="null"/> for a login that is about to be added.</param>
	public static ImmutableArray<JumpHostChoice> For(IReadOnlyList<HostProfile> saved, HostProfile profile, Guid? loginId)
	{
		ArgumentNullException.ThrowIfNull(saved);
		ArgumentNullException.ThrowIfNull(profile);

		List<(HostProfile Host, SshEndpoint Login)> logins = Index(saved, profile);
		Dictionary<EndpointRef, SshEndpoint> byReference = [];

		foreach ((HostProfile host, SshEndpoint login) in logins)
			_ = byReference.TryAdd(new EndpointRef(host.Id, login.Id), login);

		EndpointRef? self = loginId is { } id ? new EndpointRef(profile.Id, id) : null;

		// A login that goes through the one that is changed gets whatever the new jump host goes through as well: how far down a chain it sits counts.
		int deepest = 0;

		if (self is { } own)
		{
			foreach (EndpointRef start in byReference.Keys)
			{
				if (Chain(start, byReference) is { } chain)
					deepest = Math.Max(deepest, chain.IndexOf(own) + 1);
			}
		}

		ImmutableArray<JumpHostChoice>.Builder choices = ImmutableArray.CreateBuilder<JumpHostChoice>();
		HashSet<EndpointRef> listed = [];

		foreach ((HostProfile host, SshEndpoint login) in logins)
		{
			EndpointRef candidate = new(host.Id, login.Id);

			if (candidate == self || SshLogins.LimitOf(login) != SshLoginLimit.None || !listed.Add(candidate))
				continue;

			// A chain that is already broken (a cycle, a link that is not saved, too long) is not a place to go on from.
			if (Chain(candidate, byReference) is not { } chain)
				continue;

			// A candidate that goes through the login would make a cycle with it.
			if (self is { } changed && chain.Contains(changed))
				continue;

			if (chain.Any(link => SshLogins.LimitOf(byReference[link]) != SshLoginLimit.None))
				continue;

			if (deepest + 1 + chain.Count > ProfileLimits.MaxJumpHostDepth)
				continue;

			choices.Add(new JumpHostChoice(candidate, LabelOf(host, login)));
		}

		return choices.ToImmutable();
	}

	/// <summary>
	/// The list from which the jump host of a login is chosen: no jump host first, then <see cref="For"/>, and a last entry for the login that it goes through now when that
	/// one cannot be chosen (so that opening the dialog and saving it again changes nothing). It starts on what the login has now; a reference that refers to nothing is shown
	/// as no jump host, which is what the connection does with it.
	/// </summary>
	/// <param name="saved">The saved hosts.</param>
	/// <param name="profile">The host that the login belongs to, as in <see cref="For"/>.</param>
	/// <param name="existing">The login that is changed, or <see langword="null"/> for a login that is about to be added.</param>
	public static JumpHostMenu Menu(IReadOnlyList<HostProfile> saved, HostProfile profile, SshEndpoint? existing)
	{
		ArgumentNullException.ThrowIfNull(saved);
		ArgumentNullException.ThrowIfNull(profile);

		List<JumpHostItem> items = [new JumpHostItem(JumpHostItemKind.Direct, SshJumpHostInput.None, null)];

		foreach (JumpHostChoice choice in For(saved, profile, existing?.Id))
			items.Add(new JumpHostItem(JumpHostItemKind.Login, SshJumpHostInput.Through(choice.Login), choice.Label));

		int selected = 0;

		if (existing?.JumpHost is { IsEmpty: false } current)
		{
			selected = items.FindIndex(item => item.Kind == JumpHostItemKind.Login && item.Input.Login == current);

			if (selected < 0)
			{
				items.Add(new JumpHostItem(JumpHostItemKind.Kept, SshJumpHostInput.Through(current), Find(saved, current)?.Label));
				selected = items.Count - 1;
			}
		}

		return new JumpHostMenu([.. items], selected);
	}

	/// <summary>The choice for a login, whatever its method: for a jump host that a login has and that <see cref="For"/> does not list. <see langword="null"/> when it is not saved.</summary>
	public static JumpHostChoice? Find(IReadOnlyList<HostProfile> saved, EndpointRef login)
	{
		ArgumentNullException.ThrowIfNull(saved);

		foreach (HostProfile host in saved)
		{
			if (host.Id != login.ProfileId)
				continue;

			SshEndpoint? found = SshLogins.Of(host).FirstOrDefault(candidate => candidate.Id == login.EndpointId);

			return found is null ? null : new JumpHostChoice(login, LabelOf(host, found));
		}

		return null;
	}

	/// <summary>The SSH logins of the saved hosts, with <paramref name="profile"/> in place of the saved host of the same identity, or after them.</summary>
	private static List<(HostProfile Host, SshEndpoint Login)> Index(IReadOnlyList<HostProfile> saved, HostProfile profile)
	{
		List<(HostProfile Host, SshEndpoint Login)> logins = [];
		bool seen = false;

		foreach (HostProfile host in saved)
		{
			bool replaced = host.Id == profile.Id;
			seen |= replaced;

			foreach (SshEndpoint login in SshLogins.Of(replaced ? profile : host))
				logins.Add((replaced ? profile : host, login));
		}

		if (!seen)
		{
			foreach (SshEndpoint login in SshLogins.Of(profile))
				logins.Add((profile, login));
		}

		return logins;
	}

	/// <summary>
	/// The jump hosts that a connection to <paramref name="start"/> goes through, the nearest first; <see langword="null"/> when the chain cannot be followed to
	/// its end (a login that is not saved, a cycle, more links than the rules allow).
	/// </summary>
	private static List<EndpointRef>? Chain(EndpointRef start, Dictionary<EndpointRef, SshEndpoint> byReference)
	{
		List<EndpointRef> chain = [];
		HashSet<EndpointRef> seen = [start];
		EndpointRef current = start;

		while (true)
		{
			if (!byReference.TryGetValue(current, out SshEndpoint? login))
				return null;

			if (login.JumpHost is not { } next)
				return chain;

			if (next.IsEmpty || !seen.Add(next) || chain.Count >= ProfileLimits.MaxJumpHostDepth)
				return null;

			chain.Add(next);
			current = next;
		}
	}

	private static string LabelOf(HostProfile host, SshEndpoint login)
		=> $"{host.Name}: {SshLogins.Label(host, login)}";
}
