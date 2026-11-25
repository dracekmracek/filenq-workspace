// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Secrets;
using FilenQ.Profiles.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilenQ.Remote;

/// <summary>What saving an FTP login will do, worked out before anything is written.</summary>
/// <param name="Profile">The host as it will be stored: normalized, with the login in place.</param>
/// <param name="Login">The login as it will be stored.</param>
/// <param name="Writes">The secrets to store before the host is.</param>
public sealed record FtpLoginPlan(HostProfile Profile, FtpEndpoint Login, ImmutableArray<SecretWrite> Writes);

/// <summary>An FTP login that was saved: the host as the store has it now, and the identity of the login.</summary>
public sealed record FtpLoginSaved(HostProfile Profile, FtpEndpoint Login);

/// <summary>
/// Adds, changes and removes the FTP logins of a host. Everything a form needs that is not the form itself is here, so that it can be tested without a window: what a person typed
/// becomes a login that passes the rules of the profile store, the password that was typed reaches the secret store, and a save that fails leaves the secrets as they were.
/// </summary>
/// <remarks>
/// A login is an FTP endpoint of a host. Its password is stored in the secret store, never in the profile file, which holds a reference only (as for an SSH login, and by the same
/// code: <see cref="EndpointSecrets"/>). The store that is given here must be the one the profile store was given too.
/// <para>
/// A login is protected by TLS unless a person decided otherwise, and deciding otherwise is not something that a form can do by a default or by accident: <see cref="FtpLoginInput.NoEncryptionConfirmed"/>
/// has to say that the question was asked and answered. A login without encryption has no certificate, so the entries about one are not kept.
/// </para>
/// </remarks>
public static class FtpLoginEditor
{
	/// <summary>The port of FTP and of FTPS with explicit TLS, which a new login starts with.</summary>
	public const int DefaultPort = 21;

	/// <summary>The port of FTPS with implicit TLS.</summary>
	public const int DefaultImplicitPort = 990;

	/// <summary>A host name that is good for an address, used to try one part of an address without the others.</summary>
	private const string Placeholder = "localhost";

	/// <summary>The port that a login with this protection usually has: 990 for implicit TLS, otherwise 21.</summary>
	public static int DefaultPortOf(FtpSecurity security)
		=> security == FtpSecurity.ImplicitTls ? DefaultImplicitPort : DefaultPort;

	/// <summary>Works out the host as it would be stored with the login of <paramref name="input"/>, and the secrets to store. Nothing is written.</summary>
	/// <param name="profile">The host, as it was last read from the store.</param>
	/// <param name="loginId">The login to change, or <see langword="null"/> to add one.</param>
	/// <exception cref="ArgumentException"><paramref name="loginId"/> is not the identity of an FTP login of the host.</exception>
	/// <exception cref="ProfileValidationException">The entries are not acceptable. The text of a problem names the entry and never contains a secret.</exception>
	public static FtpLoginPlan Plan(HostProfile profile, Guid? loginId, FtpLoginInput input)
	{
		ArgumentNullException.ThrowIfNull(profile);
		ArgumentNullException.ThrowIfNull(input);

		ImmutableArray<ProfileEndpoint> endpoints = profile.Endpoints.IsDefault ? [] : profile.Endpoints;
		int index = loginId is { } id ? IndexOfLogin(endpoints, id) : endpoints.Length;
		FtpEndpoint? existing = loginId is null ? null : (FtpEndpoint)endpoints[index];

		Guid identity = existing?.Id ?? HostProfile.NewId();
		FtpSecurity security = input.Security ?? existing?.Security ?? FtpSecurity.ExplicitTls;
		string path = $"Endpoints[{index}]";

		List<ProfileProblem> problems = [];
		List<SecretWrite> writes = [];

		// No encryption is a decision about the password and every file, so it is made out loud; a login that has it already is not asked again to be changed in another way.
		if (security == FtpSecurity.None && existing?.Security != FtpSecurity.None && !input.NoEncryptionConfirmed)
			problems.Add(new($"{path}.Security", "Using no encryption has to be confirmed: the password and every file would cross the network where anyone on the way can read and change them."));

		SecretRef? password = EndpointSecrets.Plan(
			new(profile.Id, identity, SecretPurpose.Password),
			usedByMethod: true,
			existing?.Password,
			input.Password,
			$"{path}.Password",
			"password",
			problems,
			writes);

		// There is no certificate without encryption, so the entries about one are not applicable (the store refuses a login that keeps them).
		bool encrypted = security != FtpSecurity.None;

		FtpEndpoint login = (existing ?? new FtpEndpoint { Id = identity }) with
		{
			Name = input.Name,
			Host = input.Host,
			Port = input.Port,
			UserName = input.UserName,
			Security = security,
			Password = password,
			ServerName = encrypted ? input.ServerName : null,
			RootCertificatePath = encrypted ? input.RootCertificatePath : null,
			CertificatePin = encrypted ? input.CertificatePin : null,
			DefaultRemoteFolder = input.DefaultRemoteFolder,
		};

		HostProfile candidate = ProfileValidator.Normalize(profile with { Endpoints = existing is null ? endpoints.Add(login) : endpoints.SetItem(index, login) });
		login = (FtpEndpoint)candidate.Endpoints[index];

		problems.AddRange(ProfileValidator.Validate(candidate));

		// The login is opened through an address of its own scheme, so each part has to be one that such an address can carry; the folder is stored the way that address writes it.
		string? folder = CheckAddress(problems, path, login);

		if (folder is not null && !string.Equals(folder, login.DefaultRemoteFolder, StringComparison.Ordinal))
		{
			login = login with { DefaultRemoteFolder = folder };
			candidate = candidate with { Endpoints = candidate.Endpoints.SetItem(index, login) };
		}

		if (problems.Count > 0)
			throw new ProfileValidationException([.. problems]);

		return new FtpLoginPlan(candidate, login, [.. writes]);
	}

	/// <summary>
	/// Saves a login: the password that was typed first, then the host. When the host is not saved, for whatever reason, the secrets are put back as they were, so that a failed save
	/// changes nothing a person can see.
	/// </summary>
	/// <param name="store">Where the hosts are kept.</param>
	/// <param name="secrets">Where the secrets are kept; the one that <paramref name="store"/> was given.</param>
	/// <param name="profile">The host, as it was last read from the store.</param>
	/// <param name="loginId">The login to change, or <see langword="null"/> to add one.</param>
	/// <exception cref="ProfileValidationException">The entries are not acceptable. Nothing was written.</exception>
	/// <exception cref="ProfileConflictException">The host was changed since <paramref name="profile"/> was read. Nothing was changed.</exception>
	/// <exception cref="SecretStoreException">A secret could not be stored. Nothing was changed.</exception>
	public static async ValueTask<FtpLoginSaved> SaveAsync(
		ProfileStore store,
		ISecretStore secrets,
		HostProfile profile,
		Guid? loginId,
		FtpLoginInput input,
		ILogger? logger = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(store);
		ArgumentNullException.ThrowIfNull(secrets);

		FtpLoginPlan plan = Plan(profile, loginId, input);
		HostProfile saved = await EndpointSecrets.CommitAsync(store, secrets, plan.Profile, plan.Writes, logger ?? NullLogger.Instance, cancellationToken).ConfigureAwait(false);

		return new FtpLoginSaved(saved, plan.Login);
	}

	/// <summary>Removes a login. The password that it kept is deleted by the store. Nothing connects through an FTP login, so nothing stops its removal.</summary>
	/// <exception cref="ArgumentException"><paramref name="loginId"/> is not the identity of an FTP login of the host.</exception>
	/// <exception cref="ProfileConflictException">The host was changed since <paramref name="profile"/> was read.</exception>
	public static ValueTask<HostProfile> RemoveAsync(ProfileStore store, HostProfile profile, Guid loginId, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(store);
		ArgumentNullException.ThrowIfNull(profile);

		ImmutableArray<ProfileEndpoint> endpoints = profile.Endpoints.IsDefault ? [] : profile.Endpoints;

		return store.UpdateAsync(profile with { Endpoints = endpoints.RemoveAt(IndexOfLogin(endpoints, loginId)) }, cancellationToken);
	}

	private static int IndexOfLogin(ImmutableArray<ProfileEndpoint> endpoints, Guid loginId)
	{
		for (int index = 0; index < endpoints.Length; index++)
		{
			if (endpoints[index] is FtpEndpoint login && login.Id == loginId)
				return index;
		}

		throw new ArgumentException("The host has no FTP login with this identity.", nameof(loginId));
	}

	/// <summary>
	/// Tries the parts of the address of a login that the validator has only part of the rules for, each on its own with good values for the others, so that every part that is wrong
	/// is reported and not only the first. Returns the folder in the form that the address writes it.
	/// </summary>
	private static string? CheckAddress(List<ProfileProblem> problems, string path, FtpEndpoint login)
	{
		// A protection that this version does not know is the validator's problem; there is no address to try.
		if (RemoteTargets.SchemeOf(login.Security) is not { } scheme)
			return null;

		if (login.UserName is { } user)
			_ = TryCreate(problems, new($"{path}.UserName", "This user name cannot be used in an FTP address."), () => RemoteUrl.Create(scheme, Placeholder, null, user));

		return login.DefaultRemoteFolder is { } folder
			? TryCreate(problems, new($"{path}.DefaultRemoteFolder", "The folder must be an absolute path on the server, such as /pub, without control characters."), () => RemoteUrl.Create(scheme, Placeholder, null, null, folder))?.Path
			: null;
	}

	private static RemoteUrl? TryCreate(List<ProfileProblem> problems, ProfileProblem problem, Func<RemoteUrl> create)
	{
		try
		{
			return create();
		}
		catch (ArgumentException)
		{
			// The validator refuses control characters in these entries already; one problem for an entry is enough.
			if (!problems.Any(existing => existing.Path == problem.Path))
				problems.Add(problem);

			return null;
		}
	}
}
