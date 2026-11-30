// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FilenQ.NetworkTools.Tls;

namespace FilenQ.NetworkTools.Tests;

/// <summary>The rules that decide whether a certificate may carry data. They are the rules of <c>FtpCertificateValidator</c>; FilenQ.Ftp.Tests compares the two on the same inputs.</summary>
[TestClass]
public sealed class TlsCertificateValidatorTests
{
	private const string Name = "app.test.local";

	private static X509Certificate2[] TrustedRoots()
		=> [TlsTestCertificates.PublicPart(TlsTestCertificates.SharedAuthority())];

	private static TlsCertificateVerdict Evaluate(
		X509Certificate2? certificate,
		string serverName = Name,
		IReadOnlyCollection<X509Certificate2>? roots = null,
		IReadOnlyCollection<string>? pins = null,
		bool requirePinned = false,
		TimeProvider? time = null,
		X509Chain? presented = null)
		=> new TlsCertificateValidator(serverName, roots, pins, time, requirePinned).Evaluate(certificate, presented);

	private static string Fingerprint(X509Certificate2 certificate)
		=> TlsCertificateFingerprint.Compute(certificate.RawData);

	private static X509Certificate2 Leaf(X509Certificate2 issuer, string name = Name)
		=> TlsTestCertificates.CreateServer(issuer, "ignored", [name]);

	// ---- chains ---------------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public void A_certificate_that_the_given_roots_vouch_for_and_that_lists_the_name_is_accepted()
	{
		using X509Certificate2 leaf = Leaf(TlsTestCertificates.SharedAuthority());

		TlsCertificateVerdict verdict = Evaluate(leaf, roots: TrustedRoots());

		Assert.IsTrue(verdict.Accepted);
		Assert.AreEqual(TlsCertificateProblems.None, verdict.Problems);
		Assert.AreEqual(Fingerprint(leaf), verdict.FingerprintSha256);
	}

	[TestMethod]
	public void Roots_that_are_given_replace_the_authorities_of_the_system()
	{
		using X509Certificate2 other = TlsTestCertificates.CreateAuthority("Some Other Authority");
		using X509Certificate2 leaf = Leaf(TlsTestCertificates.SharedAuthority());

		TlsCertificateVerdict verdict = Evaluate(leaf, roots: [TlsTestCertificates.PublicPart(other)]);

		Assert.IsFalse(verdict.Accepted);
		Assert.AreEqual(TlsCertificateProblems.UnknownAuthority, verdict.Problems);
	}

	[TestMethod]
	public void Without_roots_the_authorities_of_the_system_decide_and_they_do_not_know_a_test_authority()
	{
		using X509Certificate2 leaf = Leaf(TlsTestCertificates.SharedAuthority());

		TlsCertificateVerdict verdict = Evaluate(leaf);

		Assert.IsFalse(verdict.Accepted);
		Assert.AreEqual(TlsCertificateProblems.UnknownAuthority, verdict.Problems);
	}

	[TestMethod]
	public void A_chain_with_an_intermediate_is_complete_only_when_the_server_sent_the_intermediate()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 intermediate = TlsTestCertificates.CreateIntermediate(root, "FilenQ Test Intermediate");
		using X509Certificate2 leaf = Leaf(intermediate);

		using X509Chain presented = new();
		presented.ChainPolicy.ExtraStore.Add(intermediate);
		presented.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
		presented.ChainPolicy.CustomTrustStore.Add(TlsTestCertificates.PublicPart(root));
		presented.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;

		Assert.IsTrue(presented.Build(leaf), "The chain of the test does not build.");

		TlsCertificateVerdict withoutIt = Evaluate(leaf, roots: TrustedRoots());
		TlsCertificateVerdict withIt = Evaluate(leaf, roots: TrustedRoots(), presented: presented);

		Assert.IsFalse(withoutIt.Accepted);
		Assert.AreEqual(TlsCertificateProblems.UnknownAuthority, withoutIt.Problems, TlsDiagnostics.ChainStatuses(leaf, TrustedRoots()));
		Assert.IsTrue(withIt.Accepted);
		Assert.AreEqual(TlsCertificateProblems.None, withIt.Problems);
	}

	[TestMethod]
	public void The_validity_period_is_compared_with_the_clock_that_is_given()
	{
		using X509Certificate2 leaf = Leaf(TlsTestCertificates.SharedAuthority());

		DateTimeOffset now = DateTimeOffset.UtcNow;

		TlsCertificateVerdict inside = Evaluate(leaf, roots: TrustedRoots(), time: new ClockAt(now.AddDays(30)));
		TlsCertificateVerdict expired = Evaluate(leaf, roots: TrustedRoots(), time: new ClockAt(now.AddDays(100)));
		TlsCertificateVerdict early = Evaluate(leaf, roots: TrustedRoots(), time: new ClockAt(now.AddDays(-20)));

		Assert.IsTrue(inside.Accepted);
		Assert.AreEqual(TlsCertificateProblems.OutsideValidity, expired.Problems);
		Assert.IsFalse(expired.Accepted);
		Assert.AreEqual(TlsCertificateProblems.OutsideValidity, early.Problems);
		Assert.IsFalse(early.Accepted);
	}

	[TestMethod]
	public void A_certificate_that_may_not_be_used_for_a_server_is_not_accepted()
	{
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(TlsTestCertificates.SharedAuthority(), "ignored", [Name], serverAuthentication: false);

		TlsCertificateVerdict verdict = Evaluate(leaf, roots: TrustedRoots());

		Assert.IsFalse(verdict.Accepted);
		Assert.AreEqual(TlsCertificateProblems.Untrustworthy, verdict.Problems);
	}

	[TestMethod]
	public void A_certificate_whose_signature_does_not_verify_is_not_accepted()
	{
		using X509Certificate2 leaf = Leaf(TlsTestCertificates.SharedAuthority());

		byte[] raw = leaf.RawData;
		raw[^6] ^= 0xFF;

		using X509Certificate2 tampered = X509CertificateLoader.LoadCertificate(raw);

		TlsCertificateVerdict verdict = Evaluate(tampered, roots: TrustedRoots());

		Assert.IsFalse(verdict.Accepted);
		Assert.AreNotEqual(TlsCertificateProblems.None, verdict.Problems);
	}

	[TestMethod]
	public void Problems_add_up_and_each_is_named()
	{
		using X509Certificate2 own = TlsTestCertificates.CreateSelfSignedServer("expired", ["other.test.local"]);

		TlsCertificateVerdict verdict = Evaluate(own, time: new ClockAt(DateTimeOffset.UtcNow.AddDays(500)));

		Assert.IsFalse(verdict.Accepted);
		Assert.IsTrue(verdict.Problems.HasFlag(TlsCertificateProblems.UnknownAuthority), $"Problems: {verdict.Problems}");
		Assert.IsTrue(verdict.Problems.HasFlag(TlsCertificateProblems.NameMismatch), $"Problems: {verdict.Problems}");
		Assert.IsTrue(verdict.Problems.HasFlag(TlsCertificateProblems.OutsideValidity), $"Problems: {verdict.Problems}");
	}

	// ---- pins -----------------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public void A_pinned_certificate_is_accepted_whatever_its_chain_and_names_are()
	{
		using X509Certificate2 own = TlsTestCertificates.CreateSelfSignedServer("self", ["other.test.local"]);

		TlsCertificateVerdict verdict = Evaluate(own, pins: [Fingerprint(own)], time: new ClockAt(DateTimeOffset.UtcNow.AddDays(500)));

		Assert.IsTrue(verdict.Accepted);
		Assert.AreEqual(TlsCertificateProblems.None, verdict.Problems);
		Assert.AreEqual(Fingerprint(own), verdict.FingerprintSha256);
	}

	[TestMethod]
	public void A_pin_of_another_certificate_does_not_help()
	{
		using X509Certificate2 own = TlsTestCertificates.CreateSelfSignedServer("self", [Name]);
		using X509Certificate2 other = TlsTestCertificates.CreateSelfSignedServer("other", [Name]);

		TlsCertificateVerdict verdict = Evaluate(own, pins: [Fingerprint(other)]);

		Assert.IsFalse(verdict.Accepted);
		Assert.AreEqual(TlsCertificateProblems.UnknownAuthority, verdict.Problems);
	}

	[TestMethod]
	public void When_only_a_pinned_certificate_may_be_accepted_nothing_else_is_even_if_its_chain_and_names_are_right()
	{
		using X509Certificate2 leaf = Leaf(TlsTestCertificates.SharedAuthority());
		using X509Certificate2 other = TlsTestCertificates.CreateSelfSignedServer("other", [Name]);

		TlsCertificateVerdict notPinned = Evaluate(leaf, roots: TrustedRoots(), pins: [Fingerprint(other)], requirePinned: true);
		TlsCertificateVerdict noPins = Evaluate(leaf, roots: TrustedRoots(), requirePinned: true);
		TlsCertificateVerdict pinned = Evaluate(leaf, roots: TrustedRoots(), pins: [Fingerprint(leaf)], requirePinned: true);

		Assert.AreEqual(TlsCertificateProblems.NotPinned, notPinned.Problems);
		Assert.IsFalse(notPinned.Accepted);
		Assert.AreEqual(Fingerprint(leaf), notPinned.FingerprintSha256);
		Assert.AreEqual(TlsCertificateProblems.NotPinned, noPins.Problems);
		Assert.IsFalse(noPins.Accepted);
		Assert.IsTrue(pinned.Accepted);
	}

	[TestMethod]
	public void A_server_that_presents_no_certificate_is_never_accepted()
	{
		TlsCertificateVerdict plain = Evaluate(null);
		TlsCertificateVerdict pinned = Evaluate(null, pins: ["SHA256:" + new string('A', 43)], requirePinned: true);

		Assert.IsFalse(plain.Accepted);
		Assert.AreEqual(TlsCertificateProblems.NotPresented, plain.Problems);
		Assert.IsNull(plain.FingerprintSha256);
		Assert.IsFalse(pinned.Accepted);
		Assert.AreEqual(TlsCertificateProblems.NotPresented, pinned.Problems);
	}

	[TestMethod]
	public void A_certificate_whose_extensions_cannot_be_read_is_not_accepted_and_does_not_throw()
	{
		using X509Certificate2 malformed = TlsTestCertificates.CreateWithMalformedExtensions();

		TlsCertificateVerdict verdict = Evaluate(malformed);

		Assert.IsFalse(verdict.Accepted);
		Assert.AreNotEqual(TlsCertificateProblems.None, verdict.Problems);
		Assert.AreEqual(Fingerprint(malformed), verdict.FingerprintSha256);
	}

	// ---- arguments and the mapping of statuses --------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public void A_name_that_is_blank_or_a_pin_that_is_malformed_is_refused()
	{
		_ = Assert.Throws<ArgumentException>(static () => new TlsCertificateValidator(" "));
		_ = Assert.Throws<ArgumentException>(static () => new TlsCertificateValidator(string.Empty));
		_ = Assert.Throws<ArgumentNullException>(static () => new TlsCertificateValidator(null!));
		_ = Assert.Throws<ArgumentException>(static () => new TlsCertificateValidator(Name, pinnedFingerprints: ["SHA256:short"]));
		_ = Assert.Throws<ArgumentException>(static () => new TlsCertificateValidator(Name, pinnedFingerprints: [new string('A', 43)]));
	}

	[TestMethod]
	public void The_statuses_of_a_chain_that_did_not_build_become_the_problems_a_person_can_read()
	{
		Assert.AreEqual(TlsCertificateProblems.UnknownAuthority, TlsCertificateValidator.ProblemsOf([X509ChainStatusFlags.UntrustedRoot]));
		Assert.AreEqual(TlsCertificateProblems.UnknownAuthority, TlsCertificateValidator.ProblemsOf([X509ChainStatusFlags.PartialChain]));
		Assert.AreEqual(TlsCertificateProblems.OutsideValidity, TlsCertificateValidator.ProblemsOf([X509ChainStatusFlags.NotTimeValid]));
		Assert.AreEqual(TlsCertificateProblems.OutsideValidity, TlsCertificateValidator.ProblemsOf([X509ChainStatusFlags.NotTimeNested]));
		Assert.AreEqual(TlsCertificateProblems.UnknownAuthority | TlsCertificateProblems.OutsideValidity, TlsCertificateValidator.ProblemsOf([X509ChainStatusFlags.UntrustedRoot, X509ChainStatusFlags.NotTimeValid]));
	}

	[TestMethod]
	public void A_pin_that_differs_only_in_the_case_of_its_letters_is_another_pin()
	{
		using X509Certificate2 leaf = Leaf(TlsTestCertificates.SharedAuthority());
		string own = Fingerprint(leaf);
		string swapped = TlsCertificateFingerprint.Prefix + new string([.. own[TlsCertificateFingerprint.Prefix.Length..].Select(static c => char.IsAsciiLetterLower(c) ? char.ToUpperInvariant(c) : char.IsAsciiLetterUpper(c) ? char.ToLowerInvariant(c) : c)]);

		Assert.AreNotEqual(own, swapped);

		TlsCertificateVerdict verdict = Evaluate(leaf, roots: TrustedRoots(), pins: [swapped], requirePinned: true);

		Assert.IsFalse(verdict.Accepted);
		Assert.AreEqual(TlsCertificateProblems.NotPinned, verdict.Problems);
	}

	[TestMethod]
	public void A_chain_is_built_without_asking_anything_of_the_network()
	{
		using X509Certificate2 leaf = Leaf(TlsTestCertificates.SharedAuthority());
		X509RevocationMode? revocation = null;
		bool? downloadsDisabled = null;
		TlsCertificateValidator validator = new(Name, TrustedRoots(), null, null, requirePinned: false, (chain, certificate) =>
		{
			revocation = chain.ChainPolicy.RevocationMode;
			downloadsDisabled = chain.ChainPolicy.DisableCertificateDownloads;

			return chain.Build(certificate);
		});

		TlsCertificateVerdict verdict = validator.Evaluate(leaf, null);

		Assert.IsTrue(verdict.Accepted);
		Assert.AreEqual(X509RevocationMode.NoCheck, revocation, "A list of revoked certificates would be fetched from an address that the server chose.");
		Assert.AreEqual(true, downloadsDisabled, "A missing intermediate would be fetched from an address that the server chose.");
	}

	[TestMethod]
	public void A_chain_that_the_platform_cannot_build_is_not_trusted_even_when_the_name_matches()
	{
		using X509Certificate2 leaf = Leaf(TlsTestCertificates.SharedAuthority());
		TlsCertificateValidator validator = new(Name, TrustedRoots(), null, null, requirePinned: false, static (_, _) => throw new CryptographicException("The platform could not build a chain."));

		TlsCertificateVerdict verdict = validator.Evaluate(leaf, null);

		Assert.IsFalse(verdict.Accepted);
		Assert.AreEqual(TlsCertificateProblems.Untrustworthy, verdict.Problems);
		Assert.AreEqual(Fingerprint(leaf), verdict.FingerprintSha256);
	}

	[TestMethod]
	public void A_failure_of_the_chain_that_is_not_one_of_the_platform_is_not_hidden_as_a_verdict()
	{
		using X509Certificate2 leaf = Leaf(TlsTestCertificates.SharedAuthority());
		TlsCertificateValidator validator = new(Name, TrustedRoots(), null, null, requirePinned: false, static (_, _) => throw new InvalidOperationException("A defect of the program."));

		_ = Assert.Throws<InvalidOperationException>(() => validator.Evaluate(leaf, null));
	}

	[TestMethod]
	public void Several_statuses_are_all_reported_and_a_status_that_is_no_problem_adds_nothing()
	{
		Assert.AreEqual(TlsCertificateProblems.UnknownAuthority, TlsCertificateValidator.ProblemsOf([X509ChainStatusFlags.NoError, X509ChainStatusFlags.UntrustedRoot]));
		Assert.AreEqual(TlsCertificateProblems.UnknownAuthority | TlsCertificateProblems.Untrustworthy, TlsCertificateValidator.ProblemsOf([X509ChainStatusFlags.UntrustedRoot, X509ChainStatusFlags.InvalidBasicConstraints]));
		Assert.AreEqual(
			TlsCertificateProblems.UnknownAuthority | TlsCertificateProblems.OutsideValidity | TlsCertificateProblems.Untrustworthy,
			TlsCertificateValidator.ProblemsOf([X509ChainStatusFlags.NotTimeValid, X509ChainStatusFlags.Revoked, X509ChainStatusFlags.PartialChain]));
	}

	[TestMethod]
	public void A_chain_that_failed_is_never_given_the_benefit_of_the_doubt()
	{
		Assert.AreEqual(TlsCertificateProblems.Untrustworthy, TlsCertificateValidator.ProblemsOf([]));
		Assert.AreEqual(TlsCertificateProblems.Untrustworthy, TlsCertificateValidator.ProblemsOf([X509ChainStatusFlags.NoError]));

		foreach (X509ChainStatusFlags status in Enum.GetValues<X509ChainStatusFlags>())
		{
			Assert.AreNotEqual(TlsCertificateProblems.None, TlsCertificateValidator.ProblemsOf([status]), $"{status} was treated as no problem.");
		}

		Assert.AreEqual(TlsCertificateProblems.Untrustworthy, TlsCertificateValidator.ProblemsOf([X509ChainStatusFlags.Revoked]));
		Assert.AreEqual(TlsCertificateProblems.Untrustworthy, TlsCertificateValidator.ProblemsOf([X509ChainStatusFlags.NotSignatureValid]));
		Assert.AreEqual(TlsCertificateProblems.Untrustworthy, TlsCertificateValidator.ProblemsOf([X509ChainStatusFlags.NotValidForUsage]));
		Assert.AreEqual(TlsCertificateProblems.Untrustworthy, TlsCertificateValidator.ProblemsOf([X509ChainStatusFlags.InvalidNameConstraints]));
	}

	[TestMethod]
	public void The_numbers_of_the_problems_are_those_that_the_connections_of_ftp_use()
	{
		Assert.AreEqual(1, (int)TlsCertificateProblems.NotPresented);
		Assert.AreEqual(2, (int)TlsCertificateProblems.UnknownAuthority);
		Assert.AreEqual(4, (int)TlsCertificateProblems.NameMismatch);
		Assert.AreEqual(8, (int)TlsCertificateProblems.OutsideValidity);
		Assert.AreEqual(16, (int)TlsCertificateProblems.Untrustworthy);
		Assert.AreEqual(64, (int)TlsCertificateProblems.NotPinned);
	}
}
