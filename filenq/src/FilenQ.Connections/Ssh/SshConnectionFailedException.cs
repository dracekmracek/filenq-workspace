// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;

namespace FilenQ.Connections.Ssh;

/// <summary>Why an SSH connection could not be established. Shared by every component that connects to an SSH server (tunnels, SFTP, terminals).</summary>
public enum SshConnectionFailureReason
{
	/// <summary>The server could not be reached or the SSH handshake failed (DNS, TCP, protocol). Algorithm mismatches are <see cref="NoCommonAlgorithm"/>.</summary>
	ConnectionFailed,

	/// <summary>The connection or handshake did not complete within <see cref="SshConnectionOptions.ConnectTimeout"/>.</summary>
	ConnectTimeout,

	/// <summary>The server host key was not trusted. See <see cref="SshHostKeyVerificationException"/>.</summary>
	HostKeyRejected,

	/// <summary>The server refused the supplied credentials, or no credential could be produced.</summary>
	AuthenticationFailed,

	/// <summary>The private key file is missing, unreadable, malformed or the passphrase is wrong.</summary>
	KeyLoadFailed,

	/// <summary>
	/// The server and this client share no key exchange, cipher, MAC or host key algorithm. With <see cref="SshLegacyAlgorithms.None"/>
	/// (the default) the usual cause is a server that only offers old algorithms; see <see cref="SshConnectionOptions.LegacyAlgorithms"/>.
	/// </summary>
	NoCommonAlgorithm,

	/// <summary>
	/// A connection through a jump host (<see cref="SshConnectionOptions.JumpRoute"/>) was closed before the server answered at all: the jump host did not connect on to the server.
	/// It may not allow forwarding to it, the server may not be reachable from the jump host, or the server may have dropped the connection at once; SSH does not tell these
	/// apart. <see cref="SshConnectionFailedException.Server"/> is the server that was to be reached.
	/// </summary>
	ForwardFailed,

	/// <summary>
	/// The SSH agent that the login was to use could not be used: none is running, it did not answer, it holds no key that can be offered (or not the key that was chosen, or the file that
	/// names it cannot be used), or it would not sign. The message says which. Nothing was sent to the server, except when the agent failed while it was asked to sign.
	/// </summary>
	AgentUnavailable,

	/// <summary>
	/// The server closed the connection during the login because too many credentials had been refused (OpenSSH: <c>MaxAuthTries</c>, six by default). The usual cause is an SSH agent
	/// that holds many keys and offers them one after the other, so that the server hangs up before it reaches the key that it knows; offering only that key avoids it.
	/// </summary>
	TooManyAttempts,
}

/// <summary>
/// An SSH connection could not be established. Messages are safe to log and show: they never contain
/// passwords, passphrases or private key material.
/// </summary>
public class SshConnectionFailedException : Exception
{
	public SshConnectionFailedException(SshConnectionFailureReason reason, string message, Exception? innerException = null, HostEndpoint? server = null)
		: base(message, innerException)
	{
		Reason = reason;
		Server = server;
	}

	public SshConnectionFailureReason Reason { get; }

	/// <summary>
	/// The server that the failure is about: the one that a connection was made to, or a jump host that it was to go through (<see cref="SshConnectionOptions.JumpRoute"/>).
	/// Null when a failure was raised before it was known which; every connection made by this library says it.
	/// </summary>
	public HostEndpoint? Server { get; private set; }

	/// <summary>Records the server of a failure that did not name one.</summary>
	internal void Locate(HostEndpoint server)
		=> Server ??= server;
}

/// <summary>
/// The server host key was not trusted. Thrown before any authentication is attempted, so no credential
/// has been sent to the unverified server. Every component that connects to an SSH server reports an untrusted key with this
/// type, so one prompt in the application serves tunnels, file transfers and terminals alike.
/// </summary>
public sealed class SshHostKeyVerificationException : SshConnectionFailedException
{
	public SshHostKeyVerificationException(HostEndpoint endpoint, HostKeyVerdict verdict, Exception? innerException = null)
		: base(SshConnectionFailureReason.HostKeyRejected, BuildMessage(endpoint, verdict), innerException, endpoint)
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
