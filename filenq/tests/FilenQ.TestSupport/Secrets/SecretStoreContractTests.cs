// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles.Secrets;

namespace FilenQ.TestSupport.Secrets;

/// <summary>
/// The rules of <see cref="ISecretStore"/> as tests. Every implementation runs the same ones: derive a <c>[TestClass]</c> and return the store
/// from <see cref="CreateStore"/>. Test classes for a store that exists only on some operating systems call <see cref="Assert.Inconclusive(string)"/>
/// from <see cref="CreateStore"/> on the others, so that the result says "not run" and not "passed".
/// </summary>
/// <remarks>
/// All secrets here are synthetic. The references use a recognizable marker in their profile and endpoint identities (<see cref="IdMarker"/>), so a
/// secret that a crashed run left in a real store can be found and removed; every run deletes what it created.
/// </remarks>
public abstract class SecretStoreContractTests
{
	/// <summary>The first eight hex digits of every identity that these tests create.</summary>
	public const string IdMarker = "f11e0f1e";

	private readonly List<SecretRef> _created = [];

	public TestContext TestContext { get; set; } = null!;

	/// <summary>The store under test, created for each test.</summary>
	protected ISecretStore Store { get; private set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	/// <summary>Creates the store. Must return a store that is empty as far as the references of these tests go.</summary>
	protected abstract ISecretStore CreateStore();

	[TestInitialize]
	public void CreateTheStore()
		=> Store = CreateStore();

	[TestCleanup]
	public async Task DeleteWhatTheTestCreatedAsync()
	{
		// A store that was never created (inconclusive) has nothing to clean. Cleanup must not hide the result of the test.
		if (Store is null)
			return;

		foreach (SecretRef reference in _created)
		{
			try
			{
				await Store.DeleteAsync(reference, CancellationToken.None);
			}
			catch (Exception ex) when (ex is SecretStoreException or ArgumentException)
			{
				TestContext.WriteLine($"Cleanup could not delete a secret of the test: {ex.GetType().Name}");
			}
		}
	}

	[TestMethod]
	public async Task Get_returns_null_for_a_secret_that_was_never_stored()
		=> Assert.IsNull(await Store.GetAsync(NewReference(), Token));

	[TestMethod]
	public async Task A_stored_secret_is_returned()
	{
		SecretRef reference = NewReference();

		await Store.SetAsync(reference, "synthetic-secret-one", Token);

		Assert.AreEqual("synthetic-secret-one", await Store.GetAsync(reference, Token));
	}

	[TestMethod]
	public async Task Setting_again_replaces_the_secret()
	{
		SecretRef reference = NewReference();

		await Store.SetAsync(reference, "first", Token);
		await Store.SetAsync(reference, "second", Token);

		Assert.AreEqual("second", await Store.GetAsync(reference, Token));
	}

	[TestMethod]
	public async Task Secrets_are_independent_per_profile_endpoint_and_purpose()
	{
		Guid profile = NewId();
		Guid endpoint = NewId();
		SecretRef password = NewReference(profile, endpoint, SecretPurpose.Password);
		SecretRef passphrase = NewReference(profile, endpoint, SecretPurpose.KeyPassphrase);
		SecretRef otherEndpoint = NewReference(profile, NewId(), SecretPurpose.Password);
		SecretRef otherProfile = NewReference(NewId(), endpoint, SecretPurpose.Password);

		await Store.SetAsync(password, "the password", Token);
		await Store.SetAsync(passphrase, "the passphrase", Token);
		await Store.SetAsync(otherEndpoint, "other endpoint", Token);
		await Store.SetAsync(otherProfile, "other profile", Token);

		Assert.AreEqual("the password", await Store.GetAsync(password, Token));
		Assert.AreEqual("the passphrase", await Store.GetAsync(passphrase, Token));
		Assert.AreEqual("other endpoint", await Store.GetAsync(otherEndpoint, Token));
		Assert.AreEqual("other profile", await Store.GetAsync(otherProfile, Token));

		Assert.IsTrue(await Store.DeleteAsync(passphrase, Token));

		Assert.IsNull(await Store.GetAsync(passphrase, Token));
		Assert.AreEqual("the password", await Store.GetAsync(password, Token), "Deleting one secret must leave the others alone.");
		Assert.AreEqual("other endpoint", await Store.GetAsync(otherEndpoint, Token));
		Assert.AreEqual("other profile", await Store.GetAsync(otherProfile, Token));
	}

	[TestMethod]
	public async Task Delete_removes_the_secret_and_says_whether_there_was_one()
	{
		SecretRef reference = NewReference();
		await Store.SetAsync(reference, "to be deleted", Token);

		Assert.IsTrue(await Store.DeleteAsync(reference, Token));
		Assert.IsNull(await Store.GetAsync(reference, Token));
		Assert.IsFalse(await Store.DeleteAsync(reference, Token), "The second delete finds nothing.");
	}

	[TestMethod]
	public async Task Delete_of_a_secret_that_never_existed_returns_false()
		=> Assert.IsFalse(await Store.DeleteAsync(NewReference(), Token));

	[TestMethod]
	public async Task A_secret_is_returned_exactly_whatever_characters_it_has()
	{
		// Each case is checked by name and with an ordinal comparison; the values are never put in a message because a failed
		// assertion text is written to the test report and to the log.
		(string Name, string Secret)[] cases =
		[
			("one character", "x"),
			("ascii", "correct horse battery staple"),
			("outer white space", "  padded\t"),
			("line breaks", "first\r\nsecond\nthird"),
			("czech letters", "Příliš žluťoučký kůň úpěl ďábelské ódy"),
			("cjk", "密码口令"),
			("surrogate pair", "key \U0001F511 end"),
			("combining mark", "e\u0301"),
			("nul in the middle", "ab\0cd"),
			("lone surrogate", "x\uD800y"),
			("guaranteed length", new string('k', SecretLimits.GuaranteedLength)),
		];

		foreach ((string name, string secret) in cases)
		{
			SecretRef reference = NewReference();

			await Store.SetAsync(reference, secret, Token);
			string? returned = await Store.GetAsync(reference, Token);

			Assert.IsTrue(string.Equals(secret, returned, StringComparison.Ordinal), $"The case '{name}' was not returned exactly.");
		}
	}

	[TestMethod]
	public async Task An_empty_secret_is_refused_and_stores_nothing()
	{
		SecretRef reference = NewReference();

		await Assert.ThrowsAsync<ArgumentException>(async () => await Store.SetAsync(reference, string.Empty, Token));

		Assert.IsNull(await Store.GetAsync(reference, Token));
	}

	[TestMethod]
	public async Task A_refused_empty_secret_leaves_an_existing_secret_alone()
	{
		SecretRef reference = NewReference();
		await Store.SetAsync(reference, "keep me", Token);

		await Assert.ThrowsAsync<ArgumentException>(async () => await Store.SetAsync(reference, string.Empty, Token));

		Assert.AreEqual("keep me", await Store.GetAsync(reference, Token));
	}

	[TestMethod]
	public async Task A_null_secret_is_refused()
		=> await Assert.ThrowsAsync<ArgumentNullException>(async () => await Store.SetAsync(NewReference(), null!, Token));

	[TestMethod]
	public async Task An_empty_reference_is_refused_by_every_operation()
	{
		await Assert.ThrowsAsync<ArgumentException>(async () => await Store.GetAsync(default, Token));
		await Assert.ThrowsAsync<ArgumentException>(async () => await Store.SetAsync(default, "x", Token));
		await Assert.ThrowsAsync<ArgumentException>(async () => await Store.DeleteAsync(default, Token));

		SecretRef withoutEndpoint = new(NewId(), Guid.Empty, SecretPurpose.Password);
		await Assert.ThrowsAsync<ArgumentException>(async () => await Store.GetAsync(withoutEndpoint, Token));
	}

	[TestMethod]
	public async Task A_cancelled_token_cancels_every_operation_before_any_change()
	{
		SecretRef existing = NewReference();
		SecretRef fresh = NewReference();
		await Store.SetAsync(existing, "still here", Token);
		using CancellationTokenSource cancelled = new();
		await cancelled.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(async () => await Store.GetAsync(existing, cancelled.Token));
		await Assert.ThrowsAsync<OperationCanceledException>(async () => await Store.SetAsync(fresh, "never stored", cancelled.Token));
		await Assert.ThrowsAsync<OperationCanceledException>(async () => await Store.DeleteAsync(existing, cancelled.Token));

		Assert.IsNull(await Store.GetAsync(fresh, Token), "A cancelled set must not store anything.");
		Assert.AreEqual("still here", await Store.GetAsync(existing, Token), "A cancelled delete must not delete anything.");
	}

	[TestMethod]
	public async Task Many_operations_at_once_on_different_secrets_all_succeed()
	{
		SecretRef[] references = [.. Enumerable.Range(0, 24).Select(_ => NewReference())];

		await Task.WhenAll(references.Select((reference, index) => Store.SetAsync(reference, $"concurrent-{index}", Token).AsTask()));

		for (int i = 0; i < references.Length; i++)
			Assert.AreEqual($"concurrent-{i}", await Store.GetAsync(references[i], Token));

		bool[] deleted = await Task.WhenAll(references.Select(reference => Store.DeleteAsync(reference, Token).AsTask()));

		Assert.IsTrue(deleted.All(static result => result));
	}

	/// <summary>A new reference that no other test uses, with identities that carry <see cref="IdMarker"/>.</summary>
	protected SecretRef NewReference(SecretPurpose purpose = SecretPurpose.Password)
		=> NewReference(NewId(), NewId(), purpose);

	/// <summary>A reference to the given identities, remembered so that the test's cleanup deletes the secret behind it.</summary>
	protected SecretRef NewReference(Guid profileId, Guid endpointId, SecretPurpose purpose)
	{
		SecretRef reference = new(profileId, endpointId, purpose);
		_created.Add(reference);
		return reference;
	}

	/// <summary>A random identity whose text form starts with <see cref="IdMarker"/>.</summary>
	protected static Guid NewId()
		=> Guid.ParseExact(string.Concat(IdMarker, Guid.NewGuid().ToString("N").AsSpan(IdMarker.Length)), "N");
}
