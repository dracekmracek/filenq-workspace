// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Terminal;

/// <summary>
/// The moments of opening a session at which a test can stop it (<c>SshTerminalSession.ConnectAsync</c> with a stage callback), to make output arrive
/// at the one time where it needs care: while nobody can read yet.
/// </summary>
internal enum OpeningStage
{
	/// <summary>The connection is up and authenticated; the terminal is not asked for yet.</summary>
	Connected,

	/// <summary>The library handed out the stream. Nothing listens to it yet, so what the program prints waits in the stream.</summary>
	ShellCreated,

	/// <summary>The session listens and has taken what waited in the stream, but is not handed out: nobody reads yet, and output still arrives.</summary>
	Subscribed,
}
