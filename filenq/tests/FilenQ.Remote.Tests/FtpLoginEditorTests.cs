// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Secrets;
using FilenQ.Profiles.Storage;
using FilenQ.TestSupport;
using FilenQ.TestSupport.Secrets;

namespace FilenQ.Remote.Tests;

/// <summary>
/// What a person typed in the form of an FTP login becomes a login that the profile store accepts, its password reaches the secret store and no other place, no encryption is a decision
/// that has to be made out loud, and a save that fails changes nothing.
/// </summary>
[TestClass]
public sealed class FtpLoginEditorTests
{
	private const string Secret = "correct horse battery staple";

	private const string Pin = "SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	// ---- Plan: the entries ----

	[TestMethod]
	public void A_new_login_becomes_a_login_with_the_entries_that_were_typed()
	{
		FtpLoginPlan plan = FtpLoginEditor.Plan(Host(), null, new FtpLoginInput
		{
			Name = "  uploads  ",
			Host = " FILES.Example ",
			Port = 2121,
			UserName = " tester ",
			Security = FtpSecurity.ExplicitTls,
			ServerName = " Cert.Example ",
			RootCertificatePath = "  /certs/root.pem ",
			CertificatePin = $"  {Pin}  ",
			DefaultRemoteFolder = " /pub//incoming/ ",
		});

		FtpEndpoint login = Assert.IsInstanceOfType<FtpEndpoint>(Assert.ContainsSingle(plan.Profile.Endpoints));
		Assert.AreEqual(plan.Login, login);
		Assert.AreEqual("uploads", login.Name);
		Assert.AreEqual("files.example", login.Host);
		Assert.AreEqual(2121, login.Port);
		Assert.AreEqual("tester", login.UserName);
		Assert.AreEqual(FtpSecurity.ExplicitTls, login.Security);
		Assert.AreEqual("cert.example", login.ServerName);
		Assert.AreEqual("/certs/root.pem", login.RootCertificatePath);
		Assert.AreEqual(Pin, login.CertificatePin);
		Assert.AreEqual("/pub/incoming", login.DefaultRemoteFolder);
		Assert.IsNull(login.Password);
		Assert.IsEmpty(plan.Writes);
		Assert.AreNotEqual(Guid.Empty, login.Id);
	}

	[TestMethod]
	public void A_login_with_no_entries_but_an_account_uses_explicit_tls_on_the_usual_port_and_asks_for_the_password()
	{
		FtpLoginPlan plan = FtpLoginEditor.Plan(Host(), null, new FtpLoginInput { UserName = "tester" });

		Assert.AreEqual(FtpSecurity.ExplicitTls, plan.Login.Security);
		Assert.AreEqual(FtpLoginEditor.DefaultPort, plan.Login.Port);
		Assert.IsNull(plan.Login.Name);
		Assert.IsNull(plan.Login.Host);
		Assert.IsNull(plan.Login.ServerName);
		Assert.IsNull(plan.Login.RootCertificatePath);
		Assert.IsNull(plan.Login.CertificatePin);
		Assert.IsNull(plan.Login.DefaultRemoteFolder);
		Assert.IsNull(plan.Login.Password);
		Assert.IsEmpty(plan.Writes);
	}

	[TestMethod]
	public void A_new_login_is_added_after_the_ones_the_host_has_and_leaves_the_others_as_they_are()
	{
		Guid hostId = Guid.NewGuid();
		SshEndpoint shell = new() { Id = Guid.NewGuid(), Name = "shell", UserName = "root" };
		RdpEndpoint desktop = new() { Id = Guid.NewGuid(), Name = "desktop", Port = 3389 };
		FtpEndpoint existing = Login(hostId, "first");
		HostProfile host = Host(hostId, shell, existing, desktop);

		FtpLoginPlan plan = FtpLoginEditor.Plan(host, null, new FtpLoginInput { Name = "second", UserName = "tester" });

		Assert.HasCount(4, plan.Profile.Endpoints);
		Assert.AreEqual(shell, plan.Profile.Endpoints[0]);
		Assert.AreEqual(existing, plan.Profile.Endpoints[1]);
		Assert.AreEqual(desktop, plan.Profile.Endpoints[2]);
		Assert.AreEqual(plan.Login, plan.Profile.Endpoints[3]);
	}

	[TestMethod]
	public void A_changed_login_keeps_its_identity_and_its_place_and_the_others_stay()
	{
		Guid hostId = Guid.NewGuid();
		FtpEndpoint first = Login(hostId, "first");
		FtpEndpoint second = Login(hostId, "second");
		FtpEndpoint third = Login(hostId, "third");
		HostProfile host = Host(hostId, first, second, third);

		FtpLoginPlan plan = FtpLoginEditor.Plan(host, second.Id, FtpLoginInput.From(second) with { Name = "renamed", Port = 2200 });

		Assert.HasCount(3, plan.Profile.Endpoints);
		Assert.AreEqual(first, plan.Profile.Endpoints[0]);
		Assert.AreEqual(second.Id, plan.Profile.Endpoints[1].Id);
		Assert.AreEqual("renamed", plan.Profile.Endpoints[1].Name);
		Assert.AreEqual(2200, plan.Profile.Endpoints[1].Port);
		Assert.AreEqual(third, plan.Profile.Endpoints[2]);
	}

	[TestMethod]
	public void What_the_form_starts_with_is_the_login_as_it_is_and_saving_it_unchanged_changes_nothing()
	{
		Guid hostId = Guid.NewGuid();
		FtpEndpoint login = Login(hostId, "main", savedPassword: true) with
		{
			Host = "files.example",
			Port = 990,
			Security = FtpSecurity.ImplicitTls,
			ServerName = "cert.example",
			RootCertificatePath = "/certs/root.pem",
			CertificatePin = Pin,
			DefaultRemoteFolder = "/pub",
		};
		HostProfile host = Host(hostId, login);

		FtpLoginPlan plan = FtpLoginEditor.Plan(host, login.Id, FtpLoginInput.From(login));

		Assert.AreEqual(login, plan.Login);
		Assert.AreEqual(login, Assert.ContainsSingle(plan.Profile.Endpoints));
		Assert.IsEmpty(plan.Writes);
	}

	[TestMethod]
	public void The_form_starts_with_every_entry_of_the_login()
	{
		Guid hostId = Guid.NewGuid();
		FtpEndpoint login = Login(hostId, "main", savedPassword: true) with
		{
			Host = "files.example",
			Port = 990,
			Security = FtpSecurity.ImplicitTls,
			ServerName = "cert.example",
			RootCertificatePath = "/certs/root.pem",
			CertificatePin = Pin,
			DefaultRemoteFolder = "/pub",
		};

		FtpLoginInput input = FtpLoginInput.From(login);

		Assert.AreEqual("main", input.Name);
		Assert.AreEqual("files.example", input.Host);
		Assert.AreEqual(990, input.Port);
		Assert.AreEqual("tester", input.UserName);
		Assert.AreEqual(FtpSecurity.ImplicitTls, input.Security);
		Assert.IsFalse(input.NoEncryptionConfirmed, "a confirmation answers a question that is asked each time");
		Assert.AreEqual(new SecretInput(true), input.Password);
		Assert.AreEqual("cert.example", input.ServerName);
		Assert.AreEqual("/certs/root.pem", input.RootCertificatePath);
		Assert.AreEqual(Pin, input.CertificatePin);
		Assert.AreEqual("/pub", input.DefaultRemoteFolder);

		Assert.AreEqual(new SecretInput(false), FtpLoginInput.From(login with { Password = null }).Password);
		Assert.AreEqual("login", Assert.Throws<ArgumentNullException>(() => FtpLoginInput.From(null!)).ParamName);
	}

	[TestMethod]
	public void A_security_that_is_not_said_keeps_the_logins_and_a_new_login_uses_explicit_tls()
	{
		Guid hostId = Guid.NewGuid();
		FtpEndpoint implicitTls = Login(hostId, "main") with { Security = FtpSecurity.ImplicitTls, Port = 990 };
		HostProfile host = Host(hostId, implicitTls);

		Assert.AreEqual(FtpSecurity.ImplicitTls, FtpLoginEditor.Plan(host, implicitTls.Id, FtpLoginInput.From(implicitTls) with { Security = null }).Login.Security);
		Assert.AreEqual(FtpSecurity.ExplicitTls, FtpLoginEditor.Plan(host, null, new FtpLoginInput { Name = "new", UserName = "tester" }).Login.Security);
	}

	[TestMethod]
	public void The_address_of_the_login_is_written_in_canonical_form_and_an_empty_one_is_the_hosts()
	{
		Assert.AreEqual("files.example", FtpLoginEditor.Plan(Host(), null, new FtpLoginInput { UserName = "tester", Host = "FILES.example" }).Login.Host);
		Assert.IsNull(FtpLoginEditor.Plan(Host(), null, new FtpLoginInput { UserName = "tester", Host = "   " }).Login.Host);
		Assert.IsNull(FtpLoginEditor.Plan(Host(), null, new FtpLoginInput { UserName = "tester", Host = "" }).Login.Host);
	}

	// ---- Plan: the protection ----

	[TestMethod]
	public void No_encryption_has_to_be_confirmed_for_a_login_that_did_not_use_it()
	{
		ProfileValidationException failure = Assert.Throws<ProfileValidationException>(() => FtpLoginEditor.Plan(Host(), null, new FtpLoginInput { UserName = "tester", Security = FtpSecurity.None }));

		ProfileProblem problem = Assert.ContainsSingle(failure.Problems);
		Assert.AreEqual("Endpoints[0].Security", problem.Path);
		Assert.Contains("confirmed", problem.Message, StringComparison.Ordinal);

		Guid hostId = Guid.NewGuid();
		FtpEndpoint encrypted = Login(hostId, "main");
		failure = Assert.Throws<ProfileValidationException>(() => FtpLoginEditor.Plan(Host(hostId, encrypted), encrypted.Id, FtpLoginInput.From(encrypted) with { Security = FtpSecurity.None }));
		Assert.AreEqual("Endpoints[0].Security", Assert.ContainsSingle(failure.Problems).Path);
	}

	[TestMethod]
	public void No_encryption_that_was_confirmed_is_stored_and_the_confirmation_is_not()
	{
		FtpLoginPlan plan = FtpLoginEditor.Plan(Host(), null, new FtpLoginInput { UserName = "tester", Security = FtpSecurity.None, NoEncryptionConfirmed = true });

		Assert.AreEqual(FtpSecurity.None, plan.Login.Security);
		Assert.IsFalse(FtpLoginInput.From(plan.Login).NoEncryptionConfirmed);
	}

	[TestMethod]
	public void A_login_that_uses_no_encryption_already_can_be_changed_without_confirming_again()
	{
		Guid hostId = Guid.NewGuid();
		FtpEndpoint plain = Login(hostId, "plain") with { Security = FtpSecurity.None };
		HostProfile host = Host(hostId, plain);

		FtpLoginPlan plan = FtpLoginEditor.Plan(host, plain.Id, FtpLoginInput.From(plain) with { Port = 2121, DefaultRemoteFolder = "/pub" });

		Assert.AreEqual(FtpSecurity.None, plan.Login.Security);
		Assert.AreEqual(2121, plan.Login.Port);
	}

	[TestMethod]
	public void A_login_that_changes_to_no_encryption_loses_its_certificate_entries()
	{
		Guid hostId = Guid.NewGuid();
		FtpEndpoint secured = Login(hostId, "main") with { ServerName = "cert.example", RootCertificatePath = "/certs/root.pem", CertificatePin = Pin };
		HostProfile host = Host(hostId, secured);

		FtpLoginPlan plan = FtpLoginEditor.Plan(host, secured.Id, FtpLoginInput.From(secured) with { Security = FtpSecurity.None, NoEncryptionConfirmed = true });

		Assert.AreEqual(FtpSecurity.None, plan.Login.Security);
		Assert.IsNull(plan.Login.ServerName);
		Assert.IsNull(plan.Login.RootCertificatePath);
		Assert.IsNull(plan.Login.CertificatePin);
	}

	[TestMethod]
	public void Certificate_entries_typed_for_a_login_without_encryption_are_not_kept()
	{
		FtpLoginPlan plan = FtpLoginEditor.Plan(Host(), null, new FtpLoginInput
		{
			UserName = "tester",
			Security = FtpSecurity.None,
			NoEncryptionConfirmed = true,
			ServerName = "cert.example",
			RootCertificatePath = "/certs/root.pem",
			CertificatePin = Pin,
		});

		Assert.IsNull(plan.Login.ServerName);
		Assert.IsNull(plan.Login.RootCertificatePath);
		Assert.IsNull(plan.Login.CertificatePin);
	}

	[TestMethod]
	[DataRow(FtpSecurity.ExplicitTls)]
	[DataRow(FtpSecurity.ImplicitTls)]
	public void Certificate_entries_are_kept_for_a_login_that_is_encrypted(FtpSecurity security)
	{
		FtpLoginPlan plan = FtpLoginEditor.Plan(Host(), null, new FtpLoginInput
		{
			UserName = "tester",
			Security = security,
			ServerName = "cert.example",
			RootCertificatePath = "/certs/root.pem",
			CertificatePin = Pin,
		});

		Assert.AreEqual("cert.example", plan.Login.ServerName);
		Assert.AreEqual("/certs/root.pem", plan.Login.RootCertificatePath);
		Assert.AreEqual(Pin, plan.Login.CertificatePin);
	}

	[TestMethod]
	public void A_login_that_goes_back_to_tls_starts_without_certificate_entries_and_may_get_new_ones()
	{
		Guid hostId = Guid.NewGuid();
		FtpEndpoint plain = Login(hostId, "plain") with { Security = FtpSecurity.None };
		HostProfile host = Host(hostId, plain);

		FtpLoginPlan back = FtpLoginEditor.Plan(host, plain.Id, FtpLoginInput.From(plain) with { Security = FtpSecurity.ExplicitTls });
		Assert.AreEqual(FtpSecurity.ExplicitTls, back.Login.Security);
		Assert.IsNull(back.Login.CertificatePin);

		FtpLoginPlan pinned = FtpLoginEditor.Plan(host, plain.Id, FtpLoginInput.From(plain) with { Security = FtpSecurity.ImplicitTls, Port = 990, CertificatePin = Pin });
		Assert.AreEqual(Pin, pinned.Login.CertificatePin);
	}

	[TestMethod]
	public void A_security_that_is_not_one_of_the_known_values_is_refused_once()
	{
		ProfileValidationException failure = Assert.Throws<ProfileValidationException>(() => FtpLoginEditor.Plan(Host(), null, new FtpLoginInput { UserName = "tester", Security = (FtpSecurity)9 }));

		Assert.AreEqual("Endpoints[0].Security", Assert.ContainsSingle(failure.Problems).Path);
	}

	[TestMethod]
	[DataRow(FtpSecurity.ExplicitTls, 21)]
	[DataRow(FtpSecurity.ImplicitTls, 990)]
	[DataRow(FtpSecurity.None, 21)]
	public void The_usual_port_follows_the_protection(FtpSecurity security, int port)
		=> Assert.AreEqual(port, FtpLoginEditor.DefaultPortOf(security));

	// ---- Plan: the password ----

	[TestMethod]
	public void A_password_that_is_typed_and_kept_is_queued_under_the_reference_of_the_login()
	{
		HostProfile host = Host();

		FtpLoginPlan plan = FtpLoginEditor.Plan(host, null, new FtpLoginInput { UserName = "tester", Password = new(true, Secret) });

		SecretRef expected = new(host.Id, plan.Login.Id, SecretPurpose.Password);
		Assert.AreEqual(expected, plan.Login.Password);
		SecretWrite write = Assert.ContainsSingle(plan.Writes);
		Assert.AreEqual(expected, write.Reference);
		Assert.AreEqual(Secret, write.Secret);
	}

	[TestMethod]
	public void A_password_that_is_not_kept_leaves_no_reference_and_nothing_to_store_whatever_was_typed()
	{
		FtpLoginPlan plan = FtpLoginEditor.Plan(Host(), null, new FtpLoginInput { UserName = "tester", Password = new(false, Secret) });

		Assert.IsNull(plan.Login.Password);
		Assert.IsEmpty(plan.Writes);
	}

	[TestMethod]
	public void A_kept_password_that_nothing_was_typed_for_keeps_the_one_that_is_stored()
	{
		Guid hostId = Guid.NewGuid();
		FtpEndpoint login = Login(hostId, "main", savedPassword: true);
		HostProfile host = Host(hostId, login);

		FtpLoginPlan plan = FtpLoginEditor.Plan(host, login.Id, FtpLoginInput.From(login) with { Port = 2200 });

		Assert.AreEqual(login.Password, plan.Login.Password);
		Assert.IsEmpty(plan.Writes);
	}

	[TestMethod]
	public void A_password_to_keep_has_to_be_typed_when_the_login_has_none()
	{
		ProfileValidationException failure = Assert.Throws<ProfileValidationException>(() => FtpLoginEditor.Plan(Host(), null, new FtpLoginInput { UserName = "tester", Password = new(true) }));

		Assert.AreEqual("Endpoints[0].Password", Assert.ContainsSingle(failure.Problems).Path);
	}

	[TestMethod]
	public void The_password_is_kept_for_every_protection()
	{
		foreach (FtpSecurity security in new[] { FtpSecurity.ExplicitTls, FtpSecurity.ImplicitTls, FtpSecurity.None })
		{
			FtpLoginPlan plan = FtpLoginEditor.Plan(Host(), null, new FtpLoginInput { UserName = "tester", Security = security, NoEncryptionConfirmed = true, Password = new(true, Secret) });

			Assert.IsNotNull(plan.Login.Password, security.ToString());
			Assert.AreEqual(Secret, Assert.ContainsSingle(plan.Writes).Secret, security.ToString());
		}
	}

	[TestMethod]
	public void What_is_typed_is_not_shown_by_the_text_of_the_input_the_plan_or_the_secret_to_store()
	{
		FtpLoginInput input = new() { UserName = "tester", Password = new(true, Secret) };
		FtpLoginPlan plan = FtpLoginEditor.Plan(Host(), null, input);

		foreach (string text in new[] { input.ToString(), input.Password.ToString(), plan.ToString(), plan.Writes[0].ToString(), plan.Login.ToString() })
			Assert.DoesNotContain("horse", text, StringComparison.Ordinal);
	}

	// ---- Plan: refusals ----

	[TestMethod]
	public void A_login_that_the_host_does_not_have_cannot_be_changed_and_neither_can_an_endpoint_of_another_kind()
	{
		Guid hostId = Guid.NewGuid();
		SshEndpoint shell = new() { Id = Guid.NewGuid(), Name = "shell", UserName = "root" };
		HostProfile host = Host(hostId, Login(hostId, "main"), shell);

		_ = Assert.Throws<ArgumentException>(() => FtpLoginEditor.Plan(host, Guid.NewGuid(), new FtpLoginInput()));
		_ = Assert.Throws<ArgumentException>(() => FtpLoginEditor.Plan(host, shell.Id, new FtpLoginInput()));
	}

	[TestMethod]
	public void Missing_arguments_are_refused_by_name()
	{
		Assert.AreEqual("profile", Assert.Throws<ArgumentNullException>(() => FtpLoginEditor.Plan(null!, null, new FtpLoginInput())).ParamName);
		Assert.AreEqual("input", Assert.Throws<ArgumentNullException>(() => FtpLoginEditor.Plan(Host(), null, null!)).ParamName);
	}

	[TestMethod]
	public async Task Missing_arguments_of_saving_and_removing_are_refused_by_name()
	{
		using Fixture fx = new();
		HostProfile host = await fx.AddHostAsync();

		Assert.AreEqual("store", (await Assert.ThrowsAsync<ArgumentNullException>(async () => await FtpLoginEditor.SaveAsync(null!, fx.Secrets, host, null, new FtpLoginInput()))).ParamName);
		Assert.AreEqual("secrets", (await Assert.ThrowsAsync<ArgumentNullException>(async () => await FtpLoginEditor.SaveAsync(fx.Store, null!, host, null, new FtpLoginInput()))).ParamName);
		Assert.AreEqual("store", (await Assert.ThrowsAsync<ArgumentNullException>(async () => await FtpLoginEditor.RemoveAsync(null!, host, Guid.NewGuid()))).ParamName);
		Assert.AreEqual("profile", (await Assert.ThrowsAsync<ArgumentNullException>(async () => await FtpLoginEditor.RemoveAsync(fx.Store, null!, Guid.NewGuid()))).ParamName);
	}

	[TestMethod]
	public void Logins_of_one_host_have_to_have_different_names_and_a_login_does_not_collide_with_itself()
	{
		Guid hostId = Guid.NewGuid();
		FtpEndpoint unnamed = Login(hostId, null);
		FtpEndpoint named = Login(hostId, "Uploads");
		HostProfile host = Host(hostId, unnamed, named);

		ProfileValidationException twoUnnamed = Assert.Throws<ProfileValidationException>(() => FtpLoginEditor.Plan(host, null, new FtpLoginInput { UserName = "tester" }));
		Assert.EndsWith(".Name", Assert.ContainsSingle(twoUnnamed.Problems).Path, StringComparison.Ordinal);

		_ = Assert.Throws<ProfileValidationException>(() => FtpLoginEditor.Plan(host, null, new FtpLoginInput { Name = "UPLOADS", UserName = "tester" }));

		_ = FtpLoginEditor.Plan(host, null, new FtpLoginInput { Name = "Other", UserName = "tester" });
		_ = FtpLoginEditor.Plan(host, named.Id, FtpLoginInput.From(named) with { Port = 2200 });
	}

	[TestMethod]
	[DataRow(0)]
	[DataRow(-1)]
	[DataRow(65536)]
	public void A_port_that_is_not_one_is_refused_once(int port)
	{
		ProfileValidationException failure = Assert.Throws<ProfileValidationException>(() => FtpLoginEditor.Plan(Host(), null, new FtpLoginInput { UserName = "tester", Port = port }));

		Assert.AreEqual("Endpoints[0].Port", Assert.ContainsSingle(failure.Problems).Path);
	}

	[TestMethod]
	[DataRow("not a host!")]
	[DataRow("a..b")]
	[DataRow("host/name")]
	public void An_address_that_is_not_a_host_is_refused_once(string address)
	{
		ProfileValidationException failure = Assert.Throws<ProfileValidationException>(() => FtpLoginEditor.Plan(Host(), null, new FtpLoginInput { UserName = "tester", Host = address }));

		Assert.AreEqual("Endpoints[0].Host", Assert.ContainsSingle(failure.Problems).Path);
	}

	[TestMethod]
	[DataRow("a/b")]
	[DataRow("a:b")]
	[DataRow("a\tb")]
	public void An_account_that_an_ftp_address_cannot_carry_is_refused(string user)
	{
		ProfileValidationException failure = Assert.Throws<ProfileValidationException>(() => FtpLoginEditor.Plan(Host(), null, new FtpLoginInput { UserName = user }));

		Assert.AreEqual("Endpoints[0].UserName", Assert.ContainsSingle(failure.Problems).Path);
	}

	[TestMethod]
	[DataRow("anonymous")]
	[DataRow("DOMAIN\\user")]
	[DataRow("user@domain")]
	[DataRow("ünïcode")]
	public void Accounts_that_an_ftp_address_can_carry_are_accepted(string user)
		=> Assert.AreEqual(user, FtpLoginEditor.Plan(Host(), null, new FtpLoginInput { UserName = user }).Login.UserName);

	[TestMethod]
	[DataRow("pub/incoming")]
	[DataRow("~")]
	[DataRow("./x")]
	[DataRow("/a\nb")]
	public void A_folder_that_is_not_an_absolute_path_is_refused(string folder)
	{
		ProfileValidationException failure = Assert.Throws<ProfileValidationException>(() => FtpLoginEditor.Plan(Host(), null, new FtpLoginInput { UserName = "tester", DefaultRemoteFolder = folder }));

		Assert.AreEqual("Endpoints[0].DefaultRemoteFolder", Assert.ContainsSingle(failure.Problems).Path);
	}

	[TestMethod]
	[DataRow("/", "/")]
	[DataRow("/pub", "/pub")]
	[DataRow("/pub//incoming/", "/pub/incoming")]
	[DataRow("  /pub  ", "/pub")]
	[DataRow("/pub/./incoming", "/pub/incoming")]
	[DataRow("   ", null)]
	[DataRow("", null)]
	[DataRow(null, null)]
	public void A_folder_is_stored_the_way_an_address_writes_it(string? typed, string? stored)
		=> Assert.AreEqual(stored, FtpLoginEditor.Plan(Host(), null, new FtpLoginInput { UserName = "tester", DefaultRemoteFolder = typed }).Login.DefaultRemoteFolder);

	[TestMethod]
	[DataRow("md5:abcdef")]
	[DataRow("SHA256:short")]
	[DataRow("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
	public void A_certificate_pin_that_is_not_a_pin_is_refused_once(string pin)
	{
		ProfileValidationException failure = Assert.Throws<ProfileValidationException>(() => FtpLoginEditor.Plan(Host(), null, new FtpLoginInput { UserName = "tester", CertificatePin = pin }));

		Assert.AreEqual("Endpoints[0].CertificatePin", Assert.ContainsSingle(failure.Problems).Path);
	}

	[TestMethod]
	[DataRow("not a host!")]
	[DataRow("a..b")]
	public void A_certificate_name_that_is_not_a_host_is_refused_once(string name)
	{
		ProfileValidationException failure = Assert.Throws<ProfileValidationException>(() => FtpLoginEditor.Plan(Host(), null, new FtpLoginInput { UserName = "tester", ServerName = name }));

		Assert.AreEqual("Endpoints[0].ServerName", Assert.ContainsSingle(failure.Problems).Path);
	}

	[TestMethod]
	public void Everything_that_is_wrong_is_reported_at_once()
	{
		Guid hostId = Guid.NewGuid();
		HostProfile host = Host(hostId, Login(hostId, null));

		ProfileValidationException failure = Assert.Throws<ProfileValidationException>(() => FtpLoginEditor.Plan(host, null, new FtpLoginInput
		{
			Port = 0,
			UserName = "a/b",
			Security = FtpSecurity.None,
			Password = new(true),
			DefaultRemoteFolder = "relative",
		}));

		string[] paths = [.. failure.Problems.Select(problem => problem.Path).Order(StringComparer.Ordinal)];
		CollectionAssert.AreEqual(
			new[] { "Endpoints[1].DefaultRemoteFolder", "Endpoints[1].Name", "Endpoints[1].Password", "Endpoints[1].Port", "Endpoints[1].Security", "Endpoints[1].UserName" },
			paths);
	}

	// ---- Save ----

	[TestMethod]
	public async Task A_new_login_is_saved_with_its_password_and_the_password_is_not_in_the_profile_file()
	{
		using Fixture fx = new();
		HostProfile host = await fx.AddHostAsync();

		FtpLoginSaved saved = await FtpLoginEditor.SaveAsync(fx.Store, fx.Secrets, host, null, new FtpLoginInput { UserName = "tester", Password = new(true, Secret) }, cancellationToken: Token);

		Assert.AreEqual(host.Version + 1, saved.Profile.Version);
		FtpEndpoint stored = Assert.IsInstanceOfType<FtpEndpoint>(Assert.ContainsSingle((await fx.Store.LoadAsync(Token)).Profiles.Single().Endpoints));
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

		_ = await FtpLoginEditor.SaveAsync(fx.Store, fx.Secrets, host, null, new FtpLoginInput { UserName = "tester" }, cancellationToken: Token);

		Assert.AreEqual(0, fx.Secrets.Count);
		Assert.IsEmpty(fx.Secrets.Operations);
	}

	[TestMethod]
	public async Task A_login_that_is_changed_replaces_its_password_under_the_same_reference()
	{
		using Fixture fx = new();
		(HostProfile host, FtpEndpoint login) = await fx.AddHostWithLoginAsync(savedPassword: "old");

		FtpLoginSaved saved = await FtpLoginEditor.SaveAsync(fx.Store, fx.Secrets, host, login.Id, FtpLoginInput.From(login) with { Password = new(true, "new") }, cancellationToken: Token);

		Assert.AreEqual("new", await fx.Secrets.GetAsync(login.Password!.Value, Token));
		Assert.AreEqual(1, fx.Secrets.Count);
		Assert.AreEqual(login.Id, saved.Login.Id);
	}

	[TestMethod]
	public async Task A_login_that_keeps_its_password_without_a_new_one_leaves_it_alone()
	{
		using Fixture fx = new();
		(HostProfile host, FtpEndpoint login) = await fx.AddHostWithLoginAsync(savedPassword: "old");

		_ = await FtpLoginEditor.SaveAsync(fx.Store, fx.Secrets, host, login.Id, FtpLoginInput.From(login) with { Port = 2200 }, cancellationToken: Token);

		Assert.IsEmpty(fx.Secrets.Operations, "the secret store was not asked for anything");
		Assert.AreEqual("old", await fx.Secrets.GetAsync(login.Password!.Value, Token));
	}

	[TestMethod]
	public async Task A_login_that_is_asked_for_every_time_from_now_on_has_its_password_deleted()
	{
		using Fixture fx = new();
		(HostProfile host, FtpEndpoint login) = await fx.AddHostWithLoginAsync(savedPassword: "old");

		FtpLoginSaved saved = await FtpLoginEditor.SaveAsync(fx.Store, fx.Secrets, host, login.Id, FtpLoginInput.From(login) with { Password = new(false) }, cancellationToken: Token);

		Assert.IsNull(saved.Login.Password);
		Assert.AreEqual(0, fx.Secrets.Count);
	}

	[TestMethod]
	public async Task A_login_that_is_removed_has_its_password_deleted_and_the_others_keep_theirs()
	{
		using Fixture fx = new();
		(HostProfile host, FtpEndpoint first) = await fx.AddHostWithLoginAsync(savedPassword: "first");
		FtpLoginSaved second = await FtpLoginEditor.SaveAsync(
			fx.Store,
			fx.Secrets,
			(await fx.Store.LoadAsync(Token)).Profiles.Single(),
			null,
			new FtpLoginInput { Name = "second", UserName = "tester", Password = new(true, "second") },
			cancellationToken: Token);
		Assert.AreEqual(2, fx.Secrets.Count);

		HostProfile after = await FtpLoginEditor.RemoveAsync(fx.Store, second.Profile, first.Id, Token);

		FtpEndpoint remaining = Assert.IsInstanceOfType<FtpEndpoint>(Assert.ContainsSingle(after.Endpoints));
		Assert.AreEqual(second.Login.Id, remaining.Id);
		Assert.AreEqual(1, fx.Secrets.Count);
		Assert.AreEqual("second", await fx.Secrets.GetAsync(remaining.Password!.Value, Token));
		Assert.IsNull(await fx.Secrets.GetAsync(first.Password!.Value, Token));
		Assert.AreEqual(host.Id, after.Id);
	}

	[TestMethod]
	public async Task A_login_that_the_host_does_not_have_cannot_be_removed_and_neither_can_one_of_another_kind()
	{
		using Fixture fx = new();
		Guid hostId = Guid.NewGuid();
		SshEndpoint shell = new() { Id = Guid.NewGuid(), Name = "shell", UserName = "root" };
		HostProfile host = await fx.Store.AddAsync(Host(hostId, shell), CancellationToken.None);

		_ = await Assert.ThrowsAsync<ArgumentException>(async () => await FtpLoginEditor.RemoveAsync(fx.Store, host, Guid.NewGuid(), Token));
		_ = await Assert.ThrowsAsync<ArgumentException>(async () => await FtpLoginEditor.RemoveAsync(fx.Store, host, shell.Id, Token));
	}

	[TestMethod]
	public async Task The_login_that_is_removed_is_the_one_that_was_asked_for_wherever_it_is_in_the_list()
	{
		using Fixture fx = new();
		(HostProfile host, FtpEndpoint first) = await fx.AddHostWithLoginAsync();
		FtpLoginSaved second = await FtpLoginEditor.SaveAsync(fx.Store, fx.Secrets, host, null, new FtpLoginInput { Name = "second", UserName = "tester" }, cancellationToken: Token);
		FtpLoginSaved third = await FtpLoginEditor.SaveAsync(fx.Store, fx.Secrets, second.Profile, null, new FtpLoginInput { Name = "third", UserName = "tester" }, cancellationToken: Token);

		HostProfile withoutSecond = await FtpLoginEditor.RemoveAsync(fx.Store, third.Profile, second.Login.Id, Token);

		CollectionAssert.AreEqual(new[] { first.Id, third.Login.Id }, withoutSecond.Endpoints.Select(endpoint => endpoint.Id).ToArray());
	}

	[TestMethod]
	public async Task A_host_that_was_changed_in_the_meantime_refuses_the_save_and_a_new_password_is_taken_back()
	{
		using Fixture fx = new();
		HostProfile host = await fx.AddHostAsync();
		_ = await fx.Store.UpdateAsync(host with { Notes = "changed elsewhere" }, Token);

		_ = await Assert.ThrowsAsync<ProfileConflictException>(async () => await FtpLoginEditor.SaveAsync(
			fx.Store,
			fx.Secrets,
			host,
			null,
			new FtpLoginInput { UserName = "tester", Password = new(true, Secret) },
			cancellationToken: Token));

		Assert.AreEqual(0, fx.Secrets.Count, "the password that was stored for the refused login is gone");
		Assert.IsEmpty(Assert.ContainsSingle((await fx.Store.LoadAsync(Token)).Profiles).Endpoints);
	}

	[TestMethod]
	public async Task A_password_that_cannot_be_stored_stops_the_save_and_leaves_the_host_and_the_old_password_as_they_were()
	{
		using Fixture fx = new();
		(HostProfile host, FtpEndpoint login) = await fx.AddHostWithLoginAsync(savedPassword: "old");
		fx.Secrets.Fault = (operation, _) => operation == "set" ? new SecretStoreException(SecretStoreFailure.Unavailable, "The vault is locked.") : null;

		SecretStoreException failure = await Assert.ThrowsAsync<SecretStoreException>(async () => await FtpLoginEditor.SaveAsync(
			fx.Store,
			fx.Secrets,
			host,
			login.Id,
			FtpLoginInput.From(login) with { Password = new(true, "new"), Port = 2200 },
			cancellationToken: Token));

		Assert.AreEqual(SecretStoreFailure.Unavailable, failure.Failure);
		fx.Secrets.Fault = null;
		Assert.AreEqual("old", await fx.Secrets.GetAsync(login.Password!.Value, Token), "put back the value it had, not deleted");
		FtpEndpoint stored = Assert.IsInstanceOfType<FtpEndpoint>(Assert.ContainsSingle(Assert.ContainsSingle((await fx.Store.LoadAsync(Token)).Profiles).Endpoints));
		Assert.AreEqual(login.Port, stored.Port, "the host was not written");
	}

	[TestMethod]
	public async Task A_login_that_is_not_acceptable_touches_no_secret_at_all()
	{
		using Fixture fx = new();
		HostProfile host = await fx.AddHostAsync();

		_ = await Assert.ThrowsAsync<ProfileValidationException>(async () => await FtpLoginEditor.SaveAsync(
			fx.Store,
			fx.Secrets,
			host,
			null,
			new FtpLoginInput { UserName = "tester", Security = FtpSecurity.None, Password = new(true, Secret) },
			cancellationToken: Token));

		Assert.IsEmpty(fx.Secrets.Operations);
		Assert.AreEqual(0, fx.Secrets.Count);
	}

	[TestMethod]
	public async Task A_saved_login_is_opened_through_the_address_of_its_protection()
	{
		using Fixture fx = new();
		HostProfile host = await fx.AddHostAsync();

		foreach ((FtpSecurity security, string scheme, int port) in new[] { (FtpSecurity.ExplicitTls, "ftpes", 21), (FtpSecurity.ImplicitTls, "ftps", 990), (FtpSecurity.None, "ftp-insecure", 21) })
		{
			FtpLoginSaved saved = await FtpLoginEditor.SaveAsync(
				fx.Store,
				fx.Secrets,
				host,
				null,
				new FtpLoginInput { Name = scheme, UserName = "tester", Security = security, NoEncryptionConfirmed = true, Port = port },
				cancellationToken: Token);
			host = saved.Profile;

			RemoteUrl address = RemoteTargets.ToUrl(host, saved.Login, "/pub");

			Assert.AreEqual(scheme, RemoteUrl.SchemeText(address.Scheme));
			Assert.AreEqual(port, address.Port);
			Assert.AreEqual("tester", address.UserName);
			Assert.AreEqual("/pub", address.Path);
		}
	}

	// ---- The list of logins ----

	[TestMethod]
	public void The_logins_of_a_host_are_its_ftp_endpoints_in_order()
	{
		Guid hostId = Guid.NewGuid();
		FtpEndpoint first = Login(hostId, "first");
		FtpEndpoint second = Login(hostId, "second");
		HostProfile host = Host(hostId, first, new SshEndpoint { Id = Guid.NewGuid(), Name = "shell", UserName = "root" }, second);

		CollectionAssert.AreEqual(new[] { first, second }, FtpLogins.Of(host).ToArray());
		Assert.IsEmpty(FtpLogins.Of(Host()));
		Assert.IsEmpty(FtpLogins.Of(Host() with { Endpoints = default }));
		Assert.AreEqual("profile", Assert.Throws<ArgumentNullException>(() => FtpLogins.Of(null!)).ParamName);
	}

	[TestMethod]
	public void A_login_is_shown_as_account_at_server_with_a_port_that_is_unusual_for_its_protection()
	{
		HostProfile host = Host();
		FtpEndpoint plain = new() { Id = Guid.NewGuid(), UserName = "tester" };

		Assert.AreEqual("tester@server.example", FtpLogins.Address(host, plain));
		Assert.AreEqual("tester@server.example:2121", FtpLogins.Address(host, plain with { Port = 2121 }));
		Assert.AreEqual("tester@server.example:990", FtpLogins.Address(host, plain with { Port = 990 }), "990 is usual for implicit TLS only");
		Assert.AreEqual("tester@server.example", FtpLogins.Address(host, plain with { Security = FtpSecurity.ImplicitTls, Port = 990 }));
		Assert.AreEqual("tester@server.example:21", FtpLogins.Address(host, plain with { Security = FtpSecurity.ImplicitTls, Port = 21 }));
		Assert.AreEqual("server.example", FtpLogins.Address(host, plain with { UserName = null }));
		Assert.AreEqual("server.example", FtpLogins.Address(host, plain with { UserName = "  " }));
		Assert.AreEqual("tester@server.example", FtpLogins.Address(host, plain with { UserName = " tester " }));
		Assert.AreEqual("tester@other.example", FtpLogins.Address(host, plain with { Host = "other.example" }));
		Assert.AreEqual("tester@[::1]:2121", FtpLogins.Address(host, plain with { Host = "::1", Port = 2121 }));
		Assert.AreEqual("tester@[::1]", FtpLogins.Address(host, plain with { Host = "::1" }));
	}

	[TestMethod]
	public void A_login_with_a_name_is_shown_with_its_name_first()
	{
		HostProfile host = Host();
		FtpEndpoint login = new() { Id = Guid.NewGuid(), UserName = "tester", Name = "  Uploads " };

		Assert.AreEqual("Uploads (tester@server.example)", FtpLogins.Label(host, login));
		Assert.AreEqual("tester@server.example", FtpLogins.Label(host, login with { Name = null }));
		Assert.AreEqual("tester@server.example", FtpLogins.Label(host, login with { Name = "   " }));
	}

	[TestMethod]
	public void Missing_arguments_of_the_list_are_refused_by_name()
	{
		FtpEndpoint login = new() { Id = Guid.NewGuid() };

		Assert.AreEqual("profile", Assert.Throws<ArgumentNullException>(() => FtpLogins.Address(null!, login)).ParamName);
		Assert.AreEqual("login", Assert.Throws<ArgumentNullException>(() => FtpLogins.Address(Host(), null!)).ParamName);
		Assert.AreEqual("profile", Assert.Throws<ArgumentNullException>(() => FtpLogins.Label(null!, login)).ParamName);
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

	private static FtpEndpoint Login(Guid hostId, string? name, bool savedPassword = false)
	{
		Guid id = Guid.NewGuid();

		return new FtpEndpoint
		{
			Id = id,
			Name = name,
			UserName = "tester",
			Password = savedPassword ? new SecretRef(hostId, id, SecretPurpose.Password) : null,
		};
	}

	/// <summary>A profile store over a temporary file and a secret store that remembers what was done to it.</summary>
	private sealed class Fixture : IDisposable
	{
		private readonly TempDirectory _directory = new("filenq-ftp-logins");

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

		/// <summary>A host with one login whose password is in the store already. The store was not asked to do it, so <see cref="ScriptedSecretStore.Operations"/> stays empty.</summary>
		public async Task<(HostProfile Host, FtpEndpoint Login)> AddHostWithLoginAsync(string? savedPassword = null)
		{
			Guid hostId = Guid.NewGuid();
			FtpEndpoint login = Login(hostId, "main", savedPassword is not null);

			if (savedPassword is not null)
				await Secrets.SeedAsync(login.Password!.Value, savedPassword);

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
