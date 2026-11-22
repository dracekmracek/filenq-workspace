// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Terminal.Bridge;

/// <summary>Why a message from the page was not accepted. Never carries the message: a text that was typed, pasted or printed can be a secret.</summary>
internal enum MessageProblem
{
	/// <summary>The message is longer than <see cref="BridgeLimits.MaxMessageChars"/>.</summary>
	TooLong,

	/// <summary>The text is not JSON, has something after the one value, or goes deeper than one object.</summary>
	NotJson,

	/// <summary>The value is JSON, but not an object.</summary>
	NotAnObject,

	/// <summary>The object has no <c>t</c> that says what kind of message it is.</summary>
	MissingType,

	/// <summary>The kind of the message is not one that the page may send.</summary>
	UnknownType,

	/// <summary>A property that no message has.</summary>
	UnknownProperty,

	/// <summary>A property that exists, but not in this kind of message.</summary>
	UnexpectedProperty,

	/// <summary>The same property twice.</summary>
	DuplicateProperty,

	/// <summary>A property that this kind of message must have.</summary>
	MissingProperty,

	/// <summary>A value of another kind than the property has (a string for a number, a fraction or an exponent for an integer, null for anything).</summary>
	WrongType,

	/// <summary>A number or a text outside the limits of its property.</summary>
	OutOfRange,

	/// <summary>A text that is not valid (an unpaired surrogate, base64 that is not strict).</summary>
	InvalidText,
}

/// <summary>A message from the page, after it was read strictly.</summary>
internal abstract record PageMessage;

/// <summary>The page has loaded, and measures its window: the first message, once.</summary>
/// <param name="Version">The protocol version that the page speaks.</param>
/// <param name="Size">The size in cells that the page can show.</param>
internal sealed record ReadyMessage(int Version, TerminalSize Size) : PageMessage;

/// <summary>What the person typed (and the sequences of keys), as text.</summary>
internal sealed record InputMessage(string Text) : PageMessage;

/// <summary>Input that is not text: bytes, as the program asked for them.</summary>
internal sealed record BinaryInputMessage(byte[] Bytes) : PageMessage;

/// <summary>The page has drawn the output up to the message with this sequence number (and every one before it).</summary>
internal sealed record AckMessage(long Sequence) : PageMessage;

/// <summary>The window of the page has a new size.</summary>
internal sealed record SizeMessage(TerminalSize Size) : PageMessage;

/// <summary>The program asked for a title. Untrusted text.</summary>
internal sealed record TitleMessage(string Text) : PageMessage;

/// <summary>The person clicked a link in the output. Untrusted text.</summary>
internal sealed record LinkMessage(string Url) : PageMessage;

/// <summary>The person pasted. Untrusted text.</summary>
/// <param name="Text">What the clipboard held.</param>
/// <param name="Bracketed">Whether the program has switched on bracketed paste.</param>
internal sealed record PasteMessage(string Text, bool Bracketed) : PageMessage;
