// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Import;

namespace FilenQ.Profiles.Tests;

[TestClass]
public sealed class OpenSshConfigImporterTests
{
	private const string LocalUser = "localperson";

	private static ImportScan Scan(string config, FakeImportFileSystem? files = null)
		=> new OpenSshConfigImporter(files ?? new FakeImportFileSystem(), FakeImportFileSystem.Home, LocalUser).ScanText(FakeImportFileSystem.ConfigPath, config);

	private static ImportCandidate One(string config, string name, FakeImportFileSystem? files = null)
		=> Scan(config, files).Candidates.Single(candidate => candidate.Name == name);

	private static bool HasNote(ImmutableArray<ImportNote> notes, ImportNoteKind kind, string text)
		=> notes.Any(note => note.Kind == kind && note.Message.Contains(text, StringComparison.Ordinal));

	[TestMethod]
	public void A_configuration_that_is_not_there_gives_an_empty_scan_that_says_so()
	{
		ImportScan scan = new OpenSshConfigImporter(new FakeImportFileSystem(), FakeImportFileSystem.Home, LocalUser).ScanFile(FakeImportFileSystem.ConfigPath);

		Assert.AreEqual(0, scan.Candidates.Length);
		Assert.AreEqual(1, scan.Notes.Length);
		Assert.IsTrue(scan.Notes[0].Message.Contains("does not exist", StringComparison.Ordinal));
	}

	[TestMethod]
	public void The_default_place_of_the_configuration_is_the_config_file_in_the_ssh_folder_of_the_home_folder()
	{
		Assert.AreEqual(FakeImportFileSystem.ConfigPath, OpenSshConfigImporter.DefaultConfigPath(FakeImportFileSystem.Home));
	}

	[TestMethod]
	public void A_configuration_is_read_from_its_file_with_the_files_it_includes()
	{
		FakeImportFileSystem files = new FakeImportFileSystem()
			.Add(FakeImportFileSystem.ConfigPath, "Include conf.d/*.conf\nHost main\n\tHostName main.example\n")
			.Add(FakeImportFileSystem.UnderHome(".ssh", "conf.d", "extra.conf"), "Host extra\n\tHostName extra.example\n\tPort 2200\n");

		ImportScan scan = new OpenSshConfigImporter(files, FakeImportFileSystem.Home, LocalUser).ScanFile(FakeImportFileSystem.ConfigPath);

		CollectionAssert.AreEqual(new[] { "extra", "main" }, scan.Candidates.Select(candidate => candidate.Name).ToArray());
		Assert.AreEqual(2200, scan.Candidates[0].Port);
	}

	[TestMethod]
	public void A_host_becomes_a_login_with_the_address_the_port_and_the_user_of_its_lines()
	{
		ImportCandidate candidate = One("Host web\n\tHostName Web.Example.COM\n\tUser deploy\n\tPort 2200\n", "web");

		Assert.AreEqual(ImportSource.OpenSshConfig, candidate.Source);
		Assert.AreEqual(ImportProtocol.Ssh, candidate.Protocol);
		Assert.AreEqual("web.example.com", candidate.Address);
		Assert.AreEqual("deploy", candidate.UserName);
		Assert.AreEqual(2200, candidate.Port);
		Assert.IsNull(candidate.JumpHostName);
	}

	[TestMethod]
	public void Without_a_HostName_the_name_is_the_address_and_without_a_user_or_a_port_none_is_set()
	{
		ImportCandidate candidate = One("Host db.example\n", "db.example");

		Assert.AreEqual("db.example", candidate.Address);
		Assert.IsNull(candidate.UserName, "the account of this computer is not the account of the server: it is asked for");
		Assert.IsNull(candidate.Port);
	}

	[TestMethod]
	public void What_a_Host_line_with_a_wildcard_gives_is_inherited_by_the_hosts_it_matches_and_it_is_no_host_itself()
	{
		ImportScan scan = Scan("Host web1 web2\n\tHostName a.example\nHost web*\n\tUser shared\n\tPort 2022\nHost *\n\tUser ignored\n");

		CollectionAssert.AreEqual(new[] { "web1", "web2" }, scan.Candidates.Select(candidate => candidate.Name).ToArray());
		Assert.IsTrue(scan.Candidates.All(candidate => candidate.UserName == "shared" && candidate.Port == 2022));
	}

	[TestMethod]
	public void A_name_with_only_an_IP_address_for_a_host_is_a_host_like_any_other()
	{
		ImportCandidate candidate = One("Host 192.168.1.10\n\tUser admin\n", "192.168.1.10");

		Assert.AreEqual("192.168.1.10", candidate.Address);
		Assert.AreEqual("admin", candidate.UserName);
	}

	[TestMethod]
	public void A_key_file_makes_it_a_key_login_with_the_path_written_out()
	{
		ImportCandidate candidate = One("Host web\n\tIdentityFile ~/.ssh/web_ed25519\n", "web");

		Assert.AreEqual(SshAuthMethod.PrivateKey, candidate.Authentication);
		Assert.AreEqual(Path.Combine(FakeImportFileSystem.Home, ".ssh", "web_ed25519"), candidate.PrivateKeyPath);
	}

	[TestMethod]
	public void A_public_key_file_names_the_key_that_an_agent_holds_so_it_is_an_agent_login_for_that_key()
	{
		ImportCandidate candidate = One("Host web\n\tIdentityFile ~/.ssh/web.PUB\n", "web");

		Assert.AreEqual(SshAuthMethod.Agent, candidate.Authentication);
		Assert.AreEqual(Path.Combine(FakeImportFileSystem.Home, ".ssh", "web.PUB"), candidate.PrivateKeyPath);
		Assert.IsTrue(HasNote(candidate.Notes, ImportNoteKind.Information, "public key"));
	}

	[TestMethod]
	public void An_IdentityAgent_is_not_imported_unless_it_names_the_agent_of_the_environment()
	{
		Assert.IsTrue(HasNote(One("Host web\n\tIdentityAgent ~/.1password/agent.sock\n", "web").Notes, ImportNoteKind.Information, "IdentityAgent is not imported"));
		Assert.IsFalse(HasNote(One("Host web\n\tIdentityAgent SSH_AUTH_SOCK\n", "web").Notes, ImportNoteKind.Information, "IdentityAgent"));
		Assert.IsFalse(HasNote(One("Host web\n", "web").Notes, ImportNoteKind.Information, "IdentityAgent"));
	}

	[TestMethod]
	public void Without_a_key_file_it_is_an_agent_login_and_the_notes_say_so()
	{
		ImportCandidate candidate = One("Host web\n", "web");

		Assert.AreEqual(SshAuthMethod.Agent, candidate.Authentication);
		Assert.IsNull(candidate.PrivateKeyPath);
		Assert.IsTrue(HasNote(candidate.Notes, ImportNoteKind.Information, "agent"));
	}

	[TestMethod]
	public void The_method_that_the_configuration_prefers_decides_over_a_key_file()
	{
		const string Keyed = "\tIdentityFile ~/.ssh/k\n";

		Assert.AreEqual(SshAuthMethod.Password, One($"Host a\n{Keyed}\tPreferredAuthentications password\n", "a").Authentication);
		Assert.AreEqual(SshAuthMethod.Password, One($"Host a\n{Keyed}\tPreferredAuthentications gssapi-with-mic,Password,publickey\n", "a").Authentication);
		Assert.AreEqual(SshAuthMethod.KeyboardInteractive, One($"Host a\n{Keyed}\tPreferredAuthentications keyboard-interactive,password\n", "a").Authentication);
		Assert.AreEqual(SshAuthMethod.PrivateKey, One($"Host a\n{Keyed}\tPreferredAuthentications publickey,password\n", "a").Authentication);
		Assert.AreEqual(SshAuthMethod.PrivateKey, One($"Host a\n{Keyed}\tPreferredAuthentications gssapi-with-mic\n", "a").Authentication, "a method FilenQ does not have is passed over");
		Assert.AreEqual(SshAuthMethod.Agent, One("Host a\n\tPreferredAuthentications publickey\n", "a").Authentication);
	}

	[TestMethod]
	public void A_password_login_has_no_key_path()
	{
		ImportCandidate candidate = One("Host a\n\tIdentityFile ~/.ssh/k\n\tPreferredAuthentications password\n", "a");

		Assert.IsNull(candidate.PrivateKeyPath);
	}

	[TestMethod]
	public void Of_several_key_files_the_first_is_used_and_the_notes_name_the_others()
	{
		ImportCandidate candidate = One("Host web\n\tIdentityFile ~/.ssh/one\n\tIdentityFile ~/.ssh/two\n\tIdentityFile ~/.ssh/three\n", "web");

		Assert.AreEqual(Path.Combine(FakeImportFileSystem.Home, ".ssh", "one"), candidate.PrivateKeyPath);

		ImportNote note = candidate.Notes.Single(note => note.Message.Contains("first of the 3", StringComparison.Ordinal));

		Assert.IsTrue(note.Message.Contains("two", StringComparison.Ordinal) && note.Message.Contains("three", StringComparison.Ordinal));
	}

	[TestMethod]
	public void The_sequences_of_a_key_path_are_filled_in_the_way_OpenSSH_fills_them_in()
	{
		ImportCandidate candidate = One("Host web\n\tHostName W.Example\n\tUser deploy\n\tPort 2200\n\tIdentityFile %d/.ssh/%n-%h-%p-%r-%u-%%\n", "web");

		string expected = Path.Combine(FakeImportFileSystem.Home, ".ssh", $"web-w.example-2200-deploy-{LocalUser}-%");

		Assert.AreEqual(expected, candidate.PrivateKeyPath);
	}

	[TestMethod]
	public void A_key_path_that_cannot_be_filled_in_or_is_not_absolute_is_left_out_with_a_warning_and_the_agent_stands()
	{
		foreach (string identity in new[] { "~/.ssh/%x", "~/.ssh/${HOME}", "relative/key", "~/.ssh/trailing%" })
		{
			ImportCandidate candidate = One($"Host web\n\tIdentityFile \"{identity}\"\n", "web");

			Assert.AreEqual(SshAuthMethod.Agent, candidate.Authentication, identity);
			Assert.IsNull(candidate.PrivateKeyPath, identity);
			Assert.IsTrue(HasNote(candidate.Notes, ImportNoteKind.Warning, "was not used"), identity);
		}
	}

	[TestMethod]
	public void A_HostName_with_the_name_typed_in_it_is_filled_in()
	{
		Assert.AreEqual("alias.internal", One("Host alias\n\tHostName %h.internal\n", "alias").Address);
		Assert.AreEqual("alias", One("Host alias\n\tHostName %h\n", "alias").Address);
	}

	[TestMethod]
	public void An_address_that_FilenQ_cannot_use_leaves_the_host_out_and_the_notes_say_why()
	{
		ImportScan scan = Scan("Host good\n\tHostName good.example\nHost spaced\n\tHostName \"a b\"\nHost seq\n\tHostName %p.example\nHost zone\n\tHostName fe80::1%%eth0\nHost pct\n\tHostName 100%%.example\n");

		CollectionAssert.AreEqual(new[] { "good" }, scan.Candidates.Select(candidate => candidate.Name).ToArray());
		Assert.IsTrue(HasNote(scan.Notes, ImportNoteKind.Warning, "\"spaced\" was left out"));
		Assert.IsTrue(HasNote(scan.Notes, ImportNoteKind.Warning, "\"seq\" was left out"));
		Assert.IsTrue(HasNote(scan.Notes, ImportNoteKind.Warning, "\"zone\" was left out"));
		Assert.IsTrue(HasNote(scan.Notes, ImportNoteKind.Warning, "\"pct\" was left out"));
	}

	[TestMethod]
	[DataRow("0")]
	[DataRow("65536")]
	[DataRow("-1")]
	[DataRow("22x")]
	[DataRow("abc")]
	public void A_port_that_is_not_a_port_is_not_used_and_a_warning_says_so(string port)
	{
		ImportCandidate candidate = One($"Host web\n\tPort {port}\n", "web");

		Assert.IsNull(candidate.Port);
		Assert.IsTrue(HasNote(candidate.Notes, ImportNoteKind.Warning, "not a number from 1 to 65535"));
	}

	[TestMethod]
	[DataRow("1", 1)]
	[DataRow("22", 22)]
	[DataRow("65535", 65535)]
	public void The_lowest_and_the_highest_port_are_ports(string port, int expected)
	{
		Assert.AreEqual(expected, One($"Host web\n\tPort {port}\n", "web").Port);
	}

	[TestMethod]
	public void A_user_name_that_is_longer_than_a_profile_takes_is_not_used_and_one_that_is_just_short_enough_is()
	{
		ImportCandidate longest = One($"Host a\n\tUser {new string('u', ProfileLimits.MaxUserNameLength)}\n", "a");
		ImportCandidate tooLong = One($"Host b\n\tUser {new string('u', ProfileLimits.MaxUserNameLength + 1)}\n", "b");

		Assert.AreEqual(ProfileLimits.MaxUserNameLength, longest.UserName?.Length);
		Assert.IsNull(tooLong.UserName);
		Assert.IsTrue(HasNote(tooLong.Notes, ImportNoteKind.Warning, "longer than FilenQ takes"));
	}

	[TestMethod]
	public void A_proxy_command_is_not_imported_and_the_notes_say_the_host_will_not_be_reached_the_way_it_is_with_ssh()
	{
		ImportCandidate candidate = One("Host web\n\tProxyCommand ssh -W %h:%p bastion\n", "web");

		Assert.IsTrue(HasNote(candidate.Notes, ImportNoteKind.Warning, "ProxyCommand is not imported"));
		Assert.IsNull(candidate.JumpHostName);
		Assert.AreEqual(0, One("Host web\n\tProxyCommand none\n", "web").Notes.Count(note => note.Message.Contains("ProxyCommand", StringComparison.Ordinal)));
	}

	[TestMethod]
	public void A_ProxyJump_that_names_another_host_of_the_configuration_is_a_jump_host()
	{
		ImportScan scan = Scan("Host bastion\n\tHostName b.example\nHost inner\n\tHostName i.example\n\tProxyJump bastion\n");

		Assert.AreEqual("bastion", scan.Candidates.Single(candidate => candidate.Name == "inner").JumpHostName);
		Assert.IsNull(scan.Candidates.Single(candidate => candidate.Name == "bastion").JumpHostName);
	}

	[TestMethod]
	public void A_chain_of_jump_hosts_is_kept_one_step_at_a_time()
	{
		ImportScan scan = Scan("Host a\nHost b\n\tProxyJump a\nHost c\n\tProxyJump b\n");

		Assert.AreEqual("b", scan.Candidates.Single(candidate => candidate.Name == "c").JumpHostName);
		Assert.AreEqual("a", scan.Candidates.Single(candidate => candidate.Name == "b").JumpHostName);
	}

	[TestMethod]
	[DataRow("none")]
	[DataRow("NONE")]
	public void A_ProxyJump_none_means_no_jump_and_is_not_noted(string value)
	{
		ImportCandidate candidate = One($"Host a\n\tProxyJump {value}\n", "a");

		Assert.IsNull(candidate.JumpHostName);
		Assert.AreEqual(0, candidate.Notes.Count(note => note.Message.Contains("ProxyJump", StringComparison.Ordinal)));
	}

	[TestMethod]
	[DataRow("bastion,second", "a chain")]
	[DataRow("jumper@bastion", "an account")]
	[DataRow("bastion:2222", "a port")]
	[DataRow("ssh://bastion", "a link")]
	[DataRow("elsewhere", "not one of the hosts")]
	[DataRow("a", "through itself")]
	public void A_ProxyJump_that_FilenQ_cannot_follow_is_not_imported_and_the_warning_says_why(string jump, string reason)
	{
		ImportScan scan = Scan($"Host bastion\nHost second\nHost a\n\tProxyJump {jump}\n");

		ImportCandidate candidate = scan.Candidates.Single(candidate => candidate.Name == "a");

		Assert.IsNull(candidate.JumpHostName);
		Assert.IsTrue(HasNote(candidate.Notes, ImportNoteKind.Warning, reason), string.Join(" | ", candidate.Notes.Select(note => note.Message)));
	}

	[TestMethod]
	public void Jump_hosts_that_lead_round_in_a_circle_are_cut_at_the_first_host_of_the_file_and_the_others_keep_theirs()
	{
		ImportScan scan = Scan("Host a\n\tProxyJump b\nHost b\n\tProxyJump c\nHost c\n\tProxyJump a\nHost d\n\tProxyJump a\n");

		ImportCandidate Candidate(string name)
			=> scan.Candidates.Single(candidate => candidate.Name == name);

		Assert.IsNull(Candidate("a").JumpHostName);
		Assert.IsTrue(HasNote(Candidate("a").Notes, ImportNoteKind.Warning, "circle"));

		// With a cut, what is left is a chain (b through c through a) and it is kept; the others are not told of anything.
		Assert.AreEqual("c", Candidate("b").JumpHostName);
		Assert.AreEqual("a", Candidate("c").JumpHostName);
		Assert.AreEqual("a", Candidate("d").JumpHostName);
		Assert.IsFalse(HasNote(Candidate("b").Notes, ImportNoteKind.Warning, "circle"));
	}

	[TestMethod]
	public void A_chain_of_jump_hosts_that_is_longer_than_a_profile_takes_is_cut_and_a_chain_of_the_longest_size_is_kept()
	{
		// h0 is the end of the chain; h{n} goes through h{n-1}. A host that goes through five others is the longest that is kept.
		string config = "Host h0\n" + string.Concat(Enumerable.Range(1, ProfileLimits.MaxJumpHostDepth + 1).Select(number => $"Host h{number}\n\tProxyJump h{number - 1}\n"));
		ImportScan scan = Scan(config);

		ImportCandidate Candidate(string name)
			=> scan.Candidates.Single(candidate => candidate.Name == name);

		Assert.AreEqual($"h{ProfileLimits.MaxJumpHostDepth - 1}", Candidate($"h{ProfileLimits.MaxJumpHostDepth}").JumpHostName, "five jump hosts in all");
		Assert.IsNull(Candidate($"h{ProfileLimits.MaxJumpHostDepth + 1}").JumpHostName, "six would be too many");
		Assert.IsTrue(HasNote(Candidate($"h{ProfileLimits.MaxJumpHostDepth + 1}").Notes, ImportNoteKind.Warning, "deep"));
	}

	[TestMethod]
	public void Port_forwards_are_not_imported_and_the_notes_say_so_once()
	{
		ImportCandidate candidate = One("Host web\n\tLocalForward 8080 localhost:80\n\tRemoteForward 9000 localhost:9000\n\tDynamicForward 1080\n", "web");

		Assert.AreEqual(1, candidate.Notes.Count(note => note.Message.Contains("Port forwards", StringComparison.Ordinal)));
		Assert.IsTrue(HasNote(candidate.Notes, ImportNoteKind.Information, "not imported"));
	}

	[TestMethod]
	[DataRow("Ciphers", "aes128-cbc,aes256-ctr", true)]
	[DataRow("Ciphers", "+3des-cbc", true)]
	[DataRow("Ciphers", "aes256-ctr,chacha20-poly1305@openssh.com", false)]
	[DataRow("Ciphers", "-aes128-cbc", false)]
	[DataRow("MACs", "hmac-sha1", true)]
	[DataRow("MACs", "hmac-sha2-256,hmac-sha1-etm@openssh.com", true)]
	[DataRow("MACs", "hmac-sha2-256-etm@openssh.com", false)]
	[DataRow("KexAlgorithms", "+diffie-hellman-group1-sha1", true)]
	[DataRow("KexAlgorithms", "diffie-hellman-group14-sha1", true)]
	[DataRow("KexAlgorithms", "curve25519-sha256", false)]
	[DataRow("HostKeyAlgorithms", "+ssh-rsa", true)]
	[DataRow("HostKeyAlgorithms", "ssh-ed25519,ssh-rsa-cert-v01@openssh.com", true)]
	[DataRow("HostKeyAlgorithms", "ssh-ed25519", false)]
	[DataRow("PubkeyAcceptedAlgorithms", "+ssh-rsa", true)]
	[DataRow("PubkeyAcceptedAlgorithms", "rsa-sha2-512", false)]
	public void A_request_for_old_algorithms_is_not_turned_on_and_a_warning_says_to_allow_them_per_host(string keyword, string list, bool warned)
	{
		ImportCandidate candidate = One($"Host web\n\t{keyword} {list}\n", "web");

		Assert.AreEqual(warned, HasNote(candidate.Notes, ImportNoteKind.Warning, "old algorithms"), $"{keyword} {list}");
	}

	[TestMethod]
	[DataRow("no")]
	[DataRow("off")]
	[DataRow("false")]
	[DataRow("No")]
	public void A_configuration_that_turns_the_check_of_host_keys_off_is_not_followed_and_the_notes_say_so(string value)
	{
		ImportCandidate candidate = One($"Host web\n\tStrictHostKeyChecking {value}\n", "web");

		Assert.IsTrue(HasNote(candidate.Notes, ImportNoteKind.Information, "always checks"));
	}

	[TestMethod]
	[DataRow("yes")]
	[DataRow("ask")]
	[DataRow("accept-new")]
	public void A_configuration_that_keeps_the_check_of_host_keys_says_nothing_about_it(string value)
	{
		ImportCandidate candidate = One($"Host web\n\tStrictHostKeyChecking {value}\n", "web");

		Assert.IsFalse(HasNote(candidate.Notes, ImportNoteKind.Information, "always checks"));
	}

	[TestMethod]
	public void A_known_hosts_file_that_is_dev_null_is_noted_and_any_other_is_not()
	{
		Assert.IsTrue(HasNote(One("Host web\n\tUserKnownHostsFile /dev/null\n", "web").Notes, ImportNoteKind.Information, "keeps no known hosts"));
		Assert.IsFalse(HasNote(One("Host web\n\tUserKnownHostsFile ~/.ssh/other_known_hosts\n", "web").Notes, ImportNoteKind.Information, "keeps no known hosts"));
	}

	[TestMethod]
	public void A_Match_that_is_not_evaluated_is_reported_once_for_the_whole_scan_however_many_hosts_reach_it()
	{
		ImportScan scan = Scan("Host a b c\nMatch host zzz\n\tUser skipped\nHost d\n");

		Assert.AreEqual(1, scan.Notes.Count(note => note.Kind == ImportNoteKind.Warning && note.Message.Contains("Match at line 2", StringComparison.Ordinal)));
	}

	[TestMethod]
	public void A_host_named_only_in_a_file_that_another_host_includes_is_not_offered_for_the_others_and_is_told_about()
	{
		FakeImportFileSystem files = new FakeImportFileSystem().Add(FakeImportFileSystem.UnderHome(".ssh", "only-a.conf"), "Host b\n\tUser y\n");

		ImportScan scan = Scan("Host a\n\tInclude only-a.conf\n", files);

		// "b" stands on a line that is read only while the host is "a", and for "b" itself the line is never reached.
		CollectionAssert.AreEqual(new[] { "a" }, scan.Candidates.Select(candidate => candidate.Name).ToArray());
		Assert.IsTrue(HasNote(scan.Notes, ImportNoteKind.Information, "\"b\" is named on a line that is never read"));
	}

	[TestMethod]
	public void No_more_hosts_than_the_limit_are_offered_and_the_scan_says_so()
	{
		string config = string.Concat(Enumerable.Range(0, OpenSshConfigImporter.MaxAliases + 10).Select(number => $"Host h{number}\n"));

		ImportScan scan = Scan(config);

		Assert.AreEqual(OpenSshConfigImporter.MaxAliases, scan.Candidates.Length);
		Assert.IsTrue(HasNote(scan.Notes, ImportNoteKind.Warning, $"the first {OpenSshConfigImporter.MaxAliases} are offered"));
	}

	[TestMethod]
	public void The_hosts_come_in_the_order_of_the_file_and_each_comes_once()
	{
		ImportScan scan = Scan("Host c\nHost a\nHost b a\nHost c\n");

		CollectionAssert.AreEqual(new[] { "c", "a", "b" }, scan.Candidates.Select(candidate => candidate.Name).ToArray());
	}

	[TestMethod]
	public void Nothing_is_read_that_the_configuration_does_not_name_and_nothing_is_written()
	{
		FakeImportFileSystem files = new FakeImportFileSystem()
			.Add(FakeImportFileSystem.UnderHome(".ssh", "id_ed25519"), "PRIVATE KEY MATERIAL")
			.Add(FakeImportFileSystem.UnderHome(".ssh", "known_hosts"), "host ssh-ed25519 AAAA");

		_ = Scan("Host web\n\tIdentityFile ~/.ssh/id_ed25519\n\tUserKnownHostsFile ~/.ssh/known_hosts\n", files);

		Assert.AreEqual(0, files.Reads.Count, "the key file and the known hosts are not opened by a scan");
	}

	[TestMethod]
	public void No_candidate_holds_text_that_looks_like_a_secret()
	{
		ImportScan scan = Scan("Host web\n\tHostName w.example\n\tUser deploy\n\tIdentityFile ~/.ssh/key\n\tProxyCommand sh -c 'echo hunter2'\n");

		string everything = string.Join('\n', scan.Candidates.Select(candidate => candidate.ToString()).Concat(scan.Candidates.SelectMany(candidate => candidate.Notes).Select(note => note.Message)));

		Assert.IsFalse(everything.Contains("hunter2", StringComparison.Ordinal), "the command of a ProxyCommand is not copied into a note");
	}

	[TestMethod]
	public void Exactly_as_many_hosts_as_the_limit_are_all_offered_without_a_word_about_it()
	{
		ImportScan exact = Scan(string.Concat(Enumerable.Range(0, OpenSshConfigImporter.MaxAliases).Select(number => $"Host h{number}\n")));
		ImportScan over = Scan(string.Concat(Enumerable.Range(0, OpenSshConfigImporter.MaxAliases + 1).Select(number => $"Host h{number}\n")));

		Assert.AreEqual(OpenSshConfigImporter.MaxAliases, exact.Candidates.Length);
		Assert.IsFalse(HasNote(exact.Notes, ImportNoteKind.Warning, "are offered"));
		Assert.AreEqual(OpenSshConfigImporter.MaxAliases, over.Candidates.Length);
		Assert.IsTrue(HasNote(over.Notes, ImportNoteKind.Warning, "are offered"));
	}

	[TestMethod]
	public void A_single_key_file_has_no_note_about_keys_that_are_not_used()
	{
		ImportCandidate candidate = One("Host web\n\tIdentityFile ~/.ssh/only\n", "web");

		Assert.AreEqual(Path.Combine(FakeImportFileSystem.Home, ".ssh", "only"), candidate.PrivateKeyPath);
		Assert.AreEqual(0, candidate.Notes.Length);
	}

	[TestMethod]
	public void A_key_path_may_be_as_long_as_a_profile_takes_and_not_longer()
	{
		string longest = "/" + new string('k', ProfileLimits.MaxPathLength - 1);

		ImportCandidate fits = One($"Host web\n\tIdentityFile {longest}\n", "web");
		ImportCandidate over = One($"Host web\n\tIdentityFile {longest}k\n", "web");

		Assert.AreEqual(longest, fits.PrivateKeyPath);
		Assert.IsNull(over.PrivateKeyPath);
		Assert.IsTrue(HasNote(over.Notes, ImportNoteKind.Warning, "was not used"));
	}

	[TestMethod]
	[DataRow("LocalForward 8080 localhost:80")]
	[DataRow("RemoteForward 9000 localhost:9000")]
	[DataRow("DynamicForward 1080")]
	public void Each_kind_of_port_forward_alone_is_said_not_to_be_imported(string line)
	{
		ImportCandidate candidate = One($"Host web\n\t{line}\n", "web");

		Assert.AreEqual(1, candidate.Notes.Count(note => note.Message.Contains("Port forwards", StringComparison.Ordinal)), line);
	}

	[TestMethod]
	public void Exactly_as_many_statements_as_the_limit_are_all_read_and_the_next_one_is_said_to_be_left_out()
	{
		// The first line and the last are two statements; the lines between them are the rest.
		string filler = string.Concat(Enumerable.Repeat("\tUser x\n", SshConfigParser.MaxStatements - 2));

		ImportScan exact = Scan($"Host first\n{filler}Host last\n");
		ImportScan over = Scan($"Host first\n{filler}Host last\nHost beyond\n");

		CollectionAssert.AreEqual(new[] { "first", "last" }, exact.Candidates.Select(candidate => candidate.Name).ToArray());
		Assert.IsFalse(HasNote(exact.Notes, ImportNoteKind.Warning, "statements"));
		CollectionAssert.AreEqual(new[] { "first", "last" }, over.Candidates.Select(candidate => candidate.Name).ToArray());
		Assert.IsTrue(HasNote(over.Notes, ImportNoteKind.Warning, $"more than {SshConfigParser.MaxStatements} statements"));
	}

	[TestMethod]
	public void Files_that_include_files_are_followed_down_to_the_limit_and_the_include_beyond_it_is_said_to_be_left_out()
	{
		// The configuration includes 1.conf, which includes 2.conf, and so on: the file at the limit is read, and the include in it is not followed.
		FakeImportFileSystem files = new();

		for (int level = 1; level <= SshConfigParser.MaxIncludeDepth; level++)
		{
			string body = level < SshConfigParser.MaxIncludeDepth
				? $"Include {level + 1}.conf\n"
				: $"Host last\n\tHostName last.example\nInclude {level + 1}.conf\n";

			_ = files.Add(FakeImportFileSystem.UnderHome(".ssh", $"{level}.conf"), body);
		}

		_ = files.Add(FakeImportFileSystem.UnderHome(".ssh", $"{SshConfigParser.MaxIncludeDepth + 1}.conf"), "Host beyond\n");

		ImportScan scan = Scan("Include 1.conf\n", files);

		CollectionAssert.AreEqual(new[] { "last" }, scan.Candidates.Select(candidate => candidate.Name).ToArray());
		Assert.IsTrue(HasNote(scan.Notes, ImportNoteKind.Warning, "was not followed"));
	}
}
