// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Secrets;

namespace FilenQ.Remote.Tests;

/// <summary>
/// What the connection keeps of the secrets that a person typed, and when: only what the server accepted, only for the same login, never what it
/// refused, and never a copy of what the secret store holds. These tests drive the object that answers the connection layer's questions, so the
/// password path is covered although the test server cannot check a password.
/// </summary>
[TestClass]
public sealed class RemoteCredentialLogicTests
{
	private static readonly HostEndpoint Host = new("example.test", 22);

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	private static RemoteConnector.Plan PasswordPlan(SecretRef? saved = null)
		=> new() { ProfileName = "p", Address = Host, Authentication = SshAuthMethod.Password, Password = saved };

	private static RemoteConnector.Plan KeyPlan(SecretRef? saved = null)
		=> new() { ProfileName = "p", Address = Host, Authentication = SshAuthMethod.PrivateKey, PrivateKeyPath = "/keys/id_test", KeyPassphrase = saved };

	private static RemoteConnector.Credentials Credentials(Harness harness, RemoteConnector.Plan plan, RemoteCredentialCache? cache)
		=> new(harness.Connector, plan, "someone", cache);

	private static SecretRef SavedSecret(SecretPurpose purpose)
		=> new(Guid.NewGuid(), Guid.NewGuid(), purpose);

	// ---- The cache itself ----

	[TestMethod]
	public void A_new_cache_is_empty_and_clear_empties_it()
	{
		RemoteCredentialCache cache = new();

		Assert.IsTrue(cache.IsEmpty);
		Assert.IsNull(cache.Password);
		Assert.IsNull(cache.KeyPassphrase);

		cache.RememberPassword("a");
		Assert.IsFalse(cache.IsEmpty);
		cache.Clear();
		Assert.IsTrue(cache.IsEmpty);

		cache.RememberPassphrase("b");
		Assert.IsFalse(cache.IsEmpty, "a passphrase alone is something");
		cache.RememberPassword("a");
		cache.Clear();
		Assert.IsNull(cache.Password);
		Assert.IsNull(cache.KeyPassphrase);
	}

	[TestMethod]
	public void What_is_kept_for_a_jump_host_belongs_to_the_login_and_is_cleared_with_it()
	{
		EndpointRef first = new(Guid.NewGuid(), Guid.NewGuid());
		EndpointRef second = new(Guid.NewGuid(), Guid.NewGuid());
		RemoteCredentialCache login = new();
		RemoteCredentialCache other = new();

		RemoteCredentialCache firstHop = login.ForJumpHost(first);

		Assert.AreSame(firstHop, login.ForJumpHost(first), "the same jump host is the same memory every time");
		Assert.AreNotSame(firstHop, login, "a jump host is not the login itself");
		Assert.AreNotSame(firstHop, login.ForJumpHost(second), "each jump host has its own");
		Assert.AreNotSame(firstHop, other.ForJumpHost(first), "another login that goes through the same jump host has its own");
		Assert.IsTrue(login.IsEmpty, "a memory that nothing was typed into is empty");

		firstHop.RememberPassphrase("typed for the first jump host");

		Assert.IsFalse(login.IsEmpty, "what was typed for a jump host is something");
		Assert.IsNull(login.KeyPassphrase, "and it is not what the login itself uses");
		Assert.IsNull(login.ForJumpHost(second).KeyPassphrase, "nor what another jump host of it uses");
		Assert.IsTrue(other.IsEmpty);

		login.Clear();

		Assert.IsTrue(login.IsEmpty);
		Assert.IsNull(firstHop.KeyPassphrase, "clearing the login clears what was kept for its jump hosts, down the chain");
	}

	[TestMethod]
	public void What_is_kept_for_a_jump_host_of_a_jump_host_is_cleared_with_the_login()
	{
		RemoteCredentialCache login = new();
		RemoteCredentialCache nearest = login.ForJumpHost(new EndpointRef(Guid.NewGuid(), Guid.NewGuid()));
		RemoteCredentialCache outer = nearest.ForJumpHost(new EndpointRef(Guid.NewGuid(), Guid.NewGuid()));

		outer.RememberPassword("typed for the outer jump host");

		Assert.IsFalse(login.IsEmpty, "the chain is searched to its end");
		Assert.IsFalse(nearest.IsEmpty);

		login.Clear();

		Assert.IsNull(outer.Password);
		Assert.IsTrue(login.IsEmpty);
	}

	[TestMethod]
	public void An_empty_password_is_a_password()
	{
		RemoteCredentialCache cache = new();

		cache.RememberPassword(string.Empty);

		Assert.AreEqual(string.Empty, cache.Password);
		Assert.IsFalse(cache.IsEmpty);
	}

	[TestMethod]
	public void Forgetting_takes_only_the_secret_that_was_refused()
	{
		RemoteCredentialCache cache = new();
		cache.RememberPassword("current");
		cache.RememberPassphrase("current-phrase");

		cache.ForgetPassword("something else");
		cache.ForgetPassphrase("something else");
		Assert.AreEqual("current", cache.Password, "another connection stored a newer one");
		Assert.AreEqual("current-phrase", cache.KeyPassphrase);

		cache.ForgetPassword("CURRENT");
		cache.ForgetPassphrase("CURRENT-PHRASE");
		Assert.AreEqual("current", cache.Password, "secrets are compared as they were written, case included");
		Assert.AreEqual("current-phrase", cache.KeyPassphrase);

		cache.ForgetPassword("current");
		Assert.IsNull(cache.Password);
		Assert.AreEqual("current-phrase", cache.KeyPassphrase, "a password does not take the passphrase with it");

		cache.ForgetPassphrase("current-phrase");
		Assert.IsNull(cache.KeyPassphrase);
	}

	[TestMethod]
	public void Nothing_that_is_null_is_remembered()
	{
		RemoteCredentialCache cache = new();

		Assert.Throws<ArgumentNullException>(() => cache.RememberPassword(null!));
		Assert.Throws<ArgumentNullException>(() => cache.RememberPassphrase(null!));
	}

	// ---- Passwords ----

	[TestMethod]
	public async Task A_typed_password_that_the_server_accepted_is_remembered_and_the_next_connection_does_not_ask()
	{
		Harness harness = new();
		harness.Interaction.OnPassword = _ => "typed-1";
		RemoteCredentialCache cache = new();

		RemoteConnector.Credentials first = Credentials(harness, PasswordPlan(), cache);
		Assert.AreEqual("typed-1", await first.GetPasswordAsync(Token));
		Assert.IsTrue(cache.IsEmpty, "not before the server has accepted it");

		first.Accepted();
		Assert.AreEqual("typed-1", cache.Password);

		RemoteConnector.Credentials second = Credentials(harness, PasswordPlan(), cache);
		Assert.AreEqual("typed-1", await second.GetPasswordAsync(Token));
		Assert.HasCount(1, harness.Interaction.PasswordPrompts, "the second connection asked nobody");
		Assert.AreEqual(1, second.PasswordsTried, "a remembered password is an attempt like any other");
	}

	[TestMethod]
	public async Task A_password_that_the_server_refused_is_not_remembered()
	{
		Harness harness = new();
		harness.Interaction.OnPassword = _ => "typed-1";
		RemoteCredentialCache cache = new();

		RemoteConnector.Credentials credentials = Credentials(harness, PasswordPlan(), cache);
		await credentials.GetPasswordAsync(Token);

		Assert.IsTrue(cache.IsEmpty);
	}

	[TestMethod]
	public async Task Only_the_last_password_that_was_typed_is_remembered()
	{
		Harness harness = new();
		Queue<string> answers = new(["wrong", "right"]);
		harness.Interaction.OnPassword = _ => answers.Dequeue();
		RemoteCredentialCache cache = new();
		RemoteConnector.Credentials credentials = Credentials(harness, PasswordPlan(), cache);

		Assert.AreEqual("wrong", await credentials.GetPasswordAsync(Token));
		Assert.AreEqual("right", await credentials.GetPasswordAsync(Token));
		credentials.Accepted();

		Assert.AreEqual("right", cache.Password);
		Assert.IsFalse(harness.Interaction.PasswordPrompts[0].PreviousWasRefused);
		Assert.IsTrue(harness.Interaction.PasswordPrompts[1].PreviousWasRefused);
	}

	[TestMethod]
	public async Task A_remembered_password_is_tried_first_and_when_it_is_refused_it_is_forgotten_and_the_person_is_asked()
	{
		Harness harness = new();
		harness.Interaction.OnPassword = _ => "new";
		RemoteCredentialCache cache = new();
		cache.RememberPassword("old");
		RemoteConnector.Credentials credentials = Credentials(harness, PasswordPlan(), cache);

		Assert.AreEqual("old", await credentials.GetPasswordAsync(Token));
		Assert.AreEqual(1, credentials.PasswordsTried);
		Assert.IsTrue(credentials.CanAskForPasswordAgain);
		Assert.AreEqual(0, harness.Interaction.PasswordPrompts.Count);

		// The server refused it.
		Assert.AreEqual("new", await credentials.GetPasswordAsync(Token));

		Assert.HasCount(1, harness.Interaction.PasswordPrompts);
		Assert.IsTrue(harness.Interaction.PasswordPrompts[0].PreviousWasRefused);
		Assert.IsNull(cache.Password, "what the server refused is not kept");

		credentials.Accepted();
		Assert.AreEqual("new", cache.Password);
	}

	[TestMethod]
	public async Task A_newer_password_that_another_connection_stored_survives_the_refusal_of_an_older_one()
	{
		Harness harness = new();
		harness.Interaction.OnPassword = _ => "typed";
		RemoteCredentialCache cache = new();
		cache.RememberPassword("old");
		RemoteConnector.Credentials credentials = Credentials(harness, PasswordPlan(), cache);

		await credentials.GetPasswordAsync(Token);
		cache.RememberPassword("newer");
		await credentials.GetPasswordAsync(Token);

		Assert.AreEqual("newer", cache.Password);
	}

	[TestMethod]
	public async Task A_remembered_password_wins_over_a_saved_one_and_the_vault_is_not_read()
	{
		Harness harness = new();
		SecretRef saved = SavedSecret(SecretPurpose.Password);
		await harness.Secrets.SetAsync(saved, "saved", Token);
		RemoteCredentialCache cache = new();
		cache.RememberPassword("remembered");
		RemoteConnector.Credentials credentials = Credentials(harness, PasswordPlan(saved), cache);

		Assert.AreEqual("remembered", await credentials.GetPasswordAsync(Token));
		Assert.AreEqual(0, harness.CountingSecrets.Reads);
	}

	[TestMethod]
	public async Task A_saved_password_is_used_without_a_question_and_is_not_copied_into_the_cache()
	{
		Harness harness = new();
		SecretRef saved = SavedSecret(SecretPurpose.Password);
		await harness.Secrets.SetAsync(saved, "saved", Token);
		RemoteCredentialCache cache = new();
		RemoteConnector.Credentials credentials = Credentials(harness, PasswordPlan(saved), cache);

		Assert.AreEqual("saved", await credentials.GetPasswordAsync(Token));
		credentials.Accepted();

		Assert.IsTrue(cache.IsEmpty, "the vault is the place for it");
		Assert.AreEqual(0, harness.Interaction.PasswordPrompts.Count);
	}

	[TestMethod]
	public async Task A_refused_saved_password_is_followed_by_a_question_and_what_is_typed_then_is_remembered()
	{
		Harness harness = new();
		SecretRef saved = SavedSecret(SecretPurpose.Password);
		await harness.Secrets.SetAsync(saved, "saved", Token);
		harness.Interaction.OnPassword = _ => "typed";
		RemoteCredentialCache cache = new();
		RemoteConnector.Credentials credentials = Credentials(harness, PasswordPlan(saved), cache);

		Assert.AreEqual("saved", await credentials.GetPasswordAsync(Token));
		Assert.AreEqual("typed", await credentials.GetPasswordAsync(Token));

		Assert.IsTrue(harness.Interaction.PasswordPrompts[0].PreviousWasRefused);
		Assert.IsTrue(cache.IsEmpty);

		credentials.Accepted();
		Assert.AreEqual("typed", cache.Password);
	}

	[TestMethod]
	public async Task The_remembered_password_counts_against_the_limit_of_three()
	{
		Harness harness = new();
		harness.Interaction.OnPassword = _ => "typed";
		RemoteCredentialCache cache = new();
		cache.RememberPassword("old");
		RemoteConnector.Credentials credentials = Credentials(harness, PasswordPlan(), cache);

		await credentials.GetPasswordAsync(Token);
		Assert.IsTrue(credentials.CanAskForPasswordAgain, "1 of 3");
		await credentials.GetPasswordAsync(Token);
		Assert.IsTrue(credentials.CanAskForPasswordAgain, "2 of 3");
		await credentials.GetPasswordAsync(Token);
		Assert.IsFalse(credentials.CanAskForPasswordAgain, "3 of 3: the remembered one and two that were typed");
	}

	[TestMethod]
	public async Task Declining_the_password_question_is_a_cancellation_and_remembers_nothing()
	{
		Harness harness = new();
		harness.Interaction.OnPassword = _ => null;
		RemoteCredentialCache cache = new();
		RemoteConnector.Credentials credentials = Credentials(harness, PasswordPlan(), cache);

		Assert.IsNull(await credentials.GetPasswordAsync(Token));

		Assert.AreEqual("password", credentials.Canceled);
		Assert.AreEqual(0, credentials.PasswordsTried);
		credentials.Accepted();
		Assert.IsTrue(cache.IsEmpty);
	}

	[TestMethod]
	public async Task Without_a_cache_nothing_is_remembered_and_nothing_fails()
	{
		Harness harness = new();
		harness.Interaction.OnPassword = _ => "typed";
		RemoteConnector.Credentials credentials = Credentials(harness, PasswordPlan(), cache: null);

		Assert.AreEqual("typed", await credentials.GetPasswordAsync(Token));
		credentials.Accepted();
		Assert.AreEqual("typed", await Credentials(harness, PasswordPlan(), cache: null).GetPasswordAsync(Token));
		Assert.HasCount(2, harness.Interaction.PasswordPrompts);
	}

	// ---- Key passphrases ----

	[TestMethod]
	public async Task A_typed_passphrase_that_the_key_accepted_is_remembered_and_the_next_connection_does_not_ask()
	{
		Harness harness = new();
		harness.Interaction.OnPassphrase = _ => "phrase-1";
		RemoteCredentialCache cache = new();

		RemoteConnector.Credentials first = Credentials(harness, KeyPlan(), cache);
		Assert.IsNull(await first.GetStoredPassphraseAsync(Token));
		Assert.AreEqual("phrase-1", await first.RequestPassphraseAsync(previousWasRefused: false, Token));
		Assert.IsTrue(cache.IsEmpty, "not before the key was opened");

		first.Accepted();
		Assert.AreEqual("phrase-1", cache.KeyPassphrase);

		RemoteConnector.Credentials second = Credentials(harness, KeyPlan(), cache);
		Assert.AreEqual("phrase-1", await second.GetStoredPassphraseAsync(Token));
		Assert.HasCount(1, harness.Interaction.PassphrasePrompts, "the second connection asked nobody");
	}

	[TestMethod]
	public async Task A_remembered_passphrase_that_was_refused_is_forgotten_and_the_person_is_asked_with_the_refused_flag()
	{
		Harness harness = new();
		harness.Interaction.OnPassphrase = _ => "new";
		RemoteCredentialCache cache = new();
		cache.RememberPassphrase("old");
		RemoteConnector.Credentials credentials = Credentials(harness, KeyPlan(), cache);

		Assert.AreEqual("old", await credentials.GetStoredPassphraseAsync(Token));
		Assert.AreEqual("new", await credentials.RequestPassphraseAsync(previousWasRefused: true, Token));

		Assert.IsTrue(harness.Interaction.PassphrasePrompts[0].PreviousWasRefused);
		Assert.AreEqual("id_test", harness.Interaction.PassphrasePrompts[0].KeyFileName, "the file name, not the folder");
		Assert.IsNull(cache.KeyPassphrase);

		credentials.Accepted();
		Assert.AreEqual("new", cache.KeyPassphrase);
	}

	[TestMethod]
	public async Task A_request_for_a_passphrase_that_is_not_about_a_refusal_takes_nothing_away()
	{
		Harness harness = new();
		harness.Interaction.OnPassphrase = _ => "typed";
		RemoteCredentialCache cache = new();
		cache.RememberPassphrase("remembered");
		RemoteConnector.Credentials credentials = Credentials(harness, KeyPlan(), cache);

		Assert.AreEqual("remembered", await credentials.GetStoredPassphraseAsync(Token));
		Assert.AreEqual("typed", await credentials.RequestPassphraseAsync(previousWasRefused: false, Token));

		Assert.AreEqual("remembered", cache.KeyPassphrase, "only a refusal takes the remembered passphrase away");

		Assert.AreEqual("typed", await credentials.RequestPassphraseAsync(previousWasRefused: true, Token));

		Assert.IsNull(cache.KeyPassphrase, "after a refusal it is gone");
	}

	[TestMethod]
	public async Task A_remembered_passphrase_wins_over_a_saved_one_and_a_saved_one_is_not_copied()
	{
		Harness harness = new();
		SecretRef saved = SavedSecret(SecretPurpose.KeyPassphrase);
		await harness.Secrets.SetAsync(saved, "saved", Token);

		RemoteCredentialCache withMemory = new();
		withMemory.RememberPassphrase("remembered");
		Assert.AreEqual("remembered", await Credentials(harness, KeyPlan(saved), withMemory).GetStoredPassphraseAsync(Token));
		Assert.AreEqual(0, harness.CountingSecrets.Reads);

		RemoteCredentialCache empty = new();
		RemoteConnector.Credentials credentials = Credentials(harness, KeyPlan(saved), empty);
		Assert.AreEqual("saved", await credentials.GetStoredPassphraseAsync(Token));
		credentials.Accepted();
		Assert.IsTrue(empty.IsEmpty);
	}

	[TestMethod]
	public async Task A_refused_saved_passphrase_is_followed_by_a_question_and_what_is_typed_then_is_remembered()
	{
		Harness harness = new();
		SecretRef saved = SavedSecret(SecretPurpose.KeyPassphrase);
		await harness.Secrets.SetAsync(saved, "saved", Token);
		harness.Interaction.OnPassphrase = _ => "typed";
		RemoteCredentialCache cache = new();
		RemoteConnector.Credentials credentials = Credentials(harness, KeyPlan(saved), cache);

		Assert.AreEqual("saved", await credentials.GetStoredPassphraseAsync(Token));
		Assert.AreEqual("typed", await credentials.RequestPassphraseAsync(previousWasRefused: true, Token));
		Assert.IsTrue(cache.IsEmpty);

		credentials.Accepted();
		Assert.AreEqual("typed", cache.KeyPassphrase);
	}

	[TestMethod]
	public async Task Declining_the_passphrase_question_is_a_cancellation_and_remembers_nothing()
	{
		Harness harness = new();
		harness.Interaction.OnPassphrase = _ => null;
		RemoteCredentialCache cache = new();
		RemoteConnector.Credentials credentials = Credentials(harness, KeyPlan(), cache);

		Assert.IsNull(await credentials.RequestPassphraseAsync(previousWasRefused: false, Token));

		Assert.AreEqual("key passphrase", credentials.Canceled);
		credentials.Accepted();
		Assert.IsTrue(cache.IsEmpty);
	}

	[TestMethod]
	public async Task A_password_and_a_passphrase_do_not_get_mixed_up()
	{
		Harness harness = new();
		harness.Interaction.OnPassword = _ => "the-password";
		harness.Interaction.OnPassphrase = _ => "the-phrase";
		RemoteCredentialCache cache = new();
		RemoteConnector.Plan plan = new() { ProfileName = "p", Address = Host, Authentication = SshAuthMethod.Password, PrivateKeyPath = "/keys/id_test" };
		RemoteConnector.Credentials credentials = Credentials(harness, plan, cache);

		await credentials.GetPasswordAsync(Token);
		await credentials.RequestPassphraseAsync(previousWasRefused: false, Token);
		credentials.Accepted();

		Assert.AreEqual("the-password", cache.Password);
		Assert.AreEqual("the-phrase", cache.KeyPassphrase);
	}
}
