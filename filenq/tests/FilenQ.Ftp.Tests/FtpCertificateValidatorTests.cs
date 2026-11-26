// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Security.Cryptography.X509Certificates;

namespace FilenQ.Ftp.Tests;

[TestClass]
public sealed class FtpCertificateValidatorTests
{
	private static readonly string[] s_names = ["ftp.test.local"];

	[TestMethod]
	public void A_certificate_of_a_trusted_authority_that_lists_the_name_is_accepted()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("authority");
		using X509Certificate2 root = TestCertificates.PublicPart(authority);
		using X509Certificate2 leaf = TestCertificates.CreateLeaf(authority, "ignored", s_names);

		FtpCertificateValidator validator = new("ftp.test.local", [root], null);

		FtpCertificateVerdict verdict = validator.Evaluate(leaf, null, isDataConnection: false);

		Assert.IsTrue(verdict.Accepted);
		Assert.AreEqual(FtpCertificateProblems.None, verdict.Problems);
		Assert.IsNotNull(verdict.Certificate);
		Assert.AreEqual(FtpCertificateFingerprint.Compute(leaf), verdict.Certificate.FingerprintSha256);
		Assert.IsNull(validator.LastRejected);
	}

	[TestMethod]
	public void The_certificate_that_is_shown_to_a_person_says_who_issued_it_and_for_which_names()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("The Authority");
		using X509Certificate2 root = TestCertificates.PublicPart(authority);
		using X509Certificate2 leaf = TestCertificates.CreateLeaf(authority, "The Server", s_names);

		FtpCertificateVerdict verdict = new FtpCertificateValidator("ftp.test.local", [root], null).Evaluate(leaf, null, false);

		FtpCertificateInfo info = verdict.Certificate!;

		Assert.Contains("The Server", info.Subject, StringComparison.Ordinal);
		Assert.Contains("The Authority", info.Issuer, StringComparison.Ordinal);
		CollectionAssert.AreEqual(s_names, info.Names.ToArray());
		Assert.IsTrue(FtpCertificateFingerprint.IsValid(info.FingerprintSha256));
		Assert.IsLessThan(DateTimeOffset.UtcNow, info.NotBefore);
		Assert.IsGreaterThan(DateTimeOffset.UtcNow, info.NotAfter);
	}

	[TestMethod]
	public void A_certificate_of_an_unknown_authority_is_refused_and_remembered()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("authority");
		using X509Certificate2 otherAuthority = TestCertificates.CreateAuthority("other");
		using X509Certificate2 otherRoot = TestCertificates.PublicPart(otherAuthority);
		using X509Certificate2 leaf = TestCertificates.CreateLeaf(authority, "x", s_names);

		FtpCertificateValidator validator = new("ftp.test.local", [otherRoot], null);

		FtpCertificateVerdict verdict = validator.Evaluate(leaf, null, false);

		Assert.IsFalse(verdict.Accepted);
		Assert.IsTrue(verdict.Problems.HasFlag(FtpCertificateProblems.UnknownAuthority), verdict.Problems.ToString());
		Assert.AreEqual(verdict, validator.LastRejected);
	}

	[TestMethod]
	public void A_certificate_that_does_not_list_the_name_is_refused_even_though_the_authority_is_trusted()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("authority");
		using X509Certificate2 root = TestCertificates.PublicPart(authority);
		using X509Certificate2 leaf = TestCertificates.CreateLeaf(authority, "ftp.test.local", ["other.test.local"]);

		FtpCertificateVerdict verdict = new FtpCertificateValidator("ftp.test.local", [root], null).Evaluate(leaf, null, false);

		Assert.IsFalse(verdict.Accepted);
		Assert.AreEqual(FtpCertificateProblems.NameMismatch, verdict.Problems);
	}

	[TestMethod]
	public void The_address_that_was_dialed_is_not_a_name_unless_the_certificate_lists_that_address()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("authority");
		using X509Certificate2 root = TestCertificates.PublicPart(authority);
		using X509Certificate2 leaf = TestCertificates.CreateLeaf(authority, "x", s_names);

		FtpCertificateVerdict verdict = new FtpCertificateValidator("127.0.0.1", [root], null).Evaluate(leaf, null, false);

		Assert.IsFalse(verdict.Accepted);
		Assert.AreEqual(FtpCertificateProblems.NameMismatch, verdict.Problems);
	}

	[TestMethod]
	public void A_certificate_outside_its_validity_period_is_refused()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("authority");
		using X509Certificate2 root = TestCertificates.PublicPart(authority);
		using X509Certificate2 expired = TestCertificates.CreateLeaf(authority, "x", s_names, notBefore: DateTimeOffset.UtcNow.AddDays(-10), notAfter: DateTimeOffset.UtcNow.AddDays(-5));
		using X509Certificate2 early = TestCertificates.CreateLeaf(authority, "x", s_names, notBefore: DateTimeOffset.UtcNow.AddDays(2), notAfter: DateTimeOffset.UtcNow.AddDays(5));

		FtpCertificateValidator validator = new("ftp.test.local", [root], null);

		Assert.AreEqual(FtpCertificateProblems.OutsideValidity, validator.Evaluate(expired, null, false).Problems);
		Assert.AreEqual(FtpCertificateProblems.OutsideValidity, validator.Evaluate(early, null, false).Problems);
	}

	[TestMethod]
	public void The_validity_period_is_judged_by_the_clock_that_was_given()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("authority");
		using X509Certificate2 root = TestCertificates.PublicPart(authority);
		using X509Certificate2 leaf = TestCertificates.CreateLeaf(authority, "x", s_names, notBefore: DateTimeOffset.UtcNow.AddDays(-1), notAfter: DateTimeOffset.UtcNow.AddDays(1));

		Assert.IsTrue(new FtpCertificateValidator("ftp.test.local", [root], null, new FixedTimeProvider(DateTimeOffset.UtcNow)).Evaluate(leaf, null, false).Accepted);
		Assert.AreEqual(FtpCertificateProblems.OutsideValidity, new FtpCertificateValidator("ftp.test.local", [root], null, new FixedTimeProvider(DateTimeOffset.UtcNow.AddDays(3))).Evaluate(leaf, null, false).Problems);
	}

	[TestMethod]
	public void A_certificate_that_is_not_for_a_server_is_refused()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("authority");
		using X509Certificate2 root = TestCertificates.PublicPart(authority);
		using X509Certificate2 clientOnly = TestCertificates.CreateLeaf(authority, "x", s_names, serverAuthentication: false);

		FtpCertificateVerdict verdict = new FtpCertificateValidator("ftp.test.local", [root], null).Evaluate(clientOnly, null, false);

		Assert.IsFalse(verdict.Accepted);
		Assert.IsTrue(verdict.Problems.HasFlag(FtpCertificateProblems.Untrustworthy), verdict.Problems.ToString());
	}

	[TestMethod]
	public void Nothing_presented_is_refused()
	{
		FtpCertificateValidator validator = new("ftp.test.local", null, null);

		FtpCertificateVerdict verdict = validator.Evaluate(null, null, false);

		Assert.IsFalse(verdict.Accepted);
		Assert.AreEqual(FtpCertificateProblems.NotPresented, verdict.Problems);
		Assert.IsNull(verdict.Certificate);
	}

	[TestMethod]
	public void Only_the_given_authorities_are_trusted_not_those_of_the_system()
	{
		// A certificate of an authority that is not in the system either; the point is that "given" replaces "system", which a self-signed one proves from the other side.
		using X509Certificate2 authority = TestCertificates.CreateAuthority("authority");
		using X509Certificate2 leaf = TestCertificates.CreateLeaf(authority, "x", s_names);

		FtpCertificateVerdict system = new FtpCertificateValidator("ftp.test.local", null, null).Evaluate(leaf, null, false);

		Assert.IsFalse(system.Accepted);
		Assert.IsTrue(system.Problems.HasFlag(FtpCertificateProblems.UnknownAuthority), system.Problems.ToString());
	}

	[TestMethod]
	public void A_pinned_certificate_is_accepted_whatever_its_chain_and_names_are()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("authority");
		using X509Certificate2 leaf = TestCertificates.CreateLeaf(authority, "x", ["unrelated.example"], notBefore: DateTimeOffset.UtcNow.AddDays(-10), notAfter: DateTimeOffset.UtcNow.AddDays(-5));

		string pin = FtpCertificateFingerprint.Compute(leaf);

		FtpCertificateVerdict verdict = new FtpCertificateValidator("ftp.test.local", null, [pin]).Evaluate(leaf, null, false);

		Assert.IsTrue(verdict.Accepted);
		Assert.AreEqual(FtpCertificateProblems.None, verdict.Problems);
	}

	[TestMethod]
	public void A_pin_of_another_certificate_does_not_help()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("authority");
		using X509Certificate2 leaf = TestCertificates.CreateLeaf(authority, "x", s_names);
		using X509Certificate2 other = TestCertificates.CreateLeaf(authority, "x", s_names);

		FtpCertificateVerdict verdict = new FtpCertificateValidator("ftp.test.local", null, [FtpCertificateFingerprint.Compute(other)]).Evaluate(leaf, null, false);

		Assert.IsFalse(verdict.Accepted);
	}

	[TestMethod]
	public void A_pin_is_one_more_certificate_that_is_accepted_and_does_not_shut_out_the_rest_unless_it_is_required()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("authority");
		using X509Certificate2 root = TestCertificates.PublicPart(authority);
		using X509Certificate2 leaf = TestCertificates.CreateLeaf(authority, "x", s_names);
		using X509Certificate2 pinned = TestCertificates.CreateLeaf(authority, "y", ["other.test.local"]);

		string[] pins = [FtpCertificateFingerprint.Compute(pinned)];

		Assert.IsTrue(new FtpCertificateValidator("ftp.test.local", [root], pins).Evaluate(leaf, null, false).Accepted, "it passes the checks on its own");
		Assert.IsTrue(new FtpCertificateValidator("ftp.test.local", [root], pins, requirePinned: false).Evaluate(pinned, null, false).Accepted, "and so does the pinned one, whatever its names");
	}

	[TestMethod]
	public void When_only_a_pinned_certificate_may_be_accepted_one_that_passes_every_check_is_refused()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("authority");
		using X509Certificate2 root = TestCertificates.PublicPart(authority);
		using X509Certificate2 leaf = TestCertificates.CreateLeaf(authority, "x", s_names);
		using X509Certificate2 pinned = TestCertificates.CreateLeaf(authority, "y", s_names);

		FtpCertificateValidator validator = new("ftp.test.local", [root], [FtpCertificateFingerprint.Compute(pinned)], requirePinned: true);

		FtpCertificateVerdict verdict = validator.Evaluate(leaf, null, false);

		Assert.IsFalse(verdict.Accepted);
		Assert.AreEqual(FtpCertificateProblems.NotPinned, verdict.Problems, "the chain and the names were not looked at, so they are not part of the reason");
		Assert.AreEqual(FtpCertificateFingerprint.Compute(leaf), verdict.Certificate!.FingerprintSha256, "a person has to be shown what was refused");
		Assert.AreEqual(verdict, validator.LastRejected);
	}

	[TestMethod]
	public void When_only_a_pinned_certificate_may_be_accepted_the_pinned_one_is_accepted_whatever_its_chain_names_and_validity_are()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("authority");
		using X509Certificate2 leaf = TestCertificates.CreateLeaf(authority, "x", ["unrelated.example"], notBefore: DateTimeOffset.UtcNow.AddDays(-10), notAfter: DateTimeOffset.UtcNow.AddDays(-5));

		FtpCertificateValidator validator = new("ftp.test.local", null, [FtpCertificateFingerprint.Compute(leaf)], requirePinned: true);

		FtpCertificateVerdict verdict = validator.Evaluate(leaf, null, false);

		Assert.IsTrue(verdict.Accepted);
		Assert.AreEqual(FtpCertificateProblems.None, verdict.Problems);
		Assert.IsNull(validator.LastRejected);
	}

	[TestMethod]
	public void When_only_a_pinned_certificate_may_be_accepted_without_any_pin_nothing_is_accepted()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("authority");
		using X509Certificate2 root = TestCertificates.PublicPart(authority);
		using X509Certificate2 leaf = TestCertificates.CreateLeaf(authority, "x", s_names);

		Assert.AreEqual(FtpCertificateProblems.NotPinned, new FtpCertificateValidator("ftp.test.local", [root], null, requirePinned: true).Evaluate(leaf, null, false).Problems);
		Assert.AreEqual(FtpCertificateProblems.NotPinned, new FtpCertificateValidator("ftp.test.local", [root], [], requirePinned: true).Evaluate(leaf, null, false).Problems);
		Assert.AreEqual(FtpCertificateProblems.NotPresented, new FtpCertificateValidator("ftp.test.local", [root], null, requirePinned: true).Evaluate(null, null, false).Problems, "nothing presented stays what it is");
	}

	[TestMethod]
	public void When_only_a_pinned_certificate_may_be_accepted_a_data_connection_still_has_to_present_the_control_certificate()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("authority");
		using X509Certificate2 control = TestCertificates.CreateLeaf(authority, "x", s_names);
		using X509Certificate2 other = TestCertificates.CreateLeaf(authority, "x", s_names);

		FtpCertificateValidator validator = new("ftp.test.local", null, [FtpCertificateFingerprint.Compute(control), FtpCertificateFingerprint.Compute(other)], requirePinned: true);

		Assert.IsTrue(validator.Evaluate(control, null, isDataConnection: false).Accepted);
		Assert.AreEqual(FtpCertificateProblems.NotTheControlCertificate, validator.Evaluate(other, null, isDataConnection: true).Problems, "pinned, and still not the certificate of this server's control connection");
	}

	[TestMethod]
	public void A_data_connection_must_present_the_certificate_of_the_control_connection()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("authority");
		using X509Certificate2 root = TestCertificates.PublicPart(authority);
		using X509Certificate2 control = TestCertificates.CreateLeaf(authority, "x", s_names);
		using X509Certificate2 impostor = TestCertificates.CreateLeaf(authority, "x", s_names);

		FtpCertificateValidator validator = new("ftp.test.local", [root], null);

		Assert.IsTrue(validator.Evaluate(control, null, isDataConnection: false).Accepted);
		Assert.IsTrue(validator.Evaluate(control, null, isDataConnection: true).Accepted);

		// Valid on its own: same authority, same name. That is exactly the certificate of a machine that is not the one that was logged in to.
		FtpCertificateVerdict verdict = validator.Evaluate(impostor, null, isDataConnection: true);

		Assert.IsFalse(verdict.Accepted);
		Assert.AreEqual(FtpCertificateProblems.NotTheControlCertificate, verdict.Problems);
		Assert.AreEqual(verdict, validator.LastRejected);
	}

	[TestMethod]
	public void A_pinned_certificate_of_a_data_connection_still_has_to_be_the_control_certificate()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("authority");
		using X509Certificate2 control = TestCertificates.CreateLeaf(authority, "x", s_names);
		using X509Certificate2 other = TestCertificates.CreateLeaf(authority, "x", s_names);

		FtpCertificateValidator validator = new("ftp.test.local", null, [FtpCertificateFingerprint.Compute(control), FtpCertificateFingerprint.Compute(other)]);

		Assert.IsTrue(validator.Evaluate(control, null, isDataConnection: false).Accepted);

		Assert.AreEqual(FtpCertificateProblems.NotTheControlCertificate, validator.Evaluate(other, null, isDataConnection: true).Problems);
	}

	[TestMethod]
	public void A_data_connection_before_any_control_certificate_is_judged_on_its_own()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("authority");
		using X509Certificate2 root = TestCertificates.PublicPart(authority);
		using X509Certificate2 leaf = TestCertificates.CreateLeaf(authority, "x", s_names);

		// Implicit TLS does not change this: the control connection is always judged first by the library; this only fixes what the validator does when it was not.
		Assert.IsTrue(new FtpCertificateValidator("ftp.test.local", [root], null).Evaluate(leaf, null, isDataConnection: true).Accepted);
	}

	[TestMethod]
	public void Only_a_control_connection_says_which_certificate_the_server_has()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("authority");
		using X509Certificate2 root = TestCertificates.PublicPart(authority);
		using X509Certificate2 first = TestCertificates.CreateLeaf(authority, "x", s_names);
		using X509Certificate2 second = TestCertificates.CreateLeaf(authority, "x", s_names);

		FtpCertificateValidator validator = new("ftp.test.local", [root], null);

		// Two data connections without a control certificate: what the first showed is not the certificate that the second has to show.
		Assert.IsTrue(validator.Evaluate(first, null, isDataConnection: true).Accepted);
		Assert.IsTrue(validator.Evaluate(second, null, isDataConnection: true).Accepted);
	}

	[TestMethod]
	public void A_pin_is_the_fingerprint_to_the_letter_and_not_in_another_case()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("authority");
		using X509Certificate2 leaf = TestCertificates.CreateLeaf(authority, "x", s_names);

		string pin = FtpCertificateFingerprint.Compute(leaf);
		string prefix = pin[..pin.IndexOf(':', StringComparison.Ordinal)];
		string swapped = prefix + string.Concat(pin[prefix.Length..].Select(c => char.IsUpper(c) ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c)));

		Assert.AreNotEqual(pin, swapped);
		Assert.IsTrue(string.Equals(pin, swapped, StringComparison.OrdinalIgnoreCase));

		// The authority is unknown and the name is right: only the pin could have saved it.
		FtpCertificateVerdict verdict = new FtpCertificateValidator("ftp.test.local", null, [swapped]).Evaluate(leaf, null, isDataConnection: false);

		Assert.IsFalse(verdict.Accepted);
		Assert.IsTrue(verdict.Problems.HasFlag(FtpCertificateProblems.UnknownAuthority), verdict.Problems.ToString());
		Assert.IsTrue(new FtpCertificateValidator("ftp.test.local", null, [pin]).Evaluate(leaf, null, isDataConnection: false).Accepted);
	}

	[TestMethod]
	public void An_intermediate_that_the_server_sent_is_used_to_reach_a_trusted_authority_and_one_that_it_did_not_send_is_not_found()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("root");
		using X509Certificate2 root = TestCertificates.PublicPart(authority);
		using X509Certificate2 intermediate = TestCertificates.CreateIntermediateAuthority(authority, "intermediate");
		using X509Certificate2 intermediatePublic = TestCertificates.PublicPart(intermediate);
		using X509Certificate2 leaf = TestCertificates.CreateLeaf(intermediate, "x", s_names);

		// What the TLS stack hands over: the chain it built from the certificates that the server sent (the root is not among them).
		using X509Chain presented = new();
		presented.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
		presented.ChainPolicy.CustomTrustStore.Add(root);
		presented.ChainPolicy.ExtraStore.Add(intermediatePublic);
		presented.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;

		Assert.IsTrue(presented.Build(leaf));
		Assert.HasCount(3, presented.ChainElements);

		FtpCertificateValidator validator = new("ftp.test.local", [root], null);

		FtpCertificateVerdict withoutIt = validator.Evaluate(leaf, null, isDataConnection: false);

		Assert.IsFalse(withoutIt.Accepted);
		Assert.IsTrue(withoutIt.Problems.HasFlag(FtpCertificateProblems.UnknownAuthority), withoutIt.Problems.ToString());

		FtpCertificateVerdict withIt = validator.Evaluate(leaf, presented, isDataConnection: false);

		Assert.IsTrue(withIt.Accepted, withIt.Problems.ToString());
	}

	[TestMethod]
	[DataRow(new X509ChainStatusFlags[0], FtpCertificateProblems.Untrustworthy)]
	[DataRow(new[] { X509ChainStatusFlags.NoError }, FtpCertificateProblems.Untrustworthy)]
	[DataRow(new[] { X509ChainStatusFlags.UntrustedRoot }, FtpCertificateProblems.UnknownAuthority)]
	[DataRow(new[] { X509ChainStatusFlags.PartialChain }, FtpCertificateProblems.UnknownAuthority)]
	[DataRow(new[] { X509ChainStatusFlags.NotTimeValid }, FtpCertificateProblems.OutsideValidity)]
	[DataRow(new[] { X509ChainStatusFlags.NotTimeNested }, FtpCertificateProblems.OutsideValidity)]
	[DataRow(new[] { X509ChainStatusFlags.InvalidBasicConstraints }, FtpCertificateProblems.Untrustworthy)]
	[DataRow(new[] { X509ChainStatusFlags.NotSignatureValid }, FtpCertificateProblems.Untrustworthy)]
	[DataRow(new[] { X509ChainStatusFlags.Revoked }, FtpCertificateProblems.Untrustworthy)]
	[DataRow(new[] { X509ChainStatusFlags.ExplicitDistrust }, FtpCertificateProblems.Untrustworthy)]
	[DataRow(new[] { X509ChainStatusFlags.HasNotSupportedCriticalExtension }, FtpCertificateProblems.Untrustworthy)]
	[DataRow(new[] { X509ChainStatusFlags.UntrustedRoot, X509ChainStatusFlags.NotTimeValid }, FtpCertificateProblems.UnknownAuthority | FtpCertificateProblems.OutsideValidity)]
	[DataRow(new[] { X509ChainStatusFlags.NotTimeValid, X509ChainStatusFlags.InvalidBasicConstraints }, FtpCertificateProblems.OutsideValidity | FtpCertificateProblems.Untrustworthy)]
	[DataRow(new[] { X509ChainStatusFlags.NoError, X509ChainStatusFlags.UntrustedRoot }, FtpCertificateProblems.UnknownAuthority)]
	public void The_statuses_of_a_chain_that_failed_become_problems_and_never_none(X509ChainStatusFlags[] statuses, FtpCertificateProblems expected)
		=> Assert.AreEqual(expected, FtpCertificateValidator.ProblemsOf(statuses));

	[TestMethod]
	public void A_refused_control_certificate_is_not_remembered_as_the_certificate_of_the_server()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("authority");
		using X509Certificate2 root = TestCertificates.PublicPart(authority);
		using X509Certificate2 refused = TestCertificates.CreateLeaf(authority, "x", ["other.test.local"]);
		using X509Certificate2 good = TestCertificates.CreateLeaf(authority, "x", s_names);

		FtpCertificateValidator validator = new("ftp.test.local", [root], null);

		Assert.IsFalse(validator.Evaluate(refused, null, isDataConnection: false).Accepted);
		Assert.IsTrue(validator.Evaluate(good, null, isDataConnection: false).Accepted);
		Assert.IsTrue(validator.Evaluate(good, null, isDataConnection: true).Accepted);
		Assert.IsFalse(validator.Evaluate(refused, null, isDataConnection: true).Accepted);
	}

	[TestMethod]
	public void The_problems_of_a_certificate_add_up()
	{
		using X509Certificate2 authority = TestCertificates.CreateAuthority("authority");
		using X509Certificate2 otherAuthority = TestCertificates.CreateAuthority("other");
		using X509Certificate2 otherRoot = TestCertificates.PublicPart(otherAuthority);
		using X509Certificate2 leaf = TestCertificates.CreateLeaf(authority, "x", ["wrong.test.local"], notBefore: DateTimeOffset.UtcNow.AddDays(-10), notAfter: DateTimeOffset.UtcNow.AddDays(-5));

		FtpCertificateProblems problems = new FtpCertificateValidator("ftp.test.local", [otherRoot], null).Evaluate(leaf, null, false).Problems;

		Assert.IsTrue(problems.HasFlag(FtpCertificateProblems.UnknownAuthority), problems.ToString());
		Assert.IsTrue(problems.HasFlag(FtpCertificateProblems.NameMismatch), problems.ToString());
	}

	[TestMethod]
	[DataRow("SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", true)]
	[DataRow("SHA256:abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOP+", true)]
	[DataRow("SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=", false)]
	[DataRow("SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", false)]
	[DataRow("SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", false)]
	[DataRow("SHA256:AAAA", false)]
	[DataRow("sha256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", false)]
	[DataRow("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", false)]
	[DataRow("SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\n", false)]
	[DataRow("SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\r\n", false)]
	[DataRow(" SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", false)]
	[DataRow("SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\u00e9", false)]
	[DataRow("SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA-", false)]
	[DataRow("", false)]
	[DataRow(null, false)]
	public void A_fingerprint_has_the_format_of_the_ssh_ones(string? value, bool expected)
		=> Assert.AreEqual(expected, FtpCertificateFingerprint.IsValid(value));

	[TestMethod]
	public void A_fingerprint_is_the_sha_256_of_the_certificate_in_unpadded_base64()
	{
		byte[] data = [1, 2, 3, 4, 5];

		string expected = "SHA256:" + Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(data)).TrimEnd('=');

		Assert.AreEqual(expected, FtpCertificateFingerprint.Compute(data));
		Assert.IsTrue(FtpCertificateFingerprint.IsValid(expected));
		Assert.AreEqual(64 + 31, FtpCertificateFingerprint.ToHexForDisplay(data).Length, "Thirty-two byte pairs and the colons between them.");
	}

	[TestMethod]
	public void The_fingerprint_for_a_person_is_pairs_of_upper_case_hexadecimal_digits_separated_by_colons()
	{
		byte[] data = [1, 2, 3, 4, 5];
		string hex = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data));
		string expected = string.Join(':', Enumerable.Range(0, hex.Length / 2).Select(i => hex.Substring(i * 2, 2)));

		Assert.AreEqual(expected, FtpCertificateFingerprint.ToHexForDisplay(data));
	}

	[TestMethod]
	public void No_data_has_no_fingerprint()
	{
		_ = Assert.Throws<ArgumentException>(() => FtpCertificateFingerprint.Compute(Array.Empty<byte>()));
		_ = Assert.Throws<ArgumentException>(() => FtpCertificateFingerprint.ToHexForDisplay(Array.Empty<byte>()));
	}
}
