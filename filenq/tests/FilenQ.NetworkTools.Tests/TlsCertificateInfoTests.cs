// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using FilenQ.NetworkTools.Tls;

namespace FilenQ.NetworkTools.Tests;

[TestClass]
public sealed partial class TlsCertificateInfoTests
{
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
		Assert.Contains("KeyCertSign", info.KeyUsages);
		Assert.Contains("CrlSign", info.KeyUsages);
		Assert.IsEmpty(info.ExtendedKeyUsages);
		Assert.Contains("FilenQ Test Root", info.Subject);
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
	public void A_missing_certificate_is_an_error_of_the_caller()
		=> Assert.Throws<ArgumentNullException>(static () => TlsCertificateInfo.From(null!));
}
