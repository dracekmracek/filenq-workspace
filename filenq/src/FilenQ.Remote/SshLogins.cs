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

	/// <summary>The login reaches the server through a jump host, which this version cannot do.</summary>
	JumpHost = 3,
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
	/// Why a login cannot be opened as a file location, in the order the connection checks it (<c>RemoteConnector</c>). A host that was edited by
	/// hand can have a login that signs in with a method this version has no code for; it is listed, kept, and not opened.
	/// </summary>
	public static SshLoginLimit LimitOf(SshEndpoint login)
	{
		ArgumentNullException.ThrowIfNull(login);

		if (login.Authentication == SshAuthMethod.Agent)
			return SshLoginLimit.Agent;

		if (login.Authentication == SshAuthMethod.KeyboardInteractive)
			return SshLoginLimit.KeyboardInteractive;

		return login.JumpHost is { IsEmpty: false } ? SshLoginLimit.JumpHost : SshLoginLimit.None;
	}
}
