// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Terminal.Bridge;

/// <summary>Classes of characters that the rules for what comes from a page have in common.</summary>
internal static class TerminalText
{
	/// <summary>
	/// A control character (the 32 below the space, the delete character and the 32 controls of the 8-bit range) or a character that sets the direction of
	/// text: the marks and embeddings of Unicode (U+061C, U+200E, U+200F, U+202A to U+202E, U+2066 to U+2069).
	/// </summary>
	public static bool IsControlOrDirection(char c)
		=> char.IsControl(c)
			|| c is '\u061C' or '\u200E' or '\u200F'
			|| c is >= '\u202A' and <= '\u202E'
			|| c is >= '\u2066' and <= '\u2069';
}
