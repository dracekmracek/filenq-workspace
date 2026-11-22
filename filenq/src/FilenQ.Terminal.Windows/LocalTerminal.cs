// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Microsoft.Extensions.Logging;

namespace FilenQ.Terminal.Windows;

/// <summary>
/// Starts a shell of this computer as a terminal session. The session is the one that <see cref="ConPtySession"/> implements; this class gives it the real
/// pseudo-console of Windows.
/// </summary>
public static class LocalTerminal
{
	/// <summary>Whether this system has pseudo-consoles: Windows 10 version 1809 or newer.</summary>
	public static bool IsAvailable
		=> OperatingSystem.IsWindowsVersionAtLeast(10, 0, Win32PseudoConsoleFactory.FirstBuildWithPseudoConsole);

	/// <summary>The build number of Windows, which the page that draws the terminal needs to emulate how ConPTY redraws lines; 0 where it is not Windows.</summary>
	public static int WindowsBuildNumber
		=> OperatingSystem.IsWindows() ? Environment.OSVersion.Version.Build : 0;

	/// <summary>Starts <paramref name="shell"/> in a pseudo-console of the given size.</summary>
	/// <exception cref="TerminalException">The system refused the program or has no pseudo-consoles (<see cref="TerminalFailureReason.Refused"/>), or it failed.</exception>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled; what was started is ended.</exception>
	public static Task<ConPtySession> StartAsync(LocalShell shell, TerminalSize size, ConPtyOptions? options = null, ILogger? logger = null, CancellationToken cancellationToken = default)
		=> ConPtySession.StartAsync(Win32PseudoConsoleFactory.Instance, shell, size, options, logger, cancellationToken);
}
