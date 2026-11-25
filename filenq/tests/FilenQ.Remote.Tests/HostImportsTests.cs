// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Text;
using FilenQ.Connections.HostKeys;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Import;
using FilenQ.Profiles.Storage;
using FilenQ.TestSupport;
using FilenQ.TestSupport.Secrets;
using Microsoft.Extensions.Logging;

namespace FilenQ.Remote.Tests;

/// <summary>
/// The service that composes the import: it reads what a source offers, plans against the real host list, writes with the real store and takes over host keys into a store of trusted keys. The files are real
/// files in a temporary home folder; what the importers make of the formats is tested with them.
/// </summary>
[TestClass]
public sealed class HostImportsTests
{
	private const string WebConfig = "Host web\n\tHostName web.example\n\tUser admin\n\tPort 2222\n";
	private const string JumpConfig = "Host app\n\tHostName app.example\n\tUser deploy\n\tProxyJump bastion\n\nHost bastion\n\tHostName bastion.example\n\tUser jump\n";
	private const string PuttyHive = @"HKEY_CURRENT_USER\Software\SimonTatham\PuTTY\Sessions";
	private const string WinScpHive = @"HKEY_CURRENT_USER\Software\Martin Prikryl\WinSCP 2\Sessions";
	private const string WinScpSftpSite = "[Sessions\\Shell]\nHostName=shell.example\nFSProtocol=2\n\n";
	private const string WinScpTlsSite = "[Sessions\\Secure]\nHostName=secure.example\nFSProtocol=5\nFtps=3\n\n";
	private const string WinScpPlainSite = "[Sessions\\Plain]\nHostName=plain.example\nFSProtocol=5\nUserName=anonymous\nFtps=0\n\n";

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow("   ")]
	public async Task Without_a_path_the_configuration_of_the_home_folder_is_read(string? path)
	{
		using Fixture fx = new();
		Fixture.Write(fx.ConfigPath, WebConfig);

		ImportScan scan = await fx.Imports.ScanAsync(HostImportKind.OpenSshConfig, path, Token);

		ImportCandidate web = Assert.ContainsSingle(scan.Candidates);
		Assert.AreEqual(("web", "web.example", 2222, "admin", ImportSource.OpenSshConfig), (web.Name, web.Address, web.Port, web.UserName, web.Source));
	}

	[TestMethod]
	public async Task A_path_that_is_given_is_read_instead_of_the_default_with_the_spaces_around_it_cut_off()
	{
		using Fixture fx = new();
		Fixture.Write(fx.ConfigPath, WebConfig);
		string other = Fixture.Write(Path.Combine(fx.Home, "other.conf"), "Host db\n\tHostName db.example\n");

		ImportScan scan = await fx.Imports.ScanAsync(HostImportKind.OpenSshConfig, $"  {other}  ", Token);

		Assert.AreEqual("db.example", Assert.ContainsSingle(scan.Candidates).Address);
	}

	[TestMethod]
	[DataRow(HostImportKind.PuttyRegFile, "Windows Registry Editor Version 5.00\r\n\r\n[" + PuttyHive + "\\web]\r\n\"HostName\"=\"putty.example\"\r\n", ImportSource.PuTTY, "putty.example")]
	[DataRow(HostImportKind.WinScpIni, "[Sessions\\web]\nHostName=winscp.example\n", ImportSource.WinScp, "winscp.example")]
	[DataRow(HostImportKind.WinScpRegFile, "Windows Registry Editor Version 5.00\r\n\r\n[" + WinScpHive + "\\web]\r\n\"HostName\"=\"winscp-reg.example\"\r\n", ImportSource.WinScp, "winscp-reg.example")]
	public async Task A_source_that_reads_a_file_reads_the_file_that_is_given_with_the_importer_of_its_program(HostImportKind kind, string text, ImportSource source, string address)
	{
		using Fixture fx = new();
		string file = Fixture.Write(Path.Combine(fx.Home, "export.txt"), text);

		ImportScan scan = await fx.Imports.ScanAsync(kind, file, Token);

		ImportCandidate host = Assert.ContainsSingle(scan.Candidates);
		Assert.AreEqual((source, address), (host.Source, host.Address));
	}

	[TestMethod]
	[DataRow(HostImportKind.PuttyRegFile, null)]
	[DataRow(HostImportKind.PuttyRegFile, "")]
	[DataRow(HostImportKind.PuttyRegFile, "   ")]
	[DataRow(HostImportKind.WinScpIni, null)]
	[DataRow(HostImportKind.WinScpIni, " ")]
	[DataRow(HostImportKind.WinScpRegFile, null)]
	[DataRow(HostImportKind.WinScpRegFile, "")]
	public async Task A_source_that_reads_a_file_is_refused_without_a_path(HostImportKind kind, string? path)
	{
		using Fixture fx = new();

		ArgumentException refused = await Assert.ThrowsExactlyAsync<ArgumentException>(() => fx.Imports.ScanAsync(kind, path, Token));
		Assert.AreEqual("path", refused.ParamName);
	}

	[TestMethod]
	public async Task A_source_that_is_not_known_is_refused_whatever_the_path_is()
	{
		using Fixture fx = new();

		_ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => fx.Imports.ScanAsync((HostImportKind)99, fx.ConfigPath, Token));
	}

	[TestMethod]
	[DataRow(HostImportKind.PuttyRegistry)]
	[DataRow(HostImportKind.WinScpRegistry)]
	public async Task Where_there_is_no_registry_the_scan_has_no_hosts_and_says_so(HostImportKind kind)
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The registry of this computer is read on Windows; what it holds is not known to the test.");
			return;
		}

		using Fixture fx = new();

		ImportScan scan = await fx.Imports.ScanAsync(kind, null, Token);

		Assert.IsEmpty(scan.Candidates);
		Assert.AreEqual(ImportNoteKind.Warning, Assert.ContainsSingle(scan.Notes).Kind);
		Assert.Contains("Windows", Assert.ContainsSingle(scan.Notes).Message, StringComparison.Ordinal);
	}

	[TestMethod]
	[DataRow(HostImportKind.OpenSshConfig, false, false)]
	[DataRow(HostImportKind.PuttyRegistry, false, true)]
	[DataRow(HostImportKind.PuttyRegFile, true, false)]
	[DataRow(HostImportKind.WinScpIni, true, false)]
	[DataRow(HostImportKind.WinScpRegistry, false, true)]
	[DataRow(HostImportKind.WinScpRegFile, true, false)]
	public void What_a_source_needs_is_a_file_or_the_registry(HostImportKind kind, bool needsFile, bool readsRegistry)
	{
		Assert.AreEqual(needsFile, HostImports.NeedsFile(kind));
		Assert.AreEqual(readsRegistry, HostImports.ReadsRegistry(kind));
	}

	[TestMethod]
	public async Task A_configuration_that_is_not_there_gives_a_scan_without_hosts_and_a_remark_and_no_exception()
	{
		using Fixture fx = new();

		ImportScan scan = await fx.Imports.ScanAsync(HostImportKind.OpenSshConfig, null, Token);

		Assert.IsEmpty(scan.Candidates);
		Assert.IsNotEmpty(scan.Notes);
	}

	[TestMethod]
	public async Task A_scan_that_was_canceled_before_it_began_is_canceled()
	{
		using Fixture fx = new();
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => fx.Imports.ScanAsync(HostImportKind.OpenSshConfig, null, canceled.Token));
	}

	[TestMethod]
	public void The_default_files_are_those_of_the_ssh_folder_in_the_home_folder()
	{
		using Fixture fx = new();

		Assert.AreEqual(Path.Combine(fx.Home, ".ssh", "config"), fx.Imports.DefaultOpenSshConfigPath);
		Assert.AreEqual(Path.Combine(fx.Home, ".ssh", "known_hosts"), fx.Imports.DefaultKnownHostsPath);
	}

	[TestMethod]
	public async Task The_plan_is_made_against_the_host_list_as_it_is_now_and_the_notes_say_where_the_hosts_came_from()
	{
		using Fixture fx = new();
		Fixture.Write(fx.ConfigPath, WebConfig + "\nHost old\n\tHostName old.example\n\tUser admin\n");
		_ = await fx.Store.AddAsync(Profile("Old server", "old.example", 22, "admin"), Token);
		ImportScan scan = await fx.Imports.ScanAsync(HostImportKind.OpenSshConfig, null, Token);

		ImportPlan plan = await fx.Imports.PlanAsync(HostImportKind.OpenSshConfig, null, scan, scan.Candidates, Token);

		PlannedProfile web = Assert.ContainsSingle(plan.Profiles);
		Assert.AreEqual("web", web.Profile.Name);
		Assert.Contains($"Imported from the OpenSSH configuration: {fx.ConfigPath}.", web.Profile.Notes!, StringComparison.Ordinal);
		ImportSkip skipped = Assert.ContainsSingle(plan.Skipped);
		Assert.AreEqual("old", skipped.Candidate.Name);
		Assert.Contains("Old server", skipped.Reason, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task The_notes_name_the_file_that_was_given_cut_of_the_spaces_around_it_and_the_registry_when_there_is_none()
	{
		using Fixture fx = new();
		string other = Fixture.Write(Path.Combine(fx.Home, "other.conf"), "Host db\n\tHostName db.example\n");
		ImportScan scan = await fx.Imports.ScanAsync(HostImportKind.OpenSshConfig, other, Token);
		ImportCandidate registry = new() { Source = ImportSource.PuTTY, Name = "reg", Address = "reg.example" };

		ImportPlan fromFile = await fx.Imports.PlanAsync(HostImportKind.OpenSshConfig, $" {other} ", scan, scan.Candidates, Token);
		ImportPlan fromRegistry = await fx.Imports.PlanAsync(HostImportKind.PuttyRegistry, other, new ImportScan([registry], []), [registry], Token);

		Assert.Contains($"configuration: {other}.", Assert.ContainsSingle(fromFile.Profiles).Profile.Notes!, StringComparison.Ordinal);
		Assert.Contains("PuTTY: the registry of this computer.", Assert.ContainsSingle(fromRegistry.Profiles).Profile.Notes!, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task Every_planned_host_is_written_in_the_order_of_the_plan_so_that_a_jump_host_is_there_before_the_host_that_goes_through_it()
	{
		using Fixture fx = new();
		Fixture.Write(fx.ConfigPath, JumpConfig);
		ImportScan scan = await fx.Imports.ScanAsync(HostImportKind.OpenSshConfig, null, Token);
		ImportCandidate app = scan.Candidates.Single(candidate => candidate.Name == "app");

		ImportPlan plan = await fx.Imports.PlanAsync(HostImportKind.OpenSshConfig, null, scan, [app], Token);
		HostImportResult result = await fx.Imports.ApplyAsync(plan, ImportConsent.None, Token);

		Assert.IsTrue(result.IsComplete);
		Assert.IsNull(result.Failure);
		CollectionAssert.AreEqual(new[] { "bastion", "app" }, result.Added.Select(static profile => profile.Name).ToArray());
		ProfileStoreSnapshot stored = await fx.Store.LoadAsync(Token);
		Assert.AreEqual(2, stored.Profiles.Length);
		HostProfile bastion = stored.Profiles.Single(static profile => profile.Name == "bastion");
		SshEndpoint appLogin = stored.Profiles.Single(static profile => profile.Name == "app").Endpoints.OfType<SshEndpoint>().Single();
		Assert.AreEqual(new EndpointRef(bastion.Id, bastion.Endpoints[0].Id), appLogin.JumpHost);
		Assert.IsTrue(result.Added.All(static profile => profile.CreatedUtc != default), "what is returned is what the store wrote, not the profile of the plan");
	}

	[TestMethod]
	public async Task A_plan_that_has_no_hosts_writes_nothing_and_is_complete()
	{
		using Fixture fx = new();

		HostImportResult result = await fx.Imports.ApplyAsync(ImportPlan.Empty, ImportConsent.None, Token);

		Assert.IsTrue(result.IsComplete);
		Assert.IsEmpty(result.Added);
		Assert.IsFalse(File.Exists(fx.ProfilePath), "nothing was written, so the file was not made");
	}

	[TestMethod]
	public async Task A_plan_whose_set_of_profiles_is_invalid_is_not_written_at_all()
	{
		using Fixture fx = new();
		ImportPlan plan = new([new PlannedProfile(new ImportCandidate { Source = ImportSource.PuTTY, Name = "x", Address = "x.example" }, Profile("x", "x.example", 22, "u"), PulledIn: false)], [], [new ProfileProblem("profiles", "broken on purpose")]);

		HostImportResult result = await fx.Imports.ApplyAsync(plan, ImportConsent.None, Token);

		Assert.IsFalse(result.IsComplete);
		Assert.IsEmpty(result.Added);
		ProfileValidationException failure = Assert.IsInstanceOfType<ProfileValidationException>(result.Failure);
		Assert.AreEqual("broken on purpose", Assert.ContainsSingle(failure.Problems).Message);
		Assert.IsEmpty((await fx.Store.LoadAsync(Token)).Profiles);
	}

	[TestMethod]
	public async Task A_plan_with_a_login_without_encryption_is_not_written_without_the_agreement_not_even_the_hosts_that_need_none()
	{
		using Fixture fx = new();
		ImportPlan plan = await PlanWinScpAsync(fx, WinScpSftpSite, WinScpPlainSite);

		HostImportResult result = await fx.Imports.ApplyAsync(plan, ImportConsent.None, Token);

		Assert.AreEqual(2, plan.Profiles.Length, "the SSH host comes first and could have been written before the refusal");
		Assert.IsFalse(result.IsComplete);
		Assert.IsEmpty(result.Added);
		ImportConsentMissingException refused = Assert.IsInstanceOfType<ImportConsentMissingException>(result.Failure);
		Assert.AreEqual(ImportConsent.PlainFtp, refused.Missing);
		Assert.IsFalse(File.Exists(fx.ProfilePath), "nothing was written, so the file was not made");
		Assert.IsEmpty((await fx.Store.LoadAsync(Token)).Profiles);
	}

	[TestMethod]
	public async Task A_plan_with_a_login_without_encryption_is_written_with_the_agreement_and_the_login_stays_without_encryption()
	{
		using Fixture fx = new();
		ImportPlan plan = await PlanWinScpAsync(fx, WinScpSftpSite, WinScpPlainSite);

		HostImportResult result = await fx.Imports.ApplyAsync(plan, ImportConsent.PlainFtp, Token);

		Assert.IsTrue(result.IsComplete);
		Assert.IsNull(result.Failure);
		ProfileStoreSnapshot stored = await fx.Store.LoadAsync(Token);
		Assert.HasCount(2, stored.Profiles);
		FtpEndpoint login = stored.Profiles.Single(static profile => profile.Address == "plain.example").Endpoints.OfType<FtpEndpoint>().Single();
		Assert.AreEqual(FtpSecurity.None, login.Security);
	}

	[TestMethod]
	[DataRow(ImportConsent.None)]
	[DataRow(ImportConsent.PlainFtp)]
	public async Task A_plan_without_a_login_without_encryption_needs_no_agreement_and_is_written_whatever_agreement_is_given(ImportConsent consent)
	{
		using Fixture fx = new();
		ImportPlan plan = await PlanWinScpAsync(fx, WinScpSftpSite, WinScpTlsSite);

		HostImportResult result = await fx.Imports.ApplyAsync(plan, consent, Token);

		Assert.AreEqual(ImportConsent.None, plan.RequiredConsent);
		Assert.IsTrue(result.IsComplete);
		Assert.HasCount(2, result.Added);
		Assert.HasCount(2, (await fx.Store.LoadAsync(Token)).Profiles);
	}

	[TestMethod]
	public async Task A_plan_that_is_invalid_is_reported_as_invalid_and_not_as_missing_an_agreement()
	{
		using Fixture fx = new();
		HostProfile plain = Profile("p", "p.example", 21, "u") with { Endpoints = [new FtpEndpoint { Id = HostProfile.NewId(), Port = 21, UserName = "u", Security = FtpSecurity.None }] };
		ImportPlan plan = new([new PlannedProfile(new ImportCandidate { Source = ImportSource.WinScp, Name = "p", Address = "p.example" }, plain, PulledIn: false)], [], [new ProfileProblem("profiles", "broken on purpose")]);

		HostImportResult result = await fx.Imports.ApplyAsync(plan, ImportConsent.None, Token);

		_ = Assert.IsInstanceOfType<ProfileValidationException>(result.Failure);
		Assert.IsEmpty(result.Added);
	}

	[TestMethod]
	public async Task A_refusal_for_the_missing_agreement_is_logged_with_the_count_and_without_a_name_or_an_address()
	{
		CapturingLogger log = new();
		using Fixture fx = new(logger: log);
		ImportPlan plan = await PlanWinScpAsync(fx, "[Sessions\\secret-shell]\nHostName=secret-shell.example\nFSProtocol=2\n\n", "[Sessions\\secret-site]\nHostName=secret-host.example\nFSProtocol=5\nUserName=secret-user\nFtps=0\n");

		_ = await fx.Imports.ApplyAsync(plan, ImportConsent.None, Token);

		Assert.HasCount(2, plan.Profiles, "the count in the log is that of the logins without encryption, not that of the plan");
		Assert.HasCount(2, log.Messages, log.All);
		Assert.Contains("The import of hosts was not written: 1 login(s) without encryption were not agreed to.", log.Messages[1], StringComparison.Ordinal);
		Assert.DoesNotContain("secret", log.All, StringComparison.OrdinalIgnoreCase);
		Assert.DoesNotContain(fx.Home, log.All, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task The_import_stops_at_the_change_that_the_list_refuses_and_keeps_what_was_written_before_it()
	{
		using Fixture fx = new();
		Fixture.Write(fx.ConfigPath, "Host a\n\tHostName a.example\nHost b\n\tHostName b.example\nHost c\n\tHostName c.example\n");
		ImportScan scan = await fx.Imports.ScanAsync(HostImportKind.OpenSshConfig, null, Token);
		ImportPlan plan = await fx.Imports.PlanAsync(HostImportKind.OpenSshConfig, null, scan, scan.Candidates, Token);
		_ = await fx.Store.AddAsync(Profile("b", "taken.example", 22, "u"), Token);

		HostImportResult result = await fx.Imports.ApplyAsync(plan, ImportConsent.None, Token);

		Assert.IsFalse(result.IsComplete);
		_ = Assert.IsInstanceOfType<ProfileValidationException>(result.Failure);
		Assert.AreEqual("a", Assert.ContainsSingle(result.Added).Name);
		CollectionAssert.AreEqual(new[] { "a", "b" }, (await fx.Store.LoadAsync(Token)).Profiles.Select(static profile => profile.Name).Order().ToArray(), "c was not tried after the refusal");
	}

	[TestMethod]
	public async Task An_import_that_is_canceled_says_so_and_writes_nothing_more()
	{
		using Fixture fx = new();
		Fixture.Write(fx.ConfigPath, WebConfig);
		ImportScan scan = await fx.Imports.ScanAsync(HostImportKind.OpenSshConfig, null, Token);
		ImportPlan plan = await fx.Imports.PlanAsync(HostImportKind.OpenSshConfig, null, scan, scan.Candidates, Token);
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		HostImportResult result = await fx.Imports.ApplyAsync(plan, ImportConsent.None, canceled.Token);

		Assert.IsFalse(result.IsComplete);
		_ = Assert.IsInstanceOfType<OperationCanceledException>(result.Failure);
		Assert.IsEmpty(result.Added);
		Assert.IsEmpty((await fx.Store.LoadAsync(Token)).Profiles);
	}

	[TestMethod]
	public async Task A_host_list_that_cannot_be_used_is_not_overwritten_and_the_result_says_why()
	{
		using Fixture fx = new();
		Fixture.Write(fx.ConfigPath, WebConfig);
		ImportScan scan = await fx.Imports.ScanAsync(HostImportKind.OpenSshConfig, null, Token);
		Fixture.Write(fx.ProfilePath, "this is not a list of hosts");
		ImportPlan plan = await fx.Imports.PlanAsync(HostImportKind.OpenSshConfig, null, scan, scan.Candidates, Token);

		HostImportResult result = await fx.Imports.ApplyAsync(plan, ImportConsent.None, Token);

		_ = Assert.IsInstanceOfType<ProfileStoreUnavailableException>(result.Failure);
		Assert.IsEmpty(result.Added);
		Assert.AreEqual("this is not a list of hosts", await File.ReadAllTextAsync(fx.ProfilePath, Token));
	}

	[TestMethod]
	public async Task The_host_keys_of_the_imported_ssh_logins_are_looked_up_under_their_ports_and_the_plan_says_what_the_file_has_for_each()
	{
		using Fixture fx = new();
		HostPublicKey key = TestKeys.Key(1);
		string knownHosts = Fixture.Write(fx.KnownHostsPath, $"[web.example]:2222 {OpenSshLine(key)}\n# a comment\n\nthis line is nothing\nmore nonsense\nother.example {OpenSshLine(TestKeys.Key(9))}\n");
		HostProfile web = Profile("web", "web.example", 2222, "admin");
		HostProfile db = Profile("db", "db.example", 22, "admin");

		HostKeyImportPreview preview = await fx.Imports.PlanHostKeysAsync([web, db], knownHosts, Token);

		KnownHostsImportPlan plan = preview.Plan!;
		Assert.AreEqual(2, preview.UnreadableLines, "a comment and a blank line are not lines that were not understood");
		KnownHostsImportItem item = Assert.ContainsSingle(plan.Items);
		Assert.AreEqual(new HostEndpoint("web.example", 2222), item.Host);
		Assert.AreEqual(key, Assert.ContainsSingle(item.ToAdd));
		Assert.AreEqual(new HostEndpoint("db.example", 22), Assert.ContainsSingle(plan.NotInFile));
	}

	[TestMethod]
	public async Task The_keys_of_a_plan_are_trusted_with_the_time_of_the_import_and_only_those_that_the_plan_has_are()
	{
		DateTimeOffset now = new(2030, 5, 6, 7, 8, 9, TimeSpan.Zero);
		using Fixture fx = new(new FixedTimeProvider(now));
		HostPublicKey webKey = TestKeys.Key(1);
		HostPublicKey dbKey = TestKeys.Key(2);
		string knownHosts = Fixture.Write(fx.KnownHostsPath, $"web.example {OpenSshLine(webKey)}\ndb.example {OpenSshLine(dbKey)}\n");
		HostKeyImportPreview preview = await fx.Imports.PlanHostKeysAsync([Profile("web", "web.example", 22, "u"), Profile("db", "db.example", 22, "u")], knownHosts, Token);
		KnownHostsImportPlan onlyWeb = preview.Plan! with { Items = [preview.Plan!.Items[0]] };

		KnownHostsImportResult result = await fx.Imports.ApplyHostKeysAsync(onlyWeb, Token);

		Assert.AreEqual(1, result.Added);
		Assert.IsEmpty(result.Conflicts);
		CollectionAssert.AreEqual(new[] { webKey }, (await fx.HostKeys.GetKeysAsync(new HostEndpoint("web.example", 22), Token)).ToArray());
		Assert.IsEmpty(await fx.HostKeys.GetKeysAsync(new HostEndpoint("db.example", 22), Token), "the plan that was applied did not have this host");
		Assert.AreEqual(now, fx.HostKeys.AddedAt.Single());
	}

	[TestMethod]
	public async Task A_known_hosts_file_that_starts_with_a_byte_order_mark_is_read_from_its_first_line()
	{
		using Fixture fx = new();
		HostPublicKey key = TestKeys.Key(1);
		string knownHosts = fx.KnownHostsPath;
		await File.WriteAllTextAsync(knownHosts, $"web.example {OpenSshLine(key)}\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), Token);

		HostKeyImportPreview preview = await fx.Imports.PlanHostKeysAsync([Profile("web", "web.example", 22, "u")], knownHosts, Token);

		Assert.AreEqual(key, Assert.ContainsSingle(Assert.ContainsSingle(preview.Plan!.Items).ToAdd));
		Assert.AreEqual(0, preview.UnreadableLines);
	}

	[TestMethod]
	public async Task A_key_that_the_list_of_trusted_keys_has_is_planned_as_trusted_already()
	{
		using Fixture fx = new();
		HostPublicKey key = TestKeys.Key(1);
		HostEndpoint web = new("web.example", 22);
		string knownHosts = Fixture.Write(fx.KnownHostsPath, $"web.example {OpenSshLine(key)}\n");
		await fx.HostKeys.AddAsync(new TrustedHostKey(web, key, DateTimeOffset.UnixEpoch), Token);

		HostKeyImportPreview preview = await fx.Imports.PlanHostKeysAsync([Profile("web", "web.example", 22, "u")], knownHosts, Token);

		KnownHostsImportItem item = Assert.ContainsSingle(preview.Plan!.Items);
		Assert.IsEmpty(item.ToAdd);
		Assert.AreEqual(key, Assert.ContainsSingle(item.AlreadyTrusted));
	}

	[TestMethod]
	public async Task A_cancel_ends_the_search_for_host_keys_even_when_no_host_has_an_ssh_login()
	{
		using Fixture fx = new();
		string knownHosts = Fixture.Write(fx.KnownHostsPath, $"web.example {OpenSshLine(TestKeys.Key(1))}\n");
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => fx.Imports.PlanHostKeysAsync([], knownHosts, canceled.Token));
	}

	[TestMethod]
	public async Task A_profile_whose_list_of_logins_was_never_set_has_no_host_keys_to_look_for()
	{
		using Fixture fx = new();
		string knownHosts = Fixture.Write(fx.KnownHostsPath, $"none.example {OpenSshLine(TestKeys.Key(1))}\n");
		HostProfile unset = Profile("none", "none.example", 22, "u") with { Endpoints = default };

		HostKeyImportPreview preview = await fx.Imports.PlanHostKeysAsync([unset], knownHosts, Token);

		Assert.IsEmpty(preview.Plan!.Items);
		Assert.IsEmpty(preview.Plan.NotInFile);
	}

	[TestMethod]
	public async Task A_key_that_another_key_took_the_place_of_since_the_plan_was_made_is_reported_and_does_not_replace_it()
	{
		using Fixture fx = new();
		HostPublicKey fromFile = TestKeys.Key(1);
		HostPublicKey trusted = TestKeys.Key(7);
		string knownHosts = Fixture.Write(fx.KnownHostsPath, $"web.example {OpenSshLine(fromFile)}\n");
		HostKeyImportPreview preview = await fx.Imports.PlanHostKeysAsync([Profile("web", "web.example", 22, "u")], knownHosts, Token);
		await fx.HostKeys.AddAsync(new TrustedHostKey(new HostEndpoint("web.example", 22), trusted, DateTimeOffset.UnixEpoch), Token);

		KnownHostsImportResult result = await fx.Imports.ApplyHostKeysAsync(preview.Plan!, Token);

		Assert.AreEqual(0, result.Added);
		Assert.AreEqual(trusted, Assert.ContainsSingle(result.Conflicts).Trusted);
		CollectionAssert.AreEqual(new[] { trusted }, (await fx.HostKeys.GetKeysAsync(new HostEndpoint("web.example", 22), Token)).ToArray());
	}

	[TestMethod]
	public async Task A_known_hosts_file_that_cannot_be_read_gives_a_preview_without_a_plan()
	{
		using Fixture fx = new();

		HostKeyImportPreview preview = await fx.Imports.PlanHostKeysAsync([Profile("web", "web.example", 22, "u")], fx.KnownHostsPath, Token);

		Assert.IsNull(preview.Plan);
		Assert.AreEqual(0, preview.UnreadableLines);
	}

	[TestMethod]
	public async Task Only_the_ssh_logins_are_asked_about_a_login_with_a_host_of_its_own_is_asked_about_under_that_host_and_a_profile_without_logins_is_left_alone()
	{
		using Fixture fx = new();
		HostPublicKey key = TestKeys.Key(3);
		string knownHosts = Fixture.Write(fx.KnownHostsPath, $"own.example {OpenSshLine(key)}\nftp.example {OpenSshLine(TestKeys.Key(4))}\n");
		HostProfile profile = Profile("mixed", "ftp.example", 21, "u") with
		{
			Endpoints =
			[
				new FtpEndpoint { Id = HostProfile.NewId(), Port = 21, UserName = "u", Security = FtpSecurity.ExplicitTls },
				new SshEndpoint { Id = HostProfile.NewId(), Port = 22, UserName = "u", Host = "own.example" },
			],
		};
		HostProfile none = Profile("none", "none.example", 22, "u") with { Endpoints = [] };
		HostProfile unset = Profile("unset", "unset.example", 22, "u") with { Endpoints = default };

		HostKeyImportPreview preview = await fx.Imports.PlanHostKeysAsync([profile, none, unset], knownHosts, Token);

		KnownHostsImportItem item = Assert.ContainsSingle(preview.Plan!.Items);
		Assert.AreEqual(new HostEndpoint("own.example", 22), item.Host);
		Assert.IsEmpty(preview.Plan.NotInFile);
	}

	[TestMethod]
	public async Task A_login_that_two_profiles_have_is_asked_about_once()
	{
		using Fixture fx = new();
		string knownHosts = Fixture.Write(fx.KnownHostsPath, $"web.example {OpenSshLine(TestKeys.Key(1))}\n");

		HostKeyImportPreview preview = await fx.Imports.PlanHostKeysAsync([Profile("a", "web.example", 22, "x"), Profile("b", "web.example", 22, "y")], knownHosts, Token);

		Assert.AreEqual(1, Assert.ContainsSingle(preview.Plan!.Items).ToAdd.Length);
	}

	[TestMethod]
	public async Task The_whole_import_leaves_no_name_address_user_or_path_in_the_log()
	{
		CapturingLogger log = new();
		using Fixture fx = new(logger: log);
		HostPublicKey key = TestKeys.Key(5);
		Fixture.Write(fx.ConfigPath, "Host secret-alias\n\tHostName secret-host.example\n\tUser secret-user\n");
		Fixture.Write(fx.KnownHostsPath, $"secret-host.example {OpenSshLine(key)}\n");

		ImportScan scan = await fx.Imports.ScanAsync(HostImportKind.OpenSshConfig, null, Token);
		ImportPlan plan = await fx.Imports.PlanAsync(HostImportKind.OpenSshConfig, null, scan, scan.Candidates, Token);
		HostImportResult result = await fx.Imports.ApplyAsync(plan, ImportConsent.None, Token);
		HostKeyImportPreview preview = await fx.Imports.PlanHostKeysAsync(result.Added, fx.KnownHostsPath, Token);
		_ = await fx.Imports.ApplyHostKeysAsync(preview.Plan!, Token);
		Fixture.Write(fx.ProfilePath, "not a list");
		_ = await fx.Imports.ApplyAsync(plan, ImportConsent.None, Token);

		Assert.HasCount(4, log.Messages, log.All);
		Assert.DoesNotContain("secret", log.All, StringComparison.OrdinalIgnoreCase);
		Assert.DoesNotContain(fx.Home, log.All, StringComparison.Ordinal);
		Assert.Contains("Read 1 host(s) to import from OpenSshConfig, with 0 remark(s).", log.All, StringComparison.Ordinal);
		Assert.Contains("Imported 1 of 1 planned host(s).", log.All, StringComparison.Ordinal);
		Assert.Contains("Took over 1 host key(s) from a known_hosts file; 0 key(s)", log.All, StringComparison.Ordinal);
		Assert.Contains("stopped after 0 of 1 planned host(s)", log.All, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task A_host_list_that_another_process_holds_ends_the_import_as_busy_and_nothing_is_written()
	{
		using Fixture fx = new(lockTimeout: TimeSpan.FromMilliseconds(250));
		Fixture.Write(fx.ConfigPath, "Host a\n\tHostName a.example\n");
		ImportScan scan = await fx.Imports.ScanAsync(HostImportKind.OpenSshConfig, null, Token);
		ImportPlan plan = await fx.Imports.PlanAsync(HostImportKind.OpenSshConfig, null, scan, scan.Candidates, Token);

		await using FileStream foreign = new(fx.ProfilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
		HostImportResult result = await fx.Imports.ApplyAsync(plan, ImportConsent.None, Token);

		_ = Assert.IsInstanceOfType<ProfileStoreBusyException>(result.Failure);
		Assert.IsEmpty(result.Added);
		Assert.IsFalse(File.Exists(fx.ProfilePath), "nothing was written while the lock was held elsewhere");
	}

	[TestMethod]
	public async Task A_host_list_that_the_system_does_not_let_the_import_write_ends_it_with_that_failure()
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The right to write is taken away here with the permissions of a Unix folder.");
			return;
		}

		using Fixture fx = new();
		Fixture.Write(fx.ConfigPath, "Host a\n\tHostName a.example\n");
		ImportScan scan = await fx.Imports.ScanAsync(HostImportKind.OpenSshConfig, null, Token);
		ImportPlan plan = await fx.Imports.PlanAsync(HostImportKind.OpenSshConfig, null, scan, scan.Candidates, Token);
		string folder = Path.GetDirectoryName(fx.ProfilePath)!;

		File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);

		try
		{
			if (CanCreateFileIn(folder))
			{
				Assert.Inconclusive("This account can write to a folder that has no right to write (it is a privileged account).");
				return;
			}

			HostImportResult result = await fx.Imports.ApplyAsync(plan, ImportConsent.None, Token);

			_ = Assert.IsInstanceOfType<UnauthorizedAccessException>(result.Failure);
			Assert.IsEmpty(result.Added);
		}
		finally
		{
			File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}
	}

	[TestMethod]
	public async Task The_user_of_this_computer_fills_in_the_sequences_of_a_key_path_for_a_host_without_a_user()
	{
		using Fixture fx = new();
		Fixture.Write(fx.ConfigPath, "Host plain\n\tHostName plain.example\n\tIdentityFile /keys/%u_%r\n");

		ImportScan scan = await fx.Imports.ScanAsync(HostImportKind.OpenSshConfig, null, Token);

		Assert.AreEqual("/keys/tester_tester", Assert.ContainsSingle(scan.Candidates).PrivateKeyPath);
	}

	[TestMethod]
	public async Task Missing_arguments_are_refused_by_name()
	{
		using Fixture fx = new();
		ImportScan scan = ImportScan.Empty;

		ArgumentNullException noScan = await Assert.ThrowsAsync<ArgumentNullException>(() => fx.Imports.PlanAsync(HostImportKind.OpenSshConfig, null, null!, [], Token));
		ArgumentNullException noChosen = await Assert.ThrowsAsync<ArgumentNullException>(() => fx.Imports.PlanAsync(HostImportKind.OpenSshConfig, null, scan, null!, Token));
		ArgumentNullException noPlan = await Assert.ThrowsAsync<ArgumentNullException>(() => fx.Imports.ApplyAsync(null!, ImportConsent.None, Token));
		ArgumentNullException noImported = await Assert.ThrowsAsync<ArgumentNullException>(() => fx.Imports.PlanHostKeysAsync(null!, fx.KnownHostsPath, Token));
		ArgumentException noPath = await Assert.ThrowsAsync<ArgumentException>(() => fx.Imports.PlanHostKeysAsync([], "  ", Token));
		ArgumentNullException noKeyPlan = await Assert.ThrowsAsync<ArgumentNullException>(() => fx.Imports.ApplyHostKeysAsync(null!, Token));

		Assert.AreEqual("scan", noScan.ParamName);
		Assert.AreEqual("chosen", noChosen.ParamName);
		Assert.AreEqual("plan", noPlan.ParamName);
		Assert.AreEqual("imported", noImported.ParamName);
		Assert.AreEqual("knownHostsPath", noPath.ParamName);
		Assert.AreEqual("plan", noKeyPlan.ParamName);
	}

	[TestMethod]
	public void The_service_needs_what_it_works_with()
	{
		using Fixture fx = new();
		LocalImportFileSystem files = new();
		InMemoryHostKeyStore keys = new();

		_ = Assert.Throws<ArgumentNullException>(() => new HostImports(null!, keys, files, "/h", "u"));
		_ = Assert.Throws<ArgumentNullException>(() => new HostImports(fx.Store, null!, files, "/h", "u"));
		_ = Assert.Throws<ArgumentNullException>(() => new HostImports(fx.Store, keys, null!, "/h", "u"));
		_ = Assert.Throws<ArgumentException>(() => new HostImports(fx.Store, keys, files, " ", "u"));
		_ = Assert.Throws<ArgumentException>(() => new HostImports(fx.Store, keys, files, "/h", " "));
	}

	/// <summary>The sites of a WinSCP file, read and planned as a person does who chooses all of them.</summary>
	private async Task<ImportPlan> PlanWinScpAsync(Fixture fx, params string[] sites)
	{
		string file = Fixture.Write(Path.Combine(fx.Home, "winscp.ini"), string.Concat(sites));
		ImportScan scan = await fx.Imports.ScanAsync(HostImportKind.WinScpIni, file, Token);

		return await fx.Imports.PlanAsync(HostImportKind.WinScpIni, file, scan, scan.Candidates, Token);
	}

	private static string OpenSshLine(HostPublicKey key)
		=> $"{key.KeyType} {Convert.ToBase64String(key.AsSpan())}";

	private static HostProfile Profile(string name, string address, int port, string user)
		=> new()
		{
			Id = HostProfile.NewId(),
			Name = name,
			Address = address,
			Endpoints = [new SshEndpoint { Id = HostProfile.NewId(), Port = port, UserName = user }],
		};

	private static bool CanCreateFileIn(string folder)
	{
		try
		{
			string probe = Path.Combine(folder, Path.GetRandomFileName());
			File.WriteAllText(probe, string.Empty);
			File.Delete(probe);

			return true;
		}
		catch (UnauthorizedAccessException)
		{
			return false;
		}
	}

	/// <summary>A temporary home folder with the ssh folder, a host list over a temporary file and a store of trusted keys that remembers when keys were added.</summary>
	private sealed class Fixture : IDisposable
	{
		private readonly TempDirectory _directory = new("filenq-hostimport");

		public Fixture(TimeProvider? time = null, ILogger? logger = null, TimeSpan? lockTimeout = null)
		{
			Home = _directory.Combine("home");
			_ = Directory.CreateDirectory(Path.Combine(Home, ".ssh"));
			ProfilePath = _directory.Combine(ProfileStore.DefaultFileName);
			Store = new ProfileStore(ProfilePath, new ScriptedSecretStore()) { LockTimeout = lockTimeout ?? TimeSpan.FromSeconds(10) };
			HostKeys = new RecordingHostKeyStore();
			Imports = new HostImports(Store, HostKeys, new LocalImportFileSystem(), Home, "tester", time, logger);
		}

		public string Home { get; }

		public string ProfilePath { get; }

		public string ConfigPath => Path.Combine(Home, ".ssh", "config");

		public string KnownHostsPath => Path.Combine(Home, ".ssh", "known_hosts");

		public ProfileStore Store { get; }

		public RecordingHostKeyStore HostKeys { get; }

		public HostImports Imports { get; }

		public static string Write(string path, string text)
		{
			File.WriteAllText(path, text);

			return path;
		}

		public void Dispose()
		{
			Store.Dispose();
			_directory.Dispose();
		}
	}

	/// <summary>Trusted keys in memory, with the time at which each was added.</summary>
	private sealed class RecordingHostKeyStore : IHostKeyStore
	{
		private readonly InMemoryHostKeyStore _inner = new();

		public List<DateTimeOffset> AddedAt { get; } = [];

		public ValueTask<IReadOnlyList<HostPublicKey>> GetKeysAsync(HostEndpoint host, CancellationToken cancellationToken)
			=> _inner.GetKeysAsync(host, cancellationToken);

		public async ValueTask AddAsync(TrustedHostKey key, CancellationToken cancellationToken)
		{
			await _inner.AddAsync(key, cancellationToken);
			AddedAt.Add(key.AddedAtUtc);
		}

		public ValueTask<int> RemoveHostAsync(HostEndpoint host, CancellationToken cancellationToken)
			=> _inner.RemoveHostAsync(host, cancellationToken);
	}
}
