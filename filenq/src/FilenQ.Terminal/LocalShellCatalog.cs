// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;

namespace FilenQ.Terminal;

/// <summary>What <see cref="LocalShellCatalog"/> needs to know about the computer it runs on. A seam, so that the search is tested without one.</summary>
public interface ILocalShellProbe
{
	/// <summary>The value of an environment variable, or <see langword="null"/> when it is not set.</summary>
	string? GetEnvironmentVariable(string name);

	/// <summary>Whether a file exists at <paramref name="path"/>.</summary>
	bool FileExists(string path);
}

/// <summary>
/// Finds the shells that a terminal on this computer can run. Only fixed places are looked at, below folders that Windows names in its environment
/// (<c>ProgramFiles</c>, <c>SystemRoot</c>, <c>LOCALAPPDATA</c>): nothing is searched for on <c>PATH</c>, where a program of the same name can sit in a folder that
/// anybody can write to, and the variable <c>ComSpec</c> is not believed. A shell that is not found is not offered.
/// </summary>
public static class LocalShellCatalog
{
	/// <summary>The key of PowerShell 7.</summary>
	public const string PowerShellId = "pwsh";

	/// <summary>The key of Windows PowerShell 5.1.</summary>
	public const string WindowsPowerShellId = "powershell";

	/// <summary>The key of the command prompt.</summary>
	public const string CommandPromptId = "cmd";

	/// <summary>The key of the Windows Subsystem for Linux (its default distribution).</summary>
	public const string WslId = "wsl";

	/// <summary>The key of Git for Windows' bash.</summary>
	public const string GitBashId = "gitbash";

	/// <summary>The shells that are installed here, best first: the first one is what a terminal opens when the person does not say which.</summary>
	public static ImmutableArray<LocalShell> Discover()
		=> Discover(SystemLocalShellProbe.Instance);

	/// <summary>The same, on the computer that <paramref name="probe"/> describes.</summary>
	public static ImmutableArray<LocalShell> Discover(ILocalShellProbe probe)
	{
		ArgumentNullException.ThrowIfNull(probe);

		string? programFiles = Root(probe, "ProgramFiles");
		string? systemRoot = Root(probe, "SystemRoot");
		string? localAppData = Root(probe, "LOCALAPPDATA");

		ImmutableArray<LocalShell>.Builder found = ImmutableArray.CreateBuilder<LocalShell>();

		AddFirst(found, probe, PowerShellId, "PowerShell", ["-NoLogo"], Under(programFiles, @"PowerShell\7\pwsh.exe"), Under(localAppData, @"Microsoft\WindowsApps\pwsh.exe"));
		AddFirst(found, probe, WindowsPowerShellId, "Windows PowerShell", ["-NoLogo"], Under(systemRoot, @"System32\WindowsPowerShell\v1.0\powershell.exe"));
		AddFirst(found, probe, CommandPromptId, "Command Prompt", [], Under(systemRoot, @"System32\cmd.exe"));
		AddFirst(found, probe, WslId, "WSL", [], Under(systemRoot, @"System32\wsl.exe"));
		AddFirst(found, probe, GitBashId, "Git Bash", ["--login", "-i"], Under(programFiles, @"Git\bin\bash.exe"), Under(localAppData, @"Programs\Git\bin\bash.exe"));

		return found.ToImmutable();
	}

	/// <summary>The shell with the key <paramref name="id"/>, or <see langword="null"/> when there is none (it was uninstalled, or the key is not one that the catalog gives).</summary>
	public static LocalShell? Find(ImmutableArray<LocalShell> shells, string? id)
	{
		if (shells.IsDefault || id is null)
			return null;

		foreach (LocalShell shell in shells)
		{
			if (string.Equals(shell.Id, id, StringComparison.Ordinal))
				return shell;
		}

		return null;
	}

	/// <summary>An environment variable that names a folder: used only when it is a full path on a drive of this computer.</summary>
	private static string? Root(ILocalShellProbe probe, string name)
	{
		string? value = probe.GetEnvironmentVariable(name)?.Trim();

		// A value that is not a full path (empty, relative, with a quotation mark or a control character) is not believed, and neither is a network share: the
		// programs that Windows ships and installs are on its own drives.
		return value is { Length: > 0 } && LocalShell.IsFullPath(value + @"\x") && !value.StartsWith(@"\\", StringComparison.Ordinal) ? value.TrimEnd('\\', '/') : null;
	}

	private static string? Under(string? root, string relative)
		=> root is null ? null : root + '\\' + relative;

	private static void AddFirst(ImmutableArray<LocalShell>.Builder found, ILocalShellProbe probe, string id, string name, ImmutableArray<string> arguments, params string?[] candidates)
	{
		foreach (string? candidate in candidates)
		{
			if (candidate is null || !LocalShell.IsFullPath(candidate) || !probe.FileExists(candidate))
				continue;

			found.Add(new LocalShell(id, name, candidate, arguments));

			return;
		}
	}
}

/// <summary>The computer that the code runs on: its environment variables and its files.</summary>
internal sealed class SystemLocalShellProbe : ILocalShellProbe
{
	public static SystemLocalShellProbe Instance { get; } = new();

	public string? GetEnvironmentVariable(string name)
		=> Environment.GetEnvironmentVariable(name);

	public bool FileExists(string path)
		=> File.Exists(path);
}
