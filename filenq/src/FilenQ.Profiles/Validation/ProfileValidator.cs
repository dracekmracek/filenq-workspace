// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Text.RegularExpressions;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Secrets;

namespace FilenQ.Profiles;

/// <summary>
/// The rules that a profile and a set of profiles must satisfy, and the canonical form that the rules assume. <see cref="Normalize"/> is
/// idempotent and never fails; <see cref="Validate"/> and <see cref="ValidateSet"/> return every problem found instead of stopping at the first.
/// </summary>
public static partial class ProfileValidator
{
	private const LegacySshAlgorithms KnownLegacyAlgorithms =
		LegacySshAlgorithms.DiffieHellmanSha1 | LegacySshAlgorithms.CbcCiphers | LegacySshAlgorithms.TripleDesCbc | LegacySshAlgorithms.HmacSha1 | LegacySshAlgorithms.RsaSha1HostKey;

	/// <summary>Trims text, writes the address in canonical form, drops empty and duplicate labels and turns empty optional text into <see langword="null"/>.</summary>
	public static HostProfile Normalize(HostProfile profile)
	{
		ArgumentNullException.ThrowIfNull(profile);

		return profile with
		{
			Name = (profile.Name ?? string.Empty).Trim(),
			Address = NormalizeAddress(profile.Address),
			Labels = NormalizeLabels(profile.Labels),
			Notes = NormalizeNotes(profile.Notes),
			DefaultLocalFolder = Trimmed(profile.DefaultLocalFolder),
			PreferredLayout = Trimmed(profile.PreferredLayout),
			Endpoints = profile.Endpoints.IsDefault ? [] : [.. profile.Endpoints.Select(NormalizeEndpoint)],
		};
	}

	/// <summary>Checks one profile on its own (the rules that need other profiles are in <see cref="ValidateSet"/>). Expects a normalized profile.</summary>
	public static ImmutableArray<ProfileProblem> Validate(HostProfile profile)
	{
		ArgumentNullException.ThrowIfNull(profile);

		ImmutableArray<ProfileProblem>.Builder problems = ImmutableArray.CreateBuilder<ProfileProblem>();

		if (profile.Id == Guid.Empty)
			problems.Add(new("Id", "The profile has no identity."));

		CheckText(problems, "Name", profile.Name, ProfileLimits.MaxNameLength, required: true);

		if (!HostAddress.TryNormalize(profile.Address, out string? canonical, out string? addressProblem))
			problems.Add(new("Address", addressProblem));
		else if (!string.Equals(canonical, profile.Address, StringComparison.Ordinal))
			problems.Add(new("Address", "The address is not in canonical form."));

		if (!Enum.IsDefined(profile.Environment))
			problems.Add(new("Environment", "The environment is not one of the known values."));

		if (profile.Version < 1)
			problems.Add(new("Version", "The version must be at least 1."));

		CheckLabels(problems, profile.Labels);

		if (profile.Notes is { } notes)
		{
			if (notes.Length > ProfileLimits.MaxNotesLength)
				problems.Add(new("Notes", $"The notes are longer than {ProfileLimits.MaxNotesLength} characters."));
			else if (notes.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
				problems.Add(new("Notes", "The notes contain a control character."));
		}

		CheckOptionalText(problems, "DefaultLocalFolder", profile.DefaultLocalFolder, ProfileLimits.MaxPathLength);

		if (profile.PreferredLayout is { } layout && !LayoutKeyRegex().IsMatch(layout))
			problems.Add(new("PreferredLayout", "The layout key may contain lower case letters, digits, ':', '_' and '-', starts with a letter or digit and has at most 64 characters."));

		CheckEndpoints(problems, profile);

		return problems.ToImmutable();
	}

	/// <summary>Checks a whole store: every profile, and what only the whole set can say (identities, names, references, jump host chains).</summary>
	public static ImmutableArray<ProfileProblem> ValidateSet(IReadOnlyList<HostProfile> profiles)
	{
		ArgumentNullException.ThrowIfNull(profiles);

		ImmutableArray<ProfileProblem>.Builder problems = ImmutableArray.CreateBuilder<ProfileProblem>();

		if (profiles.Count > ProfileLimits.MaxProfiles)
		{
			problems.Add(new("Profiles", $"There are more than {ProfileLimits.MaxProfiles} profiles."));
			return problems.ToImmutable();
		}

		Dictionary<Guid, HostProfile> byId = [];
		HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);

		for (int index = 0; index < profiles.Count; index++)
		{
			HostProfile profile = profiles[index];
			string path = $"Profiles[{index}]";

			foreach (ProfileProblem problem in Validate(profile))
				problems.Add(new($"{path}.{problem.Path}", problem.Message));

			if (profile.Id != Guid.Empty && !byId.TryAdd(profile.Id, profile))
				problems.Add(new($"{path}.Id", "Two profiles have the same identity."));

			if (!string.IsNullOrEmpty(profile.Name) && !names.Add(profile.Name))
				problems.Add(new($"{path}.Name", "Two profiles have the same name (case is ignored)."));
		}

		for (int index = 0; index < profiles.Count; index++)
			CheckReferences(problems, $"Profiles[{index}]", profiles[index], byId);

		return problems.ToImmutable();
	}

	/// <summary>Throws <see cref="ProfileValidationException"/> when <see cref="Validate"/> finds a problem.</summary>
	public static void ThrowIfInvalid(HostProfile profile)
	{
		ImmutableArray<ProfileProblem> problems = Validate(profile);
		if (!problems.IsEmpty)
			throw new ProfileValidationException(problems);
	}

	private static void CheckEndpoints(ImmutableArray<ProfileProblem>.Builder problems, HostProfile profile)
	{
		if (profile.Endpoints.IsDefault)
		{
			problems.Add(new("Endpoints", "The endpoint list is missing."));
			return;
		}

		if (profile.Endpoints.Length > ProfileLimits.MaxEndpointsPerProfile)
		{
			problems.Add(new("Endpoints", $"There are more than {ProfileLimits.MaxEndpointsPerProfile} endpoints."));
			return;
		}

		HashSet<Guid> ids = [];
		Dictionary<string, HashSet<string>> namesByKind = [];
		Dictionary<string, int> countByKind = [];

		for (int index = 0; index < profile.Endpoints.Length; index++)
		{
			ProfileEndpoint endpoint = profile.Endpoints[index];
			string path = $"Endpoints[{index}]";

			if (endpoint is null)
			{
				problems.Add(new(path, "The endpoint is empty."));
				continue;
			}

			if (endpoint.Id == Guid.Empty)
				problems.Add(new($"{path}.Id", "The endpoint has no identity."));
			else if (!ids.Add(endpoint.Id))
				problems.Add(new($"{path}.Id", "Two endpoints of the profile have the same identity."));

			countByKind[endpoint.Kind] = countByKind.GetValueOrDefault(endpoint.Kind) + 1;

			if (!namesByKind.TryGetValue(endpoint.Kind, out HashSet<string>? names))
				namesByKind[endpoint.Kind] = names = new(StringComparer.OrdinalIgnoreCase);

			// Several endpoints of one kind must be told apart by name, otherwise a list cannot show which one is meant.
			if (!names.Add(endpoint.Name ?? string.Empty))
				problems.Add(new($"{path}.Name", $"Two {endpoint.Kind} endpoints have the same name; give each its own name."));

			CheckEndpointCommon(problems, path, profile, endpoint);

			switch (endpoint)
			{
				case SshEndpoint ssh:
					CheckSsh(problems, path, profile, ssh);
					break;
				case FtpEndpoint ftp:
					CheckFtp(problems, path, profile, ftp);
					break;
				case RdpEndpoint rdp:
					CheckRdp(problems, path, profile, rdp);
					break;
				case PostgreSqlEndpoint postgres:
					CheckPostgreSql(problems, path, profile, postgres);
					break;
				case SqlServerEndpoint sqlServer:
					CheckSqlServer(problems, path, profile, sqlServer);
					break;
				case TunnelEndpoint tunnel:
					CheckTunnel(problems, path, tunnel);
					break;
				default:
					problems.Add(new(path, "The endpoint kind is not known."));
					break;
			}
		}
	}

	private static void CheckEndpointCommon(ImmutableArray<ProfileProblem>.Builder problems, string path, HostProfile profile, ProfileEndpoint endpoint)
	{
		CheckOptionalText(problems, $"{path}.Name", endpoint.Name, ProfileLimits.MaxEndpointNameLength);
		CheckOptionalText(problems, $"{path}.UserName", endpoint.UserName, ProfileLimits.MaxUserNameLength);

		if (endpoint.Port is < 1 or > 65535)
			problems.Add(new($"{path}.Port", "The port must be 1 to 65535."));

		if (endpoint.Host is { } host)
		{
			if (!HostAddress.TryNormalize(host, out string? canonical, out string? problem))
				problems.Add(new($"{path}.Host", problem));
			else if (!string.Equals(canonical, host, StringComparison.Ordinal))
				problems.Add(new($"{path}.Host", "The address is not in canonical form."));
		}
	}

	private static void CheckSsh(ImmutableArray<ProfileProblem>.Builder problems, string path, HostProfile profile, SshEndpoint ssh)
	{
		if (!Enum.IsDefined(ssh.Authentication))
			problems.Add(new($"{path}.Authentication", "The authentication method is not one of the known values."));

		if (ssh.ThenQuestions && ssh.Authentication == SshAuthMethod.KeyboardInteractive)
			problems.Add(new($"{path}.ThenQuestions", "The login already signs in with the questions of the server, so there are none to ask for after it."));

		if ((ssh.LegacyAlgorithms & ~KnownLegacyAlgorithms) != 0)
			problems.Add(new($"{path}.LegacyAlgorithms", "The legacy algorithm set contains an unknown flag."));

		CheckSecret(problems, $"{path}.Password", profile, ssh, ssh.Password, SecretPurpose.Password);
		CheckSecret(problems, $"{path}.KeyPassphrase", profile, ssh, ssh.KeyPassphrase, SecretPurpose.KeyPassphrase);

		if (ssh.Authentication != SshAuthMethod.Password && ssh.Password is not null)
			problems.Add(new($"{path}.Password", "A password reference is kept, but the endpoint does not use password authentication."));

		if (ssh.Authentication == SshAuthMethod.PrivateKey)
		{
			if (string.IsNullOrEmpty(ssh.PrivateKeyPath))
				problems.Add(new($"{path}.PrivateKeyPath", "Key authentication needs the path of the private key file."));
		}
		else
		{
			// An agent login may name the one key of the agent to use; no other method has a key file.
			if (ssh.PrivateKeyPath is not null && ssh.Authentication != SshAuthMethod.Agent)
				problems.Add(new($"{path}.PrivateKeyPath", "A key path is kept, but the endpoint does not use key authentication."));

			if (ssh.KeyPassphrase is not null)
				problems.Add(new($"{path}.KeyPassphrase", "A passphrase reference is kept, but the endpoint does not use key authentication."));
		}

		CheckOptionalText(problems, $"{path}.PrivateKeyPath", ssh.PrivateKeyPath, ProfileLimits.MaxPathLength);
		CheckOptionalText(problems, $"{path}.DefaultRemoteFolder", ssh.DefaultRemoteFolder, ProfileLimits.MaxPathLength);

		if (ssh.HostKeyPin is { } pin && !HostKeyPinRegex().IsMatch(pin))
			problems.Add(new($"{path}.HostKeyPin", "The host key pin must look like SHA256:<43 base64 characters>."));

		if (ssh.JumpHost is { IsEmpty: true })
			problems.Add(new($"{path}.JumpHost", "The jump host reference is empty."));
	}

	private static void CheckFtp(ImmutableArray<ProfileProblem>.Builder problems, string path, HostProfile profile, FtpEndpoint ftp)
	{
		if (!Enum.IsDefined(ftp.Security))
			problems.Add(new($"{path}.Security", "The connection security is not one of the known values."));

		CheckSecret(problems, $"{path}.Password", profile, ftp, ftp.Password, SecretPurpose.Password);
		CheckOptionalText(problems, $"{path}.RootCertificatePath", ftp.RootCertificatePath, ProfileLimits.MaxPathLength);
		CheckOptionalText(problems, $"{path}.DefaultRemoteFolder", ftp.DefaultRemoteFolder, ProfileLimits.MaxPathLength);

		if (ftp.ServerName is { } serverName)
		{
			if (!HostAddress.TryNormalize(serverName, out string? canonicalName, out string? nameProblem))
				problems.Add(new($"{path}.ServerName", nameProblem));
			else if (!string.Equals(canonicalName, serverName, StringComparison.Ordinal))
				problems.Add(new($"{path}.ServerName", "The name is not in canonical form."));
		}

		if (ftp.CertificatePin is { } pin && !HostKeyPinRegex().IsMatch(pin))
			problems.Add(new($"{path}.CertificatePin", "The certificate pin must look like SHA256:<43 base64 characters>."));

		// Without encryption there is no certificate to name, to check against an authority or to pin: what is kept for one is a decision that never takes effect.
		if (ftp.Security == FtpSecurity.None)
		{
			if (ftp.ServerName is not null)
				problems.Add(new($"{path}.ServerName", "A certificate name is kept, but the endpoint uses no encryption."));

			if (ftp.RootCertificatePath is not null)
				problems.Add(new($"{path}.RootCertificatePath", "A root certificate is kept, but the endpoint uses no encryption."));

			if (ftp.CertificatePin is not null)
				problems.Add(new($"{path}.CertificatePin", "A certificate pin is kept, but the endpoint uses no encryption."));
		}
	}

	private static void CheckRdp(ImmutableArray<ProfileProblem>.Builder problems, string path, HostProfile profile, RdpEndpoint rdp)
	{
		CheckOptionalText(problems, $"{path}.Domain", rdp.Domain, 255);
		CheckSecret(problems, $"{path}.Password", profile, rdp, rdp.Password, SecretPurpose.Password);
	}

	private static void CheckPostgreSql(ImmutableArray<ProfileProblem>.Builder problems, string path, HostProfile profile, PostgreSqlEndpoint postgres)
	{
		CheckText(problems, $"{path}.Database", postgres.Database, ProfileLimits.MaxDatabaseNameLength, required: true);
		CheckOptionalText(problems, $"{path}.RootCertificatePath", postgres.RootCertificatePath, ProfileLimits.MaxPathLength);
		CheckSecret(problems, $"{path}.Password", profile, postgres, postgres.Password, SecretPurpose.Password);

		if (postgres.ServerName is { } serverName)
		{
			if (!HostAddress.TryNormalize(serverName, out string? canonicalName, out string? nameProblem))
				problems.Add(new($"{path}.ServerName", nameProblem));
			else if (!string.Equals(canonicalName, serverName, StringComparison.Ordinal))
				problems.Add(new($"{path}.ServerName", "The name is not in canonical form."));
		}

		if (postgres.Tunnel is { IsEmpty: true })
			problems.Add(new($"{path}.Tunnel", "The tunnel reference is empty."));
	}

	private static void CheckSqlServer(ImmutableArray<ProfileProblem>.Builder problems, string path, HostProfile profile, SqlServerEndpoint sqlServer)
	{
		if (!Enum.IsDefined(sqlServer.Authentication))
			problems.Add(new($"{path}.Authentication", "The authentication method is not one of the known values."));

		CheckOptionalText(problems, $"{path}.Database", sqlServer.Database, ProfileLimits.MaxDatabaseNameLength);
		CheckOptionalText(problems, $"{path}.Instance", sqlServer.Instance, ProfileLimits.MaxDatabaseNameLength);

		if (sqlServer.Instance is { } instance && instance.AsSpan().IndexOfAny('\\', ',') >= 0)
			problems.Add(new($"{path}.Instance", "The instance name is the part after the backslash and cannot contain '\\' or ','."));

		CheckSecret(problems, $"{path}.Password", profile, sqlServer, sqlServer.Password, SecretPurpose.Password);

		if (sqlServer.Authentication == SqlServerAuthentication.WindowsIntegrated)
		{
			if (sqlServer.Password is not null)
				problems.Add(new($"{path}.Password", "Windows authentication uses no password."));

			if (sqlServer.UserName is not null)
				problems.Add(new($"{path}.UserName", "Windows authentication uses the account of the signed-in user, not a stored account name."));
		}

		if (sqlServer.Tunnel is { IsEmpty: true })
			problems.Add(new($"{path}.Tunnel", "The tunnel reference is empty."));
	}

	private static void CheckTunnel(ImmutableArray<ProfileProblem>.Builder problems, string path, TunnelEndpoint tunnel)
	{
		if (tunnel.Via.IsEmpty)
			problems.Add(new($"{path}.Via", "The tunnel needs an SSH login to go through."));

		if (tunnel.LocalPort is < 0 or > 65535)
			problems.Add(new($"{path}.LocalPort", "The local port must be 0 (a free one) or 1 to 65535."));

		// The login that the tunnel goes through has the account; one that is kept here would never be used.
		if (tunnel.UserName is not null)
			problems.Add(new($"{path}.UserName", "A tunnel has no account of its own; the login that it goes through has it."));
	}

	private static void CheckSecret(ImmutableArray<ProfileProblem>.Builder problems, string path, HostProfile profile, ProfileEndpoint owner, SecretRef? reference, SecretPurpose purpose)
	{
		if (reference is not { } secret)
			return;

		// A reference names its owner. One that names another endpoint would make this endpoint read that endpoint's secret.
		if (secret.IsEmpty || secret.ProfileId != profile.Id || secret.EndpointId != owner.Id || secret.Purpose != purpose)
			problems.Add(new(path, "The secret reference does not belong to this endpoint."));
	}

	private static void CheckReferences(ImmutableArray<ProfileProblem>.Builder problems, string profilePath, HostProfile profile, Dictionary<Guid, HostProfile> byId)
	{
		if (profile.Endpoints.IsDefault)
			return;

		for (int index = 0; index < profile.Endpoints.Length; index++)
		{
			string path = $"{profilePath}.Endpoints[{index}]";

			switch (profile.Endpoints[index])
			{
				case SshEndpoint { JumpHost: { IsEmpty: false } jump } ssh:
					if (CheckTarget(problems, $"{path}.JumpHost", jump, byId) is not null)
					{
						if (jump.ProfileId == profile.Id && jump.EndpointId == ssh.Id)
							problems.Add(new($"{path}.JumpHost", "An endpoint cannot be its own jump host."));
						else
							CheckJumpChain(problems, $"{path}.JumpHost", new EndpointRef(profile.Id, ssh.Id), byId);
					}

					break;
				case PostgreSqlEndpoint { Tunnel: { IsEmpty: false } tunnel }:
					CheckTarget(problems, $"{path}.Tunnel", tunnel, byId);
					break;
				case SqlServerEndpoint { Tunnel: { IsEmpty: false } tunnel }:
					CheckTarget(problems, $"{path}.Tunnel", tunnel, byId);
					break;
				case TunnelEndpoint { Via: { IsEmpty: false } via }:
					CheckTarget(problems, $"{path}.Via", via, byId);
					break;
			}
		}
	}

	private static SshEndpoint? CheckTarget(ImmutableArray<ProfileProblem>.Builder problems, string path, EndpointRef target, Dictionary<Guid, HostProfile> byId)
	{
		if (!byId.TryGetValue(target.ProfileId, out HostProfile? targetProfile))
		{
			problems.Add(new(path, "The reference points to a profile that does not exist."));
			return null;
		}

		ProfileEndpoint? endpoint = targetProfile.Endpoints.IsDefault ? null : targetProfile.Endpoints.FirstOrDefault(e => e is not null && e.Id == target.EndpointId);
		if (endpoint is null)
		{
			problems.Add(new(path, "The reference points to an endpoint that does not exist."));
			return null;
		}

		if (endpoint is not SshEndpoint ssh)
		{
			problems.Add(new(path, "The reference must point to an SSH endpoint."));
			return null;
		}

		return ssh;
	}

	private static void CheckJumpChain(ImmutableArray<ProfileProblem>.Builder problems, string path, EndpointRef start, Dictionary<Guid, HostProfile> byId)
	{
		HashSet<EndpointRef> visited = [start];
		EndpointRef current = start;

		for (int depth = 1; ; depth++)
		{
			SshEndpoint? ssh = Find(current, byId);
			if (ssh?.JumpHost is not { IsEmpty: false } next)
				return;

			if (!visited.Add(next))
			{
				problems.Add(new(path, "The jump hosts form a cycle."));
				return;
			}

			if (depth > ProfileLimits.MaxJumpHostDepth)
			{
				problems.Add(new(path, $"The chain of jump hosts is longer than {ProfileLimits.MaxJumpHostDepth}."));
				return;
			}

			current = next;
		}
	}

	private static SshEndpoint? Find(EndpointRef reference, Dictionary<Guid, HostProfile> byId)
		=> byId.TryGetValue(reference.ProfileId, out HostProfile? profile) && !profile.Endpoints.IsDefault
			? profile.Endpoints.OfType<SshEndpoint>().FirstOrDefault(e => e.Id == reference.EndpointId)
			: null;

	private static void CheckLabels(ImmutableArray<ProfileProblem>.Builder problems, ImmutableArray<string> labels)
	{
		if (labels.IsDefault)
		{
			problems.Add(new("Labels", "The label list is missing."));
			return;
		}

		if (labels.Length > ProfileLimits.MaxLabelsPerProfile)
			problems.Add(new("Labels", $"There are more than {ProfileLimits.MaxLabelsPerProfile} labels."));

		HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
		for (int index = 0; index < labels.Length; index++)
		{
			CheckText(problems, $"Labels[{index}]", labels[index], ProfileLimits.MaxLabelLength, required: true);

			if (labels[index] is { } label && !seen.Add(label))
				problems.Add(new($"Labels[{index}]", "The label is listed twice (case is ignored)."));
		}
	}

	private static void CheckOptionalText(ImmutableArray<ProfileProblem>.Builder problems, string path, string? value, int maxLength)
	{
		if (value is null)
			return;

		CheckText(problems, path, value, maxLength, required: true);
	}

	private static void CheckText(ImmutableArray<ProfileProblem>.Builder problems, string path, string? value, int maxLength, bool required)
	{
		if (string.IsNullOrWhiteSpace(value))
		{
			if (required)
				problems.Add(new(path, "A value is required."));

			return;
		}

		if (value.Length > maxLength)
			problems.Add(new(path, $"The text is longer than {maxLength} characters."));
		else if (value.Any(char.IsControl))
			problems.Add(new(path, "The text contains a control character."));
		else if (!string.Equals(value, value.Trim(), StringComparison.Ordinal))
			problems.Add(new(path, "The text starts or ends with a space."));
	}

	private static ProfileEndpoint NormalizeEndpoint(ProfileEndpoint endpoint)
	{
		string? name = Trimmed(endpoint.Name);
		string? host = NormalizeOptionalAddress(endpoint.Host);
		string? user = Trimmed(endpoint.UserName);

		return endpoint switch
		{
			SshEndpoint ssh => ssh with
			{
				Name = name,
				Host = host,
				UserName = user,
				PrivateKeyPath = Trimmed(ssh.PrivateKeyPath),
				HostKeyPin = Trimmed(ssh.HostKeyPin),
				DefaultRemoteFolder = Trimmed(ssh.DefaultRemoteFolder),
			},
			FtpEndpoint ftp => ftp with
			{
				Name = name,
				Host = host,
				UserName = user,
				ServerName = NormalizeOptionalAddress(ftp.ServerName),
				RootCertificatePath = Trimmed(ftp.RootCertificatePath),
				CertificatePin = Trimmed(ftp.CertificatePin),
				DefaultRemoteFolder = Trimmed(ftp.DefaultRemoteFolder),
			},
			RdpEndpoint rdp => rdp with { Name = name, Host = host, UserName = user, Domain = Trimmed(rdp.Domain) },
			PostgreSqlEndpoint postgres => postgres with
			{
				Name = name,
				Host = host,
				UserName = user,
				Database = (postgres.Database ?? string.Empty).Trim(),
				RootCertificatePath = Trimmed(postgres.RootCertificatePath),
				ServerName = NormalizeOptionalAddress(postgres.ServerName),
			},
			SqlServerEndpoint sqlServer => sqlServer with
			{
				Name = name,
				Host = host,
				UserName = user,
				Instance = Trimmed(sqlServer.Instance),
				Database = Trimmed(sqlServer.Database),
			},
			TunnelEndpoint tunnel => tunnel with { Name = name, Host = host, UserName = user },
			_ => endpoint,
		};
	}

	private static ImmutableArray<string> NormalizeLabels(ImmutableArray<string> labels)
	{
		if (labels.IsDefault)
			return [];

		HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
		ImmutableArray<string>.Builder result = ImmutableArray.CreateBuilder<string>();

		foreach (string? label in labels)
		{
			string? trimmed = Trimmed(label);
			if (trimmed is not null && seen.Add(trimmed))
				result.Add(trimmed);
		}

		return result.ToImmutable();
	}

	private static string NormalizeAddress(string? address)
		=> HostAddress.TryNormalize(address, out string? normalized, out _) ? normalized : (address ?? string.Empty).Trim();

	private static string? NormalizeOptionalAddress(string? address)
		=> Trimmed(address) is { } text ? NormalizeAddress(text) : null;

	private static string? NormalizeNotes(string? notes)
		=> string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();

	private static string? Trimmed(string? value)
		=> string.IsNullOrWhiteSpace(value) ? null : value.Trim();

	[GeneratedRegex("^[a-z0-9][a-z0-9:_-]{0,63}$", RegexOptions.CultureInvariant)]
	private static partial Regex LayoutKeyRegex();

	[GeneratedRegex("^SHA256:[A-Za-z0-9+/]{43}$", RegexOptions.CultureInvariant)]
	private static partial Regex HostKeyPinRegex();
}
