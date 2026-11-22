// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Terminal.Bridge;

/// <summary>
/// The page that draws the terminal, as <see cref="TerminalHost"/> sees it: all that the host does to it is post a message. In the application the page is a
/// web control (xterm.js) whose messages to the host are handed to <see cref="TerminalHost.ReceiveFromPage"/>; in tests it is a simulator.
/// </summary>
public interface ITerminalSurface
{
	/// <summary>
	/// Posts a message (<c>output</c> or <c>end</c>, JSON text) to the page. The host calls it one message at a time and in order, never concurrently. An
	/// implementation that has to run on a particular thread moves there itself, and completes when the message was handed over. A failure means that the
	/// page cannot be reached any more: the host stops.
	/// </summary>
	ValueTask PostAsync(string message, CancellationToken cancellationToken);
}
