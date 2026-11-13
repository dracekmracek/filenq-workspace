// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Profiles.Tests;

[TestClass]
public sealed class HostAddressTests
{
	[TestMethod]
	[DataRow("Example.COM.", "example.com")]
	[DataRow("  Host.Example.Test  ", "host.example.test")]
	[DataRow("localhost", "localhost")]
	[DataRow("a", "a")]
	[DataRow("under_score.example.test", "under_score.example.test")]
	[DataRow("3com.example.test", "3com.example.test")]
	[DataRow("192.168.0.1", "192.168.0.1")]
	[DataRow("0.0.0.0", "0.0.0.0")]
	[DataRow("255.255.255.255", "255.255.255.255")]
	[DataRow("::1", "::1")]
	[DataRow("[::1]", "::1")]
	[DataRow("[2001:DB8:0:0:0:0:0:1]", "2001:db8::1")]
	[DataRow("2001:DB8::0001", "2001:db8::1")]
	public void Valid_addresses_are_written_in_one_canonical_form(string input, string expected)
	{
		Assert.AreEqual(expected, HostAddress.Normalize(input));
	}

	[TestMethod]
	[DataRow("")]
	[DataRow("   ")]
	[DataRow(".")]
	[DataRow("a b")]
	[DataRow("host\tname")]
	[DataRow("host:22")]
	[DataRow("http://host")]
	[DataRow("user@host")]
	[DataRow("host/path")]
	[DataRow("[host]")]
	[DataRow("fe80::1%eth0")]
	[DataRow("-bad.example.test")]
	[DataRow("bad-.example.test")]
	[DataRow("a..b")]
	[DataRow(".leading")]
	[DataRow("1.2.3")]
	[DataRow("12345")]
	[DataRow("example.123")]
	[DataRow("010.1.1.1")]
	[DataRow("256.1.1.1")]
	[DataRow("1.2.3.4.5")]
	[DataRow("1.2.3.04")]
	[DataRow("1.2.3.-4")]
	public void Addresses_that_are_ambiguous_or_malformed_are_refused_with_a_reason(string input)
	{
		Assert.IsFalse(HostAddress.TryNormalize(input, out string? normalized, out string? problem), $"'{input}' was accepted as '{normalized}'");
		Assert.IsNull(normalized);
		Assert.IsFalse(string.IsNullOrWhiteSpace(problem));
		Assert.ThrowsExactly<FormatException>(() => HostAddress.Normalize(input));
	}

	[TestMethod]
	public void A_null_address_is_refused_without_throwing_from_TryNormalize()
	{
		Assert.IsFalse(HostAddress.TryNormalize(null, out string? normalized, out string? problem));
		Assert.IsNull(normalized);
		Assert.IsNotNull(problem);
	}

	[TestMethod]
	public void Length_limits_follow_the_DNS_rules()
	{
		string label63 = new('a', 63);
		string name247 = string.Join('.', Enumerable.Repeat(label63, 3)) + "." + new string('b', 57);

		Assert.IsTrue(HostAddress.TryNormalize(name247, out _, out _), "labels of 63 characters and a total below 253 are valid");
		Assert.IsFalse(HostAddress.TryNormalize(new string('a', 64) + ".example.test", out _, out string? labelProblem), "a label of 64 characters is not valid");
		StringAssert.Contains(labelProblem, "63");
		Assert.IsFalse(HostAddress.TryNormalize(string.Join('.', Enumerable.Repeat(label63, 4)), out _, out string? totalProblem), "four labels of 63 characters exceed 253 in total");
		StringAssert.Contains(totalProblem, "253");
	}

	[TestMethod]
	public void An_internationalized_name_is_stored_in_its_ASCII_form()
	{
		Assert.AreEqual("xn--mnchen-3ya.example.test", HostAddress.Normalize("m\u00fcnchen.example.test"));
		Assert.AreEqual("xn--mnchen-3ya.example.test", HostAddress.Normalize("xn--mnchen-3ya.example.test"), "an ASCII form passes unchanged");
	}

	[TestMethod]
	[DataRow("Example.COM.")]
	[DataRow("[2001:DB8:0:0:0:0:0:1]")]
	[DataRow("m\u00fcnchen.example.test")]
	[DataRow("10.0.0.1")]
	public void Normalizing_twice_changes_nothing(string input)
	{
		string once = HostAddress.Normalize(input);

		Assert.AreEqual(once, HostAddress.Normalize(once));
	}
}
