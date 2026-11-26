// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using FilenQ.TestSupport;

namespace FilenQ.NetworkTools.Tests;

/// <summary>What <c>openssl x509</c> says about a certificate: a reading of it that shares no code with .NET.</summary>
internal sealed partial record OpenSslCertificate(
	string Serial,
	string Fingerprint,
	DateTimeOffset NotBefore,
	DateTimeOffset NotAfter,
	string SignatureAlgorithm,
	int? KeyBits,
	string? Curve,
	bool IsAuthority,
	IReadOnlyList<string> Names)
{
	public static async Task<OpenSslCertificate> ReadAsync(string openssl, X509Certificate2 certificate, CancellationToken cancellationToken)
	{
		DirectoryInfo directory = Directory.CreateTempSubdirectory("filenq-openssl-");

		try
		{
			string path = Path.Combine(directory.FullName, "certificate.pem");

			await File.WriteAllTextAsync(path, certificate.ExportCertificatePem(), cancellationToken).ConfigureAwait(false);

			string fields = await ManagedProcess.RunAsync(openssl, ["x509", "-in", path, "-noout", "-serial", "-fingerprint", "-sha256", "-startdate", "-enddate"], TimeSpan.FromSeconds(30)).ConfigureAwait(false);
			string text = await ManagedProcess.RunAsync(openssl, ["x509", "-in", path, "-noout", "-text"], TimeSpan.FromSeconds(30)).ConfigureAwait(false);

			return Parse(fields, text);
		}
		finally
		{
			directory.Delete(recursive: true);
		}
	}

	private static OpenSslCertificate Parse(string fields, string text)
	{
		Match bits = KeyBitsPattern().Match(text);
		Match curve = CurvePattern().Match(text);

		return new OpenSslCertificate(
			Required(SerialPattern(), fields, "serial"),
			Required(FingerprintPattern(), fields, "fingerprint"),
			ParseDate(Required(NotBeforePattern(), fields, "notBefore")),
			ParseDate(Required(NotAfterPattern(), fields, "notAfter")),
			Required(SignaturePattern(), text, "signature algorithm"),
			bits.Success ? int.Parse(bits.Groups[1].Value, CultureInfo.InvariantCulture) : null,
			curve.Success ? curve.Groups[1].Value : null,
			text.Contains("CA:TRUE", StringComparison.Ordinal),
			ParseNames(text));
	}

	private static string Required(Regex pattern, string text, string what)
	{
		Match match = pattern.Match(text);

		return match.Success ? match.Groups[1].Value : throw new InvalidOperationException($"openssl did not print the {what}:{Environment.NewLine}{text}");
	}

	private static DateTimeOffset ParseDate(string text)
		=> DateTimeOffset.ParseExact(text, "MMM d HH:mm:ss yyyy 'GMT'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AllowInnerWhite);

	private static List<string> ParseNames(string text)
	{
		Match line = NamesPattern().Match(text);

		if (!line.Success)
			return [];

		List<string> names = [];

		foreach (string entry in line.Groups[1].Value.Split(", ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
		{
			if (entry.StartsWith("DNS:", StringComparison.Ordinal))
				names.Add(entry["DNS:".Length..]);
			else if (entry.StartsWith("IP Address:", StringComparison.Ordinal))
				names.Add(IPAddress.Parse(entry["IP Address:".Length..]).ToString());
		}

		return names;
	}

	[GeneratedRegex(@"(?im)^serial=([0-9A-F]+)\s*$")]
	private static partial Regex SerialPattern();

	[GeneratedRegex(@"(?im)fingerprint=([0-9A-F:]+)\s*$")]
	private static partial Regex FingerprintPattern();

	[GeneratedRegex(@"(?im)^notBefore=(.+?)\s*$")]
	private static partial Regex NotBeforePattern();

	[GeneratedRegex(@"(?im)^notAfter=(.+?)\s*$")]
	private static partial Regex NotAfterPattern();

	[GeneratedRegex(@"(?m)^\s*Signature Algorithm: (\S+)\s*$")]
	private static partial Regex SignaturePattern();

	[GeneratedRegex(@"Public-Key: \((\d+) bit\)")]
	private static partial Regex KeyBitsPattern();

	[GeneratedRegex(@"NIST CURVE: (\S+)")]
	private static partial Regex CurvePattern();

	[GeneratedRegex(@"X509v3 Subject Alternative Name:[^\r\n]*\r?\n\s*([^\r\n]+)")]
	private static partial Regex NamesPattern();
}
