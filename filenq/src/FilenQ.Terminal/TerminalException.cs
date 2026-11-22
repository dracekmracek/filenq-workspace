// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Terminal;

/// <summary>Why a terminal session could not be opened, or why an operation on it failed.</summary>
public enum TerminalFailureReason
{
	/// <summary>The server refused a terminal: it allows no pseudo-terminal or no shell for this login. The connection itself was fine.</summary>
	Refused,

	/// <summary>The session has ended (the person closed it, or the program in it ended). It cannot be used again.</summary>
	Closed,

	/// <summary>The connection is gone. The session cannot be used again; open a new one.</summary>
	ConnectionLost,

	/// <summary>The server did not answer in time when the terminal was opened.</summary>
	TimedOut,

	/// <summary>The server or the library failed in a way that no other reason covers.</summary>
	Failed,
}

/// <summary>
/// A terminal could not be opened, or an operation on one failed. Messages are safe to log and show: they never contain what was typed, what
/// was printed, or credentials.
/// </summary>
public sealed class TerminalException : Exception
{
	/// <param name="reason">What went wrong.</param>
	/// <param name="message">A sentence for the person; no typed text, no output, no secret.</param>
	/// <param name="innerException">The failure underneath, if there is one.</param>
	public TerminalException(TerminalFailureReason reason, string message, Exception? innerException = null)
		: base(message, innerException)
	{
		Reason = reason;
	}

	/// <summary>What went wrong.</summary>
	public TerminalFailureReason Reason { get; }
}
