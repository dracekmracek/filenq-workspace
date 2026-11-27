// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Secrets;

namespace FilenQ.Profiles.Tests;

[TestClass]
public sealed class ProfileValidatorTests
{
	// ---- Normalization ----

	[TestMethod]
	public void Normalization_trims_canonicalizes_and_drops_what_is_empty()
	{
		HostProfile messy = new()
		{
			Id = Samples.Id(1),
			Name = "  Web server  ",
			Address = "  WWW.Example.TEST. ",
			Labels = ["web", " WEB ", "", "   ", "eu "],
			Notes = "   ",
			DefaultLocalFolder = "  ",
			PreferredLayout = " explorer ",
			Endpoints =
			[
				new SshEndpoint { Id = Samples.Id(10), Name = " main ", Host = " HOST.Example.test. ", UserName = " ", PrivateKeyPath = "  ", HostKeyPin = "  " + Samples.SyntheticPin + " " },
				new PostgreSqlEndpoint { Id = Samples.Id(11), Name = "db", Database = "  app ", RootCertificatePath = " ", ServerName = " DB.Example.TEST. " },
			],
		};

		HostProfile normalized = ProfileValidator.Normalize(messy);

		Assert.AreEqual("Web server", normalized.Name);
		Assert.AreEqual("www.example.test", normalized.Address);
		CollectionAssert.AreEqual(new[] { "web", "eu" }, normalized.Labels.ToArray(), "empty labels and a label that differs only in case or spaces are dropped; the first spelling wins");
		Assert.IsNull(normalized.Notes);
		Assert.IsNull(normalized.DefaultLocalFolder);
		Assert.AreEqual("explorer", normalized.PreferredLayout);

		SshEndpoint ssh = (SshEndpoint)normalized.Endpoints[0];
		Assert.AreEqual("main", ssh.Name);
		Assert.AreEqual("host.example.test", ssh.Host);
		Assert.IsNull(ssh.UserName);
		Assert.IsNull(ssh.PrivateKeyPath);
		Assert.AreEqual(Samples.SyntheticPin, ssh.HostKeyPin);

		PostgreSqlEndpoint postgres = (PostgreSqlEndpoint)normalized.Endpoints[1];
		Assert.AreEqual("app", postgres.Database);
		Assert.IsNull(postgres.RootCertificatePath);
		Assert.AreEqual("db.example.test", postgres.ServerName);

		Assert.IsEmpty(ProfileValidator.Validate(normalized), "what normalization produces is valid");
	}

	[TestMethod]
	public void Normalization_is_idempotent()
	{
		HostProfile once = ProfileValidator.Normalize(Samples.Full(1) with { Name = "  Full  ", Address = "DB1.Example.Test." });
		HostProfile twice = ProfileValidator.Normalize(once);

		Samples.AssertSame(once, twice);
	}

	[TestMethod]
	public void Normalization_never_throws_for_a_profile_built_without_collections()
	{
		HostProfile bare = new() { Id = Samples.Id(1), Name = "n", Address = "a.example.test", Labels = default, Endpoints = default };

		HostProfile normalized = ProfileValidator.Normalize(bare);

		Assert.IsFalse(normalized.Labels.IsDefault);
		Assert.IsFalse(normalized.Endpoints.IsDefault);
	}

	// ---- Profile ----

	[TestMethod]
	public void A_minimal_profile_and_the_full_sample_are_valid()
	{
		Assert.IsEmpty(ProfileValidator.Validate(Samples.Profile(1)));
		Assert.IsEmpty(ProfileValidator.ValidateSet([Samples.Full(1)]));
	}

	[TestMethod]
	public void Identity_and_version_are_required()
	{
		Samples.AssertHasProblem(Samples.Problems(Samples.Profile(1) with { Id = Guid.Empty }), "Id");
		Samples.AssertHasProblem(Samples.Problems(Samples.Profile(1) with { Version = 0 }), "Version");
		Samples.AssertHasProblem(Samples.Problems(Samples.Profile(1) with { Environment = (HostEnvironment)42 }), "Environment");
	}

	[TestMethod]
	public void The_name_is_required_limited_and_free_of_control_characters()
	{
		Samples.AssertHasProblem(Samples.Problems(Samples.Profile(1) with { Name = "   " }), "Name");
		Samples.AssertHasProblem(Samples.Problems(Samples.Profile(1) with { Name = new string('n', ProfileLimits.MaxNameLength + 1) }), "Name");
		Samples.AssertHasProblem(Samples.Problems(Samples.Profile(1) with { Name = "bad\u0007name" }), "Name");
		Samples.AssertNoProblemAt(Samples.Problems(Samples.Profile(1) with { Name = new string('n', ProfileLimits.MaxNameLength) }), "Name");
	}

	[TestMethod]
	public void An_address_must_be_valid_and_in_canonical_form()
	{
		Samples.AssertHasProblem(Samples.Problems(Samples.Profile(1) with { Address = "host:22" }), "Address");
		Samples.AssertHasProblem(ProfileValidator.Validate(Samples.Profile(1) with { Address = "Example.COM" }), "Address");
		Samples.AssertNoProblemAt(Samples.Problems(Samples.Profile(1) with { Address = "Example.COM" }), "Address");
	}

	[TestMethod]
	public void Labels_are_limited_in_number_and_length()
	{
		HostProfile tooMany = Samples.Profile(1) with { Labels = [.. Enumerable.Range(0, ProfileLimits.MaxLabelsPerProfile + 1).Select(i => $"label{i}")] };
		Samples.AssertHasProblem(Samples.Problems(tooMany), "Labels");

		Samples.AssertHasProblem(Samples.Problems(Samples.Profile(1) with { Labels = [new string('x', ProfileLimits.MaxLabelLength + 1)] }), "Labels[0]");
		Samples.AssertHasProblem(Samples.Problems(Samples.Profile(1) with { Labels = ["bad\nlabel"] }), "Labels[0]");
		Samples.AssertHasProblem(ProfileValidator.Validate(Samples.Profile(1) with { Labels = ["a", "A"] }), "Labels[1]");
		Samples.AssertHasProblem(ProfileValidator.Validate(Samples.Profile(1) with { Labels = default }), "Labels");
	}

	[TestMethod]
	public void Notes_may_span_lines_but_not_contain_other_control_characters_or_exceed_the_limit()
	{
		Samples.AssertNoProblemAt(Samples.Problems(Samples.Profile(1) with { Notes = "one\r\ntwo\tthree" }), "Notes");
		Samples.AssertHasProblem(Samples.Problems(Samples.Profile(1) with { Notes = "bad\u0001note" }), "Notes");
		Samples.AssertHasProblem(Samples.Problems(Samples.Profile(1) with { Notes = new string('x', ProfileLimits.MaxNotesLength + 1) }), "Notes");
		Samples.AssertNoProblemAt(Samples.Problems(Samples.Profile(1) with { Notes = new string('x', ProfileLimits.MaxNotesLength) }), "Notes");
	}

	[TestMethod]
	[DataRow("explorer", true)]
	[DataRow("explorer:4", true)]
	[DataRow("a-b_c:1", true)]
	[DataRow("4up", true)]
	[DataRow("Explorer", false)]
	[DataRow("-explorer", false)]
	[DataRow("has space", false)]
	[DataRow("slash/key", false)]
	public void The_layout_key_is_a_short_lower_case_token(string key, bool valid)
	{
		ImmutableArray<ProfileProblem> problems = Samples.Problems(Samples.Profile(1) with { PreferredLayout = key });

		Assert.AreEqual(valid, !problems.Any(p => p.Path == "PreferredLayout"), string.Join(" | ", problems));
	}

	[TestMethod]
	public void A_layout_key_of_65_characters_is_too_long()
	{
		Samples.AssertNoProblemAt(Samples.Problems(Samples.Profile(1) with { PreferredLayout = new string('a', 64) }), "PreferredLayout");
		Samples.AssertHasProblem(Samples.Problems(Samples.Profile(1) with { PreferredLayout = new string('a', 65) }), "PreferredLayout");
	}

	// ---- Endpoints in general ----

	[TestMethod]
	[DataRow(0, false)]
	[DataRow(1, true)]
	[DataRow(65535, true)]
	[DataRow(65536, false)]
	[DataRow(-1, false)]
	public void A_port_is_1_to_65535(int port, bool valid)
	{
		HostProfile profile = Samples.WithEndpoints(Samples.Profile(1), Samples.Ssh(1) with { Port = port });

		Assert.AreEqual(valid, !Samples.Problems(profile).Any(p => p.Path == "Endpoints[0].Port"));
	}

	[TestMethod]
	public void An_endpoint_host_must_be_a_valid_address_and_may_be_left_out()
	{
		Samples.AssertNoProblemAt(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), Samples.Ssh(1) with { Host = null })), "Endpoints[0].Host");
		Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), Samples.Ssh(1) with { Host = "no good" })), "Endpoints[0].Host");
		Samples.AssertHasProblem(ProfileValidator.Validate(Samples.WithEndpoints(Samples.Profile(1), Samples.Ssh(1) with { Host = "HOST.example.test" })), "Endpoints[0].Host");
	}

	[TestMethod]
	public void The_name_that_a_database_certificate_must_carry_is_a_valid_address_in_canonical_form_and_may_be_left_out()
	{
		PostgreSqlEndpoint Database(string? serverName)
			=> new() { Id = Samples.Id(11), Name = "db", Database = "app", ServerName = serverName };

		Samples.AssertNoProblemAt(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), Database(null))), "Endpoints[0].ServerName");
		Samples.AssertNoProblemAt(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), Database("db.example.test"))), "Endpoints[0].ServerName");
		Samples.AssertNoProblemAt(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), Database("2001:db8::1"))), "Endpoints[0].ServerName");
		Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), Database("no good"))), "Endpoints[0].ServerName");
		Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), Database("1.2.3"))), "Endpoints[0].ServerName");
		Samples.AssertHasProblem(ProfileValidator.Validate(Samples.WithEndpoints(Samples.Profile(1), Database("DB.example.test"))), "Endpoints[0].ServerName");
	}

	[TestMethod]
	public void Endpoints_of_one_kind_are_told_apart_by_name_but_kinds_may_share_a_name()
	{
		HostProfile sameKind = Samples.WithEndpoints(Samples.Profile(1), Samples.Ssh(1, "Main"), Samples.Ssh(2, "main"));
		Samples.AssertHasProblem(Samples.Problems(sameKind), "Endpoints[1].Name");

		HostProfile bothUnnamed = Samples.WithEndpoints(Samples.Profile(1), Samples.Ssh(1) with { Name = null }, Samples.Ssh(2) with { Name = null });
		Samples.AssertHasProblem(Samples.Problems(bothUnnamed), "Endpoints[1].Name");

		HostProfile oneUnnamed = Samples.WithEndpoints(Samples.Profile(1), Samples.Ssh(1) with { Name = null });
		Assert.IsEmpty(Samples.Problems(oneUnnamed));

		HostProfile differentKinds = Samples.WithEndpoints(Samples.Profile(1), Samples.Ssh(1, "main"), new RdpEndpoint { Id = Samples.Id(600), Name = "main" });
		Assert.IsEmpty(Samples.Problems(differentKinds));
	}

	[TestMethod]
	public void Endpoint_identities_are_required_and_unique_within_a_profile()
	{
		Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), Samples.Ssh(1) with { Id = Guid.Empty })), "Endpoints[0].Id");

		HostProfile duplicate = Samples.WithEndpoints(Samples.Profile(1), Samples.Ssh(1), Samples.Ssh(2) with { Id = Samples.Ssh(1).Id });
		Samples.AssertHasProblem(Samples.Problems(duplicate), "Endpoints[1].Id");
	}

	[TestMethod]
	public void The_number_of_endpoints_is_limited()
	{
		ProfileEndpoint[] endpoints = [.. Enumerable.Range(1, ProfileLimits.MaxEndpointsPerProfile + 1).Select(i => Samples.Ssh(i))];

		Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), endpoints)), "Endpoints");
		Assert.IsEmpty(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), endpoints[..ProfileLimits.MaxEndpointsPerProfile])));
	}

	// ---- SSH ----

	[TestMethod]
	public void Key_authentication_needs_a_key_path_and_only_an_agent_login_may_keep_one_besides()
	{
		Samples.AssertHasProblem(
			Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), Samples.Ssh(1) with { Authentication = SshAuthMethod.PrivateKey })),
			"Endpoints[0].PrivateKeyPath");

		Samples.AssertHasProblem(
			Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), Samples.Ssh(1) with { Authentication = SshAuthMethod.Password, PrivateKeyPath = "/keys/id" })),
			"Endpoints[0].PrivateKeyPath");

		Samples.AssertHasProblem(
			Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), Samples.Ssh(1) with { Authentication = SshAuthMethod.KeyboardInteractive, PrivateKeyPath = "/keys/id" })),
			"Endpoints[0].PrivateKeyPath");

		// An agent login may name the one key of the agent to use, and needs none.
		Samples.AssertNoProblemAt(
			Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), Samples.Ssh(1) with { Authentication = SshAuthMethod.Agent, PrivateKeyPath = "/keys/id.pub" })),
			"Endpoints[0].PrivateKeyPath");
		Assert.IsEmpty(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), Samples.Ssh(1) with { Authentication = SshAuthMethod.Agent })));
		Assert.IsEmpty(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), Samples.Ssh(1) with { Authentication = SshAuthMethod.Agent, PrivateKeyPath = "/keys/id.pub" })));

		SshEndpoint ssh = Samples.Ssh(1);
		Samples.AssertHasProblem(
			Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), ssh with { Authentication = SshAuthMethod.Agent, KeyPassphrase = new SecretRef(Samples.Id(1), ssh.Id, SecretPurpose.KeyPassphrase) })),
			"Endpoints[0].KeyPassphrase");

		Samples.AssertHasProblem(
			Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), ssh with { Authentication = SshAuthMethod.Password, KeyPassphrase = new SecretRef(Samples.Id(1), ssh.Id, SecretPurpose.KeyPassphrase) })),
			"Endpoints[0].KeyPassphrase");

		Samples.AssertHasProblem(
			Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), ssh with { Authentication = SshAuthMethod.Agent, Password = new SecretRef(Samples.Id(1), ssh.Id, SecretPurpose.Password) })),
			"Endpoints[0].Password");
	}

	[TestMethod]
	public void The_questions_of_the_server_after_the_login_go_with_a_password_a_key_or_an_agent_and_not_with_questions()
	{
		foreach (SshAuthMethod method in new[] { SshAuthMethod.Password, SshAuthMethod.Agent })
			Assert.IsEmpty(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), Samples.Ssh(1) with { Authentication = method, ThenQuestions = true })), $"{method} and then the questions is a login");

		Assert.IsEmpty(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), Samples.Ssh(1) with { Authentication = SshAuthMethod.PrivateKey, PrivateKeyPath = "/keys/id", ThenQuestions = true })));

		ImmutableArray<ProfileProblem> twice = Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), Samples.Ssh(1) with { Authentication = SshAuthMethod.KeyboardInteractive, ThenQuestions = true }));
		Samples.AssertHasProblem(twice, "Endpoints[0].ThenQuestions");
		Assert.ContainsSingle(twice, "only the questions twice is wrong with this login");

		Assert.IsEmpty(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), Samples.Ssh(1) with { Authentication = SshAuthMethod.KeyboardInteractive })), "questions alone are a login");
	}

	[TestMethod]
	public void Only_known_legacy_algorithm_flags_are_accepted()
	{
		HostProfile known = Samples.WithEndpoints(Samples.Profile(1), Samples.Ssh(1) with { LegacyAlgorithms = LegacySshAlgorithms.DiffieHellmanSha1 | LegacySshAlgorithms.CbcCiphers | LegacySshAlgorithms.TripleDesCbc | LegacySshAlgorithms.HmacSha1 | LegacySshAlgorithms.RsaSha1HostKey });
		Assert.IsEmpty(Samples.Problems(known));

		HostProfile unknown = Samples.WithEndpoints(Samples.Profile(1), Samples.Ssh(1) with { LegacyAlgorithms = (LegacySshAlgorithms)64 });
		Samples.AssertHasProblem(Samples.Problems(unknown), "Endpoints[0].LegacyAlgorithms");
	}

	[TestMethod]
	public void A_host_key_pin_has_the_fingerprint_shape()
	{
		Assert.IsEmpty(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), Samples.Ssh(1) with { HostKeyPin = Samples.SyntheticPin })));

		foreach (string bad in new[]
		{
			"sha256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
			"SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
			"SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
			"SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=",
			"MD5:aa:bb:cc",
			"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
		})
		{
			Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), Samples.Ssh(1) with { HostKeyPin = bad })), "Endpoints[0].HostKeyPin");
		}
	}

	[TestMethod]
	public void An_empty_jump_host_reference_is_a_problem()
	{
		HostProfile profile = Samples.WithEndpoints(Samples.Profile(1), Samples.Ssh(1) with { JumpHost = default(EndpointRef) });

		Samples.AssertHasProblem(Samples.Problems(profile), "Endpoints[0].JumpHost");
	}

	// ---- Secret references ----

	[TestMethod]
	public void A_secret_reference_must_name_its_own_profile_endpoint_and_purpose()
	{
		HostProfile profile = Samples.Profile(1);
		SshEndpoint ssh = Samples.Ssh(1);
		SshEndpoint other = Samples.Ssh(2);

		Assert.IsEmpty(Samples.Problems(Samples.WithEndpoints(profile, ssh with { Password = new SecretRef(profile.Id, ssh.Id, SecretPurpose.Password) })));

		Samples.AssertHasProblem(
			Samples.Problems(Samples.WithEndpoints(profile, ssh with { Password = new SecretRef(profile.Id, other.Id, SecretPurpose.Password) }, other)),
			"Endpoints[0].Password");

		Samples.AssertHasProblem(
			Samples.Problems(Samples.WithEndpoints(profile, ssh with { Password = new SecretRef(Samples.Id(2), ssh.Id, SecretPurpose.Password) })),
			"Endpoints[0].Password");

		Samples.AssertHasProblem(
			Samples.Problems(Samples.WithEndpoints(profile, ssh with { Password = new SecretRef(profile.Id, ssh.Id, SecretPurpose.KeyPassphrase) })),
			"Endpoints[0].Password");

		Samples.AssertHasProblem(
			Samples.Problems(Samples.WithEndpoints(profile, ssh with { Password = default(SecretRef) })),
			"Endpoints[0].Password");
	}

	// ---- RDP, PostgreSQL, SQL Server ----

	[TestMethod]
	public void An_rdp_domain_is_limited_in_length()
	{
		RdpEndpoint rdp = new() { Id = Samples.Id(600), Name = "desktop", Domain = new string('d', 256) };

		Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), rdp)), "Endpoints[0].Domain");
		Assert.IsEmpty(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), rdp with { Domain = new string('d', 255) })));
	}

	// ---- FTP ----

	[TestMethod]
	public void A_new_ftp_endpoint_asks_for_explicit_tls_on_the_usual_port_and_is_valid()
	{
		FtpEndpoint ftp = new() { Id = Samples.Id(620), Name = "files" };

		Assert.AreEqual(21, ftp.Port);
		Assert.AreEqual(FtpSecurity.ExplicitTls, ftp.Security, "encryption is what an endpoint starts with");
		Assert.AreEqual("ftp", ftp.Kind);
		Assert.IsEmpty(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), ftp)));
	}

	[TestMethod]
	public void An_ftp_connection_security_must_be_one_of_the_known_values()
	{
		FtpEndpoint ftp = new() { Id = Samples.Id(620), Name = "files" };

		foreach (FtpSecurity security in Enum.GetValues<FtpSecurity>())
			Assert.IsEmpty(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), ftp with { Security = security })), security.ToString());

		Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), ftp with { Security = (FtpSecurity)3 })), "Endpoints[0].Security");
		Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), ftp with { Security = (FtpSecurity)(-1) })), "Endpoints[0].Security");
	}

	[TestMethod]
	public void An_ftp_certificate_pin_must_look_like_a_fingerprint_and_a_certificate_name_like_an_address()
	{
		FtpEndpoint ftp = new() { Id = Samples.Id(620), Name = "files" };

		Assert.IsEmpty(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), ftp with { CertificatePin = Samples.SyntheticPin, ServerName = "ftp.example.test" })));

		foreach (string pin in new[] { "SHA256:short", "MD5:00:11:22", "SHA256:" + new string('A', 44), Samples.SyntheticPin.ToLowerInvariant(), "SHA256:" + new string('!', 43) })
			Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), ftp with { CertificatePin = pin })), "Endpoints[0].CertificatePin");

		Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), ftp with { ServerName = "no good" })), "Endpoints[0].ServerName");
		Samples.AssertHasProblem(ProfileValidator.Validate(Samples.WithEndpoints(Samples.Profile(1), ftp with { ServerName = "FTP.example.test" })), "Endpoints[0].ServerName");
	}

	[TestMethod]
	public void An_ftp_endpoint_without_encryption_keeps_no_certificate_settings_that_could_never_take_effect()
	{
		FtpEndpoint plain = new() { Id = Samples.Id(620), Name = "files", Security = FtpSecurity.None };

		Assert.IsEmpty(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), plain)), "an endpoint may choose to go without encryption; it has to be a decision of its own");

		ImmutableArray<ProfileProblem> problems = Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), plain with { ServerName = "ftp.example.test", RootCertificatePath = "/certs/root.pem", CertificatePin = Samples.SyntheticPin }));

		Samples.AssertHasProblem(problems, "Endpoints[0].ServerName");
		Samples.AssertHasProblem(problems, "Endpoints[0].RootCertificatePath");
		Samples.AssertHasProblem(problems, "Endpoints[0].CertificatePin");
		Assert.HasCount(3, problems);
	}

	[TestMethod]
	public void An_ftp_password_is_a_password_of_that_endpoint_and_no_other()
	{
		HostProfile profile = Samples.Profile(1);
		FtpEndpoint ftp = new() { Id = Samples.Id(620), Name = "files" };
		SshEndpoint other = Samples.Ssh(1);

		Assert.IsEmpty(Samples.Problems(Samples.WithEndpoints(profile, ftp with { Password = new SecretRef(profile.Id, ftp.Id, SecretPurpose.Password) })));
		Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(profile, ftp with { Password = new SecretRef(profile.Id, other.Id, SecretPurpose.Password) }, other)), "Endpoints[0].Password");
		Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(profile, ftp with { Password = new SecretRef(Samples.Id(2), ftp.Id, SecretPurpose.Password) })), "Endpoints[0].Password");
		Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(profile, ftp with { Password = new SecretRef(profile.Id, ftp.Id, SecretPurpose.KeyPassphrase) })), "Endpoints[0].Password");
		CollectionAssert.AreEqual(new[] { new SecretRef(profile.Id, ftp.Id, SecretPurpose.Password) }, (ftp with { Password = new SecretRef(profile.Id, ftp.Id, SecretPurpose.Password) }).GetSecretReferences().ToArray());
		Assert.IsEmpty(ftp.GetSecretReferences());
	}

	[TestMethod]
	public void An_ftp_endpoint_is_trimmed_and_its_names_are_canonical_after_normalization()
	{
		FtpEndpoint messy = new()
		{
			Id = Samples.Id(620),
			Name = " files ",
			Host = " FTP.Example.test. ",
			UserName = " uploader ",
			ServerName = " FTP.Example.TEST. ",
			RootCertificatePath = " ",
			CertificatePin = " " + Samples.SyntheticPin + " ",
			DefaultRemoteFolder = " /incoming ",
		};

		FtpEndpoint normalized = (FtpEndpoint)ProfileValidator.Normalize(Samples.WithEndpoints(Samples.Profile(1), messy)).Endpoints[0];

		Assert.AreEqual("files", normalized.Name);
		Assert.AreEqual("ftp.example.test", normalized.Host);
		Assert.AreEqual("uploader", normalized.UserName);
		Assert.AreEqual("ftp.example.test", normalized.ServerName);
		Assert.IsNull(normalized.RootCertificatePath);
		Assert.AreEqual(Samples.SyntheticPin, normalized.CertificatePin);
		Assert.AreEqual("/incoming", normalized.DefaultRemoteFolder);
		Assert.IsEmpty(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), messy)));
	}

	[TestMethod]
	public void The_path_settings_of_an_ftp_endpoint_are_limited_in_length_and_free_of_control_characters()
	{
		FtpEndpoint ftp = new() { Id = Samples.Id(620), Name = "files" };

		Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), ftp with { DefaultRemoteFolder = "/" + new string('a', ProfileLimits.MaxPathLength) })), "Endpoints[0].DefaultRemoteFolder");
		Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), ftp with { RootCertificatePath = "/certs/\nroot.pem" })), "Endpoints[0].RootCertificatePath");
		Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), ftp with { DefaultRemoteFolder = "/in\ncoming" })), "Endpoints[0].DefaultRemoteFolder");
	}

	[TestMethod]
	public void A_postgresql_endpoint_needs_a_database_and_a_real_tunnel_reference()
	{
		PostgreSqlEndpoint postgres = new() { Id = Samples.Id(601), Name = "db", Database = "app" };

		Assert.IsEmpty(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), postgres)));
		Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), postgres with { Database = "  " })), "Endpoints[0].Database");
		Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), postgres with { Tunnel = default(EndpointRef) })), "Endpoints[0].Tunnel");
	}

	[TestMethod]
	public void A_sql_server_instance_is_the_name_after_the_backslash()
	{
		SqlServerEndpoint sql = new() { Id = Samples.Id(602), Name = "erp", Instance = "SQLEXPRESS" };

		Assert.IsEmpty(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), sql)));
		Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), sql with { Instance = "HOST\\SQLEXPRESS" })), "Endpoints[0].Instance");
		Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), sql with { Instance = "a,1433" })), "Endpoints[0].Instance");
	}

	[TestMethod]
	public void Windows_authentication_keeps_neither_an_account_name_nor_a_password()
	{
		HostProfile profile = Samples.Profile(1);
		SqlServerEndpoint sql = new() { Id = Samples.Id(602), Name = "erp", Authentication = SqlServerAuthentication.WindowsIntegrated };

		Assert.IsEmpty(Samples.Problems(Samples.WithEndpoints(profile, sql)));
		Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(profile, sql with { UserName = "sa" })), "Endpoints[0].UserName");
		Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(profile, sql with { Password = new SecretRef(profile.Id, sql.Id, SecretPurpose.Password) })), "Endpoints[0].Password");
	}

	// ---- The set ----

	[TestMethod]
	public void Identities_and_names_are_unique_in_the_set_and_a_problem_names_the_profile_by_position()
	{
		ImmutableArray<ProfileProblem> sameId = ProfileValidator.ValidateSet([Samples.Profile(1), Samples.Profile(1, "other")]);
		Samples.AssertHasProblem(sameId, "Profiles[1].Id");

		ImmutableArray<ProfileProblem> sameName = ProfileValidator.ValidateSet([Samples.Profile(1, "Web"), Samples.Profile(2, "web")]);
		Samples.AssertHasProblem(sameName, "Profiles[1].Name");
	}

	[TestMethod]
	public void The_set_reports_every_problem_it_finds_not_only_the_first()
	{
		HostProfile broken = Samples.Profile(1) with { Name = "", Address = "no good", Version = 0 };

		ImmutableArray<ProfileProblem> problems = ProfileValidator.ValidateSet([broken]);

		Samples.AssertHasProblem(problems, "Profiles[0].Name");
		Samples.AssertHasProblem(problems, "Profiles[0].Address");
		Samples.AssertHasProblem(problems, "Profiles[0].Version");
	}

	[TestMethod]
	public void The_number_of_profiles_is_limited_and_checked_before_any_profile_is_examined()
	{
		HostProfile[] tooMany = [.. Enumerable.Range(1, ProfileLimits.MaxProfiles + 1).Select(i => Samples.Profile(i))];

		ImmutableArray<ProfileProblem> problems = ProfileValidator.ValidateSet(tooMany);

		Assert.HasCount(1, problems);
		Assert.AreEqual("Profiles", problems[0].Path);
	}

	[TestMethod]
	public void A_jump_host_or_tunnel_must_point_to_an_existing_ssh_endpoint()
	{
		HostProfile target = Samples.WithEndpoints(Samples.Profile(1, "target"), Samples.Ssh(1));
		SshEndpoint viaMissingProfile = Samples.Ssh(2) with { JumpHost = new EndpointRef(Samples.Id(99), Samples.Ssh(1).Id) };
		SshEndpoint viaMissingEndpoint = Samples.Ssh(3) with { JumpHost = new EndpointRef(target.Id, Samples.Id(98)) };
		RdpEndpoint rdp = new() { Id = Samples.Id(610), Name = "desktop" };
		HostProfile rdpHost = Samples.WithEndpoints(Samples.Profile(3, "rdp host"), rdp);
		SshEndpoint viaNonSsh = Samples.Ssh(4) with { JumpHost = new EndpointRef(rdpHost.Id, rdp.Id) };
		SshEndpoint good = Samples.Ssh(5) with { JumpHost = new EndpointRef(target.Id, Samples.Ssh(1).Id) };

		HostProfile client = Samples.WithEndpoints(Samples.Profile(2, "client"), viaMissingProfile, viaMissingEndpoint, viaNonSsh, good);

		ImmutableArray<ProfileProblem> problems = ProfileValidator.ValidateSet([target, client, rdpHost]);

		Samples.AssertHasProblem(problems, "Profiles[1].Endpoints[0].JumpHost");
		Samples.AssertHasProblem(problems, "Profiles[1].Endpoints[1].JumpHost");
		Samples.AssertHasProblem(problems, "Profiles[1].Endpoints[2].JumpHost");
		Samples.AssertNoProblemAt(problems, "Profiles[1].Endpoints[3].JumpHost");
	}

	[TestMethod]
	public void A_tunnel_needs_a_service_a_login_to_go_through_and_a_local_port_that_can_exist()
	{
		TunnelEndpoint tunnel = new() { Id = Samples.Id(620), Name = "desktop", Port = 3389, Via = new EndpointRef(Samples.Id(2), Samples.Id(621)) };

		Assert.IsEmpty(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), tunnel)));
		Assert.IsEmpty(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), tunnel with { LocalPort = 1 })));
		Assert.IsEmpty(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), tunnel with { LocalPort = 65535, Port = 65535 })));
		Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), tunnel with { Via = default(EndpointRef) })), "Endpoints[0].Via");
		Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), tunnel with { Via = new EndpointRef(Guid.Empty, Samples.Id(621)) })), "Endpoints[0].Via");
		Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), tunnel with { Via = new EndpointRef(Samples.Id(2), Guid.Empty) })), "Endpoints[0].Via");
		Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), tunnel with { Port = 0 })), "Endpoints[0].Port");
		Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), tunnel with { Port = 65536 })), "Endpoints[0].Port");
		Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), tunnel with { LocalPort = -1 })), "Endpoints[0].LocalPort");
		Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), tunnel with { LocalPort = 65536 })), "Endpoints[0].LocalPort");
		Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), tunnel with { UserName = "root" })), "Endpoints[0].UserName");
		Samples.AssertHasProblem(Samples.Problems(Samples.WithEndpoints(Samples.Profile(1), tunnel with { Host = "not a host" })), "Endpoints[0].Host");
		Assert.IsEmpty(tunnel.GetSecretReferences());
	}

	[TestMethod]
	public void The_text_of_a_tunnel_is_trimmed_and_its_host_written_in_canonical_form()
	{
		TunnelEndpoint tunnel = new() { Id = Samples.Id(622), Name = "  desktop  ", Host = " DESKTOP.Example.Test. ", UserName = "   ", Port = 3389, Via = new EndpointRef(Samples.Id(2), Samples.Id(621)) };

		TunnelEndpoint normalized = (TunnelEndpoint)ProfileValidator.Normalize(Samples.WithEndpoints(Samples.Profile(1), tunnel)).Endpoints[0];

		Assert.AreEqual("desktop", normalized.Name);
		Assert.AreEqual("desktop.example.test", normalized.Host);
		Assert.IsNull(normalized.UserName);
		Assert.AreEqual(tunnel.Via, normalized.Via);
		Assert.AreEqual(0, normalized.LocalPort);
	}

	[TestMethod]
	public void A_tunnel_must_go_through_an_ssh_endpoint_that_exists()
	{
		HostProfile jump = Samples.WithEndpoints(Samples.Profile(1, "jump"), Samples.Ssh(1));
		RdpEndpoint rdp = new() { Id = Samples.Id(630), Name = "desktop" };
		HostProfile tunnels = Samples.WithEndpoints(
			Samples.Profile(2, "tunnels"),
			new TunnelEndpoint { Id = Samples.Id(631), Name = "good", Port = 3389, Via = new EndpointRef(jump.Id, Samples.Ssh(1).Id) },
			new TunnelEndpoint { Id = Samples.Id(632), Name = "to rdp", Port = 3389, Via = new EndpointRef(Samples.Id(2), rdp.Id) },
			new TunnelEndpoint { Id = Samples.Id(633), Name = "missing", Port = 3389, Via = new EndpointRef(Samples.Id(77), Samples.Id(78)) },
			rdp);

		ImmutableArray<ProfileProblem> problems = ProfileValidator.ValidateSet([jump, tunnels]);

		Samples.AssertNoProblemAt(problems, "Profiles[1].Endpoints[0].Via");
		Samples.AssertHasProblem(problems, "Profiles[1].Endpoints[1].Via");
		Samples.AssertHasProblem(problems, "Profiles[1].Endpoints[2].Via");
	}

	[TestMethod]
	public void A_tunnel_without_a_login_is_one_problem_and_not_also_a_login_that_does_not_exist()
	{
		TunnelEndpoint tunnel = new() { Id = Samples.Id(634), Name = "nowhere", Port = 3389, Via = default };

		ImmutableArray<ProfileProblem> problems = ProfileValidator.ValidateSet([Samples.WithEndpoints(Samples.Profile(1), tunnel)]);

		Assert.AreEqual("Profiles[0].Endpoints[0].Via", Assert.ContainsSingle(problems).Path);
	}

	[TestMethod]
	public void A_database_tunnel_must_point_to_an_ssh_endpoint_too()
	{
		HostProfile jump = Samples.WithEndpoints(Samples.Profile(1, "jump"), Samples.Ssh(1));
		RdpEndpoint rdp = new() { Id = Samples.Id(610), Name = "desktop" };
		HostProfile databases = Samples.WithEndpoints(
			Samples.Profile(2, "databases"),
			new PostgreSqlEndpoint { Id = Samples.Id(611), Name = "good", Database = "a", Tunnel = new EndpointRef(jump.Id, Samples.Ssh(1).Id) },
			new PostgreSqlEndpoint { Id = Samples.Id(612), Name = "to rdp", Database = "a", Tunnel = new EndpointRef(Samples.Id(2), rdp.Id) },
			new SqlServerEndpoint { Id = Samples.Id(613), Name = "missing", Tunnel = new EndpointRef(Samples.Id(77), Samples.Id(78)) },
			rdp);

		ImmutableArray<ProfileProblem> problems = ProfileValidator.ValidateSet([jump, databases]);

		Samples.AssertNoProblemAt(problems, "Profiles[1].Endpoints[0].Tunnel");
		Samples.AssertHasProblem(problems, "Profiles[1].Endpoints[1].Tunnel");
		Samples.AssertHasProblem(problems, "Profiles[1].Endpoints[2].Tunnel");
	}

	[TestMethod]
	public void An_endpoint_cannot_be_its_own_jump_host_and_jump_hosts_cannot_form_a_cycle()
	{
		SshEndpoint self = Samples.Ssh(1) with { JumpHost = new EndpointRef(Samples.Id(1), Samples.Ssh(1).Id) };
		Samples.AssertHasProblem(ProfileValidator.ValidateSet([Samples.WithEndpoints(Samples.Profile(1), self)]), "Profiles[0].Endpoints[0].JumpHost");

		SshEndpoint a = Samples.Ssh(1) with { JumpHost = new EndpointRef(Samples.Id(2), Samples.Ssh(2).Id) };
		SshEndpoint b = Samples.Ssh(2) with { JumpHost = new EndpointRef(Samples.Id(1), Samples.Ssh(1).Id) };
		ImmutableArray<ProfileProblem> cycle = ProfileValidator.ValidateSet([Samples.WithEndpoints(Samples.Profile(1), a), Samples.WithEndpoints(Samples.Profile(2), b)]);

		Samples.AssertHasProblem(cycle, "Profiles[0].Endpoints[0].JumpHost");
		Samples.AssertHasProblem(cycle, "Profiles[1].Endpoints[0].JumpHost");
	}

	[TestMethod]
	public void A_chain_of_five_jump_hosts_is_accepted_and_six_are_not()
	{
		// Profile n reaches profile n + 1 through one jump host; the last profile is reached directly.
		HostProfile[] Chain(int jumpHosts)
		{
			HostProfile[] profiles = new HostProfile[jumpHosts + 1];
			for (int index = 0; index <= jumpHosts; index++)
			{
				int number = index + 1;
				SshEndpoint ssh = Samples.Ssh(number);
				if (index < jumpHosts)
					ssh = ssh with { JumpHost = new EndpointRef(Samples.Id(number + 1), Samples.Ssh(number + 1).Id) };

				profiles[index] = Samples.WithEndpoints(Samples.Profile(number), ssh);
			}

			return profiles;
		}

		Assert.IsEmpty(ProfileValidator.ValidateSet(Chain(ProfileLimits.MaxJumpHostDepth)));

		ImmutableArray<ProfileProblem> tooLong = ProfileValidator.ValidateSet(Chain(ProfileLimits.MaxJumpHostDepth + 1));
		Samples.AssertHasProblem(tooLong, "Profiles[0].Endpoints[0].JumpHost");
		Samples.AssertNoProblemAt(tooLong, "Profiles[1].Endpoints[0].JumpHost");
	}

	[TestMethod]
	public void A_cross_profile_secret_reference_is_a_problem_even_when_the_other_profile_exists()
	{
		HostProfile first = Samples.WithEndpoints(Samples.Profile(1), Samples.Ssh(1));
		SshEndpoint thief = Samples.Ssh(2) with { Password = new SecretRef(first.Id, Samples.Ssh(1).Id, SecretPurpose.Password) };
		HostProfile second = Samples.WithEndpoints(Samples.Profile(2), thief);

		ImmutableArray<ProfileProblem> problems = ProfileValidator.ValidateSet([first, second]);

		Samples.AssertHasProblem(problems, "Profiles[1].Endpoints[0].Password");
	}

	// ---- The exception ----

	[TestMethod]
	public void The_exception_lists_the_first_problems_and_counts_the_rest()
	{
		ImmutableArray<ProfileProblem> problems = [.. Enumerable.Range(1, 8).Select(i => new ProfileProblem($"Path{i}", $"Message{i}"))];

		ProfileValidationException exception = new(problems);

		StringAssert.Contains(exception.Message, "Path1: Message1");
		StringAssert.Contains(exception.Message, "Path5: Message5");
		Assert.DoesNotContain("Path6", exception.Message, StringComparison.Ordinal);
		StringAssert.Contains(exception.Message, "and 3 more");
		Assert.HasCount(8, exception.Problems);
	}

	[TestMethod]
	public void ThrowIfInvalid_throws_with_the_problems_and_accepts_a_valid_profile()
	{
		ProfileValidator.ThrowIfInvalid(Samples.Profile(1));

		ProfileValidationException exception = Assert.ThrowsExactly<ProfileValidationException>(() => ProfileValidator.ThrowIfInvalid(Samples.Profile(1) with { Name = "" }));

		Samples.AssertHasProblem(exception.Problems, "Name");
	}
}
