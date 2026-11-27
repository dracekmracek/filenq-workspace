// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Secrets;

namespace FilenQ.Remote.Tests;

/// <summary>
/// What the connection keeps of the secrets that a person typed, and when: only what the server accepted, only for the same login, never what it
/// refused, and never a copy of what the secret store holds. These tests drive the object that answers the connection layer's questions, so the
/// password path is covered although the test server cannot check a password. The answers to the questions of a server (keyboard-interactive) are never kept at all.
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

	// ---- The questions of the server ----

	private static RemoteConnector.Plan QuestionsPlan()
		=> new() { ProfileName = "p", Address = Host, Authentication = SshAuthMethod.KeyboardInteractive };

	private static KeyboardInteractiveRequest Round(int number)
		=> new(number, "Enter the code from your app.", [new KeyboardInteractivePrompt("Password: ", false), new KeyboardInteractivePrompt("Code: ", true)]);

	[TestMethod]
	public async Task The_questions_of_the_server_are_put_to_the_person_with_the_server_the_account_and_the_profile_and_the_answers_go_back()
	{
		Harness harness = new();
		harness.Interaction.OnQuestions = _ => ["secret-one", "123456"];
		RemoteConnector.Credentials credentials = Credentials(harness, QuestionsPlan(), cache: null);
		KeyboardInteractiveRequest request = Round(2);

		IReadOnlyList<string>? answers = await credentials.AnswerQuestionsAsync(request, Token);

		CollectionAssert.AreEqual(new[] { "secret-one", "123456" }, answers?.ToArray());
		QuestionsPrompt prompt = Assert.ContainsSingle(harness.Interaction.QuestionsPrompts);
		Assert.AreEqual(Host, prompt.Endpoint);
		Assert.AreEqual("someone", prompt.UserName);
		Assert.AreEqual("p", prompt.ProfileName);
		Assert.AreSame(request, prompt.Request, "what the server asked reaches the person as the library cleaned it");
		Assert.IsNull(credentials.Canceled);
		Assert.AreEqual(1, harness.Interaction.Questions, "nothing but the questions of the server was asked");
	}

	[TestMethod]
	public async Task Declining_the_questions_is_a_cancellation_that_names_the_questions_and_nothing_is_kept()
	{
		Harness harness = new();
		harness.Interaction.OnQuestions = _ => null;
		RemoteCredentialCache cache = new();
		RemoteConnector.Credentials credentials = Credentials(harness, QuestionsPlan(), cache);

		Assert.IsNull(await credentials.AnswerQuestionsAsync(Round(1), Token));

		Assert.AreEqual("login questions", credentials.Canceled);
		credentials.Accepted();
		Assert.IsTrue(cache.IsEmpty);
	}

	[TestMethod]
	public async Task What_was_typed_for_the_questions_of_the_server_is_not_kept_not_even_after_the_login_was_accepted()
	{
		Harness harness = new();
		harness.Interaction.OnQuestions = _ => ["one-time-code-canary", "other-canary"];
		RemoteCredentialCache cache = new();
		RemoteConnector.Credentials credentials = Credentials(harness, QuestionsPlan(), cache);

		await credentials.AnswerQuestionsAsync(Round(1), Token);
		credentials.Accepted();

		Assert.IsTrue(cache.IsEmpty, "a code is good once");
		Assert.IsNull(cache.Password);
		Assert.IsNull(cache.KeyPassphrase);
		Assert.AreEqual(0, harness.CountingSecrets.Reads, "the secret store is not asked for what a server asks as a question");

		RemoteConnector.Credentials next = Credentials(harness, QuestionsPlan(), cache);
		harness.Interaction.OnQuestions = _ => ["again", "again"];

		await next.AnswerQuestionsAsync(Round(1), Token);

		Assert.HasCount(2, harness.Interaction.QuestionsPrompts, "the next connection of the same login asks again");
	}

	[TestMethod]
	public async Task A_round_that_only_informs_is_put_to_the_person_who_acknowledges_it_with_no_answers()
	{
		Harness harness = new();
		harness.Interaction.OnQuestions = _ => [];
		RemoteConnector.Credentials credentials = Credentials(harness, QuestionsPlan(), cache: null);

		IReadOnlyList<string>? answers = await credentials.AnswerQuestionsAsync(new KeyboardInteractiveRequest(1, "Your password expires in 3 days.", []), Token);

		Assert.IsNotNull(answers);
		Assert.IsEmpty(answers);
		Assert.IsNull(credentials.Canceled, "an empty list is an acknowledgement and not a refusal");
	}

	[TestMethod]
	public async Task The_token_of_the_attempt_reaches_the_person_so_that_a_window_can_be_closed()
	{
		Harness harness = new();
		harness.Interaction.OnQuestions = _ => ["x", "y"];
		using CancellationTokenSource attempt = new();
		CancellationToken seen = default;
		RemoteConnector connector = new(harness.HostKeys, harness.Secrets, new ScriptedTokenInteraction(harness.Interaction, token => seen = token));
		RemoteConnector.Credentials credentials = new(connector, QuestionsPlan(), "someone", null);

		await credentials.AnswerQuestionsAsync(Round(1), attempt.Token);

		Assert.AreEqual(attempt.Token, seen);
	}

	[TestMethod]
	public void A_login_that_asks_questions_is_given_the_time_of_a_person_and_every_other_login_keeps_the_connect_timeout()
	{
		Harness harness = new();
		RemoteConnector.Credentials questions = Credentials(harness, QuestionsPlan(), cache: null);
		SshConnectionOptions asking = questions.CreateOptions(route: null);

		Assert.IsInstanceOfType<KeyboardInteractiveAuthentication>(asking.Authentication);
		Assert.AreEqual(TimeSpan.FromMinutes(3), RemoteConnector.QuestionsLoginTimeout);
		Assert.AreEqual(RemoteConnector.QuestionsLoginTimeout, asking.LoginTimeout);
		Assert.IsGreaterThan(asking.ConnectTimeout, RemoteConnector.QuestionsLoginTimeout, "a person needs more time than a socket");
		Assert.IsLessThanOrEqualTo(TimeSpan.FromMinutes(5), RemoteConnector.QuestionsLoginTimeout, "within the longest login that the connection layer allows");

		foreach (RemoteConnector.Plan plan in new[] { PasswordPlan(), KeyPlan() })
		{
			SshConnectionOptions options = Credentials(harness, plan, cache: null).CreateOptions(route: null);

			Assert.IsNull(options.LoginTimeout, $"a login with {plan.Authentication} keeps the connect timeout for the whole login");
			Assert.IsNotInstanceOfType<KeyboardInteractiveAuthentication>(options.Authentication);
		}
	}

	// ---- The questions of the server after another login ----

	private static RemoteConnector.Plan WithQuestions(SshAuthMethod method)
		=> new() { ProfileName = "p", Address = Host, Authentication = method, PrivateKeyPath = method is SshAuthMethod.PrivateKey ? "/keys/id_test" : null, ThenQuestions = true };

	[TestMethod]
	public void A_login_that_asks_its_questions_afterwards_is_made_of_the_first_login_and_the_questions_and_given_the_time_of_a_person()
	{
		Harness harness = new();

		foreach (SshAuthMethod method in new[] { SshAuthMethod.Password, SshAuthMethod.PrivateKey, SshAuthMethod.Agent })
		{
			SshConnectionOptions options = Credentials(harness, WithQuestions(method), cache: null).CreateOptions(route: null);

			Assert.IsInstanceOfType<CombinedAuthentication>(options.Authentication, $"{method} and then the questions is two logins");
			Assert.AreEqual(RemoteConnector.QuestionsLoginTimeout, options.LoginTimeout, $"the questions come inside the login of {method}, so the whole login gets the time of a person");
		}
	}

	[TestMethod]
	public void A_login_that_does_not_ask_afterwards_stays_the_one_login_it_was()
	{
		Harness harness = new();

		foreach (RemoteConnector.Plan plan in new[] { PasswordPlan(), KeyPlan(), new RemoteConnector.Plan { ProfileName = "p", Address = Host, Authentication = SshAuthMethod.Agent } })
		{
			SshConnectionOptions options = Credentials(harness, plan, cache: null).CreateOptions(route: null);

			Assert.IsNotInstanceOfType<CombinedAuthentication>(options.Authentication, $"{plan.Authentication} alone is one login");
			Assert.IsNull(options.LoginTimeout);
		}
	}

	[TestMethod]
	public void A_login_made_of_questions_is_not_asked_for_them_twice_even_when_a_file_that_was_edited_says_so()
	{
		SshConnectionOptions options = Credentials(new Harness(), WithQuestions(SshAuthMethod.KeyboardInteractive), cache: null).CreateOptions(route: null);

		Assert.IsInstanceOfType<KeyboardInteractiveAuthentication>(options.Authentication);
		Assert.AreEqual(RemoteConnector.QuestionsLoginTimeout, options.LoginTimeout);
	}

	[TestMethod]
	public async Task A_refused_password_is_asked_for_again_until_the_server_puts_its_questions_and_never_after()
	{
		Harness harness = new();
		harness.Interaction.OnPassword = _ => "typed";
		harness.Interaction.OnQuestions = _ => ["000000"];
		RemoteConnector.Credentials credentials = Credentials(harness, WithQuestions(SshAuthMethod.Password), cache: null);

		Assert.IsTrue(credentials.CanAskForPasswordAgain, "before anything was tried a refusal can be followed by another try");

		await credentials.GetPasswordAsync(Token);

		Assert.IsTrue(credentials.CanAskForPasswordAgain, "the server refused the password and asked nothing yet: the password is what was wrong");

		await credentials.AnswerQuestionsAsync(Round(1), Token);

		Assert.AreEqual(1, credentials.QuestionRounds);
		Assert.IsFalse(credentials.CanAskForPasswordAgain, "the server put its questions, so it took the password, and what it refuses now is an answer");
	}

	[TestMethod]
	public async Task A_refused_code_does_not_make_the_password_that_was_taken_a_refused_one()
	{
		Harness harness = new();
		harness.Interaction.OnPassword = _ => "typed";
		harness.Interaction.OnQuestions = _ => ["000000"];
		RemoteCredentialCache cache = new();
		RemoteConnector.Credentials credentials = Credentials(harness, WithQuestions(SshAuthMethod.Password), cache);

		await credentials.GetPasswordAsync(Token);
		await credentials.AnswerQuestionsAsync(Round(1), Token);

		Assert.IsFalse(credentials.CanAskForPasswordAgain);
		Assert.IsTrue(cache.IsEmpty, "nothing is kept for a login that was not accepted");
		Assert.IsNull(credentials.Canceled);
	}
}
