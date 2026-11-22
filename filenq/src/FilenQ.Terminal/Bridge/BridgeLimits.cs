// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Terminal.Bridge;

/// <summary>
/// What the bridge between a terminal session and the page that draws it allows. Every number is a guard against a page that sends more than a person
/// can have caused (a defect, or a page that has been taken over), and against a message that is only meant to cost memory.
/// </summary>
internal static class BridgeLimits
{
	/// <summary>The version of the message protocol that the host speaks. The page says which one it speaks when it is ready.</summary>
	public const int ProtocolVersion = 1;

	/// <summary>The longest message from the page that is read at all, in characters of its JSON text: the largest paste that can be taken into account, with its escapes.</summary>
	public const int MaxMessageChars = 6 * 1024 * 1024;

	/// <summary>
	/// The most characters of one typed input. Typing and the sequences of keys are short; a larger text is a paste, and a paste goes through the
	/// message that has its rules (<see cref="MaxPasteChars"/>, the question about line breaks).
	/// </summary>
	public const int MaxInputChars = 16 * 1024;

	/// <summary>The most characters of a paste that the host sends to a program. A larger one is refused, and the person is told.</summary>
	public const int MaxPasteChars = 1_000_000;

	/// <summary>The longest title that is read from the page, before it is cleaned and shortened.</summary>
	public const int MaxTitleChars = 4096;

	/// <summary>The longest title that is shown, an ellipsis included.</summary>
	public const int MaxShownTitleChars = 128;

	/// <summary>The longest address of a link that is read.</summary>
	public const int MaxLinkChars = 2048;

	/// <summary>The most bytes of one binary input (the mouse reports that some programs ask for in a form that is not text).</summary>
	public const int MaxBinaryBytes = 4096;
}
