// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Text;
using FilenQ.Terminal.Windows;
using static FilenQ.Terminal.Tests.TerminalTestHelpers;

namespace FilenQ.Terminal.Tests;

/// <summary>
/// The local terminal on the real pseudo-console of Windows: a real shell is started, typed into, resized and closed. These tests run only on Windows (the Windows job of the CI
/// workflow, or a developer on a Windows PC) and report themselves inconclusive elsewhere; they start system programs (<c>cmd.exe</c>, Windows PowerShell) with
/// synthetic commands and touch nothing outside a temporary folder. A program prints its own command line as the window title, so every marker that a test waits for is the
/// result of a calculation and does not appear in the command that asked for it.
/// </summary>
[TestClass]
public sealed class ConPtyWindowsTests
{
	private const string WindowsOnly = "WindowsOnly";

	public TestContext TestContext { get; set; } = null!;

	private static string System32
		=> Environment.GetFolderPath(Environment.SpecialFolder.System);

	private static LocalShell Cmd(params string[] arguments)
		=> new("cmd", "Command Prompt", Path.Combine(System32, "cmd.exe"), [.. arguments]);

	private static LocalShell PowerShell(params string[] arguments)
		=> new("powershell", "Windows PowerShell", Path.Combine(System32, "WindowsPowerShell", "v1.0", "powershell.exe"), [.. arguments]);

	private static void RequireConPty()
	{
		if (!LocalTerminal.IsAvailable)
			Assert.Inconclusive("A pseudo-console exists only on Windows 10 version 1809 and later.");
	}

	[TestMethod]
	public async Task Availability_and_refusal_agree_with_the_system_the_tests_run_on()
	{
		if (LocalTerminal.IsAvailable)
		{
			Assert.IsTrue(OperatingSystem.IsWindows());
			Assert.IsGreaterThanOrEqualTo(17763, LocalTerminal.WindowsBuildNumber, "the first build with a pseudo-console");

			return;
		}

		// A path as text: the system folder is not known off Windows.
		LocalShell shell = new("cmd", "Command Prompt", @"C:\Windows\System32\cmd.exe");

		TerminalException refused = await Assert.ThrowsAsync<TerminalException>(async () => await LocalTerminal.StartAsync(shell, TerminalSize.Default, cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(TerminalFailureReason.Refused, refused.Reason);
		Assert.DoesNotContain("cmd.exe", refused.Message, StringComparison.OrdinalIgnoreCase);

		if (!OperatingSystem.IsWindows())
			Assert.AreEqual(0, LocalTerminal.WindowsBuildNumber);
	}

	[TestMethod]
	[TestCategory(WindowsOnly)]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task A_program_that_prints_and_exits_ends_the_session_with_its_exit_code_after_its_output_was_read()
	{
		RequireConPty();

		await using ConPtySession session = await LocalTerminal.StartAsync(Cmd("/d", "/c", "set /a 12345*6789 & exit 7"), TerminalSize.Default, cancellationToken: TestContext.CancellationToken);

		TerminalScreen screen = new(session);

		_ = await screen.ReadUntilAsync("83810205", Patience, TestContext.CancellationToken);

		Assert.AreEqual(new TerminalEnd(TerminalEndReason.Exited, 7), await session.Completion.WaitAsync(Patience, TestContext.CancellationToken));
	}

	[TestMethod]
	[TestCategory(WindowsOnly)]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task What_is_typed_reaches_the_shell_and_the_exit_code_of_its_end_is_reported()
	{
		RequireConPty();

		await using ConPtySession session = await LocalTerminal.StartAsync(Cmd("/d", "/q"), TerminalSize.Default, cancellationToken: TestContext.CancellationToken);

		TerminalScreen screen = new(session);

		await session.TypeAsync("set /a 12345*6789\r", TestContext.CancellationToken);

		_ = await screen.ReadUntilAsync("83810205", Patience, TestContext.CancellationToken);

		await session.TypeAsync("exit 5\r", TestContext.CancellationToken);

		Assert.AreEqual(new TerminalEnd(TerminalEndReason.Exited, 5), await session.Completion.WaitAsync(Patience, TestContext.CancellationToken));
	}

	[TestMethod]
	[TestCategory(WindowsOnly)]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task A_resize_reaches_the_shell_which_sees_the_new_size()
	{
		RequireConPty();

		await using ConPtySession session = await LocalTerminal.StartAsync(PowerShell("-NoLogo", "-NoProfile"), TerminalSize.Default, cancellationToken: TestContext.CancellationToken);

		TerminalScreen screen = new(session);

		await session.ResizeAsync(new TerminalSize(100, 30), TestContext.CancellationToken);
		await session.TypeAsync("[Console]::WindowWidth * 1000 + [Console]::WindowHeight\r", TestContext.CancellationToken);

		_ = await screen.ReadUntilAsync("100030", Patience, TestContext.CancellationToken);

		Assert.AreEqual(new TerminalSize(100, 30), session.Size);

		await session.TypeAsync("exit\r", TestContext.CancellationToken);

		_ = await session.Completion.WaitAsync(Patience, TestContext.CancellationToken);
	}

	[TestMethod]
	[TestCategory(WindowsOnly)]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task The_program_starts_in_the_folder_it_was_given()
	{
		RequireConPty();

		string folder = Path.Combine(Path.GetTempPath(), "filenq-conpty-" + Guid.NewGuid().ToString("N"));

		_ = Directory.CreateDirectory(folder);

		try
		{
			await using ConPtySession session = await LocalTerminal.StartAsync(Cmd("/d", "/c", "cd"), TerminalSize.Default, new ConPtyOptions { WorkingDirectory = folder }, cancellationToken: TestContext.CancellationToken);

			string output = Encoding.UTF8.GetString(await new TerminalScreen(session).ReadToEndAsync(Patience, TestContext.CancellationToken));

			Assert.Contains(Path.GetFileName(folder), output, StringComparison.OrdinalIgnoreCase);
		}
		finally
		{
			Directory.Delete(folder, recursive: true);
		}
	}

	[TestMethod]
	[TestCategory(WindowsOnly)]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task A_program_that_does_not_exist_is_refused_without_its_path_in_the_message()
	{
		RequireConPty();

		LocalShell missing = new("missing", "Missing", @"C:\FilenQ\Does\Not\Exist\nothing.exe");

		TerminalException refused = await Assert.ThrowsAsync<TerminalException>(async () => await LocalTerminal.StartAsync(missing, TerminalSize.Default, cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(TerminalFailureReason.Refused, refused.Reason);
		Assert.DoesNotContain("nothing.exe", refused.Message, StringComparison.OrdinalIgnoreCase);
	}

	[TestMethod]
	[TestCategory(WindowsOnly)]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task Output_of_thousands_of_lines_is_read_to_its_last_line_and_the_end_is_reported()
	{
		RequireConPty();

		await using ConPtySession session = await LocalTerminal.StartAsync(Cmd("/d", "/c", "for /l %i in (1,1,3000) do @echo line-%i"), TerminalSize.Default, cancellationToken: TestContext.CancellationToken);

		TerminalScreen screen = new(session);

		_ = await screen.ReadUntilAsync("line-3000", Patience, TestContext.CancellationToken);

		Assert.AreEqual(new TerminalEnd(TerminalEndReason.Exited, 0), await session.Completion.WaitAsync(Patience, TestContext.CancellationToken));
	}

	[TestMethod]
	[TestCategory(WindowsOnly)]
	[Timeout(Integration.TimeoutMilliseconds, CooperativeCancellation = true)]
	public async Task Closing_the_terminal_ends_a_program_that_the_shell_started_in_a_console_of_its_own()
	{
		RequireConPty();

		// The child has a console of its own (a hidden window), so closing the pseudo-console does not reach it: only the job of the terminal does. The marker is put
		// together by the script, so that it is not in the title that the program shows, which is the script.
		const string Script = "$p = Start-Process -FilePath ping.exe -ArgumentList '-n','600','127.0.0.1' -WindowStyle Hidden -PassThru; Write-Host ('CHI' + 'LD=' + $p.Id + ';'); Start-Sleep -Seconds 600";

		ConPtySession session = await LocalTerminal.StartAsync(PowerShell("-NoLogo", "-NoProfile", "-Command", Script), TerminalSize.Default, cancellationToken: TestContext.CancellationToken);
		int child;

		try
		{
			TerminalScreen screen = new(session);

			_ = await screen.ReadUntilAsync("CHILD=", Patience, TestContext.CancellationToken);

			string digits = await screen.ReadUntilAsync(";", Patience, TestContext.CancellationToken);

			child = int.Parse(digits[..^1], CultureInfo.InvariantCulture);

			Assert.IsTrue(IsProcessRunning(child), "positive control: the child runs while the terminal is open");
		}
		finally
		{
			await session.DisposeAsync();
		}

		await WaitUntilAsync(() => !IsProcessRunning(child), Patience, "the child of the shell to be ended with the terminal", TestContext.CancellationToken);
	}
}
