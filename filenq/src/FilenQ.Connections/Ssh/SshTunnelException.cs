// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;

namespace FilenQ.Connections.Ssh;

public enum SshTunnelFailureReason
{
	/// <summary>The server could not be reached or the SSH handshake failed (DNS, TCP, protocol, algorithm negotiation).</summary>
	ConnectionFailed,

	/// <summary>The connection or handshake did not complete within <see cref="SshTunnelOptions.ConnectTimeout"/>.</summary>
	ConnectTimeout,

	/// <summary>The server host key was not trusted. See <see cref="SshHostKeyVerificationException"/>.</summary>
	HostKeyRejected,

	/// <summary>The server refused the supplied credentials.</summary>
	AuthenticationFailed,

	/// <summary>The private key file is missing, unreadable, malformed or the passphrase is wrong.</summary>
	KeyLoadFailed,

	/// <summary>The local listener could not be started.</summary>
	ForwardingFailed,

	/// <summary>An established tunnel lost its SSH connection.</summary>
	ConnectionLost,
}

/// <summary>
/// Failure of an SSH tunnel operation. Messages are safe to log and show: they never contain
/// passwords, passphrases or private key material.
/// </summary>
public class SshTunnelException : Exception
{
	public SshTunnelException(SshTunnelFailureReason reason, string message, Exception? innerException = null)
		: base(message, innerException)
	{
		Reason = reason;
	}

	public SshTunnelFailureReason Reason { get; }
}

/// <summary>
/// The server host key was not trusted. Thrown before any authentication is attempted, so no credential
/// has been sent to the unverified server.
/// </summary>
public sealed class SshHostKeyVerificationException : SshTunnelException
{
	public SshHostKeyVerificationException(HostEndpoint endpoint, HostKeyVerdict verdict, Exception? innerException = null)
		: base(SshTunnelFailureReason.HostKeyRejected, BuildMessage(endpoint, verdict), innerException)
	{
		Endpoint = endpoint;
		Verdict = verdict;
	}

	public HostEndpoint Endpoint { get; }

	/// <summary>The decision, including the key the server presented and, for changed keys, the keys that were trusted.</summary>
	public HostKeyVerdict Verdict { get; }

	private static string BuildMessage(HostEndpoint endpoint, HostKeyVerdict verdict)
	{
		return verdict.Trust switch
		{
			HostKeyTrust.UnknownHost =>
				$"The identity of SSH host {endpoint} is not known. Presented key: {verdict.Presented}.",
			HostKeyTrust.KeyChanged =>
				$"WARNING: the SSH host key of {endpoint} has CHANGED. Presented key: {verdict.Presented}. " +
				$"Trusted: {string.Join(", ", verdict.Expected.Select(static k => k.ToString()))}. The connection was refused.",
			HostKeyTrust.PinMismatch =>
				$"The SSH host key of {endpoint} does not match the configured fingerprint pin. Presented key: {verdict.Presented}.",
			_ =>
				$"The SSH host key of {endpoint} was rejected.",
		};
	}
}
