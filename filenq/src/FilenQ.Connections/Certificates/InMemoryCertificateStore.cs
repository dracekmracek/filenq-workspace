// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;

namespace FilenQ.Connections.Certificates;

/// <summary>The trusted certificates for as long as the process lives: for tests, and for a session that must not keep what a person trusted.</summary>
public sealed class InMemoryCertificateStore : ICertificateStore
{
	private readonly Lock _gate = new();
	private readonly Dictionary<HostEndpoint, TrustedCertificate> _certificates = [];

	public ValueTask<TrustedCertificate?> FindAsync(HostEndpoint host, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(host);
		cancellationToken.ThrowIfCancellationRequested();

		lock (_gate)
			return ValueTask.FromResult(_certificates.GetValueOrDefault(host));
	}

	public ValueTask<IReadOnlyList<TrustedCertificate>> ListAsync(CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();

		lock (_gate)
			return ValueTask.FromResult(CertificateOrder.Sorted(_certificates.Values));
	}

	public ValueTask AddAsync(TrustedCertificate certificate, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(certificate);
		cancellationToken.ThrowIfCancellationRequested();

		lock (_gate)
		{
			if (!_certificates.TryGetValue(certificate.Host, out TrustedCertificate? trusted))
			{
				_certificates[certificate.Host] = certificate;

				return ValueTask.CompletedTask;
			}

			// Replacing a trusted certificate is a deliberate act (RemoveHostAsync), never a side effect of approving a prompt.
			if (!string.Equals(trusted.FingerprintSha256, certificate.FingerprintSha256, StringComparison.Ordinal))
				throw new CertificateConflictException(certificate.Host, trusted, certificate);
		}

		return ValueTask.CompletedTask;
	}

	public ValueTask<bool> RemoveHostAsync(HostEndpoint host, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(host);
		cancellationToken.ThrowIfCancellationRequested();

		lock (_gate)
			return ValueTask.FromResult(_certificates.Remove(host));
	}
}

/// <summary>The order in which trusted certificates are listed and written: by host and then port, character by character, so that a file is the same whatever order the certificates came in.</summary>
internal static class CertificateOrder
{
	public static IReadOnlyList<TrustedCertificate> Sorted(IEnumerable<TrustedCertificate> certificates)
		=> [.. certificates.OrderBy(certificate => certificate.Host.Host, StringComparer.Ordinal).ThenBy(certificate => certificate.Host.Port)];
}
