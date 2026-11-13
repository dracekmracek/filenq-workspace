// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Connections.Ssh;

/// <summary>Why an SSH tunnel failed after its SSH connection was established. Failures to connect are <see cref="SshConnectionFailedException"/>.</summary>
public enum SshTunnelFailureReason
{
	/// <summary>The local listener could not be started.</summary>
	ForwardingFailed,

	/// <summary>An established tunnel lost its SSH connection.</summary>
	ConnectionLost,
}

/// <summary>
/// Failure of an established SSH tunnel. Messages are safe to log and show: they never contain
/// passwords, passphrases or private key material.
/// </summary>
public sealed class SshTunnelException : Exception
{
	public SshTunnelException(SshTunnelFailureReason reason, string message, Exception? innerException = null)
		: base(message, innerException)
	{
		Reason = reason;
	}

	public SshTunnelFailureReason Reason { get; }
}
