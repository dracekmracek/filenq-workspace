// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Terminal.Windows;

/// <summary>Starts programs in real pseudo-consoles. It refuses where there are none: before Windows 10 version 1809, and on other systems.</summary>
internal sealed class Win32PseudoConsoleFactory : IPseudoConsoleFactory
{
	/// <summary>The first Windows build that has <c>CreatePseudoConsole</c>: Windows 10 version 1809.</summary>
	internal const int FirstBuildWithPseudoConsole = 17763;

	public static Win32PseudoConsoleFactory Instance { get; } = new();

	public IPseudoConsole Start(PseudoConsoleStart start)
	{
		if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, FirstBuildWithPseudoConsole))
			throw new TerminalException(TerminalFailureReason.Refused, "A terminal of this computer needs Windows 10 version 1809 or newer.");

		return Win32PseudoConsole.Start(start);
	}
}
