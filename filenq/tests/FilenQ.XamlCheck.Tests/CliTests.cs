// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.TestSupport;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static FilenQ.XamlCheck.Tests.XamlTestSupport;

namespace FilenQ.XamlCheck.Tests;

/// <summary>The command line: how it is read, what the lists of files hold, and what the program prints and returns.</summary>
[TestClass]
public sealed class CliTests
{
	private static CliArguments Parsed(params string[] args)
	{
		CliArguments? arguments = CliArguments.Parse(args, out string? problem);

		Assert.IsNotNull(arguments, problem);

		return arguments;
	}

	private static string Refused(params string[] args)
	{
		Assert.IsNull(CliArguments.Parse(args, out string? problem));
		Assert.IsFalse(string.IsNullOrWhiteSpace(problem));

		return problem;
	}

	/// <summary>Writes the lists that the program reads: the assemblies of the runtime, and the C# of the stand-in for WinUI and of the code behind. Returns the first arguments of a command line.</summary>
	private static string[] Prepare(TempDirectory directory)
	{
		File.WriteAllLines(directory.Combine("references.txt"), ReferencePaths);
		File.WriteAllText(directory.Combine("winui.cs"), MiniWinUi.Source);
		File.WriteAllText(directory.Combine("code.cs"), CodeBehind);
		File.WriteAllLines(directory.Combine("sources.txt"), [directory.Combine("winui.cs"), directory.Combine("code.cs")]);

		return ["--references", directory.Combine("references.txt"), "--sources", directory.Combine("sources.txt")];
	}

	private static (int Code, string Output, string Error) Run(IEnumerable<string> args)
	{
		using StringWriter output = new();
		using StringWriter error = new();
		int code = Program.Run([.. args], output, error);

		return (code, output.ToString().ReplaceLineEndings("\n"), error.ToString().ReplaceLineEndings("\n"));
	}

	[TestMethod]
	public void The_options_and_the_inputs_are_read_in_any_order()
	{
		CliArguments arguments = Parsed("one.xaml", "--sources", "s.txt", "--root", "r", "two", "--references", "r.txt");

		Assert.AreEqual("r.txt", arguments.References);
		Assert.AreEqual("s.txt", arguments.Sources);
		Assert.AreEqual("r", arguments.Root);
		CollectionAssert.AreEqual(new[] { "one.xaml", "two" }, arguments.Inputs.ToArray());
	}

	[TestMethod]
	public void Without_a_root_the_paths_are_left_as_they_are()
		=> Assert.IsNull(Parsed("--references", "r.txt", "--sources", "s.txt", "a.xaml").Root);

	[TestMethod]
	public void The_last_value_of_an_option_that_is_given_twice_is_the_one_that_counts()
		=> Assert.AreEqual("second.txt", Parsed("--references", "first.txt", "--references", "second.txt", "--sources", "s.txt", "a.xaml").References);

	[TestMethod]
	public void An_option_at_the_end_of_the_line_without_its_value_is_refused_with_its_name()
	{
		Assert.Contains("--root", Refused("--references", "r.txt", "--sources", "s.txt", "a.xaml", "--root"));
		Assert.Contains("--references", Refused("--references"));
		Assert.Contains("--sources", Refused("--references", "r.txt", "--sources"));
	}

	[TestMethod]
	public void An_option_that_does_not_exist_is_refused_with_its_name()
		=> Assert.Contains("--bogus", Refused("--references", "r.txt", "--sources", "s.txt", "--bogus", "a.xaml"));

	[TestMethod]
	public void Both_lists_are_needed()
	{
		Assert.Contains("--references and --sources", Refused("--sources", "s.txt", "a.xaml"));
		Assert.Contains("--references and --sources", Refused("--references", "r.txt", "a.xaml"));
	}

	[TestMethod]
	public void At_least_one_input_is_needed()
		=> Assert.Contains("at least one", Refused("--references", "r.txt", "--sources", "s.txt"));

	[TestMethod]
	public void A_single_dash_is_an_input_and_not_an_option()
		=> CollectionAssert.AreEqual(new[] { "-" }, Parsed("--references", "r.txt", "--sources", "s.txt", "-").Inputs.ToArray());

	[TestMethod]
	public void A_list_has_one_path_on_a_line_and_leaves_out_blank_lines_and_comments()
	{
		using TempDirectory directory = new("filenq-xamlcheck");
		File.WriteAllText(directory.Combine("list.txt"), "# the assemblies\n\n  /a/one.dll  \n   \n#/a/commented.dll\n/a/two.dll\r\n");

		CollectionAssert.AreEqual(new[] { "/a/one.dll", "/a/two.dll" }, CompilationLoader.ReadList(directory.Combine("list.txt")).ToArray());
	}

	[TestMethod]
	public void The_compilation_holds_the_types_of_the_sources_and_of_the_references()
	{
		using TempDirectory directory = new("filenq-xamlcheck");
		string[] arguments = Prepare(directory);

		CSharpCompilation compilation = CompilationLoader.Load(CompilationLoader.ReadList(arguments[1]), CompilationLoader.ReadList(arguments[3]));

		Assert.IsNotNull(compilation.GetTypeByMetadataName("Microsoft.UI.Xaml.Controls.Button"));
		Assert.IsNotNull(compilation.GetTypeByMetadataName("App.MyPage"));
		Assert.IsNotNull(compilation.GetTypeByMetadataName("System.String"));
	}

	[TestMethod]
	public void A_type_that_a_source_declares_outside_any_namespace_is_a_type_of_the_compilation()
	{
		using TempDirectory directory = new("filenq-xamlcheck");
		string[] arguments = Prepare(directory);

		CSharpCompilation compilation = CompilationLoader.Load(CompilationLoader.ReadList(arguments[1]), CompilationLoader.ReadList(arguments[3]));

		Assert.IsNotNull(compilation.GetTypeByMetadataName("GlobalThing"));
	}

	[TestMethod]
	public void The_sources_are_read_as_the_newest_C_sharp_and_as_the_files_of_a_program_and_not_as_scripts()
	{
		using TempDirectory directory = new("filenq-xamlcheck");
		File.WriteAllText(directory.Combine("newest.cs"), "namespace Newest;\npublic record Pair(int A, int B);\npublic class Holder(int size) { public int Size => size; }\n");

		CSharpCompilation compilation = CompilationLoader.Load(ReferencePaths, [directory.Combine("newest.cs")]);
		CSharpParseOptions options = (CSharpParseOptions)compilation.SyntaxTrees.Single().Options;

		Assert.AreEqual(LanguageVersion.Preview, options.LanguageVersion);
		Assert.AreEqual(SourceCodeKind.Regular, options.Kind);
		Assert.IsNotNull(compilation.GetTypeByMetadataName("Newest.Pair"));
		Assert.IsNotNull(compilation.GetTypeByMetadataName("Newest.Holder"));
	}

	[TestMethod]
	public void Pages_without_findings_end_with_0_and_the_number_of_files_that_were_read()
	{
		using TempDirectory directory = new("filenq-xamlcheck");
		string[] arguments = Prepare(directory);
		File.WriteAllText(directory.Combine("One.xaml"), Page("<Grid/>"));
		Directory.CreateDirectory(directory.Combine("sub"));
		File.WriteAllText(directory.Combine("sub/Two.xaml"), Page("<Button/>"));

		(int code, string output, string error) = Run([.. arguments, directory.Path]);

		Assert.AreEqual(0, code);
		Assert.StartsWith("FilenQ XAML symbol check: 2 file(s), 0 finding(s).", output);
		Assert.AreEqual(string.Empty, error);
	}

	[TestMethod]
	public void A_page_with_a_finding_ends_with_1_and_the_finding_is_written_as_a_diagnostic_with_a_path_below_the_root()
	{
		using TempDirectory directory = new("filenq-xamlcheck");
		string[] arguments = Prepare(directory);
		Directory.CreateDirectory(directory.Combine("sub"));
		File.WriteAllText(directory.Combine("sub/Bad.xaml"), Page("<Gird/>"));

		(int code, string output, string error) = Run([.. arguments, "--root", directory.Path, directory.Path]);

		string[] lines = output.TrimEnd().Split('\n');

		Assert.AreEqual(1, code);
		Assert.AreEqual(2, lines.Length);
		Assert.StartsWith("sub/Bad.xaml(8,2): error XS001: 'Gird' is not a type", lines[0]);
		Assert.StartsWith("FilenQ XAML symbol check: 1 file(s), 1 finding(s).", lines[1]);
		Assert.AreEqual(string.Empty, error);
	}

	[TestMethod]
	public void Without_a_root_the_paths_are_written_as_they_were_given()
	{
		using TempDirectory directory = new("filenq-xamlcheck");
		string[] arguments = Prepare(directory);
		string file = directory.Combine("Bad.xaml");
		File.WriteAllText(file, Page("<Gird/>"));

		(int code, string output, _) = Run([.. arguments, file]);

		Assert.AreEqual(1, code);
		Assert.StartsWith(file + "(8,2): error XS001:", output);
	}

	[TestMethod]
	public void Files_are_read_in_the_order_of_their_paths_and_a_file_that_is_named_twice_is_read_once()
	{
		using TempDirectory directory = new("filenq-xamlcheck");
		string[] arguments = Prepare(directory);
		Directory.CreateDirectory(directory.Combine("sub"));
		File.WriteAllText(directory.Combine("b.xaml"), Page("<Gird/>"));
		File.WriteAllText(directory.Combine("a.xaml"), Page("<Gird/>"));
		File.WriteAllText(directory.Combine("sub/c.xaml"), Page("<Gird/>"));

		(int code, string output, _) = Run([.. arguments, "--root", directory.Path, directory.Combine("b.xaml"), directory.Path]);

		string[] lines = output.TrimEnd().Split('\n');

		Assert.AreEqual(1, code);
		Assert.AreEqual(4, lines.Length);
		Assert.StartsWith("a.xaml(", lines[0]);
		Assert.StartsWith("b.xaml(", lines[1]);
		Assert.StartsWith("sub/c.xaml(", lines[2]);
		Assert.StartsWith("FilenQ XAML symbol check: 3 file(s), 3 finding(s).", lines[3]);
	}

	[TestMethod]
	public void A_page_that_is_not_xml_is_a_finding_and_the_other_pages_are_still_read()
	{
		using TempDirectory directory = new("filenq-xamlcheck");
		string[] arguments = Prepare(directory);
		File.WriteAllText(directory.Combine("a.xaml"), "<Page");
		File.WriteAllText(directory.Combine("b.xaml"), Page("<Gird/>"));

		(int code, string output, _) = Run([.. arguments, "--root", directory.Path, directory.Path]);

		Assert.AreEqual(1, code);
		Assert.Contains("a.xaml(", output);
		Assert.Contains("error XS000:", output);
		Assert.Contains("error XS001:", output);
		Assert.Contains("2 file(s), 2 finding(s)", output);
	}

	[TestMethod]
	public void An_input_that_is_neither_a_file_nor_a_folder_ends_with_2_and_is_named()
	{
		using TempDirectory directory = new("filenq-xamlcheck");
		string[] arguments = Prepare(directory);

		(int code, string output, string error) = Run([.. arguments, directory.Combine("Nothing.xaml")]);

		Assert.AreEqual(2, code);
		Assert.AreEqual(string.Empty, output);
		Assert.Contains("Nothing.xaml", error);
	}

	[TestMethod]
	public void A_list_that_cannot_be_read_ends_with_2()
	{
		using TempDirectory directory = new("filenq-xamlcheck");
		string[] arguments = Prepare(directory);
		File.WriteAllText(directory.Combine("A.xaml"), Page("<Grid/>"));
		File.Delete(directory.Combine("sources.txt"));

		(int code, _, string error) = Run([.. arguments, directory.Combine("A.xaml")]);

		Assert.AreEqual(2, code);
		Assert.Contains("could not be read", error);
	}

	[TestMethod]
	public void A_wrong_command_line_ends_with_2_and_the_usage_is_written_to_the_error_output()
	{
		(int code, string output, string error) = Run(["--references"]);

		Assert.AreEqual(2, code);
		Assert.AreEqual(string.Empty, output);
		Assert.Contains("--references needs a value.", error);
		Assert.Contains(CliArguments.Usage, error);
	}

	[TestMethod]
	public void A_folder_without_any_page_is_a_run_over_no_file_that_ends_with_0()
	{
		using TempDirectory directory = new("filenq-xamlcheck");
		string[] arguments = Prepare(directory);
		Directory.CreateDirectory(directory.Combine("empty"));

		(int code, string output, _) = Run([.. arguments, directory.Combine("empty")]);

		Assert.AreEqual(0, code);
		Assert.StartsWith("FilenQ XAML symbol check: 0 file(s), 0 finding(s).", output);
	}

	[TestMethod]
	public void The_summary_says_what_the_check_is_not()
	{
		using TempDirectory directory = new("filenq-xamlcheck");
		string[] arguments = Prepare(directory);
		File.WriteAllText(directory.Combine("A.xaml"), Page("<Grid/>"));

		(_, string output, _) = Run([.. arguments, directory.Combine("A.xaml")]);

		Assert.Contains("it is not the XAML compiler", output);
	}

	[TestMethod]
	public void The_usage_line_names_the_program_and_its_options()
	{
		(_, _, string error) = Run(["--references"]);

		Assert.Contains("usage: FilenQ.XamlCheck --references <file> --sources <file> [--root <folder>]", error);
	}

	[TestMethod]
	public void A_root_that_is_empty_ends_with_2_and_says_that_the_input_could_not_be_read()
	{
		using TempDirectory directory = new("filenq-xamlcheck");
		string[] arguments = Prepare(directory);
		File.WriteAllText(directory.Combine("A.xaml"), Page("<Gird/>"));

		(int code, string output, string error) = Run([.. arguments, "--root", string.Empty, directory.Combine("A.xaml")]);

		Assert.AreEqual(2, code);
		Assert.AreEqual(string.Empty, output);
		Assert.Contains("could not be read", error);
	}

	[TestMethod]
	public void A_list_that_is_a_folder_ends_with_2_and_says_that_the_input_could_not_be_read()
	{
		using TempDirectory directory = new("filenq-xamlcheck");
		string[] arguments = Prepare(directory);
		File.WriteAllText(directory.Combine("A.xaml"), Page("<Grid/>"));
		arguments[1] = directory.Path;

		(int code, _, string error) = Run([.. arguments, directory.Combine("A.xaml")]);

		Assert.AreEqual(2, code);
		Assert.Contains("could not be read", error);
	}

	[TestMethod]
	public void A_backslash_in_the_name_of_a_file_is_written_as_a_slash_in_its_path()
	{
		// On Windows the backslash separates a folder from a file; elsewhere it is a character of the name. The path is written the same way.
		using TempDirectory directory = new("filenq-xamlcheck");
		string[] arguments = Prepare(directory);
		Directory.CreateDirectory(directory.Combine("sub"));
		File.WriteAllText(directory.Combine("sub\\Bad.xaml"), Page("<Gird/>"));

		(int code, string output, _) = Run([.. arguments, "--root", directory.Path, directory.Path]);

		Assert.AreEqual(1, code);
		Assert.StartsWith("sub/Bad.xaml(8,2): error XS001:", output);
	}
}
