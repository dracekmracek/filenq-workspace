// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles.Import;

namespace FilenQ.Profiles.Tests;

[TestClass]
public sealed class RegFileReaderTests
{
	private const string Parent = @"Software\Test\Sessions";
	private const string Hive = @"HKEY_CURRENT_USER\Software\Test\Sessions";

	private static string Reg(params string[] lines)
		=> "Windows Registry Editor Version 5.00\r\n\r\n" + string.Join("\r\n", lines) + "\r\n";

	private static IReadOnlyList<ImportSection> Read(params string[] lines)
		=> RegFileReader.ReadSections(Reg(lines), Parent);

	[TestMethod]
	public void The_keys_below_the_path_are_sessions_with_their_text_and_number_values()
	{
		IReadOnlyList<ImportSection> sections = Read(
			$@"[{Hive}\First]",
			"\"HostName\"=\"example.com\"",
			"\"PortNumber\"=dword:0000162e",
			string.Empty,
			$@"[{Hive}\Second%20One]",
			"\"HostName\"=\"other.example\"");

		Assert.HasCount(2, sections);
		Assert.AreEqual("First", sections[0].Name);
		Assert.AreEqual("example.com", sections[0].Get("HostName"));
		Assert.AreEqual("5678", sections[0].Get("PortNumber"), "a dword is a decimal number");
		Assert.AreEqual("Second%20One", sections[1].Name, "the name is as the registry has it");
		Assert.AreEqual("other.example", sections[1].Get("HostName"));
	}

	[TestMethod]
	public void The_hive_and_the_case_of_the_path_do_not_matter()
	{
		IReadOnlyList<ImportSection> sections = RegFileReader.ReadSections(
			Reg(@"[HKCU\software\TEST\sessions\A]", "\"x\"=\"1\"", @"[HKEY_LOCAL_MACHINE\SOFTWARE\Test\Sessions\B]", "\"x\"=\"2\""),
			Parent);

		CollectionAssert.AreEqual(new[] { "A", "B" }, sections.Select(static s => s.Name).ToArray());
	}

	[TestMethod]
	public void Keys_that_are_not_directly_below_the_path_are_no_sessions()
	{
		IReadOnlyList<ImportSection> sections = Read(
			$@"[{Hive}]",
			"\"x\"=\"parent\"",
			$@"[{Hive}\A]",
			"\"x\"=\"1\"",
			$@"[{Hive}\A\Deeper]",
			"\"x\"=\"deeper\"",
			@"[HKEY_CURRENT_USER\Software\Test\Other\C]",
			"\"x\"=\"other\"",
			@"[HKEY_CURRENT_USER\Software\Test\SessionsX\D]",
			"\"x\"=\"similar\"");

		CollectionAssert.AreEqual(new[] { "A" }, sections.Select(static s => s.Name).ToArray());
		Assert.AreEqual("1", sections[0].Get("x"), "what is deeper does not mix into the session");
	}

	[TestMethod]
	public void A_key_that_is_deleted_by_the_file_is_no_session()
	{
		IReadOnlyList<ImportSection> sections = Read($@"[-{Hive}\Gone]", "\"x\"=\"1\"", $@"[{Hive}\Kept]", "\"x\"=\"2\"");

		CollectionAssert.AreEqual(new[] { "Kept" }, sections.Select(static s => s.Name).ToArray());
	}

	[TestMethod]
	public void Only_two_escapes_are_known_in_a_text_and_a_backslash_otherwise_stays()
	{
		IReadOnlyList<ImportSection> sections = Read(
			$@"[{Hive}\A]",
			@"""PublicKeyFile""=""C:\\Users\\me\\key.ppk""",
			@"""Quote""=""say \""hi\""""",
			@"""Odd""=""a\nb\x""",
			@"""Name \""with\"" quotes""=""v""");

		Assert.AreEqual(@"C:\Users\me\key.ppk", sections[0].Get("PublicKeyFile"));
		Assert.AreEqual("say \"hi\"", sections[0].Get("Quote"));
		Assert.AreEqual(@"a\nb\x", sections[0].Get("Odd"));
		Assert.AreEqual("v", sections[0].Get("Name \"with\" quotes"));
	}

	[TestMethod]
	public void Binary_values_are_skipped_even_when_they_go_over_several_lines()
	{
		IReadOnlyList<ImportSection> sections = Read(
			$@"[{Hive}\A]",
			"\"Before\"=\"1\"",
			"\"Ciphers\"=hex(7):41,00,42,00,\\",
			"  43,00,\\",
			"  00,00",
			"\"Raw\"=hex:01,02",
			"\"After\"=\"2\"");

		CollectionAssert.AreEquivalent(new[] { "Before", "After" }, sections[0].Values.Keys.ToArray());
	}

	[TestMethod]
	public void A_line_that_is_not_a_value_changes_nothing_and_the_values_around_it_are_read()
	{
		IReadOnlyList<ImportSection> sections = Read(
			$@"[{Hive}\A]",
			"; a comment",
			"@=\"the default value\"",
			"\"Deleted\"=-",
			"garbage",
			"\"NoValue\"",
			"\"Unclosed=\"x\"",
			"\"Open\"=\"never closed",
			"\"Number\"=dword:zzzz",
			"\"Kept\"=\"yes\"");

		CollectionAssert.AreEqual(new[] { "Kept" }, sections[0].Values.Keys.ToArray());
	}

	[TestMethod]
	public void Numbers_are_hexadecimal_in_either_case_and_the_whole_range_of_a_dword()
	{
		IReadOnlyList<ImportSection> sections = Read($@"[{Hive}\A]", "\"A\"=dword:000000FF", "\"B\"=dword:ffffffff", "\"C\"=DWORD:00000000", "\"D\"=dword:1");

		Assert.AreEqual("255", sections[0].Get("A"));
		Assert.AreEqual("4294967295", sections[0].Get("B"));
		Assert.AreEqual("0", sections[0].Get("C"));
		Assert.AreEqual("1", sections[0].Get("D"));
	}

	[TestMethod]
	public void A_value_that_holds_a_secret_is_not_taken()
	{
		IReadOnlyList<ImportSection> sections = Read($@"[{Hive}\A]", "\"HostName\"=\"h\"", "\"ProxyPassword\"=\"secret\"", "\"PublicKeyPassphrase\"=\"secret\"", "\"Password\"=\"secret\"");

		CollectionAssert.AreEqual(new[] { "HostName" }, sections[0].Values.Keys.ToArray());
	}

	[TestMethod]
	public void Values_before_the_first_key_and_in_keys_that_are_not_sessions_belong_to_no_session()
	{
		IReadOnlyList<ImportSection> sections = RegFileReader.ReadSections(
			"\"Orphan\"=\"1\"\n[HKEY_CURRENT_USER\\Other]\n\"Stray\"=\"2\"\n[" + Hive + "\\A]\n\"Own\"=\"3\"\n",
			Parent);

		Assert.ContainsSingle(sections);
		CollectionAssert.AreEqual(new[] { "Own" }, sections[0].Values.Keys.ToArray());
	}

	[TestMethod]
	public void Line_feeds_alone_and_a_last_line_without_one_are_read_like_the_usual_form()
	{
		IReadOnlyList<ImportSection> sections = RegFileReader.ReadSections($"[{Hive}\\A]\n\"x\"=\"1\"\n[{Hive}\\B]\n\"x\"=\"2\"", Parent);

		Assert.AreEqual("1", sections[0].Get("x"));
		Assert.AreEqual("2", sections[1].Get("x"));
	}

	[TestMethod]
	public void A_key_that_is_in_the_file_twice_is_two_sessions()
	{
		IReadOnlyList<ImportSection> sections = Read($@"[{Hive}\A]", "\"x\"=\"1\"", $@"[{Hive}\A]", "\"x\"=\"2\"");

		Assert.HasCount(2, sections);
	}

	[TestMethod]
	public void Brackets_that_do_not_close_and_empty_names_are_no_sessions()
	{
		IReadOnlyList<ImportSection> sections = Read($@"[{Hive}\A", "\"x\"=\"1\"", "[]", "\"x\"=\"2\"", $@"[{Hive}\]", "\"x\"=\"3\"");

		Assert.IsEmpty(sections);
	}

	[TestMethod]
	public void Only_so_many_sessions_and_values_are_kept()
	{
		string many = string.Concat(Enumerable.Range(0, ImportRules.MaxSections + 10).Select(static i => $"[{Hive}\\S{i}]\n\"x\"=\"1\"\n"));
		string values = $"[{Hive}\\A]\n" + string.Concat(Enumerable.Range(0, ImportRules.MaxValuesPerSection + 10).Select(static i => $"\"v{i}\"=\"1\"\n"));

		Assert.HasCount(ImportRules.MaxSections, RegFileReader.ReadSections(many, Parent));
		Assert.HasCount(ImportRules.MaxValuesPerSection, RegFileReader.ReadSections(values, Parent)[0].Values);
	}

	[TestMethod]
	public void A_line_that_is_no_value_does_not_make_the_next_line_a_continuation()
	{
		IReadOnlyList<ImportSection> sections = Read($@"[{Hive}\A]", "@=\"the default value\"", "\"HostName\"=\"a.example\"", "\"Broken\"=\"no closing quote", "\"Port\"=\"22\"");

		ImportSection section = Assert.ContainsSingle(sections);
		Assert.AreEqual("a.example", section.Get("HostName"), "the line after the default value of the key");
		Assert.IsNull(section.Get("Broken"));
		Assert.AreEqual("22", section.Get("Port"), "the line after a text that does not close");
	}

	[TestMethod]
	public void A_text_that_ends_in_a_backslash_without_a_closing_quote_is_no_value_and_no_failure()
	{
		IReadOnlyList<ImportSection> sections = Read($@"[{Hive}\A]", "\"HostName\"=\"a.example\"", "\"Broken\"=\"ends\\");

		ImportSection section = Assert.ContainsSingle(sections);
		Assert.AreEqual("a.example", section.Get("HostName"));
		Assert.IsNull(section.Get("Broken"));
	}

	[TestMethod]
	public void Missing_arguments_are_refused()
	{
		_ = Assert.Throws<ArgumentNullException>(() => RegFileReader.ReadSections(null!, Parent));
		_ = Assert.Throws<ArgumentNullException>(() => RegFileReader.ReadSections("x", null!));
		_ = Assert.Throws<ArgumentException>(() => RegFileReader.ReadSections("x", string.Empty));
	}
}
