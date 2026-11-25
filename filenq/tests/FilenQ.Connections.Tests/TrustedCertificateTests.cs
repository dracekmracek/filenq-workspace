// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.Certificates;
using FilenQ.Connections.HostKeys;

namespace FilenQ.Connections.Tests;

[TestClass]
public sealed class TrustedCertificateTests
{
	private static readonly HostEndpoint Host = new("ftp.example.test", 21);

	[TestMethod]
	public void A_trusted_certificate_keeps_what_it_was_given_and_the_times_in_utc()
	{
		DateTimeOffset notAfter = new(2027, 5, 1, 2, 0, 0, TimeSpan.FromHours(2));
		DateTimeOffset added = new(2026, 11, 20, 23, 30, 0, TimeSpan.FromHours(-5));

		TrustedCertificate certificate = new(Host, TestCertificateData.Fingerprint(1), "CN=ftp.example.test", notAfter, added);

		Assert.AreEqual(Host, certificate.Host);
		Assert.AreEqual(TestCertificateData.Fingerprint(1), certificate.FingerprintSha256);
		Assert.AreEqual("CN=ftp.example.test", certificate.Subject);
		Assert.AreEqual(notAfter, certificate.NotAfterUtc, "the same moment");
		Assert.AreEqual(added, certificate.AddedAtUtc, "the same moment");
		Assert.AreEqual(TimeSpan.Zero, certificate.NotAfterUtc.Offset);
		Assert.AreEqual(TimeSpan.Zero, certificate.AddedAtUtc.Offset);
	}

	[TestMethod]
	public void Certificates_with_the_same_content_are_equal_and_another_fingerprint_makes_another_certificate()
	{
		Assert.AreEqual(TestCertificateData.Trusted(Host, 1), TestCertificateData.Trusted(Host, 1));
		Assert.AreEqual(TestCertificateData.Trusted(Host, 1).GetHashCode(), TestCertificateData.Trusted(Host, 1).GetHashCode());
		Assert.AreNotEqual(TestCertificateData.Trusted(Host, 1), TestCertificateData.Trusted(Host, 2));
		Assert.AreNotEqual(TestCertificateData.Trusted(Host, 1), TestCertificateData.Trusted(new HostEndpoint("other.example.test", 21), 1));
	}

	[TestMethod]
	public void The_arguments_are_checked()
	{
		string fingerprint = TestCertificateData.Fingerprint(1);

		_ = Assert.Throws<ArgumentNullException>(() => new TrustedCertificate(null!, fingerprint, "CN=x", TestCertificateData.NotAfter, TestCertificateData.Added));
		_ = Assert.Throws<ArgumentNullException>(() => new TrustedCertificate(Host, null!, "CN=x", TestCertificateData.NotAfter, TestCertificateData.Added));
		_ = Assert.Throws<ArgumentNullException>(() => new TrustedCertificate(Host, fingerprint, null!, TestCertificateData.NotAfter, TestCertificateData.Added));
	}

	[TestMethod]
	public void A_fingerprint_is_sha_256_and_forty_three_characters_of_unpadded_base64_and_nothing_else()
	{
		string good = TestCertificateData.Fingerprint(7);

		Assert.AreEqual(50, good.Length);
		Assert.IsNotNull(new TrustedCertificate(Host, good, string.Empty, TestCertificateData.NotAfter, TestCertificateData.Added));

		string digits = good["SHA256:".Length..];
		string[] bad =
		[
			string.Empty,
			"SHA256:",
			digits,
			"sha256:" + digits,
			"SHA1:" + digits,
			"SHA256 " + digits,
			"SHA256:" + digits[..^1],
			"SHA256:" + digits + "A",
			"SHA256:" + digits + "=",
			"SHA256:" + digits[..^1] + "=",
			"SHA256:" + digits[..^1] + "-",
			"SHA256:" + digits[..^1] + "_",
			"SHA256:" + digits[..^1] + " ",
			"SHA256:" + digits[..^1] + "\n",
			" " + good,
			good + " ",
			good + "\n",
			"SHA256:" + new string('\u00C4', 43),
			"SHA256:" + new string('\u0661', 43),
		];

		foreach (string fingerprint in bad)
			_ = Assert.Throws<ArgumentException>(() => new TrustedCertificate(Host, fingerprint, "CN=x", TestCertificateData.NotAfter, TestCertificateData.Added), $"'{fingerprint}'");
	}

	[TestMethod]
	public void The_alphabet_of_a_fingerprint_is_the_one_of_base64_with_plus_and_slash()
	{
		foreach (char c in "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/")
			Assert.IsNotNull(new TrustedCertificate(Host, "SHA256:" + new string(c, 43), string.Empty, TestCertificateData.NotAfter, TestCertificateData.Added), c.ToString());
	}

	[TestMethod]
	public void A_subject_may_be_empty_or_as_long_as_the_limit_but_not_longer()
	{
		string fingerprint = TestCertificateData.Fingerprint(1);

		Assert.AreEqual(string.Empty, new TrustedCertificate(Host, fingerprint, string.Empty, TestCertificateData.NotAfter, TestCertificateData.Added).Subject);
		Assert.AreEqual(TrustedCertificate.MaxSubjectLength, new TrustedCertificate(Host, fingerprint, new string('a', TrustedCertificate.MaxSubjectLength), TestCertificateData.NotAfter, TestCertificateData.Added).Subject.Length);
		_ = Assert.Throws<ArgumentException>(() => new TrustedCertificate(Host, fingerprint, new string('a', TrustedCertificate.MaxSubjectLength + 1), TestCertificateData.NotAfter, TestCertificateData.Added));
	}

	[TestMethod]
	[DataRow("CN=a\nb")]
	[DataRow("CN=a\rb")]
	[DataRow("CN=a\tb")]
	[DataRow("CN=a\0b")]
	[DataRow("CN=a\u0085b")]
	[DataRow("CN=a\u2028b")]
	[DataRow("CN=a\u2029b")]
	[DataRow("CN=a\u202Eb")]
	[DataRow("CN=a\u200Fb")]
	[DataRow("CN=a\u2066b")]
	public void A_subject_that_could_make_a_dialog_or_a_file_say_something_else_is_refused(string subject)
		=> _ = Assert.Throws<ArgumentException>(() => new TrustedCertificate(Host, TestCertificateData.Fingerprint(1), subject, TestCertificateData.NotAfter, TestCertificateData.Added));

	[TestMethod]
	public void Half_of_a_character_in_a_subject_is_refused()
	{
		// Built here: an attribute cannot carry text that is not valid UTF-16.
		foreach (string subject in new[] { "CN=a" + '\uD800' + "b", "CN=a" + '\uDC00' + "b", "CN=a" + '\uD83D', "CN=" + '\uDE00' + '\uD83D' })
			_ = Assert.Throws<ArgumentException>(() => new TrustedCertificate(Host, TestCertificateData.Fingerprint(1), subject, TestCertificateData.NotAfter, TestCertificateData.Added));
	}

	[TestMethod]
	public void A_subject_in_any_script_and_with_whole_pairs_of_surrogates_is_kept_as_it_is()
	{
		foreach (string subject in new[] { "CN=P\u0159\u00EDklad s.r.o., O=\u4F8B\u3048", "CN=\uD83D\uDE00 smile", "CN=a, OU=b + SERIALNUMBER=1" })
			Assert.AreEqual(subject, new TrustedCertificate(Host, TestCertificateData.Fingerprint(1), subject, TestCertificateData.NotAfter, TestCertificateData.Added).Subject);
	}

	// ---- SanitizeSubject ----

	[TestMethod]
	public void Nothing_and_blank_text_is_an_empty_subject()
	{
		Assert.AreEqual(string.Empty, TrustedCertificate.SanitizeSubject(null));
		Assert.AreEqual(string.Empty, TrustedCertificate.SanitizeSubject(string.Empty));
		Assert.AreEqual(string.Empty, TrustedCertificate.SanitizeSubject("  \t\n "));
	}

	[TestMethod]
	public void The_spaces_around_a_subject_go_and_the_text_in_it_is_not_changed()
	{
		Assert.AreEqual("CN=ftp.example.test, O=Example s.r.o.", TrustedCertificate.SanitizeSubject("  CN=ftp.example.test, O=Example s.r.o. \n"));
		Assert.AreEqual("CN=P\u0159\u00EDklad \uD83D\uDE00", TrustedCertificate.SanitizeSubject("CN=P\u0159\u00EDklad \uD83D\uDE00"));
		Assert.AreEqual("a  b", TrustedCertificate.SanitizeSubject("a  b"), "spaces inside are the owner's own");
	}

	[TestMethod]
	public void What_could_deceive_a_reader_becomes_a_question_mark()
	{
		Assert.AreEqual("CN=a?b?c?d", TrustedCertificate.SanitizeSubject("CN=a\nb\tc\0d"));
		Assert.AreEqual("CN=a?b", TrustedCertificate.SanitizeSubject("CN=a\u202Eb"), "a character that reverses the direction of the text");
		Assert.AreEqual("CN=a?b?c", TrustedCertificate.SanitizeSubject("CN=a\u2028b\u2029c"));
		Assert.AreEqual("CN=a?b?c", TrustedCertificate.SanitizeSubject("CN=a\uD800b\uDC00c"), "half of a character");
		Assert.AreEqual("CN=a?", TrustedCertificate.SanitizeSubject("CN=a\uD83D"), "half of a character at the end");
	}

	[TestMethod]
	public void A_subject_that_is_too_long_is_cut_to_the_limit_and_ends_in_an_ellipsis()
	{
		string cut = TrustedCertificate.SanitizeSubject(new string('a', TrustedCertificate.MaxSubjectLength + 100));

		Assert.AreEqual(TrustedCertificate.MaxSubjectLength, cut.Length);
		Assert.AreEqual(new string('a', TrustedCertificate.MaxSubjectLength - 1) + "\u2026", cut);

		string exact = new('a', TrustedCertificate.MaxSubjectLength);
		Assert.AreEqual(exact, TrustedCertificate.SanitizeSubject(exact), "what fits is not cut");
	}

	[TestMethod]
	public void A_cut_does_not_split_a_pair_of_surrogates()
	{
		// The pair starts at the last position that stays: keeping the first half would leave half of a character.
		string text = new string('a', TrustedCertificate.MaxSubjectLength - 2) + "\uD83D\uDE00" + new string('b', 50);

		string cut = TrustedCertificate.SanitizeSubject(text);

		Assert.AreEqual(new string('a', TrustedCertificate.MaxSubjectLength - 2) + "\u2026", cut);
		Assert.IsLessThanOrEqualTo(TrustedCertificate.MaxSubjectLength, cut.Length);

		// A pair that ends exactly at the position that stays is kept whole.
		string whole = TrustedCertificate.SanitizeSubject(new string('a', TrustedCertificate.MaxSubjectLength - 3) + "\uD83D\uDE00" + new string('b', 50));

		Assert.AreEqual(new string('a', TrustedCertificate.MaxSubjectLength - 3) + "\uD83D\uDE00\u2026", whole);
		Assert.AreEqual(TrustedCertificate.MaxSubjectLength, whole.Length);
	}

	[TestMethod]
	public void Whatever_a_certificate_says_the_sanitized_subject_is_accepted_by_a_trusted_certificate()
	{
		string[] subjects =
		[
			"CN=a\nb",
			"\u202Etxt.exe",
			new string('\u00E9', 2000),
			new string('\uD83D', 700),
			"\uDE00\uD83D" + new string('x', 600),
			"\t\0\u0085",
			"  \u200B  ",
			"CN=" + string.Concat(Enumerable.Repeat("\uD83D\uDE00", 400)),
		];

		foreach (string subject in subjects)
		{
			string sanitized = TrustedCertificate.SanitizeSubject(subject);

			Assert.IsLessThanOrEqualTo(TrustedCertificate.MaxSubjectLength, sanitized.Length);
			Assert.AreEqual(sanitized, new TrustedCertificate(Host, TestCertificateData.Fingerprint(1), sanitized, TestCertificateData.NotAfter, TestCertificateData.Added).Subject, subject);
			Assert.AreEqual(sanitized, TrustedCertificate.SanitizeSubject(sanitized), "and sanitizing twice changes nothing");
		}
	}
}
