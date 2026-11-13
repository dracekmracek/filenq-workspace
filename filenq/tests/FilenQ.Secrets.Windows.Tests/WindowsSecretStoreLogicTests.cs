// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles.Secrets;
using FilenQ.Secrets.Windows.Credentials;

namespace FilenQ.Secrets.Windows.Tests;

/// <summary>
/// What the Windows store itself does, against a fake credential API: names, encoding, limits, mapping of Windows errors, clearing of buffers,
/// logging, and that no caller waits for the API. These run everywhere. They show that the logic is right if the API behaves as Microsoft
/// documents it; they do not show that it does.
/// </summary>
[TestClass]
public sealed class WindowsSecretStoreLogicTests
{
	private const string SentinelSecret = "SENTINEL-secret-value-9f3a";

	private static readonly SecretRef Reference = new(
		Guid.ParseExact("0a0b0c0d0e0f40108000112233445566", "N"),
		Guid.ParseExact("1a1b1c1d1e1f40109000aabbccddeeff", "N"),
		SecretPurpose.Password);

	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	public async Task The_credential_is_named_by_the_key_and_holds_the_text_as_little_endian_utf16()
	{
		using FakeCredentialApi api = new();
		WindowsSecretStore store = new(api);

		await store.SetAsync(Reference, "Aß€", TestContext.CancellationToken);

		Assert.AreEqual("filenq/0a0b0c0d0e0f40108000112233445566/1a1b1c1d1e1f40109000aabbccddeeff/password", api.LastTarget);
		CollectionAssert.AreEqual(new byte[] { 0x41, 0x00, 0xDF, 0x00, 0xAC, 0x20 }, api.Peek(Reference.Key));
	}

	[TestMethod]
	public async Task Another_purpose_is_another_credential()
	{
		using FakeCredentialApi api = new();
		WindowsSecretStore store = new(api);
		SecretRef passphrase = Reference with { Purpose = SecretPurpose.KeyPassphrase };

		await store.SetAsync(Reference, "one", TestContext.CancellationToken);
		await store.SetAsync(passphrase, "two", TestContext.CancellationToken);

		Assert.AreEqual(2, api.CredentialCount);
		Assert.EndsWith("/key-passphrase", passphrase.Key);
	}

	[TestMethod]
	public void Keys_are_lower_case_because_windows_target_names_are_not_case_sensitive()
	{
		foreach (SecretPurpose purpose in Enum.GetValues<SecretPurpose>())
		{
			string key = (Reference with { Purpose = purpose }).Key;

			Assert.AreEqual(key.ToLowerInvariant(), key, "A key that differed only in case from another would name the same Windows credential.");
		}
	}

	[TestMethod]
	public async Task A_secret_of_the_greatest_allowed_length_is_stored_and_one_more_character_is_refused_before_windows_is_called()
	{
		using FakeCredentialApi api = new();
		WindowsSecretStore store = new(api);
		string atLimit = new('Z', WindowsSecretStore.MaxSecretLength);

		await store.SetAsync(Reference, atLimit, TestContext.CancellationToken);
		int writesBefore = api.Writes;
		ArgumentException refused = await Assert.ThrowsAsync<ArgumentException>(async () => await store.SetAsync(Reference, atLimit + "Z", TestContext.CancellationToken));

		Assert.AreEqual(2560, api.Peek(Reference.Key)!.Length, "1,280 characters are 2,560 bytes, the most one credential holds.");
		Assert.AreEqual(writesBefore, api.Writes, "A secret that is too long must not reach Windows.");
		Assert.DoesNotContain("ZZZZZZZZ", refused.Message, StringComparison.Ordinal, "The message must not contain the secret.");
		Assert.Contains(WindowsSecretStore.MaxSecretLength.ToString(System.Globalization.CultureInfo.InvariantCulture), refused.Message);
	}

	[TestMethod]
	public void Every_store_may_rely_on_the_guaranteed_length()
	{
		int guaranteed = SecretLimits.GuaranteedLength;
		int actual = WindowsSecretStore.MaxSecretLength;

		Assert.IsGreaterThanOrEqualTo(guaranteed, actual, "The Windows store must accept at least what the contract guarantees to every caller.");
	}

	[TestMethod]
	[DataRow(Win32Errors.NoSuchLogonSession, SecretStoreFailure.Unavailable)]
	[DataRow(Win32Errors.AccessDenied, SecretStoreFailure.AccessDenied)]
	[DataRow(Win32Errors.InvalidParameter, SecretStoreFailure.Failed)]
	[DataRow(Win32Errors.BadUserName, SecretStoreFailure.Failed)]
	[DataRow(Win32Errors.InvalidFlags, SecretStoreFailure.Failed)]
	[DataRow(31337, SecretStoreFailure.Failed)]
	public async Task A_windows_error_becomes_a_secret_store_exception_for_every_operation(int error, SecretStoreFailure expected)
	{
		using FakeCredentialApi api = new() { FailWith = error };
		WindowsSecretStore store = new(api);

		SecretStoreException read = await Assert.ThrowsAsync<SecretStoreException>(async () => await store.GetAsync(Reference, TestContext.CancellationToken));
		SecretStoreException write = await Assert.ThrowsAsync<SecretStoreException>(async () => await store.SetAsync(Reference, SentinelSecret, TestContext.CancellationToken));
		SecretStoreException delete = await Assert.ThrowsAsync<SecretStoreException>(async () => await store.DeleteAsync(Reference, TestContext.CancellationToken));

		foreach (SecretStoreException exception in new[] { read, write, delete })
		{
			Assert.AreEqual(expected, exception.Failure);
			Assert.AreEqual(error, exception.NativeError);
			Assert.Contains(error.ToString(System.Globalization.CultureInfo.InvariantCulture), exception.Message, "The message names the error code.");
			Assert.DoesNotContain(SentinelSecret, exception.Message, StringComparison.Ordinal);
			Assert.DoesNotContain(Reference.Key, exception.Message, StringComparison.Ordinal);
			Assert.DoesNotContain(Reference.ProfileId.ToString("N"), exception.Message, StringComparison.Ordinal);
		}
	}

	[TestMethod]
	public async Task A_missing_credential_is_not_an_error_for_get_or_delete()
	{
		using FakeCredentialApi api = new();
		WindowsSecretStore store = new(api);

		Assert.IsNull(await store.GetAsync(Reference, TestContext.CancellationToken));
		Assert.IsFalse(await store.DeleteAsync(Reference, TestContext.CancellationToken));
	}

	[TestMethod]
	public async Task A_credential_that_this_application_did_not_write_is_reported_as_invalid_data()
	{
		using FakeCredentialApi api = new();
		WindowsSecretStore store = new(api);
		CapturingLogger logger = new();
		WindowsSecretStore logged = new(api, logger);

		api.Seed(Reference.Key, [0x41, 0x00, 0x42]);
		SecretStoreException odd = await Assert.ThrowsAsync<SecretStoreException>(async () => await store.GetAsync(Reference, TestContext.CancellationToken));
		api.Seed(Reference.Key, []);
		SecretStoreException empty = await Assert.ThrowsAsync<SecretStoreException>(async () => await logged.GetAsync(Reference, TestContext.CancellationToken));

		Assert.AreEqual(SecretStoreFailure.InvalidData, odd.Failure);
		Assert.AreEqual(SecretStoreFailure.InvalidData, empty.Failure);
		Assert.HasCount(1, logger.Messages);
		Assert.DoesNotContain(Reference.Key, logger.AllText, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task The_buffer_with_the_secret_is_cleared_after_a_write_and_after_a_read()
	{
		using FakeCredentialApi api = new();
		WindowsSecretStore store = new(api);

		await store.SetAsync(Reference, SentinelSecret, TestContext.CancellationToken);
		byte[] written = api.LastWrittenArray!;

		Assert.AreEqual(SentinelSecret.Length * sizeof(char), written.Length);
		Assert.IsTrue(written.All(static b => b == 0), "The array passed to Windows still holds the secret after the call.");

		Assert.AreEqual(SentinelSecret, await store.GetAsync(Reference, TestContext.CancellationToken));
		byte[] returned = api.LastReturnedArray!;

		Assert.AreEqual(SentinelSecret.Length * sizeof(char), returned.Length);
		Assert.IsTrue(returned.All(static b => b == 0), "The array that Windows returned still holds the secret after it was decoded.");
		Assert.IsNotNull(api.Peek(Reference.Key)!.FirstOrDefault(static b => b != 0), "Only the store's copies are cleared: the credential itself must still hold the secret.");
	}

	[TestMethod]
	public async Task A_buffer_is_cleared_even_when_windows_refuses_the_write()
	{
		using FakeCredentialApi api = new() { FailWith = Win32Errors.AccessDenied };
		WindowsSecretStore store = new(api);

		await Assert.ThrowsAsync<SecretStoreException>(async () => await store.SetAsync(Reference, SentinelSecret, TestContext.CancellationToken));

		Assert.IsTrue(api.LastWrittenArray!.All(static b => b == 0));
	}

	[TestMethod]
	public async Task A_failure_is_logged_with_the_operation_and_the_code_but_nothing_that_identifies_a_secret()
	{
		using FakeCredentialApi api = new() { FailWith = Win32Errors.NoSuchLogonSession };
		CapturingLogger logger = new();
		WindowsSecretStore store = new(api, logger);

		await Assert.ThrowsAsync<SecretStoreException>(async () => await store.SetAsync(Reference, SentinelSecret, TestContext.CancellationToken));
		await Assert.ThrowsAsync<SecretStoreException>(async () => await store.GetAsync(Reference, TestContext.CancellationToken));

		Assert.HasCount(2, logger.Messages);
		Assert.Contains("store a secret", logger.Messages[0]);
		Assert.Contains("1312", logger.Messages[0]);
		Assert.Contains("read a secret", logger.Messages[1]);
		Assert.DoesNotContain(SentinelSecret, logger.AllText, StringComparison.Ordinal);
		Assert.DoesNotContain(Reference.Key, logger.AllText, StringComparison.Ordinal);
		Assert.DoesNotContain(Reference.EndpointId.ToString("N"), logger.AllText, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task A_successful_operation_logs_nothing()
	{
		using FakeCredentialApi api = new();
		CapturingLogger logger = new();
		WindowsSecretStore store = new(api, logger);

		await store.SetAsync(Reference, SentinelSecret, TestContext.CancellationToken);
		await store.GetAsync(Reference, TestContext.CancellationToken);
		await store.DeleteAsync(Reference, TestContext.CancellationToken);

		Assert.IsEmpty(logger.Messages, "Routine use of the vault is not logged: the activity itself is information about the user's systems.");
	}

	[TestMethod]
	public async Task A_cancelled_call_never_reaches_windows()
	{
		using FakeCredentialApi api = new();
		WindowsSecretStore store = new(api);
		using CancellationTokenSource cancelled = new();
		await cancelled.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(async () => await store.GetAsync(Reference, cancelled.Token));
		await Assert.ThrowsAsync<OperationCanceledException>(async () => await store.SetAsync(Reference, "x", cancelled.Token));
		await Assert.ThrowsAsync<OperationCanceledException>(async () => await store.DeleteAsync(Reference, cancelled.Token));

		Assert.AreEqual(0, api.Calls);
	}

	[TestMethod]
	[Timeout(20_000, CooperativeCancellation = true)]
	public async Task The_caller_does_not_wait_for_windows()
	{
		// If the store called the API on the caller's thread, SetAsync would block in the gate below and never return: the test would hit its timeout.
		using ManualResetEventSlim gate = new(false);
		using FakeCredentialApi api = new() { WriteGate = gate };
		WindowsSecretStore store = new(api);

		ValueTask pending = store.SetAsync(Reference, "slow", TestContext.CancellationToken);

		Assert.IsTrue(api.WriteEntered.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken), "The write never started.");
		Assert.IsFalse(pending.IsCompleted, "The call returned a finished task while Windows was still working.");

		gate.Set();
		await pending;

		Assert.AreEqual("slow", await store.GetAsync(Reference, TestContext.CancellationToken));
	}

	[TestMethod]
	public void The_store_needs_an_api()
		=> Assert.Throws<ArgumentNullException>(() => new WindowsSecretStore((ICredentialApi)null!));
}
