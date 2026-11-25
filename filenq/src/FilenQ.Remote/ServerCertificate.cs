// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.Certificates;
using FilenQ.Ftp;

namespace FilenQ.Remote;

/// <summary>What this computer finds wrong with the certificate of a server. Several can apply to one certificate; a certificate without any is accepted without a question.</summary>
[Flags]
public enum CertificateProblems
{
	None = 0,

	/// <summary>The certificate is self-signed, or signed by an authority that this computer does not know (or, for a login that names the certificate of its authority, not by that authority).</summary>
	UnknownAuthority = 1,

	/// <summary>The certificate does not list the name of the server that was connected to.</summary>
	NameMismatch = 2,

	/// <summary>The certificate has expired or is not valid yet.</summary>
	OutsideValidity = 4,

	/// <summary>Another defect of the certificate or of its chain.</summary>
	Untrustworthy = 8,
}

/// <summary>
/// A certificate as a person decides about it: who it is for, who vouched for it, until when it is valid and its fingerprint, which is what to compare with what the
/// administrator of the server says. Every text is made safe to show: a server chooses what its certificate says, and a line break or a control character in it must
/// not make a dialog say something else than it does.
/// </summary>
/// <param name="Subject">Who the certificate is for.</param>
/// <param name="Issuer">Who signed it (the same as the subject for a certificate that signed itself).</param>
/// <param name="FingerprintSha256">The fingerprint, written as <c>SHA256:</c> and 43 characters of unpadded base64, like the fingerprints of host keys.</param>
/// <param name="NotBefore">The start of its validity.</param>
/// <param name="NotAfter">The end of its validity.</param>
/// <param name="Names">The names and addresses that the certificate lists for its owner, at most <see cref="MaxNames"/>.</param>
public sealed record ServerCertificate(string Subject, string Issuer, string FingerprintSha256, DateTimeOffset NotBefore, DateTimeOffset NotAfter, IReadOnlyList<string> Names)
{
	/// <summary>The most names that are passed on. A certificate may list a thousand of them; a person reads a few, and the first ones decide.</summary>
	public const int MaxNames = 32;

	internal static ServerCertificate From(FtpCertificateInfo certificate)
	{
		ArgumentNullException.ThrowIfNull(certificate);

		return new ServerCertificate(
			TrustedCertificate.SanitizeSubject(certificate.Subject),
			TrustedCertificate.SanitizeSubject(certificate.Issuer),
			certificate.FingerprintSha256,
			certificate.NotBefore,
			certificate.NotAfter,
			[.. certificate.Names.Take(MaxNames).Select(static name => TrustedCertificate.SanitizeSubject(name))]);
	}

	internal static CertificateProblems Describe(FtpCertificateProblems problems)
	{
		CertificateProblems result = CertificateProblems.None;

		if (problems.HasFlag(FtpCertificateProblems.UnknownAuthority))
			result |= CertificateProblems.UnknownAuthority;

		if (problems.HasFlag(FtpCertificateProblems.NameMismatch))
			result |= CertificateProblems.NameMismatch;

		if (problems.HasFlag(FtpCertificateProblems.OutsideValidity))
			result |= CertificateProblems.OutsideValidity;

		if (problems.HasFlag(FtpCertificateProblems.Untrustworthy))
			result |= CertificateProblems.Untrustworthy;

		return result;
	}
}

/// <summary>
/// The certificates in question when a connection was refused because of one: what the server presented, and what was trusted or pinned for it instead.
/// </summary>
/// <param name="Presented">The certificate that the server presented; <see langword="null"/> when none could be read.</param>
/// <param name="Trusted">For a certificate that has changed: the one that the person trusted for the server.</param>
/// <param name="PinnedFingerprint">For a certificate that does not match the pin of the login: the fingerprint that the login names.</param>
public sealed record CertificateVerdict(ServerCertificate? Presented, TrustedCertificate? Trusted, string? PinnedFingerprint);
