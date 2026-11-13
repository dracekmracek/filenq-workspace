// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Profiles.Secrets;

/// <summary>
/// Holds the secrets that profiles refer to by <see cref="SecretRef"/>. The production implementation must use the operating
/// system's secret storage (the Windows choice is an open decision, <c>docs/SECURITY_MODEL.md</c> F2); this library defines only the
/// contract. Implementations must be safe for concurrent use, must never write a secret to a log, and must not throw an exception
/// whose message contains one.
/// </summary>
public interface ISecretStore
{
	/// <summary>Returns the secret, or <see langword="null"/> when none is stored under <paramref name="reference"/>.</summary>
	ValueTask<string?> GetAsync(SecretRef reference, CancellationToken cancellationToken);

	/// <summary>Stores <paramref name="secret"/>, replacing an existing one.</summary>
	ValueTask SetAsync(SecretRef reference, string secret, CancellationToken cancellationToken);

	/// <summary>Removes the secret. Returns <see langword="false"/> when there was none.</summary>
	ValueTask<bool> DeleteAsync(SecretRef reference, CancellationToken cancellationToken);
}
