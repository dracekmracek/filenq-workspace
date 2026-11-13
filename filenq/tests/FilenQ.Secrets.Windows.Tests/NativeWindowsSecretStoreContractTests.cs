// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Runtime.InteropServices;
using FilenQ.Profiles.Secrets;
using FilenQ.Secrets.Windows.Credentials;
using FilenQ.TestSupport.Secrets;

namespace FilenQ.Secrets.Windows.Tests;

/// <summary>
/// The store over the real Windows Credential Manager against the same rules, plus checks of what the Credential Manager recorded. These are
/// the first tests that touch the real API. They run only on Windows and report themselves inconclusive elsewhere. They write synthetic
/// secrets under target names that start with <c>filenq/f11e0f1e</c> and delete them afterwards; a crashed run can leave entries with
/// that prefix in the Windows credential list, which are safe to remove.
/// </summary>
/// <remarks>
/// If these tests fail with Win32 error 1312 (no such logon session), the process runs in a logon session that has no credential set (for
/// example a network logon). That is a limit of the test environment and not necessarily a defect, and it is a real limit of the store too.
/// </remarks>
[TestClass]
public sealed class NativeWindowsSecretStoreContractTests : SecretStoreContractTests
{
	protected override ISecretStore CreateStore()
	{
		if (!OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The Windows Credential Manager exists only on Windows.");
			throw new InvalidOperationException("Unreachable: the test was reported as inconclusive.");
		}

		return new WindowsSecretStore();
	}

	[TestMethod]
	public async Task The_longest_secret_is_stored_and_one_more_character_is_refused()
	{
		SecretRef longest = NewReference();
		SecretRef tooLong = NewReference();
		string atLimit = new('L', WindowsSecretStore.MaxSecretLength);

		await Store.SetAsync(longest, atLimit, TestContext.CancellationToken);

		Assert.IsTrue(string.Equals(atLimit, await Store.GetAsync(longest, TestContext.CancellationToken), StringComparison.Ordinal));
		await Assert.ThrowsAsync<ArgumentException>(async () => await Store.SetAsync(tooLong, atLimit + "L", TestContext.CancellationToken));
		Assert.IsNull(await Store.GetAsync(tooLong, TestContext.CancellationToken));
	}

	[TestMethod]
	public async Task The_credential_manager_records_a_generic_credential_that_stays_on_this_computer()
	{
		if (!OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The Windows Credential Manager exists only on Windows.");
			return;
		}

		SecretRef reference = NewReference();
		await Store.SetAsync(reference, "synthetic-recorded-secret", TestContext.CancellationToken);

		// Read it back with the raw API, not through the store, to see what Windows recorded.
		RecordedCredential recorded = ReadRecorded(reference.Key);

		Assert.AreEqual(NativeMethods.CredTypeGeneric, recorded.Type);
		Assert.AreEqual(
			NativeMethods.CredPersistLocalMachine,
			recorded.Persist,
			"Windows recorded another persistence than 'this computer only'. If this is 3 (enterprise), the credential can be visible on other computers.");
		Assert.AreEqual((uint)("synthetic-recorded-secret".Length * sizeof(char)), recorded.BlobSize);
		Assert.AreEqual(0u, recorded.AttributeCount);
	}

	[TestMethod]
	public void The_raw_api_reports_the_error_codes_that_the_store_relies_on()
	{
		if (!OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The Windows Credential Manager exists only on Windows.");
			return;
		}

		NativeCredentialApi api = new();
		string missing = NewReference().Key;

		CredentialReadResult read = api.Read(missing);
		int deleted = api.Delete(missing);

		Assert.AreEqual(Win32Errors.NotFound, read.Error, "Reading a credential that does not exist must report ERROR_NOT_FOUND (1168).");
		Assert.IsNull(read.Data);
		Assert.AreEqual(Win32Errors.NotFound, deleted, "Deleting a credential that does not exist must report ERROR_NOT_FOUND (1168).");
	}

	[TestMethod]
	public async Task A_target_name_differing_only_in_case_is_the_same_credential()
	{
		if (!OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The Windows Credential Manager exists only on Windows.");
			return;
		}

		// Microsoft documents target names as case-insensitive. The keys of SecretRef are lower case so that this never merges two secrets;
		// this test shows the documented behavior is real, which is the reason for that rule.
		SecretRef reference = NewReference();
		await Store.SetAsync(reference, "synthetic-case-secret", TestContext.CancellationToken);

		CredentialReadResult read = new NativeCredentialApi().Read(reference.Key.ToUpperInvariant());

		Assert.AreEqual(Win32Errors.Success, read.Error);
	}

	private static unsafe RecordedCredential ReadRecorded(string targetName)
	{
		if (!NativeMethods.CredRead(targetName, NativeMethods.CredTypeGeneric, 0, out nint handle))
			throw new InvalidOperationException($"CredRead failed with error {Marshal.GetLastPInvokeError()}.");

		try
		{
			NativeCredential* credential = (NativeCredential*)handle;

			return new RecordedCredential(credential->Type, credential->Persist, credential->CredentialBlobSize, credential->AttributeCount);
		}
		finally
		{
			NativeMethods.CredFree(handle);
		}
	}

	private readonly record struct RecordedCredential(uint Type, uint Persist, uint BlobSize, uint AttributeCount);
}
