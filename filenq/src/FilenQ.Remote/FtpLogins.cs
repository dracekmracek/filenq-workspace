// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Globalization;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;

namespace FilenQ.Remote;

/// <summary>How the FTP logins of a host are listed and told apart.</summary>
public static class FtpLogins
{
	/// <summary>The FTP logins of a host, in the order the host keeps them.</summary>
	public static ImmutableArray<FtpEndpoint> Of(HostProfile profile)
	{
		ArgumentNullException.ThrowIfNull(profile);

		return profile.Endpoints.IsDefault ? [] : [.. profile.Endpoints.OfType<FtpEndpoint>()];
	}

	/// <summary>The account and the server of a login, as one is used to read them: <c>user@host</c>, with the port when it is not the usual one for its protection.</summary>
	public static string Address(HostProfile profile, FtpEndpoint login)
	{
		ArgumentNullException.ThrowIfNull(profile);
		ArgumentNullException.ThrowIfNull(login);

		string host = login.Host ?? profile.Address;
		string text = host.Contains(':', StringComparison.Ordinal) ? $"[{host}]" : host;

		if (login.Port != FtpLoginEditor.DefaultPortOf(login.Security))
			text = string.Create(CultureInfo.InvariantCulture, $"{text}:{login.Port}");

		return string.IsNullOrWhiteSpace(login.UserName) ? text : $"{login.UserName.Trim()}@{text}";
	}

	/// <summary>What a list shows for a login: its name and, in brackets, <see cref="Address"/>; without a name, just the address.</summary>
	public static string Label(HostProfile profile, FtpEndpoint login)
	{
		string address = Address(profile, login);

		return string.IsNullOrWhiteSpace(login.Name) ? address : $"{login.Name.Trim()} ({address})";
	}
}
