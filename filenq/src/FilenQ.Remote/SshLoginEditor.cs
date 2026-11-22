// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Globalization;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Secrets;
using FilenQ.Profiles.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilenQ.Remote;

/// <summary>A secret that saving a login stores. Its text cannot be read from outside this library and is not part of <see cref="ToString"/>.</summary>
public sealed class SecretWrite
{
	internal SecretWrite(SecretRef reference, string secret)
	{
		Reference = reference;
		Secret = secret;
	}

	/// <summary>Where the secret is stored.</summary>
	public SecretRef Reference { get; }

	internal string Secret { get; }

	public override string ToString()
		=> $"A {Reference.Purpose} to store";
}

/// <summary>What saving a login will do, worked out before anything is written.</summary>
/// <param name="Profile">The host as it will be stored: normalized, with the login in place.</param>
/// <param name="Login">The login as it will be stored.</param>
/// <param name="Writes">The secrets to store before the host is.</param>
public sealed record SshLoginPlan(HostProfile Profile, SshEndpoint Login, ImmutableArray<SecretWrite> Writes);

/// <summary>A login that was saved: the host as the store has it now, and the identity of the login.</summary>
public sealed record SshLoginSaved(HostProfile Profile, SshEndpoint Login);

/// <summary>
/// Adds, changes and removes the SSH logins of a host. Everything a form needs that is not the form itself is here, so that it can be tested
/// without a window: what a person typed becomes a login that passes the rules of the profile store, the secrets that were typed reach the secret
/// store, and a save that fails leaves the secrets as they were.
/// </summary>
/// <remarks>
/// A login is an SSH endpoint of a host. The password and the passphrase of its key file are stored in the secret store, never in the profile
/// file, which holds references only. The store that is given here must be the one the profile store was given too: the profile store deletes
/// the secrets that a login no longer refers to, which are the ones of a login that was removed and the ones that a changed login does not keep.
/// </remarks>
public static class SshLoginEditor
{
	/// <summary>The port of SSH, which a new login starts with.</summary>
	public const int DefaultPort = 22;

	/// <summary>A host name that is good for an address, used to try one part of an address without the others.</summary>
	private const string Placeholder = "localhost";

	/// <summary>
	/// Works out the host as it would be stored with the login of <paramref name="input"/>, and the secrets to store. Nothing is written.
	/// </summary>
	/// <param name="profile">The host, as it was last read from the store.</param>
	/// <param name="loginId">The login to change, or <see langword="null"/> to add one.</param>
	/// <exception cref="ArgumentException"><paramref name="loginId"/> is not the identity of an SSH login of the host.</exception>
	/// <exception cref="ProfileValidationException">The entries are not acceptable. The text of a problem names the entry and never contains a secret.</exception>
	public static SshLoginPlan Plan(HostProfile profile, Guid? loginId, SshLoginInput input)
	{
		ArgumentNullException.ThrowIfNull(profile);
		ArgumentNullException.ThrowIfNull(input);

		ImmutableArray<ProfileEndpoint> endpoints = profile.Endpoints.IsDefault ? [] : profile.Endpoints;
		int index = loginId is { } id ? IndexOfLogin(endpoints, id) : endpoints.Length;
		SshEndpoint? existing = loginId is null ? null : (SshEndpoint)endpoints[index];

		Guid identity = existing?.Id ?? HostProfile.NewId();
		SshAuthMethod method = input.Method ?? existing?.Authentication ?? SshAuthMethod.Password;
		string path = $"Endpoints[{index}]";

		List<ProfileProblem> problems = [];
		List<SecretWrite> writes = [];

		SecretRef? password = PlanSecret(
			new(profile.Id, identity, SecretPurpose.Password),
			method == SshAuthMethod.Password,
			existing?.Password,
			input.Password,
			$"{path}.Password",
			"password",
			problems,
			writes);

		SecretRef? passphrase = PlanSecret(
			new(profile.Id, identity, SecretPurpose.KeyPassphrase),
			method == SshAuthMethod.PrivateKey,
			existing?.KeyPassphrase,
			input.KeyPassphrase,
			$"{path}.KeyPassphrase",
			"passphrase",
			problems,
			writes);

		SshEndpoint login = (existing ?? new SshEndpoint { Id = identity }) with
		{
			Name = input.Name,
			Host = input.Host,
			Port = input.Port,
			UserName = input.UserName,
			Authentication = method,
			Password = password,
			PrivateKeyPath = method is SshAuthMethod.PrivateKey or SshAuthMethod.Agent ? input.PrivateKeyPath : null,
			KeyPassphrase = passphrase,
			LegacyAlgorithms = input.LegacyAlgorithms,
			DefaultRemoteFolder = input.DefaultRemoteFolder,
			JumpHost = PlanJumpHost(existing, input.JumpHost, path, problems),
		};

		HostProfile candidate = ProfileValidator.Normalize(profile with { Endpoints = existing is null ? endpoints.Add(login) : endpoints.SetItem(index, login) });
		login = (SshEndpoint)candidate.Endpoints[index];

		problems.AddRange(ProfileValidator.Validate(candidate));

		// The login is opened through an sftp:// address, so each part has to be one that such an address can carry; the folder is stored the way that address writes it.
		string? folder = CheckAddress(problems, path, login);

		if (folder is not null && !string.Equals(folder, login.DefaultRemoteFolder, StringComparison.Ordinal))
		{
			login = login with { DefaultRemoteFolder = folder };
			candidate = candidate with { Endpoints = candidate.Endpoints.SetItem(index, login) };
		}

		if (problems.Count > 0)
			throw new ProfileValidationException([.. problems]);

		return new SshLoginPlan(candidate, login, [.. writes]);
	}

	/// <summary>
	/// Saves a login: the secrets that were typed first, then the host. When the host is not saved, for whatever reason, the secrets are put back as
	/// they were, so that a failed save changes nothing a person can see.
	/// </summary>
	/// <param name="store">Where the hosts are kept.</param>
	/// <param name="secrets">Where the secrets are kept; the one that <paramref name="store"/> was given.</param>
	/// <param name="profile">The host, as it was last read from the store.</param>
	/// <param name="loginId">The login to change, or <see langword="null"/> to add one.</param>
	/// <exception cref="ProfileValidationException">The entries are not acceptable. Nothing was written.</exception>
	/// <exception cref="ProfileConflictException">The host was changed since <paramref name="profile"/> was read. Nothing was changed.</exception>
	/// <exception cref="SecretStoreException">A secret could not be stored. Nothing was changed.</exception>
	public static async ValueTask<SshLoginSaved> SaveAsync(
		ProfileStore store,
		ISecretStore secrets,
		HostProfile profile,
		Guid? loginId,
		SshLoginInput input,
		ILogger? logger = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(store);
		ArgumentNullException.ThrowIfNull(secrets);

		return await CommitAsync(store, secrets, Plan(profile, loginId, input), logger ?? NullLogger.Instance, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>Stores the secrets of a plan, then the host. Whatever fails after a secret was stored takes the secrets that were stored back.</summary>
	internal static async ValueTask<SshLoginSaved> CommitAsync(ProfileStore store, ISecretStore secrets, SshLoginPlan plan, ILogger logger, CancellationToken cancellationToken)
	{
		List<(SecretRef Reference, string? Previous)> written = [];

		try
		{
			foreach (SecretWrite write in plan.Writes)
			{
				// Listed before the write, so that a write that fails half way is put back as well.
				written.Add((write.Reference, await ReadPreviousAsync(secrets, write.Reference, cancellationToken).ConfigureAwait(false)));

				await secrets.SetAsync(write.Reference, write.Secret, cancellationToken).ConfigureAwait(false);
			}

			HostProfile saved = await store.UpdateAsync(plan.Profile, cancellationToken).ConfigureAwait(false);

			return new SshLoginSaved(saved, plan.Login);
		}
		catch
		{
			await RestoreAsync(secrets, written, logger).ConfigureAwait(false);

			throw;
		}
	}

	/// <summary>Removes a login. The secrets that it kept are deleted by the store.</summary>
	/// <exception cref="ArgumentException"><paramref name="loginId"/> is not the identity of an SSH login of the host.</exception>
	/// <exception cref="ProfileValidationException">Another host uses the login as a jump host or a tunnel.</exception>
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
			if (endpoints[index] is SshEndpoint login && login.Id == loginId)
				return index;
		}

		throw new ArgumentException("The host has no SSH login with this identity.", nameof(loginId));
	}

	/// <summary>
	/// The reference that the login keeps for one secret: none when the secret is not used by the method or is asked for every time, otherwise the
	/// reference, with the typed secret queued for storing, or the stored one kept.
	/// </summary>
	private static SecretRef? PlanSecret(
		SecretRef reference,
		bool usedByMethod,
		SecretRef? stored,
		SecretInput input,
		string path,
		string name,
		List<ProfileProblem> problems,
		List<SecretWrite> writes)
	{
		if (!usedByMethod || !input.Save)
			return null;

		if (!string.IsNullOrEmpty(input.Typed))
		{
			if (input.Typed.Length > SecretLimits.GuaranteedLength)
			{
				problems.Add(new(path, string.Create(CultureInfo.CurrentCulture, $"The {name} is longer than {SecretLimits.GuaranteedLength:N0} characters, which is the most that can be kept.")));

				return null;
			}

			writes.Add(new SecretWrite(reference, input.Typed));

			return reference;
		}

		if (stored == reference)
			return reference;

		problems.Add(new(path, $"Type the {name} to keep it, or choose to be asked for it at every connection."));

		return null;
	}

	/// <summary>
	/// The jump host that the login keeps. Whether the login it names is saved, is an SSH login and makes no cycle or too long a chain is a rule of the whole
	/// set of hosts, which the profile store enforces when the host is saved (<see cref="JumpHostChoices"/> lists what passes).
	/// </summary>
	private static EndpointRef? PlanJumpHost(SshEndpoint? existing, SshJumpHostInput input, string path, List<ProfileProblem> problems)
	{
		switch (input.Kind)
		{
			case SshJumpHostKind.Keep:
				return existing?.JumpHost;

			case SshJumpHostKind.None:
				return null;

			case SshJumpHostKind.Login:
				if (!input.Login.IsEmpty)
					return input.Login;

				problems.Add(new($"{path}.JumpHost", "Choose a login to connect through, or none."));

				return null;

			default:
				problems.Add(new($"{path}.JumpHost", "The way to connect is not one of the known values."));

				return null;
		}
	}

	/// <summary>
	/// Tries the parts of the address of a login that the validator has only part of the rules for, each on its own with good values for the others, so that
	/// every part that is wrong is reported and not only the first. (The host and the port follow the rules of an sftp:// address already: the validator uses
	/// the same.) Returns the folder in the form that the address writes it.
	/// </summary>
	private static string? CheckAddress(List<ProfileProblem> problems, string path, SshEndpoint login)
	{
		if (login.UserName is { } user)
			_ = TryCreate(problems, new($"{path}.UserName", "This user name cannot be used in an sftp:// address."), () => SftpUrl.Create(Placeholder, DefaultPort, user));

		return login.DefaultRemoteFolder is { } folder
			? TryCreate(problems, new($"{path}.DefaultRemoteFolder", "The folder must be an absolute path on the server, such as /var/www, without control characters."), () => SftpUrl.Create(Placeholder, DefaultPort, null, folder))?.Path
			: null;
	}

	private static SftpUrl? TryCreate(List<ProfileProblem> problems, ProfileProblem problem, Func<SftpUrl> create)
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

	private static async ValueTask<string?> ReadPreviousAsync(ISecretStore secrets, SecretRef reference, CancellationToken cancellationToken)
	{
		try
		{
			return await secrets.GetAsync(reference, cancellationToken).ConfigureAwait(false);
		}
		catch (SecretStoreException ex) when (ex.Failure == SecretStoreFailure.InvalidData)
		{
			// What cannot be read cannot be put back. It is being replaced, so a person who wants a new secret is not stopped by an old one that is damaged.
			return null;
		}
	}

	private static async ValueTask RestoreAsync(ISecretStore secrets, List<(SecretRef Reference, string? Previous)> written, ILogger logger)
	{
		for (int index = written.Count - 1; index >= 0; index--)
		{
			(SecretRef reference, string? previous) = written[index];

			try
			{
				// Not the caller's token: a save that was canceled must not leave a secret that the host does not refer to.
				if (previous is null)
					await secrets.DeleteAsync(reference, CancellationToken.None).ConfigureAwait(false);
				else
					await secrets.SetAsync(reference, previous, CancellationToken.None).ConfigureAwait(false);
			}
#pragma warning disable CA1031 // The caller has a failure to report; one that cannot be put back is logged and must not hide it.
			catch (Exception ex)
#pragma warning restore CA1031
			{
				RemoteLog.SecretNotRestored(logger, reference.Purpose, ex.GetType());
			}
		}
	}
}
