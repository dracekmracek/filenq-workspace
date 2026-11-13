// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles.Secrets;
using FilenQ.TestSupport.Secrets;

namespace FilenQ.Secrets.Windows.Tests;

/// <summary>
/// The Windows store's logic against the rules every <see cref="ISecretStore"/> follows, with a fake in place of the Windows credential API.
/// It runs on every operating system and shows that the logic meets the contract; it says nothing about the Windows API itself
/// (see <see cref="NativeWindowsSecretStoreContractTests"/>).
/// </summary>
[TestClass]
public sealed class FakeBackedSecretStoreContractTests : SecretStoreContractTests, IDisposable
{
	private readonly FakeCredentialApi _api = new();

	protected override ISecretStore CreateStore()
		=> new WindowsSecretStore(_api);

	// MSTest disposes the instance after each test.
	public void Dispose()
		=> _api.Dispose();
}
