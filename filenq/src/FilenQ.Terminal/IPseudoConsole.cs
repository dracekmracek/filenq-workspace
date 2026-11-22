// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Terminal;

/// <summary>What the system is asked to start in a pseudo-console.</summary>
/// <param name="Executable">The full path of the program.</param>
/// <param name="CommandLine">The command line, program included, as <see cref="CommandLine.Build"/> makes it.</param>
/// <param name="WorkingDirectory">The folder the program starts in, or <see langword="null"/> for the one of this process.</param>
/// <param name="Size">The size of the console.</param>
internal readonly record struct PseudoConsoleStart(string Executable, string CommandLine, string? WorkingDirectory, TerminalSize Size);

/// <summary>Starts programs in pseudo-consoles. The Windows implementation is in <c>FilenQ.Terminal.Windows</c>; the tests use a fake that runs on every system.</summary>
internal interface IPseudoConsoleFactory
{
	/// <summary>Creates a pseudo-console and starts the program in it. Blocks for as long as the system needs; called on a pool thread.</summary>
	/// <exception cref="TerminalException">The console or the program could not be started. Nothing is left open.</exception>
	IPseudoConsole Start(PseudoConsoleStart start);
}

/// <summary>
/// A pseudo-console with a program in it: a pipe for what the program prints, a pipe for what is typed, the size, and the program's end. The calls that wait
/// for the system (a read, a write, a resize, a close) are made on threads of their own by <see cref="ConPtySession"/>, one thread for each pipe, as
/// Microsoft advises for the pseudo-console: a thread that waits on one pipe must not be the one that serves the other.
/// </summary>
internal interface IPseudoConsole : IDisposable
{
	/// <summary>The id of the process of the program, for the log and for tests.</summary>
	int ProcessId { get; }

	/// <summary>What the program prints, escape sequences included. A read waits; it returns 0 when the pipe has ended, which it does when the console is closed.</summary>
	Stream Output { get; }

	/// <summary>What goes to the program. A write waits when the program does not read, and fails when the console is closed.</summary>
	Stream Input { get; }

	/// <summary>Completes with the exit code when the program has ended. It never fails; an exit code that cannot be read is reported as -1.</summary>
	Task<int> Exited { get; }

	/// <summary>Tells the program that the window has a new size.</summary>
	/// <exception cref="TerminalException">The system did not take the size.</exception>
	/// <exception cref="ObjectDisposedException">The console is closed.</exception>
	void Resize(TerminalSize size);

	/// <summary>Ends the program, and what it started, at once. Does not wait, and does nothing for a program that has ended.</summary>
	void Terminate();

	/// <summary>
	/// Closes the pseudo-console: the system sends what is left of the output, ends the pipe and ends the programs that are attached to the console. May
	/// wait until the output has been read, so it is never called by the thread that reads it. Closing twice is the same as closing once.
	/// </summary>
	void Close();
}
