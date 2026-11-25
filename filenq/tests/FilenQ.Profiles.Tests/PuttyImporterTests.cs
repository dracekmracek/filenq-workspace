// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Import;

namespace FilenQ.Profiles.Tests;

[TestClass]
public sealed class PuttyImporterTests
{
	private const string Hive = @"HKEY_CURRENT_USER\Software\SimonTatham\PuTTY\Sessions";

	private static ImportSection Session(string name, params (string Key, string Value)[] values)
	{
		Dictionary<string, string> map = new(StringComparer.OrdinalIgnoreCase);

		foreach ((string key, string value) in values)
			map[key] = value;

		return new ImportSection(name, map);
	}

	private static ImportScan Scan(params ImportSection[] sessions)
		=> PuttyImporter.ScanSessions(sessions);

	private static ImportCandidate Single(ImportScan scan)
		=> Assert.ContainsSingle(scan.Candidates);

	[TestMethod]
	public void A_session_of_a_registry_export_becomes_an_ssh_host_with_what_it_has()
	{
		string reg =
			"Windows Registry Editor Version 5.00\r\n\r\n" +
			$"[{Hive}\\Default%20Settings]\r\n\"HostName\"=\"\"\r\n\"PortNumber\"=dword:00000016\r\n\"Protocol\"=\"ssh\"\r\n\r\n" +
			$"[{Hive}\\Web%20server%20%28prod%29]\r\n\"HostName\"=\"Web1.Example.com\"\r\n\"PortNumber\"=dword:000008ae\r\n\"Protocol\"=\"ssh\"\r\n\"UserName\"=\"deploy\"\r\n" +
			"\"PublicKeyFile\"=\"C:\\\\Users\\\\me\\\\keys\\\\web.ppk\"\r\n\"ProxyMethod\"=dword:00000000\r\n\"Colour0\"=\"187,187,187\"\r\n\"Ciphers\"=hex(7):41,00,\\\r\n  42,00\r\n";

		ImportScan scan = PuttyImporter.ScanRegText(reg);

		ImportCandidate host = Single(scan);
		Assert.AreEqual(ImportSource.PuTTY, host.Source);
		Assert.AreEqual("Web server (prod)", host.Name);
		Assert.AreEqual("web1.example.com", host.Address);
		Assert.AreEqual(ImportProtocol.Ssh, host.Protocol);
		Assert.AreEqual(2222, host.Port);
		Assert.AreEqual("deploy", host.UserName);
		Assert.AreEqual(SshAuthMethod.PrivateKey, host.Authentication);
		Assert.AreEqual(@"C:\Users\me\keys\web.ppk", host.PrivateKeyPath);
		Assert.IsEmpty(host.Notes);
		Assert.IsEmpty(scan.Notes, "the default settings are no host and no remark about them is needed");
	}

	[TestMethod]
	public void A_file_in_utf16_with_a_byte_order_mark_is_read_as_regedit_writes_it()
	{
		string reg = $"Windows Registry Editor Version 5.00\r\n\r\n[{Hive}\\\u00DAdaje]\r\n\"HostName\"=\"h.example\"\r\n";
		FakeImportFileSystem files = new FakeImportFileSystem().AddBytes(@"C:\export.reg", [.. new byte[] { 0xFF, 0xFE }, .. Encoding.Unicode.GetBytes(reg)]);

		ImportScan scan = new PuttyImporter(files).ScanRegFile(@"C:\export.reg");

		Assert.AreEqual("h.example", Single(scan).Address);
		Assert.AreEqual("\u00DAdaje", Single(scan).Name);
	}

	[TestMethod]
	public void A_file_that_is_missing_is_a_warning_and_a_file_without_sessions_is_a_remark()
	{
		FakeImportFileSystem files = new FakeImportFileSystem().Add(@"C:\empty.reg", "Windows Registry Editor Version 5.00\r\n\r\n[HKEY_CURRENT_USER\\Software\\Other]\r\n");
		PuttyImporter importer = new(files);

		ImportScan missing = importer.ScanRegFile(@"C:\missing.reg");
		ImportScan empty = importer.ScanRegFile(@"C:\empty.reg");

		Assert.IsEmpty(missing.Candidates);
		Assert.AreEqual(ImportNoteKind.Warning, Assert.ContainsSingle(missing.Notes).Kind);
		Assert.Contains("missing.reg", Assert.ContainsSingle(missing.Notes).Message, StringComparison.Ordinal);
		Assert.IsEmpty(empty.Candidates);
		Assert.AreEqual(ImportNoteKind.Information, Assert.ContainsSingle(empty.Notes).Kind);
		Assert.Contains("no saved sessions", Assert.ContainsSingle(empty.Notes).Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void The_default_settings_are_no_host()
	{
		ImportScan scan = Scan(Session("Default%20Settings", ("HostName", "should.not.count")), Session("A", ("HostName", "a.example")));

		Assert.AreEqual("A", Single(scan).Name);
		Assert.IsEmpty(scan.Notes);
	}

	[TestMethod]
	[DataRow("telnet")]
	[DataRow("rlogin")]
	[DataRow("raw")]
	[DataRow("serial")]
	[DataRow("Telnet")]
	public void A_session_of_another_protocol_is_left_out_with_a_remark(string protocol)
	{
		ImportScan scan = Scan(Session("Old%20box", ("HostName", "old.example"), ("Protocol", protocol)));

		Assert.IsEmpty(scan.Candidates);
		ImportNote note = Assert.ContainsSingle(scan.Notes);
		Assert.AreEqual(ImportNoteKind.Information, note.Kind);
		Assert.Contains("Old box", note.Message, StringComparison.Ordinal);
		Assert.Contains(protocol, note.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void A_session_without_a_protocol_and_with_the_name_ssh_in_any_case_is_ssh()
	{
		ImportScan scan = Scan(Session("A", ("HostName", "a.example")), Session("B", ("HostName", "b.example"), ("Protocol", "SSH")), Session("C", ("HostName", "c.example"), ("Protocol", " ssh ")));

		CollectionAssert.AreEqual(new[] { "A", "B", "C" }, scan.Candidates.Select(static c => c.Name).ToArray());
	}

	[TestMethod]
	public void A_session_without_a_host_name_or_with_an_address_that_cannot_be_used_is_left_out_with_a_warning()
	{
		ImportScan scan = Scan(
			Session("Empty", ("HostName", string.Empty)),
			Session("Blank", ("HostName", "   ")),
			Session("Missing"),
			Session("Spaces", ("HostName", "two words")),
			Session("Url", ("HostName", "ssh://host.example")),
			Session("Fine", ("HostName", "fine.example")));

		Assert.AreEqual("Fine", Single(scan).Name);
		Assert.HasCount(5, scan.Notes);
		Assert.IsTrue(scan.Notes.All(static n => n.Kind is ImportNoteKind.Warning));
		Assert.IsTrue(scan.Notes.Any(static n => n.Message.Contains("\"Empty\"", StringComparison.Ordinal) && n.Message.Contains("no host name", StringComparison.Ordinal)));
		Assert.IsTrue(scan.Notes.Any(static n => n.Message.Contains("\"Spaces\"", StringComparison.Ordinal) && n.Message.Contains("not an address", StringComparison.Ordinal)));
	}

	[TestMethod]
	public void A_user_name_in_front_of_the_host_name_is_the_user_when_the_session_has_none()
	{
		ImportCandidate withUser = Single(Scan(Session("A", ("HostName", "admin@a.example"), ("TryAgent", "0"))));
		ImportCandidate bothSame = Single(Scan(Session("B", ("HostName", "admin@b.example"), ("UserName", "admin"), ("TryAgent", "0"))));
		ImportCandidate bothDiffer = Single(Scan(Session("C", ("HostName", "admin@c.example"), ("UserName", "other"), ("TryAgent", "0"))));
		ImportCandidate atSign = Single(Scan(Session("D", ("HostName", "a@b@d.example"), ("TryAgent", "0"))));

		Assert.AreEqual("admin", withUser.UserName);
		Assert.AreEqual("a.example", withUser.Address);
		Assert.AreEqual("admin", bothSame.UserName);
		Assert.IsEmpty(bothSame.Notes);
		Assert.AreEqual("other", bothDiffer.UserName, "the setting of the session wins");
		Assert.AreEqual(ImportNoteKind.Information, Assert.ContainsSingle(bothDiffer.Notes).Kind);
		Assert.Contains("user name in front", Assert.ContainsSingle(bothDiffer.Notes).Message, StringComparison.Ordinal);
		Assert.AreEqual("a@b", atSign.UserName, "the last @ divides");
		Assert.AreEqual("d.example", atSign.Address);
	}

	[TestMethod]
	public void The_address_is_written_in_canonical_form_and_a_name_with_blanks_around_it_is_trimmed()
	{
		ImportCandidate host = Single(Scan(Session("  Spaced%20Name  ", ("HostName", "  MiXed.Example.COM  "))));

		Assert.AreEqual("mixed.example.com", host.Address);
		Assert.AreEqual("Spaced Name", host.Name);
	}

	[TestMethod]
	public void A_name_that_is_empty_is_the_address()
	{
		ImportCandidate host = Single(Scan(Session("%20", ("HostName", "h.example"))));

		Assert.AreEqual("h.example", host.Name);
	}

	[TestMethod]
	[DataRow("22", 22, 0)]
	[DataRow("2222", 2222, 0)]
	[DataRow("65535", 65535, 0)]
	[DataRow("0", null, 1)]
	[DataRow("65536", null, 1)]
	[DataRow("abc", null, 1)]
	[DataRow("-5", null, 1)]
	[DataRow("", null, 0)]
	public void The_port_is_taken_when_it_is_one_and_a_warning_says_when_it_is_not(string port, int? expected, int warnings)
	{
		ImportCandidate host = Single(Scan(Session("A", ("HostName", "a.example"), ("PortNumber", port))));

		Assert.AreEqual(expected, host.Port);
		Assert.AreEqual(warnings, host.Notes.Count(static n => n.Kind is ImportNoteKind.Warning && n.Message.Contains("port", StringComparison.Ordinal)));
	}

	[TestMethod]
	public void A_session_without_a_port_has_the_usual_one()
		=> Assert.IsNull(Single(Scan(Session("A", ("HostName", "a.example")))).Port);

	[TestMethod]
	public void A_key_file_with_a_full_path_is_the_key_and_the_login_uses_it()
	{
		ImportCandidate windows = Single(Scan(Session("A", ("HostName", "a.example"), ("PublicKeyFile", @"C:\keys\a.ppk"))));
		ImportCandidate share = Single(Scan(Session("B", ("HostName", "b.example"), ("PublicKeyFile", @"\\nas\keys\b.ppk"))));
		ImportCandidate unix = Single(Scan(Session("C", ("HostName", "c.example"), ("PublicKeyFile", "/home/me/c.ppk"))));

		foreach (ImportCandidate host in new[] { windows, share, unix })
		{
			Assert.AreEqual(SshAuthMethod.PrivateKey, host.Authentication);
			Assert.IsNotNull(host.PrivateKeyPath);
			Assert.IsFalse(host.Notes.Any(static n => n.Kind is ImportNoteKind.Warning));
		}

		Assert.AreEqual(@"C:\keys\a.ppk", windows.PrivateKeyPath);
		Assert.AreEqual(@"\\nas\keys\b.ppk", share.PrivateKeyPath);
		Assert.AreEqual("/home/me/c.ppk", unix.PrivateKeyPath);
	}

	[TestMethod]
	[DataRow("key.ppk")]
	[DataRow(@"keys\key.ppk")]
	[DataRow(@"%USERPROFILE%\key.ppk")]
	[DataRow(@"C:\100%\key.ppk")]
	public void A_key_file_whose_path_cannot_be_used_is_a_warning_and_the_login_asks_for_the_password(string path)
	{
		ImportCandidate host = Single(Scan(Session("A", ("HostName", "a.example"), ("PublicKeyFile", path))));

		Assert.AreEqual(SshAuthMethod.Password, host.Authentication);
		Assert.IsNull(host.PrivateKeyPath);
		Assert.AreEqual(ImportNoteKind.Warning, Assert.ContainsSingle(host.Notes).Kind);
		Assert.Contains("key file", Assert.ContainsSingle(host.Notes).Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void A_key_file_with_a_path_that_is_too_long_is_not_used()
	{
		string path = @"C:\" + new string('k', 1100) + ".ppk";

		ImportCandidate host = Single(Scan(Session("A", ("HostName", "a.example"), ("PublicKeyFile", path))));

		Assert.IsNull(host.PrivateKeyPath);
		Assert.AreEqual(SshAuthMethod.Password, host.Authentication);
	}

	[TestMethod]
	public void A_session_without_a_key_asks_for_the_password_and_says_that_pageant_is_not_used()
	{
		ImportCandidate defaults = Single(Scan(Session("A", ("HostName", "a.example"))));
		ImportCandidate agentOn = Single(Scan(Session("B", ("HostName", "b.example"), ("TryAgent", "1"))));
		ImportCandidate agentOff = Single(Scan(Session("C", ("HostName", "c.example"), ("TryAgent", "0"))));
		ImportCandidate keyAndAgent = Single(Scan(Session("D", ("HostName", "d.example"), ("TryAgent", "1"), ("PublicKeyFile", @"C:\d.ppk"))));

		Assert.AreEqual(SshAuthMethod.Password, defaults.Authentication);
		Assert.AreEqual(ImportNoteKind.Information, Assert.ContainsSingle(defaults.Notes).Kind);
		Assert.Contains("Pageant", Assert.ContainsSingle(defaults.Notes).Message, StringComparison.Ordinal);
		Assert.AreEqual(1, agentOn.Notes.Length);
		Assert.IsEmpty(agentOff.Notes);
		Assert.IsEmpty(keyAndAgent.Notes, "a session with a key does not go to the agent first in FilenQ");
	}

	[TestMethod]
	public void A_proxy_is_a_warning_with_the_name_of_its_host_and_no_proxy_is_none()
	{
		ImportCandidate none = Single(Scan(Session("A", ("HostName", "a.example"), ("ProxyMethod", "0"), ("TryAgent", "0"))));
		ImportCandidate socks = Single(Scan(Session("B", ("HostName", "b.example"), ("ProxyMethod", "2"), ("ProxyHost", "proxy.example"), ("TryAgent", "0"))));
		ImportCandidate named = Single(Scan(Session("C", ("HostName", "c.example"), ("ProxyType", "socks5"), ("TryAgent", "0"))));
		ImportCandidate namedNone = Single(Scan(Session("D", ("HostName", "d.example"), ("ProxyType", "none"), ("TryAgent", "0"))));

		Assert.IsEmpty(none.Notes);
		ImportNote note = Assert.ContainsSingle(socks.Notes);
		Assert.AreEqual(ImportNoteKind.Warning, note.Kind);
		Assert.Contains("proxy.example", note.Message, StringComparison.Ordinal);
		Assert.AreEqual(ImportNoteKind.Warning, Assert.ContainsSingle(named.Notes).Kind);
		Assert.IsEmpty(namedNone.Notes);
	}

	[TestMethod]
	public void Port_forwardings_are_counted_in_a_warning_and_agent_and_x11_forwarding_are_remarks()
	{
		ImportCandidate host = Single(Scan(Session(
			"A",
			("HostName", "a.example"),
			("TryAgent", "0"),
			("PortForwardings", "L8080=localhost:80,D1080,R9000=db:5432,"),
			("AgentFwd", "1"),
			("X11Forward", "1"))));

		ImportNote forwardings = Assert.ContainsSingle(host.Notes.Where(static n => n.Kind is ImportNoteKind.Warning));
		Assert.Contains("3 port forwarding", forwardings.Message, StringComparison.Ordinal);
		Assert.AreEqual(2, host.Notes.Count(static n => n.Kind is ImportNoteKind.Information));
		Assert.IsFalse(host.Notes.Any(static n => n.Message.Contains("localhost", StringComparison.Ordinal)), "the targets of a forwarding are not repeated");
	}

	[TestMethod]
	public void No_forwarding_agent_forwarding_off_and_x11_off_have_no_remark()
	{
		ImportCandidate host = Single(Scan(Session("A", ("HostName", "a.example"), ("TryAgent", "0"), ("PortForwardings", string.Empty), ("AgentFwd", "0"), ("X11Forward", "0"))));

		Assert.IsEmpty(host.Notes);
	}

	[TestMethod]
	public void A_user_name_that_is_too_long_is_not_used()
	{
		ImportCandidate host = Single(Scan(Session("A", ("HostName", "a.example"), ("UserName", new string('u', 300)), ("TryAgent", "0"))));

		Assert.IsNull(host.UserName);
		Assert.AreEqual(ImportNoteKind.Warning, Assert.ContainsSingle(host.Notes).Kind);
	}

	[TestMethod]
	public void A_blank_user_name_is_none()
		=> Assert.IsNull(Single(Scan(Session("A", ("HostName", "a.example"), ("UserName", "  ")))).UserName);

	[TestMethod]
	public void Names_in_remarks_are_made_safe_to_show()
	{
		ImportScan scan = Scan(Session("Bad%0Aname", ("HostName", string.Empty)));

		Assert.DoesNotContain('\n', Assert.ContainsSingle(scan.Notes).Message);
		Assert.Contains("Bad?name", Assert.ContainsSingle(scan.Notes).Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void No_password_of_a_session_is_ever_read()
	{
		string reg = $"[{Hive}\\A]\n\"HostName\"=\"a.example\"\n\"ProxyPassword\"=\"hunter2\"\n\"ProxyMethod\"=dword:00000002\n\"ProxyHost\"=\"p.example\"\n\"TryAgent\"=dword:00000000\n";

		ImportScan scan = PuttyImporter.ScanRegText(reg);

		Assert.DoesNotContain("hunter2", ImportScanText.Of(scan), StringComparison.Ordinal);
	}

	[TestMethod]
	public void The_hosts_of_a_session_list_can_be_planned_into_profiles_that_pass_validation()
	{
		ImportScan scan = Scan(
			Session("Web", ("HostName", "web.example"), ("UserName", "deploy"), ("PublicKeyFile", @"C:\Users\me\keys\web.ppk"), ("PortNumber", "2222")),
			Session("Db", ("HostName", "db.example"), ("TryAgent", "0")));

		ImportPlan plan = ImportPlanner.Plan(scan.Candidates, scan.Candidates, [], @"C:\export.reg");

		Assert.IsEmpty(plan.Problems);
		Assert.IsEmpty(plan.Skipped);
		Assert.HasCount(2, plan.Profiles);
		SshEndpoint ssh = Assert.IsInstanceOfType<SshEndpoint>(plan.Profiles[0].Profile.Endpoints[0]);
		Assert.AreEqual(@"C:\Users\me\keys\web.ppk", ssh.PrivateKeyPath);
		Assert.AreEqual(2222, ssh.Port);
	}

	[TestMethod]
	public void A_host_name_that_starts_with_the_at_sign_has_no_user_in_front_of_it()
	{
		ImportCandidate host = Single(Scan(Session("A", ("HostName", "@a.example"), ("TryAgent", "0"))));

		Assert.AreEqual("a.example", host.Address);
		Assert.IsNull(host.UserName);
		Assert.IsEmpty(host.Notes);
	}

	[TestMethod]
	public void A_user_name_of_the_longest_length_is_used_and_one_character_more_is_not()
	{
		string longest = new('u', ProfileLimits.MaxUserNameLength);

		ImportCandidate fits = Single(Scan(Session("A", ("HostName", "a.example"), ("UserName", longest), ("TryAgent", "0"))));
		ImportCandidate over = Single(Scan(Session("B", ("HostName", "b.example"), ("UserName", longest + "u"), ("TryAgent", "0"))));

		Assert.AreEqual(longest, fits.UserName);
		Assert.IsEmpty(fits.Notes);
		Assert.IsNull(over.UserName);
		Assert.AreEqual(ImportNoteKind.Warning, Assert.ContainsSingle(over.Notes).Kind);
	}

	[TestMethod]
	public void A_key_file_path_of_the_longest_length_is_used_and_one_character_more_is_not()
	{
		string longest = "/" + new string('k', ProfileLimits.MaxPathLength - 1);

		ImportCandidate fits = Single(Scan(Session("A", ("HostName", "a.example"), ("PublicKeyFile", longest))));
		ImportCandidate over = Single(Scan(Session("B", ("HostName", "b.example"), ("PublicKeyFile", longest + "k"))));

		Assert.AreEqual(longest, fits.PrivateKeyPath);
		Assert.AreEqual(SshAuthMethod.PrivateKey, fits.Authentication);
		Assert.IsNull(over.PrivateKeyPath);
		Assert.AreEqual(SshAuthMethod.Password, over.Authentication);
	}

	[TestMethod]
	[DataRow(",")]
	[DataRow(" , ,")]
	public void A_list_of_forwardings_with_nothing_in_it_has_no_remark(string forwardings)
	{
		ImportCandidate host = Single(Scan(Session("A", ("HostName", "a.example"), ("TryAgent", "0"), ("PortForwardings", forwardings))));

		Assert.IsEmpty(host.Notes);
	}

	[TestMethod]
	public void The_sessions_that_the_registry_gave_are_read_and_none_is_a_remark()
	{
		ImportScan none = PuttyImporter.FromRegistry([]);
		ImportScan one = PuttyImporter.FromRegistry([Session("A", ("HostName", "a.example"))]);

		Assert.IsEmpty(none.Candidates);
		Assert.Contains("PuTTY has no saved sessions", Assert.ContainsSingle(none.Notes).Message, StringComparison.Ordinal);
		Assert.AreEqual("a.example", Single(one).Address);
	}

	[TestMethod]
	public void Missing_arguments_are_refused()
	{
		_ = Assert.Throws<ArgumentNullException>(() => PuttyImporter.ScanRegText(null!));
		_ = Assert.Throws<ArgumentException>(() => new PuttyImporter(new FakeImportFileSystem()).ScanRegFile(string.Empty));
	}
}
