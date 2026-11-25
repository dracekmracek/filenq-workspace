// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Profiles.Import;

namespace FilenQ.Profiles.Tests;

[TestClass]
public sealed class SshConfigResolverTests
{
	private static SshConfigDocument Parse(string text, FakeImportFileSystem? files = null)
		=> new SshConfigParser(files ?? new FakeImportFileSystem(), FakeImportFileSystem.Home).Parse(FakeImportFileSystem.ConfigPath, text, depth: 0);

	private static ResolvedSshHost Resolve(string text, string alias, FakeImportFileSystem? files = null)
		=> SshConfigResolver.Resolve(Parse(text, files), alias);

	[TestMethod]
	public void The_first_value_of_a_keyword_wins_and_later_ones_are_ignored()
	{
		ResolvedSshHost host = Resolve("Host web\n\tHostName first.example\n\tHostName second.example\n\tUser a\nHost *\n\tUser b\n", "web");

		Assert.AreEqual("first.example", host.First("hostname"));
		Assert.AreEqual("a", host.First("user"));
	}

	[TestMethod]
	public void A_setting_before_every_Host_line_applies_to_every_host_and_comes_first()
	{
		ResolvedSshHost host = Resolve("User global\nHost web\n\tUser local\n\tPort 2222\n", "web");

		Assert.AreEqual("global", host.First("user"));
		Assert.AreEqual("2222", host.First("port"));
		Assert.IsTrue(host.NamedByHostLine);
	}

	[TestMethod]
	public void Keywords_are_read_in_any_case()
	{
		ResolvedSshHost host = Resolve("HOST web\n\thostname W.Example\n\tPORT 2200\n", "web");

		Assert.AreEqual("W.Example", host.First("hostname"));
		Assert.AreEqual("2200", host.First("port"));
	}

	[TestMethod]
	public void Every_identity_file_adds_up_in_the_order_of_the_file_and_a_repeated_one_counts_once()
	{
		ResolvedSshHost host = Resolve("Host web\n\tIdentityFile ~/.ssh/one\n\tIdentityFile ~/.ssh/two\n\tIdentityFile ~/.ssh/one\nHost *\n\tIdentityFile ~/.ssh/three\n", "web");

		CollectionAssert.AreEqual(new[] { "~/.ssh/one", "~/.ssh/two", "~/.ssh/three" }, host.IdentityFiles.ToArray());
	}

	[TestMethod]
	public void No_more_identity_files_than_OpenSSH_takes_are_kept()
	{
		string text = "Host web\n" + string.Concat(Enumerable.Range(0, SshConfigResolver.MaxIdentityFiles + 20).Select(number => $"\tIdentityFile ~/.ssh/key{number}\n"));

		ResolvedSshHost host = Resolve(text, "web");

		Assert.AreEqual(SshConfigResolver.MaxIdentityFiles, host.IdentityFiles.Length);
		Assert.AreEqual("~/.ssh/key0", host.IdentityFiles[0]);
	}

	[TestMethod]
	public void A_host_line_applies_to_a_name_that_one_of_its_patterns_matches_and_no_negated_one_does()
	{
		const string Config = "Host web* !web9 db\n\tUser matched\n";

		Assert.AreEqual("matched", Resolve(Config, "web1").First("user"));
		Assert.AreEqual("matched", Resolve(Config, "db").First("user"));
		Assert.IsNull(Resolve(Config, "web9").First("user"));
		Assert.IsNull(Resolve(Config, "other").First("user"));
	}

	[TestMethod]
	public void A_negated_pattern_keeps_the_line_from_applying_wherever_it_stands_among_the_patterns()
	{
		Assert.IsNull(Resolve("Host !web *\n\tUser x\n", "web").First("user"));
		Assert.AreEqual("x", Resolve("Host !web *\n\tUser x\n", "other").First("user"));
		Assert.IsNull(Resolve("Host * !web\n\tUser x\n", "web").First("user"));
	}

	[TestMethod]
	public void A_line_with_only_a_negated_pattern_applies_to_no_one()
	{
		Assert.IsNull(Resolve("Host !web\n\tUser x\n", "other").First("user"));
	}

	[TestMethod]
	public void Host_patterns_are_matched_with_the_case_of_the_name_that_was_typed()
	{
		Assert.IsNull(Resolve("Host Web\n\tUser x\n", "web").First("user"));
		Assert.AreEqual("x", Resolve("Host Web\n\tUser x\n", "Web").First("user"));
	}

	[TestMethod]
	public void A_name_is_a_host_of_its_own_only_when_a_line_that_applies_names_it_without_a_wildcard()
	{
		Assert.IsTrue(Resolve("Host web\n", "web").NamedByHostLine);
		Assert.IsTrue(Resolve("Host *.example web\n", "web").NamedByHostLine);
		Assert.IsFalse(Resolve("Host web*\n\tUser x\n", "web1").NamedByHostLine);
		Assert.IsFalse(Resolve("Host *\n", "web").NamedByHostLine);
		Assert.IsFalse(Resolve("Host web !web\n", "web").NamedByHostLine);
		Assert.IsFalse(Resolve("Host other\n", "web").NamedByHostLine);
	}

	[TestMethod]
	public void A_Match_all_always_applies_and_any_other_Match_is_not_evaluated_and_is_reported()
	{
		ResolvedSshHost host = Resolve("Host web\n\tHostName a\nMatch host zzz\n\tHostName b\n\tUser skipped\nMatch all\n\tPort 2222\n", "web");

		Assert.AreEqual("a", host.First("hostname"));
		Assert.IsNull(host.First("user"), "what follows a Match that is not evaluated is not used");
		Assert.AreEqual("2222", host.First("port"));
		Assert.AreEqual(1, host.SkippedMatches.Length);
		Assert.AreEqual(3, host.SkippedMatches[0].Line);
	}

	[TestMethod]
	public void A_Host_line_after_a_Match_that_is_not_evaluated_applies_again()
	{
		ResolvedSshHost host = Resolve("Match user nobody\n\tUser skipped\nHost web\n\tPort 2200\n", "web");

		Assert.AreEqual("2200", host.First("port"));
		Assert.IsNull(host.First("user"));
		Assert.IsTrue(host.NamedByHostLine);
	}

	[TestMethod]
	public void A_Match_all_is_read_in_any_case_and_only_when_it_is_alone()
	{
		Assert.AreEqual("x", Resolve("Match ALL\n\tUser x\n", "web").First("user"));
		Assert.IsNull(Resolve("Match all user nobody\n\tUser x\n", "web").First("user"));
		Assert.IsNull(Resolve("Match\n\tUser x\n", "web").First("user"));
	}

	[TestMethod]
	public void A_line_without_its_argument_says_nothing_and_does_not_take_the_place_of_a_later_value()
	{
		ResolvedSshHost host = Resolve("Host web\n\tUser\n\tUser real\n\tHostName\n", "web");

		Assert.AreEqual("real", host.First("user"));
		Assert.IsFalse(host.Has("hostname"));
	}

	[TestMethod]
	public void A_Host_line_without_a_pattern_is_left_out_and_does_not_change_what_applies()
	{
		ResolvedSshHost host = Resolve("Host web\n\tPort 1\nHost\n\tUser kept\n", "web");

		Assert.AreEqual("kept", host.First("user"));
	}

	[TestMethod]
	[DataRow("ProxyCommand ssh a\nProxyJump web\n", "ssh", null, "a command that comes first keeps a jump host from applying")]
	[DataRow("ProxyJump web\nProxyCommand ssh a\n", null, "web", "a jump host that comes first keeps a command from applying")]
	[DataRow("ProxyCommand none\nProxyJump web\n", "none", null, "ProxyCommand none counts as set")]
	[DataRow("ProxyJump none\nProxyCommand ssh a\n", "ssh", "none", "ProxyJump none leaves the way open for a command")]
	[DataRow("ProxyJump none\nProxyJump web\n", null, "none", "the first ProxyJump wins, none or not")]
	[DataRow("ProxyCommand none\nProxyCommand ssh b\n", "none", null, "the first ProxyCommand wins, none or not")]
	[DataRow("ProxyJump web\nProxyJump db\n", null, "web", "the first ProxyJump wins")]
	[DataRow("ProxyJump NONE\nProxyCommand ssh a\nProxyJump web\n", "ssh", "NONE", "a jump host after a command does not apply")]
	public void A_proxy_command_and_a_proxy_jump_exclude_each_other_the_way_OpenSSH_has_it(string config, string? command, string? jump, string why)
	{
		ResolvedSshHost host = Resolve(config, "x");

		Assert.AreEqual(command, host.First("proxycommand"), why);
		Assert.AreEqual(jump, host.First("proxyjump"), why);
	}

	[TestMethod]
	public void The_literal_names_of_the_Host_lines_are_listed_once_each_in_the_order_of_the_file()
	{
		SshConfigDocument document = Parse("Host b a\nHost *.example web? !c\nHost a d\nHost \"e f\"\n");

		CollectionAssert.AreEqual(new[] { "b", "a", "d", "e f" }, SshConfigResolver.LiteralAliases(document).ToArray());
	}

	[TestMethod]
	public void An_included_file_is_read_where_the_Include_stands_and_its_Host_lines_apply_inside_it()
	{
		string included = FakeImportFileSystem.UnderHome(".ssh", "conf.d", "web.conf");
		FakeImportFileSystem files = new FakeImportFileSystem().Add(included, "Host web\n\tHostName inc.example\n");

		SshConfigDocument document = Parse("Include conf.d/*.conf\nHost web\n\tHostName main.example\n\tUser u\n", files);
		ResolvedSshHost host = SshConfigResolver.Resolve(document, "web");

		Assert.AreEqual("inc.example", host.First("hostname"), "the included file comes first, so its value wins");
		Assert.AreEqual("u", host.First("user"));
		CollectionAssert.AreEqual(new[] { "web" }, SshConfigResolver.LiteralAliases(document).ToArray());
	}

	[TestMethod]
	public void An_Include_under_a_Host_line_is_read_for_the_hosts_that_line_applies_to_and_not_for_the_others()
	{
		string included = FakeImportFileSystem.UnderHome(".ssh", "o.conf");
		FakeImportFileSystem files = new FakeImportFileSystem().Add(included, "Host other\n\tUser y\n");
		SshConfigDocument document = Parse("Host web\n\tInclude o.conf\n\tUser z\n", files);

		Assert.AreEqual("z", SshConfigResolver.Resolve(document, "web").First("user"), "the Host line of the included file did not apply and its effect ended with the file");
		Assert.IsNull(SshConfigResolver.Resolve(document, "other").First("user"), "the Include was not reached for other, so the Host line inside it was not read");
		Assert.IsFalse(SshConfigResolver.Resolve(document, "other").NamedByHostLine);
	}

	[TestMethod]
	public void What_an_included_file_switches_on_or_off_ends_with_the_file()
	{
		string included = FakeImportFileSystem.UnderHome(".ssh", "o.conf");
		FakeImportFileSystem files = new FakeImportFileSystem().Add(included, "Host other\n\tUser y\n");
		SshConfigDocument document = Parse("Include o.conf\nUser z\n", files);

		Assert.AreEqual("z", SshConfigResolver.Resolve(document, "web").First("user"));
		Assert.AreEqual("y", SshConfigResolver.Resolve(document, "other").First("user"));
	}

	[TestMethod]
	public void A_relative_Include_refers_to_the_ssh_folder_of_the_person_and_an_absolute_one_to_itself()
	{
		string relative = FakeImportFileSystem.UnderHome(".ssh", "rel.conf");
		string absolute = FakeImportFileSystem.UnderHome("elsewhere", "abs.conf");
		string viaHome = FakeImportFileSystem.UnderHome("via", "home.conf");
		FakeImportFileSystem files = new FakeImportFileSystem().Add(relative, "Port 1\n").Add(absolute, "User abs\n").Add(viaHome, "HostName viahome\n");

		string config = $"Include rel.conf\nInclude \"{absolute}\"\nInclude ~/via/home.conf\n";
		ResolvedSshHost host = Resolve(config, "x", files);

		Assert.AreEqual("1", host.First("port"));
		Assert.AreEqual("abs", host.First("user"));
		Assert.AreEqual("viahome", host.First("hostname"));
	}

	[TestMethod]
	public void An_Include_may_name_several_files_and_a_file_that_is_not_there_is_not_an_error()
	{
		FakeImportFileSystem files = new FakeImportFileSystem()
			.Add(FakeImportFileSystem.UnderHome(".ssh", "a.conf"), "Port 1\n")
			.Add(FakeImportFileSystem.UnderHome(".ssh", "b.conf"), "User b\n");

		ResolvedSshHost host = Resolve("Include a.conf missing.conf b.conf\n", "x", files);

		Assert.AreEqual("1", host.First("port"));
		Assert.AreEqual("b", host.First("user"));
	}

	[TestMethod]
	public void Files_that_include_each_other_in_a_circle_are_read_to_a_fixed_depth_and_then_stop()
	{
		string config = FakeImportFileSystem.ConfigPath;
		FakeImportFileSystem files = new FakeImportFileSystem().Add(config, "Include config\nUser looped\n");
		SshConfigParser parser = new(files, FakeImportFileSystem.Home);

		SshConfigDocument? document = parser.ReadFile(config);

		Assert.IsNotNull(document);
		Assert.AreEqual("looped", SshConfigResolver.Resolve(document, "x").First("user"));
		Assert.IsTrue(parser.Notes.Any(note => note.Kind == ImportNoteKind.Warning && note.Message.Contains("deep", StringComparison.Ordinal)));
		Assert.IsTrue(files.Reads.Count <= SshConfigParser.MaxIncludeDepth + 2, $"{files.Reads.Count} reads");
	}

	[TestMethod]
	public void No_more_files_than_the_limit_are_read_and_the_rest_is_reported()
	{
		FakeImportFileSystem files = new();
		string folder = FakeImportFileSystem.UnderHome(".ssh", "many");

		for (int number = 0; number < SshConfigParser.MaxDocuments + 30; number++)
			files.Add(Path.Combine(folder, $"f{number:D4}.conf"), $"Host h{number}\n");

		SshConfigParser parser = new(files, FakeImportFileSystem.Home);
		SshConfigDocument document = parser.Parse(FakeImportFileSystem.ConfigPath, "Include many/*.conf\n", depth: 0);

		int read = document.Statements.OfType<IncludeStatement>().Single().Documents.Length;

		Assert.AreEqual(SshConfigParser.MaxDocuments - 1, read, "the file that includes counts too");
		Assert.IsTrue(parser.Notes.Any(note => note.Message.Contains("were not", StringComparison.Ordinal)));
	}

	[TestMethod]
	public void A_line_that_is_not_understood_is_reported_with_its_place_and_the_rest_of_the_file_is_read()
	{
		SshConfigParser parser = new(new FakeImportFileSystem(), FakeImportFileSystem.Home);
		SshConfigDocument document = parser.Parse(FakeImportFileSystem.ConfigPath, "Host web\n\tUser \"open\n\tPort 22\n", depth: 0);

		ImmutableArray<ImportNote> notes = parser.Notes;

		Assert.AreEqual(1, notes.Length);
		Assert.IsTrue(notes[0].Message.Contains("Line 2", StringComparison.Ordinal), notes[0].Message);
		Assert.AreEqual("22", SshConfigResolver.Resolve(document, "web").First("port"));
	}

	[TestMethod]
	public void A_file_of_text_in_UTF_16_or_with_a_byte_order_mark_is_read()
	{
		FakeImportFileSystem files = new();
		string utf16 = FakeImportFileSystem.UnderHome(".ssh", "u16.conf");
		string bom = FakeImportFileSystem.UnderHome(".ssh", "bom.conf");

		files.AddBytes(utf16, [.. new byte[] { 0xFF, 0xFE }, .. System.Text.Encoding.Unicode.GetBytes("Host a\nUser sixteen\n")]);
		files.AddBytes(bom, [.. new byte[] { 0xEF, 0xBB, 0xBF }, .. System.Text.Encoding.UTF8.GetBytes("Host b\nUser bommed\n")]);

		Assert.AreEqual("sixteen", Resolve("Include u16.conf\n", "a", files).First("user"));
		Assert.AreEqual("bommed", Resolve("Include bom.conf\n", "b", files).First("user"));
	}

	[TestMethod]
	public void A_keyword_without_an_argument_has_no_first_value()
	{
		ResolvedSshHost host = new()
		{
			Alias = "web",
			Values = new Dictionary<string, ImmutableArray<string>> { ["port"] = [] },
			IdentityFiles = [],
			SkippedMatches = [],
		};

		Assert.IsNull(host.First("port"));
		Assert.IsNull(host.First("missing"));
	}
}
