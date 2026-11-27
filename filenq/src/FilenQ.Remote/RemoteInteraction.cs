// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;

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
/// An SSH server asks questions while it logs a person in (keyboard-interactive, RFC 4256): a password that it checks itself, the code of a second factor, one round after the other. The person answers
/// or declines. What the server sent has been cleaned and bounded before it gets here (<see cref="KeyboardInteractiveRequest"/>), but it is still the server's text: a dialog shows it as plain text and never
/// as markup, and says which server is asking, because a question that looks like another dialog is what a server that is not the right one would send.
/// </summary>
/// <param name="Endpoint">The server that asks. A jump host asks for itself and not for the server behind it.</param>
/// <param name="UserName">The account that is being logged in to.</param>
/// <param name="ProfileName">The name of the profile that is being connected, or <see langword="null"/> for an address that was typed.</param>
/// <param name="Request">The round: its number from 1, the instruction of the server and its questions, each with the flag that says whether what is typed may be shown.</param>
public sealed record QuestionsPrompt(HostEndpoint Endpoint, string UserName, string? ProfileName, KeyboardInteractiveRequest Request);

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

	/// <summary>
	/// Puts the questions of an SSH server to the person: one answer for each question, in the order of the questions, or an empty list for a round that only informs (which the person reads and
	/// acknowledges); <see langword="null"/> when the person declines, which ends the login with nothing sent to the server. A server may ask several rounds in one login, and each is asked on its own.
	/// What is typed is never kept: the next connection of the login asks again, because a code is good once. The token ends with the attempt (canceled, timed out, abandoned), so that a window that
	/// waits for the person can be closed; the library waits for the answer on a thread of the pool, so the call must not need the thread of a window.
	/// </summary>
	ValueTask<IReadOnlyList<string>?> AnswerQuestionsAsync(QuestionsPrompt prompt, CancellationToken cancellationToken);
}
