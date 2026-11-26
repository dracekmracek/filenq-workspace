// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Formats.Asn1;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FilenQ.NetworkTools.Tests;

/// <summary>The kind of key a test certificate has.</summary>
public enum TestKeyKind
{
	EcdsaP256,
	EcdsaP384,
	Rsa2048,
}

/// <summary>
/// Certificates in the shapes that the TLS tools have to tell apart, generated in memory for the test that asks. Those that a server presents hold their private key and
/// are re-imported from a PFX, which is what lets the TLS stack of Windows use them too.
/// </summary>
internal static class TlsTestCertificates
{
	private static readonly Oid ServerAuthentication = new("1.3.6.1.5.5.7.3.1");
	private static readonly Oid ClientAuthentication = new("1.3.6.1.5.5.7.3.2");

	private static readonly Lazy<X509Certificate2> EcdsaAuthority = new(static () => CreateAuthority("FilenQ Test Root (ECDSA)"));
	private static readonly Lazy<X509Certificate2> RsaAuthority = new(static () => CreateAuthority("FilenQ Test Root (RSA)", TestKeyKind.Rsa2048));

	/// <summary>An authority that every test may use to sign what it needs: making one costs half a second on a Mac and it holds no state. Tests do not dispose it.</summary>
	public static X509Certificate2 SharedAuthority(TestKeyKind kind = TestKeyKind.EcdsaP256)
		=> kind is TestKeyKind.Rsa2048 ? RsaAuthority.Value : EcdsaAuthority.Value;

	/// <summary>A self-signed authority, with its private key (it signs the certificates made below). Prefer <see cref="SharedAuthority"/>.</summary>
	public static X509Certificate2 CreateAuthority(string name, TestKeyKind kind = TestKeyKind.EcdsaP256, DateTimeOffset? notBefore = null, DateTimeOffset? notAfter = null)
	{
		using AsymmetricAlgorithm key = NewKey(kind);
		CertificateRequest request = NewRequest(CommonName(name), key, kind);

		request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));
		request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, critical: true));

		return request.CreateSelfSigned(notBefore ?? DateTimeOffset.UtcNow.AddDays(-30), notAfter ?? DateTimeOffset.UtcNow.AddDays(300));
	}

	/// <summary>An authority that <paramref name="issuer"/> signed, with its private key.</summary>
	public static X509Certificate2 CreateIntermediate(X509Certificate2 issuer, string name, TestKeyKind kind = TestKeyKind.EcdsaP256)
	{
		using AsymmetricAlgorithm key = NewKey(kind);
		CertificateRequest request = NewRequest(CommonName(name), key, kind);

		request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));
		request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, critical: true));

		DateTimeOffset notBefore = DateTimeOffset.Compare(DateTimeOffset.UtcNow.AddDays(-10), issuer.NotBefore) > 0 ? DateTimeOffset.UtcNow.AddDays(-10) : issuer.NotBefore;
		DateTimeOffset notAfter = DateTimeOffset.Compare(DateTimeOffset.UtcNow.AddDays(200), issuer.NotAfter) < 0 ? DateTimeOffset.UtcNow.AddDays(200) : issuer.NotAfter;

		using X509Certificate2 signed = request.Create(issuer, notBefore, notAfter, NewSerial());

		return CopyWithKey(signed, key, kind);
	}

	/// <summary>A certificate for a server signed by <paramref name="issuer"/>, with its private key: what a server presents.</summary>
	public static X509Certificate2 CreateServer(
		X509Certificate2 issuer,
		string commonName,
		IReadOnlyCollection<string>? dnsNames = null,
		IReadOnlyCollection<IPAddress>? addresses = null,
		DateTimeOffset? notBefore = null,
		DateTimeOffset? notAfter = null,
		TestKeyKind kind = TestKeyKind.EcdsaP256,
		bool serverAuthentication = true,
		IReadOnlyCollection<string>? revocationListUrls = null)
	{
		using AsymmetricAlgorithm key = NewKey(kind);
		CertificateRequest request = NewServerRequest(commonName, key, kind, dnsNames, addresses, serverAuthentication);

		if (revocationListUrls is { Count: > 0 })
			request.CertificateExtensions.Add(CertificateRevocationListBuilder.BuildCrlDistributionPointExtension(revocationListUrls));

		using X509Certificate2 signed = request.Create(issuer, notBefore ?? DateTimeOffset.UtcNow.AddDays(-1), notAfter ?? DateTimeOffset.UtcNow.AddDays(90), NewSerial());
		using X509Certificate2 withKey = CopyWithKey(signed, key, kind);

		return Reimport(withKey);
	}

	/// <summary>A certificate for a server that nobody signed but itself, with its private key.</summary>
	public static X509Certificate2 CreateSelfSignedServer(string commonName, IReadOnlyCollection<string>? dnsNames = null, IReadOnlyCollection<IPAddress>? addresses = null, TestKeyKind kind = TestKeyKind.EcdsaP256)
	{
		using AsymmetricAlgorithm key = NewKey(kind);
		CertificateRequest request = NewServerRequest(commonName, key, kind, dnsNames, addresses, serverAuthentication: true);

		using X509Certificate2 withKey = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(90));

		return Reimport(withKey);
	}

	/// <summary>
	/// A certificate whose alternative-name, basic-constraints, key-usage and extended-key-usage extensions are not what they say they are: a server chooses every byte of what it presents, and a reader of
	/// certificates must treat what it cannot read as saying nothing.
	/// </summary>
	public static X509Certificate2 CreateWithMalformedExtensions()
	{
		using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		CertificateRequest request = new("CN=malformed", key, HashAlgorithmName.SHA256);

		byte[] garbage = [0x30, 0x05, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF];

		foreach (string oid in new[] { "2.5.29.17", "2.5.29.19", "2.5.29.15", "2.5.29.37" })
			request.CertificateExtensions.Add(new X509Extension(new Oid(oid), garbage, critical: false));

		// CreateSelfSigned reads the key usage to attach the key and so refuses a certificate whose extension is garbage; signing the certificate by hand does not.
		return request.Create(request.SubjectName, X509SignatureGenerator.CreateForECDsa(key), DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30), NewSerial());
	}

	/// <summary>A self-signed certificate signed with SHA-1, which the class library refuses to do: a server that presents one is what an administrator needs a tool to name.</summary>
	public static X509Certificate2 CreateSha1Signed(bool rsa)
	{
		using AsymmetricAlgorithm key = rsa ? RSA.Create(2048) : ECDsa.Create(ECCurve.NamedCurves.nistP256);
		CertificateRequest request = key is RSA rsaKey
			? new CertificateRequest(CommonName("sha1"), rsaKey, HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1)
			: new CertificateRequest(CommonName("sha1"), (ECDsa)key, HashAlgorithmName.SHA1);

		return request.Create(request.SubjectName, new Sha1SignatureGenerator(key), DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), NewSerial());
	}

	/// <summary>A self-signed certificate that has no extensions at all.</summary>
	public static X509Certificate2 CreateBare()
	{
		using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		CertificateRequest request = new("CN=bare", key, HashAlgorithmName.SHA256);

		return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
	}

	/// <summary>A copy of a certificate without its private key, as a client holds it.</summary>
	public static X509Certificate2 PublicPart(X509Certificate2 certificate)
		=> X509CertificateLoader.LoadCertificate(certificate.RawData);

	private static CertificateRequest NewServerRequest(string commonName, AsymmetricAlgorithm key, TestKeyKind kind, IReadOnlyCollection<string>? dnsNames, IReadOnlyCollection<IPAddress>? addresses, bool serverAuthentication)
	{
		X500DistinguishedNameBuilder subject = new();
		subject.AddCommonName(commonName);

		CertificateRequest request = kind is TestKeyKind.Rsa2048
			? new CertificateRequest(subject.Build(), (RSA)key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
			: new CertificateRequest(subject.Build(), (ECDsa)key, kind is TestKeyKind.EcdsaP384 ? HashAlgorithmName.SHA384 : HashAlgorithmName.SHA256);

		request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: false, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));
		request.CertificateExtensions.Add(new X509KeyUsageExtension(kind is TestKeyKind.Rsa2048 ? X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment : X509KeyUsageFlags.DigitalSignature, critical: true));
		request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([serverAuthentication ? ServerAuthentication : ClientAuthentication], critical: false));

		if (dnsNames is { Count: > 0 } || addresses is { Count: > 0 })
			request.CertificateExtensions.Add(SubjectAlternativeNames(dnsNames ?? [], addresses ?? []));

		return request;
	}

	/// <summary>
	/// The extension of the alternative names, written by hand: the builder of the class library refuses a control character in a name, and a server that wants to deceive a tool puts one there.
	/// DNS names come first, then the addresses, as the builder writes them.
	/// </summary>
	private static X509Extension SubjectAlternativeNames(IReadOnlyCollection<string> dnsNames, IReadOnlyCollection<IPAddress> addresses)
	{
		AsnWriter writer = new(AsnEncodingRules.DER);

		using (writer.PushSequence())
		{
			foreach (string name in dnsNames)
				writer.WriteCharacterString(UniversalTagNumber.IA5String, name, new Asn1Tag(TagClass.ContextSpecific, 2));

			foreach (IPAddress address in addresses)
				writer.WriteOctetString(address.GetAddressBytes(), new Asn1Tag(TagClass.ContextSpecific, 7));
		}

		return new X509Extension(new Oid("2.5.29.17"), writer.Encode(), critical: false);
	}

	/// <summary>A name with only a common name, built so that the text is taken as it is (a name that is parsed from a string cannot hold control characters).</summary>
	private static X500DistinguishedName CommonName(string name)
	{
		X500DistinguishedNameBuilder builder = new();
		builder.AddCommonName(name);

		return builder.Build();
	}

	private static CertificateRequest NewRequest(X500DistinguishedName subject, AsymmetricAlgorithm key, TestKeyKind kind)
		=> kind is TestKeyKind.Rsa2048
			? new CertificateRequest(subject, (RSA)key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
			: new CertificateRequest(subject, (ECDsa)key, kind is TestKeyKind.EcdsaP384 ? HashAlgorithmName.SHA384 : HashAlgorithmName.SHA256);

	private static AsymmetricAlgorithm NewKey(TestKeyKind kind)
		=> kind switch
		{
			TestKeyKind.Rsa2048 => RSA.Create(2048),
			TestKeyKind.EcdsaP384 => ECDsa.Create(ECCurve.NamedCurves.nistP384),
			_ => ECDsa.Create(ECCurve.NamedCurves.nistP256),
		};

	private static X509Certificate2 CopyWithKey(X509Certificate2 certificate, AsymmetricAlgorithm key, TestKeyKind kind)
		=> kind is TestKeyKind.Rsa2048 ? certificate.CopyWithPrivateKey((RSA)key) : certificate.CopyWithPrivateKey((ECDsa)key);

	private static X509Certificate2 Reimport(X509Certificate2 withKey)
		=> X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);

	private static byte[] NewSerial()
	{
		byte[] serial = RandomNumberGenerator.GetBytes(8);

		serial[0] &= 0x7F;
		serial[0] |= 0x01;

		return serial;
	}
}

/// <summary>Signs with SHA-1 (<c>sha1WithRSAEncryption</c> or <c>ecdsa-with-SHA1</c>), which the signature generators of the class library do not accept.</summary>
internal sealed class Sha1SignatureGenerator(AsymmetricAlgorithm key) : X509SignatureGenerator
{
	public override byte[] GetSignatureAlgorithmIdentifier(HashAlgorithmName hashAlgorithm)
	{
		AsnWriter writer = new(AsnEncodingRules.DER);

		using (writer.PushSequence())
		{
			if (key is RSA)
			{
				writer.WriteObjectIdentifier("1.2.840.113549.1.1.5");
				writer.WriteNull();
			}
			else
			{
				writer.WriteObjectIdentifier("1.2.840.10045.4.1");
			}
		}

		return writer.Encode();
	}

	public override byte[] SignData(byte[] data, HashAlgorithmName hashAlgorithm)
		=> key is RSA rsa
			? rsa.SignData(data, HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1)
			: ((ECDsa)key).SignData(data, HashAlgorithmName.SHA1, DSASignatureFormat.Rfc3279DerSequence);

	protected override PublicKey BuildPublicKey()
		=> key is RSA rsa
			? CreateForRSA(rsa, RSASignaturePadding.Pkcs1).PublicKey
			: CreateForECDsa((ECDsa)key).PublicKey;
}
