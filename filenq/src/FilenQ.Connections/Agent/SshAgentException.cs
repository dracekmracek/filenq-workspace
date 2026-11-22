// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Connections.Agent;

/// <summary>Why an SSH agent could not be used. What a person does about it differs for every one of them.</summary>
public enum SshAgentFailureReason
{
	/// <summary>No agent is known to be running: this session names none, or nothing is at the address it names.</summary>
	NotFound,

	/// <summary>An agent was looked for where it should be, and could not be reached: nothing listens there, or this account may not use it.</summary>
	Unreachable,

	/// <summary>The agent did not answer in time. A key that asks for a confirmation or a touch can take long; the time allowed for that is a long one.</summary>
	TimedOut,

	/// <summary>The agent closed the connection before it had answered.</summary>
	Disconnected,

	/// <summary>The agent answered with something that the protocol does not allow: it is not an SSH agent, or it is broken.</summary>
	BadAnswer,

	/// <summary>The agent understood the request and said that it cannot do it: it is locked, it does not hold the key, or the person declined to let it use the key.</summary>
	Refused,
}

/// <summary>
/// An SSH agent could not be used. The message is safe to show and to log: it never holds a key, a signature, or the address of the agent, and the inner exception
/// (when there is one) is the one that the operating system threw.
/// </summary>
public sealed class SshAgentException : Exception
{
	public SshAgentException(SshAgentFailureReason reason, string message, Exception? innerException = null)
		: base(message, innerException)
	{
		Reason = reason;
	}

	public SshAgentFailureReason Reason { get; }
}
