// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles.Secrets;

namespace FilenQ.Profiles.Tests;

/// <summary>A secret store whose deletions fail, as a locked-down vault or a broken credential service would.</summary>
internal sealed class ThrowingSecretStore : ISecretStore
{
	public int DeleteCalls { get; private set; }

	public ValueTask<string?> GetAsync(SecretRef reference, CancellationToken cancellationToken)
		=> throw new IOException("The vault is not available.");

	public ValueTask SetAsync(SecretRef reference, string secret, CancellationToken cancellationToken)
		=> throw new IOException("The vault is not available.");

	public ValueTask<bool> DeleteAsync(SecretRef reference, CancellationToken cancellationToken)
	{
		DeleteCalls++;
		throw new IOException("The vault is not available.");
	}
}
