// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Terminal.Bridge;

/// <summary>
/// A paste that a person has to agree to before it is sent: it holds a line break, and a program that reads lines runs each line as it arrives. The text is
/// what will be sent (see <see cref="TerminalPaste.Clean"/>), so a window that shows it shows what the program gets.
/// </summary>
/// <param name="Text">The cleaned text, with a carriage return for each line break, as the Enter key sends it.</param>
/// <param name="LineBreaks">How many line breaks the text holds.</param>
/// <param name="Bracketed">Whether the program has asked for bracketed paste, which tells it that the text is a paste.</param>
public sealed record PasteRequest(string Text, int LineBreaks, bool Bracketed);
