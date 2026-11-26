// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;

namespace FilenQ.Ftp;

/// <summary>What is wrong with the certificate a server presented. Empty when nothing is.</summary>
[Flags]
public enum FtpCertificateProblems
{
	None = 0,

	/// <summary>The server presented no certificate.</summary>
	NotPresented = 1,

	/// <summary>The certificate does not lead to an authority that is trusted: it is self-signed, or signed by an authority that this computer (or the root certificate that was configured) does not know.</summary>
	UnknownAuthority = 2,

	/// <summary>The certificate does not name the server that was connected to. Only the names it lists count; its common name is ignored, as in every browser.</summary>
	NameMismatch = 4,

	/// <summary>The certificate has expired or is not valid yet.</summary>
	OutsideValidity = 8,

	/// <summary>Another defect of the certificate or its chain: a signature that does not verify, a certificate that may not be used for a server, a name constraint that is violated.</summary>
	Untrustworthy = 16,

	/// <summary>A data connection was answered with another certificate than the control connection. One server has one certificate; anything else is not accepted.</summary>
	NotTheControlCertificate = 32,

	/// <summary>The connection accepts only a certificate that was pinned (<see cref="FtpConnectionOptions.RequirePinnedCertificate"/>) and this one was not; its chain and its names were not looked at.</summary>
	NotPinned = 64,
}

/// <summary>A certificate as a person decides about it: who it is for, who vouched for it and its fingerprint. Nothing of it is secret.</summary>
/// <param name="Subject">The distinguished name of the owner.</param>
/// <param name="Issuer">The distinguished name of who signed it (the same as the subject for a self-signed certificate).</param>
/// <param name="FingerprintSha256">The SHA-256 digest of the certificate, written as <c>SHA256:</c> and unpadded base64 (<see cref="FtpCertificateFingerprint"/>).</param>
/// <param name="NotBefore">The start of its validity.</param>
/// <param name="NotAfter">The end of its validity.</param>
/// <param name="Names">The DNS names and IP addresses the certificate lists for its owner.</param>
public sealed record FtpCertificateInfo(string Subject, string Issuer, string FingerprintSha256, DateTimeOffset NotBefore, DateTimeOffset NotAfter, IReadOnlyList<string> Names)
{
	internal static FtpCertificateInfo From(X509Certificate2 certificate)
	{
		ArgumentNullException.ThrowIfNull(certificate);

		return new FtpCertificateInfo(
			certificate.Subject,
			certificate.Issuer,
			FtpCertificateFingerprint.Compute(certificate.RawDataMemory.Span),
			new DateTimeOffset(certificate.NotBefore.ToUniversalTime(), TimeSpan.Zero),
			new DateTimeOffset(certificate.NotAfter.ToUniversalTime(), TimeSpan.Zero),
			FtpServerName.ListNames(certificate));
	}
}

/// <summary>
/// The fingerprint of a certificate: the SHA-256 digest of its DER encoding, written like the fingerprints of SSH host keys (<c>SHA256:</c> and 43
/// characters of unpadded base64), so that the two kinds of pin look alike and are compared the same way. A pin names one certificate, not a name and not a key:
/// a server that renews its certificate needs a new pin.
/// </summary>
public static partial class FtpCertificateFingerprint
{
	public const string Prefix = "SHA256:";

	public static string Compute(ReadOnlySpan<byte> certificate)
	{
		if (certificate.IsEmpty)
			throw new ArgumentException("The certificate has no data.", nameof(certificate));

		Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
		SHA256.HashData(certificate, digest);

		return Prefix + Convert.ToBase64String(digest).TrimEnd('=');
	}

	public static string Compute(X509Certificate certificate)
	{
		ArgumentNullException.ThrowIfNull(certificate);

		return Compute(certificate.GetRawCertData());
	}

	/// <summary>True for a well-formed fingerprint (<c>SHA256:</c> and 43 characters of unpadded base64).</summary>
	public static bool IsValid(string? value)
		=> value is not null && ValidShape().IsMatch(value);

	/// <summary>The digest in the form that certificate dialogs show: pairs of upper-case hexadecimal digits separated by colons. Only for display; pins use <see cref="Compute(ReadOnlySpan{byte})"/>.</summary>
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

	// \z and not $: $ also matches before a final line feed, and a pin with a line feed at its end would be "valid" yet never equal to a computed fingerprint.
	[GeneratedRegex("^SHA256:[A-Za-z0-9+/]{43}\\z", RegexOptions.CultureInvariant)]
	private static partial Regex ValidShape();
}
