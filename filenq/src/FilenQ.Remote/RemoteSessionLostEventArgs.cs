// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles;

namespace FilenQ.Remote;

/// <summary>A session lost its connection (the server went away, the network broke, the keep-alive found nobody answering).</summary>
/// <param name="Target">The login the session belonged to.</param>
/// <param name="IsTransfer">True when it was a session of its own for a transfer, whose transfer fails; false for the shared session, which the next lease replaces.</param>
/// <param name="Exception">Why the session ended.</param>
public sealed class RemoteSessionLostEventArgs(RemoteTarget target, bool isTransfer, RemoteFileException exception) : EventArgs
{
	public RemoteTarget Target { get; } = target;

	public bool IsTransfer { get; } = isTransfer;

	public RemoteFileException Exception { get; } = exception;
}

/// <summary>What is open for one login, for a status display.</summary>
/// <param name="Target">The login.</param>
/// <param name="SharedSessionOpen">The shared session is open.</param>
/// <param name="Connecting">A connection is being made right now.</param>
/// <param name="TransferSessions">How many sessions of their own are open for transfers.</param>
public sealed record RemoteLoginInfo(RemoteTarget Target, bool SharedSessionOpen, bool Connecting, int TransferSessions);
