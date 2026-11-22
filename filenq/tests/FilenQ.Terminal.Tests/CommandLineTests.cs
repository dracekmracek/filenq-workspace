// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;

namespace FilenQ.Terminal.Tests;

/// <summary>
/// The command line that starts a program: the program is always in quotes, and an argument is quoted exactly as the C runtime splits a line again, so that
/// what a shell receives as one argument is what was given as one (a space, a quotation mark and the backslashes before it are the cases that go wrong).
/// </summary>
[TestClass]
public sealed class CommandLineTests
{
	private const string Program = @"C:\Windows\System32\cmd.exe";

	private static string Build(params string[] arguments)
		=> CommandLine.Build(Program, [.. arguments]);

	[TestMethod]
	public void The_program_is_always_in_quotes_and_alone_when_it_has_no_arguments()
	{
		Assert.AreEqual("\"C:\\Windows\\System32\\cmd.exe\"", CommandLine.Build(Program, default), "no array at all");
		Assert.AreEqual("\"C:\\Windows\\System32\\cmd.exe\"", CommandLine.Build(Program, []), "an empty array");
		Assert.AreEqual("\"C:\\Program Files\\Git\\bin\\bash.exe\"", CommandLine.Build(@"C:\Program Files\Git\bin\bash.exe", []), "a path with a space");
		Assert.AreEqual("\"\\\\server\\share\\tools\\shell.exe\"", CommandLine.Build(@"\\server\share\tools\shell.exe", []), "a UNC path");
	}

	[TestMethod]
	[DataRow("-NoLogo", "-NoLogo", DisplayName = "a plain argument is left alone")]
	[DataRow("--login", "--login", DisplayName = "two dashes")]
	[DataRow("a\\b", "a\\b", DisplayName = "a backslash inside is only a backslash")]
	[DataRow("a\\", "a\\", DisplayName = "a backslash at the end of an argument that needs no quotes is only a backslash")]
	[DataRow("", "\"\"", DisplayName = "an empty argument is a pair of quotes, or it would be lost")]
	[DataRow("a b", "\"a b\"", DisplayName = "a space")]
	[DataRow("a\tb", "\"a\tb\"", DisplayName = "a tab")]
	[DataRow("a\nb", "\"a\nb\"", DisplayName = "a line feed")]
	[DataRow("a\vb", "\"a\vb\"", DisplayName = "a vertical tab")]
	[DataRow("a\"b", "\"a\\\"b\"", DisplayName = "a quotation mark is escaped")]
	[DataRow("\"", "\"\\\"\"", DisplayName = "a quotation mark alone")]
	[DataRow("a\\\"b", "\"a\\\\\\\"b\"", DisplayName = "a backslash before a quotation mark is doubled, and one more escapes the quotation mark")]
	[DataRow("a\\\\\"b", "\"a\\\\\\\\\\\"b\"", DisplayName = "two backslashes before a quotation mark")]
	[DataRow("a b\\", "\"a b\\\\\"", DisplayName = "a backslash before the closing quotation mark is doubled")]
	[DataRow("a b\\\\", "\"a b\\\\\\\\\"", DisplayName = "two backslashes before the closing quotation mark")]
	[DataRow("a b\\c", "\"a b\\c\"", DisplayName = "a backslash inside quotes is only a backslash")]
	[DataRow("\\\\server\\share dir\\", "\"\\\\server\\share dir\\\\\"", DisplayName = "a UNC path with a space and a trailing backslash")]
	[DataRow("ř ✓ 😀", "\"ř ✓ 😀\"", DisplayName = "text that is not ASCII is carried as it is")]
	public void An_argument_is_quoted_as_the_C_runtime_reads_it_again(string argument, string quoted)
		=> Assert.AreEqual($"\"{Program}\" {quoted}", Build(argument));

	[TestMethod]
	public void Arguments_are_separated_by_one_space_and_keep_their_order()
		=> Assert.AreEqual($"\"{Program}\" --login -i \"two words\" \"\" last", Build("--login", "-i", "two words", string.Empty, "last"));

	[TestMethod]
	public void A_program_that_is_not_a_full_path_is_refused()
	{
		foreach (string program in new[] { string.Empty, "cmd.exe", @"System32\cmd.exe", @"..\cmd.exe", @"C:cmd.exe", "C:\\\"cmd.exe", "C:\\a\0b.exe", "C:\\a\nb.exe" })
		{
			ArgumentException failure = Assert.Throws<ArgumentException>(() => CommandLine.Build(program, []), $"'{program}'");

			Assert.AreEqual("executable", failure.ParamName);
		}
	}

	[TestMethod]
	public void An_argument_with_a_NUL_is_refused_and_so_is_a_missing_one()
	{
		ArgumentException nul = Assert.Throws<ArgumentException>(() => Build("a\0b"));

		Assert.AreEqual("arguments", nul.ParamName);

		ImmutableArray<string> withNull = [null!];

		_ = Assert.Throws<ArgumentNullException>(() => CommandLine.Build(Program, withNull));
	}

	[TestMethod]
	public void The_limit_is_the_one_that_CreateProcess_documents()
	{
		// 32,767 characters with the terminating NUL (the documentation of CreateProcess, parameter lpCommandLine).
		Assert.AreEqual(32_766, CommandLine.MaxChars);
	}

	[TestMethod]
	public void A_line_that_is_longer_than_windows_allows_is_refused_and_one_that_just_fits_is_not()
	{
		// The program in quotes, a space, and the argument.
		int fitting = CommandLine.MaxChars - (Program.Length + 3);
		string line = Build(new string('x', fitting));

		Assert.AreEqual(CommandLine.MaxChars, line.Length, "the longest line there is");

		ArgumentException failure = Assert.Throws<ArgumentException>(() => Build(new string('x', fitting + 1)));

		Assert.AreEqual("arguments", failure.ParamName);
	}
}
