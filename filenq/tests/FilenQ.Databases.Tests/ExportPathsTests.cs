// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Databases.Export;

namespace FilenQ.Databases.Tests;

/// <summary>What a person enters as the file of an export becomes a path, and the file is offered under a name that Windows accepts.</summary>
[TestClass]
public sealed class ExportPathsTests
{
	[TestMethod]
	[DataRow(null, "")]
	[DataRow("", "")]
	[DataRow("   ", "")]
	[DataRow("\"\"", "")]
	[DataRow("\"   \"", "")]
	[DataRow("\"", "\".csv")]
	[DataRow("\"C:\\x\\a.csv", "\"C:\\x\\a.csv")]
	[DataRow("C:\\x\\a.csv\"", "C:\\x\\a.csv\"")]
	[DataRow("C:\\x\\a.csv", "C:\\x\\a.csv")]
	[DataRow("  C:\\x\\a.csv  ", "C:\\x\\a.csv")]
	[DataRow("\t C:\\x\\a.csv \r\n", "C:\\x\\a.csv")]
	[DataRow("\"C:\\x\\a.csv\"", "C:\\x\\a.csv")]
	[DataRow("  \"C:\\x\\a.csv\"  ", "C:\\x\\a.csv")]
	[DataRow("\"  C:\\x\\a.csv  \"", "C:\\x\\a.csv")]
	[DataRow("C:\\x\\a.txt", "C:\\x\\a.txt")]
	[DataRow("C:\\x\\a.b.c", "C:\\x\\a.b.c")]
	[DataRow("C:\\x\\report.2024", "C:\\x\\report.2024")]
	[DataRow("C:\\x\\.csv", "C:\\x\\.csv")]
	[DataRow("C:\\x\\a", "C:\\x\\a.csv")]
	[DataRow("C:\\x\\a.", "C:\\x\\a.csv")]
	[DataRow("C:\\x\\a...", "C:\\x\\a.csv")]
	[DataRow("C:\\x\\a. . ", "C:\\x\\a.csv")]
	[DataRow("C:\\x.y\\a", "C:\\x.y\\a.csv")]
	[DataRow("C:\\x.csv\\a", "C:\\x.csv\\a.csv")]
	[DataRow("C:/x/a", "C:/x/a.csv")]
	[DataRow("/tmp/a", "/tmp/a.csv")]
	[DataRow("/home/me/data.v2/report", "/home/me/data.v2/report.csv")]
	[DataRow("C:/x.y/a", "C:/x.y/a.csv")]
	[DataRow("\\\\server\\share\\a", "\\\\server\\share\\a.csv")]
	[DataRow("a", "a.csv")]
	[DataRow("C:\\x\\", "C:\\x\\")]
	[DataRow("C:/x/", "C:/x/")]
	[DataRow("C:\\x\\..", "C:\\x\\..")]
	[DataRow("C:\\x\\...", "C:\\x\\...")]
	[DataRow("C:\\x\\. ", "C:\\x\\.")]
	public void What_is_entered_becomes_a_path_that_has_an_extension_unless_it_is_a_folder(string? entered, string expected)
		=> Assert.AreEqual(expected, ExportPaths.Clean(entered));

	[TestMethod]
	[DataRow("public", "orders", "orders.csv")]
	[DataRow("sales", "orders", "sales.orders.csv")]
	[DataRow(null, "orders", "orders.csv")]
	[DataRow("", "orders", "orders.csv")]
	[DataRow("Public", "orders", "Public.orders.csv")]
	[DataRow("public", "Orders 2024", "Orders 2024.csv")]
	[DataRow("public", "Příliš žluťoučký", "Příliš žluťoučký.csv")]
	[DataRow("s", "a/b:c*d?e\"f<g>h|i\\j", "s.a_b_c_d_e_f_g_h_i_j.csv")]
	[DataRow("s", "a\tb\nc\0d\u001fe", "s.a_b_c_d_e.csv")]
	[DataRow("public", "name. . ", "name.csv")]
	[DataRow("public", "  name  ", "name.csv")]
	[DataRow("public", "", "export.csv")]
	[DataRow("public", "   ", "export.csv")]
	[DataRow("public", "...", "export.csv")]
	[DataRow("public", null, "export.csv")]
	[DataRow(null, null, "export.csv")]
	public void A_table_is_offered_under_the_name_it_has_with_what_a_file_may_not_have_taken_out(string? schema, string? relation, string expected)
		=> Assert.AreEqual(expected, ExportPaths.SuggestFileName(schema, relation));

	[TestMethod]
	[DataRow("public", "con", "_con.csv")]
	[DataRow("public", "CON", "_CON.csv")]
	[DataRow("public", "Prn", "_Prn.csv")]
	[DataRow("public", "aux", "_aux.csv")]
	[DataRow("public", "nul", "_nul.csv")]
	[DataRow("public", "com1", "_com1.csv")]
	[DataRow("public", "COM9", "_COM9.csv")]
	[DataRow("public", "lpt1", "_lpt1.csv")]
	[DataRow("public", "LPT9", "_LPT9.csv")]
	[DataRow("public", "con ", "_con.csv")]
	[DataRow("public", "con .txt", "_con .txt.csv")]
	[DataRow("public", "NUL  .tar.gz", "_NUL  .tar.gz.csv")]
	[DataRow("con", "orders", "_con.orders.csv")]
	[DataRow("public", "com0", "com0.csv")]
	[DataRow("public", "com10", "com10.csv")]
	[DataRow("public", "console", "console.csv")]
	[DataRow("public", "nullable", "nullable.csv")]
	[DataRow("public", "my_con", "my_con.csv")]
	[DataRow("public", "lpt", "lpt.csv")]
	public void A_name_that_windows_keeps_for_a_device_gets_an_underscore_before_it(string schema, string relation, string expected)
		=> Assert.AreEqual(expected, ExportPaths.SuggestFileName(schema, relation));

	[TestMethod]
	public void A_name_that_is_too_long_is_cut_and_the_extension_is_kept()
	{
		string name = ExportPaths.SuggestFileName("public", new string('a', 300));

		Assert.AreEqual(124, name.Length, "120 characters of the name, and the extension");
		Assert.AreEqual(ExportPaths.MaxSuggestedNameLength + ".csv".Length, name.Length);
		Assert.AreEqual(new string('a', ExportPaths.MaxSuggestedNameLength) + ".csv", name);
		Assert.AreEqual(new string('a', 5) + ".csv", ExportPaths.SuggestFileName("public", new string('a', 5)));
		Assert.AreEqual(new string('a', ExportPaths.MaxSuggestedNameLength) + ".csv", ExportPaths.SuggestFileName("public", new string('a', ExportPaths.MaxSuggestedNameLength)));
	}

	[TestMethod]
	public void A_cut_does_not_leave_half_of_a_character_that_is_written_as_two()
	{
		string whole = new string('a', ExportPaths.MaxSuggestedNameLength - 1) + "\U0001F600";
		string name = ExportPaths.SuggestFileName("public", whole + "tail");

		Assert.AreEqual(new string('a', ExportPaths.MaxSuggestedNameLength - 1) + ".csv", name, "the character that does not fit is left out whole");
		Assert.IsFalse(char.IsSurrogate(name[^5]));

		string fits = new string('a', ExportPaths.MaxSuggestedNameLength - 2) + "\U0001F600";

		Assert.AreEqual(fits + ".csv", ExportPaths.SuggestFileName("public", fits + "tail"), "a character that fits is kept");
	}

	[TestMethod]
	public void A_name_that_a_schema_makes_longer_is_cut_as_well()
	{
		string name = ExportPaths.SuggestFileName(new string('s', 100), new string('t', 100));

		Assert.AreEqual(ExportPaths.MaxSuggestedNameLength + ".csv".Length, name.Length);
		Assert.StartsWith(new string('s', 100) + ".", name, StringComparison.Ordinal);
	}

	[TestMethod]
	public void The_name_for_the_result_of_a_statement_is_a_fixed_one_that_needs_no_cleaning()
	{
		Assert.AreEqual("query-result.csv", ExportPaths.StatementFileName);
		Assert.AreEqual(ExportPaths.StatementFileName, ExportPaths.Clean(ExportPaths.StatementFileName));
		Assert.EndsWith(ExportPaths.DefaultExtension, ExportPaths.StatementFileName, StringComparison.Ordinal);
	}

	[TestMethod]
	public void Every_name_that_is_offered_is_one_that_stays_as_it_is_when_it_is_cleaned()
	{
		foreach (string relation in new[] { "orders", "a/b", "con", "...", " x ", "Příliš", new string('z', 400) })
		{
			string name = ExportPaths.SuggestFileName("public", relation);

			Assert.AreEqual(name, ExportPaths.Clean(name), $"the name offered for '{relation}' is changed by cleaning");
			Assert.IsEmpty(name.Where(static character => character < ' ' || "\\/:*?\"<>|".Contains(character, StringComparison.Ordinal)));
		}
	}
}
