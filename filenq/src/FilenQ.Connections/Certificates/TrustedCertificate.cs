// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers;
using System.Globalization;
using System.Text;
using FilenQ.Connections.HostKeys;

namespace FilenQ.Connections.Certificates;

/// <summary>
/// The certificate of a TLS server that a person decided to trust for one server (a host and a port), as it was shown to them: what it is called, until when it is valid and,
/// above all, its fingerprint. The certificate itself is not kept: a connection is accepted by the fingerprint, and a server has one trusted certificate at a time.
/// </summary>
public sealed record TrustedCertificate
{
	/// <summary>The longest subject that is kept. A certificate may describe its owner in more words than anyone reads, and a file that holds them is not for storing them.</summary>
	public const int MaxSubjectLength = 512;

	/// <param name="host">The server the certificate was trusted for.</param>
	/// <param name="fingerprintSha256">The fingerprint: <c>SHA256:</c> and 43 characters of unpadded base64, the same way the fingerprints of SSH host keys are written.</param>
	/// <param name="subject">Who the certificate is for, as text for a person; see <see cref="SanitizeSubject"/> for text that comes from a certificate.</param>
	/// <param name="notAfterUtc">The end of the validity of the certificate. A pinned certificate is accepted after it, which is why it is worth showing.</param>
	/// <param name="addedAtUtc">When the person decided to trust it.</param>
	/// <exception cref="ArgumentException">The fingerprint is not a fingerprint, or the subject is too long or holds a character that cannot be shown safely.</exception>
	public TrustedCertificate(HostEndpoint host, string fingerprintSha256, string subject, DateTimeOffset notAfterUtc, DateTimeOffset addedAtUtc)
	{
		ArgumentNullException.ThrowIfNull(host);
		ArgumentNullException.ThrowIfNull(fingerprintSha256);
		ArgumentNullException.ThrowIfNull(subject);

		if (!CertificateFingerprint.IsValid(fingerprintSha256))
			throw new ArgumentException("The fingerprint must be 'SHA256:' and 43 characters of unpadded base64.", nameof(fingerprintSha256));

		if (subject.Length > MaxSubjectLength)
			throw new ArgumentException($"The subject must not be longer than {MaxSubjectLength} characters.", nameof(subject));

		if (HasUnsafeCharacter(subject))
			throw new ArgumentException("The subject must not contain a control character, a line break, a character that changes the direction of the text or half of a character.", nameof(subject));

		Host = host;
		FingerprintSha256 = fingerprintSha256;
		Subject = subject;
		NotAfterUtc = notAfterUtc.ToUniversalTime();
		AddedAtUtc = addedAtUtc.ToUniversalTime();
	}

	public HostEndpoint Host { get; }

	public string FingerprintSha256 { get; }

	public string Subject { get; }

	public DateTimeOffset NotAfterUtc { get; }

	public DateTimeOffset AddedAtUtc { get; }

	/// <summary>
	/// Makes the subject of a certificate fit to be kept and shown: a server chooses what its certificate says, and a line break, a control character or a character that
	/// reverses the direction of the text could make a dialog or a file say something else than it does. Such characters (and half of a character) become <c>?</c>, a text
	/// that is too long is cut and ends in an ellipsis, and the spaces around it go.
	/// </summary>
	public static string SanitizeSubject(string? subject)
	{
		if (string.IsNullOrWhiteSpace(subject))
			return string.Empty;

		StringBuilder builder = new(Math.Min(subject.Length, MaxSubjectLength));
		ReadOnlySpan<char> text = subject.AsSpan().Trim();

		while (!text.IsEmpty)
		{
			bool usable = Rune.DecodeFromUtf16(text, out Rune rune, out int consumed) is OperationStatus.Done && !IsUnsafe(rune);

			_ = usable ? builder.Append(text[..consumed]) : builder.Append('?');
			text = text[consumed..];
		}

		if (builder.Length <= MaxSubjectLength)
			return builder.ToString();

		// A cut must not split a pair of surrogates, which would leave half of a character.
		int length = MaxSubjectLength - 1;

		if (char.IsHighSurrogate(builder[length - 1]))
			length--;

		builder.Length = length;

		return builder.Append('\u2026').ToString();
	}

	private static bool HasUnsafeCharacter(ReadOnlySpan<char> text)
	{
		while (!text.IsEmpty)
		{
			if (Rune.DecodeFromUtf16(text, out Rune rune, out int consumed) is not OperationStatus.Done || IsUnsafe(rune))
				return true;

			text = text[consumed..];
		}

		return false;
	}

	private static bool IsUnsafe(Rune rune)
		=> Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
}

/// <summary>The fingerprint of a certificate as it is written in profiles, in the file of trusted certificates and in the dialogs: <c>SHA256:</c> and 43 characters of unpadded base64.</summary>
internal static class CertificateFingerprint
{
	private const string Prefix = "SHA256:";
	private const int DigestLength = 43;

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
}
