// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Security.Cryptography.X509Certificates;
using FilenQ.NetworkTools.Tls;

namespace FilenQ.NetworkTools.Tests;

/// <summary>The rules for the names of a certificate. They are the rules of <c>FtpServerName</c>; FilenQ.Ftp.Tests compares the two on the same inputs.</summary>
[TestClass]
public sealed class TlsServerNameTests
{
	[TestMethod]
	[DataRow("host.test.local", "host.test.local", true)]
	[DataRow("Host.Test.Local", "host.test.local", true)]
	[DataRow("host.test.local", "HOST.TEST.LOCAL", true)]
	[DataRow("host.test.local", "other.test.local", false)]
	[DataRow("host.test.local", "test.local", false)]
	[DataRow("test.local", "host.test.local", false)]
	[DataRow("host.test", "host.test.local", false)]
	[DataRow("host.test.local", "host.test.local.evil.example", false)]
	public void A_name_is_compared_without_regard_to_case(string pattern, string host, bool expected)
		=> Assert.AreEqual(expected, TlsServerName.MatchesPattern(pattern, host));

	[TestMethod]
	[DataRow("host.test.local.", "host.test.local", true)]
	[DataRow("host.test.local", "host.test.local.", true)]
	[DataRow("*.test.local.", "host.test.local", true)]
	[DataRow("*.test.local", "host.test.local.", true)]
	[DataRow("host.test.local.", "other.test.local", false)]
	public void The_dot_that_ends_a_fully_qualified_name_does_not_change_what_it_names(string pattern, string host, bool expected)
		=> Assert.AreEqual(expected, TlsServerName.MatchesPattern(pattern, host));

	[TestMethod]
	[DataRow("*.test.local", "host.test.local", true)]
	[DataRow("*.test.local", "HOST.TEST.LOCAL", true)]
	[DataRow("*.test.local", "a.b.test.local", false)]
	[DataRow("*.test.local", "test.local", false)]
	[DataRow("*.local", "test.local", false)]
	[DataRow("*.com", "example.com", false)]
	[DataRow("*", "localhost", false)]
	[DataRow("h*.test.local", "host.test.local", false)]
	[DataRow("host.*.local", "host.test.local", false)]
	[DataRow("*.*.local", "a.b.local", false)]
	[DataRow("*.test", "host.test.local", false)]
	[DataRow("*.test.local", ".test.local", false)]
	public void A_wildcard_stands_for_one_whole_first_label_of_a_name_with_at_least_three_labels(string pattern, string host, bool expected)
		=> Assert.AreEqual(expected, TlsServerName.MatchesPattern(pattern, host));

	[TestMethod]
	[DataRow(" host.test.local ", "host.test.local")]
	[DataRow("host.test.local.", "host.test.local")]
	[DataRow("[::1]", "::1")]
	[DataRow("[2001:db8::1]", "2001:db8::1")]
	[DataRow("127.0.0.1", "127.0.0.1")]
	[DataRow("[::1", "[::1")]
	[DataRow("::1]", "::1]")]
	public void A_name_is_made_plain_before_it_is_compared(string name, string expected)
		=> Assert.AreEqual(expected, TlsServerName.Normalize(name));

	[TestMethod]
	public void Names_come_from_the_alternative_names_and_never_from_the_subject()
	{
		X509Certificate2 authority = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(authority, "subject.example", ["host.test.local", "*.other.test"], [IPAddress.Parse("192.0.2.7"), IPAddress.IPv6Loopback]);

		IReadOnlyList<string> names = TlsServerName.ListNames(leaf);

		CollectionAssert.AreEquivalent(new[] { "host.test.local", "*.other.test", "192.0.2.7", "::1" }, names.ToArray());

		Assert.IsTrue(TlsServerName.Matches(leaf, "host.test.local"));
		Assert.IsTrue(TlsServerName.Matches(leaf, "a.other.test"));
		Assert.IsFalse(TlsServerName.Matches(leaf, "subject.example"), "The common name of the subject is not a name of the server.");
	}

	[TestMethod]
	public void A_certificate_with_only_a_common_name_matches_nothing()
	{
		X509Certificate2 authority = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(authority, "host.test.local");

		Assert.IsEmpty(TlsServerName.ListNames(leaf));
		Assert.IsFalse(TlsServerName.Matches(leaf, "host.test.local"));
	}

	[TestMethod]
	public void An_address_matches_only_an_address_name()
	{
		X509Certificate2 authority = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 withAddress = TlsTestCertificates.CreateServer(authority, "x", [], [IPAddress.Loopback, IPAddress.Parse("2001:db8::1")]);
		using X509Certificate2 withDnsLookalike = TlsTestCertificates.CreateServer(authority, "x", ["127.0.0.1", "*.0.0.1"]);

		Assert.IsTrue(TlsServerName.Matches(withAddress, "127.0.0.1"));
		Assert.IsTrue(TlsServerName.Matches(withAddress, "2001:db8::1"));
		Assert.IsTrue(TlsServerName.Matches(withAddress, "[2001:db8::1]"));
		Assert.IsFalse(TlsServerName.Matches(withAddress, "127.0.0.2"));
		Assert.IsFalse(TlsServerName.Matches(withAddress, "localhost"));

		// A DNS name that looks like an address is a name, not an address: it does not vouch for the machine at that address.
		Assert.IsFalse(TlsServerName.Matches(withDnsLookalike, "127.0.0.1"));
	}

	[TestMethod]
	public void The_name_that_is_asked_for_may_have_a_trailing_dot_and_white_space()
	{
		X509Certificate2 authority = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(authority, "x", ["host.test.local"]);

		Assert.IsTrue(TlsServerName.Matches(leaf, "host.test.local."));
		Assert.IsTrue(TlsServerName.Matches(leaf, " HOST.test.local "));
	}

	[TestMethod]
	public void An_empty_name_matches_nothing()
	{
		X509Certificate2 authority = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(authority, "x", ["host.test.local"]);

		Assert.IsFalse(TlsServerName.Matches(leaf, string.Empty));
		Assert.IsFalse(TlsServerName.Matches(leaf, "  "));
		Assert.IsFalse(TlsServerName.Matches(leaf, "."));
	}

	[TestMethod]
	public void Alternative_names_that_cannot_be_read_name_nobody_and_are_not_an_error()
	{
		using X509Certificate2 malformed = TlsTestCertificates.CreateWithMalformedExtensions();

		Assert.IsEmpty(TlsServerName.ListNames(malformed));
		Assert.IsFalse(TlsServerName.Matches(malformed, "host.test.local"));
		Assert.IsFalse(TlsServerName.Matches(malformed, "127.0.0.1"));
	}

	[TestMethod]
	public void A_certificate_that_is_not_there_is_an_error_of_the_caller()
	{
		_ = Assert.Throws<ArgumentNullException>(static () => TlsServerName.ListNames(null!));
		_ = Assert.Throws<ArgumentNullException>(static () => TlsServerName.Matches(null!, "host.test.local"));

		X509Certificate2 authority = TlsTestCertificates.SharedAuthority();

		_ = Assert.Throws<ArgumentNullException>(() => TlsServerName.Matches(authority, null!));
	}
}
