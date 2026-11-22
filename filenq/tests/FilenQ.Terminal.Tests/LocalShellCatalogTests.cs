// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;

namespace FilenQ.Terminal.Tests;

/// <summary>
/// Which shells a terminal on this computer offers: only fixed places below the folders that Windows names, only what exists, in a fixed order, and nothing that the
/// environment could use to put another program in their place (<c>PATH</c>, <c>ComSpec</c>, a relative or shared folder).
/// </summary>
[TestClass]
public sealed class LocalShellCatalogTests
{
	private sealed class FakeProbe(Dictionary<string, string> environment, params string[] files) : ILocalShellProbe
	{
		private readonly HashSet<string> _files = new(files, StringComparer.OrdinalIgnoreCase);

		public List<string> Asked { get; } = [];

		public string? GetEnvironmentVariable(string name)
		{
			Asked.Add(name);

			return environment.GetValueOrDefault(name);
		}

		public bool FileExists(string path)
			=> _files.Contains(path);
	}

	private static Dictionary<string, string> Windows()
		=> new()
		{
			["ProgramFiles"] = @"C:\Program Files",
			["SystemRoot"] = @"C:\Windows",
			["LOCALAPPDATA"] = @"C:\Users\Someone\AppData\Local",
			["ComSpec"] = @"C:\Evil\cmd.exe",
			["PATH"] = @"C:\Evil;C:\Windows",
		};

	private const string Pwsh = @"C:\Program Files\PowerShell\7\pwsh.exe";
	private const string PwshAlias = @"C:\Users\Someone\AppData\Local\Microsoft\WindowsApps\pwsh.exe";
	private const string WindowsPowerShell = @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe";
	private const string Cmd = @"C:\Windows\System32\cmd.exe";
	private const string Wsl = @"C:\Windows\System32\wsl.exe";
	private const string GitBash = @"C:\Program Files\Git\bin\bash.exe";
	private const string GitBashUser = @"C:\Users\Someone\AppData\Local\Programs\Git\bin\bash.exe";

	[TestMethod]
	public void Nothing_is_offered_on_a_computer_that_has_none_of_them()
		=> Assert.IsTrue(LocalShellCatalog.Discover(new FakeProbe(Windows())).IsEmpty);

	[TestMethod]
	public void Every_shell_that_is_there_is_offered_best_first_with_the_arguments_that_start_it_for_a_person()
	{
		ImmutableArray<LocalShell> found = LocalShellCatalog.Discover(new FakeProbe(Windows(), Pwsh, WindowsPowerShell, Cmd, Wsl, GitBash));

		CollectionAssert.AreEqual(new[] { "pwsh", "powershell", "cmd", "wsl", "gitbash" }, found.Select(static shell => shell.Id).ToArray());
		CollectionAssert.AreEqual(new[] { "PowerShell", "Windows PowerShell", "Command Prompt", "WSL", "Git Bash" }, found.Select(static shell => shell.Name).ToArray());
		CollectionAssert.AreEqual(new[] { Pwsh, WindowsPowerShell, Cmd, Wsl, GitBash }, found.Select(static shell => shell.Executable).ToArray());
		CollectionAssert.AreEqual(new[] { "-NoLogo" }, found[0].Arguments.ToArray());
		CollectionAssert.AreEqual(new[] { "-NoLogo" }, found[1].Arguments.ToArray());
		Assert.IsTrue(found[2].Arguments.IsEmpty);
		Assert.IsTrue(found[3].Arguments.IsEmpty);
		CollectionAssert.AreEqual(new[] { "--login", "-i" }, found[4].Arguments.ToArray());
	}

	[TestMethod]
	public void The_keys_are_the_documented_ones()
	{
		Assert.AreEqual("pwsh", LocalShellCatalog.PowerShellId);
		Assert.AreEqual("powershell", LocalShellCatalog.WindowsPowerShellId);
		Assert.AreEqual("cmd", LocalShellCatalog.CommandPromptId);
		Assert.AreEqual("wsl", LocalShellCatalog.WslId);
		Assert.AreEqual("gitbash", LocalShellCatalog.GitBashId);
	}

	[TestMethod]
	public void A_shell_that_is_missing_is_left_out_and_the_others_keep_their_order()
	{
		ImmutableArray<LocalShell> found = LocalShellCatalog.Discover(new FakeProbe(Windows(), Cmd, GitBash));

		CollectionAssert.AreEqual(new[] { "cmd", "gitbash" }, found.Select(static shell => shell.Id).ToArray());
	}

	[TestMethod]
	public void PowerShell_7_is_taken_from_its_folder_before_the_alias_of_the_store_and_the_alias_when_it_is_the_only_one()
	{
		Assert.AreEqual(Pwsh, LocalShellCatalog.Discover(new FakeProbe(Windows(), Pwsh, PwshAlias)).Single().Executable);
		Assert.AreEqual(PwshAlias, LocalShellCatalog.Discover(new FakeProbe(Windows(), PwshAlias)).Single().Executable);
	}

	[TestMethod]
	public void Git_Bash_is_taken_from_the_machine_wide_folder_before_the_one_of_the_user_and_the_user_s_when_it_is_the_only_one()
	{
		Assert.AreEqual(GitBash, LocalShellCatalog.Discover(new FakeProbe(Windows(), GitBash, GitBashUser)).Single().Executable);
		Assert.AreEqual(GitBashUser, LocalShellCatalog.Discover(new FakeProbe(Windows(), GitBashUser)).Single().Executable);
	}

	[TestMethod]
	public void A_folder_that_ends_in_a_backslash_does_not_make_a_double_one_and_a_lower_case_name_is_still_the_file()
	{
		Dictionary<string, string> environment = Windows();

		environment["SystemRoot"] = @"C:\Windows\";
		environment["ProgramFiles"] = "  D:\\Programs/  ";

		ImmutableArray<LocalShell> found = LocalShellCatalog.Discover(new FakeProbe(environment, Cmd.ToLowerInvariant(), @"D:\Programs\PowerShell\7\pwsh.exe"));

		Assert.AreEqual(2, found.Length);
		Assert.AreEqual(@"D:\Programs\PowerShell\7\pwsh.exe", found.Single(static shell => shell.Id is "pwsh").Executable);
		Assert.AreEqual(@"C:\Windows\System32\cmd.exe", found.Single(static shell => shell.Id is "cmd").Executable);
	}

	[TestMethod]
	[DataRow("", DisplayName = "empty")]
	[DataRow("   ", DisplayName = "blank")]
	[DataRow(@"Windows", DisplayName = "a relative folder")]
	[DataRow(@"..\Windows", DisplayName = "a folder above")]
	[DataRow(@"\Windows", DisplayName = "a folder on the current drive")]
	[DataRow("C:\\\"Windows\"", DisplayName = "quotation marks")]
	[DataRow("C:\\Win\ndows", DisplayName = "a line feed")]
	[DataRow(@"\\evil\share", DisplayName = "a network share")]
	[DataRow(@"\\evil\share\Windows", DisplayName = "a folder on a network share")]
	public void A_folder_that_the_environment_names_but_is_no_full_path_on_a_drive_is_not_believed(string folder)
	{
		Dictionary<string, string> environment = Windows();

		foreach (string name in new[] { "ProgramFiles", "SystemRoot", "LOCALAPPDATA" })
			environment[name] = folder;

		// Whatever is below the folder is there, if the folder were believed.
		FakeProbe probe = new(environment, Pwsh, PwshAlias, WindowsPowerShell, Cmd, Wsl, GitBash, GitBashUser, folder + @"\System32\cmd.exe", folder + @"\PowerShell\7\pwsh.exe");

		Assert.IsTrue(LocalShellCatalog.Discover(probe).IsEmpty);
	}

	[TestMethod]
	public void Each_variable_is_believed_on_its_own()
	{
		Dictionary<string, string> environment = Windows();

		environment.Remove("SystemRoot");

		ImmutableArray<LocalShell> found = LocalShellCatalog.Discover(new FakeProbe(environment, Pwsh, WindowsPowerShell, Cmd, Wsl, GitBash));

		CollectionAssert.AreEqual(new[] { "pwsh", "gitbash" }, found.Select(static shell => shell.Id).ToArray(), "without the system folder only what is below the program files is found");

		environment = Windows();
		environment.Remove("ProgramFiles");
		environment.Remove("LOCALAPPDATA");

		found = LocalShellCatalog.Discover(new FakeProbe(environment, Pwsh, PwshAlias, WindowsPowerShell, Cmd, Wsl, GitBash, GitBashUser));

		CollectionAssert.AreEqual(new[] { "powershell", "cmd", "wsl" }, found.Select(static shell => shell.Id).ToArray());
	}

	[TestMethod]
	public void Neither_the_search_path_nor_the_command_interpreter_variable_is_looked_at()
	{
		FakeProbe probe = new(Windows(), Pwsh, Cmd);

		_ = LocalShellCatalog.Discover(probe);

		CollectionAssert.AreEquivalent(new[] { "ProgramFiles", "SystemRoot", "LOCALAPPDATA" }, probe.Asked.Distinct().ToArray());
	}

	[TestMethod]
	public void A_shell_is_found_by_its_key_exactly_and_what_is_not_a_key_of_the_list_finds_nothing()
	{
		ImmutableArray<LocalShell> found = LocalShellCatalog.Discover(new FakeProbe(Windows(), Pwsh, Cmd));

		Assert.AreSame(found[0], LocalShellCatalog.Find(found, "pwsh"));
		Assert.AreSame(found[1], LocalShellCatalog.Find(found, "cmd"));
		Assert.IsNull(LocalShellCatalog.Find(found, "PWSH"), "keys are not matched case-insensitively");
		Assert.IsNull(LocalShellCatalog.Find(found, "wsl"), "a shell that is not installed");
		Assert.IsNull(LocalShellCatalog.Find(found, @"C:\Windows\System32\cmd.exe"), "a path is not a key");
		Assert.IsNull(LocalShellCatalog.Find(found, string.Empty));
		Assert.IsNull(LocalShellCatalog.Find(found, null));
		Assert.IsNull(LocalShellCatalog.Find(default, "cmd"), "no list at all");
		Assert.IsNull(LocalShellCatalog.Find([], "cmd"));
	}

	[TestMethod]
	public void A_probe_is_required()
		=> _ = Assert.Throws<ArgumentNullException>(() => LocalShellCatalog.Discover(null!));

	[TestMethod]
	public void On_the_computer_the_tests_run_on_every_shell_that_is_offered_is_a_file_that_exists_and_a_valid_shell()
	{
		foreach (LocalShell shell in LocalShellCatalog.Discover())
		{
			Assert.IsTrue(File.Exists(shell.Executable), shell.Executable);
			Assert.IsTrue(LocalShell.IsValidId(shell.Id));
			Assert.IsTrue(LocalShell.IsFullPath(shell.Executable));
		}
	}
}
