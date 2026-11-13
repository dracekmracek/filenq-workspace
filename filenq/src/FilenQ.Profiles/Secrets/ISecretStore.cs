// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Profiles.Secrets;

/// <summary>
/// Holds the secrets that profiles refer to by <see cref="SecretRef"/>. The production implementation must use the operating
/// system's secret storage; for Windows that is <c>docs/DECISIONS/ADR-002-windows-secret-storage.md</c>, which is provisional.
/// This library defines the contract and an in-memory implementation for tests.
/// </summary>
/// <remarks>
/// Every implementation follows these rules, and <c>filenq/tests/FilenQ.TestSupport/Secrets/SecretStoreContractTests.cs</c> checks them:
/// <list type="bullet">
/// <item>It is safe for concurrent use.</item>
/// <item>A secret is a string of at least one and at most <see cref="SecretLimits.GuaranteedLength"/> UTF-16 code units; a store may accept more.
/// An empty secret, or one that is too long for the store, is an <see cref="ArgumentException"/>. A secret that is stored is returned exactly,
/// whatever characters it has.</item>
/// <item>An empty <see cref="SecretRef"/> is an <see cref="ArgumentException"/>.</item>
/// <item>Cancellation is an <see cref="OperationCanceledException"/> and happens before any change. An operation that has already reached the
/// operating system is not interrupted.</item>
/// <item>Any other failure is a <see cref="SecretStoreException"/>.</item>
/// <item>A secret is never written to a log, and no exception message contains a secret, a key or a reference.</item>
/// </list>
/// </remarks>
public interface ISecretStore
{
	/// <summary>Returns the secret, or <see langword="null"/> when none is stored under <paramref name="reference"/>.</summary>
	ValueTask<string?> GetAsync(SecretRef reference, CancellationToken cancellationToken);

	/// <summary>Stores <paramref name="secret"/>, replacing an existing one.</summary>
	ValueTask SetAsync(SecretRef reference, string secret, CancellationToken cancellationToken);

	/// <summary>Removes the secret. Returns <see langword="false"/> when there was none.</summary>
	ValueTask<bool> DeleteAsync(SecretRef reference, CancellationToken cancellationToken);
}
