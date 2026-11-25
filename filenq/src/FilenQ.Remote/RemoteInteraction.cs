// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;

namespace FilenQ.Remote;

/// <summary>A server presented a key that is not known. The person decides whether it is the server they mean.</summary>
/// <param name="Endpoint">The host and port as the host key store knows them.</param>
/// <param name="Key">The key; <see cref="HostPublicKey.FingerprintSha256"/> is what the person compares with what the administrator told them.</param>
/// <param name="ProfileName">The name of the profile that is being connected, or <see langword="null"/> for an address that was typed.</param>
public sealed record HostKeyPrompt(HostEndpoint Endpoint, HostPublicKey Key, string? ProfileName);

/// <summary>
/// A server presented a certificate that this computer cannot vouch for, and no certificate is trusted for the server yet. The person decides whether it is the server they mean.
/// </summary>
/// <param name="Endpoint">The host and port as the store of trusted certificates knows them.</param>
/// <param name="Certificate">The certificate; <see cref="ServerCertificate.FingerprintSha256"/> is what the person compares with what the administrator told them.</param>
/// <param name="Problems">What is wrong with it, so that the dialog can say it: an authority that is not known, a name that is not listed, a validity that is over.</param>
/// <param name="ServerName">The name that the certificate had to list: the name of the server, or the one that the login names when it is not the address.</param>
/// <param name="ProfileName">The name of the profile that is being connected, or <see langword="null"/> for an address that was typed.</param>
public sealed record CertificatePrompt(HostEndpoint Endpoint, ServerCertificate Certificate, CertificateProblems Problems, string ServerName, string? ProfileName);

/// <summary>No user name is known for the connection.</summary>
public sealed record UserNamePrompt(HostEndpoint Endpoint, string? ProfileName);

/// <summary>A password is needed: none is stored, or the one that was tried was refused.</summary>
/// <param name="PreviousWasRefused">True when the server refused a password a moment ago, so the dialog can say that it was wrong.</param>
public sealed record PasswordPrompt(HostEndpoint Endpoint, string UserName, string? ProfileName, bool PreviousWasRefused);

/// <summary>The passphrase of a private key file is needed: none is stored, or the one that was tried does not open the key.</summary>
/// <param name="KeyFileName">The name of the key file (not its path).</param>
/// <param name="PreviousWasRefused">True when a passphrase was tried a moment ago and did not open the key.</param>
public sealed record PassphrasePrompt(HostEndpoint Endpoint, string KeyFileName, string? ProfileName, bool PreviousWasRefused);

/// <summary>
/// What a connection needs from the person at the keyboard. The application implements it with dialogs; a test implements it with answers. Every method
/// may be called on any thread and must not block it, and an implementation that shows a dialog queues the questions of connections that are made at
/// the same time. <see langword="null"/> (or <see langword="false"/>) means that the person declined: the connection is then abandoned without an
/// error message, because the person knows what they did.
/// </summary>
public interface IRemoteInteraction
{
	/// <summary>
	/// Asks whether to trust the key of a server that is not known yet. Only an unknown server is asked about: a key that has <i>changed</i> is
	/// never put to the person as a question that "yes" settles, see <see cref="RemoteConnectionFailure.HostKeyChanged"/>.
	/// </summary>
	ValueTask<bool> ConfirmHostKeyAsync(HostKeyPrompt prompt, CancellationToken cancellationToken);

	/// <summary>
	/// Asks whether to trust the certificate of an FTPS server that this computer cannot vouch for. Only a server without a trusted certificate is asked about: a certificate that
	/// has <i>changed</i> is never put to the person as a question that "yes" settles, see <see cref="RemoteConnectionFailure.CertificateChanged"/>. "Yes" trusts exactly this
	/// certificate for this server, from now on and whatever it says about itself.
	/// </summary>
	ValueTask<bool> ConfirmCertificateAsync(CertificatePrompt prompt, CancellationToken cancellationToken);

	ValueTask<string?> RequestUserNameAsync(UserNamePrompt prompt, CancellationToken cancellationToken);

	ValueTask<string?> RequestPasswordAsync(PasswordPrompt prompt, CancellationToken cancellationToken);

	ValueTask<string?> RequestKeyPassphraseAsync(PassphrasePrompt prompt, CancellationToken cancellationToken);
}
