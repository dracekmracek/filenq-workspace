// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Security.Cryptography.X509Certificates;

namespace FilenQ.Ftp.Tests;

[TestClass]
public sealed class FtpServerNameTests
{
	[TestMethod]
	[DataRow("ftp.test.local", "ftp.test.local", true)]
	[DataRow("FTP.Test.Local", "ftp.test.local", true)]
	[DataRow("ftp.test.local", "FTP.TEST.LOCAL", true)]
	[DataRow("ftp.test.local", "other.test.local", false)]
	[DataRow("ftp.test.local", "test.local", false)]
	[DataRow("test.local", "ftp.test.local", false)]
	[DataRow("ftp.test", "ftp.test.local", false)]
	[DataRow("ftp.test.local", "ftp.test.local.evil.example", false)]
	public void A_name_is_compared_without_regard_to_case(string pattern, string host, bool expected)
		=> Assert.AreEqual(expected, FtpServerName.MatchesPattern(pattern, host));

	[TestMethod]
	[DataRow("*.test.local", "ftp.test.local", true)]
	[DataRow("*.test.local", "FTP.TEST.LOCAL", true)]
	[DataRow("*.test.local", "a.b.test.local", false)]
	[DataRow("*.test.local", "test.local", false)]
	[DataRow("*.local", "test.local", false)]
	[DataRow("*.com", "example.com", false)]
	[DataRow("*", "localhost", false)]
	[DataRow("f*.test.local", "ftp.test.local", false)]
	[DataRow("ftp.*.local", "ftp.test.local", false)]
	[DataRow("*.*.local", "a.b.local", false)]
	[DataRow("*.test", "ftp.test.local", false)]
	[DataRow("*.test.local", ".test.local", false)]
	public void A_wildcard_stands_for_one_whole_first_label_of_a_name_with_at_least_three_labels(string pattern, string host, bool expected)
		=> Assert.AreEqual(expected, FtpServerName.MatchesPattern(pattern, host));

	[TestMethod]
	[DataRow(" ftp.test.local ", "ftp.test.local")]
	[DataRow("ftp.test.local.", "ftp.test.local")]
	[DataRow("[::1]", "::1")]
	[DataRow("[2001:db8::1]", "2001:db8::1")]
	[DataRow("127.0.0.1", "127.0.0.1")]
	[DataRow("[::1", "[::1")]
	[DataRow("::1]", "::1]")]
	public void A_name_is_made_plain_before_it_is_compared(string name, string expected)
		=> Assert.AreEqual(expected, FtpServerName.Normalize(name));

	[TestMethod]
	public void Names_come_from_the_alternative_names_and_never_from_the_subject()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("authority");
		using X509Certificate2 leaf = TestCertificates.CreateLeaf(authority, "subject.example", ["ftp.test.local", "*.other.test"], [IPAddress.Parse("192.0.2.7"), IPAddress.IPv6Loopback]);

		IReadOnlyList<string> names = FtpServerName.ListNames(leaf);

		CollectionAssert.AreEquivalent(new[] { "ftp.test.local", "*.other.test", "192.0.2.7", "::1" }, names.ToArray());

		Assert.IsTrue(FtpServerName.Matches(leaf, "ftp.test.local"));
		Assert.IsTrue(FtpServerName.Matches(leaf, "a.other.test"));
		Assert.IsFalse(FtpServerName.Matches(leaf, "subject.example"), "The common name of the subject is not a name of the server.");
	}

	[TestMethod]
	public void A_certificate_with_only_a_common_name_matches_nothing()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("authority");
		using X509Certificate2 leaf = TestCertificates.CreateLeaf(authority, "ftp.test.local");

		Assert.IsEmpty(FtpServerName.ListNames(leaf));
		Assert.IsFalse(FtpServerName.Matches(leaf, "ftp.test.local"));
	}

	[TestMethod]
	public void An_address_matches_only_an_address_name()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("authority");
		using X509Certificate2 withAddress = TestCertificates.CreateLeaf(authority, "x", [], [IPAddress.Loopback, IPAddress.Parse("2001:db8::1")]);
		using X509Certificate2 withDnsLookalike = TestCertificates.CreateLeaf(authority, "x", ["127.0.0.1", "*.0.0.1"]);

		Assert.IsTrue(FtpServerName.Matches(withAddress, "127.0.0.1"));
		Assert.IsTrue(FtpServerName.Matches(withAddress, "2001:db8::1"));
		Assert.IsTrue(FtpServerName.Matches(withAddress, "[2001:db8::1]"));
		Assert.IsFalse(FtpServerName.Matches(withAddress, "127.0.0.2"));
		Assert.IsFalse(FtpServerName.Matches(withAddress, "localhost"));

		// A DNS name that looks like an address is a name, not an address: it does not vouch for the machine at that address.
		Assert.IsFalse(FtpServerName.Matches(withDnsLookalike, "127.0.0.1"));
	}

	[TestMethod]
	public void The_name_that_is_asked_for_may_have_a_trailing_dot()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("authority");
		using X509Certificate2 leaf = TestCertificates.CreateLeaf(authority, "x", ["ftp.test.local"]);

		Assert.IsTrue(FtpServerName.Matches(leaf, "ftp.test.local."));
		Assert.IsTrue(FtpServerName.Matches(leaf, " FTP.test.local "));
	}
}
