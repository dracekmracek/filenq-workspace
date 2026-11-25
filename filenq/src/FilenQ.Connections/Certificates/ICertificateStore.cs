// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;

namespace FilenQ.Connections.Certificates;

/// <summary>
/// A different certificate is already trusted for the server. That is the replacement of a certificate, which must never happen as a side effect of approving a prompt:
/// the person forgets the certificate first (<see cref="ICertificateStore.RemoveHostAsync"/>), knowing why the server has another one.
/// </summary>
public sealed class CertificateConflictException(HostEndpoint host, TrustedCertificate trusted, TrustedCertificate offered)
	: InvalidOperationException($"A different certificate is already trusted for {host.Host}:{host.Port} ({trusted.FingerprintSha256}). Forget the certificate explicitly before trusting {offered.FingerprintSha256}.")
{
	public HostEndpoint Host { get; } = host;

	public TrustedCertificate Trusted { get; } = trusted;

	public TrustedCertificate Offered { get; } = offered;
}

/// <summary>
/// The certificates of TLS servers that a person has decided to trust, as <see cref="IHostKeyStore"/> keeps the keys of SSH servers: a server has at most one, a certificate is added only
/// after a person was shown it and said yes, a certificate that is trusted is never replaced by approving a prompt, and what is not known is not trusted. Implementations are safe for concurrent use.
/// </summary>
public interface ICertificateStore
{
	/// <summary>The certificate that is trusted for <paramref name="host"/>, or <see langword="null"/> when the server is not known.</summary>
	ValueTask<TrustedCertificate?> FindAsync(HostEndpoint host, CancellationToken cancellationToken);

	/// <summary>Every trusted certificate, ordered by host and port: what a list of trusted certificates shows.</summary>
	ValueTask<IReadOnlyList<TrustedCertificate>> ListAsync(CancellationToken cancellationToken);

	/// <summary>Trusts <paramref name="certificate"/> for its host. Adding the certificate that is trusted already changes nothing.</summary>
	/// <exception cref="CertificateConflictException">Another certificate is trusted for the host.</exception>
	ValueTask AddAsync(TrustedCertificate certificate, CancellationToken cancellationToken);

	/// <summary>
	/// Forgets the certificate of <paramref name="host"/>. This is the only way to accept a server's new certificate, and a deliberate, visible act of a person: the server was given
	/// another certificate (it was renewed, or replaced) and the person knows why.
	/// </summary>
	/// <returns><see langword="true"/> when a certificate was forgotten.</returns>
	ValueTask<bool> RemoveHostAsync(HostEndpoint host, CancellationToken cancellationToken);
}
