// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FilenQ.TestSupport;

/// <summary>
/// A throwaway certificate authority and server certificate (ECDSA P-256) generated for every run.
/// The private keys live only in memory and in the temporary directory of the fixture that uses them. Nothing here is
/// ever installed into an operating-system certificate store, and nothing is committed to the repository.
/// </summary>
/// <remarks>
/// The server certificate deliberately carries DNS names only and no IP address. A client that dials 127.0.0.1 must
/// therefore fail name verification unless it explicitly asks for the logical name, which is what makes the
/// "TLS identity differs from the TCP endpoint" tests meaningful.
/// </remarks>
public sealed class TestPki : IDisposable
{
	private readonly X509Certificate2 _root;
	private readonly X509Certificate2 _server;
	private readonly ECDsa _serverKey;

	private TestPki(X509Certificate2 root, X509Certificate2 server, ECDsa serverKey)
	{
		_root = root;
		_server = server;
		_serverKey = serverKey;
	}

	/// <summary>PEM of the CA certificate only (public).</summary>
	public string RootCertificatePem
		=> _root.ExportCertificatePem();

	/// <summary>PEM of the server certificate only (public).</summary>
	public string ServerCertificatePem
		=> _server.ExportCertificatePem();

	/// <summary>PKCS#8 PEM of the server private key. Only ever written to the owning fixture's private temporary directory.</summary>
	public string ServerPrivateKeyPem
		=> _serverKey.ExportPkcs8PrivateKeyPem();

	public static TestPki Create(string rootName, params string[] serverDnsNames)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(rootName);
		if (serverDnsNames is not { Length: > 0 })
			throw new ArgumentException("At least one DNS name is required.", nameof(serverDnsNames));

		DateTimeOffset notBefore = DateTimeOffset.UtcNow.AddMinutes(-5);
		DateTimeOffset notAfter = DateTimeOffset.UtcNow.AddDays(1);

		using ECDsa rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		CertificateRequest rootRequest = new(CommonName(rootName), rootKey, HashAlgorithmName.SHA256);
		rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));
		rootRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, critical: true));
		rootRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(rootRequest.PublicKey, critical: false));

		X509Certificate2 rootWithKey = rootRequest.CreateSelfSigned(notBefore, notAfter);

		ECDsa serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		try
		{
			CertificateRequest serverRequest = new(CommonName(serverDnsNames[0]), serverKey, HashAlgorithmName.SHA256);
			serverRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: false, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));
			serverRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
			serverRequest.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1", "Server Authentication")], critical: false));
			serverRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(serverRequest.PublicKey, critical: false));
			serverRequest.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(rootWithKey, includeKeyIdentifier: true, includeIssuerAndSerial: false));

			SubjectAlternativeNameBuilder names = new();
			foreach (string dnsName in serverDnsNames)
				names.AddDnsName(dnsName);

			serverRequest.CertificateExtensions.Add(names.Build());

			byte[] serial = RandomNumberGenerator.GetBytes(8);
			serial[0] &= 0x7F;
			serial[0] |= 0x01;

			using X509Certificate2 serverWithoutKey = serverRequest.Create(rootWithKey, notBefore, notAfter, serial);

			// Only the public halves are retained as certificates; the private key stays in the ECDsa instance.
			X509Certificate2 root = X509CertificateLoader.LoadCertificate(rootWithKey.RawData);
			X509Certificate2 server = X509CertificateLoader.LoadCertificate(serverWithoutKey.RawData);
			rootWithKey.Dispose();

			return new TestPki(root, server, serverKey);
		}
		catch
		{
			serverKey.Dispose();
			rootWithKey.Dispose();
			throw;
		}
	}

	/// <summary>Builds the distinguished name through the builder so that commas and other delimiters in <paramref name="name"/> are escaped, not parsed.</summary>
	private static X500DistinguishedName CommonName(string name)
	{
		X500DistinguishedNameBuilder builder = new();
		builder.AddCommonName(name);
		return builder.Build();
	}

	/// <summary>A new public-only copy of the CA certificate. The caller owns and disposes it.</summary>
	public X509Certificate2 CreateRootCertificate()
		=> X509CertificateLoader.LoadCertificate(_root.RawData);

	public void Dispose()
	{
		_root.Dispose();
		_server.Dispose();
		_serverKey.Dispose();
	}
}
