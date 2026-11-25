// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FilenQ.Ftp.Tests;

/// <summary>Certificates in the shapes that the checks of the library have to tell apart. Everything is generated in memory for the test that asks.</summary>
internal static class TestCertificates
{
	/// <summary>A self-signed authority. It holds its private key: it is what signs the certificates made with <see cref="CreateLeaf"/>.</summary>
	public static X509Certificate2 CreateAuthority(string name)
	{
		using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		CertificateRequest request = new($"CN={name}", key, HashAlgorithmName.SHA256);

		request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));
		request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, critical: true));

		using X509Certificate2 withKey = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-30), DateTimeOffset.UtcNow.AddDays(30));

		// Re-imported so that the key outlives the ECDsa instance above.
		return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);
	}

	/// <summary>An authority that <paramref name="issuer"/> signed, with its private key, for chains of more than two certificates.</summary>
	public static X509Certificate2 CreateIntermediateAuthority(X509Certificate2 issuer, string name)
	{
		using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		CertificateRequest request = new($"CN={name}", key, HashAlgorithmName.SHA256);

		request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));
		request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, critical: true));

		byte[] serial = RandomNumberGenerator.GetBytes(8);
		serial[0] &= 0x7F;
		serial[0] |= 0x01;

		// Inside the validity of the authority (which is 30 days either way): the framework refuses a certificate that outlives its issuer.
		using X509Certificate2 signed = request.Create(issuer, DateTimeOffset.UtcNow.AddDays(-10), DateTimeOffset.UtcNow.AddDays(20), serial);
		using X509Certificate2 withKey = signed.CopyWithPrivateKey(key);

		return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);
	}

	/// <summary>A copy of the authority without its private key, as a client holds it.</summary>
	public static X509Certificate2 PublicPart(X509Certificate2 certificate)
		=> X509CertificateLoader.LoadCertificate(certificate.RawData);

	/// <summary>
	/// A certificate signed by <paramref name="authority"/>, public part only.
	/// </summary>
	/// <param name="commonName">The subject; a client must not take the name of the server from it.</param>
	/// <param name="dnsNames">Subject alternative names of the DNS kind.</param>
	/// <param name="addresses">Subject alternative names of the address kind.</param>
	/// <param name="serverAuthentication">True for the usage of a server, false for a certificate that is only good for a client.</param>
	public static X509Certificate2 CreateLeaf(
		X509Certificate2 authority,
		string commonName,
		IReadOnlyCollection<string>? dnsNames = null,
		IReadOnlyCollection<IPAddress>? addresses = null,
		DateTimeOffset? notBefore = null,
		DateTimeOffset? notAfter = null,
		bool serverAuthentication = true)
	{
		using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		CertificateRequest request = new($"CN={commonName}", key, HashAlgorithmName.SHA256);

		request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: false, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));
		request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
		request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(serverAuthentication ? "1.3.6.1.5.5.7.3.1" : "1.3.6.1.5.5.7.3.2")], critical: false));

		if (dnsNames is { Count: > 0 } || addresses is { Count: > 0 })
		{
			SubjectAlternativeNameBuilder names = new();

			foreach (string name in dnsNames ?? [])
				names.AddDnsName(name);

			foreach (IPAddress address in addresses ?? [])
				names.AddIpAddress(address);

			request.CertificateExtensions.Add(names.Build());
		}

		byte[] serial = RandomNumberGenerator.GetBytes(8);
		serial[0] &= 0x7F;
		serial[0] |= 0x01;

		using X509Certificate2 leaf = request.Create(authority, notBefore ?? DateTimeOffset.UtcNow.AddDays(-1), notAfter ?? DateTimeOffset.UtcNow.AddDays(10), serial);

		return X509CertificateLoader.LoadCertificate(leaf.RawData);
	}
}

/// <summary>A clock that says the time that a test gives it, for the checks of a validity period.</summary>
internal sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
	public override DateTimeOffset GetUtcNow()
		=> now;
}
