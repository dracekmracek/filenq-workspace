// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Security.Cryptography;
using FilenQ.Connections.Certificates;
using FilenQ.Connections.HostKeys;

namespace FilenQ.Connections.Tests;

/// <summary>Synthetic fingerprints and trusted certificates for pure logic tests. None of them is the certificate of a real server.</summary>
internal static class TestCertificateData
{
	public static readonly DateTimeOffset Added = new(2026, 11, 20, 10, 11, 12, TimeSpan.Zero);

	public static readonly DateTimeOffset NotAfter = new(2027, 5, 1, 0, 0, 0, TimeSpan.Zero);

	/// <summary>A fingerprint in the form the libraries write: the same number gives the same fingerprint, another number another one.</summary>
	public static string Fingerprint(int seed)
		=> "SHA256:" + Convert.ToBase64String(SHA256.HashData(BitConverter.GetBytes(seed))).TrimEnd('=');

	/// <summary>The same fingerprint with the case of every letter of the digest swapped: still a fingerprint, and another digest.</summary>
	public static string WithOtherCase(string fingerprint)
		=> "SHA256:" + string.Concat(fingerprint["SHA256:".Length..].Select(character => char.IsUpper(character) ? char.ToLowerInvariant(character) : char.ToUpperInvariant(character)));

	public static TrustedCertificate Trusted(HostEndpoint host, int seed = 1, string subject = "CN=ftp.example.test", DateTimeOffset? addedAtUtc = null, DateTimeOffset? notAfterUtc = null)
		=> new(host, Fingerprint(seed), subject, notAfterUtc ?? NotAfter, addedAtUtc ?? Added);
}
