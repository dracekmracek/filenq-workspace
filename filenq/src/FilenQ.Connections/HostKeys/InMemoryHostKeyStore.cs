// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Connections.HostKeys;

/// <summary>
/// Process-lifetime <see cref="IHostKeyStore"/>. Suitable for tests and for sessions that must not persist trust.
/// A persistent store (SQLite or an OpenSSH <c>known_hosts</c> file) is a separate, later slice.
/// </summary>
public sealed class InMemoryHostKeyStore : IHostKeyStore
{
	private readonly Lock _gate = new();
	private readonly Dictionary<HostEndpoint, List<HostPublicKey>> _keys = [];

	public ValueTask<IReadOnlyList<HostPublicKey>> GetKeysAsync(HostEndpoint host, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(host);
		cancellationToken.ThrowIfCancellationRequested();

		lock (_gate)
		{
			IReadOnlyList<HostPublicKey> snapshot = _keys.TryGetValue(host, out List<HostPublicKey>? list)
				? list.ToArray()
				: [];

			return ValueTask.FromResult(snapshot);
		}
	}

	public ValueTask AddAsync(TrustedHostKey key, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(key);
		cancellationToken.ThrowIfCancellationRequested();

		lock (_gate)
		{
			if (!_keys.TryGetValue(key.Host, out List<HostPublicKey>? list))
				_keys[key.Host] = list = [];

			if (list.Contains(key.Key))
				return ValueTask.CompletedTask;

			// Replacing a trusted key is a deliberate act (RemoveHostAsync), never a side effect of approving a prompt.
			HostPublicKey? sameType = list.Find(existing => string.Equals(existing.KeyType, key.Key.KeyType, StringComparison.Ordinal));
			if (sameType is not null)
				throw new HostKeyConflictException(key.Host, sameType, key.Key);

			list.Add(key.Key);
		}

		return ValueTask.CompletedTask;
	}

	public ValueTask<int> RemoveHostAsync(HostEndpoint host, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(host);
		cancellationToken.ThrowIfCancellationRequested();

		lock (_gate)
		{
			int removed = _keys.Remove(host, out List<HostPublicKey>? list) ? list.Count : 0;
			return ValueTask.FromResult(removed);
		}
	}
}
