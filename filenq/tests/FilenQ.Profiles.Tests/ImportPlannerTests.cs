// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Import;
using FilenQ.Profiles.Storage;

namespace FilenQ.Profiles.Tests;

[TestClass]
public sealed class ImportPlannerTests
{
	private const string From = "/home/tester/.ssh/config";

	private static ImportCandidate Ssh(string name, string address = "host.example.test", Action<ImportCandidateEdit>? edit = null)
	{
		ImportCandidateEdit values = new() { Name = name, Address = address };

		edit?.Invoke(values);

		return new ImportCandidate
		{
			Source = ImportSource.OpenSshConfig,
			Name = values.Name,
			Address = values.Address,
			Protocol = ImportProtocol.Ssh,
			Port = values.Port,
			UserName = values.UserName,
			Authentication = values.Authentication,
			PrivateKeyPath = values.PrivateKeyPath,
			JumpHostName = values.JumpHostName,
			Notes = [.. values.Notes],
		};
	}

	private static ImportCandidate Ftp(string name, string address = "files.example.test", FtpSecurity security = FtpSecurity.ExplicitTls, int? port = null)
		=> new()
		{
			Source = ImportSource.WinScp,
			Name = name,
			Address = address,
			Protocol = ImportProtocol.Ftp,
			Port = port,
			FtpSecurity = security,
			RemoteFolder = "/pub",
		};

	private static ImportPlan Plan(IReadOnlyList<ImportCandidate> chosen, IReadOnlyList<ImportCandidate>? available = null, ImmutableArray<HostProfile> existing = default)
		=> ImportPlanner.Plan(chosen, available ?? chosen, existing.IsDefault ? [] : existing, From);

	[TestMethod]
	public void Nothing_chosen_plans_nothing()
	{
		ImportPlan plan = Plan([]);

		Assert.AreEqual(0, plan.Profiles.Length);
		Assert.AreEqual(0, plan.Skipped.Length);
		Assert.AreEqual(0, plan.Problems.Length);
	}

	[TestMethod]
	public void A_host_becomes_a_profile_that_is_valid_on_its_own_and_carries_what_the_candidate_had()
	{
		ImportCandidate candidate = Ssh("Web", "Web.Example.TEST", edit => { edit.Port = 2200; edit.UserName = "deploy"; edit.Authentication = SshAuthMethod.PrivateKey; edit.PrivateKeyPath = "/keys/web"; });

		ImportPlan plan = Plan([candidate]);

		PlannedProfile planned = plan.Profiles.Single();
		SshEndpoint endpoint = (SshEndpoint)planned.Profile.Endpoints.Single();

		Assert.AreEqual("Web", planned.Profile.Name);
		Assert.AreEqual("web.example.test", planned.Profile.Address);
		CollectionAssert.AreEqual(new[] { ImportPlanner.ImportedLabel }, planned.Profile.Labels.ToArray());
		Assert.AreEqual(2200, endpoint.Port);
		Assert.AreEqual("deploy", endpoint.UserName);
		Assert.AreEqual(SshAuthMethod.PrivateKey, endpoint.Authentication);
		Assert.AreEqual("/keys/web", endpoint.PrivateKeyPath);
		Assert.IsNull(endpoint.JumpHost);
		Assert.IsFalse(planned.PulledIn);
		Assert.AreEqual(0, ProfileValidator.Validate(planned.Profile).Length);
		Assert.AreEqual(0, plan.Problems.Length);
		Assert.IsNull(endpoint.Password, "a secret is never imported");
		Assert.IsNull(endpoint.KeyPassphrase);
	}

	[TestMethod]
	public void Without_a_port_or_a_user_the_usual_port_stands_and_no_user_is_set()
	{
		SshEndpoint endpoint = (SshEndpoint)Plan([Ssh("a")]).Profiles.Single().Profile.Endpoints.Single();

		Assert.AreEqual(22, endpoint.Port);
		Assert.IsNull(endpoint.UserName);
		Assert.AreEqual(SshAuthMethod.Password, endpoint.Authentication);
	}

	[TestMethod]
	public void A_key_path_is_kept_for_a_key_login_only()
	{
		SshEndpoint agent = (SshEndpoint)Plan([Ssh("a", edit: e => { e.Authentication = SshAuthMethod.Agent; e.PrivateKeyPath = "/keys/a"; })]).Profiles.Single().Profile.Endpoints.Single();
		SshEndpoint password = (SshEndpoint)Plan([Ssh("b", edit: e => { e.Authentication = SshAuthMethod.Password; e.PrivateKeyPath = "/keys/b"; })]).Profiles.Single().Profile.Endpoints.Single();

		Assert.IsNull(agent.PrivateKeyPath);
		Assert.IsNull(password.PrivateKeyPath);
	}

	[TestMethod]
	public void The_notes_of_the_profile_say_where_it_comes_from_and_hold_the_warnings_and_not_the_information()
	{
		ImportCandidate candidate = Ssh("a", edit: e =>
		{
			e.Notes.Add(new ImportNote(ImportNoteKind.Warning, "ProxyCommand is not imported."));
			e.Notes.Add(new ImportNote(ImportNoteKind.Information, "Only information."));
		});

		string notes = Plan([candidate]).Profiles.Single().Profile.Notes!;

		Assert.IsTrue(notes.StartsWith("Imported from the OpenSSH configuration: " + From + ".", StringComparison.Ordinal), notes);
		Assert.IsTrue(notes.Contains("- ProxyCommand is not imported.", StringComparison.Ordinal));
		Assert.IsFalse(notes.Contains("Only information", StringComparison.Ordinal));
	}

	[TestMethod]
	public void Notes_from_a_file_that_someone_else_wrote_cannot_carry_a_control_character_into_a_profile()
	{
		ImportCandidate candidate = Ssh("a", edit: e => e.Notes.Add(new ImportNote(ImportNoteKind.Warning, "bad\u0001text\u001b[31m")));

		PlannedProfile planned = Plan([candidate]).Profiles.Single();

		Assert.IsFalse(planned.Profile.Notes!.Any(c => char.IsControl(c) && c is not '\n'));
		Assert.AreEqual(0, ProfileValidator.Validate(planned.Profile).Length);
	}

	[TestMethod]
	public void Notes_that_would_be_longer_than_a_profile_takes_are_cut_with_an_ellipsis()
	{
		ImportCandidate candidate = Ssh("a", edit: e =>
		{
			for (int number = 0; number < 100; number++)
				e.Notes.Add(new ImportNote(ImportNoteKind.Warning, new string('x', 200)));
		});

		string notes = Plan([candidate]).Profiles.Single().Profile.Notes!;

		Assert.IsTrue(notes.Length <= ProfileLimits.MaxNotesLength);
		Assert.IsTrue(notes.EndsWith("- …", StringComparison.Ordinal));
	}

	[TestMethod]
	public void A_name_that_is_taken_gets_a_number_and_the_comparison_ignores_case()
	{
		ImmutableArray<HostProfile> existing = [Samples.Profile(1, "Web"), Samples.Profile(2, "web (2)")];

		ImportPlan plan = Plan([Ssh("web", "a.example.test"), Ssh("WEB", "b.example.test")], existing: existing);

		CollectionAssert.AreEqual(new[] { "web (3)", "WEB (4)" }, plan.Profiles.Select(planned => planned.Profile.Name).ToArray());
	}

	[TestMethod]
	public void Two_hosts_of_one_import_with_the_same_name_do_not_share_it()
	{
		ImportPlan plan = Plan([Ssh("db", "a.example.test"), Ssh("db", "b.example.test")]);

		CollectionAssert.AreEqual(new[] { "db", "db (2)" }, plan.Profiles.Select(planned => planned.Profile.Name).ToArray());
	}

	[TestMethod]
	public void A_name_is_cut_to_what_a_profile_takes_and_the_number_still_fits()
	{
		string longName = new('n', ProfileLimits.MaxNameLength + 40);
		ImmutableArray<HostProfile> existing = [Samples.Profile(1, new string('n', ProfileLimits.MaxNameLength))];

		ImportPlan plan = Plan([Ssh(longName)], existing: existing);

		string name = plan.Profiles.Single().Profile.Name;

		Assert.AreEqual(ProfileLimits.MaxNameLength, name.Length);
		Assert.IsTrue(name.EndsWith(" (2)", StringComparison.Ordinal));
		Assert.AreEqual(0, plan.Problems.Length);
	}

	[TestMethod]
	public void A_name_with_control_characters_or_without_text_is_made_usable()
	{
		ImportPlan plan = Plan([Ssh("a\tb\u0007c", "one.example.test"), Ssh("   ", "two.example.test")]);

		CollectionAssert.AreEqual(new[] { "abc", "two.example.test" }, plan.Profiles.Select(planned => planned.Profile.Name).ToArray());
	}

	[TestMethod]
	public void A_login_that_is_already_in_the_list_is_not_added_again_and_the_reason_names_the_profile()
	{
		HostProfile present = Samples.Profile(1, "Existing") with
		{
			Address = "host.example.test",
			Endpoints = [new SshEndpoint { Id = Samples.Id(501), Port = 22, UserName = "ops" }],
		};

		ImportPlan plan = Plan([Ssh("again", edit: e => e.UserName = "ops")], existing: [present]);

		Assert.AreEqual(0, plan.Profiles.Length);
		Assert.AreEqual(1, plan.Skipped.Length);
		Assert.IsTrue(plan.Skipped[0].Reason.Contains("\"Existing\"", StringComparison.Ordinal), plan.Skipped[0].Reason);
	}

	[TestMethod]
	public void A_login_with_another_user_another_port_another_kind_or_another_address_is_a_new_host()
	{
		HostProfile present = Samples.Profile(1, "Existing") with
		{
			Address = "host.example.test",
			Endpoints = [new SshEndpoint { Id = Samples.Id(501), Port = 22, UserName = "ops" }],
		};

		ImportPlan plan = Plan(
			[
				Ssh("other-user", edit: e => e.UserName = "root"),
				Ssh("no-user"),
				Ssh("other-port", edit: e => { e.UserName = "ops"; e.Port = 2200; }),
				Ssh("other-address", "else.example.test", e => e.UserName = "ops"),
				Ftp("as-ftp", "host.example.test"),
			],
			existing: [present]);

		Assert.AreEqual(5, plan.Profiles.Length);
		Assert.AreEqual(0, plan.Skipped.Length);
	}

	[TestMethod]
	public void The_same_login_twice_in_one_import_is_added_once()
	{
		ImportPlan plan = Plan([Ssh("first", edit: e => e.UserName = "ops"), Ssh("second", edit: e => e.UserName = "ops")]);

		Assert.AreEqual(1, plan.Profiles.Length);
		Assert.AreEqual("second", plan.Skipped.Single().Candidate.Name);
		Assert.IsTrue(plan.Skipped[0].Reason.Contains("\"first\"", StringComparison.Ordinal));
	}

	[TestMethod]
	public void A_user_name_is_compared_as_it_is_written_and_a_blank_one_is_no_user()
	{
		HostProfile present = Samples.Profile(1, "Existing") with
		{
			Address = "host.example.test",
			Endpoints = [new SshEndpoint { Id = Samples.Id(501), Port = 22, UserName = null }],
		};

		Assert.AreEqual(0, Plan([Ssh("blank", edit: e => e.UserName = "  ")], existing: [present]).Profiles.Length);
		Assert.AreEqual(1, Plan([Ssh("case", edit: e => e.UserName = "Ops")], existing: [present]).Profiles.Length);
	}

	[TestMethod]
	public void An_address_that_is_not_one_is_skipped_with_the_reason()
	{
		ImportPlan plan = Plan([Ssh("bad", "not an address"), Ssh("good")]);

		Assert.AreEqual("good", plan.Profiles.Single().Candidate.Name);
		Assert.AreEqual("bad", plan.Skipped.Single().Candidate.Name);
		Assert.IsTrue(plan.Skipped[0].Reason.Contains("not valid", StringComparison.Ordinal));
	}

	[TestMethod]
	public void A_candidate_that_a_profile_cannot_hold_is_skipped_and_nothing_else_is_stopped()
	{
		ImportPlan plan = Plan([Ssh("bad-port", edit: e => e.Port = 70000), Ssh("no-key", edit: e => e.Authentication = SshAuthMethod.PrivateKey), Ssh("fine")]);

		CollectionAssert.AreEqual(new[] { "fine" }, plan.Profiles.Select(planned => planned.Candidate.Name).ToArray());
		Assert.AreEqual(2, plan.Skipped.Length);
		Assert.IsTrue(plan.Skipped.All(skip => skip.Reason.StartsWith("It cannot be saved", StringComparison.Ordinal)));
	}

	[TestMethod]
	public void A_host_that_others_go_through_is_added_first_even_when_it_is_not_chosen_and_the_jump_refers_to_it()
	{
		ImportCandidate bastion = Ssh("bastion", "b.example.test");
		ImportCandidate inner = Ssh("inner", "i.example.test", e => e.JumpHostName = "bastion");

		ImportPlan plan = Plan([inner], available: [inner, bastion]);

		Assert.AreEqual(2, plan.Profiles.Length);
		Assert.AreEqual("bastion", plan.Profiles[0].Candidate.Name);
		Assert.IsTrue(plan.Profiles[0].PulledIn);
		Assert.AreEqual("inner", plan.Profiles[1].Candidate.Name);
		Assert.IsFalse(plan.Profiles[1].PulledIn);

		SshEndpoint bastionEndpoint = (SshEndpoint)plan.Profiles[0].Profile.Endpoints.Single();
		SshEndpoint innerEndpoint = (SshEndpoint)plan.Profiles[1].Profile.Endpoints.Single();

		Assert.AreEqual(new EndpointRef(plan.Profiles[0].Profile.Id, bastionEndpoint.Id), innerEndpoint.JumpHost);
		Assert.AreEqual(0, plan.Problems.Length);
	}

	[TestMethod]
	public void A_chain_is_added_from_its_end_to_its_start_whatever_the_order_of_the_choice()
	{
		ImportCandidate a = Ssh("a", "a.example.test");
		ImportCandidate b = Ssh("b", "b.example.test", e => e.JumpHostName = "a");
		ImportCandidate c = Ssh("c", "c.example.test", e => e.JumpHostName = "b");

		ImportPlan plan = Plan([c, a], available: [a, b, c]);

		CollectionAssert.AreEqual(new[] { "a", "b", "c" }, plan.Profiles.Select(planned => planned.Candidate.Name).ToArray());
		CollectionAssert.AreEqual(new[] { true, false }, new[] { plan.Profiles[1].PulledIn, plan.Profiles[0].PulledIn });
		Assert.AreEqual(0, plan.Problems.Length);
	}

	[TestMethod]
	public void A_jump_host_that_is_already_in_the_list_is_the_one_that_the_new_host_goes_through()
	{
		HostProfile present = Samples.Profile(1, "Existing bastion") with
		{
			Address = "b.example.test",
			Endpoints = [new SshEndpoint { Id = Samples.Id(501), Port = 22 }],
		};

		ImportCandidate bastion = Ssh("bastion", "b.example.test");
		ImportCandidate inner = Ssh("inner", "i.example.test", e => e.JumpHostName = "bastion");

		ImportPlan plan = Plan([inner], available: [inner, bastion], existing: [present]);

		SshEndpoint innerEndpoint = (SshEndpoint)plan.Profiles.Single().Profile.Endpoints.Single();

		Assert.AreEqual(new EndpointRef(Samples.Id(1), Samples.Id(501)), innerEndpoint.JumpHost);
		Assert.AreEqual(1, plan.Skipped.Count(skip => skip.Candidate.Name == "bastion"), "the jump host itself is not added twice");
		Assert.AreEqual(0, plan.Problems.Length);
	}

	[TestMethod]
	public void A_jump_host_that_cannot_be_added_leaves_the_host_without_a_jump_and_the_notes_say_so()
	{
		ImportCandidate bastion = Ssh("bastion", "not an address");
		ImportCandidate inner = Ssh("inner", "i.example.test", e => e.JumpHostName = "bastion");

		ImportPlan plan = Plan([inner], available: [inner, bastion]);

		PlannedProfile planned = plan.Profiles.Single();

		Assert.IsNull(((SshEndpoint)planned.Profile.Endpoints.Single()).JumpHost);
		Assert.IsTrue(planned.Profile.Notes!.Contains("goes through \"bastion\"", StringComparison.Ordinal), planned.Profile.Notes);
		Assert.AreEqual("bastion", plan.Skipped.Single().Candidate.Name);
	}

	[TestMethod]
	public void A_jump_host_that_the_source_does_not_offer_leaves_the_host_without_a_jump_and_the_notes_say_so()
	{
		ImportCandidate inner = Ssh("inner", "i.example.test", e => e.JumpHostName = "gone");

		PlannedProfile planned = Plan([inner]).Profiles.Single();

		Assert.IsNull(((SshEndpoint)planned.Profile.Endpoints.Single()).JumpHost);
		Assert.IsTrue(planned.Profile.Notes!.Contains("goes through \"gone\"", StringComparison.Ordinal));
	}

	[TestMethod]
	public void Jump_hosts_that_lead_round_in_a_circle_end_the_plan_and_no_host_goes_through_one_that_comes_after_it()
	{
		ImportCandidate a = Ssh("a", "a.example.test", e => e.JumpHostName = "b");
		ImportCandidate b = Ssh("b", "b.example.test", e => e.JumpHostName = "a");

		ImportPlan plan = Plan([a, b]);

		Assert.AreEqual(2, plan.Profiles.Length);
		Assert.AreEqual(0, plan.Problems.Length, "what is planned must be a set that the store takes");

		EndpointRef?[] jumps = [.. plan.Profiles.Select(planned => ((SshEndpoint)planned.Profile.Endpoints.Single()).JumpHost)];

		Assert.AreEqual(1, jumps.Count(jump => jump is null), "one of the two is cut");
	}

	[TestMethod]
	public void A_host_that_goes_through_itself_is_added_without_a_jump()
	{
		ImportCandidate a = Ssh("a", edit: e => e.JumpHostName = "a");

		PlannedProfile planned = Plan([a]).Profiles.Single();

		Assert.IsNull(((SshEndpoint)planned.Profile.Endpoints.Single()).JumpHost);
	}

	[TestMethod]
	public void An_FTP_login_has_its_usual_port_for_its_security_and_no_jump()
	{
		ImportPlan plan = Plan([Ftp("explicit"), Ftp("implicit", "i.example.test", FtpSecurity.ImplicitTls), Ftp("plain", "p.example.test", FtpSecurity.None), Ftp("custom", "c.example.test", port: 2121)]);

		FtpEndpoint[] endpoints = [.. plan.Profiles.Select(planned => (FtpEndpoint)planned.Profile.Endpoints.Single())];

		CollectionAssert.AreEqual(new[] { 21, 990, 21, 2121 }, endpoints.Select(endpoint => endpoint.Port).ToArray());
		CollectionAssert.AreEqual(new[] { FtpSecurity.ExplicitTls, FtpSecurity.ImplicitTls, FtpSecurity.None, FtpSecurity.ExplicitTls }, endpoints.Select(endpoint => endpoint.Security).ToArray());
		Assert.IsTrue(endpoints.All(endpoint => endpoint.DefaultRemoteFolder == "/pub" && endpoint.Password is null));
		Assert.IsTrue(plan.Profiles.All(planned => planned.Profile.Notes!.StartsWith("Imported from WinSCP:", StringComparison.Ordinal)));
	}

	[TestMethod]
	public void The_logins_without_encryption_of_a_plan_are_named_in_its_order_and_the_plan_asks_for_the_agreement_to_them()
	{
		ImportPlan plan = Plan([Ssh("shell"), Ftp("explicit", "e.example.test"), Ftp("plain", "p.example.test", FtpSecurity.None), Ftp("implicit", "i.example.test", FtpSecurity.ImplicitTls), Ftp("plain-too", "q.example.test", FtpSecurity.None)]);

		CollectionAssert.AreEqual(new[] { "plain", "plain-too" }, plan.PlainFtpProfiles.Select(static planned => planned.Candidate.Name).ToArray());
		Assert.AreEqual(ImportConsent.PlainFtp, plan.RequiredConsent);
	}

	[TestMethod]
	public void A_plan_with_only_encrypted_logins_asks_for_no_agreement()
	{
		ImportPlan plan = Plan([Ssh("shell"), Ftp("explicit", "e.example.test"), Ftp("implicit", "i.example.test", FtpSecurity.ImplicitTls)]);

		Assert.IsEmpty(plan.PlainFtpProfiles);
		Assert.AreEqual(ImportConsent.None, plan.RequiredConsent);
	}

	[TestMethod]
	public void A_plan_that_has_nothing_or_was_never_filled_in_asks_for_no_agreement()
	{
		ImportPlan unset = new(default, default, default);

		Assert.IsEmpty(ImportPlan.Empty.PlainFtpProfiles);
		Assert.AreEqual(ImportConsent.None, ImportPlan.Empty.RequiredConsent);
		Assert.IsEmpty(unset.PlainFtpProfiles);
		Assert.AreEqual(ImportConsent.None, unset.RequiredConsent);
	}

	[TestMethod]
	public void A_login_without_encryption_that_is_left_out_because_it_is_there_already_is_not_counted()
	{
		HostProfile present = Samples.Profile(1, "Existing") with
		{
			Address = "p.example.test",
			Endpoints = [new FtpEndpoint { Id = Samples.Id(501), Port = 21 }],
		};

		ImportPlan plan = Plan([Ftp("again", "p.example.test", FtpSecurity.None), Ftp("new", "n.example.test", FtpSecurity.None)], existing: [present]);

		Assert.AreEqual("again", plan.Skipped.Single().Candidate.Name);
		Assert.AreEqual("new", plan.PlainFtpProfiles.Single().Candidate.Name);
	}

	[TestMethod]
	public void A_profile_counts_once_when_any_of_its_ftp_logins_has_no_encryption_and_not_when_only_other_logins_have_none()
	{
		ImportCandidate candidate = Ftp("any");
		PlannedProfile Planned(params ProfileEndpoint[] logins)
			=> new(candidate, Samples.Profile(1) with { Endpoints = [.. logins] }, PulledIn: false);

		FtpEndpoint plain = new() { Id = Samples.Id(501), Port = 21, Security = FtpSecurity.None };
		FtpEndpoint encrypted = new() { Id = Samples.Id(502), Port = 21, Security = FtpSecurity.ExplicitTls };
		PlannedProfile bothKinds = Planned(encrypted, plain);
		PlannedProfile twice = Planned(plain, plain with { Id = Samples.Id(503) });
		PlannedProfile sshOnly = Planned(Samples.Ssh(1));
		PlannedProfile sshAndEncrypted = Planned(Samples.Ssh(1), encrypted);
		PlannedProfile none = Planned();

		ImportPlan plan = new([sshOnly, bothKinds, sshAndEncrypted, twice, none], [], []);

		CollectionAssert.AreEqual(new[] { bothKinds, twice }, plan.PlainFtpProfiles.ToArray());
	}

	[TestMethod]
	public void An_FTP_candidate_with_a_jump_host_name_does_not_get_one()
	{
		ImportCandidate bastion = Ssh("bastion", "b.example.test");
		ImportCandidate ftp = Ftp("files") with { JumpHostName = "bastion" };

		ImportPlan plan = Plan([ftp], available: [ftp, bastion]);

		Assert.AreEqual("files", plan.Profiles.Single().Candidate.Name, "an FTP login goes through no jump host, so the host that it names does not come along");
		Assert.IsInstanceOfType<FtpEndpoint>(plan.Profiles.Single().Profile.Endpoints.Single());
	}

	[TestMethod]
	public async Task A_plan_can_be_written_to_the_store_in_its_order_and_the_jump_hosts_resolve()
	{
		ImportCandidate bastion = Ssh("bastion", "b.example.test", e => e.UserName = "jump");
		ImportCandidate mid = Ssh("mid", "m.example.test", e => e.JumpHostName = "bastion");
		ImportCandidate inner = Ssh("inner", "i.example.test", e => e.JumpHostName = "mid");

		using StoreFixture fixture = new();

		ImportPlan plan = Plan([inner, mid, bastion]);

		foreach (PlannedProfile planned in plan.Profiles)
			_ = await fixture.Store.AddAsync(planned.Profile, CancellationToken.None);

		ProfileStoreSnapshot snapshot = await fixture.Store.LoadAsync(CancellationToken.None);

		Assert.AreEqual(ProfileStoreStatus.Ok, snapshot.Status);
		Assert.AreEqual(3, snapshot.Profiles.Length);

		HostProfile innerProfile = snapshot.Profiles.Single(profile => profile.Name == "inner");
		EndpointRef toMid = ((SshEndpoint)innerProfile.Endpoints.Single()).JumpHost!.Value;
		HostProfile midProfile = snapshot.Find(toMid.ProfileId)!;

		Assert.AreEqual("mid", midProfile.Name);
		Assert.AreEqual("bastion", snapshot.Find(((SshEndpoint)midProfile.Endpoints.Single()).JumpHost!.Value.ProfileId)!.Name);
	}

	[TestMethod]
	public void A_second_import_of_the_same_hosts_adds_nothing()
	{
		ImportCandidate bastion = Ssh("bastion", "b.example.test");
		ImportCandidate inner = Ssh("inner", "i.example.test", e => e.JumpHostName = "bastion");

		ImportPlan first = Plan([bastion, inner]);
		ImportPlan second = Plan([bastion, inner], existing: [.. first.Profiles.Select(planned => planned.Profile)]);

		Assert.AreEqual(2, first.Profiles.Length);
		Assert.AreEqual(0, second.Profiles.Length);
		Assert.AreEqual(2, second.Skipped.Length);
	}

	[TestMethod]
	public void A_jump_host_that_is_in_the_list_with_other_logins_too_is_the_endpoint_with_its_own_port_and_user()
	{
		HostProfile present = Samples.Profile(1, "Existing bastion") with
		{
			Address = "b.example.test",
			Endpoints =
			[
				new SshEndpoint { Id = Samples.Id(501), Port = 2222, UserName = "carol" },
				new SshEndpoint { Id = Samples.Id(502), Port = 2222, UserName = "bob" },
			],
		};

		ImportCandidate bastion = Ssh("bastion", "b.example.test", e =>
		{
			e.Port = 2222;
			e.UserName = "bob";
		});

		ImportCandidate inner = Ssh("inner", "i.example.test", e => e.JumpHostName = "bastion");

		ImportPlan plan = Plan([inner], available: [inner, bastion], existing: [present]);

		SshEndpoint innerEndpoint = (SshEndpoint)plan.Profiles.Single().Profile.Endpoints.Single();

		Assert.AreEqual(new EndpointRef(Samples.Id(1), Samples.Id(502)), innerEndpoint.JumpHost);
	}

	[TestMethod]
	public void The_problems_of_a_plan_are_those_of_the_whole_list_when_something_is_added_and_none_when_nothing_is()
	{
		// Two profiles with one name: the store refuses such a list whatever is added to it.
		ImmutableArray<HostProfile> existing = [Samples.Profile(1, "Same"), Samples.Profile(2, "same")];

		ImportPlan added = Plan([Ssh("new", "n.example.test")], existing: existing);
		ImportPlan nothing = Plan([Ssh("bad", "not an address")], existing: existing);

		Assert.AreEqual(1, added.Profiles.Length);
		Assert.IsFalse(added.Problems.IsEmpty);
		Assert.AreEqual(0, nothing.Profiles.Length);
		Assert.AreEqual(0, nothing.Problems.Length);
	}

	[TestMethod]
	public void Notes_that_fill_what_a_profile_takes_exactly_are_not_cut_and_one_more_character_is()
	{
		int bare = Plan([Ssh("a")]).Profiles.Single().Profile.Notes!.Length;

		// A warning is added as a line break, a dash, a space and its text.
		string Notes(int messageLength)
			=> Plan([Ssh("a", edit: e => e.Notes.Add(new ImportNote(ImportNoteKind.Warning, new string('x', messageLength))))]).Profiles.Single().Profile.Notes!;

		string fits = Notes(ProfileLimits.MaxNotesLength - 4 - bare);
		string over = Notes(ProfileLimits.MaxNotesLength - 3 - bare);

		Assert.AreEqual(ProfileLimits.MaxNotesLength - 1, fits.Length);
		Assert.IsTrue(fits.EndsWith("xx", StringComparison.Ordinal));
		Assert.IsTrue(over.EndsWith("- …", StringComparison.Ordinal));
	}

	/// <summary>The fields of a candidate that a test wants to set, so that a candidate (a record with required members) can be built in one place.</summary>
	private sealed class ImportCandidateEdit
	{
		public required string Name { get; set; }

		public required string Address { get; set; }

		public int? Port { get; set; }

		public string? UserName { get; set; }

		public SshAuthMethod Authentication { get; set; } = SshAuthMethod.Password;

		public string? PrivateKeyPath { get; set; }

		public string? JumpHostName { get; set; }

		public List<ImportNote> Notes { get; } = [];
	}
}
