// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Secrets;
using FilenQ.Profiles.Storage;
using FilenQ.TestSupport.Secrets;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilenQ.Profiles.Tests;

/// <summary>
/// What a form of an endpoint does with a secret that a person may keep, for every kind of endpoint: which reference the endpoint keeps and which secret is queued
/// (<see cref="EndpointSecrets.Plan"/>), and that the secret is stored before the host and taken back when the host is not written (<see cref="EndpointSecrets.CommitAsync"/>).
/// </summary>
[TestClass]
public sealed class EndpointSecretsTests
{
	private const string Secret = "correct horse battery staple";
	private const string Path = "Endpoints[0].Password";

	private static readonly SecretRef Password = new(Samples.Id(1), Samples.Id(501), SecretPurpose.Password);

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	// ---- Plan ----

	[TestMethod]
	public void A_secret_that_is_typed_and_kept_is_queued_under_the_reference_and_the_endpoint_keeps_the_reference()
	{
		List<ProfileProblem> problems = [];
		List<SecretWrite> writes = [];

		SecretRef? kept = EndpointSecrets.Plan(Password, true, null, new(true, Secret), Path, "password", problems, writes);

		Assert.AreEqual(Password, kept);
		SecretWrite write = Assert.ContainsSingle(writes);
		Assert.AreEqual(Password, write.Reference);
		Assert.AreEqual(Secret, write.Secret);
		Assert.IsEmpty(problems);
	}

	[TestMethod]
	public void A_secret_that_is_typed_for_an_endpoint_that_has_one_is_queued_again_under_the_same_reference()
	{
		List<ProfileProblem> problems = [];
		List<SecretWrite> writes = [];

		SecretRef? kept = EndpointSecrets.Plan(Password, true, Password, new(true, Secret), Path, "password", problems, writes);

		Assert.AreEqual(Password, kept);
		Assert.AreEqual(Secret, Assert.ContainsSingle(writes).Secret);
		Assert.IsEmpty(problems);
	}

	[TestMethod]
	public void A_secret_to_keep_that_nothing_was_typed_for_keeps_the_one_that_is_stored()
	{
		foreach (string? typed in new string?[] { null, string.Empty })
		{
			List<ProfileProblem> problems = [];
			List<SecretWrite> writes = [];

			SecretRef? kept = EndpointSecrets.Plan(Password, true, Password, new(true, typed), Path, "password", problems, writes);

			Assert.AreEqual(Password, kept);
			Assert.IsEmpty(writes);
			Assert.IsEmpty(problems);
		}
	}

	[TestMethod]
	public void A_secret_to_keep_has_to_be_typed_when_the_endpoint_has_none()
	{
		List<ProfileProblem> problems = [];
		List<SecretWrite> writes = [];

		SecretRef? kept = EndpointSecrets.Plan(Password, true, null, new(true), Path, "passphrase", problems, writes);

		Assert.IsNull(kept);
		Assert.IsEmpty(writes);
		ProfileProblem problem = Assert.ContainsSingle(problems);
		Assert.AreEqual(Path, problem.Path);
		Assert.Contains("Type the passphrase to keep it", problem.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void A_reference_that_is_not_the_endpoints_own_is_not_kept()
	{
		// A reference that was copied from another endpoint would make this endpoint read that endpoint's secret.
		SecretRef copied = new(Password.ProfileId, Samples.Id(502), SecretPurpose.Password);
		SecretRef otherPurpose = Password with { Purpose = SecretPurpose.KeyPassphrase };

		foreach (SecretRef stored in new[] { copied, otherPurpose })
		{
			List<ProfileProblem> problems = [];
			List<SecretWrite> writes = [];

			SecretRef? kept = EndpointSecrets.Plan(Password, true, stored, new(true), Path, "password", problems, writes);

			Assert.IsNull(kept);
			Assert.IsEmpty(writes);
			Assert.AreEqual(Path, Assert.ContainsSingle(problems).Path);
		}
	}

	[TestMethod]
	public void A_secret_that_is_not_kept_leaves_no_reference_and_nothing_to_store_whatever_was_typed()
	{
		List<ProfileProblem> problems = [];
		List<SecretWrite> writes = [];

		SecretRef? kept = EndpointSecrets.Plan(Password, true, Password, new(false, Secret), Path, "password", problems, writes);

		Assert.IsNull(kept);
		Assert.IsEmpty(writes);
		Assert.IsEmpty(problems);
	}

	[TestMethod]
	public void A_secret_that_the_way_to_sign_in_does_not_use_is_never_kept_and_never_a_problem()
	{
		string tooLong = new('y', SecretLimits.GuaranteedLength + 1);

		foreach (SecretInput input in new SecretInput[] { new(true, Secret), new(true), new(true, tooLong), new(false, Secret) })
		{
			List<ProfileProblem> problems = [];
			List<SecretWrite> writes = [];

			SecretRef? kept = EndpointSecrets.Plan(Password, false, Password, input, Path, "password", problems, writes);

			Assert.IsNull(kept);
			Assert.IsEmpty(writes);
			Assert.IsEmpty(problems);
		}
	}

	[TestMethod]
	public void A_secret_of_the_most_that_a_store_guarantees_is_accepted_and_a_longer_one_is_refused_without_being_repeated()
	{
		string longest = new('x', SecretLimits.GuaranteedLength);
		string tooLong = new('y', SecretLimits.GuaranteedLength + 1);

		List<ProfileProblem> accepted = [];
		List<SecretWrite> writes = [];
		Assert.AreEqual(Password, EndpointSecrets.Plan(Password, true, null, new(true, longest), Path, "password", accepted, writes));
		Assert.AreEqual(longest, Assert.ContainsSingle(writes).Secret);
		Assert.IsEmpty(accepted);

		List<ProfileProblem> refused = [];
		List<SecretWrite> none = [];
		Assert.IsNull(EndpointSecrets.Plan(Password, true, Password, new(true, tooLong), Path, "password", refused, none));
		Assert.IsEmpty(none, "a secret that is too long is not queued, and the reference that was there is not kept for it either");
		ProfileProblem problem = Assert.ContainsSingle(refused);
		Assert.AreEqual(Path, problem.Path);
		Assert.Contains("longer than", problem.Message, StringComparison.Ordinal);
		Assert.Contains(SecretLimits.GuaranteedLength.ToString("N0", CultureInfo.CurrentCulture), problem.Message, StringComparison.Ordinal);
		Assert.DoesNotContain((SecretLimits.GuaranteedLength + 1).ToString("N0", CultureInfo.CurrentCulture), problem.Message, StringComparison.Ordinal);
		Assert.DoesNotContain("yyyy", problem.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void A_secret_is_not_trimmed_and_one_of_spaces_is_a_secret()
	{
		foreach (string typed in new[] { "  pass word \t", "   " })
		{
			List<ProfileProblem> problems = [];
			List<SecretWrite> writes = [];

			Assert.AreEqual(Password, EndpointSecrets.Plan(Password, true, null, new(true, typed), Path, "password", problems, writes));
			Assert.AreEqual(typed, Assert.ContainsSingle(writes).Secret);
		}
	}

	[TestMethod]
	public void What_is_typed_is_not_shown_by_the_text_of_the_input_or_of_the_secret_to_store()
	{
		SecretInput input = new(true, Secret);
		List<ProfileProblem> problems = [];
		List<SecretWrite> writes = [];
		_ = EndpointSecrets.Plan(Password, true, null, input, Path, "password", problems, writes);

		Assert.AreEqual("Ask each time", new SecretInput(false, Secret).ToString());
		Assert.AreEqual("Keep the saved one", new SecretInput(true).ToString());
		Assert.AreEqual("Keep the saved one", new SecretInput(true, string.Empty).ToString());
		Assert.AreEqual("Save the typed one", input.ToString());

		foreach (string text in new[] { input.ToString(), writes[0].ToString(), Assert.ContainsSingle(writes).ToString(), $"{input}" })
		{
			Assert.DoesNotContain("horse", text, StringComparison.Ordinal);
			Assert.DoesNotContain(Password.Key, text, StringComparison.Ordinal);
		}

		Assert.AreEqual("A Password to store", writes[0].ToString());
	}

	[TestMethod]
	public void A_missing_list_is_refused_and_says_which_one_it_is()
	{
		Assert.AreEqual("problems", Assert.Throws<ArgumentNullException>(() => EndpointSecrets.Plan(Password, true, null, new(true, Secret), Path, "password", null!, [])).ParamName);
		Assert.AreEqual("writes", Assert.Throws<ArgumentNullException>(() => EndpointSecrets.Plan(Password, true, null, new(true, Secret), Path, "password", [], null!)).ParamName);
	}

	// ---- Commit ----

	[TestMethod]
	public async Task A_secret_is_stored_and_then_the_host_that_refers_to_it_is_written()
	{
		ScriptedSecretStore secrets = new();
		using StoreFixture fx = new(secrets);
		HostProfile host = await fx.Store.AddAsync(Samples.Profile(1), Token);
		HostProfile candidate = WithPassword(host);

		HostProfile saved = await EndpointSecrets.CommitAsync(fx.Store, secrets, candidate, [Write(Secret)], NullLogger.Instance, Token);

		Assert.AreEqual(host.Version + 1, saved.Version, "what the store returns is the host as it was written");
		Assert.AreEqual(Password, ((SshEndpoint)Assert.ContainsSingle(saved.Endpoints)).Password);
		HostProfile stored = Assert.ContainsSingle((await fx.Store.LoadAsync(Token)).Profiles);
		Assert.AreEqual(saved.Version, stored.Version);
		Assert.AreEqual(Secret, await secrets.GetAsync(Password, Token));
		CollectionAssert.AreEqual(new[] { "get Password", "set Password" }, secrets.Operations.Take(2).ToArray(), "the previous value is read, then the new one is stored");
	}

	[TestMethod]
	public async Task A_plan_without_secrets_just_writes_the_host_and_does_not_touch_the_secret_store()
	{
		ScriptedSecretStore secrets = new();
		using StoreFixture fx = new(secrets);
		HostProfile host = await fx.Store.AddAsync(Samples.Profile(1), Token);

		HostProfile saved = await EndpointSecrets.CommitAsync(fx.Store, secrets, host with { Notes = "changed" }, [], NullLogger.Instance, Token);

		Assert.AreEqual("changed", saved.Notes);
		Assert.IsEmpty(secrets.Operations);
	}

	[TestMethod]
	public async Task A_secret_that_cannot_be_stored_stops_the_save_before_the_host_is_written_and_leaves_the_old_secret_as_it_was()
	{
		ScriptedSecretStore secrets = new();
		using StoreFixture fx = new(secrets);
		HostProfile host = await fx.Store.AddAsync(Samples.Profile(1), Token);
		await secrets.SeedAsync(Password, "old");
		secrets.Fault = (operation, _) => operation == "set" ? new SecretStoreException(SecretStoreFailure.Unavailable, "The vault is locked.") : null;

		SecretStoreException failure = await Assert.ThrowsAsync<SecretStoreException>(async () => await EndpointSecrets.CommitAsync(fx.Store, secrets, WithPassword(host), [Write("new")], NullLogger.Instance, Token));

		Assert.AreEqual(SecretStoreFailure.Unavailable, failure.Failure);
		secrets.Fault = null;
		Assert.AreEqual("old", await secrets.GetAsync(Password, Token), "put back the value it had, not deleted");
		Assert.AreEqual(host.Version, Assert.ContainsSingle((await fx.Store.LoadAsync(Token)).Profiles).Version, "the host was not written");
	}

	[TestMethod]
	public async Task A_host_that_was_changed_in_the_meantime_refuses_the_save_and_the_secret_that_was_stored_for_it_is_taken_back()
	{
		ScriptedSecretStore secrets = new();
		using StoreFixture fx = new(secrets);
		HostProfile host = await fx.Store.AddAsync(Samples.Profile(1), Token);
		_ = await fx.Store.UpdateAsync(host with { Notes = "changed elsewhere" }, Token);

		_ = await Assert.ThrowsAsync<ProfileConflictException>(async () => await EndpointSecrets.CommitAsync(fx.Store, secrets, WithPassword(host), [Write(Secret)], NullLogger.Instance, Token));

		Assert.AreEqual(0, secrets.Count, "a secret that was new is deleted again");
	}

	[TestMethod]
	public async Task A_replaced_secret_is_put_back_to_what_it_was_when_the_host_is_not_written()
	{
		ScriptedSecretStore secrets = new();
		using StoreFixture fx = new(secrets);
		HostProfile host = await fx.Store.AddAsync(Samples.Profile(1), Token);
		_ = await fx.Store.UpdateAsync(host with { Notes = "changed elsewhere" }, Token);
		await secrets.SeedAsync(Password, "old");

		_ = await Assert.ThrowsAsync<ProfileConflictException>(async () => await EndpointSecrets.CommitAsync(fx.Store, secrets, WithPassword(host), [Write("new")], NullLogger.Instance, Token));

		Assert.AreEqual("old", await secrets.GetAsync(Password, Token));
		Assert.AreEqual(1, secrets.Count);
	}

	[TestMethod]
	public async Task A_secret_that_fails_half_way_is_put_back_as_well()
	{
		ScriptedSecretStore secrets = new();
		using StoreFixture fx = new(secrets);
		HostProfile host = await fx.Store.AddAsync(Samples.Profile(1), Token);
		await secrets.SeedAsync(Password, "old");

		// The store has written the new value when it reports the failure.
		secrets.After = (operation, _) =>
		{
			if (operation == "set")
				throw new SecretStoreException(SecretStoreFailure.Failed, "The store failed after it wrote.");
		};

		_ = await Assert.ThrowsAsync<SecretStoreException>(async () => await EndpointSecrets.CommitAsync(fx.Store, secrets, WithPassword(host), [Write("new")], NullLogger.Instance, Token));

		secrets.After = null;
		Assert.AreEqual("old", await secrets.GetAsync(Password, Token));
	}

	[TestMethod]
	public async Task Of_several_secrets_the_ones_that_were_stored_before_a_failure_are_taken_back_in_reverse()
	{
		ScriptedSecretStore secrets = new();
		using StoreFixture fx = new(secrets);
		HostProfile host = await fx.Store.AddAsync(Samples.Profile(1), Token);
		SecretRef passphrase = Password with { Purpose = SecretPurpose.KeyPassphrase };
		await secrets.SeedAsync(Password, "old password");
		await secrets.SeedAsync(passphrase, "old phrase");
		secrets.Fault = (operation, reference) => operation == "set" && reference.Purpose == SecretPurpose.KeyPassphrase ? new SecretStoreException(SecretStoreFailure.Failed, "The store failed.") : null;

		_ = await Assert.ThrowsAsync<SecretStoreException>(async () => await EndpointSecrets.CommitAsync(fx.Store, secrets, WithPassword(host), [Write("new password"), Write("new phrase", passphrase)], NullLogger.Instance, Token));

		secrets.Fault = null;
		Assert.AreEqual("old password", await secrets.GetAsync(Password, Token), "the first secret is back to what it was");
		Assert.AreEqual("old phrase", await secrets.GetAsync(passphrase, Token), "the failing one was not changed and is put back as it is");
		Assert.AreEqual(2, secrets.Count);
	}

	[TestMethod]
	public async Task A_secret_that_a_plan_writes_twice_goes_back_to_what_was_there_before_the_first_write()
	{
		ScriptedSecretStore secrets = new();
		using StoreFixture fx = new(secrets);
		HostProfile host = await fx.Store.AddAsync(Samples.Profile(1), Token);
		SecretRef passphrase = Password with { Purpose = SecretPurpose.KeyPassphrase };
		await secrets.SeedAsync(Password, "original");

		// The editors never plan this, but the way back has to be right for any plan: what was written last is undone first.
		secrets.Fault = (operation, reference) => operation == "set" && reference.Purpose == SecretPurpose.KeyPassphrase ? new SecretStoreException(SecretStoreFailure.Failed, "The store failed.") : null;

		_ = await Assert.ThrowsAsync<SecretStoreException>(async () => await EndpointSecrets.CommitAsync(fx.Store, secrets, WithPassword(host), [Write("first"), Write("second"), Write("third", passphrase)], NullLogger.Instance, Token));

		secrets.Fault = null;
		Assert.AreEqual("original", await secrets.GetAsync(Password, Token));
		Assert.IsNull(await secrets.GetAsync(passphrase, Token));
	}

	[TestMethod]
	public async Task A_failure_to_take_a_secret_back_is_logged_without_the_secret_and_does_not_hide_the_failure()
	{
		ScriptedSecretStore secrets = new();
		using StoreFixture fx = new(secrets);
		HostProfile host = await fx.Store.AddAsync(Samples.Profile(1), Token);
		_ = await fx.Store.UpdateAsync(host with { Notes = "changed elsewhere" }, Token);
		secrets.Fault = (operation, _) => operation == "delete" ? new IOException("The vault cannot delete.") : null;

		_ = await Assert.ThrowsAsync<ProfileConflictException>(async () => await EndpointSecrets.CommitAsync(fx.Store, secrets, WithPassword(host), [Write(Secret)], fx.Logger, Token));

		string log = fx.Logger.AllText;
		Assert.Contains("could not be put back", log, StringComparison.Ordinal);
		Assert.Contains("Password", log, StringComparison.Ordinal);
		Assert.Contains(nameof(IOException), log, StringComparison.Ordinal);
		Assert.DoesNotContain("horse", log, StringComparison.Ordinal);
		Assert.DoesNotContain(host.Id.ToString("N"), log, StringComparison.Ordinal);
		Assert.DoesNotContain("cannot delete", log, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task A_secret_that_cannot_be_taken_back_does_not_keep_the_others_from_being_taken_back()
	{
		ScriptedSecretStore secrets = new();
		using StoreFixture fx = new(secrets);
		HostProfile host = await fx.Store.AddAsync(Samples.Profile(1), Token);
		_ = await fx.Store.UpdateAsync(host with { Notes = "changed elsewhere" }, Token);
		SecretRef passphrase = Password with { Purpose = SecretPurpose.KeyPassphrase };
		await secrets.SeedAsync(Password, "old");

		// Taken back in reverse: the passphrase is deleted first and cannot be, and the password must still go back to its old value.
		secrets.Fault = (operation, reference) => operation == "delete" && reference.Purpose == SecretPurpose.KeyPassphrase ? new IOException("The vault cannot delete.") : null;

		_ = await Assert.ThrowsAsync<ProfileConflictException>(async () => await EndpointSecrets.CommitAsync(fx.Store, secrets, WithPassword(host), [Write("new"), Write("phrase", passphrase)], fx.Logger, Token));

		secrets.Fault = null;
		Assert.AreEqual("old", await secrets.GetAsync(Password, Token));
		Assert.AreEqual("phrase", await secrets.GetAsync(passphrase, Token), "the one that could not be deleted stays, and the log says so");
		Assert.Contains("KeyPassphrase", fx.Logger.AllText, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task A_stored_secret_that_cannot_be_read_because_it_is_damaged_does_not_stop_it_from_being_replaced()
	{
		ScriptedSecretStore secrets = new();
		using StoreFixture fx = new(secrets);
		HostProfile host = await fx.Store.AddAsync(Samples.Profile(1), Token);
		await secrets.SeedAsync(Password, "damaged");
		secrets.Fault = (operation, _) => operation == "get" ? new SecretStoreException(SecretStoreFailure.InvalidData, "The stored value is damaged.") : null;

		_ = await EndpointSecrets.CommitAsync(fx.Store, secrets, WithPassword(host), [Write("new")], NullLogger.Instance, Token);

		secrets.Fault = null;
		Assert.AreEqual("new", await secrets.GetAsync(Password, Token));
	}

	[TestMethod]
	public async Task A_replacement_of_a_damaged_secret_that_is_not_saved_leaves_no_secret_behind()
	{
		ScriptedSecretStore secrets = new();
		using StoreFixture fx = new(secrets);
		HostProfile host = await fx.Store.AddAsync(Samples.Profile(1), Token);
		_ = await fx.Store.UpdateAsync(host with { Notes = "changed elsewhere" }, Token);
		await secrets.SeedAsync(Password, "damaged");
		secrets.Fault = (operation, _) => operation == "get" ? new SecretStoreException(SecretStoreFailure.InvalidData, "The stored value is damaged.") : null;

		_ = await Assert.ThrowsAsync<ProfileConflictException>(async () => await EndpointSecrets.CommitAsync(fx.Store, secrets, WithPassword(host), [Write("new")], NullLogger.Instance, Token));

		secrets.Fault = null;
		Assert.IsNull(await secrets.GetAsync(Password, Token), "what cannot be put back is removed, so the damaged value does not stay either");
	}

	[TestMethod]
	[DataRow(SecretStoreFailure.Unavailable)]
	[DataRow(SecretStoreFailure.AccessDenied)]
	[DataRow(SecretStoreFailure.Failed)]
	public async Task A_secret_store_that_cannot_be_read_stops_the_save_before_anything_is_written(SecretStoreFailure kind)
	{
		ScriptedSecretStore secrets = new();
		using StoreFixture fx = new(secrets);
		HostProfile host = await fx.Store.AddAsync(Samples.Profile(1), Token);
		secrets.Fault = (operation, _) => operation == "get" ? new SecretStoreException(kind, "No.") : null;

		SecretStoreException failure = await Assert.ThrowsAsync<SecretStoreException>(async () => await EndpointSecrets.CommitAsync(fx.Store, secrets, WithPassword(host), [Write(Secret)], NullLogger.Instance, Token));

		Assert.AreEqual(kind, failure.Failure);
		secrets.Fault = null;
		Assert.AreEqual(0, secrets.Count);
		Assert.AreEqual(host.Version, Assert.ContainsSingle((await fx.Store.LoadAsync(Token)).Profiles).Version);
	}

	[TestMethod]
	public async Task A_save_that_is_canceled_after_the_secret_was_stored_takes_the_secret_back_all_the_same()
	{
		ScriptedSecretStore secrets = new();
		using StoreFixture fx = new(secrets);
		HostProfile host = await fx.Store.AddAsync(Samples.Profile(1), Token);
		using CancellationTokenSource canceled = new();
		secrets.After = (operation, _) =>
		{
			if (operation == "set")
				canceled.Cancel();
		};

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await EndpointSecrets.CommitAsync(fx.Store, secrets, WithPassword(host), [Write(Secret)], NullLogger.Instance, canceled.Token));

		Assert.AreEqual(0, secrets.Count);
		Assert.AreEqual(host.Version, Assert.ContainsSingle((await fx.Store.LoadAsync(Token)).Profiles).Version);
	}

	[TestMethod]
	public async Task A_missing_argument_is_refused_and_says_which_one_it_is()
	{
		ScriptedSecretStore secrets = new();
		using StoreFixture fx = new(secrets);
		HostProfile host = await fx.Store.AddAsync(Samples.Profile(1), Token);
		IReadOnlyList<SecretWrite> none = [];

		Assert.AreEqual("store", (await Assert.ThrowsAsync<ArgumentNullException>(async () => await EndpointSecrets.CommitAsync(null!, secrets, host, none, NullLogger.Instance, Token))).ParamName);
		Assert.AreEqual("secrets", (await Assert.ThrowsAsync<ArgumentNullException>(async () => await EndpointSecrets.CommitAsync(fx.Store, null!, host, none, NullLogger.Instance, Token))).ParamName);
		Assert.AreEqual("profile", (await Assert.ThrowsAsync<ArgumentNullException>(async () => await EndpointSecrets.CommitAsync(fx.Store, secrets, null!, none, NullLogger.Instance, Token))).ParamName);
		Assert.AreEqual("writes", (await Assert.ThrowsAsync<ArgumentNullException>(async () => await EndpointSecrets.CommitAsync(fx.Store, secrets, host, null!, NullLogger.Instance, Token))).ParamName);
		Assert.AreEqual("logger", (await Assert.ThrowsAsync<ArgumentNullException>(async () => await EndpointSecrets.CommitAsync(fx.Store, secrets, host, none, null!, Token))).ParamName);
	}

	[TestMethod]
	public async Task A_missing_host_stops_the_call_before_the_secret_store_is_touched()
	{
		ScriptedSecretStore secrets = new();
		using StoreFixture fx = new(secrets);

		_ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await EndpointSecrets.CommitAsync(fx.Store, secrets, null!, [Write(Secret)], NullLogger.Instance, Token));

		Assert.IsEmpty(secrets.Operations, "a secret is not stored for a host that is not there, not even for as long as it takes to put it back");
		Assert.AreEqual(0, secrets.Count);
	}

	// ---- helpers ----

	/// <summary>The host with a login that refers to the password, as a form would write it.</summary>
	private static HostProfile WithPassword(HostProfile host)
		=> host with { Endpoints = [Samples.Ssh(1) with { Password = new SecretRef(host.Id, Samples.Id(501), SecretPurpose.Password) }] };

	/// <summary>A secret to store, made by planning it as a form does.</summary>
	private static SecretWrite Write(string secret, SecretRef? reference = null)
	{
		List<ProfileProblem> problems = [];
		List<SecretWrite> writes = [];

		_ = EndpointSecrets.Plan(reference ?? Password, true, null, new(true, secret), Path, "secret", problems, writes);

		Assert.IsEmpty(problems);

		return Assert.ContainsSingle(writes);
	}
}
