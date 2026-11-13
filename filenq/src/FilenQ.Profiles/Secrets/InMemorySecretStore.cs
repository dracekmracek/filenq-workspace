// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Concurrent;

namespace FilenQ.Profiles.Secrets;

/// <summary>
/// Process-lifetime <see cref="ISecretStore"/>: nothing is written anywhere and everything is lost when the process ends.
/// For tests and for sessions that must not persist a credential. It is not the product's secret storage.
/// </summary>
public sealed class InMemorySecretStore : ISecretStore
{
	private readonly ConcurrentDictionary<SecretRef, string> _secrets = new();

	/// <summary>Number of secrets held (never their content).</summary>
	public int Count
		=> _secrets.Count;

	public ValueTask<string?> GetAsync(SecretRef reference, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		ThrowIfEmpty(reference);

		return ValueTask.FromResult(_secrets.TryGetValue(reference, out string? secret) ? secret : null);
	}

	public ValueTask SetAsync(SecretRef reference, string secret, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(secret);
		cancellationToken.ThrowIfCancellationRequested();
		ThrowIfEmpty(reference);

		// The same rule as every store (ISecretStore): an empty secret is no secret, so nothing is stored for it.
		if (secret.Length == 0)
			throw new ArgumentException("A secret cannot be empty. Delete the secret instead.", nameof(secret));

		_secrets[reference] = secret;
		return ValueTask.CompletedTask;
	}

	public ValueTask<bool> DeleteAsync(SecretRef reference, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		ThrowIfEmpty(reference);

		return ValueTask.FromResult(_secrets.TryRemove(reference, out _));
	}

	private static void ThrowIfEmpty(SecretRef reference)
	{
		if (reference.IsEmpty)
			throw new ArgumentException("An empty secret reference refers to nothing.", nameof(reference));
	}
}
