// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Formats.Asn1;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace FilenQ.NetworkTools.Tls;

/// <summary>
/// The fingerprint of a certificate: the SHA-256 digest of its DER encoding, written like the fingerprints of SSH host keys (<c>SHA256:</c> and 43 characters of unpadded base64), which is how
/// profiles and the file of trusted certificates write a pin. A pin names one certificate, not a name and not a key: a server that renews its certificate needs a new pin.
/// </summary>
public static class TlsCertificateFingerprint
{
	public const string Prefix = "SHA256:";

	private const int DigestLength = 43;

	public static string Compute(ReadOnlySpan<byte> certificate)
	{
		if (certificate.IsEmpty)
			throw new ArgumentException("The certificate has no data.", nameof(certificate));

		Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
		SHA256.HashData(certificate, digest);

		return Prefix + Convert.ToBase64String(digest).TrimEnd('=');
	}

	/// <summary>True for a well-formed fingerprint (<c>SHA256:</c> and 43 characters of unpadded base64).</summary>
	public static bool IsValid(string? value)
	{
		if (value is null || value.Length != Prefix.Length + DigestLength || !value.StartsWith(Prefix, StringComparison.Ordinal))
			return false;

		foreach (char c in value.AsSpan(Prefix.Length))
		{
			if (!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '/'))
				return false;
		}

		return true;
	}

	/// <summary>The digest in the form that certificate dialogs and <c>openssl</c> show: pairs of upper-case hexadecimal digits separated by colons. Only for display; pins use <see cref="Compute"/>.</summary>
	public static string ToHexForDisplay(ReadOnlySpan<byte> certificate)
	{
		if (certificate.IsEmpty)
			throw new ArgumentException("The certificate has no data.", nameof(certificate));

		Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
		SHA256.HashData(certificate, digest);

		StringBuilder builder = new(digest.Length * 3);

		for (int i = 0; i < digest.Length; i++)
		{
			if (i > 0)
				builder.Append(':');

			builder.Append(digest[i].ToString("X2", CultureInfo.InvariantCulture));
		}

		return builder.ToString();
	}
}

/// <summary>
/// A certificate as a person reads it: who it is for, who vouched for it, what it is good for and how to tell it from another. Every text in it was chosen by the server and is made safe to show
/// (<see cref="ToolText"/>). Nothing of it is secret.
/// </summary>
/// <param name="Subject">The distinguished name of the owner.</param>
/// <param name="Issuer">The distinguished name of who signed it.</param>
/// <param name="SerialNumber">The serial number in hexadecimal digits, most significant first, as <c>openssl</c> shows it.</param>
/// <param name="NotBefore">The start of its validity.</param>
/// <param name="NotAfter">The end of its validity.</param>
/// <param name="FingerprintSha256">The fingerprint as a pin is written (<see cref="TlsCertificateFingerprint"/>).</param>
/// <param name="FingerprintSha256Hex">The same digest as dialogs and <c>openssl</c> write it.</param>
/// <param name="SignatureAlgorithm">How the issuer signed it, as OpenSSL names the algorithm, or the object identifier when the algorithm is not known to this tool.</param>
/// <param name="PublicKeyAlgorithm"><c>RSA</c>, <c>ECDSA</c>, <c>Ed25519</c>, <c>Ed448</c> or the object identifier.</param>
/// <param name="PublicKeyBits">The size of the key in bits (the modulus of an RSA key, the field of an elliptic curve), or <see langword="null"/> when it is not known.</param>
/// <param name="Curve">The curve of an ECDSA key (<c>P-256</c>), or <see langword="null"/>.</param>
/// <param name="Names">The DNS names and IP addresses that the certificate lists for its owner, at most <see cref="MaxListedNames"/> of them.</param>
/// <param name="NameCount">How many names the certificate lists in all.</param>
/// <param name="IsCertificateAuthority">True when the certificate says that it may sign other certificates.</param>
/// <param name="IsSelfIssued">True when subject and issuer are the same name, written in the same way byte for byte (a name that reads the same but is written in another encoding is not taken for it): the mark of a root, and of a certificate that somebody made for themselves. It does not say that the signature is valid.</param>
/// <param name="KeyUsages">What the key may be used for, from the key usage extension (empty when the certificate has none).</param>
/// <param name="ExtendedKeyUsages">What the certificate may be used for, from the extended key usage extension (<c>serverAuth</c>, <c>clientAuth</c>, ...; empty when it has none).</param>
public sealed record TlsCertificateInfo(
	string Subject,
	string Issuer,
	string SerialNumber,
	DateTimeOffset NotBefore,
	DateTimeOffset NotAfter,
	string FingerprintSha256,
	string FingerprintSha256Hex,
	string SignatureAlgorithm,
	string PublicKeyAlgorithm,
	int? PublicKeyBits,
	string? Curve,
	IReadOnlyList<string> Names,
	int NameCount,
	bool IsCertificateAuthority,
	bool IsSelfIssued,
	IReadOnlyList<string> KeyUsages,
	IReadOnlyList<string> ExtendedKeyUsages)
{
	/// <summary>The most names that are listed: a certificate may carry thousands, and a window shows tens.</summary>
	public const int MaxListedNames = 64;

	private const int MaxTextLength = 512;

	private static readonly Dictionary<string, string> SignatureAlgorithms = new(StringComparer.Ordinal)
	{
		["1.2.840.113549.1.1.5"] = "sha1WithRSAEncryption",
		["1.2.840.113549.1.1.11"] = "sha256WithRSAEncryption",
		["1.2.840.113549.1.1.12"] = "sha384WithRSAEncryption",
		["1.2.840.113549.1.1.13"] = "sha512WithRSAEncryption",
		["1.2.840.113549.1.1.10"] = "rsassaPss",
		["1.2.840.10045.4.1"] = "ecdsa-with-SHA1",
		["1.2.840.10045.4.3.2"] = "ecdsa-with-SHA256",
		["1.2.840.10045.4.3.3"] = "ecdsa-with-SHA384",
		["1.2.840.10045.4.3.4"] = "ecdsa-with-SHA512",
		["1.3.101.112"] = "ED25519",
		["1.3.101.113"] = "ED448",
	};

	private static readonly Dictionary<string, string> Curves = new(StringComparer.Ordinal)
	{
		["1.2.840.10045.3.1.7"] = "P-256",
		["1.3.132.0.34"] = "P-384",
		["1.3.132.0.35"] = "P-521",
	};

	private static readonly Dictionary<string, string> ExtendedUsages = new(StringComparer.Ordinal)
	{
		["1.3.6.1.5.5.7.3.1"] = "serverAuth",
		["1.3.6.1.5.5.7.3.2"] = "clientAuth",
		["1.3.6.1.5.5.7.3.3"] = "codeSigning",
		["1.3.6.1.5.5.7.3.4"] = "emailProtection",
		["1.3.6.1.5.5.7.3.8"] = "timeStamping",
		["1.3.6.1.5.5.7.3.9"] = "OCSPSigning",
		["2.5.29.37.0"] = "anyExtendedKeyUsage",
	};

	/// <summary>Reads what a person needs from a certificate. A certificate is data that a server chose: a part that cannot be read is left out, and the rest is still reported.</summary>
	internal static TlsCertificateInfo From(X509Certificate2 certificate)
	{
		ArgumentNullException.ThrowIfNull(certificate);

		IReadOnlyList<string> names = TlsServerName.ListNames(certificate);
		(string algorithm, int? bits, string? curve) = DescribePublicKey(certificate);

		return new TlsCertificateInfo(
			ToolText.Sanitize(certificate.Subject, MaxTextLength),
			ToolText.Sanitize(certificate.Issuer, MaxTextLength),
			certificate.SerialNumber,
			new DateTimeOffset(certificate.NotBefore.ToUniversalTime(), TimeSpan.Zero),
			new DateTimeOffset(certificate.NotAfter.ToUniversalTime(), TimeSpan.Zero),
			TlsCertificateFingerprint.Compute(certificate.RawDataMemory.Span),
			TlsCertificateFingerprint.ToHexForDisplay(certificate.RawDataMemory.Span),
			NameOf(certificate.SignatureAlgorithm, SignatureAlgorithms),
			algorithm,
			bits,
			curve,
			[.. names.Take(MaxListedNames).Select(static name => ToolText.Sanitize(name, MaxTextLength))],
			names.Count,
			IsAuthority(certificate),
			certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData),
			ReadKeyUsages(certificate),
			ReadExtendedKeyUsages(certificate));
	}

	private static string NameOf(Oid? oid, Dictionary<string, string> known)
	{
		string? value = oid?.Value;

		if (string.IsNullOrEmpty(value))
			return string.Empty;

		return known.TryGetValue(value, out string? name) ? name : ToolText.Sanitize(value, 128);
	}

	private static (string Algorithm, int? Bits, string? Curve) DescribePublicKey(X509Certificate2 certificate)
	{
		string oid = certificate.PublicKey.Oid.Value ?? string.Empty;

		try
		{
			switch (oid)
			{
				case "1.2.840.113549.1.1.1":
					using (RSA? rsa = certificate.GetRSAPublicKey())
						return ("RSA", rsa?.KeySize, null);

				case "1.2.840.10045.2.1":
					using (ECDsa? ecdsa = certificate.GetECDsaPublicKey())
					{
						if (ecdsa is null)
							return ("ECDSA", null, null);

						ECCurve curve = ecdsa.ExportParameters(includePrivateParameters: false).Curve;

						return ("ECDSA", ecdsa.KeySize, curve.IsNamed ? NameOf(curve.Oid, Curves) : "explicit parameters");
					}

				case "1.3.101.112":
					return ("Ed25519", 256, null);

				case "1.3.101.113":
					return ("Ed448", 456, null);
			}
		}
		catch (Exception ex) when (ex is CryptographicException or AsnContentException or NotSupportedException)
		{
			// A key that this platform cannot read is still named by its algorithm below.
		}

		return (ToolText.Sanitize(oid, 128), null, null);
	}

	private static bool IsAuthority(X509Certificate2 certificate)
	{
		try
		{
			foreach (X509Extension extension in certificate.Extensions)
			{
				if (extension.Oid?.Value is "2.5.29.19")
					return (extension as X509BasicConstraintsExtension ?? new X509BasicConstraintsExtension(extension, extension.Critical)).CertificateAuthority;
			}
		}
		catch (Exception ex) when (ex is CryptographicException or AsnContentException)
		{
			// An extension that cannot be read does not make the certificate an authority.
		}

		return false;
	}

	private static IReadOnlyList<string> ReadKeyUsages(X509Certificate2 certificate)
	{
		try
		{
			foreach (X509Extension extension in certificate.Extensions)
			{
				if (extension.Oid?.Value is not "2.5.29.15")
					continue;

				X509KeyUsageFlags usages = (extension as X509KeyUsageExtension ?? new X509KeyUsageExtension(extension, extension.Critical)).KeyUsages;

				return [.. Enum.GetValues<X509KeyUsageFlags>().Where(flag => flag is not X509KeyUsageFlags.None && usages.HasFlag(flag)).Select(static flag => flag.ToString())];
			}
		}
		catch (Exception ex) when (ex is CryptographicException or AsnContentException)
		{
			// Left out: see From.
		}

		return [];
	}

	private static IReadOnlyList<string> ReadExtendedKeyUsages(X509Certificate2 certificate)
	{
		try
		{
			foreach (X509Extension extension in certificate.Extensions)
			{
				if (extension.Oid?.Value is not "2.5.29.37")
					continue;

				X509EnhancedKeyUsageExtension usages = extension as X509EnhancedKeyUsageExtension ?? new X509EnhancedKeyUsageExtension(extension, extension.Critical);

				return [.. usages.EnhancedKeyUsages.Cast<Oid>().Select(static oid => NameOf(oid, ExtendedUsages))];
			}
		}
		catch (Exception ex) when (ex is CryptographicException or AsnContentException)
		{
			// Left out: see From.
		}

		return [];
	}
}
