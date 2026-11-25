// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;

namespace FilenQ.Remote;

/// <summary>Why a connection to a profile's endpoint or to an address could not be made. What a person does about it differs for every one of them.</summary>
public enum RemoteConnectionFailure
{
	/// <summary>What was asked for cannot be connected as it is: the endpoint does not belong to the profile, there is no host, user name or key file to use, or a jump host cannot be found, goes round in a circle or makes the chain too long.</summary>
	InvalidProfile,

	/// <summary>The endpoint uses something this version does not do yet: keyboard-interactive login, in the endpoint or in one of its jump hosts. Nothing was tried and nothing was sent.</summary>
	NotSupported,

	/// <summary>The server is not known and the person did not trust its key.</summary>
	HostKeyDeclined,

	/// <summary>
	/// The server presented another key than the one that is trusted for it. This may be an administrator who rebuilt the server, or somebody between the
	/// client and the server, and the client cannot tell which. Nothing was sent. <see cref="RemoteConnectionException.HostKeyVerdict"/> holds both keys.
	/// What the person may do is <see cref="RemoteConnector.ForgetHostKeyAsync"/> after the administrator confirmed the new fingerprint, and then connect again.
	/// </summary>
	HostKeyChanged,

	/// <summary>The endpoint pins a fingerprint and the server presented another key.</summary>
	HostKeyPinMismatch,

	/// <summary>
	/// The file of trusted host keys cannot be used (it is damaged, newer than this version, or in use by another process). Nothing is trusted without it,
	/// so nothing was tried. The inner exception is a <see cref="HostKeyStoreException"/>.
	/// </summary>
	HostKeyStoreUnusable,

	/// <summary>The server presented a certificate that this computer cannot vouch for and the person did not trust it. Nothing was sent.</summary>
	CertificateDeclined,

	/// <summary>
	/// The server presented another certificate than the one that is trusted for it, and this computer cannot vouch for the new one. This may be an administrator who replaced the
	/// certificate, or somebody between the client and the server, and the client cannot tell which. Nothing was sent. <see cref="RemoteConnectionException.CertificateVerdict"/>
	/// holds both certificates. What the person may do is <see cref="RemoteConnector.ForgetCertificateAsync"/> after the administrator confirmed the new fingerprint, and then connect again.
	/// </summary>
	CertificateChanged,

	/// <summary>The login pins the fingerprint of one certificate and the server presented another one. Nothing was sent.</summary>
	CertificatePinMismatch,

	/// <summary>
	/// The file of trusted certificates cannot be used (it is damaged, newer than this version, or in use by another process). Nothing is trusted without it, so nothing was tried.
	/// The inner exception is a <see cref="FilenQ.Connections.Certificates.CertificateStoreException"/>.
	/// </summary>
	CertificateStoreUnusable,

	/// <summary>The login asks for an encrypted connection and the server does not offer one (or offered it and did not do it), or the server presented no certificate. Nothing was sent: the login does not fall back to plain FTP.</summary>
	EncryptionNotAvailable,

	/// <summary>A saved password or passphrase could not be read from the secret store. The inner exception is a <see cref="FilenQ.Profiles.Secrets.SecretStoreException"/>.</summary>
	SecretStoreFailed,

	/// <summary>The server refused the credentials, or none was supplied after the allowed number of tries.</summary>
	AuthenticationFailed,

	/// <summary>The private key file is missing, unreadable or malformed, or the passphrase did not open it.</summary>
	KeyLoadFailed,

	/// <summary>
	/// The SSH agent of the login cannot be used: none is running, it did not answer, it is locked or holds no key that can be offered (or not the key that the login names), or it would
	/// not sign, for instance because the person declined to let it. The message says which. Whether the agent can be used does not depend on the server, so it is found out before a
	/// server is asked about or contacted; only a refusal to sign comes later, when the server has been reached.
	/// </summary>
	AgentUnavailable,

	/// <summary>
	/// The server hung up because too many credentials were refused: an SSH agent offers its keys one after the other, and a server allows only a few. Naming the one key to use in the
	/// login (<see cref="FilenQ.Profiles.Endpoints.SshEndpoint.PrivateKeyPath"/>) is the remedy.
	/// </summary>
	TooManyAttempts,

	/// <summary>The server could not be reached or the SSH handshake failed.</summary>
	ConnectionFailed,

	/// <summary>The connection or the handshake did not complete in time.</summary>
	ConnectTimeout,

	/// <summary>The server and the client share no algorithm; the server may need an old one that is switched off (see <see cref="SshConnectionOptions.LegacyAlgorithms"/>).</summary>
	NoCommonAlgorithm,

	/// <summary>The connection and the login worked, and the server did not start a terminal: it allows no pseudo-terminal or no shell for this login.</summary>
	TerminalRefused,

	/// <summary>The connection and the login worked, and the local port that a forward needs could not be opened on this computer.</summary>
	TunnelFailed,

	/// <summary>
	/// A jump host did not connect on to the next server: it may not allow forwarding to it, or the server cannot be reached from the jump host, or it dropped the
	/// connection at once. <see cref="RemoteConnectionException.Endpoint"/> is the server that was to be reached.
	/// </summary>
	JumpHostFailed,
}

/// <summary>
/// A connection could not be made. The message is safe to show and to log: it never holds a password, a passphrase or key material, and the inner exception
/// is the one the layer below threw. A person who cancels a question gets an <see cref="OperationCanceledException"/> instead, not this.
/// </summary>
public sealed class RemoteConnectionException : Exception
{
	public RemoteConnectionException(RemoteConnectionFailure reason, string message, HostEndpoint? endpoint = null, HostKeyVerdict? hostKeyVerdict = null, Exception? innerException = null, CertificateVerdict? certificateVerdict = null)
		: base(message, innerException)
	{
		Reason = reason;
		Endpoint = endpoint;
		HostKeyVerdict = hostKeyVerdict;
		CertificateVerdict = certificateVerdict;
	}

	public RemoteConnectionFailure Reason { get; }

	/// <summary>The host and port that were being connected, when they are known.</summary>
	public HostEndpoint? Endpoint { get; }

	/// <summary>For <see cref="RemoteConnectionFailure.HostKeyChanged"/>, <see cref="RemoteConnectionFailure.HostKeyPinMismatch"/> and <see cref="RemoteConnectionFailure.HostKeyDeclined"/>: the key that was presented and the keys that were trusted.</summary>
	public HostKeyVerdict? HostKeyVerdict { get; }

	/// <summary>For <see cref="RemoteConnectionFailure.CertificateChanged"/>, <see cref="RemoteConnectionFailure.CertificatePinMismatch"/> and <see cref="RemoteConnectionFailure.CertificateDeclined"/>: the certificate that was presented and what was trusted or pinned for the server.</summary>
	public CertificateVerdict? CertificateVerdict { get; }
}
