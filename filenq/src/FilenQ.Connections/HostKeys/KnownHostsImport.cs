// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;

namespace FilenQ.Connections.HostKeys;

/// <summary>
/// Keys of one type that cannot be taken over for a host, because the store trusts one of that type already or the file has two of them and FilenQ trusts one key per type. Neither is chosen: a key
/// that replaces another is a decision of the user (<see cref="IHostKeyStore.RemoveHostAsync"/>), and which of two keys is the right one is not for an import to guess.
/// </summary>
/// <param name="KeyType">For example <c>ssh-ed25519</c>.</param>
/// <param name="Trusted">The key that the store trusts for the host, or <see langword="null"/> when it trusts none of this type.</param>
/// <param name="InFile">The keys of the file that were not taken over.</param>
public sealed record KnownHostsConflict(string KeyType, HostPublicKey? Trusted, ImmutableArray<HostPublicKey> InFile);

/// <summary>What importing from a <c>known_hosts</c> file would do for one host.</summary>
/// <param name="Host">The host.</param>
/// <param name="ToAdd">Keys that the file has and the store has not; these are trusted by the import.</param>
/// <param name="AlreadyTrusted">Keys of the file that the store trusts already.</param>
/// <param name="Conflicts">Keys that are left out because they would replace or compete with another.</param>
/// <param name="Revoked">Keys that the file lists for the host and revokes; never trusted.</param>
/// <param name="HasCertificateAuthority">The file knows a certificate authority for the host; FilenQ does not check host certificates, so the host key is still asked about at the first connection.</param>
public sealed record KnownHostsImportItem(
	HostEndpoint Host,
	ImmutableArray<HostPublicKey> ToAdd,
	ImmutableArray<HostPublicKey> AlreadyTrusted,
	ImmutableArray<KnownHostsConflict> Conflicts,
	ImmutableArray<HostPublicKey> Revoked,
	bool HasCertificateAuthority);

/// <summary>What importing from a <c>known_hosts</c> file would do.</summary>
/// <param name="Items">The hosts that the file says something about, in the order that they were asked for.</param>
/// <param name="NotInFile">The hosts that the file says nothing about.</param>
public sealed record KnownHostsImportPlan(ImmutableArray<KnownHostsImportItem> Items, ImmutableArray<HostEndpoint> NotInFile)
{
	/// <summary>The number of keys that the import would trust.</summary>
	public int KeysToAdd => Items.Sum(static item => item.ToAdd.Length);

	/// <summary>The number of hosts that the import would trust a key for.</summary>
	public int HostsToAdd => Items.Count(static item => !item.ToAdd.IsEmpty);
}

/// <summary>A key that was not taken over when the import was applied, because the store changed since it was planned.</summary>
public sealed record KnownHostsImportConflict(HostEndpoint Host, HostPublicKey Offered, HostPublicKey Trusted);

/// <summary>What an import did.</summary>
/// <param name="Added">The number of keys that were trusted.</param>
/// <param name="Conflicts">Keys that were planned and were not added because a different key of their type was trusted in the meantime.</param>
public sealed record KnownHostsImportResult(int Added, ImmutableArray<KnownHostsImportConflict> Conflicts);

/// <summary>
/// Takes over host keys from a <c>known_hosts</c> file, for hosts that the caller names (the hosts of the profiles that were imported). Planning reads and decides nothing about the store; applying adds only
/// what the plan says, as a key the user was shown and agreed to. Nothing is ever replaced or removed.
/// </summary>
public static class KnownHostsImport
{
	/// <summary>Works out what to do for <paramref name="hosts"/>, each once.</summary>
	/// <exception cref="HostKeyStoreException">The store cannot be read.</exception>
	public static async ValueTask<KnownHostsImportPlan> PlanAsync(KnownHostsFile file, IEnumerable<HostEndpoint> hosts, IHostKeyStore store, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(file);
		ArgumentNullException.ThrowIfNull(hosts);
		ArgumentNullException.ThrowIfNull(store);

		ImmutableArray<KnownHostsImportItem>.Builder items = ImmutableArray.CreateBuilder<KnownHostsImportItem>();
		ImmutableArray<HostEndpoint>.Builder notInFile = ImmutableArray.CreateBuilder<HostEndpoint>();

		foreach (HostEndpoint host in hosts.Distinct())
		{
			cancellationToken.ThrowIfCancellationRequested();

			KnownHostsLookup lookup = file.Lookup(host);

			if (lookup.IsEmpty)
			{
				notInFile.Add(host);

				continue;
			}

			IReadOnlyList<HostPublicKey> trusted = await store.GetKeysAsync(host, cancellationToken).ConfigureAwait(false);

			items.Add(PlanHost(lookup, trusted));
		}

		return new KnownHostsImportPlan(items.ToImmutable(), notInFile.ToImmutable());
	}

	/// <summary>Trusts the keys that <paramref name="plan"/> says to, as of <paramref name="addedAtUtc"/>.</summary>
	/// <exception cref="HostKeyStoreException">The store cannot be written.</exception>
	public static async ValueTask<KnownHostsImportResult> ApplyAsync(KnownHostsImportPlan plan, IHostKeyStore store, DateTimeOffset addedAtUtc, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(plan);
		ArgumentNullException.ThrowIfNull(store);

		int added = 0;
		ImmutableArray<KnownHostsImportConflict>.Builder conflicts = ImmutableArray.CreateBuilder<KnownHostsImportConflict>();

		foreach (KnownHostsImportItem item in plan.Items)
		{
			foreach (HostPublicKey key in item.ToAdd)
			{
				cancellationToken.ThrowIfCancellationRequested();

				try
				{
					await store.AddAsync(new TrustedHostKey(item.Host, key, addedAtUtc), cancellationToken).ConfigureAwait(false);
					added++;
				}
				catch (HostKeyConflictException ex)
				{
					conflicts.Add(new KnownHostsImportConflict(item.Host, key, ex.Trusted));
				}
			}
		}

		return new KnownHostsImportResult(added, conflicts.ToImmutable());
	}

	private static KnownHostsImportItem PlanHost(KnownHostsLookup lookup, IReadOnlyList<HostPublicKey> trusted)
	{
		List<HostPublicKey> toAdd = [];
		List<HostPublicKey> alreadyTrusted = [];
		List<KnownHostsConflict> conflicts = [];

		// The order of the file, by type of key: the first type that appears is the first reported.
		foreach (IGrouping<string, HostPublicKey> group in lookup.Keys.GroupBy(static key => key.KeyType, StringComparer.Ordinal))
		{
			HostPublicKey? existing = trusted.FirstOrDefault(key => string.Equals(key.KeyType, group.Key, StringComparison.Ordinal));
			List<HostPublicKey> inFile = [.. group];

			if (existing is null)
			{
				if (inFile.Count is 1)
					toAdd.Add(inFile[0]);
				else
					conflicts.Add(new KnownHostsConflict(group.Key, null, [.. inFile]));

				continue;
			}

			if (inFile.Remove(existing))
				alreadyTrusted.Add(existing);

			if (inFile.Count > 0)
				conflicts.Add(new KnownHostsConflict(group.Key, existing, [.. inFile]));
		}

		return new KnownHostsImportItem(lookup.Host, [.. toAdd], [.. alreadyTrusted], [.. conflicts], lookup.Revoked, lookup.HasCertificateAuthority);
	}
}
