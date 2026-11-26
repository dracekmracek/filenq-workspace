// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FilenQ.NetworkTools.Tls;

namespace FilenQ.NetworkTools.Tests;

/// <summary>
/// The rules of FilenQ against the trust store of the operating system, which no other test reaches: every other test trusts an authority that it made. The authority here is a public one
/// that every trust store that is kept up to date holds (ISRG Root X1, the root of Let's Encrypt, valid from 2015 to 2035); a machine that does not trust it makes the test inconclusive.
/// </summary>
[TestClass]
public sealed class SystemRootTrustTests
{
	/// <summary>The SHA-256 digest of the certificate below, from the system store of the Mac that wrote this test (the same value that the Let's Encrypt site publishes).</summary>
	private const string Digest = "96BCEC06264976F37460779ACF28C5A7CFE8A3C0AAE11A8FFCEE05C0BDDF08C6";

	private const string IsrgRootX1 = """
		-----BEGIN CERTIFICATE-----
		MIIFazCCA1OgAwIBAgIRAIIQz7DSQONZRGPgu2OCiwAwDQYJKoZIhvcNAQELBQAw
		TzELMAkGA1UEBhMCVVMxKTAnBgNVBAoTIEludGVybmV0IFNlY3VyaXR5IFJlc2Vh
		cmNoIEdyb3VwMRUwEwYDVQQDEwxJU1JHIFJvb3QgWDEwHhcNMTUwNjA0MTEwNDM4
		WhcNMzUwNjA0MTEwNDM4WjBPMQswCQYDVQQGEwJVUzEpMCcGA1UEChMgSW50ZXJu
		ZXQgU2VjdXJpdHkgUmVzZWFyY2ggR3JvdXAxFTATBgNVBAMTDElTUkcgUm9vdCBY
		MTCCAiIwDQYJKoZIhvcNAQEBBQADggIPADCCAgoCggIBAK3oJHP0FDfzm54rVygc
		h77ct984kIxuPOZXoHj3dcKi/vVqbvYATyjb3miGbESTtrFj/RQSa78f0uoxmyF+
		0TM8ukj13Xnfs7j/EvEhmkvBioZxaUpmZmyPfjxwv60pIgbz5MDmgK7iS4+3mX6U
		A5/TR5d8mUgjU+g4rk8Kb4Mu0UlXjIB0ttov0DiNewNwIRt18jA8+o+u3dpjq+sW
		T8KOEUt+zwvo/7V3LvSye0rgTBIlDHCNAymg4VMk7BPZ7hm/ELNKjD+Jo2FR3qyH
		B5T0Y3HsLuJvW5iB4YlcNHlsdu87kGJ55tukmi8mxdAQ4Q7e2RCOFvu396j3x+UC
		B5iPNgiV5+I3lg02dZ77DnKxHZu8A/lJBdiB3QW0KtZB6awBdpUKD9jf1b0SHzUv
		KBds0pjBqAlkd25HN7rOrFleaJ1/ctaJxQZBKT5ZPt0m9STJEadao0xAH0ahmbWn
		OlFuhjuefXKnEgV4We0+UXgVCwOPjdAvBbI+e0ocS3MFEvzG6uBQE3xDk3SzynTn
		jh8BCNAw1FtxNrQHusEwMFxIt4I7mKZ9YIqioymCzLq9gwQbooMDQaHWBfEbwrbw
		qHyGO0aoSCqI3Haadr8faqU9GY/rOPNk3sgrDQoo//fb4hVC1CLQJ13hef4Y53CI
		rU7m2Ys6xt0nUW7/vGT1M0NPAgMBAAGjQjBAMA4GA1UdDwEB/wQEAwIBBjAPBgNV
		HRMBAf8EBTADAQH/MB0GA1UdDgQWBBR5tFnme7bl5AFzgAiIyBpY9umbbjANBgkq
		hkiG9w0BAQsFAAOCAgEAVR9YqbyyqFDQDLHYGmkgJykIrGF1XIpu+ILlaS/V9lZL
		ubhzEFnTIZd+50xx+7LSYK05qAvqFyFWhfFQDlnrzuBZ6brJFe+GnY+EgPbk6ZGQ
		3BebYhtF8GaV0nxvwuo77x/Py9auJ/GpsMiu/X1+mvoiBOv/2X/qkSsisRcOj/KK
		NFtY2PwByVS5uCbMiogziUwthDyC3+6WVwW6LLv3xLfHTjuCvjHIInNzktHCgKQ5
		ORAzI4JMPJ+GslWYHb4phowim57iaztXOoJwTdwJx4nLCgdNbOhdjsnvzqvHu7Ur
		TkXWStAmzOVyyghqpZXjFaH3pO3JLF+l+/+sKAIuvtd7u+Nxe5AW0wdeRlN8NwdC
		jNPElpzVmbUq4JUagEiuTDkHzsxHpFKVK7q4+63SM1N95R1NbdWhscdCb+ZAJzVc
		oyi3B43njTOQ5yOf+1CceWxG1bQVs5ZufpsMljq4Ui0/1lvh+wjChP4kqKOJ2qxq
		4RgqsahDYVvTH9w7jXbyLeiNdd8XM2w9U/t7y0Ff/9yi0GE44Za4rF2LN9d11TPA
		mRGunUHBcnWEvgJBQl9nJEiU0Zsnvgc/ubhPgXRR4Xq37Z0j4r7g1SgEEzwxA57d
		emyPxgcYxn/eR44/KJ4EBs+lVDR3veyJm+kXQ99b21/+jh5Xos1AnX5iItreGCc=
		-----END CERTIFICATE-----
		""";

	[TestMethod]
	public void The_authorities_of_the_operating_system_are_trusted_when_no_roots_are_given_and_no_other_is_then()
	{
		using X509Certificate2 root = X509Certificate2.CreateFromPem(IsrgRootX1);

		Assert.AreEqual(Digest, Convert.ToHexString(SHA256.HashData(root.RawData)), "The certificate of this test is not the one that was recorded.");

		TimeProvider time = new ClockAt(new DateTimeOffset(2026, 11, 26, 0, 0, 0, TimeSpan.Zero));

		using (X509Chain own = new())
		{
			own.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
			own.ChainPolicy.VerificationTime = time.GetUtcNow().UtcDateTime;

			if (!own.Build(root))
				Assert.Inconclusive("The operating system of this machine does not trust the authority that this test needs it to trust.");
		}

		foreach (IReadOnlyCollection<X509Certificate2>? none in new IReadOnlyCollection<X509Certificate2>?[] { null, [] })
		{
			TlsCertificateVerdict verdict = new TlsCertificateValidator("example.test", none, time: time).Evaluate(root, null);

			Assert.AreEqual(TlsCertificateProblems.NameMismatch, verdict.Problems, "The authority is trusted by the system, so only the name is wrong.");
			Assert.IsFalse(verdict.Accepted);
		}

		using X509Certificate2 stranger = TlsTestCertificates.PublicPart(TlsTestCertificates.SharedAuthority());

		TlsCertificateVerdict custom = new TlsCertificateValidator("example.test", [stranger], time: time).Evaluate(root, null);

		Assert.AreEqual(TlsCertificateProblems.UnknownAuthority | TlsCertificateProblems.NameMismatch, custom.Problems, "Roots that were given replace those of the system.");
	}
}
