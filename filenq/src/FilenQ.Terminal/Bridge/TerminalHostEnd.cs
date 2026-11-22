// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Terminal.Bridge;

/// <summary>Why <see cref="TerminalHost.RunAsync"/> returned.</summary>
public enum TerminalHostEndReason
{
	/// <summary>The session ended, and the page was told (<see cref="TerminalHostEnd.Session"/> says how it ended).</summary>
	SessionEnded,

	/// <summary>The page did not say that it was ready in time.</summary>
	PageNotReady,

	/// <summary>The page speaks another version of the protocol than the host.</summary>
	PageVersionNotSupported,

	/// <summary>The page could not be reached any more.</summary>
	SurfaceFailed,

	/// <summary>The host was disposed.</summary>
	Disposed,
}

/// <summary>How a <see cref="TerminalHost"/> ended.</summary>
/// <param name="Reason">Why the host stopped.</param>
/// <param name="Session">How the session ended; only for <see cref="TerminalHostEndReason.SessionEnded"/>.</param>
public sealed record TerminalHostEnd(TerminalHostEndReason Reason, TerminalEnd? Session = null);
