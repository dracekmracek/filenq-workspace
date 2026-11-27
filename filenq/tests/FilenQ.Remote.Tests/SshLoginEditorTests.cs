// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Secrets;
using FilenQ.Profiles.Storage;
using FilenQ.TestSupport;
using FilenQ.TestSupport.Secrets;

namespace FilenQ.Remote.Tests;

/// <summary>
/// What a person typed in the form of an SSH login becomes a login that the profile store accepts, its secrets reach the secret store and no other
/// place, and a save that fails changes nothing.
/// </summary>
[TestClass]
public sealed class SshLoginEditorTests
{
	private const string Secret = "correct horse battery staple";

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	// ---- Plan: the entries ----

	[TestMethod]
	public void A_new_login_becomes_a_login_with_the_entries_that_were_typed()
	{
		HostProfile host = Host();

		SshLoginPlan plan = SshLoginEditor.Plan(host, null, new SshLoginInput
		{
			Name = "  deploy  ",
			Host = " SERVER.Example ",
			Port = 2222,
			UserName = " root ",
			Method = SshAuthMethod.Password,
			LegacyAlgorithms = LegacySshAlgorithms.CbcCiphers | LegacySshAlgorithms.HmacSha1,
			DefaultRemoteFolder = " /var//www/ ",
		});

		SshEndpoint login = Assert.IsInstanceOfType<SshEndpoint>(Assert.ContainsSingle(plan.Profile.Endpoints));
		Assert.AreEqual(plan.Login, login);
		Assert.AreEqual("deploy", login.Name);
		Assert.AreEqual("server.example", login.Host);
		Assert.AreEqual(2222, login.Port);
		Assert.AreEqual("root", login.UserName);
		Assert.AreEqual(SshAuthMethod.Password, login.Authentication);
		Assert.AreEqual(LegacySshAlgorithms.CbcCiphers | LegacySshAlgorithms.HmacSha1, login.LegacyAlgorithms);
		Assert.AreEqual("/var/www", login.DefaultRemoteFolder);
		Assert.IsNull(login.PrivateKeyPath);
		Assert.IsNull(login.Password);
		Assert.IsNull(login.KeyPassphrase);
		Assert.IsEmpty(plan.Writes);
		Assert.AreNotEqual(Guid.Empty, login.Id);
	}

	[TestMethod]
	public void A_login_with_no_entries_but_an_account_signs_in_with_a_password_and_asks_for_it()
	{
		SshLoginPlan plan = SshLoginEditor.Plan(Host(), null, new SshLoginInput { UserName = "root" });

		Assert.AreEqual(SshAuthMethod.Password, plan.Login.Authentication);
		Assert.AreEqual(SshLoginEditor.DefaultPort, plan.Login.Port);
		Assert.IsNull(plan.Login.Name);
		Assert.IsNull(plan.Login.Host);
		Assert.IsNull(plan.Login.DefaultRemoteFolder);
		Assert.IsNull(plan.Login.Password);
		Assert.IsEmpty(plan.Writes);
	}

	[TestMethod]
	public void A_new_login_is_added_after_the_ones_the_host_has_and_leaves_the_others_as_they_are()
	{
		Guid hostId = Guid.NewGuid();
		SshEndpoint first = Login(hostId, "first");
		RdpEndpoint desktop = new() { Id = Guid.NewGuid(), Name = "desktop", Port = 3389 };
		SshEndpoint second = Login(hostId, "second");
		HostProfile host = Host(hostId, first, desktop, second);

		SshLoginPlan plan = SshLoginEditor.Plan(host, null, new SshLoginInput { Name = "third", UserName = "root" });

		Assert.HasCount(4, plan.Profile.Endpoints);
		Assert.AreEqual(first, plan.Profile.Endpoints[0]);
		Assert.AreEqual(desktop, plan.Profile.Endpoints[1]);
		Assert.AreEqual(second, plan.Profile.Endpoints[2]);
		Assert.AreEqual(plan.Login, plan.Profile.Endpoints[3]);
		Assert.HasCount(3, host.Endpoints, "the host that was passed in is not changed");
	}

	[TestMethod]
	public void A_changed_login_keeps_its_identity_and_its_place_and_the_others_stay()
	{
		Guid hostId = Guid.NewGuid();
		SshEndpoint first = Login(hostId, "first");
		SshEndpoint second = Login(hostId, "second");
		SshEndpoint third = Login(hostId, "third");
		HostProfile host = Host(hostId, first, second, third);

		SshLoginPlan plan = SshLoginEditor.Plan(host, second.Id, SshLoginInput.From(second) with { Name = "renamed", Port = 2200 });

		Assert.HasCount(3, plan.Profile.Endpoints);
		Assert.AreEqual(first, plan.Profile.Endpoints[0]);
		Assert.AreEqual(third, plan.Profile.Endpoints[2]);
		Assert.AreEqual(second.Id, plan.Profile.Endpoints[1].Id);
		Assert.AreEqual("renamed", plan.Profile.Endpoints[1].Name);
		Assert.AreEqual(2200, plan.Profile.Endpoints[1].Port);
	}

	[TestMethod]
	public void What_the_form_starts_with_is_the_login_as_it_is_and_saving_it_unchanged_changes_nothing()
	{
		Guid hostId = Guid.NewGuid();
		SshEndpoint password = Login(hostId, "password", savedPassword: true) with { Host = "other.example", Port = 2222, DefaultRemoteFolder = "/srv", LegacyAlgorithms = LegacySshAlgorithms.TripleDesCbc };
		SshEndpoint key = Login(hostId, "key", SshAuthMethod.PrivateKey, keyPath: "/keys/id", savedPassphrase: true);
		HostProfile host = Host(hostId, password, key);

		foreach (SshEndpoint login in new[] { password, key })
		{
			SshLoginPlan plan = SshLoginEditor.Plan(host, login.Id, SshLoginInput.From(login));

			Assert.AreEqual(login, plan.Login, login.Name);
			Assert.IsEmpty(plan.Writes, login.Name);
		}
	}

	[TestMethod]
	public void The_form_starts_with_every_entry_of_the_login()
	{
		Guid hostId = Guid.NewGuid();
		SshEndpoint login = Login(hostId, "key", SshAuthMethod.PrivateKey, keyPath: "/keys/id", savedPassphrase: true) with
		{
			Host = "other.example",
			Port = 2222,
			UserName = "deploy",
			LegacyAlgorithms = LegacySshAlgorithms.RsaSha1HostKey,
			DefaultRemoteFolder = "/srv",
		};

		SshLoginInput input = SshLoginInput.From(login);

		Assert.AreEqual("key", input.Name);
		Assert.AreEqual("other.example", input.Host);
		Assert.AreEqual(2222, input.Port);
		Assert.AreEqual("deploy", input.UserName);
		Assert.AreEqual(SshAuthMethod.PrivateKey, input.Method);
		Assert.AreEqual("/keys/id", input.PrivateKeyPath);
		Assert.AreEqual(LegacySshAlgorithms.RsaSha1HostKey, input.LegacyAlgorithms);
		Assert.AreEqual("/srv", input.DefaultRemoteFolder);
		Assert.AreEqual(new SecretInput(false), input.Password, "no password is kept");
		Assert.AreEqual(new SecretInput(true), input.KeyPassphrase, "a passphrase is kept, and nothing is typed for it");

		SshLoginInput kept = SshLoginInput.From(Login(hostId, "a", savedPassword: true));
		Assert.AreEqual(new SecretInput(true), kept.Password);
		Assert.AreEqual(new SecretInput(false), kept.KeyPassphrase);
	}

	[TestMethod]
	public void A_secret_input_says_what_was_decided_and_never_what_was_typed()
	{
		Assert.AreEqual("Ask each time", new SecretInput(false, Secret).ToString());
		Assert.AreEqual("Keep the saved one", new SecretInput(true).ToString());
		Assert.AreEqual("Keep the saved one", new SecretInput(true, string.Empty).ToString());
		Assert.AreEqual("Save the typed one", new SecretInput(true, Secret).ToString());
	}

	[TestMethod]
	public void A_host_that_has_no_list_of_endpoints_at_all_gets_its_first_login()
	{
		HostProfile host = Host() with { Endpoints = default };

		SshLoginPlan plan = SshLoginEditor.Plan(host, null, new SshLoginInput { UserName = "root" });

		Assert.AreEqual(plan.Login, Assert.ContainsSingle(plan.Profile.Endpoints));
		_ = Assert.Throws<ArgumentException>(() => SshLoginEditor.Plan(host, Guid.NewGuid(), new SshLoginInput()));
	}

	[TestMethod]
	public async Task A_host_that_has_no_list_of_endpoints_has_no_login_to_remove()
	{
		using Fixture fx = new();

		_ = await Assert.ThrowsAsync<ArgumentException>(async () => await SshLoginEditor.RemoveAsync(fx.Store, Host() with { Endpoints = default }, Guid.NewGuid(), Token));
	}

	[TestMethod]
	public async Task Missing_arguments_are_refused_by_name()
	{
		using Fixture fx = new();
		HostProfile host = Host();
		SshLoginInput input = new();

		Assert.AreEqual("profile", Assert.Throws<ArgumentNullException>(() => SshLoginEditor.Plan(null!, null, input)).ParamName);
		Assert.AreEqual("input", Assert.Throws<ArgumentNullException>(() => SshLoginEditor.Plan(host, null, null!)).ParamName);
		Assert.AreEqual("login", Assert.Throws<ArgumentNullException>(() => SshLoginInput.From(null!)).ParamName);
		Assert.AreEqual("store", (await Assert.ThrowsAsync<ArgumentNullException>(async () => await SshLoginEditor.SaveAsync(null!, fx.Secrets, host, null, input, cancellationToken: Token))).ParamName);
		Assert.AreEqual("secrets", (await Assert.ThrowsAsync<ArgumentNullException>(async () => await SshLoginEditor.SaveAsync(fx.Store, null!, host, null, input, cancellationToken: Token))).ParamName);
		Assert.AreEqual("store", (await Assert.ThrowsAsync<ArgumentNullException>(async () => await SshLoginEditor.RemoveAsync(null!, host, Guid.NewGuid(), Token))).ParamName);
		Assert.AreEqual("profile", (await Assert.ThrowsAsync<ArgumentNullException>(async () => await SshLoginEditor.RemoveAsync(fx.Store, null!, Guid.NewGuid(), Token))).ParamName);
		Assert.AreEqual("profile", Assert.Throws<ArgumentNullException>(() => SshLogins.Of(null!)).ParamName);
		Assert.AreEqual("profile", Assert.Throws<ArgumentNullException>(() => SshLogins.Address(null!, new SshEndpoint { Id = Guid.NewGuid() })).ParamName);
		Assert.AreEqual("login", Assert.Throws<ArgumentNullException>(() => SshLogins.Address(host, null!)).ParamName);
	}

	[TestMethod]
	public void What_the_form_does_not_show_is_kept_when_a_login_is_changed()
	{
		Guid hostId = Guid.NewGuid();
		string pin = "SHA256:" + new string('A', 43);
		SshEndpoint login = Login(hostId, "main") with { HostKeyPin = pin };

		SshLoginPlan plan = SshLoginEditor.Plan(Host(hostId, login), login.Id, SshLoginInput.From(login) with { Port = 2200 });

		Assert.AreEqual(pin, plan.Login.HostKeyPin);
	}

	// ---- Plan: the jump host ----

	[TestMethod]
	public void The_form_starts_with_the_jump_host_of_the_login_and_with_none_when_it_has_none()
	{
		Guid hostId = Guid.NewGuid();
		EndpointRef jump = new(Guid.NewGuid(), Guid.NewGuid());

		Assert.AreEqual(SshJumpHostInput.None, SshLoginInput.From(Login(hostId, "direct")).JumpHost);
		Assert.AreEqual(SshJumpHostInput.Through(jump), SshLoginInput.From(Login(hostId, "through") with { JumpHost = jump }).JumpHost);
		Assert.AreEqual(SshJumpHostInput.Keep, SshLoginInput.From(Login(hostId, "empty") with { JumpHost = default(EndpointRef) }).JumpHost, "a reference that refers to nothing is not shown as a choice");
		Assert.AreEqual(SshJumpHostKind.Keep, new SshLoginInput().JumpHost.Kind, "an input that says nothing about it keeps what there is");
		Assert.AreEqual(SshJumpHostInput.Keep, default(SshJumpHostInput));
	}

	[TestMethod]
	public void A_login_goes_through_the_jump_host_that_was_chosen()
	{
		Guid hostId = Guid.NewGuid();
		EndpointRef jump = new(Guid.NewGuid(), Guid.NewGuid());
		EndpointRef other = new(Guid.NewGuid(), Guid.NewGuid());
		SshEndpoint direct = Login(hostId, "direct");
		SshEndpoint through = Login(hostId, "through") with { JumpHost = jump };
		HostProfile host = Host(hostId, direct, through);

		Assert.AreEqual(jump, SshLoginEditor.Plan(host, direct.Id, SshLoginInput.From(direct) with { JumpHost = SshJumpHostInput.Through(jump) }).Login.JumpHost);
		Assert.AreEqual(other, SshLoginEditor.Plan(host, through.Id, SshLoginInput.From(through) with { JumpHost = SshJumpHostInput.Through(other) }).Login.JumpHost);
		Assert.AreEqual(jump, SshLoginEditor.Plan(host, null, new SshLoginInput { Name = "new", UserName = "root", JumpHost = SshJumpHostInput.Through(jump) }).Login.JumpHost);
		Assert.AreEqual(through, SshLoginEditor.Plan(host, through.Id, SshLoginInput.From(through)).Login, "what the form starts with changes nothing");
	}

	[TestMethod]
	public void A_login_that_is_set_to_no_jump_host_connects_directly()
	{
		Guid hostId = Guid.NewGuid();
		SshEndpoint through = Login(hostId, "through") with { JumpHost = new EndpointRef(Guid.NewGuid(), Guid.NewGuid()) };

		SshLoginPlan plan = SshLoginEditor.Plan(Host(hostId, through), through.Id, SshLoginInput.From(through) with { JumpHost = SshJumpHostInput.None });

		Assert.IsNull(plan.Login.JumpHost);
		Assert.IsNull(SshLoginEditor.Plan(Host(), null, new SshLoginInput { UserName = "root", JumpHost = SshJumpHostInput.None }).Login.JumpHost);
	}

	[TestMethod]
	public void A_caller_that_says_nothing_about_the_jump_host_does_not_clear_it_and_a_new_login_has_none()
	{
		Guid hostId = Guid.NewGuid();
		EndpointRef jump = new(Guid.NewGuid(), Guid.NewGuid());
		SshEndpoint through = Login(hostId, "through") with { JumpHost = jump };
		HostProfile host = Host(hostId, through);
		SshLoginInput silent = new() { Name = "through", UserName = "root", Port = 2200 };

		Assert.AreEqual(jump, SshLoginEditor.Plan(host, through.Id, silent).Login.JumpHost);
		Assert.IsNull(SshLoginEditor.Plan(host, null, silent with { Name = "new" }).Login.JumpHost);
	}

	[TestMethod]
	[DataRow(SshJumpHostKind.Login, "Choose a login")]
	[DataRow((SshJumpHostKind)99, "not one of the known")]
	public void A_choice_that_names_no_login_and_a_way_that_is_not_known_are_refused_once(SshJumpHostKind kind, string expected)
	{
		ProfileValidationException failure = Assert.Throws<ProfileValidationException>(() => SshLoginEditor.Plan(Host(), null, new SshLoginInput { UserName = "root", JumpHost = new SshJumpHostInput(kind) }));

		ProfileProblem problem = Assert.ContainsSingle(failure.Problems);
		Assert.AreEqual("Endpoints[0].JumpHost", problem.Path);
		Assert.Contains(expected, problem.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void A_jump_host_reference_that_refers_to_nothing_is_not_kept_silently_and_choosing_replaces_it()
	{
		Guid hostId = Guid.NewGuid();
		SshEndpoint broken = Login(hostId, "broken") with { JumpHost = default(EndpointRef) };
		HostProfile host = Host(hostId, broken);

		ProfileValidationException failure = Assert.Throws<ProfileValidationException>(() => SshLoginEditor.Plan(host, broken.Id, SshLoginInput.From(broken)));
		Assert.EndsWith(".JumpHost", Assert.ContainsSingle(failure.Problems).Path, StringComparison.Ordinal);

		Assert.IsNull(SshLoginEditor.Plan(host, broken.Id, SshLoginInput.From(broken) with { JumpHost = SshJumpHostInput.None }).Login.JumpHost);
	}

	[TestMethod]
	[DataRow(SshAuthMethod.Agent)]
	[DataRow(SshAuthMethod.KeyboardInteractive)]
	public void A_method_is_kept_when_none_is_chosen(SshAuthMethod method)
	{
		Guid hostId = Guid.NewGuid();
		SshEndpoint login = Login(hostId, "main", method);

		SshLoginPlan plan = SshLoginEditor.Plan(Host(hostId, login), login.Id, SshLoginInput.From(login) with { Method = null, Port = 2200 });

		Assert.AreEqual(method, plan.Login.Authentication);
		Assert.IsNull(plan.Login.Password);
		Assert.IsNull(plan.Login.PrivateKeyPath);
		Assert.IsNull(plan.Login.KeyPassphrase);
		Assert.IsEmpty(plan.Writes);
	}

	[TestMethod]
	public void An_agent_login_keeps_the_file_that_names_its_key_and_stores_no_secret()
	{
		SshLoginPlan plan = SshLoginEditor.Plan(
			Host(),
			null,
			new SshLoginInput
			{
				UserName = "root",
				Method = SshAuthMethod.Agent,
				PrivateKeyPath = "  /keys/id_work.pub ",
				Password = new(true, Secret),
				KeyPassphrase = new(true, Secret),
			});

		Assert.AreEqual(SshAuthMethod.Agent, plan.Login.Authentication);
		Assert.AreEqual("/keys/id_work.pub", plan.Login.PrivateKeyPath, "the name of the file is trimmed like any other text");
		Assert.IsNull(plan.Login.Password, "the agent holds the secret, so no password is kept");
		Assert.IsNull(plan.Login.KeyPassphrase, "and no passphrase");
		Assert.IsEmpty(plan.Writes);
	}

	[TestMethod]
	public void An_agent_login_without_a_file_offers_every_key_of_the_agent()
	{
		SshLoginPlan plan = SshLoginEditor.Plan(Host(), null, new SshLoginInput { UserName = "root", Method = SshAuthMethod.Agent, PrivateKeyPath = "   " });

		Assert.IsNull(plan.Login.PrivateKeyPath);
	}

	[TestMethod]
	[DataRow(SshAuthMethod.Password)]
	[DataRow(SshAuthMethod.KeyboardInteractive)]
	public void Only_a_key_login_and_an_agent_login_keep_a_key_file(SshAuthMethod method)
	{
		SshLoginPlan plan = SshLoginEditor.Plan(Host(), null, new SshLoginInput { UserName = "root", Method = method, Password = new(false), PrivateKeyPath = "/keys/id.pub" });

		Assert.IsNull(plan.Login.PrivateKeyPath);
	}

	[TestMethod]
	[DataRow(SshAuthMethod.Password, true)]
	[DataRow(SshAuthMethod.PrivateKey, true)]
	[DataRow(SshAuthMethod.Agent, true)]
	[DataRow(SshAuthMethod.KeyboardInteractive, false)]
	public void The_questions_after_the_login_are_kept_for_a_password_a_key_and_an_agent_and_not_for_a_login_that_is_questions(SshAuthMethod method, bool kept)
	{
		SshLoginPlan plan = SshLoginEditor.Plan(
			Host(),
			null,
			new SshLoginInput { UserName = "root", Method = method, Password = new(false), PrivateKeyPath = method is SshAuthMethod.PrivateKey ? "/keys/id" : null, ThenQuestions = true });

		Assert.AreEqual(kept, plan.Login.ThenQuestions);
		Assert.IsEmpty(plan.Writes, "what the server asks afterwards is never stored");
	}

	[TestMethod]
	public void A_new_login_has_no_questions_after_it_unless_the_form_asked_for_them()
	{
		SshLoginPlan plan = SshLoginEditor.Plan(Host(), null, new SshLoginInput { UserName = "root", Method = SshAuthMethod.Password, Password = new(false) });

		Assert.IsFalse(plan.Login.ThenQuestions);
	}

	[TestMethod]
	public void The_form_starts_with_the_questions_after_the_login_and_saving_it_unchanged_keeps_them()
	{
		Guid hostId = Guid.NewGuid();
		SshEndpoint login = Login(hostId, "two-step", SshAuthMethod.Agent) with { ThenQuestions = true };
		SshEndpoint plain = Login(hostId, "one-step", SshAuthMethod.Agent);

		Assert.IsTrue(SshLoginInput.From(login).ThenQuestions);
		Assert.IsFalse(SshLoginInput.From(plain).ThenQuestions);

		HostProfile host = Host(hostId, login, plain);

		Assert.AreEqual(login, SshLoginEditor.Plan(host, login.Id, SshLoginInput.From(login)).Login);
		Assert.AreEqual(plain, SshLoginEditor.Plan(host, plain.Id, SshLoginInput.From(plain)).Login);
	}

	[TestMethod]
	public void A_login_that_changes_to_the_questions_of_the_server_forgets_the_questions_after_the_login()
	{
		Guid hostId = Guid.NewGuid();
		SshEndpoint login = Login(hostId, "main", SshAuthMethod.Agent) with { ThenQuestions = true };

		SshLoginPlan plan = SshLoginEditor.Plan(Host(hostId, login), login.Id, SshLoginInput.From(login) with { Method = SshAuthMethod.KeyboardInteractive });

		Assert.AreEqual(SshAuthMethod.KeyboardInteractive, plan.Login.Authentication);
		Assert.IsFalse(plan.Login.ThenQuestions, "a login that is questions has none to ask for after itself");
	}

	[TestMethod]
	public void A_method_that_is_chosen_replaces_the_one_the_login_had()
	{
		Guid hostId = Guid.NewGuid();
		SshEndpoint login = Login(hostId, "main", SshAuthMethod.Agent);

		SshLoginPlan plan = SshLoginEditor.Plan(Host(hostId, login), login.Id, SshLoginInput.From(login) with { Method = SshAuthMethod.Password });

		Assert.AreEqual(SshAuthMethod.Password, plan.Login.Authentication);
	}

	[TestMethod]
	public void The_address_of_the_login_is_written_in_canonical_form_and_an_empty_one_is_the_hosts()
	{
		Assert.AreEqual("server.example", SshLoginEditor.Plan(Host(), null, new SshLoginInput { Host = " SERVER.example " }).Login.Host);
		Assert.IsNull(SshLoginEditor.Plan(Host(), null, new SshLoginInput { Host = "   " }).Login.Host);
		Assert.IsNull(SshLoginEditor.Plan(Host(), null, new SshLoginInput { UserName = "  " }).Login.UserName);
	}

	// ---- Plan: secrets ----

	[TestMethod]
	public void A_password_that_is_typed_and_kept_is_queued_under_the_reference_of_the_login()
	{
		Guid hostId = Guid.NewGuid();

		SshLoginPlan plan = SshLoginEditor.Plan(Host(hostId), null, new SshLoginInput { UserName = "root", Password = new(true, Secret) });

		SecretRef expected = new(hostId, plan.Login.Id, SecretPurpose.Password);
		Assert.AreEqual(expected, plan.Login.Password);
		SecretWrite write = Assert.ContainsSingle(plan.Writes);
		Assert.AreEqual(expected, write.Reference);
		Assert.AreEqual(Secret, write.Secret);
		Assert.IsNull(plan.Login.KeyPassphrase);
	}

	[TestMethod]
	public void A_password_that_is_not_kept_leaves_no_reference_and_nothing_to_store_whatever_was_typed()
	{
		SshLoginPlan plan = SshLoginEditor.Plan(Host(), null, new SshLoginInput { UserName = "root", Password = new(false, Secret) });

		Assert.IsNull(plan.Login.Password);
		Assert.IsEmpty(plan.Writes);
	}

	[TestMethod]
	public void A_kept_password_that_nothing_was_typed_for_keeps_the_one_that_is_stored()
	{
		Guid hostId = Guid.NewGuid();
		SshEndpoint login = Login(hostId, "main", savedPassword: true);

		foreach (string? typed in new string?[] { null, string.Empty })
		{
			SshLoginPlan plan = SshLoginEditor.Plan(Host(hostId, login), login.Id, SshLoginInput.From(login) with { Password = new(true, typed) });

			Assert.AreEqual(login.Password, plan.Login.Password);
			Assert.IsEmpty(plan.Writes);
		}
	}

	[TestMethod]
	public void A_password_that_is_typed_for_a_login_that_has_one_is_queued_again_under_the_same_reference()
	{
		Guid hostId = Guid.NewGuid();
		SshEndpoint login = Login(hostId, "main", savedPassword: true);

		SshLoginPlan plan = SshLoginEditor.Plan(Host(hostId, login), login.Id, SshLoginInput.From(login) with { Password = new(true, Secret) });

		Assert.AreEqual(login.Password, plan.Login.Password);
		SecretWrite write = Assert.ContainsSingle(plan.Writes);
		Assert.AreEqual(login.Password, write.Reference);
		Assert.AreEqual(Secret, write.Secret);
	}

	[TestMethod]
	public void A_password_to_keep_has_to_be_typed_when_the_login_has_none()
	{
		ProfileValidationException failure = Assert.Throws<ProfileValidationException>(() => SshLoginEditor.Plan(Host(), null, new SshLoginInput { UserName = "root", Password = new(true) }));

		ProfileProblem problem = Assert.ContainsSingle(failure.Problems);
		Assert.AreEqual("Endpoints[0].Password", problem.Path);
		Assert.Contains("password", problem.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void A_passphrase_to_keep_has_to_be_typed_when_the_key_login_has_none()
	{
		ProfileValidationException failure = Assert.Throws<ProfileValidationException>(() => SshLoginEditor.Plan(
			Host(),
			null,
			new SshLoginInput { UserName = "root", Method = SshAuthMethod.PrivateKey, PrivateKeyPath = "/keys/id_ed25519", KeyPassphrase = new(true) }));

		ProfileProblem problem = Assert.ContainsSingle(failure.Problems);
		Assert.AreEqual("Endpoints[0].KeyPassphrase", problem.Path);
		Assert.Contains("passphrase", problem.Message, StringComparison.Ordinal);
		Assert.DoesNotContain("password", problem.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void A_password_to_keep_has_to_be_typed_when_the_stored_reference_is_not_the_logins_own()
	{
		// A reference that was copied from another login would have the login read that login's secret; it is not kept.
		Guid hostId = Guid.NewGuid();
		SshEndpoint login = Login(hostId, "main") with { Password = new SecretRef(hostId, Guid.NewGuid(), SecretPurpose.Password) };

		_ = Assert.Throws<ProfileValidationException>(() => SshLoginEditor.Plan(Host(hostId, login), login.Id, SshLoginInput.From(login) with { Password = new(true) }));
	}

	[TestMethod]
	public void A_secret_of_the_most_that_a_store_guarantees_is_accepted_and_a_longer_one_is_refused_without_being_repeated()
	{
		string longest = new('x', SecretLimits.GuaranteedLength);
		string tooLong = new('y', SecretLimits.GuaranteedLength + 1);

		SshLoginPlan plan = SshLoginEditor.Plan(Host(), null, new SshLoginInput { UserName = "root", Password = new(true, longest) });
		Assert.AreEqual(longest, Assert.ContainsSingle(plan.Writes).Secret);

		ProfileValidationException failure = Assert.Throws<ProfileValidationException>(() => SshLoginEditor.Plan(Host(), null, new SshLoginInput { UserName = "root", Password = new(true, tooLong) }));
		ProfileProblem problem = Assert.ContainsSingle(failure.Problems);
		Assert.AreEqual("Endpoints[0].Password", problem.Path);
		Assert.DoesNotContain("yyyy", problem.Message, StringComparison.Ordinal);
		Assert.DoesNotContain("yyyy", failure.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void A_secret_is_not_trimmed()
	{
		const string spaced = "  pass word \t";

		SshLoginPlan plan = SshLoginEditor.Plan(Host(), null, new SshLoginInput { UserName = "root", Password = new(true, spaced) });

		Assert.AreEqual(spaced, Assert.ContainsSingle(plan.Writes).Secret);
	}

	[TestMethod]
	public void A_key_login_keeps_the_key_file_and_queues_the_passphrase_that_was_typed()
	{
		Guid hostId = Guid.NewGuid();

		SshLoginPlan plan = SshLoginEditor.Plan(Host(hostId), null, new SshLoginInput
		{
			UserName = "root",
			Method = SshAuthMethod.PrivateKey,
			PrivateKeyPath = "  /keys/id_ed25519  ",
			KeyPassphrase = new(true, Secret),
			Password = new(true, "ignored"),
		});

		Assert.AreEqual("/keys/id_ed25519", plan.Login.PrivateKeyPath);
		Assert.IsNull(plan.Login.Password, "a password is not used by a key login");
		SecretRef expected = new(hostId, plan.Login.Id, SecretPurpose.KeyPassphrase);
		Assert.AreEqual(expected, plan.Login.KeyPassphrase);
		SecretWrite write = Assert.ContainsSingle(plan.Writes);
		Assert.AreEqual(expected, write.Reference);
		Assert.AreEqual(Secret, write.Secret);
	}

	[TestMethod]
	public void A_key_that_is_asked_the_passphrase_of_every_time_keeps_none()
	{
		SshLoginPlan plan = SshLoginEditor.Plan(Host(), null, new SshLoginInput
		{
			UserName = "root",
			Method = SshAuthMethod.PrivateKey,
			PrivateKeyPath = "/keys/id",
			KeyPassphrase = new(false, Secret),
		});

		Assert.IsNull(plan.Login.KeyPassphrase);
		Assert.IsEmpty(plan.Writes);
	}

	[TestMethod]
	public void A_login_that_changes_to_a_key_forgets_the_password_and_one_that_changes_to_a_password_forgets_the_key()
	{
		Guid hostId = Guid.NewGuid();
		SshEndpoint withPassword = Login(hostId, "a", savedPassword: true);
		SshEndpoint withKey = Login(hostId, "b", SshAuthMethod.PrivateKey, keyPath: "/keys/id", savedPassphrase: true);
		HostProfile host = Host(hostId, withPassword, withKey);

		SshLoginPlan toKey = SshLoginEditor.Plan(host, withPassword.Id, SshLoginInput.From(withPassword) with { Method = SshAuthMethod.PrivateKey, PrivateKeyPath = "/keys/new" });
		Assert.AreEqual(SshAuthMethod.PrivateKey, toKey.Login.Authentication);
		Assert.IsNull(toKey.Login.Password);
		Assert.AreEqual("/keys/new", toKey.Login.PrivateKeyPath);
		Assert.IsNull(toKey.Login.KeyPassphrase, "the passphrase was not asked to be kept");

		SshLoginPlan toPassword = SshLoginEditor.Plan(host, withKey.Id, SshLoginInput.From(withKey) with { Method = SshAuthMethod.Password, Password = new(true, Secret) });
		Assert.AreEqual(SshAuthMethod.Password, toPassword.Login.Authentication);
		Assert.IsNull(toPassword.Login.PrivateKeyPath);
		Assert.IsNull(toPassword.Login.KeyPassphrase);
		Assert.AreEqual(new SecretRef(hostId, withKey.Id, SecretPurpose.Password), toPassword.Login.Password);
	}

	[TestMethod]
	public void A_key_login_needs_a_key_file()
	{
		foreach (string? path in new string?[] { null, string.Empty, "   " })
		{
			ProfileValidationException failure = Assert.Throws<ProfileValidationException>(() => SshLoginEditor.Plan(Host(), null, new SshLoginInput { UserName = "root", Method = SshAuthMethod.PrivateKey, PrivateKeyPath = path }));

			Assert.AreEqual("Endpoints[0].PrivateKeyPath", Assert.ContainsSingle(failure.Problems).Path, path);
		}
	}

	[TestMethod]
	public void What_is_typed_is_not_shown_by_the_text_of_the_input_the_plan_or_the_secret_to_store()
	{
		SshLoginInput input = new() { UserName = "root", Password = new(true, Secret) };
		SshLoginPlan plan = SshLoginEditor.Plan(Host(), null, input);

		foreach (string text in new[] { input.ToString(), input.Password.ToString(), plan.ToString(), plan.Writes[0].ToString(), plan.Login.ToString() })
			Assert.DoesNotContain("horse", text, StringComparison.Ordinal);
	}

	// ---- Plan: refusals ----

	[TestMethod]
	public void A_login_that_the_host_does_not_have_cannot_be_changed_and_neither_can_an_endpoint_of_another_kind()
	{
		Guid hostId = Guid.NewGuid();
		RdpEndpoint desktop = new() { Id = Guid.NewGuid(), Name = "desktop", Port = 3389 };
		HostProfile host = Host(hostId, Login(hostId, "main"), desktop);

		_ = Assert.Throws<ArgumentException>(() => SshLoginEditor.Plan(host, Guid.NewGuid(), new SshLoginInput()));
		_ = Assert.Throws<ArgumentException>(() => SshLoginEditor.Plan(host, desktop.Id, new SshLoginInput()));
	}

	[TestMethod]
	public void Logins_of_one_host_have_to_have_different_names_and_a_login_does_not_collide_with_itself()
	{
		Guid hostId = Guid.NewGuid();
		SshEndpoint unnamed = Login(hostId, null);
		SshEndpoint named = Login(hostId, "Deploy");
		HostProfile host = Host(hostId, unnamed, named);

		ProfileValidationException twoUnnamed = Assert.Throws<ProfileValidationException>(() => SshLoginEditor.Plan(host, null, new SshLoginInput { UserName = "root" }));
		Assert.EndsWith(".Name", Assert.ContainsSingle(twoUnnamed.Problems).Path, StringComparison.Ordinal);

		_ = Assert.Throws<ProfileValidationException>(() => SshLoginEditor.Plan(host, null, new SshLoginInput { Name = "DEPLOY", UserName = "root" }));

		_ = SshLoginEditor.Plan(host, null, new SshLoginInput { Name = "Other", UserName = "root" });
		_ = SshLoginEditor.Plan(host, named.Id, SshLoginInput.From(named) with { Port = 2200 });
	}

	[TestMethod]
	[DataRow(0)]
	[DataRow(-1)]
	[DataRow(65536)]
	public void A_port_that_is_not_one_is_refused_once(int port)
	{
		ProfileValidationException failure = Assert.Throws<ProfileValidationException>(() => SshLoginEditor.Plan(Host(), null, new SshLoginInput { UserName = "root", Port = port }));

		Assert.AreEqual("Endpoints[0].Port", Assert.ContainsSingle(failure.Problems).Path);
	}

	[TestMethod]
	[DataRow("not a host!")]
	[DataRow("a..b")]
	[DataRow("host/name")]
	public void An_address_that_is_not_a_host_is_refused_once(string address)
	{
		ProfileValidationException failure = Assert.Throws<ProfileValidationException>(() => SshLoginEditor.Plan(Host(), null, new SshLoginInput { UserName = "root", Host = address }));

		Assert.AreEqual("Endpoints[0].Host", Assert.ContainsSingle(failure.Problems).Path);
	}

	[TestMethod]
	[DataRow("a/b")]
	[DataRow("a:b")]
	[DataRow("a\tb")]
	public void An_account_that_an_sftp_address_cannot_carry_is_refused(string user)
	{
		ProfileValidationException failure = Assert.Throws<ProfileValidationException>(() => SshLoginEditor.Plan(Host(), null, new SshLoginInput { UserName = user }));

		Assert.AreEqual("Endpoints[0].UserName", Assert.ContainsSingle(failure.Problems).Path);
	}

	[TestMethod]
	[DataRow("DOMAIN\\user")]
	[DataRow("user@domain")]
	[DataRow("ünïcode")]
	public void Accounts_that_an_sftp_address_can_carry_are_accepted(string user)
		=> Assert.AreEqual(user, SshLoginEditor.Plan(Host(), null, new SshLoginInput { UserName = user }).Login.UserName);

	[TestMethod]
	[DataRow("var/www")]
	[DataRow("~")]
	[DataRow("./x")]
	[DataRow("/a\nb")]
	public void A_folder_that_is_not_an_absolute_path_is_refused(string folder)
	{
		ProfileValidationException failure = Assert.Throws<ProfileValidationException>(() => SshLoginEditor.Plan(Host(), null, new SshLoginInput { UserName = "root", DefaultRemoteFolder = folder }));

		Assert.AreEqual("Endpoints[0].DefaultRemoteFolder", Assert.ContainsSingle(failure.Problems).Path);
	}

	[TestMethod]
	[DataRow("/", "/")]
	[DataRow("/srv/app", "/srv/app")]
	[DataRow("/srv//app/", "/srv/app")]
	[DataRow("  /srv/app  ", "/srv/app")]
	[DataRow("/srv/./app", "/srv/app")]
	[DataRow("/srv/app/../other", "/srv/app/../other")]
	[DataRow("   ", null)]
	[DataRow("", null)]
	[DataRow(null, null)]
	public void A_folder_is_stored_the_way_an_sftp_address_writes_it(string? typed, string? stored)
		=> Assert.AreEqual(stored, SshLoginEditor.Plan(Host(), null, new SshLoginInput { UserName = "root", DefaultRemoteFolder = typed }).Login.DefaultRemoteFolder);

	[TestMethod]
	public void Everything_that_is_wrong_is_reported_at_once()
	{
		Guid hostId = Guid.NewGuid();
		HostProfile host = Host(hostId, Login(hostId, null));

		ProfileValidationException failure = Assert.Throws<ProfileValidationException>(() => SshLoginEditor.Plan(host, null, new SshLoginInput
		{
			Port = 0,
			UserName = "a/b",
			Password = new(true),
			DefaultRemoteFolder = "relative",
			JumpHost = new SshJumpHostInput(SshJumpHostKind.Login),
		}));

		string[] paths = [.. failure.Problems.Select(problem => problem.Path).Order(StringComparer.Ordinal)];
		CollectionAssert.AreEqual(
			new[] { "Endpoints[1].DefaultRemoteFolder", "Endpoints[1].JumpHost", "Endpoints[1].Name", "Endpoints[1].Password", "Endpoints[1].Port", "Endpoints[1].UserName" },
			paths);
	}

	// ---- Save ----

	[TestMethod]
	public async Task A_new_login_is_saved_with_its_secret_and_the_secret_is_not_in_the_profile_file()
	{
		using Fixture fx = new();
		HostProfile host = await fx.AddHostAsync();

		SshLoginSaved saved = await SshLoginEditor.SaveAsync(fx.Store, fx.Secrets, host, null, new SshLoginInput { UserName = "root", Password = new(true, Secret) }, cancellationToken: Token);

		Assert.AreEqual(host.Version + 1, saved.Profile.Version);
		SshEndpoint stored = Assert.IsInstanceOfType<SshEndpoint>(Assert.ContainsSingle((await fx.Store.LoadAsync(Token)).Profiles.Single().Endpoints));
		Assert.AreEqual(saved.Login.Id, stored.Id);
		Assert.AreEqual(saved.Login, stored);
		Assert.AreEqual(new SecretRef(host.Id, stored.Id, SecretPurpose.Password), stored.Password);
		Assert.AreEqual(Secret, await fx.Secrets.GetAsync(stored.Password!.Value, Token));
		Assert.AreEqual(1, fx.Secrets.Count);

		string file = await File.ReadAllTextAsync(fx.ProfilePath, Token);
		Assert.DoesNotContain("horse", file, StringComparison.Ordinal);
		Assert.Contains(stored.Password!.Value.Key, file, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task A_new_login_that_asks_for_everything_stores_no_secret()
	{
		using Fixture fx = new();
		HostProfile host = await fx.AddHostAsync();

		_ = await SshLoginEditor.SaveAsync(fx.Store, fx.Secrets, host, null, new SshLoginInput { UserName = "root" }, cancellationToken: Token);

		Assert.AreEqual(0, fx.Secrets.Count);
		Assert.IsEmpty(fx.Secrets.Operations);
	}

	[TestMethod]
	public async Task A_login_that_is_changed_replaces_its_secret_under_the_same_reference()
	{
		using Fixture fx = new();
		(HostProfile host, SshEndpoint login) = await fx.AddHostWithLoginAsync(savedPassword: "old");

		SshLoginSaved saved = await SshLoginEditor.SaveAsync(fx.Store, fx.Secrets, host, login.Id, SshLoginInput.From(login) with { Password = new(true, "new") }, cancellationToken: Token);

		Assert.AreEqual("new", await fx.Secrets.GetAsync(login.Password!.Value, Token));
		Assert.AreEqual(1, fx.Secrets.Count);
		Assert.AreEqual(login.Id, saved.Login.Id);
	}

	[TestMethod]
	public async Task A_login_that_keeps_its_secret_without_a_new_one_leaves_it_alone()
	{
		using Fixture fx = new();
		(HostProfile host, SshEndpoint login) = await fx.AddHostWithLoginAsync(savedPassword: "old");

		_ = await SshLoginEditor.SaveAsync(fx.Store, fx.Secrets, host, login.Id, SshLoginInput.From(login) with { Port = 2200 }, cancellationToken: Token);

		Assert.IsEmpty(fx.Secrets.Operations, "the secret store was not asked for anything");
		Assert.AreEqual("old", await fx.Secrets.GetAsync(login.Password!.Value, Token));
	}

	[TestMethod]
	public async Task A_login_that_is_asked_for_every_time_from_now_on_has_its_secret_deleted()
	{
		using Fixture fx = new();
		(HostProfile host, SshEndpoint login) = await fx.AddHostWithLoginAsync(savedPassword: "old");

		SshLoginSaved saved = await SshLoginEditor.SaveAsync(fx.Store, fx.Secrets, host, login.Id, SshLoginInput.From(login) with { Password = new(false) }, cancellationToken: Token);

		Assert.IsNull(saved.Login.Password);
		Assert.AreEqual(0, fx.Secrets.Count);
		Assert.IsNull(await fx.Secrets.GetAsync(new SecretRef(host.Id, login.Id, SecretPurpose.Password), Token));
	}

	[TestMethod]
	public async Task A_login_that_changes_its_method_has_the_secret_of_the_old_one_deleted()
	{
		using Fixture fx = new();
		(HostProfile host, SshEndpoint login) = await fx.AddHostWithLoginAsync(savedPassword: "old");

		SshLoginSaved saved = await SshLoginEditor.SaveAsync(
			fx.Store,
			fx.Secrets,
			host,
			login.Id,
			SshLoginInput.From(login) with { Method = SshAuthMethod.PrivateKey, PrivateKeyPath = "/keys/id", KeyPassphrase = new(true, "phrase") },
			cancellationToken: Token);

		Assert.IsNull(saved.Login.Password);
		Assert.AreEqual(1, fx.Secrets.Count);
		Assert.AreEqual("phrase", await fx.Secrets.GetAsync(new SecretRef(host.Id, login.Id, SecretPurpose.KeyPassphrase), Token));
		Assert.IsNull(await fx.Secrets.GetAsync(new SecretRef(host.Id, login.Id, SecretPurpose.Password), Token));
	}

	[TestMethod]
	public async Task A_login_that_is_removed_has_its_secrets_deleted_and_the_others_keep_theirs()
	{
		using Fixture fx = new();
		(HostProfile host, SshEndpoint first) = await fx.AddHostWithLoginAsync(savedPassword: "first");
		SshLoginSaved second = await SshLoginEditor.SaveAsync(
			fx.Store,
			fx.Secrets,
			(await fx.Store.LoadAsync(Token)).Profiles.Single(),
			null,
			new SshLoginInput { Name = "second", UserName = "root", Password = new(true, "second") },
			cancellationToken: Token);
		Assert.AreEqual(2, fx.Secrets.Count);

		HostProfile after = await SshLoginEditor.RemoveAsync(fx.Store, second.Profile, first.Id, Token);

		SshEndpoint remaining = Assert.IsInstanceOfType<SshEndpoint>(Assert.ContainsSingle(after.Endpoints));
		Assert.AreEqual(second.Login.Id, remaining.Id);
		Assert.AreEqual(1, fx.Secrets.Count);
		Assert.AreEqual("second", await fx.Secrets.GetAsync(remaining.Password!.Value, Token));
		Assert.IsNull(await fx.Secrets.GetAsync(first.Password!.Value, Token));
		Assert.AreEqual(host.Id, after.Id);
	}

	[TestMethod]
	public async Task A_login_that_the_host_does_not_have_cannot_be_removed()
	{
		using Fixture fx = new();
		HostProfile host = await fx.AddHostAsync();

		_ = await Assert.ThrowsAsync<ArgumentException>(async () => await SshLoginEditor.RemoveAsync(fx.Store, host, Guid.NewGuid(), Token));
	}

	[TestMethod]
	public async Task The_login_that_is_removed_is_the_one_that_was_asked_for_wherever_it_is_in_the_list()
	{
		using Fixture fx = new();
		(HostProfile host, SshEndpoint first) = await fx.AddHostWithLoginAsync();
		SshLoginSaved second = await SshLoginEditor.SaveAsync(fx.Store, fx.Secrets, host, null, new SshLoginInput { Name = "second", UserName = "root" }, cancellationToken: Token);
		SshLoginSaved third = await SshLoginEditor.SaveAsync(fx.Store, fx.Secrets, second.Profile, null, new SshLoginInput { Name = "third", UserName = "root" }, cancellationToken: Token);

		HostProfile withoutSecond = await SshLoginEditor.RemoveAsync(fx.Store, third.Profile, second.Login.Id, Token);

		CollectionAssert.AreEqual(new[] { first.Id, third.Login.Id }, withoutSecond.Endpoints.Select(endpoint => endpoint.Id).ToArray());

		HostProfile withoutThird = await SshLoginEditor.RemoveAsync(fx.Store, withoutSecond, third.Login.Id, Token);

		CollectionAssert.AreEqual(new[] { first.Id }, withoutThird.Endpoints.Select(endpoint => endpoint.Id).ToArray());
	}

	[TestMethod]
	public async Task A_login_that_goes_through_a_login_of_another_host_is_saved_with_the_reference()
	{
		using Fixture fx = new();
		(HostProfile bastion, SshEndpoint bastionLogin, HostProfile target) = await AddBastionAndTargetAsync(fx);
		EndpointRef through = new(bastion.Id, bastionLogin.Id);

		SshLoginSaved saved = await SshLoginEditor.SaveAsync(fx.Store, fx.Secrets, target, null, new SshLoginInput { UserName = "root", JumpHost = SshJumpHostInput.Through(through) }, cancellationToken: Token);

		Assert.AreEqual(through, saved.Login.JumpHost);
		HostProfile stored = (await fx.Store.LoadAsync(Token)).Profiles.Single(profile => profile.Id == target.Id);
		Assert.AreEqual(through, Assert.IsInstanceOfType<SshEndpoint>(Assert.ContainsSingle(stored.Endpoints)).JumpHost);

		SshLoginSaved direct = await SshLoginEditor.SaveAsync(fx.Store, fx.Secrets, saved.Profile, saved.Login.Id, SshLoginInput.From(saved.Login) with { JumpHost = SshJumpHostInput.None }, cancellationToken: Token);

		Assert.IsNull(direct.Login.JumpHost);
	}

	[TestMethod]
	public async Task A_login_that_goes_through_nothing_that_is_saved_is_refused_by_the_store_and_nothing_changes()
	{
		using Fixture fx = new();
		(HostProfile bastion, SshEndpoint bastionLogin, HostProfile target) = await AddBastionAndTargetAsync(fx);
		byte[] before = await File.ReadAllBytesAsync(fx.ProfilePath, Token);

		foreach (EndpointRef missing in new[]
		{
			new EndpointRef(Guid.NewGuid(), Guid.NewGuid()),
			new EndpointRef(bastion.Id, Guid.NewGuid()),
		})
		{
			ProfileValidationException failure = await Assert.ThrowsAsync<ProfileValidationException>(async () => await SshLoginEditor.SaveAsync(
				fx.Store,
				fx.Secrets,
				target,
				null,
				new SshLoginInput { UserName = "root", Password = new(true, Secret), JumpHost = SshJumpHostInput.Through(missing) },
				cancellationToken: Token));

			Assert.EndsWith(".JumpHost", Assert.ContainsSingle(failure.Problems).Path, StringComparison.Ordinal);
		}

		CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(fx.ProfilePath, Token), "the file is as it was");
		Assert.AreEqual(0, fx.Secrets.Count, "and no secret was left behind");
		Assert.AreEqual(bastionLogin.Id, Assert.IsInstanceOfType<SshEndpoint>(Assert.ContainsSingle((await fx.Store.LoadAsync(Token)).Profiles.Single(profile => profile.Id == bastion.Id).Endpoints)).Id);
	}

	[TestMethod]
	public async Task A_login_that_would_go_through_itself_or_make_a_cycle_is_refused_by_the_store_and_nothing_changes()
	{
		using Fixture fx = new();
		(HostProfile bastion, SshEndpoint bastionLogin, HostProfile target) = await AddBastionAndTargetAsync(fx);
		byte[] before = await File.ReadAllBytesAsync(fx.ProfilePath, Token);

		ProfileValidationException itself = await Assert.ThrowsAsync<ProfileValidationException>(async () => await SshLoginEditor.SaveAsync(
			fx.Store,
			fx.Secrets,
			bastion,
			bastionLogin.Id,
			SshLoginInput.From(bastionLogin) with { JumpHost = SshJumpHostInput.Through(new EndpointRef(bastion.Id, bastionLogin.Id)) },
			cancellationToken: Token));
		ProfileProblem own = Assert.ContainsSingle(itself.Problems);
		Assert.EndsWith(".JumpHost", own.Path, StringComparison.Ordinal);
		Assert.Contains("its own jump host", own.Message, StringComparison.Ordinal);
		CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(fx.ProfilePath, Token), "the file is as it was");

		// The target goes through the bastion; the bastion may not go through the target.
		SshLoginSaved through = await SshLoginEditor.SaveAsync(fx.Store, fx.Secrets, target, null, new SshLoginInput { UserName = "root", JumpHost = SshJumpHostInput.Through(new EndpointRef(bastion.Id, bastionLogin.Id)) }, cancellationToken: Token);
		before = await File.ReadAllBytesAsync(fx.ProfilePath, Token);

		ProfileValidationException cycle = await Assert.ThrowsAsync<ProfileValidationException>(async () => await SshLoginEditor.SaveAsync(
			fx.Store,
			fx.Secrets,
			bastion,
			bastionLogin.Id,
			SshLoginInput.From(bastionLogin) with { JumpHost = SshJumpHostInput.Through(new EndpointRef(target.Id, through.Login.Id)) },
			cancellationToken: Token));
		Assert.IsTrue(cycle.Problems.All(problem => problem.Path.EndsWith(".JumpHost", StringComparison.Ordinal)));
		Assert.IsTrue(cycle.Problems.Any(problem => problem.Message.Contains("cycle", StringComparison.Ordinal)), "the problem says why");
		CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(fx.ProfilePath, Token), "the file is as it was");
	}

	// ---- Save: a save that fails changes nothing ----

	[TestMethod]
	public async Task Entries_that_are_not_acceptable_touch_no_secret_at_all()
	{
		using Fixture fx = new();
		HostProfile host = await fx.AddHostAsync();

		_ = await Assert.ThrowsAsync<ProfileValidationException>(async () => await SshLoginEditor.SaveAsync(
			fx.Store,
			fx.Secrets,
			host,
			null,
			new SshLoginInput { UserName = "root", Port = 0, Password = new(true, Secret) },
			cancellationToken: Token));

		Assert.IsEmpty(fx.Secrets.Operations, "not even a read");
		Assert.AreEqual(0, fx.Secrets.Count);
		Assert.AreEqual(host.Version, (await fx.Store.LoadAsync(Token)).Profiles.Single().Version);
	}

	[TestMethod]
	public async Task A_host_that_was_changed_in_the_meantime_refuses_the_save_and_a_new_secret_is_taken_back()
	{
		using Fixture fx = new();
		HostProfile host = await fx.AddHostAsync();
		_ = await fx.Store.UpdateAsync(host with { Notes = "changed elsewhere" }, Token);

		_ = await Assert.ThrowsAsync<ProfileConflictException>(async () => await SshLoginEditor.SaveAsync(
			fx.Store,
			fx.Secrets,
			host,
			null,
			new SshLoginInput { UserName = "root", Password = new(true, Secret) },
			cancellationToken: Token));

		Assert.AreEqual(0, fx.Secrets.Count, "the secret that was stored for the refused login is gone");
		Assert.IsEmpty(Assert.ContainsSingle((await fx.Store.LoadAsync(Token)).Profiles).Endpoints);
	}

	[TestMethod]
	public async Task A_host_that_was_changed_in_the_meantime_refuses_the_save_and_a_replaced_secret_is_put_back()
	{
		using Fixture fx = new();
		(HostProfile host, SshEndpoint login) = await fx.AddHostWithLoginAsync(savedPassword: "old");
		_ = await fx.Store.UpdateAsync(host with { Notes = "changed elsewhere" }, Token);

		_ = await Assert.ThrowsAsync<ProfileConflictException>(async () => await SshLoginEditor.SaveAsync(
			fx.Store,
			fx.Secrets,
			host,
			login.Id,
			SshLoginInput.From(login) with { Password = new(true, "new") },
			cancellationToken: Token));

		Assert.AreEqual("old", await fx.Secrets.GetAsync(login.Password!.Value, Token));
		Assert.AreEqual(1, fx.Secrets.Count);
	}

	[TestMethod]
	public async Task A_secret_that_cannot_be_stored_stops_the_save_and_leaves_the_host_and_the_old_secret_as_they_were()
	{
		using Fixture fx = new();
		(HostProfile host, SshEndpoint login) = await fx.AddHostWithLoginAsync(savedPassword: "old");
		fx.Secrets.Fault = (operation, _) => operation == "set" ? new SecretStoreException(SecretStoreFailure.Unavailable, "The vault is locked.") : null;

		SecretStoreException failure = await Assert.ThrowsAsync<SecretStoreException>(async () => await SshLoginEditor.SaveAsync(
			fx.Store,
			fx.Secrets,
			host,
			login.Id,
			SshLoginInput.From(login) with { Password = new(true, "new"), Port = 2200 },
			cancellationToken: Token));

		Assert.AreEqual(SecretStoreFailure.Unavailable, failure.Failure);
		fx.Secrets.Fault = null;
		Assert.AreEqual("old", await fx.Secrets.GetAsync(login.Password!.Value, Token), "put back the value it had, not deleted");
		Assert.AreEqual(1, fx.Secrets.Count);
		SshEndpoint stored = Assert.IsInstanceOfType<SshEndpoint>(Assert.ContainsSingle(Assert.ContainsSingle((await fx.Store.LoadAsync(Token)).Profiles).Endpoints));
		Assert.AreEqual(login.Port, stored.Port, "the host was not written");
	}

	[TestMethod]
	public async Task A_secret_that_fails_half_way_is_put_back_as_well()
	{
		using Fixture fx = new();
		(HostProfile host, SshEndpoint login) = await fx.AddHostWithLoginAsync(savedPassword: "old");

		// The store has written the new value when it reports the failure.
		fx.Secrets.After = (operation, _) =>
		{
			if (operation == "set")
				throw new SecretStoreException(SecretStoreFailure.Failed, "The store failed after it wrote.");
		};

		_ = await Assert.ThrowsAsync<SecretStoreException>(async () => await SshLoginEditor.SaveAsync(
			fx.Store,
			fx.Secrets,
			host,
			login.Id,
			SshLoginInput.From(login) with { Password = new(true, "new") },
			cancellationToken: Token));

		fx.Secrets.After = null;
		Assert.AreEqual("old", await fx.Secrets.GetAsync(login.Password!.Value, Token));
	}

	[TestMethod]
	public async Task Of_several_secrets_the_ones_that_were_stored_before_a_failure_are_taken_back_in_reverse()
	{
		using Fixture fx = new();
		(HostProfile host, SshEndpoint login) = await fx.AddHostWithLoginAsync(SshAuthMethod.PrivateKey, savedPassphrase: "old phrase");
		SecretRef password = new(host.Id, login.Id, SecretPurpose.Password);
		SecretRef passphrase = login.KeyPassphrase!.Value;
		await fx.Secrets.SeedAsync(password, "old password");

		// The editor plans one secret at most (a method uses either a password or a passphrase), so the plan is made by hand.
		SshLoginPlan plan = new(host, login, [new SecretWrite(password, "new password"), new SecretWrite(passphrase, "new phrase")]);
		fx.Secrets.Fault = (operation, reference) => operation == "set" && reference.Purpose == SecretPurpose.KeyPassphrase
			? new SecretStoreException(SecretStoreFailure.Failed, "The store failed.")
			: null;

		_ = await Assert.ThrowsAsync<SecretStoreException>(async () => await SshLoginEditor.CommitAsync(fx.Store, fx.Secrets, plan, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, Token));

		fx.Secrets.Fault = null;
		Assert.AreEqual("old password", await fx.Secrets.GetAsync(password, Token), "the first secret is back to what it was");
		Assert.AreEqual("old phrase", await fx.Secrets.GetAsync(passphrase, Token), "the failing one was not changed and is put back as it is");
		Assert.AreEqual(2, fx.Secrets.Count);
		Assert.AreEqual(host.Version, (await fx.Store.LoadAsync(Token)).Profiles.Single().Version);
	}

	[TestMethod]
	public async Task A_first_secret_that_did_not_exist_before_is_deleted_when_the_second_fails()
	{
		using Fixture fx = new();
		(HostProfile host, SshEndpoint login) = await fx.AddHostWithLoginAsync(SshAuthMethod.PrivateKey, savedPassphrase: "old phrase");
		SecretRef password = new(host.Id, login.Id, SecretPurpose.Password);
		SshLoginPlan plan = new(host, login, [new SecretWrite(password, "new password"), new SecretWrite(login.KeyPassphrase!.Value, "new phrase")]);
		fx.Secrets.Fault = (operation, reference) => operation == "set" && reference.Purpose == SecretPurpose.KeyPassphrase
			? new SecretStoreException(SecretStoreFailure.Failed, "The store failed.")
			: null;

		_ = await Assert.ThrowsAsync<SecretStoreException>(async () => await SshLoginEditor.CommitAsync(fx.Store, fx.Secrets, plan, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, Token));

		fx.Secrets.Fault = null;
		Assert.IsNull(await fx.Secrets.GetAsync(password, Token));
		Assert.AreEqual(1, fx.Secrets.Count);
	}

	[TestMethod]
	public async Task A_secret_that_a_plan_writes_twice_goes_back_to_what_was_there_before_the_first_write()
	{
		using Fixture fx = new();
		(HostProfile host, SshEndpoint login) = await fx.AddHostWithLoginAsync(savedPassword: "original");
		SecretRef password = login.Password!.Value;
		SecretRef passphrase = new(host.Id, login.Id, SecretPurpose.KeyPassphrase);

		// The editor never plans this, but the way back has to be right for any plan: what was written last is undone first.
		SshLoginPlan plan = new(host, login, [new SecretWrite(password, "first"), new SecretWrite(password, "second"), new SecretWrite(passphrase, "third")]);
		fx.Secrets.Fault = (operation, reference) => operation == "set" && reference.Purpose == SecretPurpose.KeyPassphrase
			? new SecretStoreException(SecretStoreFailure.Failed, "The store failed.")
			: null;

		_ = await Assert.ThrowsAsync<SecretStoreException>(async () => await SshLoginEditor.CommitAsync(fx.Store, fx.Secrets, plan, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, Token));

		fx.Secrets.Fault = null;
		Assert.AreEqual("original", await fx.Secrets.GetAsync(password, Token));
		Assert.IsNull(await fx.Secrets.GetAsync(passphrase, Token));
	}

	[TestMethod]
	public async Task A_failure_to_take_a_secret_back_is_logged_without_the_secret_and_does_not_hide_the_failure()
	{
		using Fixture fx = new();
		HostProfile host = await fx.AddHostAsync();
		_ = await fx.Store.UpdateAsync(host with { Notes = "changed elsewhere" }, Token);
		fx.Secrets.Fault = (operation, _) => operation == "delete" ? new IOException("The vault cannot delete.") : null;
		CapturingLogger logger = new();

		_ = await Assert.ThrowsAsync<ProfileConflictException>(async () => await SshLoginEditor.SaveAsync(
			fx.Store,
			fx.Secrets,
			host,
			null,
			new SshLoginInput { UserName = "root", Password = new(true, Secret) },
			logger,
			Token));

		string log = logger.All;
		Assert.Contains("could not be put back", log, StringComparison.Ordinal);
		Assert.Contains("Password", log, StringComparison.Ordinal);
		Assert.Contains(nameof(IOException), log, StringComparison.Ordinal);
		Assert.DoesNotContain("horse", log, StringComparison.Ordinal);
		Assert.DoesNotContain(host.Id.ToString("N"), log, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task A_stored_secret_that_cannot_be_read_does_not_stop_it_from_being_replaced()
	{
		using Fixture fx = new();
		(HostProfile host, SshEndpoint login) = await fx.AddHostWithLoginAsync(savedPassword: "damaged");
		fx.Secrets.Fault = (operation, _) => operation == "get" ? new SecretStoreException(SecretStoreFailure.InvalidData, "The stored value is damaged.") : null;

		_ = await SshLoginEditor.SaveAsync(fx.Store, fx.Secrets, host, login.Id, SshLoginInput.From(login) with { Password = new(true, "new") }, cancellationToken: Token);

		fx.Secrets.Fault = null;
		Assert.AreEqual("new", await fx.Secrets.GetAsync(login.Password!.Value, Token));
	}

	[TestMethod]
	public async Task A_replacement_of_a_damaged_secret_that_is_not_saved_leaves_no_secret_behind()
	{
		using Fixture fx = new();
		(HostProfile host, SshEndpoint login) = await fx.AddHostWithLoginAsync(savedPassword: "damaged");
		_ = await fx.Store.UpdateAsync(host with { Notes = "changed elsewhere" }, Token);
		fx.Secrets.Fault = (operation, _) => operation == "get" ? new SecretStoreException(SecretStoreFailure.InvalidData, "The stored value is damaged.") : null;

		_ = await Assert.ThrowsAsync<ProfileConflictException>(async () => await SshLoginEditor.SaveAsync(
			fx.Store,
			fx.Secrets,
			host,
			login.Id,
			SshLoginInput.From(login) with { Password = new(true, "new") },
			cancellationToken: Token));

		fx.Secrets.Fault = null;
		Assert.IsNull(await fx.Secrets.GetAsync(login.Password!.Value, Token), "what cannot be put back is removed, so the damaged value does not stay either");
	}

	[TestMethod]
	[DataRow(SecretStoreFailure.Unavailable)]
	[DataRow(SecretStoreFailure.AccessDenied)]
	[DataRow(SecretStoreFailure.Failed)]
	public async Task A_secret_store_that_cannot_be_read_stops_the_save_before_anything_is_written(SecretStoreFailure kind)
	{
		using Fixture fx = new();
		HostProfile host = await fx.AddHostAsync();
		fx.Secrets.Fault = (operation, _) => operation == "get" ? new SecretStoreException(kind, "No.") : null;

		SecretStoreException failure = await Assert.ThrowsAsync<SecretStoreException>(async () => await SshLoginEditor.SaveAsync(
			fx.Store,
			fx.Secrets,
			host,
			null,
			new SshLoginInput { UserName = "root", Password = new(true, Secret) },
			cancellationToken: Token));

		Assert.AreEqual(kind, failure.Failure);
		fx.Secrets.Fault = null;
		Assert.AreEqual(0, fx.Secrets.Count);
		Assert.IsEmpty(Assert.ContainsSingle((await fx.Store.LoadAsync(Token)).Profiles).Endpoints);
	}

	[TestMethod]
	public async Task A_save_that_is_canceled_after_the_secret_was_stored_takes_the_secret_back_all_the_same()
	{
		using Fixture fx = new();
		HostProfile host = await fx.AddHostAsync();
		using CancellationTokenSource canceled = new();
		fx.Secrets.After = (operation, _) =>
		{
			if (operation == "set")
				canceled.Cancel();
		};

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await SshLoginEditor.SaveAsync(
			fx.Store,
			fx.Secrets,
			host,
			null,
			new SshLoginInput { UserName = "root", Password = new(true, Secret) },
			cancellationToken: canceled.Token));

		Assert.AreEqual(0, fx.Secrets.Count);
		Assert.IsEmpty(Assert.ContainsSingle((await fx.Store.LoadAsync(Token)).Profiles).Endpoints);
	}

	// ---- Logins as a list ----

	[TestMethod]
	public void The_logins_of_a_host_are_its_ssh_endpoints_in_order()
	{
		Guid hostId = Guid.NewGuid();
		SshEndpoint first = Login(hostId, "first");
		SshEndpoint second = Login(hostId, "second");
		HostProfile host = Host(hostId, first, new RdpEndpoint { Id = Guid.NewGuid(), Name = "desktop", Port = 3389 }, second);

		CollectionAssert.AreEqual(new[] { first, second }, SshLogins.Of(host).ToArray());
		Assert.IsEmpty(SshLogins.Of(Host()));
		Assert.IsEmpty(SshLogins.Of(Host() with { Endpoints = default }));
	}

	[TestMethod]
	public void A_login_is_shown_as_account_at_server_with_an_unusual_port()
	{
		HostProfile host = Host();
		SshEndpoint plain = new() { Id = Guid.NewGuid(), UserName = "root" };

		Assert.AreEqual("root@server.example", SshLogins.Address(host, plain));
		Assert.AreEqual("root@server.example:2222", SshLogins.Address(host, plain with { Port = 2222 }));
		Assert.AreEqual("server.example", SshLogins.Address(host, plain with { UserName = null }));
		Assert.AreEqual("server.example", SshLogins.Address(host, plain with { UserName = "  " }));
		Assert.AreEqual("root@server.example", SshLogins.Address(host, plain with { UserName = " root " }));
		Assert.AreEqual("root@other.example", SshLogins.Address(host, plain with { Host = "other.example" }));
		Assert.AreEqual("root@[::1]:2222", SshLogins.Address(host, plain with { Host = "::1", Port = 2222 }));
		Assert.AreEqual("root@[::1]", SshLogins.Address(host, plain with { Host = "::1" }));
	}

	[TestMethod]
	public void A_login_with_a_name_is_shown_with_its_name_first()
	{
		HostProfile host = Host();
		SshEndpoint login = new() { Id = Guid.NewGuid(), UserName = "root", Name = "  Deploy " };

		Assert.AreEqual("Deploy (root@server.example)", SshLogins.Label(host, login));
		Assert.AreEqual("root@server.example", SshLogins.Label(host, login with { Name = null }));
		Assert.AreEqual("root@server.example", SshLogins.Label(host, login with { Name = "   " }));
	}

	[TestMethod]
	[DataRow(SshAuthMethod.Password, "")]
	[DataRow(SshAuthMethod.PrivateKey, "/keys/id")]
	[DataRow(SshAuthMethod.Agent, "")]
	[DataRow(SshAuthMethod.Agent, "/keys/id.pub")]
	[DataRow(SshAuthMethod.KeyboardInteractive, "")]
	public async Task A_login_of_every_method_is_tried_and_fails_only_for_what_is_not_there(SshAuthMethod method, string keyPath)
	{
		// The connection to a port that nobody listens on fails (an agent that is not there is found missing first), and for no reason that has to do with the method of the login.
		using System.Net.Sockets.TcpListener closed = new(System.Net.IPAddress.Loopback, 0);
		closed.Start();
		int port = ((System.Net.IPEndPoint)closed.LocalEndpoint).Port;
		closed.Stop();

		Guid hostId = Guid.NewGuid();
		SshEndpoint login = new()
		{
			Id = Guid.NewGuid(),
			Host = "127.0.0.1",
			Port = port,
			UserName = "u",
			Authentication = method,
			PrivateKeyPath = keyPath.Length == 0 ? null : keyPath,
		};
		HostProfile host = new() { Id = hostId, Name = "n", Address = "127.0.0.1", Endpoints = [login] };
		Harness harness = new();

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(host, login, cancellationToken: Token));

		Assert.IsTrue(failure.Reason is RemoteConnectionFailure.ConnectionFailed or RemoteConnectionFailure.AgentUnavailable, $"{method} login failed with {failure.Reason}: nobody listens, or there is no agent to ask");
	}

	[TestMethod]
	public void The_hosts_that_go_through_a_login_are_those_with_a_jump_host_a_database_tunnel_or_a_tunnel_that_names_it()
	{
		Guid bastionId = Guid.NewGuid();
		SshEndpoint bastionLogin = Login(bastionId, "main");
		SshEndpoint otherLogin = Login(bastionId, "other");
		HostProfile bastion = Host(bastionId, bastionLogin, otherLogin) with { Name = "Bastion" };
		EndpointRef through = new(bastion.Id, bastionLogin.Id);
		EndpointRef another = new(bastion.Id, otherLogin.Id);

		HostProfile viaJump = Host(null, Login(Guid.NewGuid(), "a") with { JumpHost = through }, Login(Guid.NewGuid(), "a-direct")) with { Name = "Via jump host" };
		HostProfile viaPostgres = Host(null, new PostgreSqlEndpoint { Id = Guid.NewGuid(), Name = "db", Database = "app", Tunnel = through }) with { Name = "Via PostgreSQL" };
		HostProfile viaSqlServer = Host(null, new SqlServerEndpoint { Id = Guid.NewGuid(), Name = "mssql", Tunnel = through }) with { Name = "Via SQL Server" };
		HostProfile viaBoth = Host(null, Login(Guid.NewGuid(), "b") with { JumpHost = through }, new SqlServerEndpoint { Id = Guid.NewGuid(), Name = "mssql", Tunnel = through }) with { Name = "Via both" };
		HostProfile viaOther = Host(null, Login(Guid.NewGuid(), "c") with { JumpHost = another }) with { Name = "Via another login" };
		HostProfile viaTunnel = Host(null, new TunnelEndpoint { Id = Guid.NewGuid(), Name = "desktop", Port = 3389, Via = through }) with { Name = "Via tunnel" };
		HostProfile viaOtherTunnel = Host(null, new TunnelEndpoint { Id = Guid.NewGuid(), Name = "desktop", Port = 3389, Via = another }) with { Name = "Via tunnel of another login" };
		HostProfile direct = Host(null, Login(Guid.NewGuid(), "d"), new PostgreSqlEndpoint { Id = Guid.NewGuid(), Name = "db", Database = "app" }) with { Name = "Direct" };
		HostProfile noEndpoints = Host() with { Name = "No endpoints", Endpoints = default };
		HostProfile[] saved = [bastion, viaJump, viaOther, viaPostgres, direct, viaOtherTunnel, viaSqlServer, noEndpoints, viaTunnel, viaBoth];

		CollectionAssert.AreEqual(
			new[] { "Via jump host", "Via PostgreSQL", "Via SQL Server", "Via tunnel", "Via both" },
			SshLogins.HostsGoingThrough(saved, bastion, bastionLogin).ToArray());
		CollectionAssert.AreEqual(new[] { "Via another login", "Via tunnel of another login" }, SshLogins.HostsGoingThrough(saved, bastion, otherLogin).ToArray());
		Assert.IsEmpty(SshLogins.HostsGoingThrough(saved, viaJump, (SshEndpoint)viaJump.Endpoints[0]), "nothing goes through the login of the host that goes through another");
		Assert.IsEmpty(SshLogins.HostsGoingThrough([], bastion, bastionLogin));
		Assert.IsEmpty(SshLogins.HostsGoingThrough(saved, direct with { Id = Guid.NewGuid() }, bastionLogin), "a login of another host with the same identity is not the same login");

		Assert.AreEqual("saved", Assert.Throws<ArgumentNullException>(() => SshLogins.HostsGoingThrough(null!, bastion, bastionLogin)).ParamName);
		Assert.AreEqual("profile", Assert.Throws<ArgumentNullException>(() => SshLogins.HostsGoingThrough(saved, null!, bastionLogin)).ParamName);
		Assert.AreEqual("login", Assert.Throws<ArgumentNullException>(() => SshLogins.HostsGoingThrough(saved, bastion, null!)).ParamName);
	}

	// ---- Helpers ----

	private static HostProfile Host(Guid? id = null, params ProfileEndpoint[] endpoints)
		=> new()
		{
			Id = id ?? Guid.NewGuid(),
			Name = "Production",
			Address = "server.example",
			Endpoints = [.. endpoints],
		};

	private static SshEndpoint Login(Guid hostId, string? name, SshAuthMethod method = SshAuthMethod.Password, string? keyPath = null, bool savedPassword = false, bool savedPassphrase = false)
	{
		Guid id = Guid.NewGuid();

		return new SshEndpoint
		{
			Id = id,
			Name = name,
			UserName = "root",
			Authentication = method,
			PrivateKeyPath = keyPath,
			Password = savedPassword ? new SecretRef(hostId, id, SecretPurpose.Password) : null,
			KeyPassphrase = savedPassphrase ? new SecretRef(hostId, id, SecretPurpose.KeyPassphrase) : null,
		};
	}

	/// <summary>Two hosts with different names in the store: "Bastion" with one login, and "Target" with none.</summary>
	private static async Task<(HostProfile Bastion, SshEndpoint BastionLogin, HostProfile Target)> AddBastionAndTargetAsync(Fixture fx)
	{
		Guid bastionId = Guid.NewGuid();
		SshEndpoint bastionLogin = Login(bastionId, "main");
		HostProfile bastion = await fx.Store.AddAsync(Host(bastionId, bastionLogin) with { Name = "Bastion", Address = "bastion.example" }, CancellationToken.None);
		HostProfile target = await fx.Store.AddAsync(Host() with { Name = "Target", Address = "target.example" }, CancellationToken.None);

		return (bastion, bastionLogin, target);
	}

	/// <summary>A profile store over a temporary file and a secret store that remembers what was done to it.</summary>
	private sealed class Fixture : IDisposable
	{
		private readonly TempDirectory _directory = new("filenq-logins");

		public Fixture()
		{
			ProfilePath = _directory.Combine(ProfileStore.DefaultFileName);
			Store = new ProfileStore(ProfilePath, Secrets);
		}

		public string ProfilePath { get; }

		public ScriptedSecretStore Secrets { get; } = new();

		public ProfileStore Store { get; }

		public async Task<HostProfile> AddHostAsync(Guid? id = null)
			=> await Store.AddAsync(Host(id), CancellationToken.None);

		/// <summary>A host with one login whose secret is in the store already. The store was not asked to do it, so <see cref="ScriptedSecretStore.Operations"/> stays empty.</summary>
		public async Task<(HostProfile Host, SshEndpoint Login)> AddHostWithLoginAsync(SshAuthMethod method = SshAuthMethod.Password, string? savedPassword = null, string? savedPassphrase = null)
		{
			Guid hostId = Guid.NewGuid();
			SshEndpoint login = Login(
				hostId,
				"main",
				method,
				keyPath: method == SshAuthMethod.PrivateKey ? "/keys/id" : null,
				savedPassword: savedPassword is not null,
				savedPassphrase: savedPassphrase is not null);

			if (savedPassword is not null)
				await Secrets.SeedAsync(login.Password!.Value, savedPassword);

			if (savedPassphrase is not null)
				await Secrets.SeedAsync(login.KeyPassphrase!.Value, savedPassphrase);

			HostProfile host = await Store.AddAsync(Host(hostId, login), CancellationToken.None);

			return (host, login);
		}

		public void Dispose()
		{
			Store.Dispose();
			_directory.Dispose();
		}
	}
}
