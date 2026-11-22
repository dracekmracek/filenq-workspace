// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Terminal.Bridge;

/// <summary>A message that is well formed but not allowed where it came: it is ignored and counted in the log.</summary>
internal enum ProtocolViolation
{
	/// <summary>Anything but <c>ready</c> before the page said that it is ready.</summary>
	MessageBeforeReady,

	/// <summary><c>ready</c> twice.</summary>
	DuplicateReady,

	/// <summary>An acknowledgement of output that was never sent, or one that was acknowledged already.</summary>
	UnknownAcknowledgement,

	/// <summary>More links and pastes waiting for the person than a person can have clicked: the window shows one at a time.</summary>
	TooManyRequests,
}
