// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Globalization;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;

namespace FilenQ.Remote;

/// <summary>What keeps a login from being opened as a file location by this version.</summary>
public enum SshLoginLimit
{
	/// <summary>Nothing does: the login can be opened.</summary>
	None = 0,

	/// <summary>The login signs in with an SSH agent, which this version cannot do.</summary>
	Agent = 1,

	/// <summary>The login signs in with keyboard-interactive authentication, which this version cannot do.</summary>
	KeyboardInteractive = 2,
}

/// <summary>How the SSH logins of a host are listed and told apart.</summary>
public static class SshLogins
{
	/// <summary>The SSH logins of a host, in the order the host keeps them.</summary>
	public static ImmutableArray<SshEndpoint> Of(HostProfile profile)
	{
		ArgumentNullException.ThrowIfNull(profile);

		return profile.Endpoints.IsDefault ? [] : [.. profile.Endpoints.OfType<SshEndpoint>()];
	}

	/// <summary>The account and the server of a login, as one is used to read them: <c>user@host</c>, with the port when it is not the usual one.</summary>
	public static string Address(HostProfile profile, SshEndpoint login)
	{
		ArgumentNullException.ThrowIfNull(profile);
		ArgumentNullException.ThrowIfNull(login);

		string host = login.Host ?? profile.Address;
		string text = host.Contains(':', StringComparison.Ordinal) ? $"[{host}]" : host;

		if (login.Port != SshLoginEditor.DefaultPort)
			text = string.Create(CultureInfo.InvariantCulture, $"{text}:{login.Port}");

		return string.IsNullOrWhiteSpace(login.UserName) ? text : $"{login.UserName.Trim()}@{text}";
	}

	/// <summary>What a list shows for a login: its name and, in brackets, <see cref="Address"/>; without a name, just the address.</summary>
	public static string Label(HostProfile profile, SshEndpoint login)
	{
		string address = Address(profile, login);

		return string.IsNullOrWhiteSpace(login.Name) ? address : $"{login.Name.Trim()} ({address})";
	}

	/// <summary>
	/// The names of the saved hosts that have an endpoint which connects through the login, as its jump host or as the tunnel of a database, in the order they are
	/// saved. The store refuses to remove a login that something goes through; this tells the person what to change first.
	/// </summary>
	/// <param name="saved">The hosts as they are saved.</param>
	/// <param name="profile">The host that has the login.</param>
	/// <param name="login">The login.</param>
	public static ImmutableArray<string> HostsGoingThrough(IReadOnlyList<HostProfile> saved, HostProfile profile, SshEndpoint login)
	{
		ArgumentNullException.ThrowIfNull(saved);
		ArgumentNullException.ThrowIfNull(profile);
		ArgumentNullException.ThrowIfNull(login);

		EndpointRef reference = new(profile.Id, login.Id);
		ImmutableArray<string>.Builder names = ImmutableArray.CreateBuilder<string>();

		foreach (HostProfile host in saved)
		{
			if (!host.Endpoints.IsDefault && host.Endpoints.Any(endpoint => GoesThrough(endpoint, reference)))
				names.Add(host.Name);
		}

		return names.ToImmutable();
	}

	private static bool GoesThrough(ProfileEndpoint endpoint, EndpointRef reference)
		=> endpoint switch
		{
			SshEndpoint { JumpHost: { } jump } => jump == reference,
			PostgreSqlEndpoint { Tunnel: { } tunnel } => tunnel == reference,
			SqlServerEndpoint { Tunnel: { } tunnel } => tunnel == reference,
			_ => false,
		};

	/// <summary>
	/// Why a login cannot be opened as a file location, in the order the connection checks it (<c>RemoteConnector</c>). A host that was edited by
	/// hand can have a login that signs in with a method this version has no code for; it is listed, kept, and not opened. This looks at the login
	/// alone: whether the logins of its jump hosts can be opened is found out when it is connected, and told then.
	/// </summary>
	public static SshLoginLimit LimitOf(SshEndpoint login)
	{
		ArgumentNullException.ThrowIfNull(login);

		if (login.Authentication == SshAuthMethod.Agent)
			return SshLoginLimit.Agent;

		return login.Authentication == SshAuthMethod.KeyboardInteractive ? SshLoginLimit.KeyboardInteractive : SshLoginLimit.None;
	}
}
