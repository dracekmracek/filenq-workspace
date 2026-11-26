// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FilenQ.NetworkTools.Tls;

namespace FilenQ.Ftp.Tests;

/// <summary>
/// The rules that decide whether the certificate of a TLS server is accepted exist twice: in <c>FtpCertificateValidator</c> (FTPS) and in <c>TlsCertificateValidator</c> (the network tools), because each
/// library stands alone. Two copies of a security rule drift apart unnoticed, so this compares them on the same inputs: any difference is a defect in one of them.
/// </summary>
[TestClass]
public sealed class TlsRulesParityTests
{
	private static readonly string[] Names =
	[
		"app.test.local", "APP.test.LOCAL", " app.test.local ", "app.test.local.", "web.svc.test.local", "a.b.svc.test.local", "svc.test.local", "mixed.case.test", "127.0.0.1", "127.0.0.2",
		"::1", "[::1]", "2001:db8::1", "[2001:db8::1]", "localhost", ".", "a", "app..test.local", "*.svc.test.local", "*",
	];

	private static string Describe(string what, params object?[] parts)
		=> $"{what}: {string.Join(" | ", parts.Select(static part => part?.ToString() ?? "null"))}";

	private static (bool Accepted, int Problems, string Detail) Ftp(FtpCertificateValidator validator, X509Certificate2 certificate)
	{
		FtpCertificateVerdict verdict = validator.Evaluate(certificate, null, isDataConnection: false);

		return (verdict.Accepted, (int)verdict.Problems, string.Empty);
	}

	private static (bool Accepted, int Problems, string Detail) Tls(TlsCertificateValidator validator, X509Certificate2 certificate)
	{
		TlsCertificateVerdict verdict = validator.Evaluate(certificate, null);

		return (verdict.Accepted, (int)verdict.Problems, string.Empty);
	}

	[TestMethod]
	public void The_two_validators_agree_on_the_trust_of_chains_pins_validity_and_purpose()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("Parity Authority");
		using X509Certificate2 other = TestCertificates.CreateAuthority("Parity Other Authority");
		using X509Certificate2 intermediate = TestCertificates.CreateIntermediateAuthority(authority, "Parity Intermediate");

		DateTimeOffset now = DateTimeOffset.UtcNow;

		(string Label, X509Certificate2 Certificate)[] certificates =
		[
			("valid", TestCertificates.CreateLeaf(authority, "valid", ["app.test.local"])),
			("expired", TestCertificates.CreateLeaf(authority, "expired", ["app.test.local"], notBefore: now.AddDays(-20), notAfter: now.AddDays(-1))),
			("not yet valid", TestCertificates.CreateLeaf(authority, "early", ["app.test.local"], notBefore: now.AddDays(1), notAfter: now.AddDays(5))),
			("client only", TestCertificates.CreateLeaf(authority, "client", ["app.test.local"], serverAuthentication: false)),
			("no names", TestCertificates.CreateLeaf(authority, "app.test.local")),
			("name with a final dot", TestCertificates.CreateLeaf(authority, "dotted", ["app.test.local."])),
			("wildcard name with a final dot", TestCertificates.CreateLeaf(authority, "dotted wildcard", ["*.svc.test.local."])),
			("another authority", TestCertificates.CreateLeaf(other, "foreign", ["app.test.local"])),
			("intermediate not sent", TestCertificates.CreateLeaf(intermediate, "via", ["app.test.local"])),
			("the authority itself", TestCertificates.PublicPart(authority)),
		];

		try
		{
			X509Certificate2[][] rootSets = [[TestCertificates.PublicPart(authority)], [TestCertificates.PublicPart(other)], []];
			DateTimeOffset[] clocks = [now, now.AddDays(100), now.AddDays(-40)];
			int compared = 0;

			foreach ((string label, X509Certificate2 certificate) in certificates)
			{
				string own = FtpCertificateFingerprint.Compute(certificate.RawData);
				string another = FtpCertificateFingerprint.Compute(certificates[0].Certificate.RawData);

				Assert.AreEqual(own, TlsCertificateFingerprint.Compute(certificate.RawData), $"The fingerprint of '{label}' differs.");

				string[][] pinSets = [[], [own], [another]];

				foreach (X509Certificate2[] roots in rootSets)
				{
					foreach (string[] pins in pinSets)
					{
						foreach (bool requirePinned in new[] { false, true })
						{
							foreach (DateTimeOffset clock in clocks)
							{
								FixedTimeProvider time = new(clock);

								(bool Accepted, int Problems, string Detail) ftp = Ftp(new FtpCertificateValidator("app.test.local", roots, pins, time, requirePinned), certificate);
								(bool Accepted, int Problems, string Detail) tls = Tls(new TlsCertificateValidator("app.test.local", roots, pins, time, requirePinned), certificate);

								string where = Describe("case", label, $"roots={roots.Length}", $"pins={pins.Length} ({(pins.Length is 1 ? (pins[0] == own ? "own" : "other") : "-")})", $"requirePinned={requirePinned}", $"clock={(clock - now).TotalDays:0} days");

								Assert.AreEqual(ftp.Accepted, tls.Accepted, $"Accepted differs. {where}");
								Assert.AreEqual(ftp.Problems, tls.Problems, $"Problems differ (FTP {(FtpCertificateProblems)ftp.Problems}, TLS {(TlsCertificateProblems)tls.Problems}). {where}");

								compared++;
							}
						}
					}
				}
			}

			Assert.AreEqual(certificates.Length * 3 * 3 * 2 * 3, compared);
		}
		finally
		{
			foreach ((string _, X509Certificate2 certificate) in certificates)
				certificate.Dispose();
		}
	}

	[TestMethod]
	public void The_two_validators_agree_on_which_names_a_certificate_has_and_which_names_it_matches()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("Parity Authority");
		using X509Certificate2 listed = TestCertificates.CreateLeaf(authority, "x", ["app.test.local", "*.svc.test.local", "Mixed.Case.Test"], [IPAddress.Loopback, IPAddress.IPv6Loopback, IPAddress.Parse("2001:db8::1")]);
		using X509Certificate2 lookalike = TestCertificates.CreateLeaf(authority, "x", ["127.0.0.1", "*.0.0.1"]);
		using X509Certificate2 onlyCommonName = TestCertificates.CreateLeaf(authority, "app.test.local");

		X509Certificate2[] roots = [TestCertificates.PublicPart(authority)];
		int compared = 0;

		foreach ((string label, X509Certificate2 certificate) in new[] { ("listed", listed), ("lookalike", lookalike), ("only a common name", onlyCommonName) })
		{
			CollectionAssert.AreEqual(FtpServerName.ListNames(certificate).ToArray(), TlsServerName.ListNames(certificate).ToArray(), $"The names of '{label}' differ.");

			foreach (string name in Names)
			{
				Assert.AreEqual(FtpServerName.Matches(certificate, name), TlsServerName.Matches(certificate, name), Describe("Matches differs", label, $"'{name}'"));

				if (string.IsNullOrWhiteSpace(name))
					continue;

				(bool Accepted, int Problems, string Detail) ftp = Ftp(new FtpCertificateValidator(name, roots, null), certificate);
				(bool Accepted, int Problems, string Detail) tls = Tls(new TlsCertificateValidator(name, roots, null), certificate);

				Assert.AreEqual(ftp.Accepted, tls.Accepted, Describe("Accepted differs", label, $"'{name}'"));
				Assert.AreEqual(ftp.Problems, tls.Problems, Describe("Problems differ", label, $"'{name}'"));

				compared++;
			}
		}

		Assert.IsGreaterThan(50, compared);
	}

	[TestMethod]
	public void The_two_rules_for_patterns_and_for_writing_a_name_give_the_same_answers()
	{
		string[] patterns = ["app.test.local", "APP.Test.Local", "*.test.local", "*.local", "*.com", "*", "a*.test.local", "app.*.local", "*.*.local", "*.test", ".test.local", "app.test.local.", "[::1]", "::1", "127.0.0.1", "*.0.0.1", string.Empty, " "];
		string[] hosts = [.. Names, "test.local", "x.test.local", "a.b.local", "example.com", "app.test.local.evil.example"];

		foreach (string pattern in patterns)
		{
			Assert.AreEqual(FtpServerName.Normalize(pattern), TlsServerName.Normalize(pattern), $"Normalize differs for '{pattern}'.");

			foreach (string host in hosts)
				Assert.AreEqual(FtpServerName.MatchesPattern(pattern, host), TlsServerName.MatchesPattern(pattern, host), $"MatchesPattern differs for '{pattern}' and '{host}'.");
		}
	}

	[TestMethod]
	public void The_two_rules_for_the_statuses_of_a_chain_give_the_same_answers()
	{
		X509ChainStatusFlags[] flags = [.. Enum.GetValues<X509ChainStatusFlags>()];

		Assert.AreEqual((int)FtpCertificateValidator.ProblemsOf([]), (int)TlsCertificateValidator.ProblemsOf([]));

		foreach (X509ChainStatusFlags first in flags)
		{
			Assert.AreEqual((int)FtpCertificateValidator.ProblemsOf([first]), (int)TlsCertificateValidator.ProblemsOf([first]), $"ProblemsOf differs for {first}.");

			foreach (X509ChainStatusFlags second in flags)
			{
				Assert.AreEqual(
					(int)FtpCertificateValidator.ProblemsOf([first, second]),
					(int)TlsCertificateValidator.ProblemsOf([first, second]),
					$"ProblemsOf differs for {first} and {second}.");
			}
		}
	}

	[TestMethod]
	public void The_two_ways_to_write_a_fingerprint_give_the_same_text_and_accept_the_same_pins()
	{
		foreach (int length in new[] { 1, 2, 31, 32, 33, 100, 1024 })
		{
			byte[] data = RandomNumberGenerator.GetBytes(length);

			Assert.AreEqual(FtpCertificateFingerprint.Compute(data), TlsCertificateFingerprint.Compute(data));
			Assert.AreEqual(FtpCertificateFingerprint.ToHexForDisplay(data), TlsCertificateFingerprint.ToHexForDisplay(data));
		}

		string valid = FtpCertificateFingerprint.Compute("abc"u8);

		string?[] candidates =
		[
			valid, null, string.Empty, valid + "=", valid[..^1], valid + "A", valid.ToLowerInvariant(), "sha256:" + valid["SHA256:".Length..], valid.Replace('+', '-'), valid.Replace('/', '_'), " " + valid, valid + "\n",
			valid[..^1] + "\u00e9", "SHA1:" + valid["SHA256:".Length..], valid["SHA256:".Length..],
		];

		foreach (string? candidate in candidates)
			Assert.AreEqual(FtpCertificateFingerprint.IsValid(candidate), TlsCertificateFingerprint.IsValid(candidate), $"IsValid differs for '{candidate}'.");
	}

	[TestMethod]
	public void The_problems_have_the_same_numbers_in_both_libraries()
	{
		foreach (TlsCertificateProblems problem in Enum.GetValues<TlsCertificateProblems>())
			Assert.AreEqual((int)Enum.Parse<FtpCertificateProblems>(problem.ToString()), (int)problem, $"{problem} has another number in FTP.");
	}
}
