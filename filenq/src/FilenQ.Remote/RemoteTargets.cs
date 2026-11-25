// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics.CodeAnalysis;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.RemoteFiles;

namespace FilenQ.Remote;

/// <summary>
/// Connects an address that was typed (or followed) to the saved host that describes the same server, so that the login of a saved host (its key
/// file, its pinned host key or certificate, its saved password) is used when somebody opens the address of that host. An address finds only an endpoint of its own protocol, and an FTP
/// address only one that protects the connection the way its scheme says, so that a typed <c>ftpes://</c> never ends up in a login that sends everything in the clear.
/// </summary>
public static class RemoteTargets
{
	/// <summary>The login that an address names: the saved endpoint that matches it (<see cref="TryFind"/> for SFTP, <see cref="TryFindFtp"/> for FTP), or else the address itself.</summary>
	public static RemoteTarget Resolve(RemoteUrl url, IEnumerable<HostProfile> profiles)
	{
		ArgumentNullException.ThrowIfNull(url);
		ArgumentNullException.ThrowIfNull(profiles);

		if (url.Protocol is RemoteProtocol.Ftp)
		{
			return TryFindFtp(url, profiles, out HostProfile? ftpProfile, out FtpEndpoint? ftpEndpoint)
				? RemoteTarget.ForProfile(ftpProfile, ftpEndpoint)
				: RemoteTarget.ForUrl(url);
		}

		return TryFind(url, profiles, out HostProfile? profile, out SshEndpoint? endpoint)
			? RemoteTarget.ForProfile(profile, endpoint)
			: RemoteTarget.ForUrl(url);
	}

	/// <summary>
	/// Finds the SSH endpoint of a saved profile that an address names; an address that is not an SFTP address names none. The host is compared in its canonical form (the rule of
	/// <see cref="HostAddress"/>, which the address uses as well), the port exactly, and the user name exactly (case matters on the server). An address with a user name matches only an
	/// endpoint with that user. An address without one matches an endpoint when that is the only candidate, or when all candidates have the same user: with several different users
	/// the address does not say which one is meant, so nothing matches and the person is asked. When several profiles describe the same login, the one whose name
	/// sorts first wins, so the choice does not depend on the order of the list.
	/// </summary>
	public static bool TryFind(RemoteUrl url, IEnumerable<HostProfile> profiles, [NotNullWhen(true)] out HostProfile? profile, [NotNullWhen(true)] out SshEndpoint? endpoint)
		=> TryFind(url, profiles, RemoteProtocol.Sftp, out profile, out endpoint);

	/// <summary>
	/// Finds the FTP endpoint of a saved profile that an address names; an address that is not an FTP address names none. The rules are those of <see cref="TryFind"/>, and the protection
	/// of the endpoint must be the one of the scheme: <c>ftpes://</c> finds an endpoint with explicit TLS, <c>ftps://</c> one with implicit TLS and <c>ftp-insecure://</c> one that asks for
	/// no encryption. An address never finds an endpoint that protects the connection differently, whatever else it has in common with it.
	/// </summary>
	public static bool TryFindFtp(RemoteUrl url, IEnumerable<HostProfile> profiles, [NotNullWhen(true)] out HostProfile? profile, [NotNullWhen(true)] out FtpEndpoint? endpoint)
		=> TryFind(url, profiles, RemoteProtocol.Ftp, out profile, out endpoint);

	private static bool TryFind<TEndpoint>(RemoteUrl url, IEnumerable<HostProfile> profiles, RemoteProtocol protocol, [NotNullWhen(true)] out HostProfile? profile, [NotNullWhen(true)] out TEndpoint? endpoint)
		where TEndpoint : ProfileEndpoint
	{
		ArgumentNullException.ThrowIfNull(url);
		ArgumentNullException.ThrowIfNull(profiles);

		profile = null;
		endpoint = null;

		if (url.Protocol != protocol)
			return false;

		List<(HostProfile Profile, TEndpoint Endpoint)> matches = [];

		foreach (HostProfile candidate in profiles)
		{
			foreach (ProfileEndpoint item in candidate.Endpoints)
			{
				if (item is TEndpoint typed && Describes(url, candidate, typed))
					matches.Add((candidate, typed));
			}
		}

		if (matches.Count == 0)
			return false;

		if (url.UserName is null && matches.Select(match => string.IsNullOrWhiteSpace(match.Endpoint.UserName) ? string.Empty : match.Endpoint.UserName).Distinct(StringComparer.Ordinal).Count() > 1)
			return false;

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
	public static RemoteUrl ToUrl(HostProfile profile, SshEndpoint endpoint, string? path = null)
	{
		ArgumentNullException.ThrowIfNull(profile);
		ArgumentNullException.ThrowIfNull(endpoint);

		return RemoteUrl.CreateSftp(endpoint.Host ?? profile.Address, endpoint.Port, string.IsNullOrWhiteSpace(endpoint.UserName) ? null : endpoint.UserName, path);
	}

	/// <summary>The address of an FTP endpoint, with the user it logs in as and, when given, a folder. The scheme says how the endpoint protects the connection, so the address bar shows it.</summary>
	/// <exception cref="ArgumentException">The address or the port of the endpoint is not valid, or it asks for a kind of protection that this version does not know.</exception>
	public static RemoteUrl ToUrl(HostProfile profile, FtpEndpoint endpoint, string? path = null)
	{
		ArgumentNullException.ThrowIfNull(profile);
		ArgumentNullException.ThrowIfNull(endpoint);

		RemoteUrlScheme scheme = SchemeOf(endpoint.Security) ?? throw new ArgumentException("The endpoint asks for a kind of protection that this version does not know.", nameof(endpoint));

		return RemoteUrl.Create(scheme, endpoint.Host ?? profile.Address, endpoint.Port, string.IsNullOrWhiteSpace(endpoint.UserName) ? null : endpoint.UserName, path);
	}

	/// <summary>The scheme that an address of an endpoint with this protection has, or <see langword="null"/> for a protection that this version does not know.</summary>
	internal static RemoteUrlScheme? SchemeOf(FtpSecurity security)
		=> security switch
		{
			FtpSecurity.ExplicitTls => RemoteUrlScheme.FtpExplicit,
			FtpSecurity.ImplicitTls => RemoteUrlScheme.FtpImplicit,
			FtpSecurity.None => RemoteUrlScheme.FtpPlain,
			_ => null,
		};

	private static bool Describes(RemoteUrl url, HostProfile profile, ProfileEndpoint endpoint)
	{
		if (endpoint is FtpEndpoint ftp && SchemeOf(ftp.Security) != url.Scheme)
			return false;

		if (endpoint.Port != url.Port)
			return false;

		if (!HostAddress.TryNormalize(endpoint.Host ?? profile.Address, out string? host, out _) || !string.Equals(host, url.Host, StringComparison.Ordinal))
			return false;

		return url.UserName is null || string.Equals(url.UserName, endpoint.UserName, StringComparison.Ordinal);
	}
}
