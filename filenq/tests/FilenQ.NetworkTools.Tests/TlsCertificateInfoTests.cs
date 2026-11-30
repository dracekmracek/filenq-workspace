// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using FilenQ.NetworkTools.Tls;
using FilenQ.TestSupport;

namespace FilenQ.NetworkTools.Tests;

[TestClass]
public sealed partial class TlsCertificateInfoTests
{
	public TestContext TestContext { get; set; } = null!;

	// SHA-256("abc"), the vector of FIPS 180-2.
	private static readonly byte[] Abc = "abc"u8.ToArray();

	[GeneratedRegex("^([0-9A-F]{2}:){31}[0-9A-F]{2}$")]
	private static partial Regex HexDisplay();

	[TestMethod]
	public void A_fingerprint_is_written_as_a_pin_is_written()
	{
		Assert.AreEqual("SHA256:ungWv48Bz+pBQUDeXa4iI7ADYaOWF3qctBD/YfIAFa0", TlsCertificateFingerprint.Compute(Abc));
		Assert.IsTrue(TlsCertificateFingerprint.IsValid(TlsCertificateFingerprint.Compute(Abc)));
	}

	[TestMethod]
	public void A_fingerprint_is_written_for_display_as_openssl_writes_it()
	{
		Assert.AreEqual("BA:78:16:BF:8F:01:CF:EA:41:41:40:DE:5D:AE:22:23:B0:03:61:A3:96:17:7A:9C:B4:10:FF:61:F2:00:15:AD", TlsCertificateFingerprint.ToHexForDisplay(Abc));
		Assert.IsTrue(HexDisplay().IsMatch(TlsCertificateFingerprint.ToHexForDisplay(Abc)));
	}

	[TestMethod]
	public void Nothing_has_the_fingerprint_of_nothing()
	{
		_ = Assert.Throws<ArgumentException>(static () => TlsCertificateFingerprint.Compute([]));
		_ = Assert.Throws<ArgumentException>(static () => TlsCertificateFingerprint.ToHexForDisplay([]));
	}

	[TestMethod]
	[DataRow("SHA256:ungWv48Bz+pBQUDeXa4iI7ADYaOWF3qctBD/YfIAFa0", true)]
	[DataRow("SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", true)]
	[DataRow(null, false)]
	[DataRow("", false)]
	[DataRow("ungWv48Bz+pBQUDeXa4iI7ADYaOWF3qctBD/YfIAFa0", false)]
	[DataRow("sha256:ungWv48Bz+pBQUDeXa4iI7ADYaOWF3qctBD/YfIAFa0", false)]
	[DataRow("SHA1:ungWv48Bz+pBQUDeXa4iI7ADYaOWF3qctBD/YfIAFa0", false)]
	[DataRow("SHA256:ungWv48Bz+pBQUDeXa4iI7ADYaOWF3qctBD/YfIAFa", false)]
	[DataRow("SHA256:ungWv48Bz+pBQUDeXa4iI7ADYaOWF3qctBD/YfIAFa00", false)]
	[DataRow("SHA256:ungWv48Bz+pBQUDeXa4iI7ADYaOWF3qctBD/YfIAFa0=", false)]
	[DataRow("SHA256:ungWv48Bz-pBQUDeXa4iI7ADYaOWF3qctBD_YfIAFa0", false)]
	[DataRow("SHA256:ungWv48Bz+pBQUDeXa4iI7ADYaOWF3qctBD/YfIAFa0\n", false)]
	[DataRow(" SHA256:ungWv48Bz+pBQUDeXa4iI7ADYaOWF3qctBD/YfIAFa0", false)]
	[DataRow("SHA256:ungWv48Bz+pBQUDeXa4iI7ADYaOWF3qctBD/YfIAFa\u00e9", false)]
	public void A_pin_is_well_formed_only_in_the_form_that_profiles_use(string? value, bool expected)
		=> Assert.AreEqual(expected, TlsCertificateFingerprint.IsValid(value));

	[TestMethod]
	public void A_certificate_with_no_extensions_is_described_by_what_it_has()
	{
		using X509Certificate2 bare = TlsTestCertificates.CreateBare();

		TlsCertificateInfo info = TlsCertificateInfo.From(bare);

		Assert.AreEqual("CN=bare", info.Subject);
		Assert.AreEqual("CN=bare", info.Issuer);
		Assert.IsTrue(info.IsSelfIssued);
		Assert.IsFalse(info.IsCertificateAuthority);
		Assert.IsEmpty(info.Names);
		Assert.AreEqual(0, info.NameCount);
		Assert.IsEmpty(info.KeyUsages);
		Assert.IsEmpty(info.ExtendedKeyUsages);
		Assert.IsFalse(string.IsNullOrEmpty(info.SerialNumber));
		Assert.AreEqual("ECDSA", info.PublicKeyAlgorithm);
		Assert.AreEqual(256, info.PublicKeyBits);
		Assert.AreEqual("P-256", info.Curve);
		Assert.AreEqual(TlsCertificateFingerprint.Compute(bare.RawData), info.FingerprintSha256);
		Assert.AreEqual(TlsCertificateFingerprint.ToHexForDisplay(bare.RawData), info.FingerprintSha256Hex);
		Assert.IsLessThan(info.NotAfter, info.NotBefore);
		Assert.AreEqual(TimeSpan.Zero, info.NotBefore.Offset);
		Assert.AreEqual(TimeSpan.Zero, info.NotAfter.Offset);
	}

	[TestMethod]
	public void An_authority_says_that_it_may_sign_and_what_its_key_may_do()
	{
		TlsCertificateInfo info = TlsCertificateInfo.From(TlsTestCertificates.SharedAuthority());

		Assert.IsTrue(info.IsCertificateAuthority);
		Assert.IsTrue(info.IsSelfIssued);
		CollectionAssert.AreEqual(new[] { "CrlSign", "KeyCertSign" }, info.KeyUsages.ToArray());
		Assert.IsEmpty(info.ExtendedKeyUsages);
		Assert.Contains("FilenQ Test Root", info.Subject);
	}

	[TestMethod]
	public void A_key_usage_extension_that_allows_nothing_lists_nothing()
	{
		using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		CertificateRequest request = new("CN=no usages", key, HashAlgorithmName.SHA256);

		request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.None, critical: false));

		using X509Certificate2 certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));

		Assert.IsEmpty(TlsCertificateInfo.From(certificate).KeyUsages);
	}

	[TestMethod]
	public void The_server_certificate_of_a_test_lists_what_its_key_may_do_and_nothing_else()
	{
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(TlsTestCertificates.SharedAuthority(), "usages", ["app.test.local"]);

		CollectionAssert.AreEqual(new[] { "DigitalSignature" }, TlsCertificateInfo.From(leaf).KeyUsages.ToArray());
	}

	[TestMethod]
	public void The_texts_of_a_certificate_are_made_safe_and_bounded_wherever_they_come_from()
	{
		using X509Certificate2 authority = TlsTestCertificates.CreateAuthority("evil\u202Eissuer\u001B[31m red");
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(authority, new string('x', 700), dnsNames: ["app.test.local", "evil\u001B[2J.test.local", new string('a', 600) + ".test.local"]);

		TlsCertificateInfo info = TlsCertificateInfo.From(leaf);

		Assert.IsFalse(info.Issuer.Any(static c => char.IsControl(c) || c is '\u202E'), $"Issuer: {info.Issuer}");
		Assert.Contains("evil", info.Issuer);
		Assert.Contains("red", info.Issuer);
		Assert.AreEqual(512, info.Subject.Length);
		Assert.IsTrue(info.Subject.EndsWith('\u2026'));
		Assert.AreEqual(3, info.NameCount);
		Assert.AreEqual("app.test.local", info.Names[0]);
		Assert.IsFalse(info.Names[1].Any(char.IsControl), $"Name: {info.Names[1]}");
		Assert.Contains("evil", info.Names[1]);
		Assert.AreEqual(512, info.Names[2].Length);
		Assert.IsTrue(info.Names[2].EndsWith('\u2026'));
	}

	[TestMethod]
	public void The_purposes_of_a_certificate_are_named_by_the_words_of_rfc_5280_and_an_unknown_one_by_its_number()
	{
		using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		CertificateRequest request = new("CN=purposes", key, HashAlgorithmName.SHA256);

		request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
			[
				new Oid("1.3.6.1.5.5.7.3.1"),
				new Oid("1.3.6.1.5.5.7.3.2"),
				new Oid("1.3.6.1.5.5.7.3.3"),
				new Oid("1.3.6.1.5.5.7.3.4"),
				new Oid("1.3.6.1.5.5.7.3.8"),
				new Oid("1.3.6.1.5.5.7.3.9"),
				new Oid("2.5.29.37.0"),
				new Oid("1.2.3.4.5"),
			],
			critical: false));

		using X509Certificate2 certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));

		CollectionAssert.AreEqual(
			new[] { "serverAuth", "clientAuth", "codeSigning", "emailProtection", "timeStamping", "OCSPSigning", "anyExtendedKeyUsage", "1.2.3.4.5" },
			TlsCertificateInfo.From(certificate).ExtendedKeyUsages.ToArray());
	}

	[TestMethod]
	[DataRow(256, "P-256")]
	[DataRow(384, "P-384")]
	[DataRow(521, "P-521")]
	public void The_curve_of_a_key_is_named_as_openssl_names_it(int bits, string expected)
	{
		ECCurve curve = bits switch
		{
			384 => ECCurve.NamedCurves.nistP384,
			521 => ECCurve.NamedCurves.nistP521,
			_ => ECCurve.NamedCurves.nistP256,
		};

		using ECDsa key = ECDsa.Create(curve);
		CertificateRequest request = new("CN=curve", key, bits is 256 ? HashAlgorithmName.SHA256 : bits is 384 ? HashAlgorithmName.SHA384 : HashAlgorithmName.SHA512);

		using X509Certificate2 certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
		TlsCertificateInfo info = TlsCertificateInfo.From(certificate);

		Assert.AreEqual("ECDSA", info.PublicKeyAlgorithm);
		Assert.AreEqual(bits, info.PublicKeyBits);
		Assert.AreEqual(expected, info.Curve);
	}

	[TestMethod]
	[DataRow("RSA", "SHA1", false, "sha1WithRSAEncryption")]
	[DataRow("RSA", "SHA256", false, "sha256WithRSAEncryption")]
	[DataRow("RSA", "SHA384", false, "sha384WithRSAEncryption")]
	[DataRow("RSA", "SHA512", false, "sha512WithRSAEncryption")]
	[DataRow("RSA", "SHA256", true, "rsassaPss")]
	[DataRow("ECDSA", "SHA1", false, "ecdsa-with-SHA1")]
	[DataRow("ECDSA", "SHA256", false, "ecdsa-with-SHA256")]
	[DataRow("ECDSA", "SHA384", false, "ecdsa-with-SHA384")]
	[DataRow("ECDSA", "SHA512", false, "ecdsa-with-SHA512")]
	public void The_signature_of_a_certificate_is_named_as_openssl_names_it(string keyKind, string hash, bool pss, string expected)
	{
		using X509Certificate2 certificate = SelfSigned(keyKind, hash, pss);

		Assert.AreEqual(expected, TlsCertificateInfo.From(certificate).SignatureAlgorithm);
	}

	[TestMethod]
	[DataRow("RSA", "SHA1", false)]
	[DataRow("RSA", "SHA384", false)]
	[DataRow("RSA", "SHA512", false)]
	[DataRow("RSA", "SHA256", true)]
	[DataRow("ECDSA", "SHA1", false)]
	[DataRow("ECDSA", "SHA512", false)]
	public async Task The_names_of_the_signatures_are_the_ones_that_openssl_prints(string keyKind, string hash, bool pss)
	{
		string openssl = Integration.Require(static () => ToolLocator.OpenSsl);

		using X509Certificate2 certificate = SelfSigned(keyKind, hash, pss);

		OpenSslCertificate expected = await OpenSslCertificate.ReadAsync(openssl, certificate, TestContext.CancellationToken);

		Assert.AreEqual(expected.SignatureAlgorithm, TlsCertificateInfo.From(certificate).SignatureAlgorithm);
	}

	private static X509Certificate2 SelfSigned(string keyKind, string hash, bool pss)
	{
		if (hash is "SHA1")
			return TlsTestCertificates.CreateSha1Signed(rsa: keyKind is "RSA");

		HashAlgorithmName algorithm = new(hash);
		using AsymmetricAlgorithm key = keyKind is "RSA" ? RSA.Create(2048) : ECDsa.Create(ECCurve.NamedCurves.nistP256);
		CertificateRequest request = key is RSA rsa
			? new CertificateRequest("CN=signature", rsa, algorithm, pss ? RSASignaturePadding.Pss : RSASignaturePadding.Pkcs1)
			: new CertificateRequest("CN=signature", (ECDsa)key, algorithm);

		return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
	}

	[TestMethod]
	public void Extensions_that_cannot_be_read_leave_their_part_out_and_the_rest_is_still_reported()
	{
		using X509Certificate2 malformed = TlsTestCertificates.CreateWithMalformedExtensions();

		TlsCertificateInfo info = TlsCertificateInfo.From(malformed);

		Assert.AreEqual("CN=malformed", info.Subject);
		Assert.IsEmpty(info.Names);
		Assert.AreEqual(0, info.NameCount);
		Assert.IsFalse(info.IsCertificateAuthority);
		Assert.IsEmpty(info.KeyUsages);
		Assert.IsEmpty(info.ExtendedKeyUsages);
		Assert.AreEqual(TlsCertificateFingerprint.Compute(malformed.RawData), info.FingerprintSha256);
	}

	[TestMethod]
	public void The_keys_of_the_edwards_curves_are_named_and_sized_by_their_algorithm()
	{
		foreach ((string oid, int length, string name, int bits) in new[] { ("1.3.101.112", 32, "Ed25519", 256), ("1.3.101.113", 57, "Ed448", 456) })
		{
			using X509Certificate2 certificate = TlsTestCertificates.CreateWithAlgorithms(oid, new byte[length], oid);

			TlsCertificateInfo info = TlsCertificateInfo.From(certificate);

			Assert.AreEqual(name, info.PublicKeyAlgorithm);
			Assert.AreEqual(bits, info.PublicKeyBits, name);
			Assert.IsNull(info.Curve, name);
			Assert.AreEqual(name.ToUpperInvariant(), info.SignatureAlgorithm, name);
		}
	}

	[TestMethod]
	public void An_algorithm_that_is_not_known_is_named_by_its_object_identifier_and_a_long_one_is_cut_short()
	{
		const string Known = "1.2.3.4.5";

		// The class library reads an identifier of at most 64 arcs; one with long arcs is still longer than the text that is shown.
		string longIdentifier = "1.3.6.1.4.1.99999." + string.Join('.', Enumerable.Repeat("1234567890", 20));

		using X509Certificate2 shortOnes = TlsTestCertificates.CreateWithAlgorithms(Known, [1, 2, 3], "1.2.3.4.6", "1.2.3.4.7");
		TlsCertificateInfo info = TlsCertificateInfo.From(shortOnes);

		Assert.AreEqual(Known, info.PublicKeyAlgorithm);
		Assert.IsNull(info.PublicKeyBits);
		Assert.IsNull(info.Curve);
		Assert.AreEqual("1.2.3.4.6", info.SignatureAlgorithm);
		CollectionAssert.AreEqual(new[] { "1.2.3.4.7" }, info.ExtendedKeyUsages.ToArray());

		using X509Certificate2 longOnes = TlsTestCertificates.CreateWithAlgorithms(longIdentifier, [1, 2, 3], longIdentifier, longIdentifier);
		TlsCertificateInfo cut = TlsCertificateInfo.From(longOnes);

		foreach ((string what, string text) in new[] { ("key", cut.PublicKeyAlgorithm), ("signature", cut.SignatureAlgorithm), ("purpose", cut.ExtendedKeyUsages.Single()) })
		{
			Assert.AreEqual(128, text.Length, what);
			Assert.IsTrue(text.StartsWith("1.3.6.1.4.1.99999.1234567890.1234567890", StringComparison.Ordinal), what);
			Assert.IsTrue(text.EndsWith('\u2026'), what);
		}
	}

	[TestMethod]
	public void A_name_that_is_written_in_another_way_is_not_taken_for_the_same_name()
	{
		X500DistinguishedNameBuilder utf8 = new();
		utf8.Add("2.5.4.3", "same", UniversalTagNumber.UTF8String);

		X500DistinguishedNameBuilder printable = new();
		printable.Add("2.5.4.3", "same", UniversalTagNumber.PrintableString);

		using X509Certificate2 alike = TlsTestCertificates.CreateWithNames(utf8.Build(), printable.Build());
		using X509Certificate2 identical = TlsTestCertificates.CreateWithNames(utf8.Build(), utf8.Build());

		Assert.AreEqual(alike.Subject, alike.Issuer, "The test needs two names that read the same.");
		Assert.IsFalse(TlsCertificateInfo.From(alike).IsSelfIssued);
		Assert.IsTrue(TlsCertificateInfo.From(identical).IsSelfIssued);
	}

	[TestMethod]
	public async Task A_key_on_a_curve_that_is_written_out_in_full_does_not_stop_the_description()
	{
		string openssl = Integration.Require(static () => ToolLocator.OpenSsl);
		DirectoryInfo directory = Directory.CreateTempSubdirectory("filenq-explicit-");

		try
		{
			string key = Path.Combine(directory.FullName, "key.pem");
			string certificate = Path.Combine(directory.FullName, "certificate.pem");

			_ = await ManagedProcess.RunAsync(openssl, ["ecparam", "-name", "prime256v1", "-genkey", "-noout", "-param_enc", "explicit", "-out", key], TimeSpan.FromSeconds(30));
			_ = await ManagedProcess.RunAsync(openssl, ["req", "-new", "-x509", "-key", key, "-subj", "/CN=explicit", "-days", "2", "-out", certificate], TimeSpan.FromSeconds(30));

			using X509Certificate2 parsed = X509Certificate2.CreateFromPem(await File.ReadAllTextAsync(certificate, TestContext.CancellationToken));

			TlsCertificateInfo info = TlsCertificateInfo.From(parsed);

			// A platform that can read such a key says so; macOS cannot (it throws a CryptographicException), and the key is then named by its algorithm. OpenSSL, which Linux uses, recognizes
			// the parameters of a curve that it knows even when they are written out, and names the curve.
			if (info.PublicKeyAlgorithm is "ECDSA")
			{
				Assert.AreEqual(256, info.PublicKeyBits);
				Assert.IsTrue(info.Curve is "explicit parameters" or "P-256", info.Curve);
			}
			else
			{
				Assert.AreEqual("1.2.840.10045.2.1", info.PublicKeyAlgorithm);
				Assert.IsNull(info.PublicKeyBits);
				Assert.IsNull(info.Curve);
			}
		}
		finally
		{
			directory.Delete(recursive: true);
		}
	}

	[TestMethod]
	public void A_missing_certificate_is_an_error_of_the_caller()
		=> Assert.Throws<ArgumentNullException>(static () => TlsCertificateInfo.From(null!));
}
