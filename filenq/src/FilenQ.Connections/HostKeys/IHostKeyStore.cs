// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Connections.HostKeys;

/// <summary>A key the user has explicitly decided to trust for a host.</summary>
public sealed record TrustedHostKey(HostEndpoint Host, HostPublicKey Key, DateTimeOffset AddedAtUtc);

/// <summary>
/// A different key of an already trusted key type was offered for a host. That is a key replacement, which must never
/// happen as a side effect of approving a connection prompt: call <see cref="IHostKeyStore.RemoveHostAsync"/> first.
/// </summary>
public sealed class HostKeyConflictException(HostEndpoint host, HostPublicKey trusted, HostPublicKey offered)
	: InvalidOperationException($"A different {offered.KeyType} key is already trusted for {host} ({trusted.FingerprintSha256}). Forget the host key explicitly before trusting {offered.FingerprintSha256}.")
{
	public HostEndpoint Host { get; } = host;

	public HostPublicKey Trusted { get; } = trusted;

	public HostPublicKey Offered { get; } = offered;
}

/// <summary>
/// Persistent set of trusted SSH host keys. Implementations must be safe for concurrent use.
/// Adding a key is a trust decision: callers may only invoke <see cref="AddAsync"/> after the user
/// approved the displayed fingerprint. The tunnel never writes to the store on its own.
/// </summary>
public interface IHostKeyStore
{
	/// <summary>Returns all keys trusted for <paramref name="host"/>. An empty list means the host is unknown.</summary>
	ValueTask<IReadOnlyList<HostPublicKey>> GetKeysAsync(HostEndpoint host, CancellationToken cancellationToken);

	/// <summary>
	/// Trusts <paramref name="key"/> for <paramref name="host"/>. Adding an already trusted key is a no-op. A host may
	/// trust several keys of different types (for example ed25519 and RSA), but never two different keys of the same type.
	/// </summary>
	/// <exception cref="HostKeyConflictException">A different key of the same type is already trusted for the host.</exception>
	ValueTask AddAsync(TrustedHostKey key, CancellationToken cancellationToken);

	/// <summary>
	/// Forgets every key for <paramref name="host"/>. This is the only way to accept a replaced server key and must
	/// be a deliberate, user-visible action (for example "Forget host key" after the administrator confirmed a rebuild).
	/// </summary>
	/// <returns>The number of keys removed.</returns>
	ValueTask<int> RemoveHostAsync(HostEndpoint host, CancellationToken cancellationToken);
}
