// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using FilenQ.Profiles.Storage;
using Microsoft.Extensions.Logging;

namespace FilenQ.Profiles.Secrets;

/// <summary>
/// What every form of an endpoint does with a secret that a person may keep: works out which reference the endpoint keeps and which secret has to be stored
/// for it (<see cref="Plan"/>), and stores the secrets before the host that refers to them (<see cref="CommitAsync"/>). The forms of the SSH logins and of the
/// databases share it, so that a secret is never kept in one of them in a way that is different from the other.
/// </summary>
/// <remarks>
/// The secret goes into the secret store first and the host after it, so that a host that refers to a secret that was not stored cannot be written; when the
/// host is not written, for whatever reason, the secrets are put back as they were, so that a failed save changes nothing a person can see. The store that is
/// given must be the one the profile store was given too: the profile store deletes the secrets that an endpoint no longer refers to.
/// </remarks>
public static class EndpointSecrets
{
	/// <summary>
	/// The reference that an endpoint keeps for one secret: none when the secret is not used or is asked for every time, otherwise the reference, with the typed
	/// secret queued for storing, or the stored one kept.
	/// </summary>
	/// <param name="reference">The reference that belongs to the endpoint and the purpose.</param>
	/// <param name="usedByMethod">Whether the way the endpoint signs in uses this secret at all; a secret that is not used is never kept.</param>
	/// <param name="stored">The reference that the endpoint has now. It is kept only when it is exactly <paramref name="reference"/>: a reference that was copied from another endpoint would make this one read that endpoint's secret.</param>
	/// <param name="input">What the person decided.</param>
	/// <param name="path">The entry of the form that a problem is about.</param>
	/// <param name="name">What the secret is called in the text of a problem (a password, a passphrase).</param>
	/// <param name="problems">Receives what is wrong. The text never repeats a secret.</param>
	/// <param name="writes">Receives the secret to store, if there is one.</param>
	public static SecretRef? Plan(
		SecretRef reference,
		bool usedByMethod,
		SecretRef? stored,
		SecretInput input,
		string path,
		string name,
		List<ProfileProblem> problems,
		List<SecretWrite> writes)
	{
		ArgumentNullException.ThrowIfNull(problems);
		ArgumentNullException.ThrowIfNull(writes);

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

	/// <summary>Stores the secrets, then the host. Whatever fails after a secret was stored takes the secrets that were stored back.</summary>
	/// <param name="store">Where the hosts are kept.</param>
	/// <param name="secrets">Where the secrets are kept; the one that <paramref name="store"/> was given.</param>
	/// <param name="profile">The host as it is to be stored, with the references that <paramref name="writes"/> are for.</param>
	/// <param name="writes">The secrets to store, in the order in which they are stored (and taken back in the reverse).</param>
	/// <param name="logger">Receives the kind of a failure to take a secret back, never the secret.</param>
	/// <returns>The host as the store has it now.</returns>
	/// <exception cref="ProfileConflictException">The host was changed since it was read. Nothing was changed.</exception>
	/// <exception cref="SecretStoreException">A secret could not be stored. Nothing was changed.</exception>
	public static async ValueTask<HostProfile> CommitAsync(
		ProfileStore store,
		ISecretStore secrets,
		HostProfile profile,
		IReadOnlyList<SecretWrite> writes,
		ILogger logger,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(store);
		ArgumentNullException.ThrowIfNull(secrets);
		ArgumentNullException.ThrowIfNull(profile);
		ArgumentNullException.ThrowIfNull(writes);
		ArgumentNullException.ThrowIfNull(logger);

		List<(SecretRef Reference, string? Previous)> written = [];

		try
		{
			foreach (SecretWrite write in writes)
			{
				// Listed before the write, so that a write that fails half way is put back as well.
				written.Add((write.Reference, await ReadPreviousAsync(secrets, write.Reference, cancellationToken).ConfigureAwait(false)));

				await secrets.SetAsync(write.Reference, write.Secret, cancellationToken).ConfigureAwait(false);
			}

			return await store.UpdateAsync(profile, cancellationToken).ConfigureAwait(false);
		}
		catch
		{
			await RestoreAsync(secrets, written, logger).ConfigureAwait(false);

			throw;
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
				ProfileStoreLog.SecretNotRestored(logger, reference.Purpose, ex.GetType());
			}
		}
	}
}
