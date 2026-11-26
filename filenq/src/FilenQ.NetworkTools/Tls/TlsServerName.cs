// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Formats.Asn1;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FilenQ.NetworkTools.Tls;

/// <summary>
/// Whether a certificate is for the server that was connected to. The names that count are the ones in the Subject Alternative Name extension, as RFC 6125 asks and as every browser
/// does: the common name of the subject is never looked at, so a certificate that has none of the right names cannot be saved by a matching common name. A server reached by an IP address
/// needs that address among the IP entries of the extension. The rules are those of <c>FilenQ.Ftp</c>, written again here so that this library needs nothing but the class library;
/// a test in the FTP tests compares the two on the same inputs.
/// </summary>
internal static class TlsServerName
{
	/// <summary>
	/// The DNS names and the IP addresses (as text) that the certificate lists, in the order it lists them, DNS names first. A server chooses every byte of its certificate,
	/// so an extension that cannot be read lists no names and is not an error.
	/// </summary>
	public static IReadOnlyList<string> ListNames(X509Certificate2 certificate)
	{
		ArgumentNullException.ThrowIfNull(certificate);

		try
		{
			X509SubjectAlternativeNameExtension? extension = FindExtension(certificate);

			if (extension is null)
				return [];

			List<string> names = [.. extension.EnumerateDnsNames()];

			foreach (IPAddress address in extension.EnumerateIPAddresses())
				names.Add(address.ToString());

			return names;
		}
		catch (Exception ex) when (ex is CryptographicException or AsnContentException)
		{
			return [];
		}
	}

	/// <summary>True when <paramref name="certificate"/> lists <paramref name="serverName"/> (a DNS name or an IP address) among its names.</summary>
	public static bool Matches(X509Certificate2 certificate, string serverName)
	{
		ArgumentNullException.ThrowIfNull(certificate);
		ArgumentNullException.ThrowIfNull(serverName);

		string host = Normalize(serverName);

		if (host.Length is 0)
			return false;

		try
		{
			X509SubjectAlternativeNameExtension? extension = FindExtension(certificate);

			if (extension is null)
				return false;

			if (IPAddress.TryParse(host, out IPAddress? address))
			{
				foreach (IPAddress listed in extension.EnumerateIPAddresses())
				{
					if (listed.Equals(address))
						return true;
				}

				// An address is never matched against a DNS name: a certificate for "10.0.0.1" written as a name would be the certificate of whoever registered it.
				return false;
			}

			foreach (string pattern in extension.EnumerateDnsNames())
			{
				if (MatchesPattern(pattern, host))
					return true;
			}

			return false;
		}
		catch (Exception ex) when (ex is CryptographicException or AsnContentException)
		{
			// An extension that cannot be read names nobody.
			return false;
		}
	}

	/// <summary>
	/// A pattern matches a host name when the labels are equal (ignoring case), or when the pattern's first label is a lone <c>*</c> and the rest of the labels are equal:
	/// it stands for exactly one label, never for part of one, and it is not accepted where nothing but a top-level label would follow it (<c>*.com</c>).
	/// </summary>
	internal static bool MatchesPattern(string pattern, string host)
	{
		string normalizedPattern = Normalize(pattern);
		string normalizedHost = Normalize(host);

		if (normalizedPattern.Length is 0 || normalizedHost.Length is 0)
			return false;

		string[] patternLabels = normalizedPattern.Split('.');
		string[] hostLabels = normalizedHost.Split('.');

		if (patternLabels.Length != hostLabels.Length)
			return false;

		for (int i = 0; i < patternLabels.Length; i++)
		{
			string label = patternLabels[i];

			if (label.Length is 0 || hostLabels[i].Length is 0)
				return false;

			if (label.Contains('*', StringComparison.Ordinal))
			{
				if (i != 0 || label != "*" || patternLabels.Length < 3)
					return false;

				continue;
			}

			if (!string.Equals(label, hostLabels[i], StringComparison.OrdinalIgnoreCase))
				return false;
		}

		return true;
	}

	/// <summary>Removes the brackets of an IPv6 literal and the dot at the end of a fully qualified name, and the white space around.</summary>
	internal static string Normalize(string name)
	{
		string value = name.Trim();

		if (value.Length > 2 && value[0] is '[' && value[^1] is ']')
			value = value[1..^1];

		return value.TrimEnd('.');
	}

	private static X509SubjectAlternativeNameExtension? FindExtension(X509Certificate2 certificate)
	{
		foreach (X509Extension extension in certificate.Extensions)
		{
			if (extension.Oid?.Value is "2.5.29.17")
				return extension as X509SubjectAlternativeNameExtension ?? new X509SubjectAlternativeNameExtension(extension.RawData, extension.Critical);
		}

		return null;
	}
}
