// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;

namespace FilenQ.Terminal.Tests;

/// <summary>
/// What a shell of this computer may be: a short key, a name for the person, a full path and arguments. The rules are about text and give the same answer on every
/// system, so that what was read back from a file of saved tabs cannot become a program that was not offered.
/// </summary>
[TestClass]
public sealed class LocalShellTests
{
	private const string Path = @"C:\Program Files\PowerShell\7\pwsh.exe";

	[TestMethod]
	public void A_shell_keeps_what_it_was_given()
	{
		LocalShell shell = new("pwsh", "PowerShell", Path, ["-NoLogo", "-NoProfile"]);

		Assert.AreEqual("pwsh", shell.Id);
		Assert.AreEqual("PowerShell", shell.Name);
		Assert.AreEqual(Path, shell.Executable);
		CollectionAssert.AreEqual(new[] { "-NoLogo", "-NoProfile" }, shell.Arguments.ToArray());
	}

	[TestMethod]
	public void Without_arguments_a_shell_has_an_empty_list_and_not_an_unset_one()
	{
		LocalShell shell = new("cmd", "Command Prompt", @"C:\Windows\System32\cmd.exe");

		Assert.IsFalse(shell.Arguments.IsDefault);
		Assert.IsTrue(shell.Arguments.IsEmpty);
		Assert.IsFalse(new LocalShell("cmd", "Command Prompt", @"C:\Windows\System32\cmd.exe", default).Arguments.IsDefault);
	}

	[TestMethod]
	[DataRow("a", true, DisplayName = "one character")]
	[DataRow("pwsh", true, DisplayName = "a letter key")]
	[DataRow("Git-Bash_2.7:x", true, DisplayName = "dash, underscore, dot and colon")]
	[DataRow("0", true, DisplayName = "a digit")]
	[DataRow(null, false, DisplayName = "nothing")]
	[DataRow("", false, DisplayName = "empty")]
	[DataRow("a b", false, DisplayName = "a space")]
	[DataRow("ä", false, DisplayName = "a letter that is not ASCII")]
	[DataRow("a/b", false, DisplayName = "a slash")]
	[DataRow("a\\b", false, DisplayName = "a backslash")]
	[DataRow("a\n", false, DisplayName = "a line feed")]
	[DataRow("a;b", false, DisplayName = "a semicolon")]
	[DataRow("a\"b", false, DisplayName = "a quotation mark")]
	public void Only_a_short_key_of_plain_characters_is_an_id(string? id, bool valid)
		=> Assert.AreEqual(valid, LocalShell.IsValidId(id));

	[TestMethod]
	public void An_id_is_at_most_64_characters_long()
	{
		Assert.IsTrue(LocalShell.IsValidId(new string('a', LocalShell.MaxIdChars)));
		Assert.IsFalse(LocalShell.IsValidId(new string('a', LocalShell.MaxIdChars + 1)));
		Assert.AreEqual(64, LocalShell.MaxIdChars);
	}

	[TestMethod]
	public void A_shell_with_an_id_that_is_not_one_is_refused()
	{
		ArgumentException failure = Assert.Throws<ArgumentException>(() => new LocalShell("a b", "Name", Path));

		Assert.AreEqual("id", failure.ParamName);
	}

	[TestMethod]
	[DataRow("", DisplayName = "empty")]
	[DataRow("   ", DisplayName = "blank")]
	[DataRow("a\nb", DisplayName = "a line feed")]
	[DataRow("a\u001Bb", DisplayName = "an escape")]
	[DataRow("a\u202Eb", DisplayName = "a right-to-left override, which makes text read backwards")]
	[DataRow("a\u2066b", DisplayName = "a direction isolate")]
	[DataRow("a\u200Fb", DisplayName = "a right-to-left mark")]
	public void A_name_that_is_blank_or_has_control_or_direction_characters_is_refused(string name)
	{
		ArgumentException failure = Assert.Throws<ArgumentException>(() => new LocalShell("pwsh", name, Path));

		Assert.AreEqual("name", failure.ParamName);
	}

	[TestMethod]
	public void A_name_is_at_most_128_characters_long_and_may_be_text_of_any_language()
	{
		Assert.AreEqual(128, LocalShell.MaxNameChars);
		Assert.AreEqual(128, new LocalShell("pwsh", new string('n', LocalShell.MaxNameChars), Path).Name.Length);
		Assert.AreEqual("Příkazový řádek ✓", new LocalShell("cmd", "Příkazový řádek ✓", Path).Name);

		ArgumentException failure = Assert.Throws<ArgumentException>(() => new LocalShell("pwsh", new string('n', LocalShell.MaxNameChars + 1), Path));

		Assert.AreEqual("name", failure.ParamName);

		failure = Assert.Throws<ArgumentException>(() => new LocalShell("pwsh", null!, Path));

		Assert.AreEqual("name", failure.ParamName);
	}

	[TestMethod]
	[DataRow(@"C:\a", true, DisplayName = "a drive and a name of one character")]
	[DataRow(@"c:/a", true, DisplayName = "a lower-case drive letter and a forward slash")]
	[DataRow(@"Z:\Program Files\x.exe", true, DisplayName = "any drive letter")]
	[DataRow(@"\\server\share", true, DisplayName = "a UNC path")]
	[DataRow(@"\\a\b", true, DisplayName = "the shortest UNC path")]
	[DataRow(null, false, DisplayName = "nothing")]
	[DataRow("", false, DisplayName = "empty")]
	[DataRow(@"C:\", false, DisplayName = "a drive root names no program")]
	[DataRow(@"C:a", false, DisplayName = "a drive and a relative path")]
	[DataRow(@"1:\a", false, DisplayName = "a drive that is not a letter")]
	[DataRow(@"\\ab", false, DisplayName = "a UNC prefix that is too short")]
	[DataRow(@"\\\a\b", false, DisplayName = "three backslashes")]
	[DataRow(@"cmd.exe", false, DisplayName = "a name that depends on the search path")]
	[DataRow(@"System32\cmd.exe", false, DisplayName = "a relative path")]
	[DataRow(@"\Windows\cmd.exe", false, DisplayName = "a path on the current drive")]
	[DataRow("C:\\\"a\"", false, DisplayName = "quotation marks")]
	[DataRow("C:\\a\0b", false, DisplayName = "a NUL")]
	[DataRow("C:\\a\nb", false, DisplayName = "a line feed")]
	[DataRow("C:\\a\u007Fb", false, DisplayName = "a delete character")]
	public void A_program_is_named_by_a_path_that_does_not_depend_on_where_the_process_is(string? path, bool full)
		=> Assert.AreEqual(full, LocalShell.IsFullPath(path));

	[TestMethod]
	public void A_shell_with_a_program_that_is_not_a_full_path_is_refused()
	{
		ArgumentException failure = Assert.Throws<ArgumentException>(() => new LocalShell("pwsh", "PowerShell", "pwsh.exe"));

		Assert.AreEqual("executable", failure.ParamName);

		failure = Assert.Throws<ArgumentException>(() => new LocalShell("pwsh", "PowerShell", null!));

		Assert.AreEqual("executable", failure.ParamName);
	}

	[TestMethod]
	public void An_argument_with_a_NUL_is_refused()
	{
		ArgumentException failure = Assert.Throws<ArgumentException>(() => new LocalShell("pwsh", "PowerShell", Path, ["-NoLogo", "a\0b"]));

		Assert.AreEqual("arguments", failure.ParamName);

		ImmutableArray<string> withNull = [null!];

		failure = Assert.Throws<ArgumentException>(() => new LocalShell("pwsh", "PowerShell", Path, withNull));

		Assert.AreEqual("arguments", failure.ParamName);
	}
}
