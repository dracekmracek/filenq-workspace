// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles.Secrets;
using FilenQ.TestSupport.Secrets;

namespace FilenQ.Profiles.Tests;

/// <summary>The in-memory store against the rules every <see cref="ISecretStore"/> follows.</summary>
[TestClass]
public sealed class InMemorySecretStoreContractTests : SecretStoreContractTests
{
	protected override ISecretStore CreateStore()
		=> new InMemorySecretStore();
}
