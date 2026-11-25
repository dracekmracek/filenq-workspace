// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles.Import;

namespace FilenQ.Profiles.Tests;

[TestClass]
public sealed class ImportRulesTests
{
	[TestMethod]
	[DataRow("plain", "plain")]
	[DataRow("", "")]
	[DataRow("My%20Server", "My Server")]
	[DataRow("a%2Fb%5Cc", "a/b\\c")]
	[DataRow("caf%C3%A9", "caf\u00E9")]
	[DataRow("%E6%97%A5%E6%9C%AC", "\u65E5\u672C")]
	[DataRow("%41%42", "AB")]
	[DataRow("%2f", "/")]
	[DataRow("100%", "100%")]
	[DataRow("50%2", "50%2")]
	[DataRow("%zz", "%zz")]
	[DataRow("%%41", "%A")]
	[DataRow("%2541", "%41")]
	[DataRow("p\u00E1r%20\u00E9", "p\u00E1r \u00E9")]
	[DataRow("\uD83D\uDE00%21", "\uD83D\uDE00!")]
	[DataRow("%FF", "\uFFFD")]
	public void Percent_coding_is_undone_the_way_PuTTY_and_WinSCP_write_it(string text, string expected)
		=> Assert.AreEqual(expected, ImportRules.PercentDecode(text));

	/// <summary>Not a data row: a text with a lone surrogate does not survive the way that a test run passes the arguments of a row.</summary>
	[TestMethod]
	public void A_high_surrogate_at_the_end_of_a_coded_text_is_replaced_and_is_no_failure()
		=> Assert.AreEqual("a \uFFFD", ImportRules.PercentDecode("a%20" + (char)0xD83D));

	[TestMethod]
	[DataRow(@"C:\Users\me\key.ppk", true)]
	[DataRow("c:/Users/me/key.ppk", true)]
	[DataRow(@"Z:\", true)]
	[DataRow(@"\\server\share\key.ppk", true)]
	[DataRow("/home/me/.ssh/id_ed25519", true)]
	[DataRow("/", true)]
	[DataRow("key.ppk", false)]
	[DataRow(@"keys\key.ppk", false)]
	[DataRow(@"..\key.ppk", false)]
	[DataRow("C:key.ppk", false)]
	[DataRow("C:", false)]
	[DataRow("1:\\key", false)]
	[DataRow("~/key", false)]
	[DataRow("%USERPROFILE%\\key.ppk", false)]
	[DataRow("", false)]
	public void A_path_is_full_when_it_starts_at_a_drive_a_network_share_or_the_root(string path, bool expected)
		=> Assert.AreEqual(expected, ImportRules.IsAbsolutePath(path));

	[TestMethod]
	[DataRow("22", true, 22)]
	[DataRow("1", true, 1)]
	[DataRow("65535", true, 65535)]
	[DataRow("0", false, 0)]
	[DataRow("65536", false, 0)]
	[DataRow("-1", false, 0)]
	[DataRow("+22", false, 0)]
	[DataRow(" 22", false, 0)]
	[DataRow("2 2", false, 0)]
	[DataRow("abc", false, 0)]
	[DataRow("", false, 0)]
	[DataRow(null, false, 0)]
	public void A_port_is_a_number_from_one_to_65535(string? text, bool valid, int expected)
	{
		Assert.AreEqual(valid, ImportRules.TryPort(text, out int port));
		Assert.AreEqual(expected, port);
	}

	[TestMethod]
	[DataRow("Password", true)]
	[DataRow("ProxyPassword", true)]
	[DataRow("TunnelPasswordPlain", true)]
	[DataRow("PASSWORD", true)]
	[DataRow("PublicKeyPassphrase", true)]
	[DataRow("passphrase", true)]
	[DataRow("HostName", false)]
	[DataRow("PublicKeyFile", false)]
	[DataRow("ProxyUsername", false)]
	[DataRow("UserName", false)]
	public void A_setting_that_holds_a_secret_is_told_by_its_name(string name, bool secret)
		=> Assert.AreEqual(secret, ImportRules.IsSecretSetting(name));

	[TestMethod]
	public void Text_is_made_fit_to_show_by_replacing_control_characters_and_cutting_it()
	{
		Assert.AreEqual("plain text", ImportRules.Display("plain text"));
		Assert.AreEqual("a?b?c", ImportRules.Display("a\nb\tc"));
		Assert.AreEqual("a?b", ImportRules.Display("a\0b"));
		Assert.AreEqual(new string('x', 100), ImportRules.Display(new string('x', 100)), "exactly the longest is not cut");
		Assert.AreEqual(new string('x', 100) + "\u2026", ImportRules.Display(new string('x', 101)));
		Assert.AreEqual("abc\u2026", ImportRules.Display("abcdef", 3));
		Assert.AreEqual(string.Empty, ImportRules.Display(string.Empty));
	}

	[TestMethod]
	public void A_value_of_a_section_is_text_or_a_whole_number_and_nothing_else()
	{
		ImportSection section = new("s", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Port"] = "2222", ["Name"] = "x", ["Neg"] = "-1", ["Plus"] = "+5", ["Big"] = "99999999999", ["Space"] = " 7" });

		Assert.AreEqual("x", section.Get("name"), "names of settings are not case sensitive");
		Assert.IsNull(section.Get("missing"));
		Assert.AreEqual(2222, section.GetInt("PORT"));
		Assert.AreEqual(-1, section.GetInt("Neg"));
		Assert.AreEqual(5, section.GetInt("Plus"));
		Assert.IsNull(section.GetInt("Name"));
		Assert.IsNull(section.GetInt("Big"));
		Assert.IsNull(section.GetInt("missing"));
		Assert.IsNull(section.GetInt("Space"));
	}
}
