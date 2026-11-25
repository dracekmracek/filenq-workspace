// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Import;

namespace FilenQ.Profiles.Tests;

[TestClass]
public sealed class WinScpImporterTests
{
	private static ImportScan Ini(params string[] lines)
		=> WinScpImporter.ScanIniText(string.Join("\r\n", lines) + "\r\n");

	private static ImportCandidate Single(ImportScan scan)
		=> Assert.ContainsSingle(scan.Candidates);

	[TestMethod]
	public void An_sftp_site_becomes_an_ssh_host_with_what_it_has()
	{
		ImportScan scan = Ini(
			"[Configuration\\Interface]",
			"Theme=dark",
			string.Empty,
			"[Sessions\\Default%20Settings]",
			"HostName=",
			string.Empty,
			"[Sessions\\root%40Prod%20Web]",
			"HostName=Web.Example.com",
			"PortNumber=2222",
			"UserName=root",
			"FSProtocol=2",
			"PublicKeyFile=C%3A%5CUsers%5Cme%5Ckeys%5Cweb.ppk",
			"RemoteDirectory=%2Fvar%2Fwww",
			"Password=A35C4F9B");

		ImportCandidate host = Single(scan);
		Assert.AreEqual(ImportSource.WinScp, host.Source);
		Assert.AreEqual("root@Prod Web", host.Name);
		Assert.AreEqual("web.example.com", host.Address);
		Assert.AreEqual(ImportProtocol.Ssh, host.Protocol);
		Assert.AreEqual(2222, host.Port);
		Assert.AreEqual("root", host.UserName);
		Assert.AreEqual(SshAuthMethod.PrivateKey, host.Authentication);
		Assert.AreEqual(@"C:\Users\me\keys\web.ppk", host.PrivateKeyPath);
		Assert.AreEqual("/var/www", host.RemoteFolder);
		Assert.IsEmpty(host.Notes);
	}

	[TestMethod]
	public void A_note_says_that_saved_passwords_are_not_imported_when_there_are_hosts_and_never_the_password()
	{
		ImportScan withHosts = Ini("[Sessions\\A]", "HostName=a.example", "Password=SECRETVALUE", "ProxyPassword=ALSOSECRET");
		ImportScan none = Ini("[Sessions\\Default%20Settings]", "HostName=");

		ImportNote note = Assert.ContainsSingle(withHosts.Notes);
		Assert.AreEqual(ImportNoteKind.Information, note.Kind);
		Assert.Contains("passwords", note.Message, StringComparison.Ordinal);
		Assert.IsEmpty(none.Notes);
		Assert.DoesNotContain("SECRET", ImportScanText.Of(withHosts), StringComparison.Ordinal);
	}

	[TestMethod]
	public void A_site_without_a_protocol_is_sftp_and_scp_is_ssh_with_a_warning()
	{
		ImportCandidate sftp = Single(Ini("[Sessions\\A]", "HostName=a.example"));
		ImportCandidate fallback = Single(Ini("[Sessions\\B]", "HostName=b.example", "FSProtocol=1"));
		ImportCandidate scp = Single(Ini("[Sessions\\C]", "HostName=c.example", "FSProtocol=0"));

		Assert.AreEqual(ImportProtocol.Ssh, sftp.Protocol);
		Assert.IsEmpty(sftp.Notes);
		Assert.AreEqual(ImportProtocol.Ssh, fallback.Protocol);
		Assert.IsEmpty(fallback.Notes);
		Assert.AreEqual(ImportProtocol.Ssh, scp.Protocol);
		ImportNote note = Assert.ContainsSingle(scp.Notes);
		Assert.AreEqual(ImportNoteKind.Warning, note.Kind);
		Assert.Contains("SCP", note.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	[DataRow("0", ImportFtpExpectation.Unencrypted)]
	[DataRow("1", ImportFtpExpectation.Implicit)]
	[DataRow("2", ImportFtpExpectation.Explicit)]
	[DataRow("3", ImportFtpExpectation.Explicit)]
	[DataRow("9", ImportFtpExpectation.UnknownIsExplicit)]
	[DataRow("-1", ImportFtpExpectation.UnknownIsExplicit)]
	public void An_ftp_site_keeps_the_protection_that_it_has(string ftps, ImportFtpExpectation expectation)
	{
		ImportCandidate host = Single(Ini("[Sessions\\F]", "HostName=ftp.example", "FSProtocol=5", "PortNumber=990", "UserName=anonymous", $"Ftps={ftps}"));

		Assert.AreEqual(ImportProtocol.Ftp, host.Protocol);
		Assert.AreEqual(990, host.Port);
		Assert.AreEqual("anonymous", host.UserName);

		switch (expectation)
		{
			case ImportFtpExpectation.Unencrypted:
				Assert.AreEqual(FtpSecurity.None, host.FtpSecurity);
				Assert.AreEqual(ImportNoteKind.Warning, Assert.ContainsSingle(host.Notes).Kind);
				Assert.Contains("without encryption", Assert.ContainsSingle(host.Notes).Message, StringComparison.Ordinal);
				break;

			case ImportFtpExpectation.Implicit:
				Assert.AreEqual(FtpSecurity.ImplicitTls, host.FtpSecurity);
				Assert.IsEmpty(host.Notes);
				break;

			case ImportFtpExpectation.Explicit:
				Assert.AreEqual(FtpSecurity.ExplicitTls, host.FtpSecurity);
				Assert.IsEmpty(host.Notes);
				break;

			default:
				Assert.AreEqual(FtpSecurity.ExplicitTls, host.FtpSecurity);
				Assert.AreEqual(ImportNoteKind.Warning, Assert.ContainsSingle(host.Notes).Kind);
				break;
		}
	}

	[TestMethod]
	public void An_ftp_site_without_the_setting_for_encryption_is_unencrypted_with_a_warning()
	{
		ImportCandidate host = Single(Ini("[Sessions\\F]", "HostName=ftp.example", "FSProtocol=5"));

		Assert.AreEqual(FtpSecurity.None, host.FtpSecurity);
		Assert.IsNull(host.Port);
		Assert.AreEqual(ImportNoteKind.Warning, Assert.ContainsSingle(host.Notes).Kind);
	}

	[TestMethod]
	[DataRow("6", "WebDAV")]
	[DataRow("7", "Amazon S3")]
	[DataRow("3", "not known")]
	[DataRow("99", "not known")]
	public void A_site_of_a_protocol_that_FilenQ_has_no_login_for_is_left_out_with_a_remark(string protocol, string expectedText)
	{
		ImportScan scan = Ini("[Sessions\\Cloud]", "HostName=cloud.example", $"FSProtocol={protocol}", "[Sessions\\Fine]", "HostName=fine.example");

		Assert.AreEqual("Fine", Single(scan).Name);
		ImportNote note = Assert.ContainsSingle(scan.Notes.Where(static n => n.Message.Contains("Cloud", StringComparison.Ordinal)));
		Assert.AreEqual(ImportNoteKind.Information, note.Kind);
		Assert.Contains(expectedText, note.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void A_name_with_a_folder_keeps_the_folder_and_blanks_are_decoded()
	{
		ImportCandidate host = Single(Ini("[Sessions\\Customers/Acme%20Corp/web%2D1]", "HostName=acme.example"));

		Assert.AreEqual("Customers/Acme Corp/web-1", host.Name);
	}

	[TestMethod]
	public void A_site_without_a_host_name_or_with_an_address_that_cannot_be_used_is_left_out_with_a_warning()
	{
		ImportScan scan = Ini(
			"[Sessions\\Empty]",
			"HostName=",
			"[Sessions\\Missing]",
			"UserName=x",
			"[Sessions\\Spaces]",
			"HostName=two%20words",
			"[Sessions\\Fine]",
			"HostName=fine.example");

		Assert.AreEqual("Fine", Single(scan).Name);
		Assert.AreEqual(3, scan.Notes.Count(static n => n.Kind is ImportNoteKind.Warning));
	}

	[TestMethod]
	[DataRow("22", 22, 0)]
	[DataRow("21", 21, 0)]
	[DataRow("0", null, 1)]
	[DataRow("70000", null, 1)]
	[DataRow("x", null, 1)]
	[DataRow("", null, 0)]
	public void The_port_is_taken_when_it_is_one_and_a_warning_says_when_it_is_not(string port, int? expected, int warnings)
	{
		ImportCandidate host = Single(Ini("[Sessions\\A]", "HostName=a.example", $"PortNumber={port}"));

		Assert.AreEqual(expected, host.Port);
		Assert.AreEqual(warnings, host.Notes.Count(static n => n.Kind is ImportNoteKind.Warning && n.Message.Contains("port", StringComparison.Ordinal)));
	}

	[TestMethod]
	[DataRow("%2Fvar%2Fwww", "/var/www")]
	[DataRow("%2F", "/")]
	[DataRow("www", null)]
	[DataRow("~%2Fwww", null)]
	[DataRow("", null)]
	public void Only_a_folder_from_the_root_is_taken_as_the_folder_to_open(string value, string? expected)
		=> Assert.AreEqual(expected, Single(Ini("[Sessions\\A]", "HostName=a.example", $"RemoteDirectory={value}")).RemoteFolder);

	[TestMethod]
	[DataRow("key.ppk")]
	[DataRow("keys%5Ckey.ppk")]
	[DataRow("%25USERPROFILE%25%5Ckey.ppk")]
	public void A_key_file_whose_path_cannot_be_used_is_a_warning_and_the_login_asks_for_the_password(string value)
	{
		ImportCandidate host = Single(Ini("[Sessions\\A]", "HostName=a.example", $"PublicKeyFile={value}"));

		Assert.AreEqual(SshAuthMethod.Password, host.Authentication);
		Assert.IsNull(host.PrivateKeyPath);
		Assert.AreEqual(ImportNoteKind.Warning, Assert.ContainsSingle(host.Notes).Kind);
	}

	[TestMethod]
	public void A_proxy_and_a_tunnel_are_warnings()
	{
		ImportCandidate proxy = Single(Ini("[Sessions\\A]", "HostName=a.example", "ProxyMethod=3", "ProxyHost=p.example"));
		ImportCandidate tunnel = Single(Ini("[Sessions\\B]", "HostName=b.example", "Tunnel=1", "TunnelHostName=jump.example"));
		ImportCandidate none = Single(Ini("[Sessions\\C]", "HostName=c.example", "ProxyMethod=0", "Tunnel=0"));

		Assert.AreEqual(ImportNoteKind.Warning, Assert.ContainsSingle(proxy.Notes).Kind);
		Assert.AreEqual(ImportNoteKind.Warning, Assert.ContainsSingle(tunnel.Notes).Kind);
		Assert.Contains("jump host", Assert.ContainsSingle(tunnel.Notes).Message, StringComparison.Ordinal);
		Assert.IsEmpty(none.Notes);
	}

	[TestMethod]
	public void Comments_other_sections_and_lines_that_are_no_settings_are_ignored()
	{
		ImportScan scan = Ini(
			"; WinSCP configuration file",
			"# another kind of comment",
			"[Configuration]",
			"HostName=not.a.site",
			"[Sessions\\]",
			"HostName=no.name",
			"[Sessions\\A]",
			"; comment inside",
			"HostName=a.example",
			"no equals sign",
			"=novalue",
			"UserName=me");

		ImportCandidate host = Single(scan);
		Assert.AreEqual("a.example", host.Address);
		Assert.AreEqual("me", host.UserName);
	}

	[TestMethod]
	public void The_section_names_do_not_depend_on_case_and_a_value_may_have_an_equals_sign()
	{
		ImportScan scan = Ini("[sessions\\Lower]", "hostname=lower.example", "USERNAME=x=y");

		Assert.AreEqual("Lower", Single(scan).Name);
		Assert.AreEqual("x=y", Single(scan).UserName);
	}

	[TestMethod]
	public void An_ini_file_is_read_in_every_encoding_that_an_editor_may_have_saved_it_in()
	{
		string text = "[Sessions\\\u00DAdaje]\r\nHostName=h.example\r\n";
		FakeImportFileSystem files = new FakeImportFileSystem()
			.AddBytes(@"C:\a.ini", Encoding.UTF8.GetBytes(text))
			.AddBytes(@"C:\b.ini", [.. new byte[] { 0xEF, 0xBB, 0xBF }, .. Encoding.UTF8.GetBytes(text)])
			.AddBytes(@"C:\c.ini", [.. new byte[] { 0xFF, 0xFE }, .. Encoding.Unicode.GetBytes(text)]);
		WinScpImporter importer = new(files);

		foreach (string path in new[] { @"C:\a.ini", @"C:\b.ini", @"C:\c.ini" })
		{
			ImportCandidate host = Single(importer.ScanIniFile(path));

			Assert.AreEqual("h.example", host.Address, path);
		}
	}

	[TestMethod]
	public void A_file_that_is_missing_is_a_warning_and_a_file_without_sites_is_a_remark()
	{
		FakeImportFileSystem files = new FakeImportFileSystem().Add(@"C:\empty.ini", "[Configuration]\r\nX=1\r\n").Add(@"C:\empty.reg", "Windows Registry Editor Version 5.00\r\n");
		WinScpImporter importer = new(files);

		ImportScan missing = importer.ScanIniFile(@"C:\missing.ini");
		ImportScan emptyIni = importer.ScanIniFile(@"C:\empty.ini");
		ImportScan emptyReg = importer.ScanRegFile(@"C:\empty.reg");
		ImportScan missingReg = importer.ScanRegFile(@"C:\missing.reg");

		Assert.AreEqual(ImportNoteKind.Warning, Assert.ContainsSingle(missing.Notes).Kind);
		Assert.AreEqual(ImportNoteKind.Warning, Assert.ContainsSingle(missingReg.Notes).Kind);
		Assert.AreEqual(ImportNoteKind.Information, Assert.ContainsSingle(emptyIni.Notes).Kind);
		Assert.AreEqual(ImportNoteKind.Information, Assert.ContainsSingle(emptyReg.Notes).Kind);
		Assert.IsEmpty(missing.Candidates);
		Assert.IsEmpty(emptyIni.Candidates);
		Assert.IsEmpty(emptyReg.Candidates);
	}

	[TestMethod]
	public void A_registry_export_of_the_sites_is_read_like_the_ini_file_but_without_percent_coding_of_values()
	{
		string reg =
			"Windows Registry Editor Version 5.00\r\n\r\n" +
			"[HKEY_CURRENT_USER\\Software\\Martin Prikryl\\WinSCP 2\\Sessions\\Prod%20Web]\r\n" +
			"\"HostName\"=\"web.example\"\r\n\"PortNumber\"=dword:000008ae\r\n\"FSProtocol\"=dword:00000002\r\n\"UserName\"=\"deploy\"\r\n" +
			"\"PublicKeyFile\"=\"C:\\\\Users\\\\me\\\\web.ppk\"\r\n\"Password\"=\"A35C\"\r\n";
		WinScpImporter importer = new(new FakeImportFileSystem().Add(@"C:\sites.reg", reg));

		ImportCandidate host = Single(importer.ScanRegFile(@"C:\sites.reg"));

		Assert.AreEqual("Prod Web", host.Name);
		Assert.AreEqual(2222, host.Port);
		Assert.AreEqual(@"C:\Users\me\web.ppk", host.PrivateKeyPath);
		Assert.AreEqual("deploy", host.UserName);
	}

	[TestMethod]
	public void The_hosts_of_a_site_list_can_be_planned_into_profiles_that_pass_validation()
	{
		ImportScan scan = Ini(
			"[Sessions\\Web]", "HostName=web.example", "UserName=deploy", "PublicKeyFile=C%3A%5Ckeys%5Cweb.ppk", "RemoteDirectory=%2Fvar%2Fwww",
			"[Sessions\\Files]", "HostName=ftp.example", "FSProtocol=5", "Ftps=3", "UserName=anonymous", "RemoteDirectory=%2Fpub");

		ImportPlan plan = ImportPlanner.Plan(scan.Candidates, scan.Candidates, [], @"C:\WinSCP.ini");

		Assert.IsEmpty(plan.Problems);
		Assert.IsEmpty(plan.Skipped);
		Assert.HasCount(2, plan.Profiles);
		SshEndpoint ssh = Assert.IsInstanceOfType<SshEndpoint>(plan.Profiles[0].Profile.Endpoints[0]);
		FtpEndpoint ftp = Assert.IsInstanceOfType<FtpEndpoint>(plan.Profiles[1].Profile.Endpoints[0]);
		Assert.AreEqual("/var/www", ssh.DefaultRemoteFolder);
		Assert.AreEqual(FtpSecurity.ExplicitTls, ftp.Security);
		Assert.AreEqual("/pub", ftp.DefaultRemoteFolder);
	}

	[TestMethod]
	public void Only_so_many_sites_and_settings_are_read()
	{
		string many = string.Concat(Enumerable.Range(0, ImportRules.MaxSections + 10).Select(static i => $"[Sessions\\S{i}]\nHostName=h{i}.example\n"));

		ImportScan scan = WinScpImporter.ScanIniText(many);

		Assert.HasCount(ImportRules.MaxSections, scan.Candidates);
	}

	[TestMethod]
	public void A_user_name_of_the_longest_length_is_used_and_one_character_more_is_not()
	{
		string longest = new('u', ProfileLimits.MaxUserNameLength);

		ImportCandidate fits = Single(Ini("[Sessions\\A]", "HostName=a.example", $"UserName={longest}"));
		ImportCandidate over = Single(Ini("[Sessions\\B]", "HostName=b.example", $"UserName={longest}u"));

		Assert.AreEqual(longest, fits.UserName);
		Assert.IsEmpty(fits.Notes);
		Assert.IsNull(over.UserName);
		Assert.AreEqual(ImportNoteKind.Warning, Assert.ContainsSingle(over.Notes).Kind);
	}

	[TestMethod]
	public void A_key_file_path_and_a_folder_of_the_longest_length_are_used_and_one_character_more_is_not()
	{
		string key = "/" + new string('k', ProfileLimits.MaxPathLength - 1);
		string folder = "/" + new string('d', ProfileLimits.MaxPathLength - 1);

		ImportCandidate fits = Single(Ini("[Sessions\\A]", "HostName=a.example", $"PublicKeyFile=%2F{new string('k', ProfileLimits.MaxPathLength - 1)}", $"RemoteDirectory=%2F{new string('d', ProfileLimits.MaxPathLength - 1)}"));
		ImportCandidate over = Single(Ini("[Sessions\\B]", "HostName=b.example", $"PublicKeyFile=%2F{new string('k', ProfileLimits.MaxPathLength)}", $"RemoteDirectory=%2F{new string('d', ProfileLimits.MaxPathLength)}"));

		Assert.AreEqual(key, fits.PrivateKeyPath);
		Assert.AreEqual(SshAuthMethod.PrivateKey, fits.Authentication);
		Assert.AreEqual(folder, fits.RemoteFolder);
		Assert.IsNull(over.PrivateKeyPath);
		Assert.AreEqual(SshAuthMethod.Password, over.Authentication);
		Assert.IsNull(over.RemoteFolder);
	}

	[TestMethod]
	public void An_ftp_site_whose_name_is_blank_is_called_by_its_address()
	{
		ImportCandidate host = Single(Ini("[Sessions\\%20]", "HostName=ftp.example", "FSProtocol=5"));

		Assert.AreEqual("ftp.example", host.Name);
	}

	[TestMethod]
	public void The_settings_after_the_last_that_a_site_may_have_are_not_read()
	{
		string Fillers(int count) => string.Concat(Enumerable.Range(0, count).Select(static i => $"v{i}=1\n"));

		ImportScan last = WinScpImporter.ScanIniText("[Sessions\\A]\n" + Fillers(ImportRules.MaxValuesPerSection - 1) + "HostName=last.example\n");
		ImportScan beyond = WinScpImporter.ScanIniText("[Sessions\\A]\n" + Fillers(ImportRules.MaxValuesPerSection) + "HostName=beyond.example\n");

		Assert.AreEqual("last.example", Single(last).Address, "the setting that makes the limit is read");
		Assert.IsEmpty(beyond.Candidates, "the one after it is not");
		Assert.IsTrue(beyond.Notes.Any(static note => note.Message.Contains("no host name", StringComparison.Ordinal)));
	}

	[TestMethod]
	public void The_sites_that_the_registry_gave_are_read_and_none_is_a_remark()
	{
		ImportScan none = WinScpImporter.FromRegistry([]);
		ImportScan one = WinScpImporter.FromRegistry([new ImportSection("A", new Dictionary<string, string> { ["HostName"] = "a.example" })]);

		Assert.IsEmpty(none.Candidates);
		Assert.Contains("registry", Assert.ContainsSingle(none.Notes).Message, StringComparison.Ordinal);
		Assert.AreEqual("a.example", Single(one).Address);
	}

	[TestMethod]
	public void Missing_arguments_are_refused()
	{
		_ = Assert.Throws<ArgumentNullException>(() => WinScpImporter.ScanIniText(null!));
		_ = Assert.Throws<ArgumentException>(() => new WinScpImporter(new FakeImportFileSystem()).ScanIniFile(string.Empty));
		_ = Assert.Throws<ArgumentException>(() => new WinScpImporter(new FakeImportFileSystem()).ScanRegFile(string.Empty));
	}
}

/// <summary>What the protection of an imported FTP site must turn out as; the values of a data row cannot be the types of the library.</summary>
public enum ImportFtpExpectation
{
	Unencrypted,
	Implicit,
	Explicit,
	UnknownIsExplicit,
}
