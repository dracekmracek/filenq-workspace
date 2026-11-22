// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Terminal.Bridge;

/// <summary>
/// What <see cref="TerminalHost"/> needs from the window around the terminal: the places where a person is shown something or asked something. The host
/// calls these from threads of its own and nothing here waits for the window to be ready, so an implementation moves to the thread of its window itself.
/// A callback that throws is logged by the type of its exception (never its message) and the host goes on.
/// </summary>
public interface ITerminalHostUi
{
	/// <summary>
	/// The program asked for a title. The text is cleaned already (see <c>docs/DECISIONS/ADR-003-terminal-rendering.md</c>): no control characters, at most
	/// 128 characters. Called on the thread that received the message from the page, and it must return quickly.
	/// </summary>
	/// <param name="title">The title to show; <see langword="null"/> when the program cleared it, so that the title of the session shows again.</param>
	void TitleChanged(string? title);

	/// <summary>
	/// A paste that holds line breaks wants the agreement of the person: a program that reads lines runs each of them as it arrives. Show
	/// <see cref="PasteRequest.Text"/> as it is, and answer <see langword="false"/> (or cancel) to drop the paste. Called one request at a time.
	/// </summary>
	ValueTask<bool> ConfirmPasteAsync(PasteRequest request, CancellationToken cancellationToken);

	/// <summary>
	/// The person clicked a link in the output. Only <c>http</c> and <c>https</c> addresses without credentials get here. Show <see cref="Uri.AbsoluteUri"/>
	/// whole, and open it only when the person agrees. Called one request at a time.
	/// </summary>
	ValueTask OpenLinkAsync(Uri link, CancellationToken cancellationToken);

	/// <summary>Something that the person typed or pasted was refused or lost, and they should know.</summary>
	void Problem(TerminalHostProblem problem);
}

/// <summary>What a person is told by <see cref="ITerminalHostUi.Problem"/>.</summary>
public enum TerminalHostProblem
{
	/// <summary>A paste is longer than the host sends (one million characters) and was dropped.</summary>
	PasteTooLarge,

	/// <summary>Input was dropped: more than the host holds was waiting for the program, which does not read what is sent to it.</summary>
	InputDropped,
}
